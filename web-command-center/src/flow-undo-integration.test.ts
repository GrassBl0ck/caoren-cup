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
import { markGameModeLiveFromRuntime } from './game-flow-manager';
import { GamePhase, Player, WsEvents } from './types';

class FakeSocket {
    readonly data: Record<string, any> = {};
    readonly handshake = { address: '127.0.0.1', secure: false, headers: {} as Record<string, string> };
    readonly emitted: Array<{ event: string; payload: any }> = [];
    private readonly handlers = new Map<string, (payload: any) => any>();
    constructor(readonly id: string) {}
    on(event: string, handler: (payload: any) => any) { this.handlers.set(event, handler); }
    emit(event: string, payload: any) { this.emitted.push({ event, payload }); }
    join() {}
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
