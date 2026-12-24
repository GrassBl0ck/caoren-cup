import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import test from 'node:test';
import express from 'express';
import { AddressInfo } from 'node:net';
import { registerIdentityAuthRoutes } from './auth-routes';
import { IdentityStore } from './identity-store';
import { LobbyIdentityService } from './identity-service';
import { PlayerCenterSessionStore } from './player-center-session-store';
import { EmailCodeService, VerificationEmail } from './email-codes';
import { createTestLoginAccount } from './test-account-helper';
import { registerBoardPages } from '../portal-routes';
import { createInitialSession } from '../session-manager';
import { profileHeartbeat } from './game-profile-sync';

async function fixture() {
    const dir = fs.mkdtempSync(path.resolve(__dirname, '../../runtime/email-http-'));
    const store = new IdentityStore(path.join(dir, 'identity.json'));
    const sessions = new PlayerCenterSessionStore(path.join(dir, 'sessions.json'));
    await Promise.all([store.load(), sessions.load()]);
    const service = new LobbyIdentityService(store);
    const sent: VerificationEmail[] = [];
    const now = { value: Date.now() };
    const codes = new EmailCodeService({ now: () => now.value, deliver: async (message) => { sent.push(message); } });
    const gameTickets = new Map<string, { steamId: string; name: string }>();
    const invalidations: string[] = [];
    const matchSession = { ...createInitialSession(), sessionId: 'fixture-match', phase: 'Lobby' };
    const app = express();
    app.use(express.json());
    registerIdentityAuthRoutes(app, {
        service, playerCenterSessionStore: sessions, emailCodes: codes,
        getSession: () => matchSession as any,
        desktopRoomActions: { publish() {}, start: () => false, changeMode: () => ({ success: true }) },
        onPlayerCenterSessionsRevoked: (event) => { invalidations.push(event.identityId); },
        consumeGameLoginTicket: (raw) => {
            const key = String(raw || '');
            const ticket = gameTickets.get(key);
            gameTickets.delete(key);
            return ticket;
        },
    });
    fs.writeFileSync(path.join(dir, 'cs.html'), '<h1>Protected CS board</h1>', 'utf8');
    fs.writeFileSync(path.join(dir, 'mc.html'), '<h1>Protected MC board</h1>', 'utf8');
    registerBoardPages(app, { service, sessions, pagesDirectory: dir });
    app.use(express.static(path.resolve(__dirname, '../../public')));
    const server = http.createServer(app);
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
    async function request(url: string, body?: unknown, cookie?: string, origin?: string) {
        const response = await fetch(base + url, {
            method: body === undefined ? 'GET' : 'POST', redirect: 'manual',
            headers: {
                'user-agent': 'CaorenCupDesktopClient/2.2.4',
                ...(body === undefined ? {} : { 'content-type': 'application/json' }),
                ...(cookie ? { cookie } : {}), ...(origin ? { origin } : {}),
            },
            body: body === undefined ? undefined : JSON.stringify(body),
        });
        const text = await response.text();
        return {
            status: response.status, headers: response.headers, text,
            data: response.headers.get('content-type')?.includes('application/json') ? JSON.parse(text) : {},
            cookie: (response.headers.get('set-cookie') || '').split(';')[0],
        };
    }
    async function proof(email: string, purpose: string, cookie?: string) {
        const response = await request('/api/account-email/code', { email, purpose, age14: true }, cookie);
        assert.equal(response.status, 200);
        return { email, challengeId: response.data.challengeId, code: sent.at(-1)!.code };
    }
    return { dir, store, sessions, service, sent, now, gameTickets, invalidations, request, proof, matchSession,
        close: () => new Promise<void>((resolve, reject) => server.close((error) => error ? reject(error) : resolve())),
    };
}

test('desktop email registration opens CS while MC stays retired and joining requires a trusted game binding', async (t) => {
    const f = await fixture(); t.after(f.close);
    assert.equal((await f.request('/cs')).status, 303);
    assert.equal((await f.request('/mc.html')).status, 303);
    assert.equal((await f.request('/api/mc/info')).status, 401);
    const proof = await f.proof('new@example.com', 'register');
    const fields = { ...proof, age14: true, password: 'website-password', confirmPassword: 'website-password' };
    const created = await f.request('/api/account-auth/register', fields);
    assert.equal(created.status, 201);
    assert.match(created.headers.get('set-cookie')!, /HttpOnly/i);
    assert.equal(created.data.profile.hasSteamBinding, false);
    assert.equal(created.data.profile.email, fields.email);
    assert.equal(created.data.profile.loginName, undefined);
    const me = await f.request('/api/player-center/me', undefined, created.cookie);
    assert.equal(me.data.joinUnavailableReason, 'game_binding_required');
    const login = await f.request('/api/account-auth/login', { email: fields.email.toUpperCase(), password: fields.password });
    assert.equal(login.status, 200);
    assert.equal((await f.request('/api/account-auth/login', { loginName: f.service.findAccountByEmail(fields.email)!.loginName, password: fields.password })).status, 401);

    const desktop = await f.request('/api/desktop-auth/account-login', { email: fields.email, password: fields.password, deviceId: 'website-only-device' });
    assert.equal(desktop.status, 200);
    assert.equal((await f.service.authenticatePlayerCenterDeviceToken(desktop.data.deviceToken)).ok, true);
    assert.equal((await f.request('/cs', undefined, created.cookie)).status, 200);
    assert.equal((await f.request('/mc', undefined, created.cookie)).headers.get('location'), '/');
    const oldAddress = process.env.MC_SERVER_ADDRESS;
    try {
        process.env.MC_SERVER_ADDRESS = 'mc.example.org:25565';
        assert.equal((await f.request('/api/mc/info', undefined, created.cookie)).data.premiumOnly, true);
    } finally {
        if (oldAddress === undefined) delete process.env.MC_SERVER_ADDRESS;
        else process.env.MC_SERVER_ADDRESS = oldAddress;
    }
    assert.notEqual((await f.request('/pages/cs.html')).status, 200);
    assert.notEqual((await f.request('/cs%2ehtml')).status, 200);
    const denied = await f.request('/api/player-center/match/join', {}, created.cookie);
    assert.equal(denied.data.error, 'game_binding_required');
    assert.equal(f.service.listMemberships('fixture-match').length, 0);
    assert.equal((await f.request('/api/account-auth/register', fields)).data.error, 'email_code_invalid');
    f.gameTickets.set('BINDONCE', { steamId: '76561198000019901', name: 'Game Player' });
    const bound = await f.request('/api/player-center/account/steam', { code: 'BINDONCE', steamId: '76561198000019999' }, created.cookie);
    assert.equal(bound.status, 200);
    assert.equal(bound.data.profile.hasSteamBinding, true);
    assert.equal(f.service.findIdentityBySteamId('76561198000019999'), undefined);
    assert.equal((await f.request('/api/player-center/account/steam', { code: 'BINDONCE' }, created.cookie)).status, 400);
    assert.equal((await f.request('/api/player-center/match/join', {}, created.cookie)).status, 200);
    assert.equal(f.service.listMemberships('fixture-match').length, 1);
    await f.request('/mc', undefined, created.cookie);
    assert.equal(f.service.listMemberships('fixture-match').length, 1);
});

test('old account email binding preserves identity and password; email recovery revokes sessions and devices', async (t) => {
    const f = await fixture(); t.after(f.close);
    const old = await createTestLoginAccount(f.service, {
        steamId: '76561198000019902', nickname: 'Legacy Player', password: 'legacy-password',
    });
    const first = await f.sessions.create(old.identity.identityId, old.account.updatedAt);
    const other = await f.sessions.create(old.identity.identityId, old.account.updatedAt);
    const cookie = `caoren_player_center=${first.rawToken}`;
    const device = await f.service.issueDeviceToken(old.identity.identityId, 'old-device');
    f.gameTickets.set('ISSUEDBEFOREBIND', { steamId: '76561198000019902', name: 'Legacy Player' });
    const oldRecovery = await f.request('/api/account-recovery/game-code', { gameCode: 'ISSUEDBEFOREBIND' });
    assert.equal(oldRecovery.status, 410);
    assert.equal((await f.request('/api/account-email/code', { email: 'old@example.com', purpose: 'bind-email' })).status, 401);
    const proof = await f.proof('old@example.com', 'bind-email', cookie);
    const bound = await f.request('/api/player-center/account/email', { ...proof, currentPassword: old.password }, cookie);
    assert.equal(bound.status, 200);
    assert.equal(bound.data.profile.email, 'old@example.com');
    const staleRecovery = await f.request('/api/account-recovery/complete', {
        recoveryTicket: oldRecovery.data.recoveryTicket, newPassword: 'should-not-work', confirmPassword: 'should-not-work',
    });
    assert.equal(staleRecovery.data.error, 'endpoint_retired');
    await assert.rejects(f.service.completeAccountRecovery({ identityId: old.identity.identityId, newPassword: 'should-not-work' }), /use_email_recovery/);
    assert.equal(f.service.getLoginAccount(old.identity.identityId)!.loginName, old.account.loginName);
    assert.equal(f.service.findIdentityBySteamId('76561198000019902')!.identityId, old.identity.identityId);
    assert.equal((await f.service.authenticateLoginAccount({ loginName: old.account.loginName, password: old.password })).ok, true);
    assert.equal((await f.request('/api/player-center/me', undefined, cookie)).status, 200);
    assert.equal((await f.request('/api/player-center/me', undefined, `caoren_player_center=${other.rawToken}`)).status, 401);
    f.gameTickets.set('NOEMAILBYPASS', { steamId: '76561198000019902', name: 'Legacy Player' });
    assert.equal((await f.request('/api/account-recovery/game-code', { gameCode: 'NOEMAILBYPASS' })).data.error, 'endpoint_retired');
    f.now.value += 60_001;
    const reset = await f.proof('old@example.com', 'reset-password');
    const result = await f.request('/api/account-recovery/email', { ...reset, newPassword: 'new-password-123', confirmPassword: 'new-password-123' });
    assert.equal(result.status, 200);
    assert.equal((await f.request('/api/player-center/me', undefined, cookie)).status, 401);
    assert.equal((await f.service.authenticatePlayerCenterDeviceToken(device.rawToken)).reason, 'revoked');
    assert.equal((await f.service.authenticateLoginAccount({ loginName: old.account.loginName, password: old.password })).ok, false);
    assert.equal((await f.service.authenticateLoginAccount({ loginName: old.account.loginName, password: 'new-password-123' })).ok, true);
    assert.equal(Object.keys(f.store.snapshot().identities).length, 1);
    assert.ok(f.invalidations.length >= 2);
});

test('proof purposes, CS ownership conflicts, duplicate signup and cross-site writes are rejected', async (t) => {
    const f = await fixture(); t.after(f.close);
    const first = await f.service.registerVerifiedEmailAccount({ email: 'owner@example.com', loginName: 'Owner_Account', password: 'owner-password' });
    const second = await f.service.registerVerifiedEmailAccount({ email: 'other@example.com', loginName: 'Other_Account', password: 'other-password' });
    await f.service.bindVerifiedGameIdentity(first.identity.identityId, '76561198000019903', 'Owner');
    const session = await f.sessions.create(second.identity.identityId, second.account.updatedAt);
    const cookie = `caoren_player_center=${session.rawToken}`;
    f.gameTickets.set('CONFLICT', { steamId: '76561198000019903', name: 'Owner' });
    assert.equal((await f.request('/api/player-center/account/steam', { code: 'CONFLICT' }, cookie)).data.error, 'steam_identity_in_use');
    assert.equal(f.service.findIdentityBySteamId('76561198000019903')!.identityId, first.identity.identityId);
    const reset = await f.proof('owner@example.com', 'reset-password');
    const wrongPurpose = await f.request('/api/account-auth/register', { ...reset, age14: true, loginName: 'Attack_Player', password: 'attack-password', confirmPassword: 'attack-password' });
    assert.equal(wrongPurpose.data.error, 'email_code_invalid');
    assert.equal((await f.request('/api/account-email/code', { email: 'site@example.com', purpose: 'register' }, undefined, 'https://other.example')).status, 403);
    await assert.rejects(f.service.registerVerifiedEmailAccount({ email: 'owner@example.com', loginName: 'Unused_Name', password: 'test-password' }), /registration_unavailable/);
    const attempts = await Promise.allSettled([
        f.service.registerVerifiedEmailAccount({ email: 'race@example.com', loginName: 'Race_First', password: 'test-password' }),
        f.service.registerVerifiedEmailAccount({ email: 'race@example.com', loginName: 'Race_Second', password: 'test-password' }),
    ]);
    assert.equal(attempts.filter((item) => item.status === 'fulfilled').length, 1);
    assert.equal((await f.request('/api/steam-auth/web/start')).status, 404);
});


test('join availability reports binding, match phase, joined and block reasons; blocked nickname is released', async (t) => {
    const f = await fixture(); t.after(f.close);
    const first = await f.service.registerVerifiedEmailAccount({email:'availability@example.com',password:'test-password'});
    const issued = await f.sessions.create(first.identity.identityId, first.account.updatedAt);
    const cookie = `caoren_player_center=${issued.rawToken}`;
    const me = async () => (await f.request('/api/player-center/me', undefined, cookie)).data;
    assert.equal((await me()).joinUnavailableReason, 'game_binding_required');
    await f.service.bindVerifiedGameIdentity(first.identity.identityId, '76561198000019904', 'Shared Nick');
    assert.equal((await me()).joinUnavailableReason, null);
    f.matchSession.phase = 'CaptainSelection';
    assert.equal((await me()).joinUnavailableReason, 'match_started');
    f.matchSession.phase = 'Scoreboard';
    assert.equal((await me()).joinUnavailableReason, 'match_ended');
    f.matchSession.phase = 'Lobby';
    const joined = await f.service.joinPlayerCenterMatch(first.identity.identityId, f.matchSession.sessionId);
    assert.ok(joined.ok);
    assert.equal((await me()).joinUnavailableReason, 'already_joined');
    const second = await f.service.registerVerifiedEmailAccount({email:'availability2@example.com',password:'test-password'});
    await f.service.bindVerifiedGameIdentity(second.identity.identityId, '76561198000019905', 'Shared Nick');
    assert.equal((await f.service.joinPlayerCenterMatch(second.identity.identityId, f.matchSession.sessionId)).reason, 'nickname_in_use');
    if (!joined.ok) throw Error('unexpected join failure');
    await f.service.blockMembership(joined.membership.membershipId);
    assert.equal((await me()).joinUnavailableReason, 'blocked_for_session');
    assert.equal((await me()).joinAvailable, false);
    assert.equal((await f.service.joinPlayerCenterMatch(second.identity.identityId, f.matchSession.sessionId)).ok, true);
});

test('age declaration precedes registration mail and unlocks existing accounts without collecting birth dates', async t => {
    const f = await fixture(); t.after(f.close);
    const email = 'returning@example.com';
    for (const age14 of [undefined, false, 'true']) {
        assert.equal((await f.request('/api/account-email/code', { email, purpose: 'register', age14 })).status, 400);
        assert.equal((await f.request('/api/account-auth/register', { email, age14 })).status, 400);
    }
    assert.equal(f.sent.length, 0);
    const { account } = await f.service.registerVerifiedEmailAccount({ email, password: 'returning-password' });
    const issued = await f.sessions.create(account.identityId, account.updatedAt);
    const cookie = 'caoren_player_center=' + issued.rawToken;
    for (const roomPath of ['/api/player-center/desktop-room', '/api/player-center/room']) {
        const blocked = await f.request(roomPath, undefined, cookie);
        assert.equal(blocked.status, 403);
        assert.equal(blocked.data.error, 'age_confirmation_required');
    }
    assert.equal((await f.request('/api/player-center/account/age', { age14: true }, cookie)).status, 200);
    assert.equal((await f.request('/api/player-center/room', undefined, cookie)).status, 200);
    assert.equal((await f.request('/api/player-center/me', undefined, cookie)).data.profile.ageConfirmed, true);
    f.matchSession.players.guest = { playerId: 'guest', role: 'Player', name: '公开昵称', isReady: true, steamId: '76561198000000041', gameRole: 'Undercover' };
    const room = await f.request('/api/player-center/desktop-room', undefined, cookie);
    assert.equal(room.data.state.players.guest.name, '公开昵称');
    assert.equal(room.data.state.players.guest.gameRole, undefined);
    assert.equal(JSON.stringify(room.data).includes('76561198000000041'), false);
});

test('only the bound account can publish three HUD keys; the room does not expose them', async t => {
    const f = await fixture(); t.after(f.close);
    const steamId = '76561198000000651';
    const { account } = await createTestLoginAccount(f.service, { steamId, nickname: 'Player A' });
    const session = await f.sessions.create(account.identityId, account.updatedAt);
    const cookie = 'caoren_player_center=' + session.rawToken;
    const route = '/api/player-center/desktop-room/skill-keys';
    const keys = ['MOUSE5', 'N', 'KP_1'];
    assert.equal((await f.request(route, { steamId, keys })).status, 401);
    assert.equal((await f.request(route, { steamId: '76561198000000652', keys }, cookie)).status, 403);
    for (const bad of [['K', 'K', ''], ['A'], ['+use', null, ''], ['MOUSE1', null, null], ['A;quit', 'B', 'C']]) {
        assert.equal((await f.request(route, { steamId, keys: bad }, cookie)).status, 400);
    }
    assert.equal((await f.request(route, { steamId, keys }, cookie)).status, 200);
    const forPlayer = () => profileHeartbeat(f.matchSession as any, [steamId], f.service)?.skillKeys;
    assert.deepEqual(forPlayer(), { [steamId]: keys });
    assert.equal(profileHeartbeat(f.matchSession as any, [], f.service)?.skillKeys, undefined);
    assert.doesNotMatch((await f.request('/api/player-center/room', undefined, cookie)).text, /skillKeys|MOUSE5/);
    assert.equal((await f.request(route, { steamId, keys: null }, cookie)).status, 200);
    assert.equal(forPlayer(), undefined);
});

test('forgetting a device revokes its rotations and sessions while retaining another computer', async t => {
    const f = await fixture(); t.after(f.close);
    const { account } = await createTestLoginAccount(f.service, { steamId: '76561198000000651', nickname: 'Player A' });
    const first = await f.service.issueDeviceToken(account.identityId, 'one');
    const second = await f.service.issueDeviceToken(account.identityId, 'two');
    const rotated = await f.service.beginDeviceTokenRotation(first.rawToken);
    assert.ok(rotated.ok);
    const open = async (token: string) => 'caoren_player_center=' + (await f.sessions.create(account.identityId, account.updatedAt, token)).rawToken;
    const firstCookie = await open(first.tokenId), secondCookie = await open(second.tokenId);
    const devices = (await f.request('/api/player-center/devices', undefined, firstCookie)).data.devices;
    assert.equal(devices.length, 2);
    assert.equal(JSON.stringify(devices).includes(first.rawToken), false);
    const id = devices.find((d: any) => d.current).id;
    assert.equal((await f.request('/api/player-center/devices/forget', { id }, secondCookie)).status, 200);
    assert.equal((await f.request('/api/player-center/me', undefined, firstCookie)).status, 401);
    assert.equal((await f.request('/api/player-center/me', undefined, secondCookie)).status, 200);
    assert.equal((await f.service.authenticatePlayerCenterDeviceToken(rotated.rawToken)).ok, false);
});

test('confirmed erasure survives restoration of the previous database and preserves other accounts', async t => {
    const f = await fixture(); t.after(f.close);
    const owner = await createTestLoginAccount(f.service, { steamId: '76561198000000652', nickname: 'Erase me' });
    const other = await createTestLoginAccount(f.service, { steamId: '76561198000000653', nickname: 'Keep me' });
    const token = await f.service.issueDeviceToken(owner.account.identityId, 'one');
    const backup = fs.readFileSync(f.store.filePath);
    const issued = await f.sessions.create(owner.account.identityId, owner.account.updatedAt);
    const cookie = 'caoren_player_center=' + issued.rawToken;
    const url = '/api/player-center/account/erase';
    assert.equal((await f.request(url, { password: owner.password }, cookie)).status, 400);
    assert.notEqual((await f.request(url, { password: 'incorrect', confirm: true }, cookie)).status, 200);
    assert.equal((await f.request(url, { password: owner.password, confirm: true }, cookie)).status, 200);
    assert.equal((await f.request('/api/player-center/me', undefined, cookie)).status, 401);
    assert.equal((await f.service.authenticatePlayerCenterDeviceToken(token.rawToken)).ok, false);
    for (const target of [f.store.filePath, f.store.previousPath]) {
        assert.equal(fs.readFileSync(target, 'utf8').includes(owner.account.identityId), false);
        fs.writeFileSync(target, backup);
    }
    const restored = new IdentityStore(f.store.filePath);
    await restored.load();
    assert.equal(restored.snapshot().accounts[owner.account.identityId], undefined);
    assert.ok(restored.snapshot().accounts[other.account.identityId]);
    assert.equal(fs.readFileSync(restored.previousPath, 'utf8').includes(owner.account.identityId), false);
});
