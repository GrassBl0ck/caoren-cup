import assert from 'node:assert/strict';
import test from 'node:test';
import { EventEmitter } from 'node:events';
import { registerMatchAdminSessions } from './routes/match-admin-session';
import { createInitialSession, setSession } from './session-manager';
import { GamePhase } from './types';
import { advancePhase, applyMatchOptions, synchronizeGameModeRuntime, updateMatchFinishState, resolveRosterTeamByInitialSide } from './game-flow-manager';
import { registerGameModeRoutes } from './routes/game-mode-routes';
import { registerPluginRoutes } from './plugin-api';
import { enqueuePluginCommand, cancelPluginCommands, ackPluginCommand, waitForModeCommand, takeQueuedPluginCommands, getPluginCommand } from './plugin-command-queue';

test('game-side Random selection replaces old competitive flow and enters formal statistics once', () => {
  const session = createInitialSession();
  session.phase = GamePhase.LiveGame;
  session.selectedSide = 'CT';
  session.players.a = { playerId: 'a', name: 'A', role: 'Player', isReady: true, rosterTeam: 'A', steamId: '76561198000000001' };
  session.players.b = { playerId: 'b', name: 'B', role: 'Player', isReady: true, rosterTeam: 'B', steamId: '76561198000000002' };
  session.gameModeRuntime = { modeId: 'competitive', lifecycle: 'Live', revision: 1, warmupSeconds: 15 };
  setSession(session);
  synchronizeGameModeRuntime({ modeId: 'random', lifecycle: 'Warmup', revision: 2, warmupSeconds: 15 });
  assert.equal(session.matchOptions.gameModeId, 'random');
  assert.equal(session.phase, GamePhase.PreGameSetup);
  const live = { modeId: 'random' as const, lifecycle: 'Live' as const, revision: 3, warmupSeconds: 15 };
  synchronizeGameModeRuntime(live);
  assert.equal(session.phase, GamePhase.LiveGame);
  assert.equal(session.liveGameData?.formalStatsStarted, true);
  assert.equal(session.liveGameData?.roundBaseOffset, 0);
  const matchId = session.matchId;
  Object.assign(session.liveGameData!, { scoreA: 13, scoreB: 0, lastScoredRound: 13 });
  updateMatchFinishState();
  assert.equal(session.liveGameData!.matchFinished, false);
  synchronizeGameModeRuntime(live);
  assert.equal(session.matchId, matchId);
  assert.equal(session.liveGameData!.scoreA, 13);
  assert.equal(resolveRosterTeamByInitialSide('CT', 12), 'A');
  assert.equal(resolveRosterTeamByInitialSide('CT', 13), 'B');
  Object.assign(session.liveGameData!, { scoreA: 12, scoreB: 12, lastScoredRound: 24 });
  updateMatchFinishState();
  assert.equal(session.liveGameData!.matchFinished, true);
  assert.equal(session.liveGameData!.winnerTeam, null);
  synchronizeGameModeRuntime({ ...live, lifecycle: 'Stopped', revision: 4 });
  assert.equal(session.phase, GamePhase.Lobby);
});

test('missing web roster mirrors live mode without inventing a winner or blocking the server', () => {
  const session = createInitialSession();
  session.phase = GamePhase.LiveGame;
  session.gameModeRuntime = { modeId: 'competitive', lifecycle: 'Live', revision: 1, warmupSeconds: 15 };
  setSession(session);
  synchronizeGameModeRuntime({ modeId: 'random', lifecycle: 'Live', revision: 3, warmupSeconds: 15 });
  assert.equal(session.phase, GamePhase.LiveGame);
  assert.equal(session.matchOptions.gameModeId, 'random');
  assert.equal(session.liveGameData!.formalStatsStarted, false);
  assert.match(session.liveGameData!.statsUnavailableReason!, /统计未就绪/);
  Object.assign(session.liveGameData!, { scoreA: 13, scoreB: 11, lastScoredRound: 24 });
  updateMatchFinishState();
  assert.equal(session.liveGameData!.winnerTeam, null);
  assert.equal(session.liveGameData!.matchFinished, false);
});

test('web refuses Random selection and start when provider is not loaded', () => {
  const handlers = new Map<string, (req: any, res: any) => void>();
  const app = { get() {}, post(path: string, handler: any) { handlers.set(path, handler); } };
  const session = createInitialSession();
  const commands: unknown[] = [];
  registerGameModeRoutes(app as any, {
    waitForModeCommand: () => ({ success: true, message: '' }),
    isMatchAdmin: () => true, getPhase: () => GamePhase.Lobby,
    getAvailableGameModes: () => ['competitive'], getMatchOptions: () => session.matchOptions,
    ensureMatchOptions: () => session.matchOptions,
    applyMatchOptions: options => Object.assign(session.matchOptions, options),
    enqueuePluginCommand: (...args) => commands.push(args), notify() {}, broadcastState() {},
  });
  let status = 200;
  const response = { status(code: number) { status = code; return this; }, json() {} };
  handlers.get('/api/admin/game-mode')!({ body: { gameModeId: 'random' } }, response);
  assert.equal(status, 400);
  session.matchOptions.gameModeId = 'random';
  handlers.get('/api/admin/game-mode/start')!({ body: {} }, response);
  assert.equal(status, 400);
  assert.equal(commands.length, 0);
});

test('retired plugin duel-map rejects valid requests without mutating or broadcasting lobby state', () => {
  const session = createInitialSession();
  session.matchOptions.undercoverModeEnabled = true;
  setSession(session);
  type Handler = (req: any, res: any, next?: () => void) => void;
  const routes = new Map<string, Handler[]>();
  const app = { get() {}, post(path: string, ...chain: Handler[]) { routes.set(path, chain); } };
  let effects = 0;
  registerPluginRoutes(app as any, {
    broadcastState() { effects++; }, requestStateBroadcast() { effects++; },
    flushStateBroadcast() { effects++; }, notifyMessage() { effects++; },
  });
  const [auth, handle] = routes.get('/api/plugin/duel-map')!;
  const response = { code: 200, body: undefined as any, status(code: number) { this.code = code; return this; }, json(body: any) { this.body = body; } };
  const request = { body: { map: 'AIM Map', workshopId: '3084291314' }, header: () => undefined };
  const before = structuredClone(session);
  auth(request, response, () => assert.fail('plugin authentication must still be required'));
  assert.equal(response.code, 401);
  handle(request, response); // Invoke the route after the authentication boundary.
  assert.equal(response.code, 410);
  assert.equal(response.body.success, false);
  assert.match(response.body.error, /\/gm/);
  assert.deepEqual(session, before);
  assert.equal(effects, 0);
});

for (const tied of [false, true]) test(`real round-event handler plays through 24 and deduplicates (${tied ? 'tie' : 'winner'})`, () => {
  const session = createInitialSession();
  session.selectedSide = 'CT';
  session.players.a = { playerId: 'a', name: 'A', role: 'Player', isReady: true, rosterTeam: 'A', steamId: '76561198000000001' };
  session.players.b = { playerId: 'b', name: 'B', role: 'Player', isReady: true, rosterTeam: 'B', steamId: '76561198000000002' };
  setSession(session);
  synchronizeGameModeRuntime({ modeId: 'random', lifecycle: 'Live', revision: 1, warmupSeconds: 15 });
  const handlers = new Map<string, (req: any, res: any) => void>();
  const app = { get() {}, post(path: string, ...chain: any[]) { handlers.set(path, chain[chain.length - 1]); } };
  const notifications: string[] = [];
  registerPluginRoutes(app as any, { broadcastState() {}, requestStateBroadcast() {}, flushStateBroadcast() {}, notifyMessage: msg => notifications.push(msg) });
  const response = { status() { return this; }, json() {} };
  const event = handlers.get('/api/plugin/event')!;
  for (let round = 1; round <= 24; round++) {
    const winner = !tied && round === 13 ? 'T' : 'CT';
    const request = { body: { matchId: session.matchId, type: 'round_end', payload: { round, winner, players: [] } } };
    event(request, response);
    event(request, response);
    assert.equal(session.liveGameData!.scoreA + session.liveGameData!.scoreB, round);
    assert.equal(session.liveGameData!.matchFinished, round === 24);
    assert.equal(session.liveGameData!.statsLocked === true, round === 24);
  }
  assert.equal(session.liveGameData!.currentRound, 24);
  assert.equal(session.liveGameData!.winnerTeam, tied ? null : 'A');
  assert.equal(notifications.length, 1);
  assert.match(notifications[0], tied ? /双方平局，比分 12:12/ : /A队获胜，比分 13:11/);
});


test('actual lobby menu gates optional modes on provider availability and disables Warmup for a saved duel', async () => {
  const fs = await import('node:fs');
  const vm = await import('node:vm');
  const source = fs.readFileSync('public/js/lobby-app.js', 'utf8');
  const start = source.indexOf('function syncMatchOptionsPanel(');
  const end = source.indexOf('async function refreshMatchOptions(', start);
  assert.ok(start >= 0 && end > start);
  const panel = { style: { display: '' } };
  const option = { hidden: false, disabled: false };
  const chaosOption = { hidden: false, disabled: false };
  const infectionOption = { hidden: false, disabled: false };
  const unbalanced = { hidden: false, disabled: false };
  const select = { value: '', disabled: false, querySelector: (selector: string) =>
    ({ 'option[value="chaos"]': chaosOption, 'option[value="random"]': option,
      'option[value="infection"]': infectionOption, 'option[value="unbalanced"]': unbalanced })[selector] };
  const startButton = { disabled: false };
  const modeActions = { hidden: true };
  const elements = {
    'match-options-panel': panel, 'game-mode-id': select, 'start-game-mode-btn': startButton,
    'mode-actions': modeActions,
  };
  let showAbility = false;
  let pending: { gameModeId: string } | null = null;
  const context = vm.createContext({
    document: { getElementById: (id: string) => elements[id] || null, querySelector: () => null },
    getPendingMatchOptions: () => pending,
    syncAbilityModeConfigPanel(_state: unknown, _editable: boolean, selected: boolean) { showAbility = selected; },
  });
  const flow = source.slice(source.indexOf('function usesFormalFlow('), source.indexOf('function nextPhaseForState('));
  vm.runInContext(flow + source.slice(start, end), context);
  context.syncMatchOptionsPanel({ phase: 'Lobby', availableGameModes: ['chaos'], matchOptions: { gameModeId: 'chaos' } }, true);
  assert.equal(chaosOption.hidden, false); assert.equal(option.hidden, true);
  assert.equal(showAbility, false);
  const hosted = { phase: 'Lobby', matchOptions: { gameModeId: 'competitive' } };
  context.syncMatchOptionsPanel(hosted, true);
  assert.equal(modeActions.hidden, true);
  assert.equal(showAbility, false);
  pending = { gameModeId: 'ability' };
  context.syncMatchOptionsPanel(hosted, true);
  assert.equal(showAbility, true);
  pending = { gameModeId: 'rush' };
  context.syncMatchOptionsPanel(hosted, true);
  assert.equal(showAbility, false);
  assert.equal(modeActions.hidden, false);
  pending = null;
  context.syncMatchOptionsPanel({ phase: 'Lobby', matchOptions: {} }, true);
  assert.equal(option.hidden, true);
  assert.equal(option.disabled, true);
  context.syncMatchOptionsPanel({ phase: 'Lobby', availableGameModes: ['random'], matchOptions: { gameModeId: 'random' } }, true);
  assert.equal(option.hidden, false);
  assert.equal(option.disabled, false);
  assert.equal(select.value, 'random');
  assert.deepEqual(unbalanced, { hidden: true, disabled: true });
  context.syncMatchOptionsPanel({ phase: 'Lobby', availableGameModes: ['unbalanced'], matchOptions: { gameModeId: 'unbalanced' } }, true);
  assert.deepEqual(unbalanced, { hidden: false, disabled: false });
  assert.deepEqual(option, { hidden: true, disabled: true });
  assert.equal(select.value, 'unbalanced');
  assert.equal(startButton.disabled, false);
  context.syncMatchOptionsPanel({ phase: 'Lobby', availableGameModes: [], matchOptions: { gameModeId: 'infection' } }, true);
  assert.deepEqual(infectionOption, { hidden: true, disabled: true });
  assert.equal(startButton.disabled, true);
  context.syncMatchOptionsPanel({ phase: 'Lobby', availableGameModes: ['infection'], matchOptions: { gameModeId: 'infection' } }, true);
  assert.deepEqual(infectionOption, { hidden: false, disabled: false });
  assert.equal(select.value, 'infection');
  assert.equal(startButton.disabled, false);
  for (const matchOptions of [{ gameModeId: 'duel' }, { matchMode: 'duel' }]) {
    context.syncMatchOptionsPanel({ phase: 'Lobby', matchOptions }, true);
    assert.equal(select.value, 'competitive');
    assert.equal(startButton.disabled, true);
  }
  context.syncMatchOptionsPanel({ phase: 'LiveGame', availableGameModes: ['random'], matchOptions: { gameModeId: 'random' } }, true);
  assert.equal(select.disabled, true);
});

test('only the selected mode decides how a match starts, even on older clients', () => {
  const handlers = new Map<string, (req: any, res: any) => void>();
  const app = { get() {}, post(path: string, handler: any) { handlers.set(path, handler); } };
  const room = createInitialSession();
  setSession(room);
  const commands: string[] = [];
  const deps = {
    isMatchAdmin: () => true, getPhase: () => room.phase, getRoom: () => room,
    getMatchOptions: () => room.matchOptions, ensureMatchOptions: () => room.matchOptions,
    applyMatchOptions, enqueuePluginCommand: (type: string) => commands.push(type),
    waitForModeCommand: () => ({ success: true, message: '' }), notify() {}, broadcastState() {},
  };
  registerGameModeRoutes(app as any, deps);
  function save(route: string, mode: string, oldToggle: boolean) {
    const matchOptions = { gameModeId: mode, matchRuntimeEnabled: oldToggle, teamAName: '蓝队' };
    handlers.get(route)!({ body: { matchOptions } }, { json() {} });
    assert.equal(room.matchOptions.teamAName, '蓝队');
  }

  for (const path of ['/api/admin/game-mode', '/api/admin/match-options']) {
    save(path, 'competitive', false);
    assert.equal(room.matchOptions.matchRuntimeEnabled, true);
    save(path, 'ability', false);
    assert.equal(room.matchOptions.matchRuntimeEnabled, true);
    assert.deepEqual(commands, []);
    save(path, 'rush', true);
    assert.equal(room.matchOptions.matchRuntimeEnabled, false);
    save(path, 'competitive', false);
    assert.equal(room.matchOptions.matchRuntimeEnabled, true);
    for (const mode of ['competitive', 'ability']) {
      save(path, mode, false);
      const response = { code: 200, status(n: number) { this.code = n; return this; }, json() {} };
      handlers.get('/api/admin/game-mode/start')!({ body: { gameModeId: mode } }, response);
      assert.equal(response.code, 409);
    }
    assert.deepEqual(commands, ['GAME_MODE_SELECT']);
    commands.length = 0;
  }
});

test('advancing a default desktop lobby prepares the formal flow without editing settings', () => {
  const room = createInitialSession();
  setSession(room);
  room.players.a = {
    playerId: 'a', name: 'A', role: 'Player', isReady: true, lobbyReady: 'self', steamId: '76561198000000001',
  };
  room.playerOrder = ['a'];
  assert.equal(advancePhase(GamePhase.Lobby, GamePhase.CaptainSelection, 'admin', 'admin', false), true);
  assert.equal(room.matchOptions.matchRuntimeEnabled, true);
});

test('entertainment modes cannot be advanced into the captain draft even when everyone is ready', () => {
  const room = createInitialSession();
  room.players.a = {
    playerId: 'a', name: 'A', role: 'Player', isReady: true, lobbyReady: 'self', steamId: '76561198000000001',
  };
  room.playerOrder = ['a'];
  setSession(room);
  for (const mode of ['rush', 'chaos', 'infection', 'random', 'unbalanced'] as const) {
    room.matchOptions.gameModeId = mode;
    assert.equal(advancePhase(GamePhase.Lobby, GamePhase.CaptainSelection, 'admin', 'admin', false), false);
    assert.equal(room.phase, GamePhase.Lobby);
  }
});

test('infection web routes reject missing provider and wrong map, and make no local Live transition', () => {
  const handlers = new Map<string, (req: any, res: any) => void>();
  const app = { get() {}, post(path: string, handler: any) { handlers.set(path, handler); } };
  const session = createInitialSession();
  const commands: { type: string; payload: any }[] = [];
  let currentMap: string | undefined;
  const deps = {
    isMatchAdmin: () => true, getPhase: () => session.phase, getAvailableGameModes: () => session.availableGameModes,
    getCurrentMap: () => currentMap,
    getMatchOptions: () => session.matchOptions, ensureMatchOptions: () => session.matchOptions,
    applyMatchOptions: (options: unknown) => Object.assign(session.matchOptions, options),
    enqueuePluginCommand: (type: string, payload: any) => commands.push({ type, payload }),
    notify() {}, broadcastState() {},
  };
  registerGameModeRoutes(app as any, { ...deps, waitForModeCommand: () => ({ success: true, message: '' }) });
  function post(path: string, body: any = {}) {
    const res = { code: 200, status(code: number) { this.code = code; return this; }, json() {} };
    handlers.get(path)!({ body }, res);
    return res.code;
  }
  assert.equal(post('/api/admin/match-options', { matchOptions: { gameModeId: 'infection' } }), 400);
  assert.equal(post('/api/admin/game-mode', { gameModeId: 'infection' }), 400);
  session.matchOptions.gameModeId = 'infection';
  assert.equal(post('/api/admin/game-mode/start'), 400);
  assert.deepEqual(commands, []);
  session.availableGameModes = ['infection'];
  assert.equal(post('/api/admin/game-mode', { gameModeId: 'infection', cvarOverrides: { mp_roundtime_defuse: '1' } }), 200);
  assert.equal(post('/api/admin/game-mode/start'), 400);
  currentMap = 'de_dust2';
  assert.equal(post('/api/admin/game-mode/start', { mapName: 'de_mirage' }), 400);
  assert.equal(post('/api/admin/game-mode/start'), 200);
  assert.deepEqual(commands.map(({ type }) => type), ['GAME_MODE_SELECT', 'GAME_MODE_START']);
  assert.deepEqual(commands[1].payload.cvarOverrides, {});
  assert.equal(commands[1].payload.mapName, 'de_dust2');
  currentMap = 'de_mirage';
  assert.equal(post('/api/admin/game-mode/start', { mapName: 'de_dust2' }), 400);
  assert.equal(post('/api/admin/game-mode/start'), 200);
  assert.equal(commands[2].payload.mapName, 'de_mirage');
  assert.equal(session.phase, GamePhase.Lobby);
});

test('infection tracks real bridge heartbeats and returns to lobby when the server switches to warmup', () => {
  const session = createInitialSession();
  session.matchOptions.matchRuntimeEnabled = true;
  setSession(session);
  const handlers = new Map<string, (req: any, res: any) => void>();
  const app = { get() {}, post(path: string, ...chain: any[]) { handlers.set(path, chain[chain.length - 1]); } };
  registerPluginRoutes(app as any, { broadcastState() {}, requestStateBroadcast() {}, flushStateBroadcast() {}, notifyMessage() {} });
  let sequence = 0;
  function heartbeat(gameMode: unknown, modeId: string, phase: string) {
    const response = { code: 200, body: undefined as any, status(code: number) { this.code = code; return this; }, json(body: any) { this.body = body; } };
    handlers.get('/api/plugin/heartbeat')!({ body: {
      heartbeatInstanceId: 'infection-bridge', heartbeatStartedAtTicks: '1010', heartbeatSequence: ++sequence,
      availableGameModes: ['infection'], mapName: 'de_dust2', gameMode, serverActivity: { modeId, phase },
    } }, response);
    assert.equal(response.code, 200);
    return response.body;
  }
  const warmup = { modeId: 'infection', lifecycle: 'Warmup', revision: 10, warmupSeconds: 15 };
  assert.equal(heartbeat(warmup, 'infection', 'warmup').gameModeRevision, 10);
  assert.equal(session.phase, GamePhase.PreGameSetup);
  assert.equal(session.matchOptions.matchRuntimeEnabled, false);
  const live = { ...warmup, lifecycle: 'Live', revision: 11 };
  assert.equal(heartbeat(live, 'infection', 'live').gameModeId, 'infection');
  assert.equal(session.phase, GamePhase.LiveGame);
  assert.equal(session.matchOptions.gameModeId, 'infection');
  assert.equal(session.liveGameData.formalStatsStarted === true, false);
  const data = session.liveGameData;
  heartbeat(live, 'infection', 'live');
  assert.equal(session.liveGameData, data);
  const response = { status() { return this; }, json() {} };
  handlers.get('/api/plugin/event')!({ body: { matchId: session.matchId, type: 'round_end', payload: { winner: 'CT', round: 1 } } }, response);
  assert.equal(session.liveGameData.scoreCT, 0);
  assert.equal(session.liveGameData.matchFinished, false);
  heartbeat(null, 'warmup', 'waiting');
  assert.equal(session.phase, GamePhase.Lobby);
  assert.equal(session.gameModeRuntime, undefined);
  assert.equal(session.liveGameData.serverActivity?.modeId, 'warmup');
});

test('heartbeat route rejects late requests before state mutation or command dequeue and accepts restarts', () => {
  const session = createInitialSession();
  session.selectedSide = 'CT';
  session.players.a = { playerId: 'a', name: 'A', role: 'Player', isReady: true, rosterTeam: 'A', steamId: '76561198000000001' };
  session.players.b = { playerId: 'b', name: 'B', role: 'Player', isReady: true, rosterTeam: 'B', steamId: '76561198000000002' };
  setSession(session);
  const handlers = new Map<string, (req: any, res: any) => void>();
  const app = { get() {}, post(path: string, ...chain: any[]) { handlers.set(path, chain[chain.length - 1]); } };
  let broadcasts = 0;
  registerPluginRoutes(app as any, { broadcastState() { broadcasts++; }, requestStateBroadcast() {}, flushStateBroadcast() {}, notifyMessage() {} });
  const heartbeat = (instance: string, epoch: string, sequence: number, revision: number, lifecycle = 'Live') => {
    const response = { code: 200, body: undefined as any, status(code: number) { this.code = code; return this; }, json(body: any) { this.body = body; } };
    handlers.get('/api/plugin/heartbeat')!({ body: {
      heartbeatInstanceId: instance, heartbeatStartedAtTicks: epoch, heartbeatSequence: sequence,
      gameMode: { modeId: 'random', lifecycle, revision, warmupSeconds: 15 }, availableGameModes: ['random'],
      mapName: `${instance}-${sequence}`,
    } }, response);
    return response;
  };
  // Live arrives first. Its older Warmup request must not roll back the match.
  assert.equal(heartbeat('bridge-one', '100', 3, 3).code, 200);
  const firstMatch = session.matchId;
  Object.assign(session.liveGameData!, { scoreA: 7, scoreB: 4, lastScoredRound: 11 });
  const pending = enqueuePluginCommand('GAME_MODE_STOP', { label: 'heartbeat-order-test' });
  const acceptedBroadcasts = broadcasts;
  assert.equal(heartbeat('bridge-one', '100', 2, 2, 'Warmup').code, 409);
  assert.equal(heartbeat('bridge-one', '100', 3, 3).code, 409);
  assert.equal(session.phase, GamePhase.LiveGame);
  assert.equal(session.matchId, firstMatch);
  assert.equal(session.liveGameData!.scoreA, 7);
  assert.equal(session.liveGameData!.mapName, 'bridge-one-3');
  assert.equal(broadcasts, acceptedBroadcasts);
  const next = heartbeat('bridge-one', '100', 4, 3);
  assert.equal(next.code, 200);
  assert.equal(session.liveGameData!.scoreA, 7);
  assert.ok(next.body.commands.some((command: any) => command.id === pending.id));
  cancelPluginCommands(command => command.id === pending.id);
  // Core may restart while the bridge remains loaded: request order, not Core revision, wins.
  assert.equal(heartbeat('bridge-one', '100', 5, 1).code, 200);
  assert.notEqual(session.matchId, firstMatch);
  assert.equal(session.gameModeRuntime!.revision, 1);
  const secondMatch = session.matchId;
  assert.equal(heartbeat('bridge-one', '100', 6, 1).code, 200);
  assert.equal(session.matchId, secondMatch);
  // A bridge reload resets request sequence. Retired and never-before-seen older instances stay rejected.
  assert.equal(heartbeat('bridge-two', '200', 1, 1).code, 200);
  assert.equal(session.matchId, secondMatch);
  assert.equal(heartbeat('bridge-one', '100', 999, 99, 'Warmup').code, 409);
  assert.equal(heartbeat('old-unseen', '50', 999, 99, 'Warmup').code, 409);
  assert.equal(session.phase, GamePhase.LiveGame);
  assert.equal(session.matchId, secondMatch);
  assert.equal(session.gameModeRuntime!.revision, 1);
  assert.equal(heartbeat('bridge-two', '200', 2, 1, 'Warmup').code, 200);
  assert.equal(session.phase, GamePhase.PreGameSetup);
});

test('one host reconnects, retries Random, stops Chaos and returns to formal preparation without old options', async () => {
  const room = createInitialSession();
  setSession(room);
  room.players.host = { playerId: 'host', name: '主持', identityId: 'admin', role: 'Admin', isReady: true };
  room.players.player = { playerId: 'player', name: '队员', role: 'Player', isReady: true };
  const connections = new Map<string, EventEmitter>();
  const io = Object.assign(new EventEmitter(), { sockets: { sockets: connections } });
  const authorize = registerMatchAdminSessions(io as any, () => room,
    (identity, session) => identity === 'admin' && session === 'valid');
  function connect(id: string, playerId: string, desktopHost: boolean) {
    const socket = Object.assign(new EventEmitter(), {
      id, data: { playerId, desktopHost, identityId: 'admin', playerCenterSessionId: 'valid' },
    });
    connections.set(id, socket);
    io.emit('connection', socket);
    let proof: string | null = null;
    socket.emit('MATCH_ADMIN_SESSION', (value: string | null) => { proof = value; });
    return proof;
  }
  const handlers = new Map<string, Function>();
  const app = { get() {}, post(path: string, handler: Function) { handlers.set(path, handler); } };
  const sent: string[] = [];
  let failStart = true;
  registerGameModeRoutes(app as any, {
    getRoom: () => room, getAvailableGameModes: () => ['random','chaos','competitive'],
    isMatchAdmin: authorize, getPhase: () => room.phase, getMatchOptions: () => room.matchOptions,
    ensureMatchOptions: () => room.matchOptions, applyMatchOptions, notify() {}, broadcastState() {},
    enqueuePluginCommand(type, payload) {
      sent.push(type);
      if (type !== 'GAME_MODE_STOP') assert.equal(payload.warmupSeconds, 20);
      return type;
    },
    waitForModeCommand: async type => {
      if (type === 'GAME_MODE_START' && failStart) {
        failStart = false;
        return { success: false, message: '未能启动' };
      }
      return { success: true, message: 'ok' };
    },
  });
  async function post(auth: string | null, path: string, mode: string) {
    const req = { get: () => auth ? 'Bearer ' + auth : '', body: {
      gameModeId: mode, warmupSeconds: 299, matchRuntimeEnabled: true, adminPassword: 'retired',
      cvarOverrides: { mp_warmuptime: '299' },
    }};
    const res = { code: 200, status(code: number) { this.code = code; return this; }, json() {} };
    await handlers.get('/api/admin/game-mode' + path)!(req, res);
    return res.code;
  }
  assert.equal(connect('member', 'player', true), null);
  assert.equal(connect('web', 'host', false), null);
  const old = connect('old', 'host', true);
  assert.ok(old);
  connections.delete('old');
  for (const route of ['', '/start', '/stop']) {
    assert.equal(await post(null, route, 'random'), 403);
    assert.equal(await post(old, route, 'random'), 403);
  }
  assert.deepEqual(sent, []);
  const proof = connect('reconnected', 'host', true);
  let revision = 0;
  for (const modeId of ['random', 'chaos'] as const) {
    assert.equal(await post(proof, '', modeId), 200);
    assert.equal(room.matchOptions.matchRuntimeEnabled, false);
    assert.equal(room.matchOptions.gameModeCvarOverrides?.mp_warmuptime, undefined);
    if (modeId === 'random') {
      assert.equal(await post(proof, '/start', modeId), 409);
      assert.equal(room.phase, GamePhase.Lobby);
    }
    assert.equal(await post(proof, '/start', modeId), 200);
    for (const lifecycle of ['Warmup', 'Live', 'Stopped'] as const) {
      if (lifecycle === 'Stopped') assert.equal(await post(proof, '/stop', modeId), 200);
      synchronizeGameModeRuntime({ modeId, lifecycle, revision: ++revision, warmupSeconds: 20 });
      assert.equal(room.phase, lifecycle === 'Live' ? GamePhase.LiveGame :
        lifecycle === 'Warmup' ? GamePhase.PreGameSetup : GamePhase.Lobby);
    }
    assert.equal(room.timerEndAt, null);
    assert.deepEqual(room.matchOptions.gameModeCvarOverrides, {});
  }
  assert.equal(await post(proof, '', 'competitive'), 200);
  assert.equal(room.matchOptions.matchRuntimeEnabled, true);
  assert.equal(await post(proof, '/start', 'competitive'), 409);
  assert.deepEqual(sent, ['GAME_MODE_SELECT', 'GAME_MODE_START', 'GAME_MODE_START', 'GAME_MODE_STOP',
    'GAME_MODE_SELECT', 'GAME_MODE_START', 'GAME_MODE_STOP']);
});

test('game-side choices, live state and waiting are reflected for every web mode', () => {
  for (const modeId of ['competitive', 'rush', 'ability', 'unbalanced', 'infection', 'chaos', 'random'] as const) {
    const room = createInitialSession();
    setSession(room);
    const mode = { modeId, revision: 1, warmupSeconds: 37, cvarOverrides: modeId === 'competitive' ? { mp_freezetime: '7' } : {} };
    synchronizeGameModeRuntime({ ...mode, lifecycle: 'Lobby' });
    assert.equal(room.matchOptions.gameModeId, modeId);
    assert.equal(room.matchOptions.gameModeWarmupSeconds, 37);
    if (modeId === 'competitive') assert.equal(room.matchOptions.gameModeCvarOverrides?.mp_freezetime, '7');
    synchronizeGameModeRuntime({ ...mode, lifecycle: 'Warmup', revision: 2 });
    assert.equal(room.phase, GamePhase.PreGameSetup);
    synchronizeGameModeRuntime({ ...mode, lifecycle: 'Live', revision: 3 });
    assert.equal(room.phase, GamePhase.LiveGame, modeId);
    if (modeId === 'unbalanced') assert.equal(room.liveGameData?.formalStatsStarted, false);
    synchronizeGameModeRuntime(undefined);
    assert.equal(room.phase, GamePhase.Lobby);
    assert.equal(room.matchOptions.gameModeWarmupSeconds, 20);
    assert.deepEqual(room.matchOptions.gameModeCvarOverrides, {});
  }
});

test('only an explicit game-side result confirms a mode command; a rejected save cannot replace room options', async () => {
  cancelPluginCommands(() => true);
  const room = createInitialSession();
  setSession(room);
  const handlers = new Map<string, (req: any, res: any) => Promise<unknown>>();
  const app = { get() {}, post(path: string, handler: any) { handlers.set(path, handler); } };
  registerGameModeRoutes(app as any, {
    isMatchAdmin: () => true, getPhase: () => room.phase, getMatchOptions: () => room.matchOptions,
    ensureMatchOptions: () => room.matchOptions, applyMatchOptions: options => Object.assign(room.matchOptions, options),
    enqueuePluginCommand, waitForModeCommand, notify() {}, broadcastState() {},
  });
  const post = (suffix: string, body = {}) => {
    const res = { code: 200, data: undefined as any, status(code: number) { this.code = code; return this; },
      json(data: any) { this.data = data; } };
    const done = handlers.get('/api/admin/game-mode' + suffix)!({ body }, res);
    return { res, done };
  };
  const select = post('', { gameModeId: 'rush' });
  assert.equal(select.res.data, undefined);
  assert.equal(post('/start').res.code, 409);
  const [cmd] = takeQueuedPluginCommands();
  assert.equal(cmd.type, 'GAME_MODE_SELECT');
  ackPluginCommand(cmd.id, { success: false, message: '当前比赛尚未结束' });
  await select.done;
  assert.equal(select.res.code, 409);
  assert.equal(select.res.data.error, '当前比赛尚未结束');
  assert.equal(room.matchOptions.gameModeId, 'competitive');
  assert.equal(post('/start').res.code, 409);
  const accepted = post('', { gameModeId: 'rush' });
  ackPluginCommand(takeQueuedPluginCommands()[0].id, { success: true, message: 'accepted' });
  await accepted.done;
  assert.equal(room.matchOptions.gameModeId, 'rush');
  const start = post('/start');
  assert.equal(start.res.data, undefined);
  ackPluginCommand(takeQueuedPluginCommands()[0].id, { success: true, message: 'accepted' });
  await start.done;
  assert.equal(start.res.data.success, true);
  const stop = post('/stop');
  ackPluginCommand(takeQueuedPluginCommands()[0].id);
  await stop.done;
  assert.equal(stop.res.code, 409);
  const delayed = enqueuePluginCommand('GAME_MODE_START', {});
  assert.equal((await waitForModeCommand(delayed, 5)).success, false);
  assert.equal(getPluginCommand(delayed.id), undefined);
});

test('rapid edits and double start wait for the newest save, and failed saves never start', async () => {
  const fs = await import('node:fs');
  const vm = await import('node:vm');
  const source = fs.readFileSync('public/js/lobby-app.js', 'utf8');
  const calls: string[] = [];
  const replies: ((accepted: boolean) => void)[] = [];
  const room: any = { _currentGamePhase: 'Lobby' };
  let mode = 'random';
  const recovery = { hidden: true };
  const ctx = vm.createContext({
    window: room, clearTimeout, document: {
      getElementById(id: string) {
        if (id === 'game-mode-id') return { value: mode };
        if (id === 'match-options-recovery') return recovery;
        return null;
      },
    },
    getPendingMatchOptions: () => room.pending, clearPendingMatchOptions() { room.pending = null; },
    syncMatchOptionsPanel() {}, showLobbyNotice() {},
    postMatchAdmin(path: string, body: any) {
      if (body.matchOptions) {
        assert.equal('gameModeWarmupSeconds' in body.matchOptions, false);
        assert.equal('matchController' in body.matchOptions, false);
        assert.equal('matchRuntimeEnabled' in body.matchOptions, false);
        assert.equal('warmupSeconds' in body.gameMode, false);
      }
      calls.push(path.endsWith('/start') ? 'start:' + body.gameModeId : 'save:' + body.matchOptions.gameModeId);
      return new Promise(resolve => replies.push(ok => resolve({ ok, json: async () => ({ success: ok }) })));
    },
  });
  vm.runInContext(source.slice(source.indexOf('async function saveMatchOptions('),
    source.indexOf("ws.on('LOGIN_RESPONSE'")), ctx);
  room.pending = { mode };
  const first = ctx.saveMatchOptions({ silent: true });
  mode = 'rush';
  room.pending = { mode };
  const start = ctx.startSelectedGameMode();
  await ctx.startSelectedGameMode();
  assert.deepEqual(calls, ['save:random']);
  replies.shift()!(true);
  await first;
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(calls, ['save:random', 'save:rush']);
  replies.shift()!(true);
  await new Promise(resolve => setImmediate(resolve));
  assert.deepEqual(calls, ['save:random', 'save:rush', 'start:rush']);
  replies.shift()!(true);
  await start;
  room.pending = { mode };
  const failed = ctx.startSelectedGameMode();
  replies.shift()!(false);
  await failed;
  assert.equal(recovery.hidden, false);
  const retry = ctx.saveMatchOptions();
  replies.shift()!(true);
  assert.equal(await retry, true);
  assert.equal(recovery.hidden, true);
  assert.equal(calls.filter(call => call.startsWith('start')).length, 1);
});
