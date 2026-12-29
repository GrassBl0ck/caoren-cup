import assert from 'node:assert/strict';
import test from 'node:test';

import {
    applyMatchCombatBatch,
    applyMatchRuntimeHeartbeat,
    applyMatchRuntimeEvent,
    applyMatchRuntimeSnapshot,
} from './match-runtime-projection';
import { applyRuntimeCombatStatistics } from './match-runtime-statistics';
import type { MatchRuntimeEvent, MatchRuntimeSnapshot } from './match-runtime-types';
import { buildSessionSnapshotPayload, deserializeSessionSnapshot } from './session-persistence';
import { createInitialSession } from './session-manager';
import { clearFlowUndoHistory, exportFlowUndoState, pushFlowUndoCheckpoint } from './flow-undo-manager';
import { GamePhase } from './types';

const snapshot = (overrides: Partial<MatchRuntimeSnapshot> = {}): MatchRuntimeSnapshot => ({
    matchId: 'match-projection',
    revision: 2,
    runtimeEpoch: 4,
    stage: 'firstHalf',
    pauseState: 'running',
    scoreA: 3,
    scoreB: 2,
    completedRounds: 5,
    overtimeIndex: 0,
    overtimeRoundInStage: 0,
    teamAEngineSide: 'counterTerrorist',
    sideSwapPending: false,
    currentRoundKey: 'match-projection:4:round-6',
    lastEventSequence: 8,
    ...overrides,
});

const session = () => {
    const current = createInitialSession();
    current.bridgeProtocolCapabilities = { matchRuntime: 1, abilitySync: 1 };
    current.matchId = 'match-projection';
    current.matchOptions.matchController = 'caoren'; current.matchOptions.matchRuntimeEnabled = true;
    current.phase = GamePhase.PreGameSetup;
    return current;
};

const event = (sequence: number, type = 'match_started', runtimeEpoch = 4): MatchRuntimeEvent => ({
    sequence,
    type,
    matchId: 'match-projection',
    revision: 2,
    runtimeEpoch,
    roundKey: 'match-projection:4:round-1',
});

test('an early formal ability host cannot publish readiness or a live match during the draft', () => {
    const current = session();
    current.matchOptions.gameModeId = 'ability';
    current.matchOptions.abilityModeEnabled = true;
    for (const phase of [GamePhase.AbilityBan, GamePhase.AbilityDraft]) {
        current.phase = phase;
        const result = applyMatchRuntimeHeartbeat(current, {
            matchRuntimeEnabled: true,
            matchRuntime: snapshot(),
            matchRuntimeEvents: [event(1)],
        });
        assert.deepEqual(result, { snapshotApplied: false, eventsApplied: 0 });
        assert.equal(current.phase, phase);
        assert.equal(current.matchRuntime, undefined);
    }
});

test('snapshot projects score and identity without guessing that the match started', () => {
    const current = session();

    const result = applyMatchRuntimeSnapshot(current, snapshot());

    assert.equal(result.applied, true);
    assert.equal(current.phase, GamePhase.PreGameSetup);
    assert.equal(current.matchRuntime?.runtimeEpoch, 4);
    assert.equal(current.liveGameData?.scoreA, 3);
    assert.equal(current.liveGameData?.scoreB, 2);
    assert.equal(current.liveGameData?.currentRound, 6);
});

test('server-confirmed late addition keeps existing roles and promotes only the waiting player', () => {
    const current = session();
    current.players.early = { playerId: 'early', name: 'Early', role: 'Player',
        rosterTeam: 'A', isReady: true, gameRole: 'Undercover' };
    current.players.late = { playerId: 'late', name: 'Late', role: 'Spectator',
        isReady: false, steamId: '76561198000000003' };
    applyMatchRuntimeSnapshot(current, snapshot({ stage: 'readyCheck' }));
    const added = { ...event(1, 'roster_seat_added'), addedSeat: {
        seatId: 'late', steamId: '76561198000000003', roster: 'b' as const,
    } };
    assert.equal(applyMatchRuntimeEvent(current, added).applied, true);
    assert.equal(current.players.early.gameRole, 'Undercover');
    assert.equal(current.players.early.isReady, true);
    assert.equal(current.players.late.gameRole, 'Soldier');
    assert.equal(current.players.late.rosterTeam, 'B');
    assert.deepEqual(current.teams.B.players, ['late']);
    assert.equal(applyMatchRuntimeEvent(current, added).applied, false);
});

test('only explicit match_started promotes pregame to live and duplicates are ignored', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());

    const first = applyMatchRuntimeEvent(current, event(1));
    const duplicate = applyMatchRuntimeEvent(current, event(1));

    assert.equal(first.applied, true);
    assert.equal(current.phase, GamePhase.LiveGame);
    assert.equal(current.liveGameData?.formalStatsStarted, true);
    assert.equal(duplicate.applied, false);
    assert.equal(duplicate.code, 'DUPLICATE_OR_STALE_EVENT');
});

test('retries formal combat after a website outage without counting it twice or accepting a stale epoch', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());
    applyMatchRuntimeEvent(current, event(1, 'match_started'));
    applyMatchRuntimeEvent(current, { ...event(2, 'round_started'), occurredAtUnixMs: 100 });
    const payload = { ...event(10, 'player_hurt'), eventId: 'a'.repeat(32), eventSequence: 99,
        occurredAtUnixMs: 110, roundNumber: 1 };
    const batch = { matchId: current.matchId, revision: 2, runtimeEpoch: 4, through: 99,
        incomplete: false, events: [{ type: 'player_hurt', payload }] };
    assert.equal(applyMatchCombatBatch(current, { ...batch, runtimeEpoch: 3 }), 0);
    assert.equal(applyMatchCombatBatch(current, batch), 99);
    assert.equal(applyMatchCombatBatch(current, batch), 99);
    assert.equal(current.matchRuntimeStatsJournal?.[1].combat.length, 1);
    assert.equal(current.liveGameData?.formalTelemetryPending, true);

    applyMatchCombatBatch(current, { ...batch, through: 0, events: [] });
    assert.equal(current.liveGameData?.formalTelemetryPending, false);
});

test('old epoch events and mismatched matches cannot mutate the session', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());

    assert.equal(applyMatchRuntimeEvent(current, event(9, 'match_started', 3)).applied, false);
    assert.equal(applyMatchRuntimeEvent(current, { ...event(9), matchId: 'other' }).applied, false);
    assert.equal(current.phase, GamePhase.PreGameSetup);
});

test('new restore epoch resets event sequence only after its snapshot is accepted', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());
    applyMatchRuntimeEvent(current, event(8, 'round_completed'));

    const premature = applyMatchRuntimeEvent(current, event(1, 'round_started', 5));
    const restoredSnapshot = applyMatchRuntimeSnapshot(current, snapshot({ runtimeEpoch: 5, lastEventSequence: 0 }));
    const restoredEvent = applyMatchRuntimeEvent(current, event(1, 'round_started', 5));

    assert.equal(premature.applied, false);
    assert.equal(restoredSnapshot.applied, true);
    assert.equal(restoredEvent.applied, true);
    assert.equal(current.matchRuntimeEventEpoch, 5);
    assert.equal(current.matchRuntimeLastEventSequence, 1);
});

test('snapshot v3 preserves caoren runtime while v2 discards stale runtime state', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());
    current.matchRestorePoints = [{ roundNumber: 1, valveBackupFile: 'round1.txt' }];
    const payload = buildSessionSnapshotPayload(current);

    const restoredV3 = deserializeSessionSnapshot(payload);
    const restoredV2 = deserializeSessionSnapshot({ ...payload, version: 2 });

    assert.equal(payload.version, 3);
    assert.equal(restoredV3?.matchOptions.matchController, 'caoren');
    assert.equal(restoredV3?.matchRuntime?.runtimeEpoch, 4);
    assert.deepEqual(restoredV3?.matchRestorePoints, [{ roundNumber: 1, valveBackupFile: 'round1.txt' }]);
    assert.equal(restoredV2?.matchOptions.matchController, 'caoren');
    assert.equal(restoredV2?.matchRuntime, undefined);
    assert.equal(restoredV2?.matchRestorePoints, undefined);
});

test('heartbeat applies snapshot then ordered events', () => {
    const current = session();

    const result = applyMatchRuntimeHeartbeat(current, { matchRuntimeEnabled: true,
        matchRuntime: snapshot(),
        matchRuntimeEvents: [event(2, 'round_started'), event(1, 'match_started')],
        demoSegments: ['first.dem', '', 42 as unknown as string, 'second.dem'],
    });

    assert.equal(result.snapshotApplied, true);
    assert.equal(result.eventsApplied, 2);
    assert.equal(current.phase, GamePhase.LiveGame);
    assert.equal(current.matchRuntimeLastEventSequence, 2);
    assert.deepEqual(current.liveGameData?.demoSegments, ['first.dem', 'second.dem']);
});

test('malformed heartbeat event entries are ignored without throwing', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());

    assert.doesNotThrow(() => applyMatchRuntimeHeartbeat(current, { matchRuntimeEnabled: true,
        matchRuntimeEvents: [null, 'bad', { sequence: 'bad' }] as unknown as MatchRuntimeEvent[],
    }));
    assert.equal(current.matchRuntimeLastEventSequence, 0);
});

test('bridge restart heartbeat preserves persisted restore points and merges demo segments', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());
    current.matchRestorePoints = [{ roundNumber: 1, valveBackupFile: 'round1.txt' }];
    current.liveGameData!.demoSegments = ['before-restart.dem'];

    applyMatchRuntimeHeartbeat(current, { matchRuntimeEnabled: true,
        matchRuntime: snapshot({ runtimeEpoch: 0 }) as MatchRuntimeSnapshot,
        restorePoints: [],
        demoSegments: [],
    });

    assert.deepEqual(current.matchRestorePoints, [{ roundNumber: 1, valveBackupFile: 'round1.txt' }]);
    assert.deepEqual(current.liveGameData?.demoSegments, ['before-restart.dem']);

    applyMatchRuntimeHeartbeat(current, { matchRuntimeEnabled: true,
        matchRuntime: snapshot(),
        restorePoints: [{ roundNumber: 1, valveBackupFile: 'round1.txt' }],
        demoSegments: ['before-restart.dem', 'after-restart.dem'],
    });

    assert.deepEqual(current.liveGameData?.demoSegments, ['before-restart.dem', 'after-restart.dem']);
});

test('new epoch snapshot restores the full web stats checkpoint for its target round', () => {
    const current = session();
    current.players.a1 = {
        playerId: 'a1', name: 'A1', role: 'Player', isReady: true,
        stats: { kills: 3, damage: 450, firstDeaths: 1 },
        sideStats: { CT: { kills: 3 }, T: { kills: 0 } },
    } as any;
    applyMatchRuntimeSnapshot(current, snapshot({ completedRounds: 5, currentRoundKey: 'match-projection:4:round-6' }));
    applyMatchRuntimeEvent(current, event(1, 'match_started'));
    applyMatchRuntimeEvent(current, { ...event(9, 'round_started'), roundKey: 'match-projection:4:round-6' });
    current.players.a1.stats.kills = 9;
    current.players.a1.stats.damage = 999;
    current.players.a1.sideStats.CT.kills = 9;

    applyMatchRuntimeSnapshot(current, snapshot({
        runtimeEpoch: 5,
        completedRounds: 5,
        currentRoundKey: null,
        lastEventSequence: 0,
    }));

    assert.equal(current.players.a1.stats.kills, 3);
    assert.equal(current.players.a1.stats.damage, 450);
    assert.equal(current.players.a1.stats.firstDeaths, 1);
    assert.equal(current.players.a1.sideStats.CT.kills, 3);
});

test('late heartbeats cannot reopen a finished match or roll back its restore points', () => {
    const current = session();
    const send = (state: MatchRuntimeSnapshot) => applyMatchRuntimeHeartbeat(current, {
        matchRuntimeEnabled: true, matchRuntime: state, restorePoints: [state.scoreA],
    });
    const final = snapshot({ stage: 'completed', lastEventSequence: 50, scoreA: 13, scoreB: 8 });
    assert.equal(send(final).snapshotApplied, true);
    assert.equal(send(snapshot({ lastEventSequence: 49, scoreA: 12 })).snapshotApplied, false);
    assert.equal(current.liveGameData?.scoreA, 13);
    assert.equal(current.liveGameData?.matchFinished, true);
    assert.equal(current.liveGameData?.statsLocked, true);
    assert.deepEqual(current.matchRestorePoints, [13]);
    assert.equal(send(snapshot({ runtimeEpoch: 5, lastEventSequence: 0 })).snapshotApplied, true);
    assert.equal(current.liveGameData?.matchFinished, false);
});

test('a newer definition restarts its epoch and event cursor; a retired definition cannot return', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());
    applyMatchRuntimeEvent(current, event(8, 'match_aborted'));
    current.matchRestorePoints = [{ roundNumber: 1 }];
    current.matchRuntimeStatsJournal = { 1: { roundKey: 'old', combat: [] } };
    const next = snapshot({ revision: 3, runtimeEpoch: 1, stage: 'warmup', lastEventSequence: 1 });
    assert.deepEqual(applyMatchRuntimeHeartbeat(current, {
        matchRuntimeEnabled: true, matchRuntime: next,
        matchRuntimeEvents: [{ ...event(1, 'warmup_started', 1), revision: 3 }],
    }), { snapshotApplied: true, eventsApplied: 1 });
    assert.equal(current.matchRuntimeLastEventSequence, 1);
    assert.equal(current.matchRuntimeStatsJournal, undefined);
    assert.equal(current.matchRestorePoints, undefined);
    assert.equal(applyMatchRuntimeSnapshot(current, snapshot({ runtimeEpoch: 9 })).applied, false);
    assert.equal(current.matchRuntimeRevision, 3);
    assert.equal(current.matchRuntimeEventEpoch, 1);
});

test('a changed match id retires the old event cursor even when the epoch is reused', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot());
    applyMatchRuntimeEvent(current, event(8, 'match_aborted'));
    current.matchId = 'next';
    assert.equal(applyMatchCombatBatch(current, {
        matchId: 'match-projection', revision: 2, runtimeEpoch: 4, through: 0, events: [], incomplete: true,
    }), 0);
    assert.notEqual(current.liveGameData?.formalTelemetryIncomplete, true);
    assert.equal(applyRuntimeCombatStatistics(current, 'player_hurt', {
        ...event(9), eventId: 'a'.repeat(32), occurredAtUnixMs: 100,
    }), false);
    assert.equal(applyMatchRuntimeSnapshot(current, snapshot({ matchId: 'next', revision: 1 })).applied, true);
    assert.equal(current.matchRuntimeLastEventSequence, 0);
    assert.equal(applyMatchRuntimeEvent(current, { ...event(1), matchId: 'next', revision: 1 }).applied, true);
    assert.equal(current.phase, GamePhase.LiveGame);
});

test('a cleared controller still rejects a retired revision before the replacement loads', () => {
    const current = session();
    current.matchRuntimeRevision = 3;
    assert.equal(applyMatchRuntimeSnapshot(current, snapshot()).applied, false);
    assert.equal(current.matchRuntime, undefined);

    // Ability definitions use their confirmed sync revision, not the controller toggle counter.
    current.matchOptions.abilityModeEnabled = true;
    current.abilitySyncState = { matchId: current.matchId, revision: 2, status: 'confirmed',
        syncId: 'sync', catalogVersion: 'v1', contentDigest: 'digest', seatCount: 2 };
    assert.equal(applyMatchRuntimeSnapshot(current, snapshot()).applied, true);
});

test('a cumulative heartbeat waits for missing start, then replays pauses once without rolling back the score', () => {
    const current = session();
    const start = event(1);
    const round = event(2, 'round_started');
    const pause = event(3, 'pause_started');
    const resume = event(4, 'pause_ended');
    const send = (events: MatchRuntimeEvent[], lastEventSequence = 4) => applyMatchRuntimeHeartbeat(current, {
        matchRuntimeEnabled: true,
        matchRuntime: snapshot({ lastEventSequence, scoreA: lastEventSequence }),
        matchRuntimeEvents: events,
    });
    assert.equal(send([pause, round]).eventsApplied, 0);
    assert.equal(current.matchRuntimeLastEventSequence, 0);
    assert.deepEqual(send([pause, round, start], 3), { snapshotApplied: false, eventsApplied: 3 });
    assert.equal(current.liveGameData?.scoreA, 4);
    assert.equal(current.phase, GamePhase.LiveGame);
    assert.equal(send([resume, pause, round, start, resume]).eventsApplied, 1);
    assert.equal(current.matchRuntimeLastEventSequence, 4);
    assert.equal(send([event(99, 'match_aborted')]).eventsApplied, 0);
    assert.equal(current.liveGameData?.statsLocked, false);
});

test('overtime updates the published target and round cap, including after rollback', () => {
    const current = session();
    for (const index of [1, 2, 0]) {
        applyMatchRuntimeSnapshot(current, snapshot({ stage: index ? 'overtime' : 'secondHalf',
            runtimeEpoch: index ? index : 3, overtimeIndex: index, teamAEngineSide: 'terrorist',
            completedRounds: 20 + 6 * index, scoreA: 11 + 3 * index, scoreB: 9 + 3 * index }));
        const live = current.liveGameData!;
        assert.equal(live.roundLimit, 24 + 6 * index);
        assert.equal(live.winTarget, 13 + 3 * index);
    }
});

test('after an outage restore uses the first replayed round, not the latest heartbeat score', () => {
    const current = session();
    applyMatchRuntimeSnapshot(current, snapshot({ lastEventSequence: 3 }));
    applyMatchRuntimeEvent(current, event(1));
    applyMatchRuntimeEvent(current, event(2, 'round_started'));
    applyMatchRuntimeEvent(current, event(3, 'round_completed'));
    const replay = (sequence: number, type: string) => ({
        ...event(sequence, type, 5), roundKey: 'match-projection:5:round-1',
    });
    applyMatchRuntimeHeartbeat(current, {
        matchRuntimeEnabled: true,
        matchRuntime: snapshot({ runtimeEpoch: 5, completedRounds: 1, scoreA: 1, scoreB: 0,
            currentRoundKey: null, lastEventSequence: 4 }),
        matchRuntimeEvents: [replay(4, 'round_completed'), replay(3, 'round_started'),
            replay(1, 'pause_started'), replay(2, 'pause_ended')],
    });
    assert.equal(current.matchRuntimeStatsJournal?.[1].completed?.runtimeEpoch, 5);
    assert.equal(current.liveGameData?.scoreA, 1);
});

test('a formal start frees only its own pregame snapshots, even on delayed delivery', t => {
    t.after(() => clearFlowUndoHistory());
    const retired = session();
    const current = session();
    pushFlowUndoCheckpoint(current, {
        actionType: 'ADVANCE_PHASE', actorId: 'host', actorName: 'Host', summary: 'Ready',
    });
    const start = { matchRuntimeEnabled: true, matchRuntime: snapshot(), matchRuntimeEvents: [event(1)] };
    assert.equal(applyMatchRuntimeHeartbeat(retired, start).eventsApplied, 1);
    assert.equal(exportFlowUndoState().entries.length, 1);
    assert.equal(applyMatchRuntimeHeartbeat(current, start).eventsApplied, 1);
    assert.equal(current.phase, GamePhase.LiveGame);
    assert.equal(exportFlowUndoState().entries.length, 0);
});
