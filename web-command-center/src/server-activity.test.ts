import assert from 'node:assert/strict';
import { once } from 'node:events';
import { createServer } from 'node:http';
import test from 'node:test';
import express from 'express';
import type { GameSession } from './types';

test('ordered bridge heartbeats publish waiting activities without changing formal results', async t => {
    const token = 'synthetic-server-activity-fixture';
    process.env.PLUGIN_TOKEN = token;
    process.env.GAME_SERVER_CONNECT_URL = 'steam://connect/play.example.org:27015';
    const [{ GamePhase }, { getSession }, { registerPluginRoutes }, { registerGameCodeLogin },
        { V1333_PLUGIN_ONLINE_TTL_MS }] = await Promise.all([
        import('./types.js'), import('./session-manager.js'), import('./plugin-api.js'), import('./v1333-game-login.js'),
        import('./game-constants.js'),
    ]);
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
    registerGameCodeLogin(app, { on: noChange } as unknown as Parameters<typeof registerGameCodeLogin>[1], { broadcastState: noChange });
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
    assert.equal((await status()).casualJoinAllowed, true);
    room.formalServer = { matchId: room.matchId, stage: 'ready', mapName: 'de_dust2' };
    const reserved = await status();
    assert.equal(reserved.joinAllowed, true);
    assert.equal(reserved.casualJoinAllowed, false);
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
