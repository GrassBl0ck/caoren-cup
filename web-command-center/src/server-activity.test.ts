import assert from 'node:assert/strict';
import { once } from 'node:events';
import { createServer } from 'node:http';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { QuickPlayAccess } from './quick-play';
import test from 'node:test';
import express from 'express';
import type { GameSession } from './types';

test('unreadable or unwritable quick play settings never grant access', async t => {
    const folder = await mkdtemp(path.join(tmpdir(), 'quick-play-settings-'));
    t.after(() => rm(folder, { recursive: true, force: true }));
    const file = path.join(folder, 'quick-play.json');
    await writeFile(file, '{"quickPlayOpen":"false","quickPlayRevision":1}');
    const restored = new QuickPlayAccess(file);
    assert.equal(restored.snapshot().quickPlayOpen, false);
    const blocked = new QuickPlayAccess(folder);
    assert.throws(() => blocked.update(true, 0));
    assert.deepEqual(blocked.snapshot(), { quickPlayOpen: false, quickPlayRevision: 0 });
});

test('ordered bridge heartbeats publish waiting activities without changing formal results', async t => {
    const token = 'synthetic-server-activity-fixture';
    process.env.PLUGIN_TOKEN = token;
    process.env.GAME_SERVER_CONNECT_URL = 'steam://connect/play.example.org:27015';
    // Keep the fixture and both routes on the same CommonJS module graph.
    // Concurrent import() through tsx can instantiate a second session on Node 20.
    const { GamePhase } = require('./types') as typeof import('./types');
    const { getSession } = require('./session-manager') as typeof import('./session-manager');
    const { registerPluginRoutes } = require('./plugin-api') as typeof import('./plugin-api');
    const { registerGameCodeLogin } = require('./v1333-game-login') as typeof import('./v1333-game-login');
    const { V1333_PLUGIN_ONLINE_TTL_MS } = require('./game-constants') as typeof import('./game-constants');
    const room: GameSession = getSession();
    room.phase = GamePhase.Scoreboard;
    room.matchOptions.gameModeId = 'random';
    room.gameModeRuntime = { modeId: 'random', lifecycle: 'Live', warmupSeconds: 15, revision: 9 };
    room.liveGameData = {
        mapName: 'de_dust2', scoreCT: 13, scoreT: 10, scoreA: 13, scoreB: 10,
        currentRound: 23, pluginConnected: false, winnerTeam: 'A', matchFinished: true,
        winTarget: 13, lastScoredRound: 23,
    };
    const app = express();
    app.use(express.json());
    const noChange = () => {};
    registerPluginRoutes(app, { broadcastState: noChange, requestStateBroadcast: noChange,
        flushStateBroadcast: noChange, notifyMessage: noChange });
    const folder = await mkdtemp(path.join(tmpdir(), 'quick-play-'));
    t.after(() => rm(folder, { recursive: true, force: true }));
    const quickPlay = new QuickPlayAccess(path.join(folder, 'quick-play.json'));
    registerGameCodeLogin(app, { quickPlay });
    const http = createServer(app).listen(0, '127.0.0.1');
    await once(http, 'listening');
    t.after(() => new Promise<void>(resolve => {
        http.close(() => resolve());
        http.closeAllConnections();
    }));
    const address = http.address();
    assert.ok(address && typeof address !== 'string');
    const base = 'http://127.0.0.1:' + address.port;
    const heartbeat = (sequence: number, payload: object) => fetch(base + '/api/plugin/heartbeat', {
        method: 'POST',
        headers: { 'x-caoren-plugin-token': token, 'content-type': 'application/json' },
        body: JSON.stringify({ heartbeatInstanceId: 'activity-test', heartbeatStartedAtTicks: '123',
            heartbeatSequence: sequence, availableGameModes: ['random', 'deathmatch', 'warmup'], ...payload }),
    });
    const status = async () => (await fetch(base + '/api/public/server-status')).json() as Promise<any>;
    const waiting = { modeId: 'deathmatch', phase: 'waiting' };
    const first = await heartbeat(1, {
        serverActivity: waiting, mapName: 'de_mirage',
        gameMode: { modeId: 'random', lifecycle: 'Live', warmupSeconds: 15, revision: 9 },
    });
    assert.equal(first.status, 200);
    assert.equal((await first.json() as any).gameModeRevision, undefined);
    assert.equal(room.gameModeRuntime, undefined);
    assert.equal(room.phase, GamePhase.Scoreboard);
    assert.equal(room.matchOptions.gameModeId, 'random');
    assert.deepEqual(room.availableGameModes, ['random']);
    assert.equal(room.liveGameData.mapName, 'de_dust2');
    assert.equal(room.liveGameData.currentRound, 23);
    assert.equal(room.liveGameData.winnerTeam, 'A');
    assert.deepEqual((await status()).serverActivity, { ...waiting, mapName: 'de_mirage' });
    assert.equal((await status()).mapName, 'de_mirage');
    const closed = await status();
    assert.equal(closed.joinAllowed, true);
    assert.equal(closed.casualJoinAllowed, false);
    assert.equal(closed.quickPlayOpen, false);
    assert.ok(quickPlay.update(true, closed.quickPlayRevision));
    assert.equal((await status()).casualJoinAllowed, true);
    room.formalServer = { matchId: room.matchId, stage: 'ready', mapName: 'de_dust2' };
    const reserved = await status();
    assert.equal(reserved.joinAllowed, true);
    assert.equal(reserved.casualJoinAllowed, false);
    assert.equal(reserved.quickPlayOpen, true);
    room.formalServer = undefined;

    const stopped = await heartbeat(2, {
        serverActivity: { modeId: 'warmup', phase: 'waiting' }, mapName: 'de_inferno',
        gameMode: { modeId: 'random', lifecycle: 'Lobby', warmupSeconds: 15, revision: 11 },
    });
    assert.equal(stopped.status, 200);
    assert.equal(room.phase, GamePhase.Scoreboard);
    assert.equal(room.liveGameData.scoreA, 13);
    assert.equal(room.gameModeRuntime?.revision, 11);
    assert.equal((await status()).serverActivity.modeId, 'warmup');
    assert.equal((await heartbeat(1, { serverActivity: waiting })).status, 409);
    assert.equal((await status()).serverActivity.modeId, 'warmup');

    room.liveGameData.lastPluginHeartbeatAt = Date.now() - V1333_PLUGIN_ONLINE_TTL_MS - 1;
    assert.equal((await status()).serverActivity, null);
    assert.equal((await status()).casualJoinAllowed, false);
    assert.equal((await heartbeat(3, { serverActivity: { modeId: 'competitive', phase: 'waiting' } })).status, 200);
    assert.equal((await status()).serverActivity, null);
});

test('a restored competitive lobby allows ordinary direct play until match setup reserves the server', async t => {
    process.env.GAME_SERVER_CONNECT_URL = 'steam://connect/play.example.org:27015';
    const { GamePhase } = require('./types') as typeof import('./types');
    const { createInitialSession, getSession } = require('./session-manager') as typeof import('./session-manager');
    const { serializeSessionSnapshot, deserializeSessionSnapshot } = require('./session-persistence') as typeof import('./session-persistence');
    // Use the route's CommonJS singleton: tsx on Node 20 can create a second instance via import().
    const { formalServerLifecycle } = require('./formal-server-lifecycle') as typeof import('./formal-server-lifecycle');
    const { registerGameCodeLogin } = require('./v1333-game-login') as typeof import('./v1333-game-login');
    const room = getSession();
    const original = { ...room };
    t.after(() => { Object.assign(room, original); });
    const restored = deserializeSessionSnapshot(serializeSessionSnapshot(createInitialSession()));
    assert.ok(restored);
    assert.equal(restored.matchOptions.matchRuntimeEnabled, true);
    Object.assign(room, restored);
    room.liveGameData = { ...room.liveGameData, pluginConnected: true, lastPluginHeartbeatAt: Date.now() };
    // The Linux host has a configured formal match launcher, unlike a local dev server.
    t.mock.method(formalServerLifecycle, 'isAvailableFor', () => true);
    const folder = await mkdtemp(path.join(tmpdir(), 'quick-play-restore-'));
    t.after(() => rm(folder, { recursive: true, force: true }));
    const quickPlay = new QuickPlayAccess(path.join(folder, 'quick-play.json'));
    const app = express();
    registerGameCodeLogin(app, { quickPlay });
    const http = createServer(app).listen(0, '127.0.0.1');
    await once(http, 'listening');
    t.after(() => { http.close(); http.closeAllConnections(); });
    const address = http.address();
    assert.ok(address && typeof address !== 'string');
    const status = async () => (await fetch('http://127.0.0.1:' + address.port + '/api/public/server-status')).json() as Promise<any>;
    assert.equal((await status()).casualJoinAllowed, false);
    assert.ok(quickPlay.update(true, 0));
    assert.equal((await status()).casualJoinAllowed, true);
    room.phase = GamePhase.PreGameSetup;
    assert.equal((await status()).joinAllowed, false);
    room.formalServer = { matchId: room.matchId, stage: 'ready', mapName: 'de_dust2' };
    const reserved = await status();
    assert.equal(reserved.joinAllowed, true);
    assert.equal(reserved.casualJoinAllowed, false);
});
