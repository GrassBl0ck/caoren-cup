'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

const code = fs.readFileSync(path.resolve(__dirname, '../src/room.js'), 'utf8');

test('an unconfirmed quick join offers manual connection and checks admission before copying', async () => {
  const nodes = new Map();
  const get = id => {
    if (!nodes.has(id)) nodes.set(id, { addEventListener() {}, dataset: {}, textContent: '' });
    return nodes.get(id);
  };
  let timer, reserved = false;
  const copied = [];
  const desktop = {
    onPlayerAction() {}, onRoomHome() {}, onRoomGuide() {}, onRoomArchive() {},
    roomRequest: async () => ({ status: 401, body: { success: false } }),
    connectCasualGame: async () => ({ ok: true }),
    casualTarget: async () => reserved ? { ok: false, reason: 'casual_unavailable' }
      : { ok: true, url: 'steam://connect/192.0.2.1:39841' },
    copyCasualCommand: async () => {
      const target = await desktop.casualTarget();
      if (target.ok) copied.push(target.url);
      return target;
    },
  };
  const context = vm.createContext({
    window: { caorenDesktop: desktop, addEventListener() {} },
    document: { getElementById: get }, setInterval() {},
    setTimeout(fn, delay) { timer = { fn, delay }; return timer; },
    clearTimeout(handle) { if (handle === timer) timer = undefined; },
  });
  vm.runInContext(code, context);
  vm.runInContext('render = () => {}', context);
  await get('quick-play').onclick();
  assert.equal(get('quick-copy').hidden, false);
  assert.equal(timer.delay, 25_000);
  await timer.fn();
  assert.match(get('entry-message').textContent, /自动连接可能失败/);
  await get('quick-copy').onclick();
  assert.match(get('entry-message').textContent, /已复制/);
  assert.equal(timer, undefined);
  assert.deepEqual(copied, ['steam://connect/192.0.2.1:39841']);
  reserved = true;
  await get('quick-copy').onclick();
  assert.equal(copied.length, 1);
  assert.equal(get('quick-copy').hidden, true);
  assert.match(get('entry-message').textContent, /暂未开放/);
});

async function joinedRoom({ modern, joined = true }) {
  const requests = [];
  const steamId = '76561198000000001';
  const nodes = new Map();
  const get = id => {
    if (!nodes.has(id)) nodes.set(id, { addEventListener() {}, dataset: {}, textContent: '' });
    return nodes.get(id);
  };
  const desktop = {
    onPlayerAction() {}, onRoomHome() {}, onRoomGuide() {}, onRoomArchive() {},
    async roomRequest(route) {
      requests.push(route);
      if (route === 'room') return { status: 200, body: {
        success: true, identityId: 'acct', state: { matchId: 'm1' },
        playerId: modern && !joined ? undefined : 'seat',
        ...(modern && { boundSteamIds: [steamId] }),
      } };
      if (route === 'server') return { body: { success: true } };
      if (route === 'bindings') return { body: { success: true, steamIds: [steamId] } };
      if (route === 'membership') return { body: { success: true, joined } };
      return { status: 401, body: { success: false } };
    },
  };
  const context = vm.createContext({
    window: { caorenDesktop: desktop, addEventListener() {} },
    document: { getElementById: get }, setInterval() {},
  });
  vm.runInContext(code, context);
  vm.runInContext('render = () => {}; feedback = () => {}; syncSteamAvatar = () => {};', context);
  await new Promise(resolve => setImmediate(resolve));
  vm.runInContext('inRoom = true; account = { identityId: "acct" };', context);
  requests.length = 0;
  await vm.runInContext('refresh()', context);
  return { context, desktop, requests, playerId: vm.runInContext('room.playerId', context), boundSteamId: vm.runInContext('bindings.steamIds[0]', context) };
}

test('a new server polls only room and server while using server-verified seat and bindings', async () => {
  const active = await joinedRoom({ modern: true });
  assert.deepEqual(active.requests, ['room', 'server']);
  assert.equal(active.playerId, 'seat');
  assert.equal(active.boundSteamId, '76561198000000001');
  assert.equal((await joinedRoom({ modern: true, joined: false })).playerId, undefined);
});

test('an old connection response cannot clear a new join in the same match', async () => {
  const { context, desktop } = await joinedRoom({ modern: true });
  let cancellations = 0;
  desktop.cancelGameConnection = () => cancellations++;
  context.clearTimeout = clearTimeout;
  vm.runInContext('selectView = () => {};', context);
  const attempts = [];
  desktop.connectGameServer = () => new Promise(resolve => attempts.push(resolve));
  const start = () => vm.runInContext('server.connectUrl = "steam://connect/192.0.2.1:27015"; connect()', context);
  const old = start();
  vm.runInContext('leaveRoomView(false); inRoom = true;', context);
  assert.equal(cancellations, 1);
  await vm.runInContext('refresh()', context);
  const current = start();
  attempts[0]({ ok: false, reason: 'game_connect_cancelled' });
  await old;
  assert.equal(vm.runInContext('pendingJoin', context), true);
  attempts[1]({ ok: false, reason: 'cs2_start_timeout' });
  await current;
  assert.equal(vm.runInContext('pendingJoin', context), false);
});

test('an older server keeps the extra verification and clears a stale seat', async () => {
  const old = await joinedRoom({ modern: false, joined: false });
  assert.deepEqual(old.requests, ['room', 'server', 'bindings', 'membership']);
  assert.equal(old.playerId, undefined);
  assert.equal(old.boundSteamId, '76561198000000001');
});

test('match join identifies menu checks, shows the Steam remedy and allows retry', async () => {
  const { context, desktop } = await joinedRoom({ modern: true });
  context.messages = [];
  vm.runInContext('feedback = text => messages.push(text); server.connectUrl = "steam://connect/192.0.2.1:27015";', context);
  desktop.connectGameServer = async () => ({ ok: false, reason: 'workshop_update_failed', message: '请检查 Steam 下载队列。' });
  await vm.runInContext('connect()', context);
  assert.match(context.messages[0], /菜单资源/);
  assert.equal(context.messages[1], '请检查 Steam 下载队列。');
  assert.equal(vm.runInContext('pendingJoin', context), false);
  desktop.connectGameServer = async () => ({ ok: false, reason: 'workshop_close_cs2', message: '请退出 CS2。' });
  await vm.runInContext('connect()', context);
  assert.equal(context.messages.at(-1), '请退出 CS2。');
});

test('room actions cannot open or reuse a confirmation across room changes', async () => {
  const { context, desktop } = await joinedRoom({ modern: true });
  const get = context.document.getElementById;
  const dialog = get('force-dialog');
  dialog.showModal = () => { dialog.open = true; };
  dialog.close = () => { dialog.open = false; };
  get('force-players').replaceChildren = () => {};
  vm.runInContext('steam = { ok: true };', context);
  const read = desktop.roomRequest;
  const actions = [];
  let sessionId = 'A';
  desktop.roomRequest = async (route, payload) => {
    if (route === 'action') {
      actions.push(payload.action);
      return { body: { success: true, token: 'preview', players: [] } };
    }
    const reply = await read(route);
    if (route === 'room') Object.assign(reply.body.state, { sessionId, phase: 'Lobby' });
    return reply;
  };
  const refresh = () => vm.runInContext('refresh()', context);
  await refresh();
  sessionId = 'B'; // The post-action refresh sees a new room with the same match ID.
  await get('force').onclick();
  assert.ok(!dialog.open);
  await get('force').onclick();
  assert.equal(dialog.open, true);
  sessionId = 'C';
  await refresh();
  assert.equal(dialog.open, false);
  await get('force-confirm').onclick();
  assert.deepEqual(actions, ['force-ready-preview', 'force-ready-preview']);
});

test('late join must not request an admin seat in a different match', async () => {
  const { context, desktop } = await joinedRoom({ modern: true });
  vm.runInContext('steam = { ok: true };', context);
  const read = desktop.roomRequest;
  const roles = [];
  desktop.roomRequest = async (route, payload) => {
    if (route === 'join') {
      roles.push(payload.as);
      return { body: { success: payload.as === 'player' } };
    }
    const reply = await read(route);
    if (route === 'room') {
      reply.body.state.matchId = 'm2';
      reply.body.canHost = true;
    }
    return reply;
  };
  await context.document.getElementById('join-player').onclick();
  assert.deepEqual(roles, ['player']);
});

test('home retries failed account reads without replacing newer entry feedback', async () => {
  const nodes = new Map();
  const get = id => {
    if (!nodes.has(id)) nodes.set(id, { addEventListener() {}, textContent: '' });
    return nodes.get(id);
  };
  let reads = 0;
  const desktop = {
    onPlayerAction() {}, onRoomHome() {}, onRoomGuide() {}, onRoomArchive() {},
    async roomRequest(route) {
      if (route !== 'account') return {};
      reads++;
      if (reads === 1) throw new Error('offline');
      return { status: reads === 2 ? 503 : 401, body: { success: false } };
    },
  };
  const timers = new Map();
  const context = vm.createContext({
    window: { caorenDesktop: desktop, addEventListener() {} },
    document: { getElementById: get }, setInterval(fn, delay) { timers.set(delay, fn); },
  });
  vm.runInContext(code, context);
  vm.runInContext('render = feedback = () => {};', context);
  const settle = () => new Promise(resolve => setImmediate(resolve));
  await settle();
  const message = get('entry-message');
  assert.match(message.textContent, /重试/);
  for (let i = 0; i < 3; i++) {
    if (i === 1) message.textContent = '正在连接';
    timers.get(10_000)();
    await settle();
  }
  assert.equal(reads, 3);
  assert.equal(message.textContent, '正在连接');
});

test('auto-join survives cancel or failed leave, not a successful leave or seat change', async () => {
  const { context, desktop } = await joinedRoom({ modern: true });
  const get = context.document.getElementById;
  const read = desktop.roomRequest;
  let accepted = false;
  let seat = 'seat';
  desktop.openRoomPage = () => {};
  desktop.roomRequest = async route => {
    if (route === 'leave') return { body: { success: accepted } };
    const reply = await read(route);
    if (route === 'room') {
      reply.body.state.phase = 'Lobby';
      reply.body.playerId = seat;
    }
    return reply;
  };
  const dialog = get('leave-dialog');
  dialog.showModal = () => { dialog.open = true; };
  dialog.close = () => { dialog.open = false; };
  get('connect').hidden = true;
  const refresh = () => vm.runInContext('refresh()', context);
  const reserve = () => get('auto-join').onchange({ target: { checked: true } });
  const reserved = () => vm.runInContext('autoJoinMatch', context);
  await refresh();
  reserve();
  get('leave-player').onclick();
  get('leave-cancel').onclick();
  assert.equal(reserved(), 'm1');
  get('leave-player').onclick();
  await get('leave-confirm').onclick();
  assert.equal(reserved(), 'm1');
  accepted = true;
  get('leave-player').onclick();
  await get('leave-confirm').onclick();
  assert.equal(reserved(), undefined, 'clear even when the next snapshot still shows the old seat');
  reserve();
  seat = 'another-seat';
  await refresh();
  assert.equal(reserved(), undefined);
  reserve();
  seat = undefined;
  await refresh();
  assert.equal(reserved(), undefined);
});

test('home profile save reports sync delays outside the hidden room floor', async () => {
  const { context, desktop } = await joinedRoom({ modern: true });
  const get = context.document.getElementById;
  vm.runInContext('inRoom = false; room = undefined; refresh = async () => {};', context);
  const dialog = get('profile-dialog');
  dialog.open = true;
  dialog.close = () => { dialog.open = false; };
  desktop.roomRequest = async () => ({ body: { success: false, error: 'nickname_in_use' } });
  await get('profile-save').onclick();
  assert.equal(dialog.open, true);
  assert.match(get('profile-message').textContent, /同名/);
  desktop.roomRequest = async () => ({ body: { success: true, gameProfileSync: { avatarSyncPending: true } } });
  await get('profile-save').onclick();
  assert.equal(dialog.open, false);
  assert.match(get('entry-message').textContent, /资料已保存。服内头像暂未同步/);
});
