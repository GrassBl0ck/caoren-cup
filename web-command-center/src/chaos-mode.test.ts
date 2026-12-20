import test from 'node:test';
import assert from 'node:assert/strict';
import { GAME_MODE_MANIFESTS, isLoadedGameMode, normalizeGameModeOverrides } from './game-mode';
import { GamePhase } from './types';
import { registerMatchOptionsRoutes } from './routes/match-options-routes';
test('轮盘仅在相应插件报告已加载后可选',()=>{
  assert.equal(isLoadedGameMode('chaos', ['random']),false);
  assert.equal(isLoadedGameMode('chaos', ['chaos']),true);
  assert.equal(GAME_MODE_MANIFESTS.chaos.pluginKey,'CaorenCupGamemode_Chaos');
});
test('通用比赛设置入口不能绕过轮盘插件加载状态',()=>{
  let handler: any;
  const app = { get() {}, post(_path: string, h: any) { handler = h; } };
  let writes = 0;
  const data = { gameModeId:'chaos', matchMode:'competitive' };
  const deps = { isMatchAdmin:()=>true, getPhase:()=>GamePhase.Lobby, getAvailableGameModes:()=>[],
    ensureMatchOptions:()=>data as any, applyMatchOptions:()=>{ writes++; return data as any; },
    notify() {}, broadcastState() {} };
  registerMatchOptionsRoutes(app as any, deps);
  let code = 200;
  const response = { status(n: number) { code=n; return this; }, json() {} };
  handler({ body:{ matchOptions:data } },response);
  assert.equal(code,400); assert.equal(writes,0);
});
test('轮盘开关默认独占，关闭时仍透传 0，拒绝非布尔输入', () => {
  const key = 'css_chaos_exclusive';
  assert.equal(GAME_MODE_MANIFESTS.chaos.cvars.find(c => c.name === key)?.defaultValue, '1');
  for (const value of ['0', '1', 'true', 'false']) {
    assert.deepEqual(normalizeGameModeOverrides('chaos', { [key]: value }), { [key]: value });
  }
  assert.deepEqual(normalizeGameModeOverrides('chaos', { [key]: '2' }), {});
  assert.deepEqual(normalizeGameModeOverrides('competitive', { [key]: '1' }), {});
});
test('轮盘只透传合法周期与预算，弃用旧数量',()=>{
  assert.deepEqual(normalizeGameModeOverrides('chaos',{css_chaos_budget:'10',css_chaos_interval:'2',mp_freezetime:'0'}),{css_chaos_budget:'10',css_chaos_interval:'2'});
  assert.deepEqual(normalizeGameModeOverrides('chaos',{css_chaos_budget:'1000'}),{css_chaos_budget:'1000'});
  for (const value of ['1e2','3.0','-2','2147483648']) assert.deepEqual(normalizeGameModeOverrides('chaos',{css_chaos_budget:value}),{});
  assert.equal(GAME_MODE_MANIFESTS.chaos.cvars.find(c=>c.name==='css_chaos_budget')?.defaultValue,'7');
  assert.deepEqual(normalizeGameModeOverrides('chaos',{css_chaos_budget:'0',css_chaos_count:'9',css_chaos_interval:'1.2'}),{});
});
