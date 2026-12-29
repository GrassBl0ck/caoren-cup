import assert from 'node:assert/strict';
import test from 'node:test';
import { getAbilityCatalog } from '../ability-catalog';
import { sanitizeForPublic, sanitizeGameStateForViewer } from '../player-utils';
import releasedRoles from '../released-ability-roles.json';
import { createInitialSession } from '../session-manager';
import { GamePhase } from '../types';

const createAbilitySession = () => {
    const session = createInitialSession();
    session.players = {
        a1: { playerId: 'a1', name: 'A1', role: 'Player', rosterTeam: 'A', isReady: true, steamId: '76561198000000041' },
        a2: { playerId: 'a2', name: 'A2', role: 'Player', rosterTeam: 'A', isReady: true, steamId: '76561198000000042' },
        b1: { playerId: 'b1', name: 'B1', role: 'Player', rosterTeam: 'B', isReady: true, steamId: '76561198000000043' },
        b2: { playerId: 'b2', name: 'B2', role: 'Player', rosterTeam: 'B', isReady: true, steamId: '76561198000000044' },
        admin: { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true },
        spectator: { playerId: 'spectator', name: 'Spectator', role: 'Spectator', isReady: true },
    };
    session.teams.A.players = ['a1', 'a2'];
    session.teams.B.players = ['b1', 'b2'];
    return session;
};

test('public session exposes only the released ability catalog and isolates each viewer copy', () => {
    const session = createAbilitySession();
    const released = new Set(Object.keys(releasedRoles));
    const expectedCatalog = getAbilityCatalog().filter(ability => released.has(ability.id));

    for (const viewerId of ['a1', 'admin', 'spectator', null]) {
        const publicSession = sanitizeForPublic(session, viewerId);
        assert.deepEqual(publicSession.abilityCatalog, expectedCatalog);
        assert.notStrictEqual(publicSession.abilityCatalog, expectedCatalog);
        assert.notStrictEqual(publicSession.abilityCatalog[0], expectedCatalog[0]);
    }

    const firstPublicSession = sanitizeForPublic(session, 'a1');
    firstPublicSession.abilityCatalog[0].name = 'changed';
    firstPublicSession.abilityCatalog.push({ id: 'fake' });

    const secondPublicSession = sanitizeForPublic(session, 'a1');
    assert.deepEqual(secondPublicSession.abilityCatalog, expectedCatalog);
});

test('identity confirmation reason is private to the player and admin', () => {
    const session = createInitialSession();
    session.players.admin = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true };
    session.players.player = {
        playerId: 'player',
        name: 'Player',
        role: 'Player',
        isReady: false,
        identityLevel: 'temporary',
        confirmationState: 'mismatch',
        confirmationReason: 'steam_mismatch',
    };
    session.players.other = { playerId: 'other', name: 'Other', role: 'Player', isReady: false };

    assert.equal(sanitizeForPublic(session, 'player').players.player.confirmationReason, 'steam_mismatch');
    assert.equal(sanitizeForPublic(session, 'admin').players.player.confirmationReason, 'steam_mismatch');
    assert.equal(sanitizeForPublic(session, 'other').players.player.confirmationReason, undefined);
});

test('public state and postmatch matrices use room seat IDs throughout', () => {
    const session = createInitialSession();
    session.players.admin = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true };
    session.players.player = {
        playerId: 'player',
        name: 'Player',
        role: 'Player',
        isReady: false,
        steamId: '76561198000000041',
    };
    session.players.other = { playerId: 'other', name: 'Other', role: 'Player', isReady: false };

    const id = session.players.player.steamId!;
    session.matchRuntimeStatsJournal = { 1: { id } } as any;
    session.matchRestorePoints = [{ id }];
    session.liveGameData = { players: { [id]: { steamId: id } }, killMatrix: { [id]: { [id]: 2 } } } as any;
    for (const phase of [GamePhase.Lobby, GamePhase.Scoreboard]) {
        session.phase = phase;
        for (const viewer of ['player', 'admin', 'other', null]) {
            assert.equal(JSON.stringify(sanitizeForPublic(session, viewer)).includes(id), false);
        }
    }
    assert.deepEqual(sanitizeForPublic(session, 'other').liveGameData.killMatrix, { player: { player: 2 } });
});

test('undercover tasks are visible only to administrators and the released owner before scoreboard', () => {
    const session = createInitialSession();
    session.players.admin = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true };
    session.players.undercover = {
        playerId: 'undercover',
        name: 'Undercover',
        role: 'Player',
        gameRole: 'Undercover',
        isReady: false,
        taskGrid: { A1: { description: '秘密任务' } } as any,
        taskActionLog: [{ cellId: 'A1', action: 'MARK_COMPLETE' }] as any,
    };
    session.players.other = { playerId: 'other', name: 'Other', role: 'Player', isReady: false };

    assert.equal(sanitizeForPublic(session, 'admin').players.undercover.taskGrid.A1.description, '秘密任务');
    assert.equal(sanitizeForPublic(session, 'undercover').players.undercover.taskGrid, undefined);
    assert.equal(sanitizeForPublic(session, 'other').players.undercover.taskGrid, undefined);

    session.rolesReleased = true;
    assert.equal(sanitizeForPublic(session, 'undercover').players.undercover.taskGrid.A1.description, '秘密任务');
    assert.equal(sanitizeForPublic(session, 'undercover').players.undercover.taskActionLog.length, 1);
    assert.equal(sanitizeForPublic(session, 'other').players.undercover.taskGrid, undefined);
    assert.equal(sanitizeForPublic(session, 'other').players.undercover.taskActionLog, undefined);

    session.phase = GamePhase.Scoreboard;
    assert.equal(sanitizeForPublic(session, 'other').players.undercover.taskGrid.A1.description, '秘密任务');
    assert.equal(sanitizeForPublic(session, 'other').players.undercover.taskActionLog.length, 1);
});

test('a socket without current match membership receives only the simple match status', () => {
    const session = createInitialSession();
    session.players.player = { playerId: 'player', name: 'Private Player', role: 'Player', isReady: false };
    session.liveGameData = {
        scoreCT: 1, scoreT: 2, scoreA: 3, scoreB: 4, currentRound: 5, pluginConnected: true,
        winnerTeam: null, matchFinished: false, winTarget: 13, lastScoredRound: 4,
    };

    assert.deepEqual(sanitizeGameStateForViewer(session, null), { matchStatus: 'waiting' });
    session.phase = GamePhase.LiveGame;
    assert.deepEqual(sanitizeGameStateForViewer(session, null), { matchStatus: 'started' });
    session.phase = GamePhase.Scoreboard;
    assert.deepEqual(sanitizeGameStateForViewer(session, null), { matchStatus: 'ended' });
});

test('ability Ban exposes team votes and gives officials confirmation progress only', () => {
    const session = createAbilitySession();
    session.phase = GamePhase.AbilityBan;
    session.abilityBanState = {
        orderedPlayers: { A: ['a1', 'a2'], B: ['b1', 'b2'] },
        banCountPerTeam: 1,
        selections: {
            a1: ['medic'],
            a2: ['tank'],
            b1: ['assassin'],
            b2: ['witch'],
        },
        confirmedPlayerIds: ['a1', 'b1'],
        timeoutAt: 12345,
    };

    const stateForA = sanitizeForPublic(session, 'a1').abilityBanState;
    const stateForB = sanitizeForPublic(session, 'b1').abilityBanState;
    const stateForAdmin = sanitizeForPublic(session, 'admin').abilityBanState;
    const stateForSpectator = sanitizeForPublic(session, 'spectator').abilityBanState;
    const stateForAnonymous = sanitizeForPublic(session, null).abilityBanState;

    assert.deepEqual(stateForA.selections, { a1: ['medic'], a2: ['tank'] });
    assert.deepEqual(stateForA.confirmedPlayerIds, ['a1']);
    assert.deepEqual(stateForB.selections, { b1: ['assassin'], b2: ['witch'] });
    assert.deepEqual(stateForB.confirmedPlayerIds, ['b1']);
    assert.deepEqual(stateForAdmin.selections, {});
    assert.deepEqual(stateForAdmin.confirmedPlayerIds, ['a1', 'b1']);
    assert.deepEqual(stateForSpectator.selections, {});
    assert.deepEqual(stateForSpectator.confirmedPlayerIds, []);
    assert.deepEqual(stateForAnonymous.selections, {});
    assert.deepEqual(stateForAnonymous.confirmedPlayerIds, []);

    stateForAdmin.orderedPlayers.A.push('changed');
    stateForA.selections.a1.push('balance');
    stateForAdmin.confirmedPlayerIds.push('a2');
    assert.deepEqual(session.abilityBanState.orderedPlayers.A, ['a1', 'a2']);
    assert.deepEqual(session.abilityBanState.selections.a1, ['medic']);
    assert.deepEqual(session.abilityBanState.confirmedPlayerIds, ['a1', 'b1']);
});

test('resolved Ban exposes only the final banned abilities and no historical votes', () => {
    const session = createAbilitySession();
    session.phase = GamePhase.AbilityDraft;
    session.abilityBanState = {
        orderedPlayers: { A: ['a1', 'a2'], B: ['b1', 'b2'] },
        banCountPerTeam: 1,
        selections: { a1: ['medic'], b1: ['assassin'] },
        confirmedPlayerIds: ['a1', 'b1'],
        timeoutAt: 12345,
    };
    session.abilityDraftState = {
        batches: [{ team: 'A', playerIds: ['a1'] }],
        currentBatchIndex: 0,
        bannedAbilityIds: ['medic', 'assassin'],
        choices: {},
        confirmedPlayerIds: [],
        assignments: [],
        timeoutAt: 23456,
    };

    for (const viewerId of ['a1', 'b1', 'admin', 'spectator', null]) {
        const publicSession = sanitizeForPublic(session, viewerId);
        assert.equal(publicSession.abilityBanState, undefined);
        assert.deepEqual(publicSession.abilityDraftState.bannedAbilityIds, ['medic', 'assassin']);
    }
});

test('ability Draft hides the active batch from enemies but publishes completed batches', () => {
    const session = createAbilitySession();
    session.phase = GamePhase.AbilityDraft;
    session.abilityDraftState = {
        batches: [
            { team: 'A', playerIds: ['a1'] },
            { team: 'B', playerIds: ['b1', 'b2'] },
            { team: 'A', playerIds: ['a2'] },
        ],
        currentBatchIndex: 1,
        bannedAbilityIds: ['medic'],
        choices: {
            a1: 'tank',
            b1: 'assassin',
            b2: 'witch',
        },
        confirmedPlayerIds: ['a1', 'b1'],
        assignments: [
            { playerId: 'a1', team: 'A', abilityId: 'tank' },
            { playerId: 'b1', team: 'B', abilityId: 'assassin' },
        ],
        timeoutAt: 23456,
        failure: { code: 'TEST', message: 'test failure', failedAt: 20000 },
    };

    const stateForA = sanitizeForPublic(session, 'a2').abilityDraftState;
    const stateForB = sanitizeForPublic(session, 'b2').abilityDraftState;
    const stateForAdmin = sanitizeForPublic(session, 'admin').abilityDraftState;
    const stateForSpectator = sanitizeForPublic(session, 'spectator').abilityDraftState;
    const stateForAnonymous = sanitizeForPublic(session, null).abilityDraftState;

    assert.deepEqual(stateForA.choices, { a1: 'tank' });
    assert.deepEqual(stateForA.confirmedPlayerIds, ['a1']);
    assert.deepEqual(stateForA.assignments, [{ playerId: 'a1', team: 'A', abilityId: 'tank' }]);
    assert.deepEqual(stateForB.choices, { a1: 'tank', b1: 'assassin', b2: 'witch' });
    assert.deepEqual(stateForB.confirmedPlayerIds, ['a1', 'b1']);
    assert.deepEqual(stateForB.assignments, [
        { playerId: 'a1', team: 'A', abilityId: 'tank' },
        { playerId: 'b1', team: 'B', abilityId: 'assassin' },
    ]);
    assert.deepEqual(stateForAdmin.choices, session.abilityDraftState.choices);
    assert.deepEqual(stateForAdmin.confirmedPlayerIds, ['a1', 'b1']);
    assert.deepEqual(stateForAdmin.assignments, session.abilityDraftState.assignments);
    assert.deepEqual(stateForSpectator.choices, { a1: 'tank' });
    assert.deepEqual(stateForSpectator.confirmedPlayerIds, ['a1']);
    assert.deepEqual(stateForSpectator.assignments, [{ playerId: 'a1', team: 'A', abilityId: 'tank' }]);
    assert.deepEqual(stateForAnonymous.choices, { a1: 'tank' });
    assert.deepEqual(stateForAnonymous.confirmedPlayerIds, ['a1']);
    assert.deepEqual(stateForAnonymous.assignments, [{ playerId: 'a1', team: 'A', abilityId: 'tank' }]);

    assert.equal(sanitizeForPublic(session, 'a2').players.a2.steamId, undefined);
    assert.equal(sanitizeForPublic(session, 'b2').players.a2.steamId, undefined);
    assert.equal(sanitizeForPublic(session, 'admin').players.a2.steamId, undefined);
    assert.equal(sanitizeForPublic(session, 'spectator').players.a2.steamId, undefined);
    assert.equal(sanitizeForPublic(session, null).players.a2.steamId, undefined);

    stateForAdmin.batches[0].playerIds.push('changed');
    stateForAdmin.bannedAbilityIds.push('glass_cannon');
    stateForAdmin.choices.a1 = 'witch';
    stateForAdmin.confirmedPlayerIds.push('b2');
    stateForAdmin.assignments[0].abilityId = 'witch';
    stateForAdmin.failure.message = 'changed';
    assert.deepEqual(session.abilityDraftState.batches[0].playerIds, ['a1']);
    assert.deepEqual(session.abilityDraftState.bannedAbilityIds, ['medic']);
    assert.equal(session.abilityDraftState.choices.a1, 'tank');
    assert.deepEqual(session.abilityDraftState.confirmedPlayerIds, ['a1', 'b1']);
    assert.equal(session.abilityDraftState.assignments[0].abilityId, 'tank');
    assert.equal(session.abilityDraftState.failure?.message, 'test failure');
});

test('public final ability assignments do not share arrays or entries with session state', () => {
    const session = createAbilitySession();
    const assignment = { playerId: 'a1', team: 'A' as const, abilityId: 'tank' as const };
    session.phase = GamePhase.PreGameSetup;
    session.abilityDraftState = {
        batches: [{ team: 'A', playerIds: ['a1'] }],
        currentBatchIndex: 1,
        bannedAbilityIds: [],
        choices: { a1: 'tank' },
        confirmedPlayerIds: ['a1'],
        assignments: [assignment],
        timeoutAt: 23456,
    };
    session.abilityAssignments = [assignment];

    const publicSession = sanitizeForPublic(session, 'admin');
    publicSession.abilityAssignments.push({ playerId: 'b1', team: 'B', abilityId: 'witch' });
    publicSession.abilityAssignments[0].playerId = 'changed-player';
    publicSession.abilityAssignments[0].team = 'B';
    publicSession.abilityAssignments[0].abilityId = 'witch';

    assert.deepEqual(session.abilityAssignments, [
        { playerId: 'a1', team: 'A', abilityId: 'tank' },
    ]);
    assert.deepEqual(session.abilityDraftState.assignments, [
        { playerId: 'a1', team: 'A', abilityId: 'tank' },
    ]);

    const sessionWithoutAssignments = createAbilitySession();
    const publicSessionWithoutAssignments = sanitizeForPublic(sessionWithoutAssignments, 'admin');
    assert.equal(
        Object.prototype.hasOwnProperty.call(publicSessionWithoutAssignments, 'abilityAssignments'),
        false,
    );
});

test('public session exposes the phase-one ability start and roster gates without private data', () => {
    const session = createAbilitySession();
    session.phase = GamePhase.PreGameSetup;
    session.matchOptions.abilityModeEnabled = true;
    session.matchOptions.matchMode = 'competitive';
    session.abilityAssignments = [
        { playerId: 'a1', team: 'A', abilityId: 'tank' },
        { playerId: 'a2', team: 'A', abilityId: 'medic' },
        { playerId: 'b1', team: 'B', abilityId: 'witch' },
        { playerId: 'b2', team: 'B', abilityId: 'assassin' },
    ];

    const publicSession = sanitizeForPublic(session, 'a1');

    assert.equal(publicSession.abilityPhaseOnePolicy?.formalMatchStartBlocked, true);
    assert.equal(publicSession.abilityPhaseOnePolicy?.rosterMutationBlocked, true);
    assert.match(publicSession.abilityPhaseOnePolicy?.formalMatchStartMessage || '', /最终确认.*不能正式开赛/);
    assert.match(publicSession.abilityPhaseOnePolicy?.rosterMutationMessage || '', /终止本局.*返回大厅/);
});
