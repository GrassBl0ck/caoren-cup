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

test('official join requests only the resource item and waits for the new local manifest and all VPK volumes', async t => {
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
    ['vxml_c', 'panorama/layout/custom_game',
      'caoren_ability_hud', 'caoren_admin_menu', 'caoren_atlas', 'caoren_binding_hud',
      'caoren_carnival', 'caoren_chaos_hud', 'caoren_chaos_reveal', 'caoren_combat_hud',
      'caoren_first_round_guide', 'caoren_hud_effects', 'caoren_infection_hud', 'caoren_match_menu',
      'caoren_player_menu', 'caoren_results', 'caoren_vote'],
    ['vcss_c', 'panorama/styles/custom_game',
      'caoren_ability_hud', 'caoren_admin_menu', 'caoren_atlas', 'caoren_binding_hud',
      'caoren_buff_icons', 'caoren_carnival', 'caoren_chaos_hud', 'caoren_chaos_reveal',
      'caoren_combat_hud', 'caoren_compact_menus', 'caoren_first_round_guide', 'caoren_hud_effects',
      'caoren_hud_positions', 'caoren_infection_hud', 'caoren_match_menu', 'caoren_player_menu',
      'caoren_results', 'caoren_roulette_icons', 'caoren_vote'],
    ['vmdl_c', 'models/caoren/chaos', 'barricade_full', 'barricade_half'],
  ];
  const tree = [];
  const extra = Buffer.from('second');
  const embedded = Buffer.from('inline');
  for (const [ext, folder, ...files] of rows) {
    tree.push(Buffer.from(ext + '\0' + folder + '\0'));
    for (const name of files) {
      const entry = Buffer.alloc(18);
      const split = name === 'caoren_vote' && ext === 'vxml_c';
      const inline = name === 'caoren_admin_menu' && ext === 'vcss_c';
      const data = split ? extra : inline ? embedded : volume;
      const preload = split ? Buffer.from('prefix') : Buffer.alloc(0);
      entry.writeUInt32LE(crc32(Buffer.concat([preload, data])));
      entry.writeUInt16LE(preload.length, 4);
      entry.writeUInt16LE(split ? 1 : inline ? 0x7fff : 0, 6);
      entry.writeUInt32LE(data.length, 12);
      entry.writeUInt16LE(0xffff, 16);
      tree.push(Buffer.from(name + '\0'), entry, preload);
    }
    tree.push(Buffer.alloc(2));
  }
  tree.push(Buffer.alloc(1));
  const vpk = Buffer.concat([Buffer.alloc(28), ...tree, embedded]);
  vpk.writeUInt32LE(0x55aa1234);
  vpk.writeUInt32LE(2, 4);
  vpk.writeUInt32LE(vpk.length - 28 - embedded.length, 8);
  vpk.writeUInt32LE(embedded.length, 12);
  const expectedBytes = String(vpk.length + volume.length + extra.length);
  const requested = [];
  await fs.mkdir(cache, { recursive: true });
  const writeManifest = id => fs.writeFile(path.join(apps, 'workshop', 'appworkshop_730.acf'),
    `"AppWorkshop" { "WorkshopItemsInstalled" { "${item}" { "size" "${expectedBytes}" "manifest" "${id}" } } }`);
  await writeManifest('100');
  await fs.writeFile(path.join(cache, item + '_dir.vpk'), vpk);
  await fs.writeFile(path.join(cache, item + '_000.vpk'), 'old-vpk');
  const second = path.join(cache, item + '_001.vpk');
  await fs.writeFile(second, extra);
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
  for (const gameStartedAt of [1, undefined]) {
    const result = await join({ ...running, gameStartedAt });
    assert.equal(result.reason, 'workshop_close_cs2');
    assert.match(result.message, /无法确认当前游戏已加载/);
  }
  await fs.writeFile(path.join(cache, item + '_000.vpk'), 'corrupt');
  assert.equal((await join(running)).reason, 'workshop_close_cs2');
  await fs.writeFile(path.join(cache, item + '_000.vpk'), volume);
  await fs.writeFile(second, 'broken');
  assert.equal((await join(running)).reason, 'workshop_close_cs2');
  await fs.rename(second, second + '.partial');
  assert.equal((await join(running)).reason, 'workshop_close_cs2');
  await fs.rename(second + '.partial', second);
  await fs.writeFile(second, extra);
  const index = path.join(cache, item + '_dir.vpk');
  const badSection = Buffer.from(vpk);
  badSection.writeUInt32LE(0, 12);
  await fs.writeFile(index, badSection);
  assert.equal((await join(running)).reason, 'workshop_close_cs2');
  for (const [ext, folder, ...names] of rows) {
    for (const name of names) {
      const stale = Buffer.from(vpk);
      const position = stale.indexOf(name + '\0', stale.indexOf(folder));
      assert.ok(position > 0);
      stale[position] = 0x78;
      await fs.writeFile(index, stale);
      assert.equal((await join(running)).reason, 'workshop_close_cs2', name + '.' + ext);
    }
  }
  await fs.writeFile(index, vpk);
  assert.deepEqual(await join(running), { ok: true });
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

test('retry after cancellation reissues a failed Steam request instead of consuming the old failure', async t => {
  const { manager, log, requested } = await fixture(t);
  const item = '3810054981';
  const state = { steamExe: path.join(path.dirname(log), '..', 'steam.exe'), running: false };
  manager.fetchMetadata = async () => ({ ok: true, json: async () => ({ response: { publishedfiledetails: [
    { publishedfileid: item, consumer_app_id: 730, result: 1, file_size: '42', hcontent_file: '1234' },
  ] } }) });
  const join = signal => manager.prepareOfficialResources('play.caorencup.icu', state, signal);
  for (let attempt = 0; attempt < 2; attempt++) {
    const controller = new AbortController();
    manager.wait = async () => controller.abort();
    await assert.rejects(join(controller.signal), { name: 'AbortError' });
    assert.deepEqual(requested, [item]);
  }
  await fs.writeFile(log, '[AppID 730] Download item ' + item + ' result : Fail\n');
  manager.wait = async () => {
    await fs.appendFile(log, '[AppID 730] Download item ' + item + ' result : Fail\n');
  };
  assert.equal((await join()).reason, 'workshop_update_failed');
  assert.deepEqual(requested, [item, item]);
  assert.equal(manager.jobs.has(item), false);
});

test('an empty subdirectory does not hide a partial map or an invalid manifest size', async t => {
  const f = await fixture(t);
  const write = size => fs.writeFile(f.acf, '"AppWorkshop" { "WorkshopItemsInstalled" { "' + id +
    '" { "size" "' + size + '" "manifest" "71" } } }');
  const nested = path.join(f.dir, 'assets');
  await fs.mkdir(nested);
  await fs.writeFile(path.join(f.dir, id + '.vpk'), 'abc');
  await write('8');
  assert.equal(await f.state(), 'available');
  await fs.writeFile(path.join(nested, 'data'), '12345');
  assert.equal(await f.state(), 'ready');
  await write('unknown');
  assert.equal(await f.state(), 'available');
});

test('switching Steam accounts drops the former pending map even at the same install path', async t => {
  const f = await fixture(t);
  const inspect = f.manager.inspect;
  let steamId = 'A';
  f.manager.inspect = async () => ({ ...await inspect(), steamId });
  await f.manager.download(id);
  assert.equal(await f.state(), 'pending');
  steamId = 'B';
  const now = f.manager.now();
  f.manager.now = () => now + 8001;
  assert.equal(await f.state(), 'available');
  await f.manager.download(id);
  assert.deepEqual(f.requested, [id, id]);
});

test('a different menu version after cancellation requires a fresh request', async t => {
  const { manager, log, requested } = await fixture(t);
  const item = '3810054981';
  const steam = { steamExe: path.join(path.dirname(log), '..', 'steam.exe'), running: false };
  for (const version of ['1234', '1235']) {
    manager.fetchMetadata = async () => ({ ok: true, json: async () => ({ response: { publishedfiledetails: [
      { publishedfileid: item, consumer_app_id: 730, result: 1, file_size: '42', hcontent_file: version },
    ] } }) });
    const controller = new AbortController();
    manager.wait = async () => controller.abort();
    await assert.rejects(manager.prepareOfficialResources('play.caorencup.icu', steam, controller.signal),
      { name: 'AbortError' });
  }
  assert.deepEqual(requested, [item, item]);
});
