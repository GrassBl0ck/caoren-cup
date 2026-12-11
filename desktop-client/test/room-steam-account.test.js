'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

const html = fs.readFileSync(path.join(__dirname, '../src/room.html'), 'utf8');
const script = fs.readFileSync(path.join(__dirname, '../src/room.js'), 'utf8');

function homeWithSteam(inspectSteam) {
  const nodes = new Map(Array.from(html.matchAll(/\bid="([^"]+)"/g), ([, id]) => [id, {
    addEventListener(event, handler) { this[event] = handler; },
  }]));
  const requests = [];
  vm.runInNewContext(script, {
    window: {
      addEventListener() {},
      caorenDesktop: {
        inspectSteam,
        roomRequest(name) {
          requests.push(name);
          return new Promise(() => {}); // The website has not responded yet.
        },
        onPlayerAction() {},
        onRoomHome() {},
        onRoomGuide() {},
        onRoomArchive() {},
      },
    },
    document: { getElementById: id => nodes.get(id) ?? null },
    setInterval() {},
  });
  return {
    openAccountMenu: () => nodes.get('account-menu').toggle?.({ newState: 'open' }),
    display: () => [nodes.get('account-steam-name').textContent,
      nodes.get('account-steam-id').hidden ? null : nodes.get('account-steam-id').textContent],
    requests,
  };
}

test('the home account menu displays the local Steam identity without website login', async () => {
  const reads = [];
  const home = homeWithSteam(async (...args) => {
    reads.push(args);
    return { ok: true, personaName: '玩家昵称', steamId: '76561198000000001' };
  });

  await home.openAccountMenu();
  assert.deepEqual(reads, [[]], 'only the local identity is needed, not an avatar fetch');
  assert.deepEqual(home.display(), ['玩家昵称', '76561198000000001']);
  assert.deepEqual(home.requests, ['announcement', 'account']);
});

test('reopening the account menu shows the latest account without retaining stale data', async () => {
  let finishOldRead;
  const responses = [
    () => new Promise(resolve => { finishOldRead = resolve; }),
    async () => ({ ok: true, steamId: '76561198000000002' }),
    async () => ({ ok: false, reason: 'steam_not_signed_in' }),
  ];
  const home = homeWithSteam(() => responses.shift()());

  const outdated = home.openAccountMenu();
  await home.openAccountMenu();
  finishOldRead({ ok: true, personaName: '旧昵称', steamId: '76561198000000001' });
  await outdated;
  assert.deepEqual(home.display(), ['76561198000000002', null]);

  await home.openAccountMenu();
  assert.match(home.display()[0], /登录/);
  assert.equal(home.display()[1], null);
});
