import test from 'node:test';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import assert from 'node:assert/strict';
import { entertainmentOptionError, GAME_MODE_MANIFESTS, isLoadedGameMode, normalizeGameModeOverrides } from './game-mode';
import { poolNotice } from './entertainment-options';
import { GamePhase } from './types';
import { registerGameModeRoutes } from './routes/game-mode-routes';
import { registerPluginRoutes } from './plugin-api';
import { createInitialSession, setSession } from './session-manager';
import { applyMatchOptions } from './game-flow-manager';
import { serializeSessionSnapshot, deserializeSessionSnapshot } from './session-persistence';
import { acceptEntertainment, entertainmentFor } from './entertainment-settings';
import { ackPluginCommand, cancelPluginCommands, enqueuePluginCommand, takeQueuedPluginCommands, waitForModeCommand } from './plugin-command-queue';

test('长期设置只从游戏服读取；选择、队名、旧快照及开赛不能反写，过期心跳与确认不得倒退', async () => {
  const room = createInitialSession();
  setSession(room);
  cancelPluginCommands(() => true);
  const routes = new Map<string, Function>();
  const app = { get() {}, post(path: string, ...chain: Function[]) { routes.set(path, chain.at(-1)!); } };
  registerPluginRoutes(app as any, {
    broadcastState() {}, requestStateBroadcast() {}, flushStateBroadcast() {}, notifyMessage() {},
  });
  const router = registerGameModeRoutes(app as any, {
    isMatchAdmin: req => req.body.admin === true, getPhase: () => room.phase, getRoom: () => room,
    getAvailableGameModes: () => room.availableGameModes, getMatchOptions: () => room.matchOptions,
    ensureMatchOptions: () => room.matchOptions, applyMatchOptions, enqueuePluginCommand, waitForModeCommand,
    notify() {}, broadcastState() {},
  });
  const defaults = (mode: 'random' | 'chaos') => Object.fromEntries(GAME_MODE_MANIFESTS[mode].cvars
    .filter(item => item.webEditable).map(item => [item.name, item.defaultValue]));
  const instance = 'a'.repeat(32);
  const owner: Record<string, string> = { ...defaults('chaos'), css_chaos_games: 'F32', css_chaos_mods: 'none' };
  function settings(revision: number, interval = '1', source = instance) {
    return { instance: source, revision, modes: {
      random: { ...defaults('random'), css_random_income: '8' }, chaos: { ...owner, css_chaos_interval: interval },
    } };
  }
  let sequence = 0;
  const response = () => ({ code: 200, status(code: number) { this.code = code; return this; }, json() {} });
  function heartbeat(snapshot: { instance: string; revision: number; modes: object; recoveryModes?: string[] } | null | undefined, mode?: string) {
    const res = response();
    routes.get('/api/plugin/heartbeat')!({ body: {
      heartbeatInstanceId: 'bridge', heartbeatStartedAtTicks: '100', heartbeatSequence: ++sequence,
      availableGameModes: ['random', 'chaos', 'rush'], ...(snapshot === undefined ? {} : { entertainment: snapshot }), mapName: 'de_mirage',
      serverActivity: { modeId: 'warmup', phase: 'waiting' },
      gameMode: mode && { modeId: mode, lifecycle: 'Lobby', revision: snapshot.revision, warmupSeconds: 20,
        cvarOverrides: { css_chaos_interval: '5' } },
    } }, res);
    return res.code;
  }
  const ack = (type: string, snapshot?: ReturnType<typeof settings>, success = true) => {
    const [command] = takeQueuedPluginCommands();
    assert.equal(command?.type, type);
    ackPluginCommand(command.id, { success, message: success ? 'ok' : '拒绝', entertainment: snapshot });
    return command.payload;
  };
  assert.equal(heartbeat(settings(0)), 200);
  const selecting = router.select({ gameModeId: 'chaos' });
  assert.deepEqual(ack('GAME_MODE_SELECT', settings(1)).cvarOverrides, {});
  assert.ok((await selecting).success);
  assert.deepEqual(room.matchOptions.gameModeCvarOverrides, owner);
  const version = room.matchOptions.entertainmentVersion;
  const edit = { gameModeId: 'chaos', cvarOverrides: { css_chaos_interval: '4' }, settingsVersion: version };
  for (const form of [
    { ...edit, settingsVersion: undefined },
    { ...edit, settingsVersion: null },
    { gameModeId: 'chaos', gameModeCvarOverrides: edit.cvarOverrides },
    { matchOptions: { gameModeId: 'chaos', teamAName: room.matchOptions.teamAName,
        teamBName: room.matchOptions.teamBName, gameModeCvarOverrides: edit.cvarOverrides },
      gameMode: { gameModeId: 'chaos', cvarOverrides: edit.cvarOverrides } },
  ]) {
    const result = router.select(form);
    assert.deepEqual(takeQueuedPluginCommands(), []);
    assert.equal((await result).status, 409);
    assert.deepEqual(room.matchOptions.gameModeCvarOverrides, owner);
  }
  const mismatch = router.select(edit);
  ack('GAME_MODE_CONFIGURE', settings(2, '3'));
  assert.equal((await mismatch).status, 409);
  assert.equal(room.matchOptions.entertainmentVersion, version);
  const changing = router.select(edit);
  assert.deepEqual(ack('GAME_MODE_CONFIGURE', settings(2, '4')).cvarOverrides, edit.cvarOverrides);
  assert.ok((await changing).success);
  assert.equal(heartbeat(settings(1), 'chaos'), 409);
  assert.equal((await router.select(edit)).status, 409);
  assert.ok((await router.select({ matchOptions: { teamAName: '新名字', gameModeCvarOverrides: owner },
    gameMode: { gameModeId: 'chaos', cvarOverrides: owner } })).success);
  assert.deepEqual(takeQueuedPluginCommands(), []);
  assert.equal(room.matchOptions.teamAName, '新名字');
  assert.equal(room.matchOptions.gameModeCvarOverrides!.css_chaos_interval, '4');
  const starting = router.start({ gameModeId: 'chaos', cvarOverrides: owner });
  assert.deepEqual(ack('GAME_MODE_START').cvarOverrides, {});
  assert.ok((await starting).success);
  assert.equal(heartbeat(settings(3, '3'), 'chaos'), 200);
  assert.equal(heartbeat(settings(4, '3')), 200);
  assert.equal(room.matchOptions.gameModeCvarOverrides!.css_chaos_interval, '3');
  const reset = { gameModeId: 'chaos', resetSettings: true, settingsVersion: room.matchOptions.entertainmentVersion };
  const unauth = response();
  await routes.get('/api/admin/game-mode')!({ body: reset }, unauth);
  assert.equal(unauth.code, 403);
  assert.equal((await router.select({ ...reset, cvarOverrides: {} })).status, 400);
  const failed = router.select(reset);
  ack('GAME_MODE_RESET', undefined, false);
  assert.equal((await failed).status, 409);
  assert.equal(room.matchOptions.gameModeCvarOverrides!.css_chaos_interval, '3');
  const restoring = router.select(reset);
  ack('GAME_MODE_RESET', settings(5));
  assert.ok((await restoring).success);
  assert.deepEqual(room.matchOptions.gameModeCvarOverrides, owner);
  const switching = router.select({ gameModeId: 'random', cvarOverrides: { css_random_income: '1' } });
  assert.deepEqual(ack('GAME_MODE_SELECT', settings(6)).cvarOverrides, {});
  assert.ok((await switching).success);
  assert.equal(room.matchOptions.gameModeCvarOverrides!.css_random_income, '8');
  const back = router.select({ gameModeId: 'chaos', matchOptions: { gameModeCvarOverrides: { css_chaos_interval: '5' } } });
  assert.deepEqual(ack('GAME_MODE_SELECT', settings(7)).cvarOverrides, {});
  assert.ok((await back).success);
  assert.deepEqual(room.matchOptions.gameModeCvarOverrides, owner);
  const late = router.select({ ...edit, settingsVersion: room.matchOptions.entertainmentVersion });
  const [sent] = takeQueuedPluginCommands();
  assert.equal(sent.type, 'GAME_MODE_CONFIGURE');
  assert.equal(heartbeat(settings(0, '2', 'b'.repeat(32))), 200);
  ackPluginCommand(sent.id, { success: true, entertainment: settings(8, '4') });
  assert.equal((await late).status, 409);
  assert.equal(room.matchOptions.gameModeCvarOverrides!.css_chaos_interval, '2');
  assert.equal((await router.select(reset)).status, 409);
  const restored = deserializeSessionSnapshot(serializeSessionSnapshot(room))!;
  assert.equal(restored.matchOptions.entertainmentVersion, undefined);
  assert.deepEqual(restored.matchOptions.gameModeCvarOverrides, {});
  for (const unavailable of [null, undefined]) {
    assert.equal(heartbeat(settings(7)), 200);
    const token = room.matchOptions.entertainmentVersion;
    assert.ok(token);
    assert.equal(acceptEntertainment(room, unavailable, 'ack'), false);
    assert.equal(heartbeat({ instance, revision: 8, modes: { chaos: {} } }), 409);
    assert.equal(room.matchOptions.entertainmentVersion, token);
    assert.equal(heartbeat(unavailable), 200);
    assert.equal(entertainmentFor(room), undefined);
    assert.equal(room.matchOptions.entertainmentVersion, undefined);
    assert.deepEqual(room.matchOptions.gameModeCvarOverrides, {});
    assert.equal((await router.select({ ...edit, settingsVersion: token })).status, 409);
  }
  const legacy = router.select({ gameModeId: 'rush' });
  ack('GAME_MODE_SELECT');
  assert.ok((await legacy).success);
  assert.equal(room.matchOptions.gameModeId, 'rush');
  const damage = { instance, revision: 1, modes: { random: defaults('random') }, recoveryModes: ['chaos'] };
  assert.equal(heartbeat(damage, 'random'), 200);
  assert.equal(room.matchOptions.gameModeId, 'random');
  const damagedSelect = router.select({ gameModeId: 'chaos' });
  const [selection] = takeQueuedPluginCommands();
  assert.equal(selection.type, 'GAME_MODE_SELECT');
  assert.equal(selection.payload.modeId, 'chaos');
  assert.equal(room.matchOptions.gameModeId, 'random');
  ackPluginCommand(selection.id, { success: true, entertainment: { ...damage, revision: 2 } });
  assert.ok((await damagedSelect).success);
  assert.equal(room.matchOptions.entertainmentRecovery, true);
  assert.equal((await router.start({ gameModeId: 'chaos' })).status, 409);
  const recoveryVersion = room.matchOptions.entertainmentVersion;
  assert.equal((await router.select({ ...edit, settingsVersion: recoveryVersion })).status, 409);
  assert.deepEqual(takeQueuedPluginCommands(), []);
  const recovering = router.select({ ...reset, settingsVersion: recoveryVersion });
  assert.equal(ack('GAME_MODE_RESET', settings(3)).settingsVersion, recoveryVersion);
  assert.ok((await recovering).success);
  assert.equal(room.matchOptions.entertainmentRecovery, undefined);
  assert.deepEqual(room.matchOptions.gameModeCvarOverrides, owner);
  assert.deepEqual(takeQueuedPluginCommands(), []);
});

test('轮盘仅在相应插件报告已加载后可选',()=>{
  assert.equal(isLoadedGameMode('chaos', ['random']),false);
  assert.equal(isLoadedGameMode('chaos', ['chaos']),true);
  assert.equal(GAME_MODE_MANIFESTS.chaos.pluginKey,'CaorenCupGamemode_Chaos');
});
test('通用比赛设置入口不能绕过轮盘插件加载状态',()=>{
  let handler: any;
  const app = { get() {}, post(_path: string, h: any) { if (_path === '/api/admin/match-options') handler = h; } };
  let writes = 0;
  const data = { gameModeId:'chaos', matchMode:'competitive' };
  const deps = { isMatchAdmin:()=>true, getPhase:()=>GamePhase.Lobby, getAvailableGameModes:()=>[],
    ensureMatchOptions:()=>data as any, applyMatchOptions:()=>{ writes++; return data as any; },
    getMatchOptions: () => data as any, waitForModeCommand: () => ({success:true, message:""}),
    enqueuePluginCommand: () => assert.fail("未加载时不得下发命令"), notify() {}, broadcastState() {} };
  registerGameModeRoutes(app as any, deps);
  let code = 200;
  const response = { status(n: number) { code=n; return this; }, json() {} };
  handler({ body:{ matchOptions:data } },response);
  assert.equal(code,400); assert.equal(writes,0);
});
test('轮盘保留 1–5 回合换组，旧预算与独占值不再下发', () => {
  const key = 'css_chaos_interval';
  for (const value of ['1', '2', '5']) {
    assert.deepEqual(normalizeGameModeOverrides('chaos', {
      [key]: value, css_chaos_budget: '7', css_chaos_count: '2-3', css_chaos_exclusive: '0',
    }), { [key]: value });
  }
  for (const value of ['0', '6', '30', '1.2', 'NaN']) {
    assert.deepEqual(normalizeGameModeOverrides('chaos', { [key]: value }), {});
  }
  assert.deepEqual(normalizeGameModeOverrides('competitive', { [key]: '1' }), {});
});

test('娱乐设置逐项守住边界，不能用小数、空白或跨模式参数绕过', () => {
  for (const mode of ['random', 'chaos'] as const) {
    const other = mode === 'chaos' ? 'random' : 'chaos';
    for (const item of GAME_MODE_MANIFESTS[mode].cvars.filter(c => c.webEditable)) {
      assert.equal(entertainmentOptionError(mode, { [item.name]: item.defaultValue }), undefined);
      assert.ok(entertainmentOptionError(other, { [item.name]: item.defaultValue }));
      if (item.type !== 'integer') continue;
      for (const value of [item.min, item.max]) {
        const overrides = { [item.name]: String(value) };
        assert.deepEqual(normalizeGameModeOverrides(mode, overrides), overrides);
      }
      for (const value of [String(item.min - 1), String(item.max + 1), '1.0', '1e0', ' 1', '1\n', 1]) {
        assert.ok(entertainmentOptionError(mode, { [item.name]: value }));
      }
    }
  }
});

test('小修改可以全关，完整玩法不可清空，卡池至少保留三张，概率合计必须为 100', () => {
  for (const value of ['none', 'all', 'H01.H05', 'M04.W08.G13.H14.E03.T01']) {
    assert.equal(entertainmentOptionError('chaos', { css_chaos_mods: value }), undefined);
  }
  for (const value of ['M01', 'M04.M04', 'M04.', 'F32', 'G13;quit', 'H01 H05', 'T12'.repeat(800)]) {
    assert.ok(entertainmentOptionError('chaos', { css_chaos_mods: value }));
  }
  for (const value of ['none', '', 'F00', 'F43', 'F01.F01']) {
    assert.ok(entertainmentOptionError('chaos', { css_chaos_games: value }));
  }
  for (const value of ['15.25.35.20.4', '100.0.1.0.0', '0.0.100', '0.0.0.0.-1', '0.0.0..100']) {
    assert.ok(entertainmentOptionError('chaos', { css_chaos_weights: value }));
  }
  for (const value of ['extra_jump.ant', 'ant.ant.earth_wall', 'unknown.ant.earth_wall', '', 'none']) {
    assert.ok(entertainmentOptionError('random', { css_random_cards: value }));
  }
  assert.match(poolNotice('ant.quick_dash.earth_wall'), /取消首蓝/);
  assert.match(poolNotice('ant.extra_jump.earth_wall'), /保留首蓝/);
});

test('非法组合不下发，校验成功且游戏服确认后才更新大厅，开始沿用已保存参数', async () => {
  const cmds: any[] = [];
  let options: any = { gameModeId: 'chaos', matchMode: 'competitive', gameModeCvarOverrides: {} };
  let accepted = false;
  const router = registerGameModeRoutes({ get() {}, post() {} } as any, {
    isMatchAdmin: () => true, getPhase: () => GamePhase.Lobby, getAvailableGameModes: () => ['chaos', 'random'],
    ensureMatchOptions: () => options, getMatchOptions: () => options, applyMatchOptions: value => { options = value; return options; },
    enqueuePluginCommand: (type, payload) => cmds.push({ type, payload }),
    waitForModeCommand: async () => ({ success: accepted, message: '游戏服拒绝' }),
    notify() {}, broadcastState() {},
  });
  const cvarOverrides = { css_chaos_games: 'F05.F32', css_chaos_weights: '0.0.0.0.100', css_chaos_mods: 'none' };
  const invalid = await router.select({ cvarOverrides: { ...cvarOverrides, css_chaos_games: 'F99' } });
  assert.equal('status' in invalid && invalid.status, 400);
  assert.equal(cmds.length, 0);
  assert.equal((await router.select({ cvarOverrides })).success, false);
  assert.deepEqual(options.gameModeCvarOverrides, {});
  accepted = true;
  assert.equal((await router.select({ cvarOverrides })).success, true);
  assert.deepEqual(options.gameModeCvarOverrides, cvarOverrides);
  assert.equal((await router.start({ gameModeId: 'chaos' })).success, true);
  assert.deepEqual(cmds[2].payload.cvarOverrides, cvarOverrides);
  assert.equal((await router.select({ gameModeId: 'random' })).success, true);
  assert.deepEqual(cmds[3].payload.cvarOverrides, {});
});

test('客户端图鉴每一项都能按稳定键通过对应模式白名单', () => {
  const context = { window: {} as any };
  runInNewContext(readFileSync('public/js/entertainment-catalog.js', 'utf8'), context);
  const { cards, games, modifiers } = context.window.CaorenCatalog;
  assert.deepEqual([cards.length, games.length, modifiers.length], [71, 42, 56]);
  const cardIds = cards.map(card => card.key).join('.');
  assert.equal(poolNotice(cardIds), undefined);
  assert.equal(entertainmentOptionError('random', { css_random_cards: cardIds }), undefined);
  assert.equal(entertainmentOptionError('chaos', {
    css_chaos_games: games.map(game => game.id).join('.'),
    css_chaos_mods: modifiers.map(mod => mod.id).join('.'),
  }), undefined);
});
