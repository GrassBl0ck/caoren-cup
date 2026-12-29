'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');
const net = require('node:net');
const { createHash, randomUUID } = require('node:crypto');
const { inspectConfig, supported, visibleKeys } = require('./cs2-key-config');

const actions = new Map([
  ['inspect', ['查看战斗 HUD', '+cc_inspect', 'css_cchud_open', 'css_cchud_close']],
  ['menu', ['打开玩家菜单', 'css_ccmenu']],
  ['ultimate', ['释放职业主动技能', 'css_ult', null, null, 'ability']],
  ['buffs', ['打开随机乱斗强化菜单', 'css_randombuffs', null, null, 'random']],
  ['rb-1', ['主动强化 1', 'css_rbcast 1', null, null, 'random']],
  ['rb-2', ['主动强化 2', 'css_rbcast 2', null, null, 'random']],
  ['rb-3', ['主动强化 3', 'css_rbcast 3', null, null, 'random']],
  ['chaos-info', ['查看本轮规则', 'css_chaosinfo', null, null, 'chaos']],
  ['duel-guns', ['查看单挑可选枪械', 'css_guns', null, null, 'duel']],
  ['unbalanced-sp', ['查看技能点', 'css_sp', null, null, 'unbalanced']],
  ['vote', ['打开投票', 'css_ccvote']],
  ['back', ['菜单返回', 'css_ccmenu_back']],
  ['exit', ['关闭草台杯菜单', 'css_ccmenu_exit']],
  ['admin', ['打开管理员菜单', 'css_ccmenu_admin']],
  ['match', ['呼出比赛快捷菜单', '+cc_admin_menu', 'css_ccadmin_hold_open', 'css_ccadmin_hold_close']],
]);
const labels = new Map(Object.entries({
  '+attack': '开火', '+attack2': '辅助开火', '+jump': '跳跃', '+duck': '蹲下', '+sprint': '静步',
  '+forward': '前进', '+back': '后退', '+left': '向左移动', '+right': '向右移动',
  '+voicerecord': '语音通话', '+lookatweapon': '检视武器', '+use': '使用', '+reload': '换弹',
  '+showscores': '记分板', drop: '丢弃武器', buymenu: '购买菜单', player_ping: '标记',
  lastinv: '上次使用的武器', toggleconsole: '打开控制台', messagemode: '全体聊天', messagemode2: '队内聊天',
  invnext: '下一件装备', invprev: '上一件装备', radio: '无线电', '+radialradio': '快捷轮盘',
  '+radialradio2': '快捷轮盘 2', switchhands: '切换持枪手', '+spray_menu': '喷漆',
  teammenu: '选择队伍', show_loadout_toggle: '显示装备', cancelselect: '取消选择',
  autobuy: '自动购买', rebuy: '重新购买', jpeg: '截图', cs_quit_prompt: '退出提示', sellbackall: '退款',
}));
const important = new Set(['+attack', '+attack2', '+jump', '+duck', '+sprint', '+forward', '+back', '+left',
  '+right', '+use', '+reload', '+voicerecord', '+showscores', 'toggleconsole', 'messagemode', 'messagemode2']);
// Older profiles store action IDs (v1) or the exact commands last bound (v2).
const legacyBindings = new Map([
  ['menu', 'css_cm'], ['admin', 'css_ca'], ['vote', 'css_crcvote'],
  ['back', 'css_crcmenu_back'], ['exit', 'css_crcmenu_exit'],
  ['inspect', '+crc_inspect'], ['match', '+crc_admin_menu'],
]);
for (const [name, command] of actions.values()) labels.set(command, name);
for (const [id, command] of legacyBindings) labels.set(command, actions.get(id)[0]);

const modeFor = id => actions.get(id)[4] || null;
const needsHold = id => Boolean(actions.get(id)[2]);
const canShare = (a, b) => modeFor(a) && modeFor(b) && modeFor(a) !== modeFor(b);
const modeCommandPrefix = 'css_cckey ';
const managedCommand = ids => ids.length === 1 && !modeFor(ids[0])
  ? actions.get(ids[0])[1] : modeCommandPrefix + [...ids].sort().join(' ');
const retiredDeathmatchAction = 'deathmatch-guns';
const knownActionCommands = new Set(['css_dmguns', ...legacyBindings.values(), ...[...actions.values()].map(action => action[1])]);
const actionNames = ids => ids.map(id => actions.get(id)[0]).join('、');

function modeCommandActions(command) {
  if (typeof command !== 'string' || !command.startsWith(modeCommandPrefix)) return null;
  const rawIds = command.slice(modeCommandPrefix.length).split(' ');
  if (new Set(rawIds).size !== rawIds.length) return null;
  const ids = rawIds.filter(id => id !== retiredDeathmatchAction);
  if (ids.some(id => !actions.has(id) || !modeFor(id))) return null;
  return ids.every((id, index) => ids.slice(0, index).every(other => canShare(id, other))) ? ids : null;
}

// Previously generated direct mode commands must still be accepted for migration and restore.
const isManagedCommand = command => knownActionCommands.has(command) || !!modeCommandActions(command);
const owns = (row, value) => row?.managed.includes(value) ?? false;
const restorable = value => typeof value === 'string' && value.length <= 1024 && !/["\\\x00-\x1f\x7f]/.test(value);
function labelFor(cmd) {
  const normalized = cmd?.toLowerCase();
  const modeActions = modeCommandActions(normalized);
  return labels.get(normalized) || (modeActions ? actionNames(modeActions)
    : /^slot\d+$/.test(normalized) ? '装备栏 ' + normalized.slice(4) : cmd);
}

function keyUse(command) {
  const name = labelFor(command);
  return command && name === command ? '自定义指令：' + command : name || '未绑定';
}

const occupancy = command => important.has(command.toLowerCase()) ? 'important' : 'occupied';
const normalizeCommand = raw => raw.trim().toLowerCase().replace(/\s+/g, ' ');

// A split keycap is only a visual hint. Recognition never gives us ownership of a CS2 binding.
function describeKey(key, command, row) {
  const assigned = row?.actions.length ? actionNames(row.actions) : '';
  const known = restorable(command);
  const label = known ? keyUse(command) : '无法确认原绑定';
  if (!supported.has(key)) return { kind: 'locked', label };
  if (!known) return { kind: 'unknown', label: assigned ? label + ' · 草台杯设置：' + assigned : label };
  if (assigned) {
    const changed = command !== row.original && !owns(row, command);
    if (changed) return { kind: 'changed', label: label + ' · 与草台杯设置「' + assigned + '」不同，请重新确认' };
    if (!row.original) return { kind: 'assigned', label: assigned };
    return { kind: 'assigned', split: occupancy(row.original),
      label: '草台杯：' + assigned + ' · 原用途：' + keyUse(row.original) };
  }
  if (!command) return { kind: 'free', label };
  const normalized = normalizeCommand(command);
  const detected = isManagedCommand(normalized) && labelFor(normalized);
  if (detected && detected !== normalized) {
    return { kind: 'occupied', split: 'occupied', label: 'CS2 已绑定草台杯：' + detected };
  }
  return { kind: occupancy(command), label };
}

function activeSlot(raw) {
  const command = normalizeCommand(raw);
  const direct = /^css_rbcast ([123])$/.exec(command);
  const route = modeCommandActions(command)?.find(id => id.startsWith('rb-'));
  return direct?.[1] || route?.slice(3);
}

function activeSlots(keys) {
  const matches = [[], [], []];
  let uncertain = false;
  for (const key of supported) {
    const raw = keys.get(key);
    if (typeof raw !== 'string') { uncertain = true; continue; }
    const slot = activeSlot(raw);
    if (slot) matches[Number(slot) - 1].push(key);
    else if (/crc_rb(?:voice|inspect)|css_rbcast|\brb-[123]\b/i.test(raw)) uncertain = true;
  }
  // Null means unknown or ambiguous; an empty string means no bind on any supported key.
  return matches.map(found => {
    if (found.length === 1) return found[0];
    return found.length || uncertain ? null : '';
  });
}
const header = '// CaorenCup generated key bindings';
const cfgName = id => 'caorencup_keys_' + id + '.cfg';

async function atomicWrite(file, text) {
  const temp = file + '.' + randomUUID() + '.tmp';
  await fs.mkdir(path.dirname(file), { recursive: true });
  try {
    await fs.writeFile(temp, text, { flag: 'wx', mode: 0o600 });
    await fs.rename(temp, file);
  } finally { await fs.rm(temp, { force: true }); }
}

// Windows releases a named pipe even if a client exits during a write.
async function withProfileLock(file, work) {
  if (process.platform !== 'win32') return work();
  const name = createHash('sha256').update(path.resolve(file).toLowerCase()).digest('hex');
  const lock = net.createServer(socket => socket.destroy());
  await new Promise((resolve, reject) => {
    lock.once('error', e => reject(e.code === 'EADDRINUSE' ? Error('另一个客户端正在更新键位，请重试。') : e));
    lock.listen('\\\\.\\pipe\\caorencup-keybinds-' + name, resolve);
  });
  try { return await work(); }
  finally { await new Promise(resolve => lock.close(resolve)); }
}

class GameKeybinds {
  constructor(userData, inspect = inspectConfig) {
    this.dir = path.join(userData, 'cs2-keybinds');
    this.inspect = inspect;
    this.queue = Promise.resolve();
  }

  serial(id, fn) {
    const task = this.queue.then(() => withProfileLock(this.file(id), fn));
    this.queue = task.catch(() => {});
    return task;
  }

  file(id) {
    if (!/^\d{17}$/.test(id)) throw Error('请先登录 Steam。');
    return path.join(this.dir, id + '.json');
  }

  async load(id) {
    let raw;
    try { raw = await fs.readFile(this.file(id), 'utf8'); }
    catch (e) { if (e.code === 'ENOENT') return {}; throw e; }
    const data = JSON.parse(raw);
    if (![1, 2].includes(data.version) || !data.keys || Array.isArray(data.keys) || typeof data.keys !== 'object') throw Error('键位记录损坏。');
    const keys = {};
    const assigned = new Set();
    for (const [key, row] of Object.entries(data.keys)) {
      if (!supported.has(key) || !row || !restorable(row.original) || !Array.isArray(row.managed)) {
        throw Error('键位记录损坏。');
      }
      const isLegacy = data.version === 1;
      const stored = isLegacy ? (row.action === null ? [] : [row.action]) : row.actions;
      const selected = Array.isArray(stored) ? stored.filter(id => id !== retiredDeathmatchAction) : null;
      const managed = isLegacy
        ? row.managed.map(id => id === retiredDeathmatchAction ? 'css_dmguns' : legacyBindings.get(id) ?? actions.get(id)?.[1])
        : row.managed;
      if (selected === null || managed.some(command => !isManagedCommand(command)) ||
          selected.some(id => !actions.has(id) || assigned.has(id)) ||
          selected.some((id, index) => selected.slice(0, index).some(other => !canShare(id, other)))) {
        throw Error('键位记录损坏。');
      }
      for (const id of selected) assigned.add(id);
      keys[key] = { actions: selected, original: row.original, managed };
    }
    return keys;
  }

  save(id, keys) {
    return atomicWrite(this.file(id), JSON.stringify({ version: 2, keys }, null, 2));
  }

  async list(steam) {
    const state = await this.load(steam.steamId);
    let keys, readError;
    try { ({ keys } = await this.inspect(steam)); }
    catch (error) {
      keys = new Map();
      readError = error.code === 'EACCES' ? '没有读取 CS2 键位的权限。'
        : error.code === 'ENOENT' ? '找不到配置，请先启动一次 CS2。'
        : /^[\u3400-\u9fff]/.test(error.message) ? error.message : '无法读取 CS2 键位，请检查 Steam 是否已登录。';
    }
    const layout = Object.fromEntries([...visibleKeys].map(key => [key, describeKey(key, keys.get(key), state[key])]));
    const observed = activeSlots(keys);
    const live = steam.running && !steam.perfectWorld ? observed : null;
    const entries = [...actions].map(([id, [name]]) => {
      const saved = Object.keys(state).find(k => state[k].actions.includes(id));
      const detected = id.startsWith('rb-') ? observed[Number(id.slice(3)) - 1] : null;
      return {
        id, name, hold: needsHold(id), admin: id === 'admin' || id === 'match',
        mode: modeFor(id), key: saved || detected || null, detectedOnly: !saved && !!detected,
      };
    });
    return { steamId: steam.steamId, persona: steam.personaName, running: steam.running,
      layout, live, actions: entries, readError };
  }

  async activeSkillKeys(steam) {
    if (!steam.running || steam.perfectWorld) return null;
    try {
      const { keys } = await this.inspect(steam);
      return activeSlots(keys);
    } catch {
      return [null, null, null];
    }
  }

  async review(steam, id, key, state) {
    if (!actions.has(id) || (key !== null && !supported.has(key))) throw Error('不支持此动作或按键。');
    if (key?.startsWith('MWHEEL') && needsHold(id)) throw Error('此操作需要按住，请换一个键。');
    const oldKey = Object.keys(state).find(k => state[k].actions.includes(id));
    if (!key && !oldKey) return { unchanged: true };
    let current = '';
    let conflicts = [], shared = [];
    if (key) {
      let snapshot;
      try { snapshot = await this.inspect(steam); }
      catch { throw Error('无法确认原绑定。请确认 Steam 已登录并重新打开游戏键位。'); }
      current = snapshot.keys.get(key);
      if (typeof current !== 'string') throw Error('无法确认这个键的原绑定，请换一个键。');
      if (!restorable(current)) {
        const preview = current.replace(/[\x00-\x1f\x7f]/g, ' ').slice(0, 180);
        throw Error('上次保存为「' + preview + '」。无法可靠恢复这条自定义绑定，请换一个键。');
      }
      // An existing CS2 binding is not ours to clear or rewrite.
      if (!oldKey && !state[key] && id === 'rb-' + activeSlot(current)) return { unchanged: true };
      if (key === oldKey && (current === state[key].original || owns(state[key], current))) return { unchanged: true };
      for (const other of state[key]?.actions || []) {
        if (other === id) continue;
        (canShare(id, other) ? shared : conflicts).push(other);
      }
    }
    const stamp = createHash('sha256').update(JSON.stringify([steam.steamId, id, key, current, state])).digest('hex');
    return { stamp, current, label: labelFor(current), important: important.has(current.toLowerCase()),
      occupiedBy: actionNames(conflicts), sharedWith: actionNames(shared),
      oldKey, retained: oldKey ? actionNames(state[oldKey].actions.filter(item => item !== id)) : '',
      restore: oldKey ? state[oldKey].original : null, restoreLabel: oldKey ? labelFor(state[oldKey].original) : null };
  }

  change(steam, request, commit) {
    return this.serial(steam.steamId, async () => {
      if (!request || steam.steamId !== request.steamId) throw Error('Steam 账号已变化，请重新打开键位设置。');
      const { id, key } = request;
      const state = await this.load(steam.steamId);
      const review = await this.review(steam, id, key, state);
      if (!commit || review.unchanged) return review;
      if (request.stamp !== review.stamp) throw Error('键位或配置已变化，请重新选键并确认。');
      if (review.oldKey && review.oldKey !== key) {
        const old = state[review.oldKey];
        old.actions = old.actions.filter(action => action !== id);
        if (!old.actions.length && !old.managed.length) delete state[review.oldKey];
      }
      if (key) {
        const prev = state[key];
        const shared = (prev?.actions || []).filter(other => canShare(id, other));
        state[key] = { actions: [...shared, id], original: owns(prev, review.current) ? prev.original : review.current,
          managed: prev?.managed || [] };
      }
      await this.save(steam.steamId, state);
      return { saved: true };
    });
  }

  prepare(steam) {
    return this.serial(steam.steamId, async () => {
      const state = await this.load(steam.steamId);
      if (!Object.keys(state).length) return {};
      const { cfg, keys } = await this.inspect(steam);
      const script = [header];
      const skipped = [];
      for (const [key, row] of Object.entries(state)) {
        const actual = keys.get(key);
        if (actual === null || actual === undefined) { skipped.push(key); continue; }
        if (!row.actions.length) {
          if (owns(row, actual)) {
            script.push(row.original ? 'bind "' + key + '" "' + row.original + '"' : 'unbind "' + key + '"');
            // Keep the restore pending until a later cold start observes CS2 saved it.
          } else delete state[key];
          continue;
        }
        if (row.original !== actual && !owns(row, actual)) { skipped.push(key); continue; }
        const command = managedCommand(row.actions);
        const [, , down, up] = row.actions.length === 1 ? actions.get(row.actions[0]) : [];
        if (down) {
          script.push('alias "' + command + '" "' + down + '"', 'alias "-' + command.slice(1) + '" "' + up + '"');
        }
        script.push('bind "' + key + '" "' + command + '"');
        // Until CS2 saves the new binding, either the observed or newly issued action may be present.
        row.managed = [command, ...row.managed.filter(previous => previous !== command && previous === actual)];
      }
      let file;
      if (script.length > 1) {
        file = cfgName(steam.steamId);
        const dest = path.join(cfg, file);
        const old = await fs.readFile(dest, 'utf8').catch(e => { if (e.code !== 'ENOENT') throw e; return null; });
        if (old !== null && old.split(/\r?\n/, 1)[0] !== header) throw Error('同名配置文件已被占用。');
        await atomicWrite(dest, script.join('\r\n') + '\r\n');
      }
      await this.save(steam.steamId, state);
      const notice = skipped.length ? skipped.join('、') + ' 的原绑定已变化或无法确认，本次跳过。请重新设置。' : undefined;
      return { file, notice };
    });
  }
}

module.exports = { GameKeybinds, actions, supported };
