import { buildSessionSnapshotPayload, deserializeSessionSnapshot } from './session-persistence';
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
import test from 'node:test';
import { createInitialSession, setSession } from './session-manager';
import { GamePhase } from './types';
import { applyMatchCombatBatch, applyMatchRuntimeHeartbeat, applyMatchRuntimeSnapshot } from './match-runtime-projection';
import { MatchRuntimeEvent, MatchRuntimeSnapshot } from './match-runtime-types';
import { applyPluginTelemetryBatch, registerPluginRoutes } from './plugin-api';
import { updateMatchFinishState } from './game-flow-manager';
import { calculateScores } from './scoring';
import { sanitizeForPublic } from './player-utils';
import { formalMatchResult } from './formal-server-lifecycle';
import { lobbyIdentityService } from './identity/identity-runtime';

const players = [
    { steamId: '76561198000000001', team: 'CT', isAlive: true, health: 100 },
    { steamId: '76561198000000002', team: 'T', isAlive: true, health: 100 },
];
const setup = () => {
    const session = createInitialSession();
    session.matchId = 'runtime-stats';
    session.phase = GamePhase.PreGameSetup;
    session.matchOptions.matchRuntimeEnabled = true;
    session.matchOptions.matchController = 'caoren';
    session.bridgeProtocolCapabilities = { matchRuntime: 1, abilitySync: 1 };
    for (const [index, raw] of players.entries()) {
        const id = index ? 'b' : 'a';
        session.players[id] = { playerId: id, name: id, role: 'Player', isReady: true, steamId: raw.steamId, team: raw.team as 'CT' | 'T', rosterTeam: index ? 'B' : 'A' };
    }
    setSession(session);
    return session;
};
const snapshot = (overrides: Partial<MatchRuntimeSnapshot> = {}): MatchRuntimeSnapshot => ({
    matchId: 'runtime-stats', revision: 1, runtimeEpoch: 1, stage: 'firstHalf',
    pauseState: 'running', scoreA: 0, scoreB: 0, completedRounds: 0,
    overtimeIndex: 0, overtimeRoundInStage: 0, teamAEngineSide: 'counterTerrorist',
    sideSwapPending: false, currentRoundKey: 'runtime-stats:1:round-1', lastEventSequence: 0,
    ...overrides,
});

test('娱乐模式赛后只保留队伍结果和 Demo，保留局内数据与旧单挑兼容性', () => {
    for (const mode of ['duel', 'ability', 'chaos', 'random', 'infection', 'legacy-duel'] as const) {
        const session = setup();
        session.matchOptions.gameModeId = mode === 'legacy-duel' ? 'competitive' : mode;
        session.matchOptions.matchMode = mode === 'legacy-duel' ? 'duel' : 'competitive';
        session.phase = GamePhase.LiveGame;
        session.matchRuntime = snapshot({ scoreA: 13, scoreB: 8 });
        const player = session.players.a;
        player.stats = { kills: 12, deaths: 2, assists: 3, damage: 1250 };
        player.sideStats = { CT: player.stats, T: player.stats };
        player.finalScore = 80;
        player.scoreBreakdown = { kills: 60 };
        const demos = ['match.dem'];
        session.liveGameData = {
            scoreCT: 13, scoreT: 8, currentRound: 21, lastScoredRound: 21,
            matchFinished: true, winTarget: 13, pluginConnected: true,
            scoreA: 13, scoreB: 8, winnerTeam: 'A', demoSegments: demos,
            killMatrix: { [players[0].steamId]: { [players[1].steamId]: 12 } },
        };
        assert.equal(sanitizeForPublic(session, 'a').players.a.stats.kills, 12);
        session.phase = GamePhase.Scoreboard;
        const view = sanitizeForPublic(session, 'a');
        assert.equal(view.personalStatsEnabled, false);
        assert.equal(view.liveGameData.winnerTeam, 'A');
        assert.equal(view.liveGameData.scoreB, 8);
        assert.deepEqual(view.liveGameData.demoSegments, demos);
        assert.equal(view.liveGameData.killMatrix, undefined);
        const archived = formalMatchResult(session, demos);
        assert.equal(archived.personalStatsEnabled, false);
        assert.equal(archived.scoreA, 13);
        assert.equal(archived.winnerTeam, 'A');
        assert.equal(archived.players[0].steamId, players[0].steamId);
        assert.deepEqual(archived.demos, demos);
        for (const row of [view.players.a, archived.players[0]]) {
            for (const key of ['stats', 'sideStats', 'finalScore', 'scoreBreakdown']) assert.equal(key in row, false);
        }
        calculateScores(session);
        assert.equal(player.finalScore, undefined);
        assert.equal(player.scoreBreakdown, undefined);
    }
});

test('竞技、RUSH、非对称竞技和卧底保留个人战绩', () => {
    for (const mode of ['competitive', 'rush', 'unbalanced', 'undercover'] as const) {
        const session = setup();
        session.matchOptions.gameModeId = mode;
        session.matchOptions.undercoverModeEnabled = mode === 'undercover';
        session.phase = GamePhase.Scoreboard;
        session.players.a.gameRole = 'Soldier';
        session.players.a.stats = { kills: 12, deaths: 2, assists: 3, damage: 1250 };
        calculateScores(session);
        assert.equal(typeof session.players.a.finalScore, 'number');
        assert.equal(sanitizeForPublic(session, 'a').players.a.stats.kills, 12);
        assert.equal(formalMatchResult(session, []).players[0].stats?.kills, 12);
    }
});
const event = (sequence: number, type: string, roundNumber = 1, runtimeEpoch = 1): MatchRuntimeEvent => ({
    sequence, type, matchId: 'runtime-stats', revision: 1, runtimeEpoch,
    roundNumber, roundKey: `runtime-stats:${runtimeEpoch}:round-${roundNumber}`,
    occurredAtUnixMs: 100000 + (roundNumber - 1) * 20000 + (type === 'round_completed' ? 10000 : 0),
    players, winningEngineSide: type === 'round_completed' ? 'counterTerrorist' : undefined,
});
const send = (session: ReturnType<typeof setup>, events: MatchRuntimeEvent[], snap = snapshot()) =>
    applyMatchRuntimeHeartbeat(session, { matchRuntimeEnabled: true, matchRuntime: snap, matchRuntimeEvents: events });
const routes = () => {
    const handlers = new Map<string, (req: any, res: any) => any>();
    registerPluginRoutes({ post(path: string, ...chain: any[]) { handlers.set(path, chain.at(-1)); }, get() {} } as any,
        { broadcastState() {}, requestStateBroadcast() {}, flushStateBroadcast() {}, notifyMessage() {} });
    return handlers;
};
const response = () => ({ code: 200, body: null as any, status(code: number) { this.code = code; return this; }, json(body: any) { this.body = body; } });

test('authoritative round initializes once, records combat, and finalizes KAST/survival/save without scoring twice', () => {
    const session = setup();
    const start = event(2, 'round_started');
    send(session, [event(1, 'match_started'), start]);
    send(session, [start, { ...start, sequence: 3 }]);
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    assert.equal(session.players.a.sideStats.CT.roundsPlayed, 1);
    const combat = { matchId: session.matchId, revision: 1, runtimeEpoch: 1, roundKey: start.roundKey, roundNumber: 1, eventId: '00000000000000000000000000000001', occurredAtUnixMs: 105000 };
    applyPluginTelemetryBatch(session, [{
        type: 'player_hurt', payload: { ...combat, attackerSteamId: players[0].steamId, victimSteamId: players[1].steamId,
            attackerTeam: 'CT', victimTeam: 'T', damage: 30, rawDamage: 30, health: 70, weapon: 'ak47' },
    }]);
    assert.equal(session.players.a.stats.damage, 30);
    const end = event(4, 'round_completed');
    send(session, [end], snapshot({ completedRounds: 1, scoreA: 1, currentRoundKey: null }));
    send(session, [{ ...end, sequence: 5 }], snapshot({ completedRounds: 1, scoreA: 1, currentRoundKey: null }));
    assert.equal(session.players.a.stats.kastRounds, 1);
    assert.equal(session.players.a.stats.survivalSeconds, 10);
    assert.equal(session.players.b.stats.lostRoundsPlayed, 1);
    assert.equal(session.players.b.stats.saveRounds, 1);
    assert.equal(session.liveGameData!.scoreA, 1);
    assert.equal(session.liveGameData!.scoreCT, 0);
    const handler = routes().get('/api/plugin/event')!;
    for (const type of ['round_start', 'round_end']) {
        const res = response();
        handler({ body: { matchId: session.matchId, type, payload: { round: 1, winner: 'CT', players } } }, res);
        assert.equal(res.code, 200);
    }
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    assert.equal(session.liveGameData!.scoreA, 1);
});

test('batched historical events use each event round and restore invalidates future checkpoints before replay', () => {
    const session = setup();
    const history = [event(1, 'match_started'), event(2, 'round_started'), event(3, 'round_completed'),
        event(4, 'round_started', 2), event(5, 'round_completed', 2), event(6, 'round_started', 3)];
    send(session, history, snapshot({ completedRounds: 2, scoreA: 2, currentRoundKey: 'runtime-stats:1:round-3' }));
    assert.deepEqual(Object.keys(session.matchRuntimeStatsCheckpoints!), ['1', '2', '3']);
    assert.equal(session.players.a.stats.roundsPlayed, 3);
    send(session, history, snapshot({ completedRounds: 2, scoreA: 2, currentRoundKey: 'runtime-stats:1:round-3' }));
    assert.equal(session.players.a.stats.roundsPlayed, 3);
    applyMatchRuntimeSnapshot(session, snapshot({ runtimeEpoch: 2, completedRounds: 1, scoreA: 1, currentRoundKey: null }));
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    assert.equal(session.players.a.stats.kastRounds, 1);
    assert.deepEqual(Object.keys(session.matchRuntimeStatsCheckpoints!), ['1']);
    const replay = [event(7, 'round_started', 2, 2), event(8, 'round_completed', 2, 2)];
    send(session, replay, snapshot({ runtimeEpoch: 2, completedRounds: 2, scoreA: 2, currentRoundKey: null }));
    send(session, replay, snapshot({ runtimeEpoch: 2, completedRounds: 2, scoreA: 2, currentRoundKey: null }));
    assert.equal(session.players.a.stats.roundsPlayed, 2);
    assert.equal(session.players.a.stats.kastRounds, 2);
    assert.equal(session.players.a.stats.survivalSeconds, 20);
    assert.equal(session.players.b.stats.lostRoundsPlayed, 2);
});

test('warmup, malformed round identities, and old epoch combat cannot inflate formal statistics', () => {
    const session = setup();
    send(session, [event(1, 'round_started')]);
    assert.equal(session.players.a.stats, undefined);
    send(session, [event(2, 'match_started'), { ...event(3, 'round_started'), roundNumber: 99 }]);
    assert.equal(session.players.a.stats, undefined);
    send(session, [event(4, 'round_started')]);
    applyPluginTelemetryBatch(session, [
        { type: 'player_jump', payload: { steamId: players[0].steamId, team: 'CT', roundKey: null } },
        { type: 'player_jump', payload: { steamId: players[0].steamId, team: 'CT', matchId: session.matchId, revision: 1, runtimeEpoch: 0, roundKey: 'runtime-stats:0:round-1', roundNumber: 1 } },
    ]);
    assert.equal(session.players.a.stats.jumpCount, 0);
    assert.equal(session.players.a.stats.roundsPlayed, 1);
});

test('real snapshot route keeps 13:12 overtime live; authoritative completion alone finishes and restore reopens', async () => {
    const session = setup();
    send(session, [event(1, 'match_started')]);
    const ot = snapshot({ stage: 'overtime', completedRounds: 25, scoreA: 13, scoreB: 12, currentRoundKey: 'runtime-stats:1:round-26', overtimeIndex: 1 });
    const handler = routes().get('/api/plugin/snapshot')!;
    await handler({ body: { matchId: session.matchId, matchRuntimeEnabled: true, matchRuntimeProtocolVersion: 1, matchRuntime: ot, players: [] } }, response());
    updateMatchFinishState();
    assert.equal(session.liveGameData!.matchFinished, false);
    assert.equal(session.liveGameData!.statsLocked, false);
    assert.equal(session.liveGameData!.winnerTeam, null);
    session.players.a.gameRole = 'Soldier';
    session.players.a.stats ||= { kills: 0, deaths: 0, assists: 0, damage: 0 };
    calculateScores(session);
    assert.equal(session.players.a.scoreBreakdown?.gameResult, 0);
    await handler({ body: { matchId: session.matchId, matchRuntimeEnabled: true, matchRuntimeProtocolVersion: 1,
        matchRuntime: { ...ot, scoreA: 16, scoreB: 14, stage: 'completed' }, players: [] } }, response());
    updateMatchFinishState();
    assert.equal(session.liveGameData!.matchFinished, true);
    assert.equal(session.liveGameData!.statsLocked, true);
    assert.equal(session.liveGameData!.winnerTeam, 'A');
    await handler({ body: { matchId: session.matchId, matchRuntimeEnabled: true, matchRuntimeProtocolVersion: 1,
        matchRuntime: { ...ot, runtimeEpoch: 2 }, players: [] } }, response());
    assert.equal(session.liveGameData!.matchFinished, false);
    assert.equal(session.liveGameData!.statsLocked, false);
    assert.equal(session.liveGameData!.winnerTeam, null);
});

test('default Core competitive retains normal 13-point finish behavior', () => {
    const session = setup();
    session.matchOptions.matchRuntimeEnabled = false;
    session.liveGameData = { scoreA: 13, scoreB: 12, scoreCT: 13, scoreT: 12, currentRound: 25, lastScoredRound: 25 } as any;
    updateMatchFinishState();
    assert.equal(session.liveGameData!.matchFinished, true);
    assert.equal(session.liveGameData!.winnerTeam, 'A');
});

test('production bridge JSON: late death/damage recalculate completed round, deduplicate and restore rejects old epoch', () => {
    const fixture = JSON.parse(readFileSync('src/fixtures/authoritative-round-telemetry.json', 'utf8'));
    const session = setup();
    session.matchId = 'telemetry';
    const snap = snapshot({ matchId: 'telemetry', currentRoundKey: null, completedRounds: 1, scoreA: 1, stage: 'completed' });
    send(session, [{ ...event(1, 'match_started'), matchId: 'telemetry' }, fixture.started, fixture.completed], snap);
    const handler = routes().get('/api/plugin/event')!;
    const push = (type: string, payload: any) => handler({ body: { matchId: 'telemetry', type, payload } }, response());
    // 独立HTTP队列允许完成先到；按事件发生时刻回放战绩，完成比分保持权威值。
    push('player_death', fixture.death);
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: fixture.damage }]);
    push('player_death', fixture.death);
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: fixture.damage }]);
    assert.equal(session.players.a.stats.kills, 1);
    assert.equal(session.players.a.stats.damage, 100);
    assert.equal(session.players.b.stats.deaths, 1);
    assert.equal(session.players.b.stats.survivalSeconds, 0.501);
    assert.equal(session.players.a.stats.kastRounds, 1);
    assert.equal(session.players.b.stats.kastRounds, 0);
    assert.equal(session.players.b.stats.saveRounds, 0);
    assert.equal(session.liveGameData!.scoreA, 1);
    assert.equal(session.liveGameData!.matchFinished, true);
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: { ...fixture.damage, eventId: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', occurredAtUnixMs: 2500 } }]);
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: fixture.closedRoundDamage }]);
    assert.equal(session.players.a.stats.damage, 100);
    send(session, [fixture.restoredStarted], { ...snap, stage: 'firstHalf', runtimeEpoch: 2, completedRounds: 0, scoreA: 0, currentRoundKey: 'telemetry:2:round-1' });
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    assert.equal(session.players.a.stats.kills || 0, 0);
    assert.equal(session.players.a.stats.kastRounds || 0, 0);
    push('player_death', fixture.death);
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: fixture.damage }]);
    assert.equal(session.players.a.stats.kills || 0, 0);
    assert.equal(session.players.a.stats.damage || 0, 0);
});

test('OT round 25 and later swapped-side rounds count by event players without old halftime controls', () => {
    const session = setup();
    const aT = [{ ...players[0], team: 'T' }, { ...players[1], team: 'CT' }];
    const list = [event(1, 'match_started'), event(2, 'round_started', 25), event(3, 'round_completed', 25),
        { ...event(4, 'round_started', 28), players: aT, teamAEngineSide: 'terrorist' as const },
        { ...event(5, 'round_completed', 28), players: aT, teamAEngineSide: 'terrorist' as const, winningEngineSide: 'terrorist' as const }];
    send(session, list, snapshot({ stage: 'overtime', completedRounds: 28, scoreA: 14, scoreB: 14, currentRoundKey: null, teamAEngineSide: 'terrorist', overtimeIndex: 1 }));
    assert.equal(session.players.a.stats.roundsPlayed, 2);
    assert.equal(session.players.a.sideStats.CT.roundsPlayed, 1);
    assert.equal(session.players.a.sideStats.T.roundsPlayed, 1);
    assert.equal(session.players.a.sideStats.CT.kastRounds, 1);
    assert.equal(session.players.a.sideStats.T.kastRounds, 1);
    assert.equal(session.players.b.stats.lostRoundsPlayed, 2);
    assert.ok(session.liveGameData!.roundStats![25]);
    assert.ok(session.liveGameData!.roundStats![28]);
    assert.equal(session.liveGameData!.teamLockLastAutoSideSwapCommandId, undefined);
    assert.equal(session.liveGameData!.scoreA, 14);
    assert.equal(session.liveGameData!.scoreB, 14);
    assert.equal(session.liveGameData!.matchFinished, false);
});

test('late earlier-round combat rebuilds subsequent round checkpoints while retaining later counters', () => {
    const session = setup();
    send(session, [event(1, 'match_started'), event(2, 'round_started'), event(3, 'round_completed'),
        event(4, 'round_started', 2), event(5, 'round_completed', 2)],
        snapshot({ completedRounds: 2, scoreA: 2, currentRoundKey: null }));
    const hurt = { type: 'player_hurt', payload: { matchId: session.matchId, revision: 1, runtimeEpoch: 1,
        roundNumber: 1, roundKey: 'runtime-stats:1:round-1', eventId: 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', occurredAtUnixMs: 105000,
        attackerSteamId: players[0].steamId, victimSteamId: players[1].steamId, attackerTeam: 'CT', victimTeam: 'T',
        damage: 30, rawDamage: 30, health: 70, weapon: 'ak47' } };
    applyPluginTelemetryBatch(session, [hurt]);
    assert.equal(session.players.a.stats.damage, 30);
    assert.equal(session.players.a.stats.roundsPlayed, 2);
    assert.equal(session.players.a.stats.kastRounds, 2);
    assert.equal(session.matchRuntimeStatsCheckpoints![2].players.a.stats.damage, 30);
    applyMatchRuntimeSnapshot(session, snapshot({ runtimeEpoch: 2, completedRounds: 1, scoreA: 1, currentRoundKey: null }));
    assert.equal(session.players.a.stats.damage, 30);
    assert.equal(session.players.a.stats.roundsPlayed, 1);
});

test('same-millisecond death/fire follow producer sequence despite HTTP arrival order', () => {
    const session = setup();
    send(session, [event(1, 'match_started'), event(2, 'round_started')]);
    const raw = { matchId: session.matchId, revision: 1, runtimeEpoch: 1, roundNumber: 1,
        roundKey: 'runtime-stats:1:round-1', occurredAtUnixMs: 105000 };
    const death = { ...raw, eventId: 'cccccccccccccccccccccccccccccccc', eventSequence: 3,
        attackerSteamId: players[0].steamId, victimSteamId: players[1].steamId, attackerTeam: 'CT', victimTeam: 'T', weapon: 'ak47' };
    routes().get('/api/plugin/event')!({ body: { matchId: session.matchId, type: 'player_death', payload: death } }, response());
    applyPluginTelemetryBatch(session, [
        { type: 'weapon_fire', payload: { ...raw, eventId: 'dddddddddddddddddddddddddddddddd', eventSequence: 1, steamId: players[0].steamId, team: 'CT', weapon: 'ak47' } },
        { type: 'weapon_fire', payload: { ...raw, eventId: 'eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee', eventSequence: 2, steamId: players[0].steamId, team: 'CT', weapon: 'ak47' } },
    ]);
    assert.equal(session.players.a.stats.killShotsTotal, 2);
    assert.equal(session.players.a.stats.killShotsCount, 1);
    assert.equal(session.players.a.stats.shotsFired, 2);
});

test('formal combat arriving before start heartbeat is buffered without advancing phase and survives web persistence', () => {
    const session = setup();
    applyMatchRuntimeSnapshot(session, snapshot({ stage: 'goingLive', currentRoundKey: null }));
    const raw = { matchId: session.matchId, revision: 1, runtimeEpoch: 1, roundNumber: 1,
        roundKey: 'runtime-stats:1:round-1', occurredAtUnixMs: 105000, eventId: 'ffffffffffffffffffffffffffffffff',
        steamId: players[0].steamId, team: 'CT', weapon: 'ak47' };
    routes().get('/api/plugin/events')!({ body: { matchId: session.matchId, events: [{ type: 'weapon_fire', payload: raw }] } }, response());
    assert.equal(session.phase, GamePhase.PreGameSetup);
    assert.equal(session.players.a.stats, undefined);
    send(session, [event(1, 'match_started'), event(2, 'round_started')]);
    assert.equal(session.players.a.stats.shotsFired, 1);
    const restored = deserializeSessionSnapshot(buildSessionSnapshotPayload(session))!;
    setSession(restored);
    send(restored, [event(3, 'round_completed')], snapshot({ completedRounds: 1, scoreA: 1, currentRoundKey: null }));
    applyPluginTelemetryBatch(restored, [{ type: 'weapon_fire', payload: raw }]);
    assert.equal(restored.players.a.stats.shotsFired, 1);
    assert.equal(restored.players.a.stats.roundsPlayed, 1);
    assert.equal(restored.players.a.stats.kastRounds, 1);
});

test('restore discards pending old epoch combat even when its start checkpoint never arrived', () => {
    const session = setup();
    send(session, [event(1, 'match_started')]);
    applyPluginTelemetryBatch(session, [{ type: 'weapon_fire', payload: { matchId: session.matchId,
        revision: 1, runtimeEpoch: 1, roundNumber: 1, roundKey: 'runtime-stats:1:round-1', occurredAtUnixMs: 105000,
        eventId: '11111111111111111111111111111111', steamId: players[0].steamId, team: 'CT', weapon: 'ak47' } }]);
    assert.equal(session.matchRuntimeStatsCheckpoints, undefined);
    send(session, [event(1, 'round_started', 1, 2)], snapshot({ runtimeEpoch: 2, currentRoundKey: 'runtime-stats:2:round-1' }));
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    assert.equal(session.players.a.stats.shotsFired, 0);
});

test('next-round combat leading the periodic old snapshot waits for its own authoritative start', () => {
    const session = setup();
    send(session, [event(1, 'match_started'), event(2, 'round_started')]);
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: { matchId: session.matchId,
        revision: 1, runtimeEpoch: 1, roundNumber: 2, roundKey: 'runtime-stats:1:round-2', occurredAtUnixMs: 125000,
        eventId: '22222222222222222222222222222222', attackerSteamId: players[0].steamId,
        victimSteamId: players[1].steamId, attackerTeam: 'CT', victimTeam: 'T',
        damage: 30, rawDamage: 30, health: 70, weapon: 'ak47' } }]);
    assert.equal(session.matchRuntime!.completedRounds, 0);
    assert.equal(session.players.a.stats.damage, 0);
    send(session, [event(3, 'round_completed'), event(4, 'round_started', 2)],
        snapshot({ completedRounds: 1, scoreA: 1, currentRoundKey: 'runtime-stats:1:round-2' }));
    assert.equal(session.players.a.stats.damage, 30);
    assert.equal(session.players.a.stats.roundsPlayed, 2);
    assert.equal(session.players.a.stats.kastRounds, 1);
});

test('hosted scoreboard waits for the missing final round before settling', () => {
    const session = setup();
    session.formalServer = { matchId: session.matchId, stage: 'ready', mapName: 'de_mirage' };
    session.matchOptions.undercoverModeEnabled = false;
    send(session, [event(1, 'match_started'), event(2, 'round_started')], snapshot({ lastEventSequence: 2 }));
    const heartbeat = routes().get('/api/plugin/heartbeat')!;
    const finish = (events: MatchRuntimeEvent[]) => heartbeat({ body: {
        formalHostMatchId: session.matchId, matchRuntimeEnabled: true, matchRuntimeProtocolVersion: 1,
        matchRuntime: snapshot({ stage: 'completed', lastEventSequence: 4, completedRounds: 13,
            scoreA: 13, currentRoundKey: null }), matchRuntimeEvents: events,
    } }, response());
    const done = event(4, 'match_completed');
    finish([done]);
    assert.equal(session.phase, GamePhase.LiveGame);
    finish([done, event(3, 'round_completed')]);
    assert.equal(session.phase, GamePhase.Scoreboard);
    assert.equal(session.players.a.stats.kastRounds, 1);
});

test('a new definition clears retired player and scoreboard counters but keeps the server observation', () => {
    const session = setup();
    send(session, [event(1, 'match_started'), event(2, 'round_started'), event(3, 'round_completed')]);
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    Object.assign(session.liveGameData!, { mapName: 'de_mirage', lastPluginHeartbeatAt: 222000,
        formalTelemetryPending: true, demoSegments: ['retired.dem'] });
    const next = snapshot({ revision: 2, stage: 'warmup', currentRoundKey: null, lastEventSequence: 1 });
    send(session, [{ ...event(1, 'warmup_started'), revision: 2 }], next);
    assert.equal(session.liveGameData!.mapName, 'de_mirage');
    assert.equal(session.liveGameData!.lastPluginHeartbeatAt, 222000);
    assert.notEqual(session.liveGameData!.formalStatsStarted, true);
    assert.notEqual(session.liveGameData!.formalTelemetryPending, true);
    assert.equal(session.liveGameData!.demoSegments, undefined);
    send(session, [event(2, 'match_started'), event(3, 'round_started')].map(e => ({ ...e, revision: 2 })),
        snapshot({ revision: 2, lastEventSequence: 3 }));
    assert.equal(session.players.a.stats.roundsPlayed, 1);
    assert.equal(session.players.a.sideStats.CT.roundsPlayed, 1);
    assert.equal(session.players.a.stats.kastRounds, 0);
});

test('late restored start after a partial heartbeat replaces the old round, not the latest server observation', () => {
    const session = setup();
    send(session, [event(1, 'match_started'), event(2, 'round_started'), event(3, 'round_completed')],
        snapshot({ completedRounds: 1, scoreA: 1, currentRoundKey: null, lastEventSequence: 3 }));
    assert.equal(session.players.b.stats.lostRoundsPlayed, 1);
    const replay = snapshot({ runtimeEpoch: 2, completedRounds: 1, scoreB: 1,
        currentRoundKey: null, lastEventSequence: 4 });
    const previous = [event(1, 'pause_started', 1, 2), event(2, 'pause_ended', 1, 2)];
    const end = { ...event(4, 'round_completed', 1, 2), winningEngineSide: 'terrorist' as const };
    send(session, [...previous, end], replay);
    assert.equal(session.matchRuntimeLastEventSequence, 2);
    session.liveGameData!.lastPluginHeartbeatAt = 222000;
    const damage = { ...event(3, 'player_hurt', 1, 2), eventId: 'c'.repeat(32), occurredAtUnixMs: 105000,
        attackerSteamId: players[0].steamId, victimSteamId: players[1].steamId, attackerTeam: 'CT',
        victimTeam: 'T', damage: 30, rawDamage: 30, health: 70, weapon: 'ak47' };
    applyPluginTelemetryBatch(session, [{ type: 'player_hurt', payload: damage }]);
    for (let repeat = 0; repeat < 2; repeat++)
        send(session, [...previous, event(3, 'round_started', 1, 2), end], replay);
    assert.equal(session.matchRuntimeStatsJournal?.[1].completed?.runtimeEpoch, 2);
    assert.equal(session.liveGameData!.lastPluginHeartbeatAt, 222000);
    assert.equal(session.liveGameData!.scoreB, 1);
    assert.equal(session.players.a.stats.damage, 30);
    assert.equal(session.players.a.stats.lostRoundsPlayed, 1);
    assert.equal(session.players.a.stats.roundsPlayed, 1);
});

test('旧比赛外层编号的快照和事件不能先推进新比赛再返回失败', async t => {
    const presence = t.mock.method(lobbyIdentityService, 'confirmLongTermPresence', async () => []);
    const handlers = routes();
    for (const path of ['/api/plugin/snapshot', '/api/plugin/event']) {
        const room = setup();
        const res = response();
        await handlers.get(path)!({ body: {
            matchId: 'previous-room', matchRuntimeEnabled: true, matchRuntimeProtocolVersion: 1,
            matchRuntime: snapshot(), matchRuntimeEvents: [event(1, 'match_started')], players: [],
        } }, res);
        assert.equal(res.code, 409);
        assert.equal(room.phase, GamePhase.PreGameSetup);
        assert.equal(room.matchRuntime, undefined);
        assert.equal(room.matchRuntimeLastEventSequence, undefined);
    }
    assert.equal(presence.mock.callCount(), 0);
});

test('异步确认后只应用最后成功的同场快照，不能覆写新局、结束阶段或新快照', async t => {
    let release: () => void;
    let slow = false;
    t.mock.method(lobbyIdentityService, 'confirmLongTermPresence', async () => {
        if (slow) await new Promise<void>(resolve => { release = resolve; });
        return [];
    });
    const handler = routes().get('/api/plugin/snapshot')!;
    const live = () => {
        const session = setup();
        session.phase = GamePhase.LiveGame;
        session.matchOptions.matchRuntimeEnabled = false;
        return session;
    };
    for (const next of ['latest', 'replaced', 'closed', 'rotated']) {
        const session = live();
        slow = true;
        const old = response();
        const waiting = handler({ body: { mapName: 'old', scoreCT: 1, players: [] } }, old);
        slow = false;
        if (next === 'latest') {
            const res = response();
            await handler({ body: { mapName: 'current', scoreCT: 3, players: [] } }, res);
            assert.equal(res.body.success, true);
        } else if (next === 'replaced') live();
        else if (next === 'closed') session.phase = GamePhase.Scoreboard;
        else session.matchId = 'rotated';
        release!();
        await waiting;
        assert.equal(old.body.ignored, true, next);
        assert.notEqual(session.liveGameData?.mapName, 'old');
        if (next === 'latest') {
            assert.equal(session.liveGameData?.scoreCT, 3);
            assert.equal(session.liveGameData?.mapName, 'current');
        }
    }
});

test('当在线记录写入失败时快照请求有明确响应，重试后仍可更新', async t => {
    const session = setup();
    session.phase = GamePhase.LiveGame;
    session.matchOptions.matchRuntimeEnabled = false;
    let fail = true;
    t.mock.method(lobbyIdentityService, 'confirmLongTermPresence', async () => {
        if (fail) throw Error('temporary store failure');
        return [];
    });
    const handler = routes().get('/api/plugin/snapshot')!;
    const req = { body: { mapName: 'Mirage', scoreCT: 2, players: [] } };
    const res = response();
    await handler(req, res);
    assert.equal(res.code, 503);
    assert.equal(res.body.success, false);
    assert.equal(session.liveGameData, undefined);
    fail = false;
    const retry = response();
    await handler(req, retry);
    assert.equal(retry.code, 200);
    assert.equal(session.liveGameData?.scoreCT, 2);
});

const jump = (sequence: number, round: number) => {
    const start = event(sequence, 'player_jump', round);
    return { type: start.type, payload: {
        ...start, eventId: sequence.toString(16).padStart(32, '0'), eventSequence: sequence,
        occurredAtUnixMs: start.occurredAtUnixMs! + 100, steamId: players[0].steamId, team: 'CT',
    } };
};

const combatBatch = (events: ReturnType<typeof jump>[]) => ({
    matchId: 'runtime-stats', revision: 1, runtimeEpoch: 1,
    through: events.at(-1)!.payload.eventSequence, incomplete: false, events,
});

test('未收到回合开始且缓冲已满时不确认整批；补齐开局后重传每个事件只计一次', () => {
    const session = setup();
    send(session, [event(1, 'match_started')]);
    const pending = combatBatch(Array.from({ length: 17 }, (_, i) => jump(i + 1, i + 1)));
    assert.equal(applyMatchCombatBatch(session, pending), 0);
    assert.equal(Object.keys(session.matchRuntimeStatsJournal!).length, 16);
    assert.equal(session.liveGameData!.formalTelemetryPending, true);
    send(session, [event(2, 'round_started')]);
    assert.equal(applyMatchCombatBatch(session, pending), 17);
    assert.equal(applyMatchCombatBatch(session, pending), 17);
    assert.equal(session.players.a.stats.jumpCount, 1);
    assert.equal(session.matchRuntimeStatsJournal![17].combat.length, 1);
    assert.equal(Object.values(session.matchRuntimeStatsJournal!).flatMap(entry => entry.combat).length, 17);
});

test('满缓存仍能确认已经收下的重试包，但不能丢掉同回合新事件', () => {
    const session = setup();
    send(session, [event(1, 'match_started')]);
    const first = jump(1, 1);
    const entry = { roundKey: first.payload.roundKey!, combat: Array(4096).fill(first) };
    session.matchRuntimeStatsJournal = { 1: entry };
    assert.equal(applyMatchCombatBatch(session, combatBatch([first])), 1);
    assert.equal(applyMatchCombatBatch(session, combatBatch([jump(2, 1)])), 0);
    assert.equal(entry.combat.length, 4096);
});

test('同一批跨回合、先后乱序的迟到事件按最早变化回放，重投不改变比分与统计', () => {
    const session = setup();
    const events = [event(1, 'match_started'), event(2, 'round_started'), event(3, 'round_completed'),
        event(4, 'round_started', 2)];
    send(session, events, snapshot({ scoreA: 1, completedRounds: 1, currentRoundKey: events[3].roundKey }));
    const batch = combatBatch([jump(1, 2), jump(2, 1), jump(3, 2), jump(4, 3)]);
    for (let i = 0; i < 2; i++) {
        assert.equal(applyMatchCombatBatch(session, batch), 4);
        assert.equal(session.players.a.stats.jumpCount, 3);
        assert.equal(session.liveGameData!.scoreA, 1);
    }
    send(session, [event(5, 'round_started', 3)]);
    assert.equal(session.players.a.stats.jumpCount, 4);
});
