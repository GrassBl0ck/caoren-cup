import test from 'node:test';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import assert from 'node:assert/strict';
import { entertainmentOptionError, GAME_MODE_MANIFESTS, isLoadedGameMode, normalizeGameModeOverrides } from './game-mode';
import { poolNotice } from './entertainment-options';
import { GamePhase } from './types';
import { registerGameModeRoutes } from './routes/game-mode-routes';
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
