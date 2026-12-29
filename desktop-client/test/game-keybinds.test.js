'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { GameKeybinds } = require('../src/game-keybinds');
const { inspectConfig } = require('../src/cs2-key-config');
const { connectGameServer } = require('../src/game-connect');

async function fixture(t) {
  const root = await fs.mkdtemp(path.join(os.tmpdir(), 'caoren-bind-'));
  t.after(() => fs.rm(root, { recursive: true, force: true }));
  const steamRoot = path.join(root, 'steam');
  const library = path.join(root, 'custom library');
  const user = path.join(steamRoot, 'userdata/1');
  const cfg = path.join(library, 'steamapps/common/CS2/game/csgo/cfg');
  async function write(file, text) {
    await fs.mkdir(path.dirname(file), { recursive: true });
    await fs.writeFile(file, text);
  }
  await write(path.join(steamRoot, 'steamapps/libraryfolders.vdf'),
    '"libraryfolders" { "1" { "path" ' + JSON.stringify(library) + ' } }');
  await write(path.join(library, 'steamapps/appmanifest_730.acf'), '"AppState" { "appid" "730" "installdir" "CS2" }');
  await write(path.join(cfg, 'user_keys_default.vcfg'), '"config" { "bindings" { "f" "+lookatweapon" "mouse4" "+voicerecord" } }');
  const setKeys = rows => write(path.join(user, '730/local/cfg/cs2_user_keys_0_slot0.vcfg'), '"config" { "bindings" { ' + rows + ' } }');
  const options = opts => write(path.join(user, 'config/localconfig.vdf'),
    '"UserLocalConfigStore" { "Software" { "Valve" { "Steam" { "apps" { "730" { "LaunchOptions" ' + JSON.stringify(opts) + ' } } } } } }');
  await setKeys('');
  await options('');
  const service = new GameKeybinds(path.join(root, 'client'));
  const steam = { ok: true, steamExe: path.join(steamRoot, 'steam.exe'), steamId: '76561197960265729', running: false };
  const review = (id, key) => service.change(steam, { steamId: steam.steamId, id, key }, false);
  const save = (id, key, stamp) => service.change(steam, { steamId: steam.steamId, id, key, stamp }, true);
  async function select(id, key) { const result = await review(id, key); await save(id, key, result.stamp); }
  async function cold() {
    const result = await service.prepare(steam);
    return { ...result, text: result.file ? await fs.readFile(path.join(cfg, result.file), 'utf8') : '' };
  }
  return { cfg, service, steam, review, save, select, cold, options, setKeys, write };
}

test('global and mode-specific actions start unbound and Steam accounts stay separate', async t => {
  const f = await fixture(t);
  const { actions } = await f.service.list(f.steam);
  assert.ok(actions.some(action => action.id === 'menu' && !action.mode));
  assert.ok(actions.some(action => action.id === 'rb-3' && action.mode === 'random'));
  assert.equal(actions.filter(a => a.hold).length, 2);
  assert.ok(actions.every(a => a.key === null));
  assert.deepEqual(await f.service.prepare(f.steam), {});
  await f.select('menu', 'F8');
  const other = { ...f.steam, steamId: '76561197960265730' };
  assert.ok((await f.service.list(other)).actions.every(a => !a.key));
  await assert.rejects(f.service.change(other, { steamId: f.steam.steamId, id: 'menu', key: 'F8' }, true), /账号已变化/);
});

test('key map distinguishes native, shared, protected and unknown keys without overwriting anything', async t => {
  const f = await fixture(t);
  await f.setKeys('"scancode8" "+use" "mouse1" "+attack" "scancode89" "slot1" "MWHEELUP" "+jump"');
  await f.select('rb-1', 'MOUSE5');
  await f.select('ultimate', 'MOUSE5');
  const { layout } = await f.service.list(f.steam);
  assert.equal(layout.E.kind, 'important');
  assert.equal(layout.E.label, '使用');
  assert.equal(layout.MOUSE1.kind, 'locked');
  assert.equal(layout.MOUSE4.kind, 'important');
  assert.equal(layout.MOUSE5.kind, 'assigned');
  assert.equal(layout.MOUSE5.split, undefined);
  assert.match(layout.MOUSE5.label, /主动强化 1/);
  assert.match(layout.MOUSE5.label, /职业主动技能/);
  assert.equal(layout.KP_1.kind, 'occupied');
  assert.equal(layout.KP_1.split, undefined);
  assert.equal(layout.MWHEELUP.kind, 'important');
  assert.equal(layout.K.kind, 'free');
  await assert.rejects(f.review('menu', 'MOUSE1'), /不支持/);
  await f.write(path.join(f.cfg, 'autoexec.cfg'), 'exec missing.cfg');
  const unknown = await f.service.list(f.steam);
  assert.equal(unknown.layout.K.kind, 'unknown');
  assert.equal(unknown.actions.find(a => a.id === 'rb-1').key, 'MOUSE5');
  await f.write(path.join(f.cfg, 'user_keys_default.vcfg'), 'not valid');
  const unreadable = await f.service.list(f.steam);
  assert.equal(unreadable.layout.E.kind, 'unknown');
  assert.ok(unreadable.actions.some(a => a.key === 'MOUSE5'));
});

test('keypad, wheel and side buttons bind independent skills; scroll cannot stand in for holding a key', async t => {
  const f = await fixture(t);
  await f.setKeys('"scancode89" "slot1" "mwheeldown" "invnext"');
  assert.equal((await f.review('rb-2', 'KP_1')).current, 'slot1');
  await assert.rejects(f.review('inspect', 'MWHEELUP'), /按住/);
  await f.select('rb-1', 'MOUSE5');
  await f.select('rb-2', 'KP_1');
  await f.select('rb-3', 'MWHEELDOWN');
  const cfg = (await f.cold()).text;
  assert.match(cfg, /bind "MOUSE5" "css_cckey rb-1"/);
  assert.match(cfg, /bind "KP_1" "css_cckey rb-2"/);
  assert.match(cfg, /bind "MWHEELDOWN" "css_cckey rb-3"/);
});

test('HUD reports the running configuration, not a pending edit or a skipped key', async t => {
  const f = await fixture(t);
  assert.equal(await f.service.activeSkillKeys(f.steam), null);
  await f.select('rb-1', 'MOUSE5');
  await f.select('ultimate', 'MOUSE5');
  await f.select('rb-2', 'N');
  await f.select('rb-3', 'K');
  await f.setKeys('"K" "+use"');
  const { file, notice } = await f.cold();
  assert.match(notice, /K/);
  const running = { ...f.steam, running: true, gameStartedAt: Date.now() + 1000, keyFile: file };
  assert.deepEqual(await f.service.activeSkillKeys(running), ['MOUSE5', 'N', '']);
  await f.select('rb-1', 'J');
  assert.deepEqual(await f.service.activeSkillKeys(running), ['MOUSE5', 'N', '']);
  assert.deepEqual(await f.service.activeSkillKeys({ ...running, keyFile: null }), ['', '', '']);
  assert.deepEqual(await f.service.activeSkillKeys({ ...running, keyFile: 'caorencup_keys_76561197960265731.cfg' }), ['', '', '']);
  await f.setKeys('"J" "css_cckey rb-1" "MOUSE4" "css_rbcast 2" "F" "css_rbcast 2" "KP_2" "css_cckey rb-3"');
  const saved = path.join(f.steam.steamExe, '../userdata/1/730/local/cfg/cs2_user_keys_0_slot0.vcfg');
  await fs.utimes(saved, new Date(), new Date(running.gameStartedAt + 2000));
  assert.deepEqual(await f.service.activeSkillKeys(running), ['J', null, 'KP_2']);
  await f.write(path.join(f.cfg, 'autoexec.cfg'), 'exec missing.cfg');
  assert.deepEqual(await f.service.activeSkillKeys(running), [null, null, null]);
});

test('review resolves defaults, scancodes, included cfg and launch options in order', async t => {
  const f = await fixture(t);
  assert.equal((await f.review('menu', 'F')).label, '检视武器');
  await f.setKeys('"scancode9" "slot3"');
  assert.equal((await f.review('menu', 'F')).current, 'slot3');
  await f.write(path.join(f.cfg, 'autoexec.cfg'), 'exec "cup user.cfg" // personal\n');
  await f.write(path.join(f.cfg, 'cup user.cfg'), 'alias loadKeys "bind f slot4"; loadKeys\nbind "MOUSE4" "foo; bar"');
  assert.equal((await f.review('menu', 'F')).current, 'slot4');
  assert.equal((await f.review('menu', 'MOUSE4')).current, 'foo; bar');
  await f.options('-worldwide +exec final.cfg');
  await f.write(path.join(f.cfg, 'final.cfg'), 'unbind f');
  assert.equal((await f.review('menu', 'F')).current, '');
});

test('conflicts require a current confirmation; unsupported or unknown keys cannot be forced', async t => {
  const f = await fixture(t);
  const review = await f.review('vote', 'MOUSE4');
  assert.equal(review.label, '语音通话');
  await assert.rejects(f.save('vote', 'MOUSE4', ''), /重新选键/);
  await f.setKeys('"mouse4" "unusual_custom_alias"');
  await assert.rejects(f.save('vote', 'MOUSE4', review.stamp), /重新选键/);
  assert.equal((await f.review('vote', 'MOUSE4')).label, 'unusual_custom_alias');
  await f.write(path.join(f.cfg, 'autoexec.cfg'), 'exec missing.cfg');
  await assert.rejects(f.review('vote', 'MOUSE4'), /请换一个键/);
  await assert.rejects(f.save('vote', 'F8; quit', 'ignored'), /不支持/);
  await assert.rejects(f.save('quit', 'F8', 'ignored'), /不支持/);
});

test('move and clear restore the original command, including after another action takes the key', async t => {
  const f = await fixture(t);
  await f.select('inspect', 'MOUSE4');
  const first = await f.cold();
  assert.match(first.text, /alias "\+cc_inspect" "css_cchud_open"/);
  assert.match(first.text, /alias "-cc_inspect" "css_cchud_close"/);
  assert.match(first.text, /bind "MOUSE4" "\+cc_inspect"/);
  await f.setKeys('"mouse4" "+cc_inspect"');
  assert.equal((await f.review('vote', 'MOUSE4')).occupiedBy, '查看战斗 HUD');
  await f.select('vote', 'MOUSE4');
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_ccvote"/);
  await f.setKeys('"mouse4" "css_ccvote"');
  await f.select('vote', 'F8');
  const moved = await f.cold();
  assert.match(moved.text, /bind "MOUSE4" "\+voicerecord"/);
  assert.match(moved.text, /bind "F8" "css_ccvote"/);
  await f.setKeys('"mouse4" "+voicerecord" "F8" "css_ccvote"');
  await f.select('vote', null);
  assert.match((await f.cold()).text, /unbind "F8"/);
  await f.setKeys('"F8" "<unbound>"');
  assert.equal((await f.cold()).file, undefined);
});

test('old menu bindings upgrade on cold start and still restore the original key', async t => {
  for (const version of [1, 2]) {
    const f = await fixture(t);
    const keys = {
      MOUSE4: { original: '+voicerecord', action: 'inspect', actions: ['inspect'],
        managed: [version === 1 ? 'inspect' : '+crc_inspect'] },
      F8: { original: '', action: 'vote', actions: ['vote'],
        managed: [version === 1 ? 'vote' : 'css_crcvote'] },
    };
    await f.write(f.service.file(f.steam.steamId), JSON.stringify({ version, keys }));
    await f.setKeys('"mouse4" "+crc_inspect" "F8" "css_crcvote"');
    const migrated = await f.cold();
    assert.match(migrated.text, /bind "MOUSE4" "\+cc_inspect"/);
    assert.match(migrated.text, /bind "F8" "css_ccvote"/);
    assert.doesNotMatch(migrated.text, /crc/);
    await f.setKeys('"mouse4" "+cc_inspect" "F8" "css_crcvote"');
    await f.select('inspect', null);
    await f.select('vote', null);
    const restored = await f.cold();
    assert.match(restored.text, /bind "MOUSE4" "\+voicerecord"/);
    assert.match(restored.text, /unbind "F8"/);
  }
});

test('an intervening manual rebind is preserved; re-selecting it requests fresh consent', async t => {
  const f = await fixture(t);
  await f.select('match', 'F8');
  await f.setKeys('"F8" "+jump"');
  let launch = await f.cold();
  assert.equal(launch.file, undefined);
  assert.match(launch.notice, /F8/);
  assert.equal((await f.review('match', 'F8')).label, '跳跃');
  await f.select('match', 'F8');
  assert.match((await f.cold()).text, /css_ccadmin_hold_close/);
  await f.setKeys('"F8" "third_party"');
  await f.select('match', null);
  assert.equal((await f.cold()).file, undefined);
});

test('bad configuration or a foreign file cannot be overwritten', async t => {
  const f = await fixture(t);
  await f.select('admin', 'F8');
  const dest = path.join(f.cfg, 'caorencup_keys_' + f.steam.steamId + '.cfg');
  await f.write(dest, 'echo keep');
  await assert.rejects(f.cold(), /同名配置/);
  assert.equal(await fs.readFile(dest, 'utf8'), 'echo keep');
  await f.write(path.join(f.cfg, 'user_keys_default.vcfg'), '"config" {');
  await assert.rejects(f.review('menu', 'MOUSE4'), /无法确认/);
});

test('cold launch receives the generated config; a running game does not get new bindings', async t => {
  const f = await fixture(t);
  for (const [action, cmd] of [['menu','css_ccmenu'],['admin','css_ccmenu_admin'],['ultimate','css_cckey ultimate'],['menu','css_ccmenu'],['buffs','css_cckey buffs']]) {
    await f.select(action, 'F8');
    assert.ok((await f.cold()).text.includes('bind "F8" "' + cmd + '"'));
  }
  const launches = [];
  const steam = { inspect: async () => f.steam, prepareKeys: state => f.service.prepare(state),
    launchWorldwide: async (exe, file) => { launches.push(file); f.steam.running = true; }, waitForGame: async () => true };
  const shell = { openExternal: async () => {} };
  for (let i = 0; i < 2; i++) assert.deepEqual(await connectGameServer(shell, 'steam://connect/192.0.2.1', steam), { ok: true });
  assert.deepEqual(launches, ['caorencup_keys_' + f.steam.steamId + '.cfg']);
  assert.equal((await inspectConfig(f.steam)).cfg, f.cfg);
});

test('different modes share a key; a same-mode conflict replaces only that action', async t => {
  const f = await fixture(t);
  await f.select('buffs', 'MOUSE4');
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_cckey buffs"/);
  await f.setKeys('"MOUSE4" "css_cckey buffs"');
  const preview = await f.review('duel-guns', 'MOUSE4');
  assert.equal(preview.occupiedBy, '');
  assert.equal(preview.sharedWith, '打开随机乱斗强化菜单');
  await f.save('duel-guns', 'MOUSE4', preview.stamp);
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_cckey buffs duel-guns"/);
  await f.setKeys('"MOUSE4" "css_cckey buffs duel-guns"');

  const conflict = await f.review('rb-1', 'MOUSE4');
  assert.equal(conflict.label, '打开随机乱斗强化菜单、查看单挑可选枪械');
  assert.equal(conflict.occupiedBy, '打开随机乱斗强化菜单');
  assert.equal(conflict.sharedWith, '查看单挑可选枪械');
  await f.save('rb-1', 'MOUSE4', conflict.stamp);
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_cckey duel-guns rb-1"/);
  await f.setKeys('"MOUSE4" "css_cckey duel-guns rb-1"');

  await f.select('rb-1', null);
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_cckey duel-guns"/);
  await f.setKeys('"MOUSE4" "css_cckey duel-guns"');
  assert.equal((await f.review('vote', 'MOUSE4')).label, '查看单挑可选枪械');
  await f.select('duel-guns', null);
  assert.match((await f.cold()).text, /bind "MOUSE4" "\+voicerecord"/);
});

test('retired deathmatch menu restores original keys and leaves a shared mode binding intact', async t => {
  const f = await fixture(t);
  await f.write(f.service.file(f.steam.steamId), JSON.stringify({
    version: 2,
    keys: {
      MOUSE4: { actions: ['deathmatch-guns', 'buffs'], original: '+voicerecord', managed: ['css_cckey buffs deathmatch-guns'] },
      F: { actions: ['deathmatch-guns'], original: '+lookatweapon', managed: ['css_cckey deathmatch-guns'] },
    },
  }));
  await f.setKeys('"MOUSE4" "css_cckey buffs deathmatch-guns" "F" "css_cckey deathmatch-guns"');
  const result = await f.cold();
  assert.match(result.text, /bind "MOUSE4" "css_cckey buffs"/);
  assert.match(result.text, /bind "F" "\+lookatweapon"/);
  assert.doesNotMatch(result.text, /deathmatch-guns|dmguns/);
  assert.ok(!(await f.service.list(f.steam)).actions.some(x => x.id === 'deathmatch-guns'));
});

test('version one bindings keep the original native action when the old profile is migrated', async t => {
  const f = await fixture(t);
  await f.write(f.service.file(f.steam.steamId), JSON.stringify({
    version: 1,
    keys: { MOUSE4: { action: 'buffs', original: '+voicerecord', managed: ['buffs'] } },
  }));
  await f.setKeys('"MOUSE4" "css_randombuffs"');
  assert.equal((await f.service.list(f.steam)).actions.find(action => action.id === 'buffs').key, 'MOUSE4');
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_cckey buffs"/);
  await f.setKeys('"MOUSE4" "css_cckey buffs"');
  assert.match((await f.cold()).text, /bind "MOUSE4" "css_cckey buffs"/);
  await f.select('buffs', null);
  assert.match((await f.cold()).text, /bind "MOUSE4" "\+voicerecord"/);
});

test('recognize existing direct and shared CS2 bindings without claiming the original keys', async t => {
  const f = await fixture(t);
  await f.setKeys('"Z" "css_rbcast 1" "X" "css_cckey duel-guns rb-2" "K" "say hi"');
  const model = await f.service.list(f.steam);
  assert.deepEqual(model.actions.filter(a => a.id.startsWith('rb-')).map(a => a.key), ['Z', 'X', null]);
  assert.equal(model.actions.find(a => a.id === 'rb-1').detectedOnly, true);
  assert.equal(model.layout.Z.split, 'occupied');
  assert.match(model.layout.Z.label, /CS2 已绑定草台杯：主动强化 1/);
  assert.equal(model.layout.X.split, 'occupied');
  assert.match(model.layout.X.label, /单挑.*主动强化 2/);
  assert.equal(model.layout.K.split, undefined);
  assert.match(model.layout.K.label, /say hi/);
  assert.deepEqual(await f.review('rb-1', 'Z'), { unchanged: true });
  assert.deepEqual(await f.review('rb-2', 'X'), { unchanged: true });
  assert.equal((await f.review('rb-3', 'Z')).current, 'css_rbcast 1');
  assert.equal((await f.cold()).text, '');
  await f.setKeys('"Z" "css_rbcast 1" "X" "css_rbcast 1"');
  assert.equal((await f.service.list(f.steam)).actions.find(a => a.id === 'rb-1').key, null);
});

test('split keycaps retain the original operation after our bind applies and do not mask conflicts', async t => {
  const f = await fixture(t);
  await f.setKeys('"Z" "radio" "MWHEELUP" "+jump" "KP_1" "CSS_RBCAST   3" "MOUSE5" "css_cm" "F8" "css_dmguns"');
  await f.select('rb-1', 'Z');
  await f.select('rb-2', 'MWHEELUP');
  const { layout } = await f.service.list(f.steam);
  assert.equal(layout.Z.split, 'occupied');
  assert.match(layout.Z.label, /主动强化 1.*无线电/);
  assert.equal(layout.MWHEELUP.split, 'important');
  assert.match(layout.MWHEELUP.label, /主动强化 2.*跳跃/);
  assert.equal(layout.KP_1.split, 'occupied');
  assert.match(layout.KP_1.label, /主动强化 3/);
  assert.equal(layout.MOUSE5.split, 'occupied');
  assert.match(layout.MOUSE5.label, /打开玩家菜单/);
  assert.equal(layout.F8.split, undefined); // Retired command is not a current action.
  await f.cold();
  await f.setKeys('"Z" "css_cckey rb-1" "MWHEELUP" "+use"');
  const applied = (await f.service.list(f.steam)).layout;
  assert.deepEqual(applied.Z, layout.Z);
  assert.equal(applied.MWHEELUP.kind, 'changed');
  assert.equal(applied.MWHEELUP.split, undefined);
  assert.match(applied.MWHEELUP.label, /使用.*主动强化 2.*重新确认/);
});
