'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const test = require('node:test');
const { steamProfile } = require('../src/steam-avatar');

test('Steam avatar uses a local JPEG when PNG is missing and never borrows a previous account’s photo', async t => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'cup-avatar-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  const cache = path.join(root, 'config', 'avatarcache');
  fs.mkdirSync(cache, { recursive: true });
  const steamId = '76561198000000001';
  const exe = path.join(root, 'steam.exe');
  const image = Buffer.from('ffd8ffdbff', 'hex');
  const file = path.join(cache, steamId + '.jpg');
  fs.writeFileSync(file, image);
  t.mock.method(globalThis, 'fetch', async () => new Response(null, { status: 503 }));
  let time = 0;
  t.mock.method(Date, 'now', () => time);
  const loaded = await steamProfile(exe, steamId);
  assert.equal(loaded.avatarSrc, 'data:image/jpeg;base64,' + image.toString('base64'));
  assert.equal(fetch.mock.callCount(), 0);
  fs.unlinkSync(file);
  time += 700000;
  assert.deepEqual(await steamProfile(exe, steamId), loaded);
  assert.equal(fetch.mock.callCount(), 1);
  assert.deepEqual(await steamProfile(exe, '76561198000000002'), {});
});
