import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { promises as fs } from 'node:fs';
import test, { type TestContext } from 'node:test';
import { archiveRetentionDeadlines, createFormalArchiveWriter, pruneFormalArchives, FormalServerLifecycle, listFormalArchives, readFormalArchive } from './formal-server-lifecycle';
import { createInitialSession } from './session-manager';
import { GamePhase } from './types';
import type { MatchRuntimeSnapshot } from './match-runtime-types';

function createFormalAbilityDraft() {
    const session = createInitialSession();
    session.phase = GamePhase.AbilityBan;
    Object.assign(session.matchOptions, { gameModeId: 'ability', abilityModeEnabled: true, matchRuntimeEnabled: true, matchController: 'caoren' });
    session.selectedMap = 'Mirage';
    session.selectedSide = 'CT';
    return session;
}

test('an ordinary server cannot open a private ability instance or become its draft host', () => {
    const session = createFormalAbilityDraft();
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('unexpected launch'); },
        async archive() { return false; },
        async stop() { assert.fail('unexpected stop'); },
    });
    session.matchOptions.matchRuntimeEnabled = false;
    assert.equal(lifecycle.canRequestOpen(session), false);
    assert.equal(lifecycle.acceptsHeartbeat(session, session.matchId, 'de_mirage'), false);
    session.matchOptions.matchRuntimeEnabled = true;
    assert.equal(lifecycle.canRequestOpen(session), true);
    assert.equal(lifecycle.acceptsHeartbeat(session, undefined, 'de_mirage'), false);
});

test('early launch failure preserves the draft and only an explicit retry starts the instance again', async () => {
    const session = createFormalAbilityDraft();
    const deadline = session.timerEndAt = 1000;
    let starts = 0;
    const lifecycle = new FormalServerLifecycle({
        async start() { if (++starts === 1) throw new Error('launch failed'); },
        async archive() { return false; },
        async stop() { assert.fail('no cancellation requested'); },
    });
    assert.equal(lifecycle.acceptsHeartbeat(session, undefined, 'de_mirage'), false);
    await assert.rejects(lifecycle.open(session, () => {}), /launch failed/);
    lifecycle.poll(session, () => {});
    assert.equal(starts, 1);
    assert.equal(session.phase, GamePhase.AbilityBan);
    assert.equal(session.timerEndAt, deadline);
    assert.equal(lifecycle.canRequestOpen(session), true);
    await Promise.all([lifecycle.open(session, () => {}), lifecycle.open(session, () => {})]);
    assert.equal(starts, 2);
    assert.equal(lifecycle.acceptsHeartbeat(session, 'other-match', 'de_mirage'), false);
    assert.equal(lifecycle.acceptsHeartbeat(session, session.matchId, 'de_ancient'), false);
    lifecycle.observe(session, session.matchId, 'de_mirage', () => {});
    assert.equal(session.formalServer?.stage, 'ready');
    assert.equal(session.matchRuntime, undefined);
    // A restarted lifecycle honors the launch already recorded in the restored room.
    const restored = new FormalServerLifecycle({
        async start() { assert.fail('already launched for this match'); },
        async archive() { return false; },
        async stop() { assert.fail('no cancellation requested'); },
    });
    restored.poll(session, () => {});
    assert.equal(restored.canRequestOpen(session), false);
});

test('rollback waits for in-flight launch before stopping and ignores the stale instance', async () => {
    const room = createFormalAbilityDraft();
    const previousMatch = room.matchId;
    const stopped: string[] = [];
    let finishStart!: () => void;
    const launching = new Promise<void>(resolve => { finishStart = resolve; });
    const lifecycle = new FormalServerLifecycle({
        async start() { await launching; },
        async archive() { assert.fail('cancelled games are not archived'); },
        async stop(matchId) { stopped.push(matchId); },
    });
    const opened = lifecycle.open(room, () => {});
    room.phase = GamePhase.SidePick;
    room.matchId = createInitialSession().matchId;
    const retiring = lifecycle.retireEarlyServer(room, () => {});
    lifecycle.observe(room, previousMatch, 'de_mirage', () => assert.fail('cancelled instance became ready'));
    assert.equal(room.formalServer?.stage, 'cancelling');
    assert.deepEqual(stopped, []);
    finishStart();
    await Promise.all([opened, retiring]);
    assert.deepEqual(stopped, [previousMatch]);
    assert.equal(room.formalServer, undefined);
    assert.equal(lifecycle.acceptsHeartbeat(room, previousMatch, 'de_mirage'), false);
});

test('opens only one instance and only the expected instance and map mark it ready', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    session.matchOptions.matchRuntimeEnabled = true;
    session.matchOptions.matchController = 'caoren';
    session.selectedMap = 'Mirage';
    session.selectedSide = 'CT';
    const calls: string[] = [];
    const lifecycle = new FormalServerLifecycle({
        async start(matchId, map) { calls.push(matchId + ':' + map); },
        async stop() { assert.fail('cannot stop an unfinished match'); },
        async archive() { assert.fail('cannot archive an unfinished match'); },
    });

    await Promise.all([lifecycle.open(session, () => {}), lifecycle.open(session, () => {})]);
    assert.deepEqual(calls, [session.matchId + ':de_mirage']);
    lifecycle.observe(session, 'different-match', 'de_mirage', () => {});
    lifecycle.observe(session, session.matchId, 'de_ancient', () => {});
    assert.equal(session.formalServer?.stage, 'starting');
    lifecycle.observe(session, session.matchId, 'de_mirage', () => {});
    assert.equal(session.formalServer?.stage, 'ready');
});

test('game remains running until archived data is ready, then only its instance stops', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.Scoreboard;
    session.matchRuntime = { matchId: session.matchId, stage: 'completed', lastEventSequence: 11 } as MatchRuntimeSnapshot;
    session.matchRuntimeLastEventSequence = 11;
    session.formalServer = { matchId: session.matchId, mapName: 'de_mirage', stage: 'ready' };
    const stopped: string[] = [];
    let archived = false;
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('cannot start a finished match'); },
        async archive() { return archived; },
        async stop(matchId) { stopped.push(matchId); },
    });

    lifecycle.observe(session, session.matchId, 'de_mirage', () => {});
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(session.formalServer.stage, 'archiving');
    assert.deepEqual(stopped, []);

    archived = true;
    lifecycle.observe(session, session.matchId, 'de_mirage', () => {});
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(session.formalServer.stage, 'closed');
    assert.deepEqual(stopped, [session.matchId]);
});

test('resumes closing a settled instance after web restart without another game heartbeat', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.Scoreboard;
    session.matchRuntime = { matchId: session.matchId, stage: 'completed', lastEventSequence: 12 } as MatchRuntimeSnapshot;
    session.matchRuntimeLastEventSequence = 11;
    session.formalServer = { matchId: session.matchId, mapName: 'de_mirage', stage: 'stopping' };
    const stopped: string[] = [];
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('cannot start a finished match'); },
        async archive() { return true; },
        async stop(matchId) { stopped.push(matchId); },
    });
    lifecycle.poll(session, () => {});
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(stopped, []);

    session.matchRuntimeLastEventSequence = 12;
    session.liveGameData = { formalTelemetryPending: true } as NonNullable<typeof session.liveGameData>;
    lifecycle.poll(session, () => {});
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(stopped, []);

    session.liveGameData.formalTelemetryPending = false;
    lifecycle.poll(session, () => {});
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(session.formalServer.stage, 'closed');
    assert.deepEqual(stopped, [session.matchId]);
    lifecycle.poll(session, () => {});
    assert.deepEqual(stopped, [session.matchId]);
});

test('incomplete personal telemetry only blocks modes that settle player stats', async () => {
    for (const gameModeId of ['competitive', 'ability'] as const) {
        const session = createInitialSession();
        session.matchOptions.gameModeId = gameModeId;
        session.phase = GamePhase.Scoreboard;
        session.matchRuntime = { matchId: session.matchId, stage: 'completed', lastEventSequence: 7 } as MatchRuntimeSnapshot;
        session.matchRuntimeLastEventSequence = 7;
        session.liveGameData = { formalTelemetryIncomplete: true } as NonNullable<typeof session.liveGameData>;
        session.formalServer = { matchId: session.matchId, mapName: 'de_dust2', stage: 'ready' };
        let archived = false;
        const lifecycle = new FormalServerLifecycle({
            async start() { assert.fail('already complete'); },
            async archive() { archived = true; return true; },
            async stop() { assert.ok(archived); },
        });
        lifecycle.poll(session, () => {});
        await new Promise(resolve => setImmediate(resolve));
        assert.equal(archived, gameModeId === 'ability');
        assert.equal(session.formalServer.stage, gameModeId === 'ability' ? 'closed' : 'error');
    }
});

test('a missing initial game heartbeat allows the administrator to retry launch', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    session.matchOptions.matchRuntimeEnabled = true;
    session.matchOptions.matchController = 'caoren';
    session.selectedMap = 'Mirage';
    session.selectedSide = 'CT';
    let starts = 0;
    let now = 100;
    const lifecycle = new FormalServerLifecycle({
        async start() { starts++; },
        async archive() { return false; },
        async stop() { assert.fail('cannot stop an unfinished match'); },
    }, () => now);
    await lifecycle.open(session, () => {});
    lifecycle.poll(session, () => {});
    assert.equal(session.formalServer?.stage, 'starting');

    now += 45_000;
    lifecycle.poll(session, () => {});
    assert.equal(session.formalServer?.stage, 'error');
    await lifecycle.open(session, () => {});
    assert.equal(starts, 2);
});

function settledRoom() {
    const room = createInitialSession();
    room.phase = GamePhase.Scoreboard;
    room.matchOptions.gameModeId = 'competitive';
    room.matchRuntime = {
        matchId: room.matchId, revision: 1, runtimeEpoch: 1, stage: 'completed', lastEventSequence: 7,
    } as MatchRuntimeSnapshot;
    room.matchRuntimeLastEventSequence = 7;
    room.formalServer = { matchId: room.matchId, mapName: 'de_mirage', stage: 'ready' };
    return room;
}

const flushLifecycle = () => new Promise<void>(resolve => setImmediate(resolve));

for (const change of ['phase', 'revision', 'epoch', 'sequence', 'pending', 'incomplete', 'replacement', 'reused state'] as const) {
    test('late archive cannot stop after ' + change, async () => {
        const room = settledRoom();
        const originalId = room.matchId;
        const stops: string[] = [];
        let archives = 0;
        const lifecycle = new FormalServerLifecycle({
            async start() { assert.fail('unexpected launch'); },
            async archive() { archives++; return true; },
            async stop(id) { stops.push(id); },
        });
        let changes = 0;
        const changed = () => { changes++; };
        lifecycle.poll(room, changed);
        lifecycle.poll(room, changed);
        assert.equal(archives, 1);
        switch (change) {
            case 'phase': room.phase = GamePhase.LiveGame; break;
            case 'revision': room.matchRuntime!.revision++; break;
            case 'epoch': room.matchRuntime!.runtimeEpoch++; break;
            case 'sequence': room.matchRuntime!.lastEventSequence++; break;
            case 'pending':
            case 'incomplete':
                room.liveGameData = { formalTelemetryPending: change === 'pending',
                    formalTelemetryIncomplete: change === 'incomplete' } as NonNullable<typeof room.liveGameData>;
                break;
            case 'replacement': room.formalServer = { ...room.formalServer! }; break;
            case 'reused state':
                room.formalServer!.matchId = room.matchId = room.matchRuntime!.matchId = createInitialSession().matchId;
                break;
        }
        await flushLifecycle();
        assert.deepEqual(stops, []);
        assert.equal(changes, 1);
        const retry = settledRoom();
        retry.formalServer!.matchId = retry.matchId = retry.matchRuntime!.matchId = originalId;
        lifecycle.poll(retry, changed);
        // Heartbeats replace the snapshot even when the settlement is unchanged.
        retry.matchRuntime = { ...retry.matchRuntime! };
        await flushLifecycle();
        assert.deepEqual(stops, [originalId]);
        assert.equal(retry.formalServer?.stage, 'closed');
    });
}

test('late archive failure cannot mark a replacement as failed', async () => {
    const room = settledRoom();
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('unexpected launch'); },
        async archive() { throw new Error('old archive'); },
        async stop() { assert.fail('unexpected stop'); },
    });
    let changes = 0;
    lifecycle.poll(room, () => { changes++; });
    room.formalServer = { ...room.formalServer!, stage: 'ready' };
    await flushLifecycle();
    assert.equal(changes, 1);
    assert.equal(room.formalServer.stage, 'ready');
});

test('late archive failure cannot override a changed server stage', async () => {
    const room = settledRoom();
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('unexpected launch'); },
        async archive() { throw new Error('obsolete archive'); },
        async stop() { assert.fail('unexpected stop'); },
    });
    lifecycle.poll(room, () => {});
    room.formalServer!.stage = 'closed';
    await flushLifecycle();
    assert.equal(room.formalServer?.stage, 'closed');
});

test('late stop cannot publish to the next match', async () => {
    const room = settledRoom();
    let finish!: () => void;
    const stopped = new Promise<void>(resolve => { finish = resolve; });
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('unexpected launch'); },
        async archive() { return true; },
        async stop() { await stopped; },
    });
    let changes = 0;
    lifecycle.poll(room, () => { changes++; });
    await flushLifecycle();
    assert.equal(room.formalServer?.stage, 'stopping');
    room.matchId = createInitialSession().matchId;
    finish();
    await flushLifecycle();
    assert.equal(changes, 2);
});

test('restored cancellation retries once and targets only its original instance', async () => {
    const room = createFormalAbilityDraft();
    const oldId = createInitialSession().matchId;
    room.formalServer = { matchId: oldId, stage: 'cancelling', mapName: 'de_mirage', openedDuringAbilityDraft: true };
    const stops: string[] = [];
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('unexpected launch'); },
        async archive() { assert.fail('unexpected archive'); },
        async stop(id) {
            stops.push(id);
            if (stops.length === 1) throw new Error('retry');
        },
    });
    lifecycle.poll(room, () => {});
    lifecycle.poll(room, () => {});
    await flushLifecycle();
    assert.equal(room.formalServer.stage, 'cancelling');
    assert.deepEqual(stops, [oldId]);
    lifecycle.poll(room, () => {});
    await flushLifecycle();
    assert.deepEqual(stops, [oldId, oldId]);
    assert.equal(room.formalServer, undefined);
});

test('rollback waiting for launch cannot stop a reused state under its new ID', async () => {
    const room = createFormalAbilityDraft();
    const oldId = room.matchId;
    const stops: string[] = [];
    const lifecycle = new FormalServerLifecycle({
        async start() {},
        async archive() { assert.fail('unexpected archive'); },
        async stop(id) { stops.push(id); },
    });
    const opened = lifecycle.open(room, () => {});
    const retiring = lifecycle.retireEarlyServer(room, () => {});
    room.formalServer!.matchId = room.matchId = createInitialSession().matchId;
    room.formalServer!.stage = 'ready';
    await Promise.all([opened, retiring]);
    assert.deepEqual(stops, [oldId]);
    assert.equal(room.formalServer!.stage, 'ready');
});

test('late launch failure cannot mark a reused starting state as failed', async () => {
    const room = createFormalAbilityDraft();
    const lifecycle = new FormalServerLifecycle({
        async start() { throw new Error('old launch'); },
        async stop() { assert.fail('unexpected stop'); },
        async archive() { assert.fail('unexpected archive'); },
    });
    const opened = lifecycle.open(room, () => {});
    room.formalServer!.matchId = room.matchId = createInitialSession().matchId;
    await opened;
    assert.equal(room.formalServer?.stage, 'starting');
});

test('late cancellation failure leaves a replacement untouched', async () => {
    const room = createFormalAbilityDraft();
    const lifecycle = new FormalServerLifecycle({
        async start() {},
        async stop() { throw new Error('old cancellation'); },
        async archive() { assert.fail('unexpected archive'); },
    });
    await lifecycle.open(room, () => {});
    let changes = 0;
    const retiring = lifecycle.retireEarlyServer(room, () => { changes++; });
    room.formalServer = { ...room.formalServer!, stage: 'ready', message: undefined };
    await assert.rejects(retiring, /old cancellation/);
    assert.equal(changes, 1);
    assert.equal(room.formalServer.message, undefined);
});

test('restored stopping retries after stop failure without concurrent stops', async () => {
    const room = settledRoom();
    room.formalServer!.stage = 'stopping';
    const stops: string[] = [];
    const lifecycle = new FormalServerLifecycle({
        async start() { assert.fail('unexpected launch'); },
        async archive() { return true; },
        async stop(id) {
            stops.push(id);
            if (stops.length === 1) throw new Error('synthetic stop failure');
        },
    });
    lifecycle.poll(room, () => {});
    await flushLifecycle();
    assert.equal(room.formalServer?.stage, 'error');
    lifecycle.poll(room, () => {});
    lifecycle.poll(room, () => {});
    await flushLifecycle();
    assert.equal(room.formalServer?.stage, 'closed');
    assert.deepEqual(stops, [room.matchId, room.matchId]);
});

test('archive listing and details are available only to an identity that played in the match', async (t) => {
    const root = await mkdtemp(path.resolve(__dirname, '..', 'test-formal-archive-'));
    const prior = process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
    process.env.CAOREN_FORMAL_ARCHIVE_ROOT = root;
    t.after(async () => {
        if (prior === undefined) delete process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
        else process.env.CAOREN_FORMAL_ARCHIVE_ROOT = prior;
        await rm(root, { recursive: true, force: true });
    });
    const primary = '76561198000000451';
    const played = '76561198000000452';
    const stranger = '76561198000000453';
    const own = 'c0000000-0000-4000-8000-000000000001';
    const other = 'c0000000-0000-4000-8000-000000000002';
    const archivedAt = Date.now();
    const demo = `round_${own}_segment1.dem`;
    for (const [matchId, steamId] of [[own, played], [other, stranger]]) {
        const dir = path.join(root, matchId);
        await mkdir(dir);
        await writeFile(path.join(dir, 'match.json'), JSON.stringify({
            matchId, mapName: 'de_mirage', scoreA: 13, scoreB: 8, archivedAt,
            players: [{ name: '玩家', steamId, team: 'A' }], demos: [demo, '../unsafe.dem'],
        }));
    }
    assert.deepEqual(await listFormalArchives([primary, played]), [{
        matchId: own, mapName: 'de_mirage', scoreA: 13, scoreB: 8, archivedAt,
    }]);
    assert.equal(await readFormalArchive(other, [primary, played]), undefined);
    assert.deepEqual((await readFormalArchive(own, [primary, played]))?.result.players, [{ name: '玩家', team: 'A' }]);
    assert.deepEqual((await readFormalArchive(own, [primary, played]))?.result.demos, [demo]);
    const manifestFile = path.join(root, own, 'match.json');
    const manifest = JSON.parse(await readFile(manifestFile, 'utf8'));
    manifest.personalStatsEnabled = false;
    Object.assign(manifest.players[0], { stats: { kills: 20 }, finalScore: 1, scoreBreakdown: { kills: 20 } });
    await writeFile(manifestFile, JSON.stringify(manifest));
    const teamOnly = (await readFormalArchive(own, [played]))?.result;
    assert.equal(teamOnly?.personalStatsEnabled, false);
    assert.deepEqual(teamOnly?.players, [{ name: '玩家', team: 'A' }]);
    assert.deepEqual(teamOnly?.demos, [demo]);
    manifest.archivedAt = Date.now() - 180 * 24 * 60 * 60 * 1000;
    await writeFile(manifestFile, JSON.stringify(manifest));
    assert.equal(await readFormalArchive(own, [played]), undefined);
});


test('archive retention counts 180 days locally and three calendar years for private storage', () => {
    const start = Date.UTC(2024, 1, 29, 12);
    assert.deepEqual(archiveRetentionDeadlines(start), {
        serverExpiresAt: start + 180 * 86400000,
        cloudExpiresAt: Date.UTC(2027, 1, 28, 12),
    });
});

function setRecordsRoot(directory?: string) {
    const previous = process.env.CAOREN_RECORDS_ROOT;
    if (directory === undefined) delete process.env.CAOREN_RECORDS_ROOT;
    else process.env.CAOREN_RECORDS_ROOT = directory;
    return () => {
        if (previous === undefined) delete process.env.CAOREN_RECORDS_ROOT;
        else process.env.CAOREN_RECORDS_ROOT = previous;
    };
}

test('managed storage removes only expired archives and existing source recordings', async (t) => {
    t.after(setRecordsRoot());
    const root = await mkdtemp(path.resolve(__dirname, '..', 'test-retention-'));
    t.after(() => rm(root, { recursive: true, force: true }));
    const local = path.join(root, 'local');
    const mirror = path.join(root, 'mirror');
    const source = path.join(root, 'source');
    await Promise.all([mkdir(local), mkdir(mirror), mkdir(source)]);
    const now = Date.UTC(2026, 9, 1);
    const older = Date.UTC(2022, 0, 1);
    const retained = Date.UTC(2026, 8, 1);
    const id = (n: number) => 'c0000000-0000-4000-8000-' + String(n).padStart(12, '0');
    const create = async (where: string, n: number, time: number, extra = false) => {
        const directory = path.join(where, id(n));
        const demo = 'round_' + id(n) + '_segment1.dem';
        await mkdir(directory);
        await writeFile(path.join(directory, 'match.json'), JSON.stringify({ matchId: id(n), archivedAt: time, demos: [demo] }));
        await writeFile(path.join(directory, demo), 'fixture');
        if (extra) await writeFile(path.join(directory, 'keep.txt'), 'unmanaged');
        return demo;
    };
    const original = await create(local, 1, older);
    await writeFile(path.join(source, original), 'fixture source');
    await create(local, 2, retained);
    await create(local, 3, older, true);
    await create(mirror, 4, Date.UTC(2025, 0, 1));
    await create(mirror, 5, older);
    assert.equal(await pruneFormalArchives({
        CAOREN_FORMAL_ARCHIVE_ROOT: local, CAOREN_FORMAL_DEMO_ROOT: source,
        CAOREN_FORMAL_PRIVATE_ARCHIVE_ROOT: mirror,
    }, now), 2);
    await assert.rejects(readFile(path.join(source, original)), { code: 'ENOENT' });
    await assert.rejects(readFile(path.join(local, id(1), 'match.json')), { code: 'ENOENT' });
    await assert.rejects(readFile(path.join(mirror, id(5), 'match.json')), { code: 'ENOENT' });
    await readFile(path.join(local, id(2), 'match.json'));
    await readFile(path.join(local, id(3), 'keep.txt'));
    await readFile(path.join(mirror, id(4), 'match.json'));
});

test('retention with records enabled keeps an unreadable result without blocking unrelated archives', async t => {
    const root = await mkdtemp(path.resolve(__dirname, '..', 'test-retention-store-'));
    t.after(() => rm(root, { recursive: true, force: true }));
    const storage = path.join(root, 'records');
    t.after(setRecordsRoot(storage));
    const server = path.join(root, 'server');
    const now = Date.now();
    const broken = 'c0000000-0000-4000-8000-000000000001';
    const healthy = 'c0000000-0000-4000-8000-000000000002';
    const result = (id: string) => path.join(storage, 'matches', id + '.json');
    await mkdir(path.dirname(result(broken)), { recursive: true });
    await writeFile(result(broken), '{');
    for (const matchId of [broken, healthy]) {
        const folder = path.join(server, matchId);
        const demo = 'round_' + matchId + '_segment1.dem';
        await mkdir(folder, { recursive: true });
        await writeFile(path.join(folder, 'match.json'), JSON.stringify({
            matchId, mapName: 'de_nuke', archivedAt: now - 200 * 86400000, scoreA: 13, scoreB: 8,
            players: [{ steamId: '76561198000000453', name: 'A', team: 'A' }], demos: [demo],
        }));
        await writeFile(path.join(folder, demo), 'fixture');
    }
    const prune = () => pruneFormalArchives({ CAOREN_FORMAL_ARCHIVE_ROOT: server }, now);
    assert.equal(await prune(), 1);
    assert.equal(await readFile(result(broken), 'utf8'), '{');
    await readFile(path.join(server, broken, 'round_' + broken + '_segment1.dem'));
    assert.ok(JSON.parse(await readFile(result(healthy), 'utf8')).formal);
    await assert.rejects(readFile(path.join(server, healthy, 'match.json')), { code: 'ENOENT' });
    assert.equal(await prune(), 0);
});

async function archiveFixture(t: TestContext) {
    t.after(setRecordsRoot());
    const root = await mkdtemp(path.resolve(__dirname, '..', 'test-settlement-'));
    t.after(() => rm(root, { recursive: true, force: true }));
    const room = settledRoom();
    Object.assign(room.matchRuntime!, { scoreA: 13, scoreB: 8 });
    const name = 'test_' + room.matchId + '_one.dem';
    room.liveGameData = {
        scoreCT: 13, scoreT: 8, scoreA: 13, scoreB: 8, winnerTeam: 'A', currentRound: 21,
        pluginConnected: true, matchFinished: true, winTarget: 13, lastScoredRound: 21, demoSegments: [name],
    };
    const source = path.join(root, name);
    const copy = path.join(root, room.matchId, name);
    const manifest = path.join(root, room.matchId, 'match.json');
    const data = Buffer.concat([Buffer.from('PBDEMS2\0'), Buffer.alloc(64)]);
    await writeFile(source, data);
    let now = Date.now() - 3000;
    const writer = createFormalArchiveWriter(root, root, () => now);
    assert.equal(await writer(room), false);
    now += 2000;
    return { root, writer, room, source, copy, manifest, data };
}

test('只有本场结算与完整录像可以复用；损坏或错场的已发布归档不被覆盖', async t => {
    const { writer, room, source, copy, manifest, data } = await archiveFixture(t);
    assert.equal(await writer(room), true);
    const original = await readFile(manifest, 'utf8');
    const saved = JSON.parse(original);
    await rm(source);
    assert.equal(await writer(room), true);
    for (const bad of ['{', JSON.stringify({ ...saved, matchId: createInitialSession().matchId }),
        JSON.stringify({ ...saved, scoreA: 0 }), JSON.stringify({ ...saved, demos: [] })]) {
        await writeFile(manifest, bad);
        await assert.rejects(writer(room), /归档/);
        assert.equal(await readFile(manifest, 'utf8'), bad);
    }
    await writeFile(manifest, original);
    await rm(copy);
    await assert.rejects(writer(room), /归档/);
    await writeFile(copy, Buffer.alloc(data.length));
    await assert.rejects(writer(room), /归档/);
    await writeFile(copy, data);
    assert.equal(await writer(room), true);
});

test('录像复制时结算已撤销，不发布旧结果；恢复后可重新归档', async t => {
    const { writer, room, manifest } = await archiveFixture(t);
    let current = true;
    const copy = fs.copyFile;
    t.mock.method(fs, 'copyFile', async (...args: Parameters<typeof copy>) => {
        await copy(...args);
        current = false;
    }, { times: 1 });
    assert.equal(await writer(room, () => current), false);
    await assert.rejects(readFile(manifest), { code: 'ENOENT' });
    current = true;
    assert.equal(await writer(room, () => current), true);
    assert.equal(JSON.parse(await readFile(manifest, 'utf8')).scoreA, 13);
});

test('结算清单替换失败不留下阻碍清理的临时文件，重试成功', async t => {
    const { writer, room, manifest, copy } = await archiveFixture(t);
    const rename = fs.rename;
    t.mock.method(fs, 'rename', async (...args: Parameters<typeof rename>) => {
        if (args[1] === manifest) throw Object.assign(new Error('full'), { code: 'ENOSPC' });
        return rename(...args);
    });
    await assert.rejects(writer(room), { code: 'ENOSPC' });
    assert.deepEqual(await fs.readdir(path.dirname(manifest)), [path.basename(copy)]);
    t.mock.restoreAll();
    assert.equal(await writer(room), true);
    assert.equal(JSON.parse(await readFile(manifest, 'utf8')).scoreB, 8);
});
