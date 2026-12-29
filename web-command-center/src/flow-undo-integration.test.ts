import assert from 'node:assert/strict';
import test from 'node:test';
import {
    clearFlowUndoHistory,
    exportFlowUndoState,
    getFlowUndoStatus,
    pushFlowUndoCheckpoint,
} from './flow-undo-manager';
import { clearAllFlowTimers } from './game-timers';
import { createInitialSession, getSession, setSession } from './session-manager';
import { registerSocketHandlers } from './socket-handlers';
import {
    advancePhase, finishAbilityBan, finishAbilityBanIfReady, finishAbilityDraftBatch, injectFlowBroadcast,
    markGameModeLiveFromRuntime, pollAbilityFlowTimeouts, resumeRestoredPregameFlow,
} from './game-flow-manager';
import { cancelPluginCommands, enqueuePluginCommand, getPluginCommand, takeQueuedPluginCommands } from './plugin-command-queue';
import { readConfiguredAbilityRoleIds } from './ability-role-pool';
import { playerTurnKey, sanitizeGameStateForViewer } from './player-utils';
import { GamePhase, Player, WsEvents } from './types';
import { lobbyIdentityService } from './identity/identity-runtime';

class FakeSocket {
    readonly data: Record<string, any> = {};
    readonly handshake = { address: '127.0.0.1', secure: false, headers: {} as Record<string, string> };
    readonly emitted: Array<{ event: string; payload: any }> = [];
    private readonly handlers = new Map<string, (payload: any) => any>();
    constructor(readonly id: string) {}
    on(event: string, handler: (payload: any) => any) { this.handlers.set(event, handler); }
    emit(event: string, payload: any) { this.emitted.push({ event, payload }); }
    join() {}
    leave() {}
    async trigger(event: string, payload: any) {
        const handler = this.handlers.get(event);
        if (!handler) throw new Error(`missing handler: ${event}`);
        await handler(payload);
    }
}

class FakeIo {
    readonly sockets = { sockets: new Map<string, FakeSocket>() };
    readonly broadcasts: Array<{ room?: string; event: string; payload: any }> = [];
    private connectionHandler?: (socket: FakeSocket) => void;
    on(event: string, handler: (socket: FakeSocket) => void) {
        if (event === 'connection') this.connectionHandler = handler;
    }
    connect(socket: FakeSocket) {
        this.sockets.sockets.set(socket.id, socket);
        this.connectionHandler?.(socket);
    }
    to(room: string) {
        return { emit: (event: string, payload: any) => this.broadcasts.push({ room, event, payload }) };
    }
    emit(event: string, payload: any) { this.broadcasts.push({ event, payload }); }
}

const player = (playerId: string, name: string, role: Player['role'] = 'Player'): Player => ({
    playerId, name, role, isReady: false, isOnline: true,
    identityId: playerId, lobbyReady: 'self', steamId: '76561198000000001',
});

const undoPayload = (session: ReturnType<typeof createInitialSession>, actor: Player) => {
    const status = getFlowUndoStatus(session, actor);
    return {
        expectedPhase: session.phase,
        expectedHistoryDepth: status.historyDepth,
        expectedEntryId: status.latest?.id,
    };
};

test.afterEach(() => {
    clearAllFlowTimers();
    if (getSession().rollTimeout) clearTimeout(getSession().rollTimeout);
    getSession().rollTimeout = undefined;
    clearFlowUndoHistory();
});

test('old duel socket settings are rejected before any session change in lobby, pregame or live', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    session.players[admin.playerId] = admin;
    session.playerOrder.push(admin.playerId);
    session.matchOptions.undercoverModeEnabled = true;
    setSession(session);
    const io = new FakeIo();
    let effects = 0;
    registerSocketHandlers(io as any, {
        broadcastState() { effects++; },
        notifyMessage() { effects++; },
        persistSessionNow() { effects++; },
    });
    const socket = new FakeSocket('admin-socket');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;

    for (const phase of [GamePhase.Lobby, GamePhase.PreGameSetup, GamePhase.LiveGame]) {
        session.phase = phase;
        const before = structuredClone(session);
        for (const [action, payload] of [
            ['DUEL_SET_MAP', { map: 'AIM Map', workshopId: '3084291314' }],
            ['DUEL_SET_ROUNDS', { rounds: { pistol: 3, rifle: 20, sniper: 10 } }],
            ['DUEL_SET_UTILITY_MODE', { utilityMode: 'full' }],
        ] as const) {
            const offset = socket.emitted.length;
            await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action, payload });
            assert.deepEqual(session, before);
            assert.equal(socket.emitted.length, offset + 1);
            assert.equal(socket.emitted[offset].event, WsEvents.NOTIFICATION);
            assert.match(socket.emitted[offset].payload.message, /\/gm/);
        }
    }
    assert.equal(effects, 0);
});

test('a saved duel cannot advance to start, but its scoreboard can still reopen a regular lobby', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    session.players[admin.playerId] = admin;
    session.playerOrder.push(admin.playerId);
    session.matchOptions.matchMode = 'duel';
    setSession(session);
    const io = new FakeIo();
    let persisted = 0;
    registerSocketHandlers(io as any, {
        broadcastState() {}, notifyMessage() {}, persistSessionNow() { persisted++; },
    });
    const socket = new FakeSocket('admin-socket');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;
    const advance = () => socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'ADVANCE_PHASE' });

    for (const phase of [GamePhase.Lobby, GamePhase.PreGameSetup]) {
        session.phase = phase;
        const before = structuredClone(session);
        await advance();
        assert.deepEqual(session, before);
        assert.match(socket.emitted[socket.emitted.length - 1].payload.message, /\/gm/);
    }
    assert.equal(persisted, 0);
    assert.equal(exportFlowUndoState().entries.length, 0);

    session.phase = GamePhase.Scoreboard;
    await advance();
    assert.notEqual(getSession().sessionId, session.sessionId);
    assert.equal(getSession().phase, GamePhase.Lobby);
    assert.equal(getSession().matchOptions.matchMode, 'competitive');
    assert.equal(getSession().players[admin.playerId]?.role, 'Admin');
    assert.equal(persisted, 1);
});

test('admin can undo phase advance, forced draft assignment, and forced map ban in LIFO order', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    const captainA = player('captain-a', 'Captain A');
    const captainB = player('captain-b', 'Captain B');
    const target = player('target', 'Target');
    for (const item of [admin, captainA, captainB, target]) {
        session.players[item.playerId] = item;
        session.playerOrder.push(item.playerId);
    }
    setSession(session);
    const io = new FakeIo();
    let persisted = 0;
    registerSocketHandlers(io as any, {
        broadcastState() {},
        notifyMessage() {},
        persistSessionNow() { persisted += 1; },
    });
    const socket = new FakeSocket('admin-socket');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;

    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'ADVANCE_PHASE' });
    assert.equal(session.phase, GamePhase.CaptainSelection);
    assert.equal(exportFlowUndoState().entries.length, 1);
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload: undoPayload(session, admin),
    });
    assert.equal(session.phase, GamePhase.Lobby);
    assert.deepEqual(session.captains, { A: null, B: null });

    session.phase = GamePhase.PlayerDraft;
    session.captains = { A: captainA.playerId, B: captainB.playerId };
    session.teams.A.players = [captainA.playerId];
    session.teams.B.players = [captainB.playerId];
    captainA.rosterTeam = 'A';
    captainB.rosterTeam = 'B';
    target.rosterTeam = undefined;
    session.draftOrder = ['A'];
    session.draftOriginalOrder = ['A'];
    session.draftIndex = 0;
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId,
        action: 'ASSIGN_ROSTER_TEAM',
        payload: { playerId: target.playerId, team: 'A' },
    });
    assert.equal(target.rosterTeam, 'A');
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload: undoPayload(session, admin),
    });
    assert.equal(session.phase, GamePhase.PlayerDraft);
    assert.equal(target.rosterTeam, undefined);
    assert.equal(session.draftIndex, 0);

    session.phase = GamePhase.MapBan;
    session.mapPool = ['Dust II', 'Inferno'];
    session.bannedMaps = [];
    session.banSequence = ['A'];
    session.currentBanTeam = 'A';
    session.mapVote = { team: 'A', votes: { [captainA.playerId]: 'Dust II' }, timeoutAt: Date.now() + 10_000, banCount: 1 };
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId,
        action: 'ADMIN_BAN_MAP',
        payload: { map: 'Dust II' },
    });
    assert.equal(session.phase, GamePhase.SidePick);
    assert.deepEqual(session.bannedMaps, ['Dust II']);
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload: undoPayload(session, admin),
    });
    assert.equal(session.phase, GamePhase.MapBan);
    assert.deepEqual(session.bannedMaps, []);
    assert.deepEqual(session.mapVote?.votes, { [captainA.playerId]: 'Dust II' });
    assert.ok(Number(session.mapVote?.timeoutAt) > Date.now());
    assert.ok(persisted >= 6);
});

test('Gamemode runtime enters LiveGame and clears pregame undo history', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    session.players.admin = admin;
    session.playerOrder = ['admin'];
    session.phase = GamePhase.PreGameSetup;
    session.matchOptions.undercoverModeEnabled = false;
    pushFlowUndoCheckpoint(session, {
        actionType: 'ADVANCE_PHASE', actorId: admin.playerId, actorName: admin.name, summary: '赛前历史',
    });
    setSession(session);
    const io = new FakeIo();
    registerSocketHandlers(io as any, { broadcastState() {}, notifyMessage() {}, persistSessionNow() {} });
    const socket = new FakeSocket('admin-live');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;

    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'ADVANCE_PHASE' });

    assert.equal(session.phase, GamePhase.PreGameSetup);
    assert.equal(exportFlowUndoState().entries.length, 1);
    assert.equal(markGameModeLiveFromRuntime('competitive'), true);
    assert.equal(session.phase, GamePhase.LiveGame);
    assert.equal(exportFlowUndoState().entries.length, 0);
});

test('no-op assignment and duel LiveGame assignment do not create undo history', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    const target = player('target', 'Target');
    session.players = { admin, target };
    session.playerOrder = ['admin', 'target'];
    session.phase = GamePhase.PlayerDraft;
    target.rosterTeam = 'A';
    session.teams.A.players = ['target'];
    session.draftOrder = ['A'];
    session.draftOriginalOrder = ['A'];
    setSession(session);
    const io = new FakeIo();
    registerSocketHandlers(io as any, { broadcastState() {}, notifyMessage() {}, persistSessionNow() {} });
    const socket = new FakeSocket('admin-noop');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;

    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId,
        action: 'ASSIGN_ROSTER_TEAM',
        payload: { playerId: target.playerId, team: 'A' },
    });
    assert.equal(exportFlowUndoState().entries.length, 0);

    session.phase = GamePhase.LiveGame;
    session.matchOptions.matchMode = 'duel';
    session.liveGameData = {
        scoreCT: 0, scoreT: 0, scoreA: 0, scoreB: 0, currentRound: 0,
        pluginConnected: false, winnerTeam: null, matchFinished: false,
        winTarget: 1, lastScoredRound: 0, duelWaitingForPlayers: true,
    };
    target.rosterTeam = undefined;
    session.teams.A.players = [];
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId,
        action: 'ASSIGN_ROSTER_TEAM',
        payload: { playerId: target.playerId, team: 'A' },
    });
    assert.equal(target.rosterTeam, 'A');
    assert.equal(exportFlowUndoState().entries.length, 0);
});

test('duplicate socket undo request cannot pop two checkpoints', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    session.players = { admin };
    session.playerOrder = ['admin'];
    session.phase = GamePhase.Lobby;
    pushFlowUndoCheckpoint(session, {
        actionType: 'ADVANCE_PHASE', actorId: admin.playerId, actorName: admin.name, summary: 'First',
    });
    session.phase = GamePhase.CaptainSelection;
    pushFlowUndoCheckpoint(session, {
        actionType: 'ADVANCE_PHASE', actorId: admin.playerId, actorName: admin.name, summary: 'Second',
    });
    session.phase = GamePhase.Roll;
    setSession(session);
    const io = new FakeIo();
    registerSocketHandlers(io as any, { broadcastState() {}, notifyMessage() {}, persistSessionNow() {} });
    const socket = new FakeSocket('duplicate-undo');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;
    const payload = undoPayload(session, admin);

    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload });
    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload });

    assert.equal(session.phase, GamePhase.CaptainSelection);
    assert.equal(exportFlowUndoState().entries.length, 1);
});

test('invalid participant failure is private and refreshes sanitized state for everyone', async () => {
    const session = createInitialSession();
    const admin = player('admin', 'Admin', 'Admin');
    const participant = { ...player('participant', 'Participant'), rosterTeam: 'A' as const };
    session.players = { admin, participant };
    session.playerOrder = ['admin', 'participant'];
    session.teams.A.players = ['participant'];
    session.phase = GamePhase.PlayerDraft;
    pushFlowUndoCheckpoint(session, {
        actionType: 'ADVANCE_PHASE', actorId: admin.playerId, actorName: admin.name, summary: 'Advance',
    });
    session.phase = GamePhase.MapBan;
    delete session.players.participant;
    session.playerOrder = ['admin'];
    setSession(session);
    const io = new FakeIo();
    let stateBroadcasts = 0;
    let publicNotices = 0;
    registerSocketHandlers(io as any, {
        broadcastState() { stateBroadcasts += 1; },
        notifyMessage() { publicNotices += 1; },
        persistSessionNow() {},
    });
    const socket = new FakeSocket('invalid-participant');
    io.connect(socket);
    socket.data.playerId = admin.playerId;
    socket.data.desktopHost = true;

    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId,
        action: 'UNDO_FLOW_ACTION',
        payload: undoPayload(session, admin),
    });

    assert.equal(exportFlowUndoState().entries.length, 0);
    assert.equal(stateBroadcasts, 1);
    assert.equal(publicNotices, 0);
    assert.match(String(socket.emitted.at(-1)?.payload?.message || ''), /参赛者|失效/);
});

function crossWindowRoom(phase: GamePhase) {
    const session = createInitialSession();
    session.phase = phase;
    const admin = player('admin', '主持', 'Admin');
    const a = player('a', 'A');
    const b = player('b', 'B');
    session.players = { admin, a, b, watch: player('watch', '观察', 'Spectator') };
    session.playerOrder = Object.keys(session.players);
    session.captains = { A: a.playerId, B: b.playerId };
    setSession(session);
    const io = new FakeIo();
    registerSocketHandlers(io as any, { broadcastState() {}, notifyMessage() {} });
    const connect = (actor: Player, name = actor.playerId) => {
        const socket = new FakeSocket(name);
        io.connect(socket);
        socket.data.playerId = actor.playerId;
        socket.data.desktopHost = actor === admin;
        return socket;
    };
    return { session, admin, a, b, connect };
}

test('the very first broadcast for a phase already contains its undo entry', t => {
    const { session, admin } = crossWindowRoom(GamePhase.CaptainSelection);
    let visibleDepth: number | undefined;
    injectFlowBroadcast(() => {
        if (session.phase === GamePhase.Roll) visibleDepth = sanitizeGameStateForViewer(session, admin.playerId).flowUndoStatus.historyDepth;
    });
    t.after(() => injectFlowBroadcast(() => {}));
    assert.equal(advancePhase(GamePhase.CaptainSelection, GamePhase.Roll), true);
    assert.equal(visibleDepth, 1);
});

test('two host windows advancing from the same screen do not skip the roll phase', async () => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.CaptainSelection);
    const request = { action: 'ADVANCE_PHASE', playerId: admin.playerId, playerTurn: playerTurnKey(session) };
    await Promise.all(['first', 'second'].map(name => connect(admin, name).trigger(WsEvents.ADMIN_ACTION, request)));
    assert.equal(session.phase, GamePhase.Roll);
    assert.deepEqual(session.rollValues, { A: null, B: null });
    assert.equal(exportFlowUndoState().entries.length, 1);
});

test('captain selection rejects spectators and the other captain, then accepts a new player', async () => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.CaptainSelection);
    const host = connect(admin);
    const select = (playerId: string) => host.trigger(WsEvents.ADMIN_ACTION, {
        action: 'SET_CAPTAIN', playerId: admin.playerId, payload: { team: 'A', playerId },
    });
    for (const id of ['watch', 'b']) {
        await select(id);
        assert.deepEqual(session.captains, { A: 'a', B: 'b' });
    }
    session.players.c = player('c', 'C');
    session.playerOrder.push('c');
    await select('c');
    assert.equal(session.captains.A, 'c');
});

test('the two actual roll events use only one countdown and do not drop an undo entry', async t => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    const { session, a, b, connect } = crossWindowRoom(GamePhase.Roll);
    await connect(a).trigger('ROLL', { playerId: 'a', value: 35 });
    await connect(b).trigger('ROLL', { playerId: 'b', value: 65 });
    t.mock.timers.tick(2999);
    assert.equal(session.phase, GamePhase.Roll);
    t.mock.timers.tick(1);
    assert.equal(session.phase, GamePhase.PlayerDraft);
    assert.equal(exportFlowUndoState().entries.length, 1);
});

test('a delayed advance from a closed room cannot modify a new room or its history', t => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    crossWindowRoom(GamePhase.Roll);
    advancePhase(GamePhase.Roll, GamePhase.PlayerDraft);
    const replacement = crossWindowRoom(GamePhase.Roll);
    pushFlowUndoCheckpoint(replacement.session, { actionType: 'ADVANCE_PHASE', actorId: 'admin', actorName: '主持', summary: '新房间' });
    t.mock.timers.tick(7000);
    assert.equal(exportFlowUndoState().sessionId, replacement.session.sessionId);
    assert.equal(replacement.session.phase, GamePhase.Roll);
    assert.deepEqual(replacement.session.teams.A.players, []);
});

test('two simultaneous end-of-scoreboard clicks close only one room', async t => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.Scoreboard);
    const finish = t.mock.method(lobbyIdentityService, 'leaveSessionMemberships', async () => 0);
    const request = { action: 'ADVANCE_PHASE', playerId: 'admin', playerTurn: playerTurnKey(session) };
    await Promise.all(['one', 'two'].map(id => connect(admin, id).trigger(WsEvents.ADMIN_ACTION, request)));
    assert.notEqual(getSession(), session);
    assert.equal(getSession().phase, GamePhase.Lobby);
    assert.equal(finish.mock.callCount(), 1);
});

test('an old termination cannot discard the next room or its new undo history', async t => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.Lobby);
    t.mock.method(lobbyIdentityService, 'leaveSessionMemberships', async () => 0);
    const old = connect(admin).trigger(WsEvents.ADMIN_ACTION, { playerId: 'admin', action: 'TERMINATE_GAME' });
    const next = crossWindowRoom(GamePhase.Roll);
    assert.notEqual(next.session, session);
    pushFlowUndoCheckpoint(next.session, { actorId: 'admin', actorName: '主持', actionType: 'ADVANCE_PHASE', summary: '下一局' });
    await old;
    assert.equal(getSession().sessionId, next.session.sessionId);
    assert.equal(exportFlowUndoState().entries.length, 1);
});

test('a failed room close keeps the undo history and permits retry', async t => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.CaptainSelection);
    const actor = connect(admin);
    pushFlowUndoCheckpoint(session, { actorId: 'admin', actorName: '主持', actionType: 'ADVANCE_PHASE', summary: '赛前' });
    let attempts = 0;
    t.mock.method(lobbyIdentityService, 'leaveSessionMemberships', async () => {
        if (++attempts === 1) throw new Error('temporary save error');
        return 0;
    });
    const close = () => actor.trigger(WsEvents.ADMIN_ACTION, { playerId: 'admin', action: 'TERMINATE_GAME' });
    await close();
    assert.equal(getSession(), session);
    assert.equal(exportFlowUndoState().entries.length, 1);
    await close();
    assert.notEqual(getSession(), session);
    assert.equal(exportFlowUndoState().entries.length, 0);
});

test('a pending lobby quit must not evict the seat after start or after rejoining', async t => {
    const { session, a, connect } = crossWindowRoom(GamePhase.Lobby);
    a.membershipId = 'original';
    const original = connect(a);
    const pending = t.mock.method(lobbyIdentityService, 'leaveMembership', async (_: string, canLeave?: () => boolean) => {
        await Promise.resolve();
        return canLeave ? canLeave() : true;
    });
    const leave = () => original.trigger('PLAYER_QUIT', { playerId: 'a' });
    const started = leave();
    session.phase = GamePhase.CaptainSelection;
    await started;
    assert.equal(session.players.a, a);
    session.phase = GamePhase.Lobby;
    const replaced = leave();
    a.membershipId = 'new';
    await replaced;
    assert.equal(session.players.a, a);
    assert.equal(original.data.playerId, 'a');
    const other = connect(a, 'other');
    await leave();
    assert.equal(pending.mock.callCount(), 3);
    assert.equal(session.players.a, undefined);
    assert.equal(other.data.playerId, null);
    assert.equal(session.captains.A, null);
});

function abilityRoom(banCount: number) {
    const { session, admin, connect, a, b } = crossWindowRoom(GamePhase.SidePick);
    Object.assign(session.matchOptions, {
        gameModeId: 'ability', abilityModeEnabled: true, undercoverModeEnabled: false, abilityBanCountPerTeam: banCount,
    });
    a.rosterTeam = 'A';
    b.rosterTeam = 'B';
    b.steamId = '76561198000000002';
    session.teams.A.players = ['a'];
    session.teams.B.players = ['b'];
    session.selectedMap = 'Mirage';
    session.selectedSide = 'CT';
    session.bridgeProtocolCapabilities = { matchRuntime: 1, abilitySync: 1 };
    session.bridgeAbilityRoleIds = readConfiguredAbilityRoleIds({});
    const host = connect(admin);
    const action = (name: string) => host.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId, action: name, playerTurn: playerTurnKey(session),
        payload: name === 'UNDO_FLOW_ACTION' ? undoPayload(session, admin) : undefined,
    });
    assert.ok(advancePhase(GamePhase.SidePick, GamePhase.PreGameSetup));
    return { session, action, connect, a };
}

test('undo of completed bans pauses the result, without rerolling ties or accepting late player changes', async () => {
    const { session, action, a, connect } = abilityRoom(1);
    await action('ADVANCE_PHASE');
    assert.equal(session.phase, GamePhase.AbilityBan);
    assert.ok(finishAbilityBan('timeout'));
    const bans = [...session.abilityDraftState!.bannedAbilityIds];
    await action('UNDO_FLOW_ACTION');
    assert.equal(session.phase, GamePhase.AbilityBan);
    resumeRestoredPregameFlow();
    assert.equal(session.timerEndAt, null);
    await connect(a).trigger(WsEvents.ABILITY_BAN_UPDATE, { playerId: 'a', selectedAbilityIds: ['medic'] });
    assert.deepEqual(session.abilityBanState!.selections, {});
    assert.equal(pollAbilityFlowTimeouts(Date.now() + 90_000), false);
    session.players.a.isOnline = session.players.b.isOnline = false;
    assert.equal(finishAbilityBanIfReady(), false);
    await action('ADVANCE_PHASE');
    assert.equal(getSession().phase, GamePhase.AbilityDraft);
    assert.deepEqual(getSession().abilityDraftState!.bannedAbilityIds, bans);
});

test('undo of the last pick remains resumable and starts a fresh sync, not a failed extra batch', async t => {
    const { session, action } = abilityRoom(0);
    t.after(() => { cancelPluginCommands(command => command.payload.matchId === session.matchId); });
    await action('ADVANCE_PHASE');
    assert.equal(session.phase, GamePhase.AbilityDraft);
    for (const _ of session.abilityDraftState!.batches) assert.ok(finishAbilityDraftBatch('timeout'));
    const first = session.abilitySyncState;
    const assignments = structuredClone(session.abilityAssignments);
    assert.ok(first?.commandId);
    assert.ok(getPluginCommand(first.commandId));
    await action('UNDO_FLOW_ACTION');
    assert.equal(session.phase, GamePhase.AbilityDraft);
    assert.equal(getPluginCommand(first.commandId), undefined);
    assert.equal(session.timerEndAt, null);
    assert.equal(pollAbilityFlowTimeouts(Date.now() + 90_000), false);
    assert.equal(session.abilityDraftState?.failure, undefined);
    await action('ADVANCE_PHASE');
    assert.equal(getSession().phase, GamePhase.PreGameSetup);
    assert.deepEqual(session.abilityAssignments, assignments);
    assert.notEqual(session.abilitySyncState?.syncId, first.syncId);
    assert.ok(getPluginCommand(session.abilitySyncState?.commandId));
});

test('retiring the scoreboard removes unsent and retryable starts, but not aborts, stops or other rooms', async t => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.Scoreboard);
    const matchId = session.matchId;
    const actions = [
        enqueuePluginCommand('ABILITY_SYNC', { matchId }),
        enqueuePluginCommand('MATCH_RUNTIME_COMMAND', { matchId, action: 'begin_warmup' }),
        enqueuePluginCommand('ABILITY_RUNTIME', { matchId, action: 'start' }),
    ];
    takeQueuedPluginCommands();
    actions.push(enqueuePluginCommand('MATCH_RUNTIME_COMMAND', { matchId, action: 'load' }));
    const keep = [
        enqueuePluginCommand('MATCH_RUNTIME_COMMAND', { matchId, action: 'abort' }),
        enqueuePluginCommand('ABILITY_RUNTIME', { matchId, action: 'stop' }),
        enqueuePluginCommand('ABILITY_SYNC', { matchId: 'another-match' }),
    ];
    t.after(() => { cancelPluginCommands(command => [...actions, ...keep].some(item => item.id === command.id)); });
    t.mock.method(lobbyIdentityService, 'leaveSessionMemberships', async () => 0);
    await connect(admin).trigger(WsEvents.ADMIN_ACTION, { playerId: 'admin', action: 'ADVANCE_PHASE' });
    assert.equal(getSession().phase, GamePhase.Lobby);
    assert.deepEqual(actions.map(cmd => !!getPluginCommand(cmd.id)), [false, false, false, false]);
    for (const cmd of keep) assert.ok(getPluginCommand(cmd.id));
});

test('an admin advancing the side vote counts the votes and keeps the result on undo', async () => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.SidePick);
    session.selectedMap = 'Nuke';
    session.sidePickTeam = 'B';
    session.sideVote = { team: 'B', votes: { b: 'CT' }, timeoutAt: Date.now() + 20000 };
    const host = connect(admin);
    await host.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'ADVANCE_PHASE' });
    assert.equal(getSession().phase, GamePhase.PreGameSetup);
    assert.equal(session.selectedSide, 'T');
    assert.equal(exportFlowUndoState().entries.at(-1)?.actorId, admin.playerId);
    await host.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload: undoPayload(session, admin),
    });
    assert.equal(session.phase, GamePhase.SidePick);
    assert.equal(session.sideVote, undefined);
    assert.equal(session.timerEndAt, null);
    assert.equal(session.selectedSide, 'T');
});

test('a second undo cannot resurrect the match ID of a retired instance', async () => {
    const { session, admin, connect } = crossWindowRoom(GamePhase.SidePick);
    const first = session.matchId;
    pushFlowUndoCheckpoint(session, { actorId: 'admin', actorName: '主持', actionType: 'ADVANCE_PHASE', summary: '选边' });
    Object.assign(session.matchOptions, {
        gameModeId: 'ability', matchController: 'caoren', matchRuntimeEnabled: true, abilityModeEnabled: true,
    });
    pushFlowUndoCheckpoint(session, { actorId: 'admin', actorName: '主持', actionType: 'ADVANCE_PHASE', summary: '禁用' });
    session.formalServer = { matchId: first, openedDuringAbilityDraft: true, stage: 'ready', mapName: 'de_nuke' };
    session.phase = GamePhase.AbilityBan;
    const host = connect(admin);
    const undo = () => host.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId, action: 'UNDO_FLOW_ACTION', payload: undoPayload(session, admin),
    });
    await undo();
    const rotated = session.matchId;
    assert.notEqual(rotated, first);
    await undo();
    assert.equal(session.matchId, rotated);
});

test('manual BP retries replace an outstanding delivery without changing the roster revision', async t => {
    const { session, action } = abilityRoom(0);
    t.after(() => { cancelPluginCommands(command => command.payload.matchId === session.matchId); });
    for (const _ of session.abilityDraftState!.batches) assert.ok(finishAbilityDraftBatch('timeout'));
    const original = session.abilitySyncState!;
    assert.ok(original.commandId);
    await action('ABILITY_SYNC_RETRY');
    const latest = session.abilitySyncState!;
    assert.notEqual(latest.syncId, original.syncId);
    assert.equal(latest.contentDigest, original.contentDigest);
    assert.equal(latest.revision, original.revision);
    assert.equal(getPluginCommand(original.commandId), undefined);
    assert.ok(getPluginCommand(latest.commandId));
});

test('a failed leave preserves all tabs and the seat until a successful retry', async t => {
    const { session, a, connect } = crossWindowRoom(GamePhase.Lobby);
    a.membershipId = 'linked';
    const one = connect(a);
    const two = connect(a, 'another');
    let fail = true;
    t.mock.method(lobbyIdentityService, 'leaveMembership', async () => {
        if (fail) throw Error('disk');
        return true;
    });
    const leave = () => one.trigger('PLAYER_QUIT', { playerId: a.playerId, playerTurn: playerTurnKey(session) });
    await leave();
    assert.equal(session.players.a, a);
    assert.equal(two.data.playerId, 'a');
    assert.match(one.emitted.at(-1)?.payload.message, /重试/);
    fail = false;
    await one.trigger('PLAYER_QUIT', { playerId: a.playerId, playerTurn: 'another room' });
    assert.equal(session.players.a, a);
    await leave();
    assert.equal(session.players.a, undefined);
    assert.equal(one.data.playerId, null);
    assert.equal(two.data.playerId, null);
});
