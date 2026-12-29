import assert from 'node:assert/strict';
import test, { type TestContext } from 'node:test';
import fs from 'node:fs';
import { createTaskPreset, deleteTaskPreset, getTaskPresetPath, loadTaskPresets, renameTaskPreset } from './task-preset-store';
import { getDefaultTaskTemplate } from './task-system';
import { clearAllFlowTimers } from './game-timers';
import { createInitialSession, getSession, setSession } from './session-manager';
import { registerSocketHandlers } from './socket-handlers';
import { calculateScores } from './scoring';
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
    private connectionHandler?: (socket: FakeSocket) => void;
    on(event: string, handler: (socket: FakeSocket) => void) { if (event === 'connection') this.connectionHandler = handler; }
    connect(socket: FakeSocket) { this.sockets.sockets.set(socket.id, socket); this.connectionHandler?.(socket); }
    to() { return { emit() {} }; }
    emit() {}
}

const makePlayer = (id: string, team: 'A' | 'B', options: Partial<Player> = {}): Player => ({
    playerId: id,
    name: id,
    role: 'Player',
    rosterTeam: team,
    isReady: false,
    isOnline: true,
    ...options,
});

const connect = (session: ReturnType<typeof createInitialSession>, playerId: string) => {
    session.matchOptions.gameModeId = 'undercover';
    session.matchOptions.undercoverModeEnabled = true;
    setSession(session);
    const io = new FakeIo();
    registerSocketHandlers(io as any, { broadcastState() {}, notifyMessage() {}, persistSessionNow() {} });
    const socket = new FakeSocket(`${playerId}-socket`);
    io.connect(socket);
    socket.data.playerId = playerId;
    socket.data.desktopHost = session.players[playerId].role === 'Admin';
    return socket;
};

test.afterEach(() => {
    clearAllFlowTimers();
    if (getSession().rollTimeout) clearTimeout(getSession().rollTimeout);
    getSession().rollTimeout = undefined;
});

test('accusations enforce team, self, type and lock rules while offline players do not block completion', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PostGameAccusation;
    const accuser = makePlayer('accuser', 'A', { gameRole: 'Soldier' });
    const ally = makePlayer('ally', 'A', { gameRole: 'Undercover' });
    const ally2 = makePlayer('ally2', 'A', { gameRole: 'Soldier' });
    const enemy = makePlayer('enemy', 'B', { gameRole: 'Undercover' });
    const offline = makePlayer('offline', 'B', { gameRole: 'Soldier', isOnline: false });
    for (const player of [accuser, ally, ally2, enemy, offline]) session.players[player.playerId] = player;
    session.accusations = {
        accuser: { own: null, enemy: null },
        ally: { own: 'ally2', enemy: 'enemy' },
        ally2: { own: 'ally', enemy: 'enemy' },
        enemy: { own: 'offline', enemy: 'ally' },
        offline: { own: null, enemy: null },
    };
    const socket = connect(session, accuser.playerId);

    await socket.trigger('ACCUSE', { playerId: accuser.playerId, targetId: accuser.playerId, type: 'own' });
    await socket.trigger('ACCUSE', { playerId: accuser.playerId, targetId: enemy.playerId, type: 'own' });
    await socket.trigger('ACCUSE', { playerId: accuser.playerId, targetId: ally.playerId, type: 'invalid' });
    assert.deepEqual(session.accusations.accuser, { own: null, enemy: null });

    await socket.trigger('ACCUSE', { playerId: accuser.playerId, targetId: ally.playerId, type: 'own' });
    await socket.trigger('ACCUSE', { playerId: accuser.playerId, targetId: ally2.playerId, type: 'own' });
    assert.equal(session.accusations.accuser.own, ally.playerId);

    await socket.trigger('ACCUSE', { playerId: accuser.playerId, targetId: enemy.playerId, type: 'enemy' });
    assert.equal(session.phase, GamePhase.Scoreboard);
});

test('repeated role release preserves acknowledgements and editing a released role requires re-release', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    const admin: Player = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true, isOnline: true };
    const undercover = makePlayer('undercover', 'A', { gameRole: 'Undercover' });
    const secondUndercover = makePlayer('undercover-b', 'B', { gameRole: 'Undercover' });
    const soldier = makePlayer('soldier', 'B', { gameRole: 'Soldier' });
    session.players = { admin, undercover, secondUndercover, soldier };
    const socket = connect(session, admin.playerId);

    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'RELEASE_ROLES' });
    undercover.undercoverTaskAckStage = 'read';
    undercover.isReady = true;
    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'RELEASE_ROLES' });
    assert.equal(undercover.undercoverTaskAckStage, 'read');
    assert.equal(undercover.isReady, true);

    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: admin.playerId,
        action: 'SET_PLAYER_ROLE',
        payload: { playerId: soldier.playerId, gameRole: 'Detective' },
    });
    assert.equal(session.rolesReleased, false);
    assert.equal(undercover.undercoverTaskAckStage, 'none');
});

test('role release requires exact configured counts on both teams', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    session.undercoverCount = 1;
    session.detectiveCount = 1;
    const admin: Player = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true, isOnline: true };
    session.players = {
        admin,
        a1: makePlayer('a1', 'A', { gameRole: 'Undercover' }),
        a2: makePlayer('a2', 'A', { gameRole: 'Soldier' }),
        b1: makePlayer('b1', 'B', { gameRole: 'Undercover' }),
        b2: makePlayer('b2', 'B', { gameRole: 'Detective' }),
    };
    const socket = connect(session, admin.playerId);

    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'RELEASE_ROLES' });
    assert.equal(session.rolesReleased, false);
});

test('role release rejects participants without an A or B roster team', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    session.undercoverCount = 0;
    session.detectiveCount = 0;
    const admin: Player = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true, isOnline: true };
    const orphan: Player = { playerId: 'orphan', name: 'orphan', role: 'Player', gameRole: 'Soldier', isReady: false, isOnline: true };
    session.players = { admin, orphan };
    const socket = connect(session, admin.playerId);

    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'RELEASE_ROLES' });
    assert.equal(session.rolesReleased, false);
});

test('task templates can change only before roles are released in lobby or pregame', async () => {
    const session = createInitialSession();
    const admin: Player = { playerId: 'admin', name: 'Admin', role: 'Admin', isReady: true, isOnline: true };
    const undercover = makePlayer('undercover', 'A', { gameRole: 'Undercover' });
    session.players = { admin, undercover };
    const original = session.taskTemplate;
    const replacement = { ...original, replacementTask: { level: 4, description: 'new' } };
    const socket = connect(session, admin.playerId);

    session.phase = GamePhase.LiveGame;
    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'UPDATE_TASK_TEMPLATE', payload: { taskTemplate: replacement } });
    assert.equal(session.taskTemplate, original);

    session.phase = GamePhase.PreGameSetup;
    session.rolesReleased = true;
    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'UPDATE_TASK_TEMPLATE', payload: { taskTemplate: replacement } });
    assert.equal(session.taskTemplate, original);

    session.rolesReleased = false;
    await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: admin.playerId, action: 'UPDATE_TASK_TEMPLATE', payload: { taskTemplate: replacement } });
    assert.equal(session.taskTemplate, replacement);
});

test('task hints can be revealed only when the selected task has non-empty hint text', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.LiveGame;
    session.rolesReleased = true;
    const undercover = makePlayer('undercover', 'A', {
        gameRole: 'Undercover',
        taskGrid: {
            A1: {
                cellId: 'A1', description: 'task', hint: '', level: 1, type: 'custom',
                status: 'Incomplete', nType: 'none', isHintUsed: false,
            } as any,
        },
    });
    session.players = { undercover };
    const socket = connect(session, undercover.playerId);

    await socket.trigger(WsEvents.TASK_ACTION, { playerId: undercover.playerId, action: 'REQUEST_HINT', cellId: 'A1' });
    assert.equal(undercover.taskGrid!.A1.isHintUsed, false);

    undercover.taskGrid!.A1.hint = 'look at the round timing';
    await socket.trigger(WsEvents.TASK_ACTION, { playerId: undercover.playerId, action: 'REQUEST_HINT', cellId: 'A1' });
    assert.equal(undercover.taskGrid!.A1.isHintUsed, true);
});

test('progressive task levels are cumulative and worth five points each, including completion', () => {
    const session = createInitialSession();
    session.matchOptions.undercoverModeEnabled = true;
    const player = makePlayer('spy', 'A', {
        gameRole: 'Undercover',
        stats: { kills: 0, deaths: 0, assists: 0, damage: 0 },
    });
    session.players.spy = player;
    for (const [count, points] of [0, 25, 45, 65].entries()) {
        player.taskGrid = {
            a: { cellId: 'a', description: '5/4N', type: 'count', level: 5, baseLevel: 5, extraLevel: 4,
                nType: '5_4N_single', nMax: 3, nValue: count, isHintUsed: false,
                status: count === 3 ? 'Complete' : 'Incomplete' },
        };
        calculateScores(session);
        assert.equal(player.scoreBreakdown?.taskLevel, points);
    }
});

test('replaying a captain pick without a turn key never drafts a random teammate', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PlayerDraft;
    session.captains.A = 'cap';
    session.draftCaptainsActive = true;
    session.draftOrder = ['A', 'A', 'B'];
    session.players = { cap: makePlayer('cap', 'A') };
    for (const id of ['one', 'two', 'three']) {
        session.players[id] = makePlayer(id, 'A', { rosterTeam: undefined });
    }
    const socket = connect(session, 'cap');
    const pick = { playerId: 'cap', pickedId: 'one' };
    await socket.trigger(WsEvents.DRAFT_PICK, pick);
    assert.equal(session.players.one.rosterTeam, 'A');
    await socket.trigger(WsEvents.DRAFT_PICK, pick);
    assert.equal(session.draftIndex, 1);
    assert.deepEqual(session.teams.A.players, ['one']);
});

test('replacing a partial count task discards its points and allows normal completion', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.LiveGame;
    session.rolesReleased = true;
    session.taskTemplate!.replacementTask = { level: 4, description: '备用' };
    const spy = makePlayer('spy', 'A', {
        gameRole: 'Undercover',
        stats: { kills: 0, deaths: 0, assists: 0, damage: 0 },
        taskGrid: {
            A1: { cellId: 'A1', description: '计数', type: 'count', level: 3, baseLevel: 3,
                nType: '3N_multi', nMax: 3, nValue: 2, isHintUsed: true, status: 'Incomplete',
                borderHistory: ['orange'], progressRounds: [1, 2] },
        },
    });
    session.players = { spy };
    const socket = connect(session, 'spy');
    const send = (action: string) => socket.trigger(WsEvents.TASK_ACTION, { playerId: 'spy', cellId: 'A1', action });
    await send('REPLACE');
    calculateScores(session);
    assert.equal(spy.scoreBreakdown?.taskLevel, 0);
    const cell = spy.taskGrid!.A1;
    assert.equal(cell.nType, 'none');
    assert.deepEqual(cell.borderHistory, ['purple']);
    assert.equal(cell.progressRounds, undefined);
    await send('MARK_COMPLETE');
    calculateScores(session);
    assert.equal(spy.scoreBreakdown?.taskLevel, 20);
    session.phase = GamePhase.PostGameAccusation;
    const previous = structuredClone(spy.taskGrid);
    await send('N_ADD');
    assert.deepEqual(spy.taskGrid, previous);
});

test('a late task click after leaving live play cannot alter the result or history', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PostGameAccusation;
    session.rolesReleased = true;
    const spy = makePlayer('spy', 'A', {
        gameRole: 'Undercover',
        taskGrid: {
            A1: { cellId: 'A1', description: '任务', type: 'custom', level: 1,
                nType: 'none', isHintUsed: false, status: 'Complete' },
        },
    });
    session.players = { spy };
    const socket = connect(session, 'spy');
    await socket.trigger(WsEvents.TASK_ACTION, { playerId: 'spy', cellId: 'A1', action: 'UNDO_COMPLETE' });
    assert.equal(spy.taskGrid!.A1.status, 'Complete');
    assert.equal(spy.taskActionLog?.length ?? 0, 0);
});

test('the last ready player gets the correct announcement only once after roles were released', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    session.rolesReleased = true;
    session.matchOptions.undercoverModeEnabled = true;
    session.players = { soldier: makePlayer('soldier', 'A', { gameRole: 'Soldier' }) };
    setSession(session);
    const messages: string[] = [];
    const io = new FakeIo();
    registerSocketHandlers(io as any, { broadcastState() {}, notifyMessage(message) { messages.push(message); } });
    const socket = new FakeSocket('soldier-socket');
    io.connect(socket);
    socket.data.playerId = 'soldier';
    await socket.trigger('PLAYER_READY', { playerId: 'soldier' });
    await socket.trigger('PLAYER_READY', { playerId: 'soldier' });
    assert.deepEqual(messages, ['所有参赛玩家已准备，管理员可以进入正式比赛。']);
});

test('receipts from two copies of the first task screen do not also mark the tasks as read', async () => {
    const session = createInitialSession();
    session.phase = GamePhase.PreGameSetup;
    session.rolesReleased = true;
    const spy = makePlayer('spy', 'A', { gameRole: 'Undercover', taskGrid: {}, undercoverTaskAckStage: 'none' });
    session.players.spy = spy;
    const first = connect(session, 'spy');
    const second = connect(session, 'spy');
    const receipt = { playerId: 'spy', expectedStage: 'none' };
    await first.trigger(WsEvents.UNDERCOVER_TASK_ACK, receipt);
    await second.trigger(WsEvents.UNDERCOVER_TASK_ACK, receipt);
    assert.equal(spy.undercoverTaskAckStage, 'received');
    assert.equal(spy.isReady, false);
    await first.trigger(WsEvents.UNDERCOVER_TASK_ACK, { playerId: 'spy', expectedStage: 'received' });
    assert.equal(spy.isReady, true);
});

function presetStorage(t: TestContext) {
    const file = getTaskPresetPath();
    const files = new Map<string, string>();
    const faults = { read: false, replace: false, backup: false };
    t.mock.method(console, 'warn', () => {});
    t.mock.method(fs, 'existsSync', (name: string) => files.has(name));
    t.mock.method(fs, 'readFileSync', (name: string) => {
        if (faults.read) throw Object.assign(new Error('busy'), { code: 'EBUSY' });
        if (!files.has(name)) throw Object.assign(new Error('absent'), { code: 'ENOENT' });
        return files.get(name);
    });
    t.mock.method(fs, 'mkdirSync', () => {});
    t.mock.method(fs, 'writeFileSync', (name: string, value: string) => files.set(name, value));
    t.mock.method(fs, 'copyFileSync', (from: string, to: string) => {
        if (faults.backup) throw Error('no space');
        files.set(to, files.get(from)!);
    });
    t.mock.method(fs, 'renameSync', (from: string, to: string) => {
        if (faults.replace) throw Error('read only');
        files.set(to, files.get(from)!);
        files.delete(from);
    });
    t.mock.method(fs, 'rmSync', (name: string) => { files.delete(name); });
    const normal = loadTaskPresets();
    const added = createTaskPreset('夜场', getDefaultTaskTemplate());
    return { file, files, normal, added, faults };
}

test('预设：读盘暂时失败不重建，列表和写操作可正常重试', async t => {
    const { file, files, faults, added } = presetStorage(t);
    const original = files.get(file);
    const room = createInitialSession();
    room.players.admin = makePlayer('admin', 'A', { role: 'Admin' });
    const socket = connect(room, 'admin');
    const list = () => socket.trigger(WsEvents.ADMIN_ACTION, { playerId: 'admin', action: 'LIST_TASK_PRESETS' });
    faults.read = true;
    await list();
    assert.equal(files.get(file), original);
    assert.match(socket.emitted.at(-1)?.payload.message, /重试/);
    assert.throws(() => renameTaskPreset(added.id, '改名'), /重试/);
    faults.read = false;
    await list();
    assert.equal(socket.emitted.at(-1)?.payload.presets[1].name, '夜场');
    faults.replace = true;
    assert.throws(() => renameTaskPreset(added.id, '改名'));
    assert.equal(files.get(file), original);
    assert.equal(files.size, 1);
    faults.replace = false;
    renameTaskPreset(added.id, '改名');
    assert.equal(loadTaskPresets()[1].name, '改名');
});

test('预设：部分损坏必须留原件、保留其余模板，系统默认即使标记缺失也不能删除', t => {
    const { file, files, normal, added } = presetStorage(t);
    const broken = JSON.stringify([{ ...normal[0], system: undefined }, null, added, { id: 'incomplete' }]);
    files.set(file, broken);
    assert.deepEqual(loadTaskPresets().map(row => row.name), ['系统默认', '夜场']);
    assert.throws(() => deleteTaskPreset('system-default'), /系统默认/);
    assert.throws(() => renameTaskPreset('system-default', '其他'), /系统默认/);
    assert.ok([...files].some(([name, content]) => name !== file && content === broken));
    assert.equal(loadTaskPresets().length, 2);
    const size = files.size;
    deleteTaskPreset(added.id);
    assert.equal(files.size, size);
    assert.deepEqual(loadTaskPresets().map(x => x.system), [true]);
});

test('预设：缺默认项时不能抹掉有效自建项，备份失败也不能替换原件', t => {
    const { file, files, added, faults } = presetStorage(t);
    const original = JSON.stringify([added]);
    files.set(file, original);
    faults.backup = true;
    assert.throws(() => loadTaskPresets());
    assert.equal(files.get(file), original);
    faults.backup = false;
    assert.deepEqual(loadTaskPresets().map(row => row.name), ['系统默认', '夜场']);
    assert.equal(loadTaskPresets()[0].system, true);
});

test('任务模板：无效线路或单元格不覆盖本局，不清空玩家进度，也不能存成预设', async t => {
    const { file, files } = presetStorage(t);
    const saved = files.get(file);
    const room = createInitialSession();
    room.players.admin = makePlayer('admin', 'A', { role: 'Admin' });
    room.players.spy = makePlayer('spy', 'B', { gameRole: 'Undercover', hintUsedCount: 2 });
    const socket = connect(room, 'admin');
    const original = room.taskTemplate;
    await socket.trigger(WsEvents.ADMIN_ACTION, {
        playerId: 'admin', action: 'CREATE_TASK_PRESET', payload: { name: '空草稿', taskTemplate: null },
    });
    assert.equal(files.get(file), saved);
    for (const bad of [{ cells: null }, { lines: 'A1' }, { lines: [[]] }, { lines: [['missing']] }]) {
        const taskTemplate = { ...getDefaultTaskTemplate(), ...bad };
        for (const action of ['CREATE_TASK_PRESET', 'UPDATE_TASK_TEMPLATE']) {
            await socket.trigger(WsEvents.ADMIN_ACTION, { playerId: 'admin', action, payload: { name: '坏', taskTemplate } });
            assert.match(socket.emitted.at(-1)?.payload.message, /模板/);
        }
        assert.equal(room.taskTemplate, original);
        assert.equal(room.players.spy.hintUsedCount, 2);
        assert.equal(files.get(file), saved);
    }
});
