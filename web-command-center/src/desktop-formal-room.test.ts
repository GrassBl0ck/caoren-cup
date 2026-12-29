import assert from 'node:assert/strict';
import { once } from 'node:events';
import { tmpdir } from 'node:os';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import express from 'express';
import { canStartDesktopRoom, ForceRoomReady, loadDesktopRoomAdmins, roomActionReminder } from './desktop-formal-room';
import { registerDesktopRoomRoutes } from './identity/desktop-room-routes';
import { formalServerLifecycle } from './formal-server-lifecycle';
import { LobbyIdentityService } from './identity/identity-service';
import { IdentityStore } from './identity/identity-store';
import { attachMembershipToSession } from './identity/session-integration';
import { createTestLoginAccount } from './identity/test-account-helper';
import { createInitialSession } from './session-manager';
import { GamePhase } from './types';

test('desktop settings reset requires the current host, mode, version, seat and lobby', async t => {
    const prior = process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
    process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = 'host';
    t.after(() => {
        if (prior === undefined) delete process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
        else process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = prior;
    });
    const room = createInitialSession();
    const steamId = '76561198000000952';
    room.players.admin = { playerId: 'admin', identityId: 'host', steamId, name: '主持', role: 'Admin', isReady: true };
    room.matchOptions.gameModeId = 'chaos';
    room.matchOptions.entertainmentVersion = 'current';
    room.availableGameModes = ['chaos', 'random'];
    const calls: unknown[][] = [];
    let action: Function;
    const app = { get() {}, post(paths: string[], ...handlers: Function[]) {
        if (Array.isArray(paths) && paths[0].endsWith('/action')) action = handlers.at(-1)!;
    } };
    registerDesktopRoomRoutes(app as any, {
        service: { getIdentity: () => ({ steamId, gameBoundAt: 1 }) } as any,
        authenticate: async req => ({ identityId: req.body.viewer }),
        getSession: () => room, changeMode: (...args) => { calls.push(args); return { success: true }; },
        issuePlayerSocketTicket: () => ({}), sameOrigin() {}, onPlayerJoined() {}, publish() {}, start: () => false,
    });
    const submit = async (values = {}, channel = 'desktop-room') => {
        const res = { code: 200, status(code: number) { this.code = code; return this; }, json() {} };
        await action({ path: '/api/player-center/' + channel + '/action', headers: { 'x-caoren-desktop-version': '2.9.2' },
            body: { viewer: 'host', action: 'reset-mode-settings', modeId: 'chaos', settingsVersion: 'current',
                sessionId: room.sessionId, phase: room.phase, steamId, ...values } }, res);
        return res.code;
    };
    assert.equal(await submit({ viewer: 'player' }), 403);
    assert.equal(await submit({}, 'room'), 403);
    assert.equal(await submit({ modeId: 'random' }), 409);
    assert.equal(await submit({ settingsVersion: 'stale' }), 409);
    const form = { action: 'configure-mode', cvarOverrides: { css_chaos_interval: '4' } };
    assert.equal(await submit({ ...form, settingsVersion: undefined }), 409);
    assert.equal(await submit({ ...form, settingsVersion: 'stale' }), 409);
    assert.equal(await submit({ cvarOverrides: {} }), 400);
    room.phase = GamePhase.PreGameSetup;
    assert.equal(await submit(), 409);
    room.phase = GamePhase.Lobby;
    assert.deepEqual(calls, []);
    assert.equal(await submit(), 200);
    assert.deepEqual(calls, [['chaos', undefined, { resetSettings: true, settingsVersion: 'current' }]]);
    assert.equal(await submit(form), 200);
    assert.deepEqual(calls[1], ['chaos', form.cvarOverrides, { settingsVersion: 'current' }]);
    delete room.matchOptions.entertainmentVersion;
    assert.equal(await submit({ ...form, settingsVersion: undefined }), 200);
    assert.equal(await submit({ ...form, settingsVersion: 'current' }), 409);
});

test('room reminders identify only a pending action for that participant and stable voting turns', () => {
    const room = createInitialSession();
    const player = room.players.p = { playerId: 'p', role: 'Player', name: 'P', rosterTeam: 'A', isReady: false };
    const other = room.players.q = { playerId: 'q', role: 'Player', name: 'Q', rosterTeam: 'B', isReady: false };
    room.phase = GamePhase.MapBan;
    room.mapVote = { team: 'A', votes: {}, timeoutAt: 400 };
    const firstTurn = roomActionReminder(room, player, 100);
    assert.ok(firstTurn);
    assert.equal(roomActionReminder(room, other, 100), undefined);
    assert.equal(roomActionReminder(room, undefined, 100), undefined);
    room.mapVote.timeoutAt = 500;
    assert.equal(roomActionReminder(room, player, 100), firstTurn);
    room.mapVote.votes.p = 'Nuke';
    assert.equal(roomActionReminder(room, player, 100), undefined);
    room.mapVote.votes = {};
    room.bannedMaps.push('Dust II');
    assert.notEqual(roomActionReminder(room, player, 100), firstTurn);
    assert.equal(roomActionReminder(room, player, 501), undefined);
    room.phase = GamePhase.PlayerDraft;
    room.captains.A = 'p';
    room.draftCaptainsActive = true;
    room.draftOrder = ['A', 'A', 'B'];
    room.draftIndex = 0;
    const draftBatch = roomActionReminder(room, player, 100);
    assert.ok(draftBatch);
    room.draftIndex = 1;
    assert.equal(roomActionReminder(room, player, 100), draftBatch);
    room.draftIndex = 2;
    assert.equal(roomActionReminder(room, player, 100), undefined);
});

test('admin email file grants only an enabled, verified account and an empty list grants nobody access', async (t) => {
    const dir = await mkdtemp(path.join(tmpdir(), 'caoren-admins-'));
    t.after(() => rm(dir, { recursive: true, force: true }));
    const file = path.join(dir, 'admins.json');
    await writeFile(file, JSON.stringify({ adminEmails: [] }));
    assert.equal(loadDesktopRoomAdmins(file).configured(), false);
    await writeFile(file, JSON.stringify({ adminEmails: [' Host@Example.com '] }));
    const policy = loadDesktopRoomAdmins(file);
    const account = { enabled: true, emailVerifiedAt: 1, email: 'host@example.com' };
    assert.equal(policy.allows('id', { getLoginAccount: () => account }), true);
    for (const changes of [{ enabled: false }, { emailVerifiedAt: 0 }, { email: 'other@example.com' }]) {
        assert.equal(policy.allows('id', { getLoginAccount: () => ({ ...account, ...changes }) }), false);
    }
});

test('force-ready requires a second confirmation for an unchanged lobby and keeps disconnected seats', () => {
    const session = createInitialSession();
    session.players.a = { playerId: 'a', role: 'Player', name: 'A', isReady: false, steamId: '76561198000000901' };
    session.players.b = { playerId: 'b', role: 'Player', name: 'B', isReady: false, steamId: '76561198000000902', isOnline: false };
    session.players.admin = { playerId: 'admin', role: 'Admin', name: 'B', isReady: false };
    const confirmation = new ForceRoomReady(() => 5000);
    assert.equal(canStartDesktopRoom(session), false);
    const preview = confirmation.preview(session, 'host')!;
    assert.deepEqual(preview.players, [{ id: 'a', name: 'A' }, { id: 'b', name: 'B' }]);
    assert.equal(canStartDesktopRoom(session), false);
    assert.equal(confirmation.confirm(session, 'other', preview.token), false);
    session.players.a.lobbyReady = 'self';
    assert.equal(confirmation.confirm(session, 'host', preview.token), false);
    const again = confirmation.preview(session, 'host')!;
    assert.equal(confirmation.confirm(session, 'host', again.token), true);
    assert.equal(session.players.a.lobbyReady, 'self');
    assert.equal(session.players.b.lobbyReady, 'forced');
    assert.equal(session.players.b.isReady, false);
    assert.equal(canStartDesktopRoom(session), true);
    assert.equal(confirmation.confirm(session, 'host', again.token), false);
    session.phase = GamePhase.CaptainSelection;
    assert.equal(confirmation.preview(session, 'host'), undefined);
});

test('desktop participants and hosts must use verified account identities and occupy separate seats', async (t) => {
    const dir = await mkdtemp(path.resolve(__dirname, '..', 'test-desktop-room-'));
    t.after(() => rm(dir, { recursive: true, force: true }));
    const store = new IdentityStore(path.join(dir, 'identity.json'));
    await store.load();
    const service = new LobbyIdentityService(store);
    const primary = '76561198000000951';
    const alternate = '76561198000000952';
    const player = '76561198000000953';
    const hostAccount = await createTestLoginAccount(service, { steamId: primary, nickname: 'Host', password: 'current-pass' });
    const playerAccount = await createTestLoginAccount(service, { steamId: player, nickname: 'Player', password: 'current-pass' });
    await service.linkVerifiedSteamIdentity(hostAccount.identity.identityId, alternate);
    const previous = process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
    process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = hostAccount.identity.identityId;
    t.after(() => {
        if (previous === undefined) delete process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
        else process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = previous;
    });
    const room = createInitialSession();
    const app = express();
    app.use(express.json());
    registerDesktopRoomRoutes(app, {
        service,
        authenticate: async (req, res) => {
            const identity = req.headers['x-test-view'] === 'host' ? hostAccount.identity
                : req.headers['x-test-view'] === 'player' ? playerAccount.identity : undefined;
            if (identity) return { identityId: identity.identityId, playerOnly: req.header('x-test-player-only') === '1' ? true : undefined };
            res.status(401).end();
        },
        sameOrigin: (_req, _res, next) => next(),
        getSession: () => room,
        onPlayerJoined: membership => { attachMembershipToSession(room, membership); },
        issuePlayerSocketTicket: () => ({}),
        publish: () => {},
        start: () => { room.phase = GamePhase.CaptainSelection; return true; },
        changeMode: (modeId, overrides) => {
            room.matchOptions.gameModeId = modeId;
            room.matchOptions.gameModeCvarOverrides = overrides ?? {};
            return { success: true };
        },
        warmup: modeId => {
            assert.equal(modeId, 'rush');
            room.phase = GamePhase.PreGameSetup;
            return { success: true };
        },
    });
    const server = app.listen(0, '127.0.0.1');
    t.after(() => new Promise<void>((resolve, reject) => server.close(err => err ? reject(err) : resolve())));
    await once(server, 'listening');
    const address = server.address();
    assert.ok(address && typeof address !== 'string');
    const request = (viewer: string, route = '', body?: object, channel = 'desktop-room', playerOnly = false) => fetch(
        `http://127.0.0.1:${address.port}/api/player-center/${channel}${route}`, {
            method: body ? 'POST' : 'GET',
            headers: { 'content-type': 'application/json', 'x-caoren-desktop-version': '2.9.0', 'x-test-view': viewer, 'x-test-player-only': playerOnly ? '1' : '0' },
            body: body ? JSON.stringify({ sessionId: room.sessionId, ...body }) : undefined,
        },
    );

    assert.equal((await request('guest')).status, 401);
    const playerSnapshot = await (await request('player')).json();
    assert.equal(playerSnapshot.state.sessionId, room.sessionId);
    assert.deepEqual(playerSnapshot.boundSteamIds, [player]);
    assert.deepEqual((await (await request('host', '/account')).json()).boundSteamIds, [primary, alternate]);
    assert.equal((await request('player', '/join', { as: 'admin', steamId: player })).status, 403);
    assert.equal((await request('host', '/join', { as: 'admin', steamId: player })).status, 409);
    // Simulate the host starting while a new player's membership is being saved.
    const join = service.joinPlayerCenterMatch.bind(service);
    let lateMembership = '';
    const racingJoin = t.mock.method(service, 'joinPlayerCenterMatch', async (...args: Parameters<typeof join>) => {
        const result = await join(...args);
        if (result.ok) lateMembership = result.membership.membershipId;
        room.phase = GamePhase.CaptainSelection;
        return result;
    });
    assert.equal((await request('player', '/join', { as: 'player', steamId: player }, 'room')).status, 409);
    assert.ok(service.getMembership(lateMembership)?.leftAt);
    assert.equal(Object.keys(room.players).length, 0);
    racingJoin.mock.restore();
    room.phase = GamePhase.Lobby;
    const configured = process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
    delete process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS;
    try {
        const simultaneous = await Promise.all(['room', 'desktop-room'].map(channel =>
            request('player', '/join', { as: 'player', steamId: player }, channel)));
        assert.deepEqual(simultaneous.map(response => response.status), [200, 200]);
        assert.equal(Object.keys(room.players).length, 1);
        assert.equal((await request('player', '/action', { action: 'ready', steamId: player, ready: true })).status, 200);
        assert.equal((await request('player', '/action', { action: 'ready', steamId: player, ready: false })).status, 200);
    } finally {
        if (configured !== undefined) process.env.CAOREN_ROOM_ADMIN_IDENTITY_IDS = configured;
    }
    assert.equal((await request('host', '/join', { as: 'admin', steamId: alternate })).status, 200);
    const viewerBeforeJoining = await (await request('player')).json();
    assert.equal(Object.values(viewerBeforeJoining.state.players).length, 2);
    assert.equal(((Object.values(viewerBeforeJoining.state.players) as Array<{ role: string; steamId?: string }>).find(p => p.role === 'Admin')!).steamId, undefined);
    assert.equal((await request('host', '/join', { as: 'player', steamId: alternate })).status, 200);
    assert.equal((await request('host', '/join', { as: 'player', steamId: primary })).status, 409);
    assert.equal((await request('player', '/join', { as: 'player', steamId: player })).status, 200);
    const before = await (await request('player')).json();
    assert.equal((await request('player', '/join', { as: 'player', steamId: player }, 'room')).status, 200);
    const webView = await (await request('player', '', undefined, 'room')).json();
    assert.equal(webView.playerId, before.playerId);
    assert.equal(webView.boundSteamIds, undefined);
    assert.deepEqual(Object.keys(webView.state.players).sort(), Object.keys(before.state.players).sort());
    const webReady = { action: 'ready', ready: true, steamId: player, phase: GamePhase.Lobby };
    assert.equal((await request('player', '/action', webReady, 'room')).status, 200);
    assert.equal((await (await request('player')).json()).state.players[before.playerId].lobbyReady, 'self');
    assert.equal((await request('player', '/action', { ...webReady, phase: GamePhase.Scoreboard }, 'room')).status, 409);
    assert.equal((await request('host', '/join', { as: 'admin', steamId: alternate }, 'room')).status, 403);
    assert.equal((await request('host', '/action', { ...webReady, action: 'start', steamId: alternate }, 'room')).status, 403);
    assert.equal((await request('player', '/action', { ...webReady, ready: false }, 'room')).status, 200);
    const browserHost = await (await request('host', '', undefined, 'desktop-room', true)).json();
    assert.equal(browserHost.canHost, false);
    assert.equal(browserHost.hosting, false);
    assert.equal((await request('host', '/join', { as: 'admin', steamId: alternate }, 'desktop-room', true)).status, 403);
    assert.equal((await request('host', '/action', { action: 'start', steamId: alternate }, 'desktop-room', true)).status, 403);
    for (const [entry, name] of [['room', '小草·Café'], ['desktop-room', '[CT] 小草_07']]) {
        const renamed = await request('player', '/profile', { name }, entry);
        assert.equal(renamed.status, 200);
        assert.equal((await renamed.json()).name, name);
        const rejected = await request('player', '/profile', { name: `${name}😄` }, entry);
        assert.equal(rejected.status, 400);
        assert.deepEqual(await rejected.json(), { success: false, error: 'display_name_invalid' });
        assert.equal(room.players[before.playerId].name, name);
    }
    await request('player', '/join', { as: 'player', steamId: player });
    assert.equal(room.players[before.playerId].name, '[CT] 小草_07');
    const hostView = await (await request('host')).json();
    const seats = Object.values(hostView.state.players) as Array<{ role: string }>;
    assert.equal(hostView.hosting, true);
    assert.equal(hostView.modes.find((mode: any) => mode.id === 'rush').available, true);
    assert.equal(hostView.modes.find((mode: any) => mode.id === 'rush').formal, false);
    assert.equal(hostView.modes.find((mode: any) => mode.id === 'random').available, false);
    assert.equal(hostView.modes.some((mode: any) => mode.id === 'duel'), false);
    const action = (action: string, modeId: string) => request('host', '/action', { action, modeId, steamId: alternate });
    assert.equal((await action('warmup', 'competitive')).status, 409);
    assert.equal((await action('change-mode', 'random')).status, 409);
    room.availableGameModes = ['random', 'chaos'];
    const edit = { action: 'configure-mode', phase: GamePhase.Lobby, modeId: 'random', steamId: alternate, cvarOverrides: { css_random_cap: '5' } };
    assert.equal((await request('host', '/action', edit)).status, 409);
    assert.equal((await action('change-mode', 'random')).status, 200);
    assert.equal((await request('host', '/action', edit, 'room')).status, 403);
    assert.equal((await request('host', '/action', edit, 'desktop-room', true)).status, 403);
    assert.equal((await request('player', '/action', { ...edit, steamId: player })).status, 403);
    for (const value of ['6;quit', '11', '4.0', '', 5]) {
        assert.equal((await request('host', '/action', { ...edit, cvarOverrides: { css_random_cap: value } })).status, 400);
    }
    assert.deepEqual(room.matchOptions.gameModeCvarOverrides, {});
    assert.equal((await request('host', '/action', edit)).status, 200);
    assert.deepEqual((await (await request('host')).json()).state.matchOptions.gameModeCvarOverrides, edit.cvarOverrides);
    room.phase = GamePhase.PreGameSetup;
    assert.equal((await request('host', '/action', edit)).status, 409);
    room.phase = GamePhase.Lobby;
    assert.equal((await action('change-mode', 'rush')).status, 200);
    assert.equal((await action('start', 'rush')).status, 409);
    assert.equal((await action('warmup', 'random')).status, 409);
    assert.equal((await action('warmup', 'rush')).status, 200);
    assert.equal(room.phase, GamePhase.PreGameSetup);
    room.phase = GamePhase.Lobby;
    assert.equal((await action('change-mode', 'ability')).status, 200);
    assert.equal((await action('warmup', 'ability')).status, 409);
    assert.equal(seats.filter(seat => seat.role === 'Admin').length, 1);
    assert.equal(seats.filter(seat => seat.role === 'Player').length, 2);
    assert.equal((await (await request('player')).json()).canHost, false);
    assert.equal((await request('player', '/action', { action: 'force-ready-preview', steamId: player })).status, 403);
    assert.equal((await request('host', '/action', { action: 'start', steamId: alternate })).status, 409);
    const preview = await (await request('host', '/action', { action: 'force-ready-preview', steamId: alternate })).json();
    assert.equal(preview.players.length, 2);
    assert.equal((await request('host', '/action', { action: 'force-ready-confirm', steamId: alternate, token: preview.token })).status, 200);
    assert.equal((await request('host', '/action', { action: 'start', steamId: alternate })).status, 200);
    assert.equal(room.phase, GamePhase.CaptainSelection);

    room.phase = GamePhase.AbilityBan;
    room.selectedMap = 'Mirage';
    room.selectedSide = 'CT';
    room.players[before.playerId].rosterTeam = 'A';
    Object.assign(room.matchOptions, { gameModeId: 'ability', abilityModeEnabled: true, matchRuntimeEnabled: true, matchController: 'caoren' });
    room.formalServer = { matchId: room.matchId, mapName: 'de_mirage', stage: 'error', openedDuringAbilityDraft: true };
    t.mock.method(formalServerLifecycle, 'isAvailableFor', () => true);
    const open = t.mock.method(formalServerLifecycle, 'open', async () => {});
    for (const entry of ['room', 'desktop-room']) {
        const current = (await (await request('player', '', undefined, entry)).json()).state;
        assert.equal(current.matchId, room.matchId);
        assert.equal(current.formalServerEarlyConnection, true);
        assert.equal(current.formalServer.stage, 'error');
        assert.equal((await request('player', '/action', { action: 'open-server', steamId: player, phase: room.phase }, entry)).status, 403);
        assert.equal((await request('player', '/action', { action: 'game-ready', steamId: player, phase: room.phase }, entry)).status, 409);
    }
    await request('host', '/action', { action: 'open-server', steamId: alternate });
    assert.equal(open.mock.callCount(), 1);
});
