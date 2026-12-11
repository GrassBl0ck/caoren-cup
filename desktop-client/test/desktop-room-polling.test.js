'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

const code = fs.readFileSync(path.resolve(__dirname, '../src/room.js'), 'utf8');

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
  return { requests, playerId: vm.runInContext('room.playerId', context), boundSteamId: vm.runInContext('bindings.steamIds[0]', context) };
}

test('a new server polls only room and server while using server-verified seat and bindings', async () => {
  const active = await joinedRoom({ modern: true });
  assert.deepEqual(active.requests, ['room', 'server']);
  assert.equal(active.playerId, 'seat');
  assert.equal(active.boundSteamId, '76561198000000001');
  assert.equal((await joinedRoom({ modern: true, joined: false })).playerId, undefined);
});

test('an older server keeps the extra verification and clears a stale seat', async () => {
  const old = await joinedRoom({ modern: false, joined: false });
  assert.deepEqual(old.requests, ['room', 'server', 'bindings', 'membership']);
  assert.equal(old.playerId, undefined);
  assert.equal(old.boundSteamId, '76561198000000001');
});
