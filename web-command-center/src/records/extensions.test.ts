import test from 'node:test';
import assert from 'node:assert/strict';
import { promises as fs } from 'node:fs';
import { createHash, randomUUID } from 'node:crypto';
import path from 'node:path';
import os from 'node:os';
import { type Packet, checkPacket } from './model';
import { RecordStore } from './store';
import { query } from './query';
import { videos } from './video';
import { migrateRecords } from './migrate';

const owner = '76561198000000001';
const viewer = { keys: [owner] };
const stranger = '76561198000000002';
async function fixture(t: any) {
  const dir = await fs.mkdtemp(path.join(os.tmpdir(), 'history-ext-'));
  t.after(() => fs.rm(dir, { recursive: true, force: true }));
  const root = path.join(dir, 'records');
  return { dir, root, store: new RecordStore(root) };
}

function packet(): Packet {
  const end = Date.now() - 1000;
  return {
    schema: 1,
    id: randomUUID(),
    mode: 'duel',
    map: 'de_dust2',
    version: 'test',
    start: end - 90000,
    end,
    state: 'complete',
    timeline: 0,
    round: {
      number: 1,
      winner: 2,
      seconds: 90,
      players: [{ id: owner, name: '甲', team: 2, kills: 1 }],
      events: [],
    },
  };
}

test('cold lists only read summaries; repair a torn pair without rewriting matches', async (t) => {
  const { store, root } = await fixture(t);
  const p = packet();
  await store.ingest(p);
  const summary = path.join(root, 'index-v1', p.id + '.json');
  const file = path.join(root, 'matches', p.id + '.json');
  const original = await fs.readFile(file);
  assert.equal(JSON.parse(await fs.readFile(summary, 'utf8')).header.rounds, undefined);
  const fresh = new RecordStore(root);
  const get = t.mock.method(fresh, 'get');
  const list: any = await query(fresh, viewer, { action: 'list' });
  assert.equal(list.items.length, 1);
  assert.equal(get.mock.callCount(), 0);
  await fs.writeFile(summary, 'corrupt');
  const restart = new RecordStore(root);
  const repairRead = t.mock.method(restart, 'get');
  await restart.prepare();
  assert.equal(repairRead.mock.callCount(), 1);
  await restart.list();
  assert.equal(repairRead.mock.callCount(), 1);
  assert.deepEqual(await fs.readFile(file), original);
  await fs.unlink(summary);
  const old = new RecordStore(root);
  await assert.rejects(old.list(), /index_incomplete/);
  assert.deepEqual((await old.inspectIndex('dry-run')).stale, [p.id]);
  assert.equal((await old.inspectIndex('repair')).rebuilt, 1);
  assert.equal((await old.inspectIndex('verify')).valid, 1);
  await fs.writeFile(file, JSON.stringify({ ...JSON.parse(original.toString()), map: 'new_map' }));
  const replaced = new RecordStore(root);
  assert.deepEqual((await replaced.inspectIndex('verify')).stale, [p.id]);
  await replaced.prepare();
  assert.equal((await replaced.list())[0].map, 'new_map');
});

test('dry-run has no writes, apply is repeatable, verification detects changed and malformed legacy records', async (t) => {
  const { dir, root } = await fixture(t);
  const archive = path.join(dir, 'old'),
    id = randomUUID();
  const file = path.join(archive, id, 'match.json');
  await fs.mkdir(path.dirname(file), { recursive: true });
  const data = {
    matchId: id,
    archivedAt: Date.now() - 5000,
    scoreA: 2,
    scoreB: 1,
    players: [{ steamId: owner, name: '甲', team: 'A', stats: { kills: 3, roundsPlayed: 3 } }],
    demos: [],
  };
  await fs.writeFile(file, JSON.stringify(data));
  assert.equal((await migrateRecords(root, archive, 'dry-run')).missing, 1);
  await assert.rejects(fs.stat(root), { code: 'ENOENT' });
  assert.equal((await migrateRecords(root, archive, 'apply')).imported, 1);
  assert.equal((await migrateRecords(root, archive, 'apply')).imported, 0);
  assert.equal((await migrateRecords(root, archive, 'verify')).ok, true);
  await fs.writeFile(file, JSON.stringify({ ...data, scoreA: 3 }));
  assert.deepEqual((await migrateRecords(root, archive, 'verify')).conflicts, [id]);
  await fs.writeFile(file, 'not json');
  assert.deepEqual((await migrateRecords(root, archive, 'apply')).invalid, [id]);
  assert.equal((await new RecordStore(root).get(id)).a, 2);
});

test('recording status follows signed-in participant, actual demo file and expiration', async (t) => {
  const { store, dir } = await fixture(t);
  const original = process.env.CAOREN_RECORDS_DEMO_ROOT;
  process.env.CAOREN_RECORDS_DEMO_ROOT = dir;
  t.after(() => {
    if (original) process.env.CAOREN_RECORDS_DEMO_ROOT = original;
    else delete process.env.CAOREN_RECORDS_DEMO_ROOT;
  });
  const p = packet();
  await store.ingest({ ...p, state: 'playing', recording: 'recording' });
  const view = async () => ((await query(store, viewer, { action: 'list' })) as any).items[0].video;
  assert.equal((await view()).state, 'recording');
  await store.ingest({ ...p, recording: 'processing' });
  assert.equal((await view()).state, 'processing');
  const file = 'caorencup_duel_' + p.id + '_part01.dem';
  await fs.writeFile(path.join(dir, file), 'test bytes');
  assert.deepEqual(await view(), { state: 'ready', files: [file] });
  const [h] = await store.list();
  assert.deepEqual(await videos([h], [stranger]), [{ state: 'unavailable', files: [] }]);
  assert.equal((await videos([h], [owner], h.end + 180 * 86400000))[0].state, 'expired');
  await fs.unlink(path.join(dir, file));
  assert.equal((await videos([{ ...h, recording: 'none' }], [owner]))[0].state, 'none');
  assert.equal((await videos([{ ...h, recording: 'failed' }], [owner]))[0].state, 'failed');
});

test('formal late demo arrives without losing confirmed result, rules or audit history', async (t) => {
  const { store, dir } = await fixture(t);
  const old = process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
  const archive = path.join(dir, 'formal');
  process.env.CAOREN_FORMAL_ARCHIVE_ROOT = archive;
  t.after(() => {
    if (old) process.env.CAOREN_FORMAL_ARCHIVE_ROOT = old;
    else delete process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
  });
  const p = packet();
  await store.ingest({ ...p, rules: { roundLimit: '24' } });
  const manifest = {
    matchId: p.id,
    mode: 'duel',
    mapName: p.map,
    archivedAt: Date.now(),
    scoreA: 1,
    scoreB: 0,
    players: [{ name: '甲', steamId: owner, team: 'A' }],
    demos: [],
    recording: 'processing',
    rules: { warmup: '20' },
  };
  const inspect = async () => (await query(store, viewer, { action: 'detail', id: p.id })) as any;
  await store.import(manifest);
  await store.moderate(p.id, 'admin', 'excluded', 'test');
  assert.equal((await inspect()).video.state, 'processing');
  const demo = 'test_' + p.id + '_part01.dem';
  const location = path.join(archive, p.id);
  await fs.mkdir(location, { recursive: true });
  const complete = { ...manifest, demos: [demo] };
  await fs.writeFile(path.join(location, 'match.json'), JSON.stringify(complete));
  await store.import(complete);
  assert.equal((await inspect()).video.state, 'failed');
  await fs.writeFile(path.join(location, demo), 'demo bytes');
  const result = await inspect();
  assert.deepEqual(result.video, { state: 'ready', files: [demo] });
  assert.deepEqual(result.match.rules, { roundLimit: '24', warmup: '20' });
  assert.equal(result.match.admin, 'excluded');
  assert.equal(result.match.rounds.length, 1);
  assert.equal((await store.get(p.id)).audit.length, 1);
});

test('time and attribution use actual infection segments and exclude disconnected intervals', async (t) => {
  const { store } = await fixture(t);
  const p = packet();
  p.mode = 'infection';
  const player = p.round.players[0];
  player.side = 3;
  player.team = 3;
  player.segments = [
    { side: 3, from: 0, to: 20, kills: 1, deaths: 1, damage: 80, revives: 0, infections: 0, effectiveKills: 1 },
    { side: 2, from: 20, to: 38, kills: 1, deaths: 0, damage: 25, revives: 1, infections: 1, effectiveKills: 0 },
    { side: 2, from: 61, to: 68, kills: 0, deaths: 0, damage: 10, revives: 0, infections: 0, effectiveKills: 0 },
  ];
  await store.ingest(p);
  const result: any = await query(store, viewer, { action: 'stats', mode: 'infection' });
  assert.equal(result.data.total.guardSeconds, 20);
  assert.equal(result.data.total.infectedSeconds, 25);
  assert.equal(result.data.total.seconds, 45);
  assert.equal(result.data.total.matches, 1);
  assert.equal(result.data.sides[0].reduced, 0.5);
  assert.equal(result.data.sides[1].damage, 35);
  player.segments[1].from = 19;
  assert.ok(!checkPacket(p));
});

test('rules, actual point movements and qualification transitions survive restart; audit is admin only', async (t) => {
  const { store, root } = await fixture(t);
  const p = packet();
  p.mode = 'unbalanced';
  p.rules = { 热身秒数: '20' };
  p.round.rules = { 开局上限: '12' };
  p.round.ruleVersion = 'rule-test';
  p.round.events = [
    {
      kind: '购点',
      actor: owner,
      side: 2,
      value: 1200,
      at: 3,
      balanceBefore: 2,
      balanceAfter: 3,
      moneyBefore: 1500,
      moneyAfter: 300,
    },
    {
      kind: '随机消耗',
      actor: owner,
      side: 2,
      value: 0,
      at: 6,
      balanceBefore: 3,
      balanceAfter: 3,
      pauseRequested: true,
    },
    { kind: 'adjustment', at: 7, description: '调整技能点后：T 1，CT 2' },
  ];
  await store.ingest(p);
  await store.moderate(p.id, 'host', 'test', '演练');
  await store.moderate(p.id, 'host', 'restored', '正常');
  const fresh = new RecordStore(root);
  const mine: any = await query(fresh, viewer, { action: 'detail', id: p.id });
  assert.equal(mine.audit, undefined);
  assert.equal(mine.match.rounds[0].ruleVersion, 'rule-test');
  assert.deepEqual(mine.match.rounds[0].rules, p.round.rules);
  assert.equal(mine.match.rounds[0].events[2].description, p.round.events[2].description);
  assert.deepEqual(mine.match.rules, p.rules);
  assert.deepEqual(mine.match.rounds[0].events[0], p.round.events[0]);
  const admin: any = await query(fresh, { keys: [], admin: 'host' }, { action: 'detail', id: p.id });
  assert.deepEqual(
    admin.audit.map((x) => [x.before, x.after]),
    [
      ['default', 'test'],
      ['test', 'restored'],
    ],
  );
  const stats: any = await query(fresh, viewer, { action: 'stats', mode: 'unbalanced' });
  assert.equal(stats.data.total.points, 0);
  assert.equal(stats.data.total.cost, 1200);
});

test('explicit index repair checks the summary against the match and retains other rows', async (t) => {
  const { store, root } = await fixture(t);
  const p = packet();
  await store.ingest(p);
  await store.ingest({ ...p, id: randomUUID() });
  const file = path.join(root, 'index-v1', p.id + '.json');
  const old = JSON.parse(await fs.readFile(file, 'utf8'));
  old.header.map = 'outdated';
  old.digest = createHash('sha256').update(JSON.stringify(old.header)).digest('hex');
  await fs.writeFile(file, JSON.stringify(old));
  assert.deepEqual((await store.inspectIndex('dry-run')).stale, [p.id]);
  assert.equal((await store.inspectIndex('repair')).rebuilt, 1);
  assert.equal((await store.inspectIndex('verify')).valid, 2);
  assert.equal((await store.list()).length, 2);
});
