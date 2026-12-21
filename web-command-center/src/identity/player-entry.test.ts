import { PLAYER_CENTER_COOKIE } from './session-cookies';
import assert from 'node:assert/strict';
import { once } from 'node:events';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { AddressInfo } from 'node:net';
import path from 'node:path';
import test, { TestContext } from 'node:test';
import express from 'express';
import { createInitialSession } from '../session-manager';
import { buildSessionSnapshotPayload, deserializeSessionSnapshot } from '../session-persistence';
import { v1333ConsumeGameLoginTicket, v1333IssueGameLoginCode } from '../v1333-game-login';
import { registerIdentityAuthRoutes } from './auth-routes';
import { registerSteamAuthRoutes } from './steam-auth-routes';
import { EphemeralTicketService, PlayerCenterBootstrapTicket } from './auth-core';
import { LobbyIdentityService } from './identity-service';
import { IdentityStore } from './identity-store';
import { PlayerCenterSessionStore } from './player-center-session-store';
import { attachMembershipToSession } from './session-integration';
import { isVerifiedSteamIdentity, verifiedSteamIds } from './identity-types';
import { arrived, canConfirmSeat, keysForMatch, recordArrivals } from './desktop-play';
import { cleanRoomName, restoreRoomNames } from './room-names';
import { resolvePlayerCenterSkinActor } from '../weaponpaints/socket-api';
import { profileHeartbeat } from './game-profile-sync';
import { QuickPlayAccess } from '../quick-play';

const first = '76561198000005901';
const second = '76561198000005902';
const third = '76561198000005903';
const origin = 'https://cup.example';
const login = '/api/account-auth/game-login';
const session = '/api/player-center/session';

async function fixture(t: TestContext) {
    const folder = await mkdtemp(path.join(tmpdir(), 'cup-identity-'));
    t.after(() => rm(folder, { recursive: true, force: true }));
    const store = new IdentityStore(path.join(folder, 'identity.json'));
    const sessions = new PlayerCenterSessionStore(path.join(folder, 'session.json'));
    await Promise.all([store.load(), sessions.load()]);
    const service = new LobbyIdentityService(store);
    const room = createInitialSession();
    const app = express();
    app.set('trust proxy', 'loopback');
    app.use(express.json());
    app.use((req, _res, next) => { req.headers.host = 'cup.example'; next(); });
    const bootstrapTickets = new EphemeralTicketService<PlayerCenterBootstrapTicket>();
    registerSteamAuthRoutes(app, { service, sessions, bootstrapTickets, publicBaseUrl: origin, webOnly: true, verify: async () => first });
    registerIdentityAuthRoutes(app, {
        service, playerCenterSessionStore: sessions, getSession: () => room, playerCenterBootstrapTickets: bootstrapTickets,
        consumeGameLoginTicket: v1333ConsumeGameLoginTicket,
        onPlayerCenterMatchJoined: m => { attachMembershipToSession(room, m); },
        desktopRoomActions: {
            quickPlay: new QuickPlayAccess(path.join(folder, 'quick-play.json')),
            publish() {}, start: () => false, changeMode() {},
        },
    });
    const server = app.listen(0, '127.0.0.1');
    t.after(() => new Promise<void>(resolve => server.close(() => resolve())));
    await once(server, 'listening');
    const url = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    async function call(route: string, body?: object, cookie = '', requestOrigin = origin) {
        const response = await fetch(url + route, {
            method: body ? 'POST' : 'GET', redirect: 'manual',
            headers: { 'content-type': 'application/json', 'x-forwarded-proto': 'https', origin: requestOrigin,
                'user-agent': 'Electron/36 CaorenCupDesktopClient/2.8.8', 'x-caoren-desktop-version': '2.8.8', cookie },
            body: body && JSON.stringify(body),
        });
        const data = response.headers.get('content-type')?.includes('application/json') ? await response.json() : {};
        return { status: response.status, data, location: response.headers.get('location'),
            cookie: response.headers.getSetCookie().map(value => value.split(';')[0])
                .find(value => value.startsWith(PLAYER_CENTER_COOKIE + '=')) || response.headers.get('set-cookie')?.split(';')[0] };
    }
    const register = (email: string) => service.registerVerifiedEmailAccount({ email, password: 'safe-test-password', age14: true });
    return { store, service, sessions, room, call, register };
}

test('only an authenticated desktop administrator can switch quick play, even before entering a room', async t => {
    const { call, register, room, sessions, store } = await fixture(t);
    const host = await register('admin@example.org');
    const guest = await register('guest@example.org');
    const old = process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
    t.after(() => {
        if (old === undefined) delete process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
        else process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = old;
    });
    process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = host.identity.identityId;
    const cookie = async (user: typeof host, playerOnly = false) => PLAYER_CENTER_COOKIE + '=' +
        (await sessions.create(user.identity.identityId, user.account.updatedAt, undefined, playerOnly)).rawToken;
    const route = '/api/player-center/desktop-room/quick-play';
    const request = { open: true, revision: 0, identityId: host.identity.identityId };
    const auth = await cookie(host);
    assert.equal((await call(route, request)).status, 401);
    assert.equal((await call(route, request, await cookie(host, true))).status, 403);
    assert.equal((await call(route, request, await cookie(guest))).status, 403);
    assert.equal((await call(route, { ...request, identityId: guest.identity.identityId }, await cookie(guest))).status, 403);
    assert.equal((await call(route, request, auth, 'https://other.example')).status, 403);
    assert.equal((await call(route, { ...request, open: 'false' }, auth)).status, 400);
    const results = await Promise.all([call(route, request, auth), call(route, request, auth)]);
    assert.deepEqual(results.map(r => r.status).sort(), [200, 409]);
    for (const r of results) assert.equal(r.data.quickPlayOpen, true);
    const reload = () => new QuickPlayAccess(path.join(path.dirname(store.filePath), 'quick-play.json')).snapshot();
    assert.deepEqual(reload(), { quickPlayOpen: true, quickPlayRevision: 1 });
    assert.equal((await call(route, { ...request, open: false, revision: 1 }, auth)).status, 200);
    assert.equal((await call(route, request, auth)).status, 409);
    assert.deepEqual(reload(), { quickPlayOpen: false, quickPlayRevision: 2 });
    assert.deepEqual(room.players, {});
});

test('CS2 login and binding tickets have disjoint purposes, one consumer and a player-only bootstrap', async t => {
    const { call, register, service, store, sessions } = await fixture(t);
    const original = await register('before@example.com');
    const id = original.identity.identityId;
    await service.linkVerifiedSteamIdentity(id, first);
    const bind = v1333IssueGameLoginCode(first, 'name');
    const ticket = v1333IssueGameLoginCode(first, 'name', 'login');
    assert.equal((await call(login, { code: bind.code })).status, 401);
    assert.equal(v1333ConsumeGameLoginTicket(ticket.code, 'bind'), undefined);
    assert.equal((await call(login, { code: ticket.code }, '', 'https://other.example')).status, 403);
    const attempts = await Promise.all([call(login, { code: ticket.code }), call(login, { code: ticket.code })]);
    assert.deepEqual(attempts.map(a => a.status).sort(), [200, 401]);
    const bootstrap = attempts.find(a => a.status === 200)!.data;
    assert.equal(bootstrap.deviceToken, undefined);
    const entered = await call(session, bootstrap);
    assert.equal(entered.status, 200);
    const active = await sessions.use(decodeURIComponent(entered.cookie.split('=')[1]));
    assert.equal(active.identityId, id);
    assert.equal(active.playerOnly, true);
    assert.equal((await call(session, bootstrap)).status, 401);
    assert.equal((await call('/api/player-center/account/steam', { code: bind.code }, entered.cookie)).status, 200);
    assert.equal(v1333ConsumeGameLoginTicket(bind.code), undefined);
    assert.equal(Object.keys(store.snapshot().accounts).length, 1);
    assert.deepEqual(store.snapshot().deviceTokens, {});
    const expired = v1333IssueGameLoginCode(first, 'name', 'login');
    expired.expiresAt = Date.now() - 1;
    assert.equal((await call(login, expired)).status, 401);
    await service.setLoginAccountEnabled(id, false);
    assert.equal((await call(login, v1333IssueGameLoginCode(first, 'name', 'login'))).status, 403);
});

test('web-first identity survives verified desktop registration, history, skin key, reload and stale session checks', async t => {
    const { call, store, service, register, room, sessions } = await fixture(t);
    const loginResult = await call(login, v1333IssueGameLoginCode(first, 'Web player', 'login'));
    assert.equal(loginResult.status, 200);
    const web = await call(session, loginResult.data);
    assert.equal(web.status, 200);
    const original = service.findIdentityBySteamId(first)!;
    assert.equal(service.getLoginAccount(original.identityId).passwordState, 'steam_only');
    assert.equal((await call('/api/player-center/match/join', {}, web.cookie)).status, 403);
    assert.equal((await call('/api/player-center/account/age', { age14: true }, web.cookie)).status, 200);
    const current = await sessions.use(decodeURIComponent(web.cookie.split('=')[1]));
    const actor = await resolvePlayerCenterSkinActor({
        service, sessionStore: sessions, requestedSteamId: first,
        socketData: { identityId: original.identityId, playerCenterSessionId: current.sessionId },
    });
    assert.equal(actor.targetSteamId, first);
    const joined = await service.joinPlayerCenterMatch(original.identityId, room.sessionId);
    assert.ok(joined.ok);
    const desktop = await register('later@example.com');
    const owner = desktop.identity.identityId;
    await assert.rejects(service.claimDesktopSteam(owner, desktop.account.updatedAt, first), /steam_identity_in_use/);
    await assert.rejects(service.linkVerifiedSteamIdentity(owner, first), /steam_profile_in_room/);
    await service.leaveMembership(joined.membership.membershipId);
    const merged = await service.linkVerifiedSteamIdentity(owner, first);
    assert.equal(merged.playerProfileId, original.identityId);
    assert.equal(merged.displayName, 'Web player');
    assert.equal((await call('/api/player-center/me', undefined, web.cookie)).status, 401);
    const restored = new IdentityStore(store.filePath);
    await restored.load();
    const after = new LobbyIdentityService(restored);
    assert.equal(after.getMembership(joined.membership.membershipId).identityId, owner);
    assert.equal((await after.findOrCreateSteamAccount(first, {})).identity.identityId, owner);
    assert.equal(Object.keys(restored.snapshot().accounts).length, 1);
    assert.equal((await after.authenticateLoginAccount({ email: 'later@example.com', password: 'safe-test-password' })).ok, true);
    const previous = process.env.CAOREN_SKIN_GROUPS;
    process.env.CAOREN_SKIN_GROUPS = '1';
    try { assert.equal(profileHeartbeat(room, [first], after).skinAccounts[first], original.identityId); }
    finally {
        if (previous === undefined) delete process.env.CAOREN_SKIN_GROUPS;
        else process.env.CAOREN_SKIN_GROUPS = previous;
    }
});

test('official web fallback validates the flow cookie and cannot issue a desktop device', async t => {
    const { call, service } = await fixture(t);
    const start = await call('/api/steam-auth/web/start');
    const callback = new URL(new URL(start.location).searchParams.get('openid.return_to'));
    const url = callback.pathname + callback.search;
    assert.match((await call(url)).location, /invalid/);
    const authorized = await call(url, undefined, start.cookie);
    assert.equal(authorized.location, '/login');
    const cookies = authorized.cookie;
    assert.ok(cookies.startsWith(PLAYER_CENTER_COOKIE + '='));
    assert.equal((await call('/api/player-center/me', undefined, cookies)).status, 200);
    assert.ok(isVerifiedSteamIdentity(service.findIdentityBySteamId(first), first));
    assert.match((await call(url, undefined, start.cookie)).location, /expired/);
    assert.equal((await call('/api/steam-auth/desktop/start', {})).status, 404);
});

test('local declaration cannot log in, recover, reuse, open old archives or cross a match boundary', async t => {
    const { service, store, register, room, call } = await fixture(t);
    const accounts = await Promise.all([register('a@example.com'), register('b@example.com')]);
    const results = await Promise.allSettled(accounts.map(a => service.claimDesktopSteam(a.identity.identityId, a.account.updatedAt, first)));
    assert.equal(results.filter(r => r.status === 'fulfilled').length, 1);
    const winner = accounts[results.findIndex(r => r.status === 'fulfilled')];
    const id = winner.identity.identityId;
    await service.claimDesktopSteam(id, winner.account.updatedAt, first);
    assert.deepEqual(service.getIdentity(id).desktopSteamIds, [first]);
    assert.deepEqual(verifiedSteamIds(service.getIdentity(id)), []);
    assert.equal(service.findIdentityBySteamId(first), undefined);
    assert.equal(service.gameAccountIds([first])[first], null);
    assert.equal((await call(login, v1333IssueGameLoginCode(first, 'local', 'login'))).status, 409);
    assert.equal((await service.joinPlayerCenterMatch(id, room.sessionId, false, first)).ok, false);
    const joined = await service.joinPlayerCenterMatch(id, room.sessionId, false, first, true);
    assert.ok(joined.ok);
    assert.equal(joined.membership.trustedSteamId, undefined);
    const seat = attachMembershipToSession(room, joined.membership);
    seat.rosterTeam = 'A';
    room.desktopFormalRoom = true;
    room.matchId = 'match-A';
    room.formalServer = { matchId: room.matchId } as any;
    const ready = { seatId: seat.playerId, connected: true, onExpectedSide: false };
    room.matchRuntime = { matchId: room.matchId, readySeats: [ready] } as any;
    const heartbeat = (match: string, fresh = true) =>
        recordArrivals(store, room, match, service.checkCsBindings([first]), fresh);
    assert.equal(heartbeat('other')[first], false);
    assert.equal(heartbeat(room.matchId)[first], true);
    assert.ok(!arrived(room, seat));
    assert.equal(canConfirmSeat(room, seat, service.getIdentity(id)), false);
    ready.onExpectedSide = true;
    heartbeat(room.matchId, false);
    assert.ok(!arrived(room, seat));
    assert.equal(canConfirmSeat(room, seat, service.getIdentity(id)), false);
    assert.deepEqual(service.archiveKeys(id), []);
    heartbeat(room.matchId);
    await store.flush();
    assert.ok(arrived(room, seat));
    assert.equal(canConfirmSeat(room, seat, service.getIdentity(id)), true);
    assert.equal(canConfirmSeat(room, seat, undefined), false);
    ready.connected = false;
    assert.equal(canConfirmSeat(room, seat, service.getIdentity(id)), false);
    ready.connected = true;
    const keys = service.archiveKeys(id);
    assert.ok(keysForMatch(keys, room.matchId).has(first));
    assert.ok(!keysForMatch(keys, 'older').has(first));
    room.matchId = 'next';
    assert.ok(!arrived(room, seat));
    assert.equal(canConfirmSeat(room, seat, service.getIdentity(id)), false);
    await service.linkVerifiedSteamIdentity(id, first);
    assert.deepEqual(service.getIdentity(id).desktopSteamIds, []);
    assert.deepEqual(verifiedSteamIds(service.getIdentity(id)), [first]);
});

test('same-name seats are unique, stable on restart, independent of host privileges and retain readiness', async t => {
    const { service, register, room, store } = await fixture(t);
    const users = await Promise.all([register('same1@example.com'), register('same2@example.com')]);
    const [a, b] = users.map(u => u.identity.identityId);
    await service.linkVerifiedSteamIdentity(a, second);
    await service.linkVerifiedSteamIdentity(b, third);
    const join = async (id: string, steamId: string) => {
        const result = await service.joinPlayerCenterMatch(id, room.sessionId, false, steamId);
        assert.ok(result.ok);
        return attachMembershipToSession(room, result.membership);
    };
    const [left, right] = await Promise.all([join(a, second), join(b, third)]);
    left.lobbyReady = right.lobbyReady = 'self';
    room.players.host = { ...left, role: 'Admin', playerId: 'host', membershipId: undefined };
    room.desktopFormalRoom = true;
    assert.equal((await join(a, second)).playerId, left.playerId);
    await restoreRoomNames(room, store);
    assert.equal(room.players.host.name, left.name);
    assert.equal(Object.values(room.players).filter(p => p.role === 'Player' && p.lobbyReady).length, 2);
    assert.deepEqual([left.name, right.name].sort(), ['玩家', '玩家 (2)']);
    assert.equal(service.getIdentity(b).displayName, '玩家');
    assert.equal(cleanRoomName(' \u0000<x>\u200d '), 'x');
    assert.equal(Array.from(cleanRoomName('名'.repeat(40))).length, 32);
});

test('opt-in desktop shortcut is scoped to age-confirmed sessions and only accepts the selected account for play', async t => {
    const settings = ['CAOREN_DESKTOP_PLAY', 'STEAM_BINDING_ORIGIN', 'CAOREN_ROOM_ADMIN_IDENTITY_IDS'];
    const old = settings.map(key => process.env[key]);
    t.after(() => settings.forEach((key, index) => {
        if (old[index] === undefined) delete process.env[key];
        else process.env[key] = old[index];
    }));
    process.env.CAOREN_DESKTOP_PLAY = '1';
    process.env.STEAM_BINDING_ORIGIN = origin;
    const { call, register, room, service, sessions, store } = await fixture(t);
    const host = await register('host@example.com');
    const guest = await register('guest@example.com');
    const young = await service.registerVerifiedEmailAccount({ email: 'before-consent@example.com', password: 'test-password' });
    process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = host.identity.identityId;
    const cookie = async (a: typeof host, playerOnly = false) => PLAYER_CENTER_COOKIE + '=' +
        (await sessions.create(a.identity.identityId, a.account.updatedAt, undefined, playerOnly)).rawToken;
    const hostCookie = await cookie(host);
    const guestCookie = await cookie(guest);
    const webCookie = await cookie(host, true);
    const prefix = '/api/player-center/desktop-room';
    const binding = '/api/player-center/steam-binding';
    const claim = (c: string, steamId: string) => call(binding + '/start', { steamId }, c);
    assert.equal((await claim('', first)).status, 401);
    assert.equal((await claim(webCookie, first)).status, 403);
    assert.equal((await claim(await cookie(young), first)).status, 403);
    assert.equal((await claim(hostCookie, '76561197960265728')).status, 400);
    assert.equal((await claim(hostCookie, first)).data.alreadyBound, true);
    assert.equal((await claim(hostCookie, first)).data.source, 'desktop');
    assert.equal((await claim(guestCookie, first)).status, 409);
    assert.deepEqual((await call(binding, undefined, hostCookie)).data.steamIds, [first]);
    for (const path of [prefix, prefix + '/account']) {
        const before = await call(path, undefined, hostCookie);
        assert.deepEqual(before.data.boundSteamIds, [first]);
        assert.deepEqual(before.data.verifiedSteamIds, []);
        assert.deepEqual(before.data.profileSteamIds, [first]);
        assert.deepEqual(before.data.linkedSteamIds, []);
    }
    const before = await call('/api/player-center/me', undefined, hostCookie);
    assert.equal(before.data.profile.hasVerifiedSteamBinding, false);
    assert.equal(before.data.profile.hasPendingDesktopBinding, true);
    assert.deepEqual((await call(binding, undefined, webCookie)).data.steamIds, []);
    assert.equal((await call('/api/player-center/me', undefined, webCookie)).data.profile.hasSteamBinding, false);
    assert.equal((await call(prefix + '/skill-keys', { steamId: first, keys: ['q', 'w', 'e'] }, hostCookie)).status, 400);
    assert.equal((await call(prefix + '/skill-keys', { steamId: first, keys: ['Q', 'W', 'E'] }, hostCookie)).status, 200);
    assert.equal((await call(prefix + '/skill-keys', { steamId: first, keys: ['Q', 'W', 'E'] }, webCookie)).status, 403);
    assert.equal((await call(prefix + '/steam-avatar', { steamId: first }, webCookie)).status, 403);
    assert.ok((await call(binding + '/start', { mode: 'browser' }, webCookie)).data.authUrl);
    await service.linkVerifiedSteamIdentity(guest.identity.identityId, second);
    await service.findOrCreateSteamAccount(third, {});
    const proof = await claim(hostCookie, third);
    assert.equal(proof.data.authUrl, undefined);
    assert.equal(proof.data.pendingProfile, true);
    assert.equal((await call(prefix + '/account', undefined, hostCookie)).data.pendingProfileSteamId, third);
    const join = (as: string, steamId: string, c: string) =>
        call(prefix + '/join', { sessionId: room.sessionId, as, steamId }, c);
    assert.equal((await join('admin', first, webCookie)).status, 409);
    assert.equal((await join('admin', second, guestCookie)).status, 403);
    assert.equal((await join('admin', first, hostCookie)).status, 200);
    assert.equal((await join('player', first, hostCookie)).status, 200);
    assert.equal((await join('player', second, guestCookie)).status, 200);
    const ready = (steamId: string, c: string) =>
        call(prefix + '/action', { action: 'ready', ready: true, sessionId: room.sessionId, steamId }, c);
    assert.equal((await ready(first, hostCookie)).status, 200);
    assert.equal((await ready(second, guestCookie)).status, 200);
    assert.equal((await join('player', first, hostCookie)).status, 200);
    const reloadedRoom = deserializeSessionSnapshot(JSON.parse(JSON.stringify(buildSessionSnapshotPayload(room))));
    const restored = new IdentityStore(store.filePath);
    await restored.load();
    assert.ok(reloadedRoom && await restoreRoomNames(reloadedRoom, restored));
    const seats = Object.values(reloadedRoom.players);
    assert.equal(seats.filter(p => p.role === 'Admin').length, 1);
    assert.equal(seats.filter(p => p.role === 'Player' && p.lobbyReady).length, 2);
    assert.equal(new Set(seats.filter(p => p.role === 'Player').map(p => p.name)).size, 2);
    assert.equal((await call(prefix + '/action', { action: 'game-ready', steamId: first, sessionId: room.sessionId }, hostCookie)).status, 409);
    assert.deepEqual(restored.record('identities', host.identity.identityId).desktopSteamIds, [first]);
    const bind = async (id: string) => call('/api/player-center/account/steam', {
        code: v1333IssueGameLoginCode(id, 'owner', 'bind').code,
    }, hostCookie);
    assert.equal((await bind(first)).status, 200);
    assert.equal((await bind(first)).status, 200);
    const extra = '76561198000005908';
    assert.equal((await claim(hostCookie, extra)).status, 200);
    assert.equal((await bind(extra)).status, 200);
    for (const path of [prefix, prefix + '/account']) {
        const after = await call(path, undefined, hostCookie);
        assert.deepEqual(after.data.boundSteamIds, [first, extra]);
        assert.deepEqual(after.data.verifiedSteamIds, [first, extra]);
    }
    const after = await call('/api/player-center/me', undefined, hostCookie);
    assert.equal(after.data.profile.hasVerifiedSteamBinding, true);
    assert.equal(after.data.profile.hasPendingDesktopBinding, true); // Third ID is still awaiting its own arrival.
    assert.equal(after.data.profile.hasLinkedSteamProfile, true);
    const keys = ['Z', 'S', 'SPACE'];
    assert.equal((await call(prefix + '/skill-keys', { steamId: first, keys }, hostCookie)).status, 200);
    assert.deepEqual(profileHeartbeat(room, [first, second], service).skillKeys, { [first]: keys });
    assert.equal((await call(prefix + '/skill-keys', { steamId: first, keys }, guestCookie)).status, 403);
    assert.equal((await call(prefix + '/skill-keys', { steamId: first, keys: null }, hostCookie)).status, 200);
    assert.equal(profileHeartbeat(room, [first], service).skillKeys, undefined);
    assert.equal(service.getIdentity(host.identity.identityId).steamId, first);
    assert.equal((await call(prefix, undefined, hostCookie)).data.selectedSteamId, first);
    assert.equal((await join('player', extra, hostCookie)).status, 409);
    assert.equal((await bind(second)).status, 409);
    const leaveSeat = {
        sessionId: room.sessionId, matchId: room.matchId,
        playerId: (await call(prefix, undefined, hostCookie)).data.playerId,
    };
    const leave = '/api/player-center/room/leave';
    assert.equal((await call(leave, leaveSeat, guestCookie)).status, 409);
    assert.equal((await call(leave, { ...leaveSeat, sessionId: 'old' }, hostCookie)).status, 409);
    assert.equal((await call(leave, leaveSeat, hostCookie)).status, 200);
    assert.equal((await call(leave, leaveSeat, hostCookie)).status, 409);
    assert.equal((await service.setLoginAccountEnabled(guest.identity.identityId, false)).identity.identityId, guest.identity.identityId);
    assert.equal((await claim(guestCookie, third)).status, 401);
});

test('Steam display labels fall back safely, keep custom names and deduplicate concurrent fetches', async t => {
    const { register, service, room } = await fixture(t);
    const old = process.env.CAOREN_STEAM_ROOM_NAMES;
    process.env.CAOREN_STEAM_ROOM_NAMES = '1';
    t.after(() => {
        if (old === undefined) delete process.env.CAOREN_STEAM_ROOM_NAMES;
        else process.env.CAOREN_STEAM_ROOM_NAMES = old;
    });
    const ids = ['76561198000005121', '76561198000005122', '76561198000005123', '76561198000005124'];
    const accounts = await Promise.all(ids.map((_, i) => register('room' + i + '@example.com')));
    let reads = 0;
    t.mock.method(globalThis, 'fetch', async (url: string) => {
        reads++;
        const id = ids.find(id => url.includes(id));
        if (id === ids[2]) throw new Error('offline');
        return new Response('<steamID64>' + id + '</steamID64><steamID><![CDATA[同名]]></steamID>');
    });
    for (const [i, user] of accounts.entries()) await service.linkVerifiedSteamIdentity(user.identity.identityId, ids[i]);
    const last = accounts[3].identity.identityId;
    await service.updateDesktopProfile(last, '自定义');
    const join = (i: number) => service.joinPlayerCenterMatch(accounts[i].identity.identityId, room.sessionId, false, ids[i]);
    const [a, again] = await Promise.all([join(0), join(0)]);
    assert.equal(a.membership.membershipId, again.membership.membershipId);
    assert.equal(a.membership.nickname, '同名');
    assert.equal((await join(1)).membership.nickname, '同名 (2)');
    assert.equal((await join(2)).membership.nickname, '玩家');
    assert.equal((await join(3)).membership.nickname, '自定义');
    assert.equal(reads, 3);
    assert.equal(service.getIdentity(accounts[1].identity.identityId).displayName, '玩家');
});
