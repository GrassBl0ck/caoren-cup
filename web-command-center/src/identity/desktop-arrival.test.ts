import assert from 'node:assert/strict';
import { once } from 'node:events';
import { mkdtemp, rm } from 'node:fs/promises';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import express from 'express';
import jpeg from 'jpeg-js';

const origin = 'https://cup.example';
const address = '192.0.2.24';
const bridge = 'test-only-arrival-bridge';
const steamId = '76561198000008123';
const other = '76561198000008124';
const binding = '/api/player-center/steam-binding';
const room = '/api/player-center/desktop-room';
const arrival = '/api/plugin/desktop-arrival';

test('one click saves preferences; only a fresh matching game connection links private data', async t => {
    const settings = {
        CAOREN_DESKTOP_PLAY: '1', STEAM_BINDING_ORIGIN: origin, PLUGIN_TOKEN: bridge, CAOREN_WEB_PLAYERS: '0',
    };
    const previous = { ...process.env };
    Object.assign(process.env, settings);
    t.after(() => {
        for (const key of Object.keys(settings)) {
            if (previous[key] === undefined) delete process.env[key];
            else process.env[key] = previous[key];
        }
    });
    const { registerIdentityAuthRoutes } = await import('./auth-routes.js');
    const { LobbyIdentityService } = await import('./identity-service.js');
    const { IdentityStore } = await import('./identity-store.js');
    const { PlayerCenterSessionStore } = await import('./player-center-session-store.js');
    const { PLAYER_CENTER_COOKIE } = await import('./session-cookies.js');
    const { createInitialSession } = await import('../session-manager.js');
    const { profileHeartbeat } = await import('./game-profile-sync.js');
    const { resolvePlayerCenterSkinActor } = await import('../weaponpaints/socket-api.js');
    const { webPlayerGate } = await import('../web-player-access.js');
    const root = await mkdtemp(path.join(tmpdir(), 'desktop-arrival-'));
    t.after(() => rm(root, { recursive: true, force: true }));
    const store = new IdentityStore(path.join(root, 'identity.json'));
    const sessions = new PlayerCenterSessionStore(path.join(root, 'sessions.json'));
    await Promise.all([store.load(), sessions.load()]);
    const service = new LobbyIdentityService(store);
    const game = createInitialSession();
    const app = express();
    app.set('trust proxy', 'loopback');
    app.use(express.json(), webPlayerGate);
    app.use((req, _res, next) => { req.headers.host = 'cup.example'; next(); });
    registerIdentityAuthRoutes(app, {
        service, playerCenterSessionStore: sessions, getSession: () => game,
        desktopRoomActions: { publish() {}, start: () => false, changeMode: () => ({ success: true }) },
    });
    const server = app.listen(0, '127.0.0.1');
    await once(server, 'listening');
    t.after(() => { server.closeAllConnections(); server.close(); });
    const base = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const { identity, account } = await service.registerVerifiedEmailAccount({
        email: 'case@example.com', password: 'test-only-password', age14: true,
    });
    const { identityId } = identity;
    let session = await sessions.create(identityId, account.updatedAt);
    const call = async (route: string, data?: object, plugin = false) => {
        const response = await fetch(base + route, {
            method: data ? 'POST' : 'GET', redirect: 'manual',
            headers: {
                'content-type': 'application/json', origin, 'x-forwarded-proto': 'https',
                'x-forwarded-for': address, 'x-caoren-desktop-version': '2.8.11',
                ...(plugin ? { 'x-caoren-plugin-token': bridge } : { cookie: PLAYER_CENTER_COOKIE + '=' + session.rawToken }),
            },
            body: data && JSON.stringify(data),
        });
        const body = response.headers.get('content-type')?.includes('json') ? await response.json() : {};
        return { status: response.status, body };
    };
    const skin = () => resolvePlayerCenterSkinActor({ service, sessionStore: sessions, requestedSteamId: steamId,
        socketData: { identityId, playerCenterSessionId: session.session.sessionId } });
    const prepare = () => call(binding + '/prepare-play', { identityId, steamId });
    const arrive = (extra = {}, authorized = true) =>
        call(arrival, { steamId, address, connectedAt: Date.now(), ...extra }, authorized);
    assert.equal((await prepare()).status, 403);
    assert.equal((await call(binding + '/start', { identityId: 'stale', steamId })).status, 403);
    const result = await call(binding + '/start', { identityId, steamId });
    assert.equal(result.body.alreadyBound, true);
    assert.equal(result.body.authUrl, undefined);
    assert.equal((await call(binding + '/start', { identityId, steamId })).body.alreadyBound, true);
    const keys = ['Z', 'X', 'C'];
    assert.equal((await call(room + '/skill-keys', { keys, steamId })).status, 200);
    assert.equal(profileHeartbeat(game, [steamId], service).skillKeys, undefined);
    assert.equal((await call(room + '/profile', { name: '小草', avatarMode: 'steam' })).status, 200);
    const image = jpeg.encode({ data: Buffer.from([255, 128, 0, 255]), width: 1, height: 1 }).data.toString('base64');
    assert.equal((await call(room + '/steam-avatar', { steamId, jpeg: image })).status, 200);
    assert.equal((await call(room + '/steam-avatar', { steamId: other, jpeg: image })).status, 403);
    assert.equal((await arrive()).status, 204);
    assert.deepEqual(service.archiveKeys(identityId), []);
    await assert.rejects(skin());
    assert.equal((await prepare()).body.pending, true);
    assert.equal((await arrive({}, false)).status, 401);
    await arrive({ address: '192.0.2.12' });
    await arrive({ connectedAt: Date.now() - 90_000 });
    await arrive({ steamId: other });
    await arrive({ formalHostMatchId: 'wrong-match' });
    assert.deepEqual(service.archiveKeys(identityId), []);
    await sessions.revokeCurrent(session.rawToken);
    await arrive();
    assert.deepEqual(service.archiveKeys(identityId), []);
    session = await sessions.create(identityId, account.updatedAt);
    assert.equal((await prepare()).body.pending, true);
    assert.equal((await arrive({ address: '::ffff:' + address })).status, 204);
    assert.deepEqual(service.archiveKeys(identityId), [steamId]);
    assert.equal((await skin()).targetSteamId, steamId);
    assert.deepEqual(profileHeartbeat(game, [steamId], service).skillKeys, { [steamId]: keys });
    assert.equal(service.getIdentity(identityId).steamAvatarJpegs[steamId], image);
    assert.equal(service.findIdentityBySteamId(steamId), undefined);
    assert.equal((await prepare()).body.pending, false);
    await arrive();
    const summary = (await call(room + '/account')).body;
    assert.deepEqual(summary.linkedSteamIds, [steamId]);
    assert.deepEqual(summary.verifiedSteamIds, []);
    const restored = new IdentityStore(store.filePath);
    await restored.load();
    assert.deepEqual(new LobbyIdentityService(restored).archiveKeys(identityId), [steamId]);
    assert.ok(!JSON.stringify(store.snapshot()).includes(address));

    // An old Steam-only login keeps its credentials and skin group key. A new
    // desktop request cannot read its archives while waiting for the real game.
    const old = await service.findOrCreateSteamAccount(other, { name: '原账号' });
    const oldId = old.identity.identityId;
    const oldSession = await sessions.create(oldId, old.account.updatedAt);
    const pending = await call(binding + '/start', { identityId, steamId: other });
    assert.equal(pending.body.pendingProfile, true);
    assert.equal(pending.body.authUrl, undefined);
    assert.deepEqual(service.archiveKeys(identityId), [steamId]);
    assert.equal((await call(binding + '/prepare-play', { identityId, steamId: other })).body.pending, true);
    assert.equal((await arrive({ steamId: other })).status, 204);
    const linked = service.getIdentity(identityId);
    assert.equal(service.skinProfileId(linked, other), oldId);
    assert.deepEqual(service.archiveKeys(identityId), [steamId, other]);
    assert.equal(service.findIdentityBySteamId(other).identityId, oldId);
    assert.equal((await sessions.use(oldSession.rawToken)).identityId, oldId);
    assert.equal(service.getLoginAccount(oldId).passwordState, 'steam_only');
    assert.deepEqual((await call(room + '/account')).body.verifiedSteamIds, []);
    const profiles = new Map<string, string>();
    assert.equal(service.gameAccountIds([other], profiles)[other], identityId);
    assert.equal(profiles.get(other), oldId);
    const reloaded = new IdentityStore(store.filePath);
    await reloaded.load();
    assert.deepEqual(new LobbyIdentityService(reloaded).archiveKeys(identityId), [steamId, other]);
    await service.setLoginAccountEnabled(oldId, false);
    assert.deepEqual(service.archiveKeys(identityId), [steamId]);
});
