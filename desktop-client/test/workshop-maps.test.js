'use strict';

const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { WorkshopMaps } = require('../src/workshop-maps');

const id = '3071818846';
async function fixture(t) {
  const root = await fs.mkdtemp(path.join(os.tmpdir(), 'caoren-workshop-'));
  t.after(() => fs.rm(root, { recursive: true, force: true }));
  const apps = path.join(root, 'steamapps');
  const dir = path.join(apps, 'workshop/content/730', id);
  const acf = path.join(apps, 'workshop/appworkshop_730.acf');
  const log = path.join(root, 'logs/workshop_log.txt');
  await fs.mkdir(dir, { recursive: true });
  await fs.mkdir(path.dirname(log));
  const requested = [];
  let clock = 1;
  const manager = new WorkshopMaps({
    inspect: async () => ({ ok: true, steamExe: path.join(root, 'steam.exe') }),
    locate: async () => ({ apps }), request: async (_, item) => { requested.push(item); },
    fetchMetadata: async () => ({ ok: false }), now: () => clock,
  });
  const state = async () => (await manager.list()).rows.find(row => row.id === id).state;
  return { manager, dir, acf, log, requested, state, advance: () => { clock += 600001; } };
}

test('only the twelve chosen items can be sent to Steam, repeated clicks coalesce', async t => {
  const f = await fixture(t);
  const rows = (await f.manager.list()).rows;
  assert.equal(rows.length, 12);
  assert.equal(new Set(rows.map(row => row.id)).size, 12);
  assert.equal(rows.reduce((size, row) => size + row.bytes, 0), 5279362763);
  assert.ok(rows.some(row => row.id === '3298173545'));
  assert.ok((await f.manager.download('3664545885')).error);
  assert.ok((await f.manager.download(id + ';other')).error);
  await Promise.all([f.manager.download(id), f.manager.download(id)]);
  assert.deepEqual(f.requested, [id]);
  assert.equal(await f.state(), 'pending');
  f.advance();
  assert.equal(await f.state(), 'retry');
});

test('only a registered current map with its VPK is ready', async t => {
  const f = await fixture(t);
  const write = (latest) => fs.writeFile(f.acf, '"AppWorkshop" { "WorkshopItemsInstalled" { "' + id +
    '" { "size" "8" "manifest" "71" } } "WorkshopItemDetails" { "' + id + '" { "latest_manifest" "' + latest + '" } } }');
  await write('71');
  assert.equal(await f.state(), 'available');
  await fs.writeFile(path.join(f.dir, id + '.vpk'), 'vpk');
  assert.equal(await f.state(), 'available');
  await fs.writeFile(path.join(f.dir, id + '.vpk'), '12345678');
  assert.equal(await f.state(), 'ready');
  await write('72');
  assert.equal(await f.state(), 'available');
});

test('new Steam failures enable retry and network guidance without mistaking old events for this attempt', async t => {
  const f = await fixture(t);
  const failure = '[AppID 730] Download item ' + id + ' result : Timeout\n';
  await fs.writeFile(f.log, failure);
  await f.manager.download(id);
  assert.equal(await f.state(), 'pending');
  await fs.appendFile(f.log, failure);
  assert.equal(await f.state(), 'retry');
  assert.match((await f.manager.list()).hint, /加速器/);
  await f.manager.download(id);
  assert.equal(await f.state(), 'pending');
});

test('sizes remain available without Steam and fresh metadata preserves 64-bit manifest IDs', async () => {
  const manager = new WorkshopMaps({
    inspect: async () => ({ ok: false }),
    fetchMetadata: async () => ({ ok: true, json: async () => ({response: {publishedfiledetails: [
      {publishedfileid: id, consumer_app_id: 730, result: 1, file_size: '50000000', hcontent_file: '17571801893463368052'},
    ]}}) }),
  });
  await manager.refreshMetadata();
  const result = await manager.list();
  assert.match(result.error, /Steam/);
  assert.equal(result.rows.find(row => row.id === id).bytes, 50000000);
  assert.equal(manager.maps.find(row => row.id === id).manifest, '17571801893463368052');
  assert.ok((await manager.download(id)).error);
});

test('official join requests only the resource item and waits for the new local manifest and both VPKs', async t => {
  const root = await fs.mkdtemp(path.join(os.tmpdir(), 'caoren-workshop-join-'));
  t.after(() => fs.rm(root, { recursive: true, force: true }));
  const item = '3810054981';
  const version = '160842662647341265';
  const apps = path.join(root, 'steamapps');
  const cache = path.join(apps, 'workshop', 'content', '730', item);
  const steam = { steamExe: path.join(root, 'steam.exe'), running: false };
  const { crc32 } = require('node:zlib');
  const volume = Buffer.from('new-vpk');
  const rows = [
    ['vxml_c', 'panorama/layout/custom_game', 'caoren_carnival', 'caoren_atlas', 'caoren_results', 'caoren_chaos_hud', 'caoren_chaos_reveal', 'caoren_binding_hud', 'caoren_player_menu'],
    ['vcss_c', 'panorama/styles/custom_game', 'caoren_carnival', 'caoren_atlas', 'caoren_results', 'caoren_chaos_hud', 'caoren_chaos_reveal', 'caoren_player_menu'],
    ['vmdl_c', 'models/caoren/chaos', 'barricade_full', 'barricade_half'],
  ];
  const tree = [];
  for (const [ext, folder, ...files] of rows) {
    tree.push(Buffer.from(ext + '\0' + folder + '\0'));
    for (const name of files) {
      const entry = Buffer.alloc(18);
      entry.writeUInt32LE(crc32(volume));
      entry.writeUInt32LE(volume.length, 12);
      entry.writeUInt16LE(0xffff, 16);
      tree.push(Buffer.from(name + '\0'), entry);
    }
    tree.push(Buffer.alloc(2));
  }
  tree.push(Buffer.alloc(1));
  const vpk = Buffer.concat([Buffer.alloc(28), ...tree]);
  vpk.writeUInt32LE(0x55aa1234);
  vpk.writeUInt32LE(2, 4);
  vpk.writeUInt32LE(vpk.length - 28, 8);
  const expectedBytes = String(vpk.length + volume.length);
  const requested = [];
  await fs.mkdir(cache, { recursive: true });
  const writeManifest = id => fs.writeFile(path.join(apps, 'workshop', 'appworkshop_730.acf'),
    `"AppWorkshop" { "WorkshopItemsInstalled" { "${item}" { "size" "${expectedBytes}" "manifest" "${id}" } } }`);
  await writeManifest('100');
  await fs.writeFile(path.join(cache, item + '_dir.vpk'), vpk);
  await fs.writeFile(path.join(cache, item + '_000.vpk'), 'old-vpk');
  let polls = 0;
  const manager = new WorkshopMaps({
    locate: async () => ({ apps }),
    request: async (exe, id) => requested.push([exe, id]),
    fetchMetadata: async (_url, options) => {
      assert.equal(options.body.get('publishedfileids[0]'), item);
      return { ok: true, json: async () => ({ response: { publishedfiledetails: [
        { publishedfileid: item, consumer_app_id: 730, result: 1, file_size: expectedBytes, hcontent_file: version },
      ] } }) };
    },
    wait: async () => {
      polls++;
      if (polls === 1) {
        await writeManifest(version);
        await fs.writeFile(path.join(cache, item + '_000.vpk'), 'partial');
        await fs.unlink(path.join(cache, item + '_dir.vpk'));
      } else if (polls === 2) {
        await fs.writeFile(path.join(cache, item + '_000.vpk'), 'new-vpk');
        await fs.writeFile(path.join(cache, item + '_dir.vpk'), vpk);
      } else assert.fail('the completed download was not recognized');
    },
  });
  assert.equal(await manager.prepareOfficialResources('example.org:27015', steam), undefined);
  assert.deepEqual(await manager.prepareOfficialResources('play.caorencup.icu:27015', { ...steam, running: true }),
    { ok: false, reason: 'workshop_close_cs2', message: '菜单资源需要更新。请退出 CS2，保持 Steam 打开，再点一次进服。' });
  assert.deepEqual(requested, []);
  assert.deepEqual(await manager.prepareOfficialResources('play.caorencup.icu:27015', steam), { ok: true });
  assert.equal(polls, 2);
  assert.deepEqual(requested, [[steam.steamExe, item]]);
  assert.deepEqual(await manager.prepareOfficialResources('play.caorencup.icu:27015', steam), { ok: true });
  assert.equal(requested.length, 1);
  const running = { ...steam, running: true, gameStartedAt: Date.now() + 5000 };
  const join = state => manager.prepareOfficialResources('play.caorencup.icu:27015', state);
  assert.equal((await join(running)).ok, true);
  assert.equal((await join({ ...running, gameStartedAt: 1 })).reason, 'workshop_close_cs2');
  await fs.writeFile(path.join(cache, item + '_000.vpk'), 'corrupt');
  assert.equal((await join(running)).reason, 'workshop_close_cs2');
  await fs.writeFile(path.join(cache, item + '_000.vpk'), volume);
  for (const required of ['caoren_carnival', 'caoren_atlas', 'caoren_results', 'caoren_chaos_hud', 'caoren_chaos_reveal', 'caoren_binding_hud', 'caoren_player_menu']) {
    const stale = Buffer.from(vpk);
    stale[stale.indexOf(required)] = 0x78;
    await fs.writeFile(path.join(cache, item + '_dir.vpk'), stale);
    assert.equal((await join(running)).reason, 'workshop_close_cs2');
  }
});

test('official join refuses to guess when Steam cannot report the latest version', async () => {
  const manager = new WorkshopMaps({
    fetchMetadata: async () => ({ ok: false }),
    request: () => assert.fail('a download for an unknown version was requested'),
  });
  const result = await manager.prepareOfficialResources('play.caorencup.icu:27015', { running: false });
  assert.equal(result.ok, false);
  assert.equal(result.reason, 'workshop_version_unavailable');
});

test('a managed client checks workshop resources on a non-default match port without affecting self-hosted sites', async () => {
  const address = 'match.example.org:39841';
  const fetchMetadata = async () => ({ ok: false });
  const managed = new WorkshopMaps({ managed: true, fetchMetadata });
  const selfHosted = new WorkshopMaps({ fetchMetadata });
  assert.equal((await managed.prepareOfficialResources(address, {})).reason, 'workshop_version_unavailable');
  assert.equal(await selfHosted.prepareOfficialResources(address, {}), undefined);
});
