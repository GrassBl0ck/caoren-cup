import test from 'node:test';
import assert from 'node:assert/strict';
import { promises as fs } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { RecordStore } from './store';
import { Packet, settle, Match, Round, fromManifest, modes } from './model';
import { query } from './query';
import { pruneFormalArchives, readRecordDemo } from '../formal-server-lifecycle';

const a = '76561198000000001',
  b = '76561198000000002',
  c = '76561198000000003';
async function fixture(t: any) {
  const dir = await fs.mkdtemp(path.join(os.tmpdir(), 'records-'));
  t.after(() => fs.rm(dir, { recursive: true, force: true }));
  return new RecordStore(dir);
}
const card = {
  key: 'extra_jump',
  name: '登云梯',
  level: 2,
  maxLevel: 3,
  state: '被动',
  quality: 'B',
  contribution: '实际使用 6 次',
};
function round(number: number): Round {
  return {
    number,
    winner: 2,
    seconds: 60,
    players: [a, b].map((id, i) => ({
      id,
      name: '同名',
      team: 2 + i,
      side: number <= 12 ? 2 + i : 3 - i,
      damage: i ? 0 : 100,
      kills: i ? 0 : 1,
      deaths: i,
      assists: 0,
      cards: [card],
      metrics: { coupons: 10, spent: 5 },
      levels: { 生命: 1 },
      slots: ['extra_jump'],
      trades: ['购买 登云梯 -5'],
    })),
    events: [
      { kind: 'kill', actor: a, target: b, enemy: true, head: true, weapon: 'ak47', at: 20 },
      { kind: 'damage', actor: a, target: b, weapon: 'ak47', value: 100, at: 0 },
    ],
  };
}
function packet(id = randomUUID()): Packet {
  return {
    id,
    schema: 1,
    start: 1,
    end: 1001,
    mode: 'random',
    map: 'de_dust2',
    timeline: 0,
    version: 'test',
    state: 'complete',
    round: round(1),
  };
}
test('24 rounds, replay and restart: no double counting, same name, logical sides, private scope', async (t) => {
  const store = await fixture(t),
    p = packet();
  for (let n = 1; n <= 24; n++) {
    const msg = {
      ...p,
      round: round(n),
      end: n * 1000,
      state: n === 24 ? ('complete' as const) : ('playing' as const),
    };
    await Promise.all([store.ingest(msg), store.ingest(msg)]);
  }
  const fresh = new RecordStore(store.root);
  const list = await fresh.list();
  assert.equal(list.length, 1);
  assert.equal(list[0].players[0].result, 'win');
  assert.equal(list[0].players[0].stats.kills, 24);
  const action = { action: 'detail', id: p.id };
  await assert.rejects(query(fresh, { keys: [c] }, action));
  await assert.rejects(query(fresh, { keys: [{ matchId: randomUUID(), steamId: a }] }, action));
  const details: any = await query(fresh, { keys: [{ matchId: p.id, steamId: a }] }, action);
  assert.equal(details.match.rounds.length, 24);
  const stats: any = await query(store, { keys: [a] }, { action: 'stats', mode: 'random' });
  assert.equal(stats.data.total.adr, 100);
  assert.equal(stats.data.cards[0].matches, 1);
  const duel: any = await query(store, { keys: [b] }, { action: 'stats', peer: a, mode: 'random' });
  assert.equal(duel.data.total.deaths, 24);
  assert.equal(duel.data.total.taken, 2400);
  await assert.rejects(query(store, { keys: [c] }, { action: 'stats', peer: a }));
  await assert.rejects(query(store, { keys: [a] }, { action: 'stats', player: b, peer: c }));
  await assert.rejects(query(store, { keys: [a] }, { action: 'moderate', id: p.id, status: 'test', reason: 'x' }));
  for (const status of ['test', 'restored', 'excluded', 'restored']) {
    await store.moderate(p.id, 'host', status, '回归');
    assert.equal((await store.get(p.id)).players[0].eligible, status === 'restored');
  }
  assert.equal((await store.get(p.id)).audit.length, 4);
});
test('rewind drops future rounds; late timeline cannot win or clear gaps', async (t) => {
  const s = await fixture(t),
    p = packet();
  await s.ingest(p);
  await s.ingest({ ...p, round: round(3), finalRounds: 3 });
  assert.ok((await s.get(p.id)).partial);
  await s.ingest({ ...p, round: round(2) });
  assert.equal((await s.get(p.id)).partial, false);
  await s.ingest({ ...p, timeline: 2, rewind: 2, round: { ...round(2), winner: 3 }, partial: true });
  await s.ingest({ ...p, round: round(3) });
  await s.ingest({ ...p, timeline: 2, round: undefined });
  const m = await s.get(p.id);
  assert.deepEqual([m.a, m.b, m.partial], [1, 1, true]);
  await assert.rejects(s.ingest({ ...p, mode: 'chaos' }));
  assert.throws(() => s.get('../other'));
});
test('50% round and time thresholds; switched teams, bots and abnormal endings', () => {
  for (const [total, n, valid] of [
    [24, 11, false],
    [24, 12, true],
    [13, 6, false],
    [13, 7, true],
  ] as const) {
    const rounds = Array.from({ length: total }, (_, i) => round(i + 1));
    rounds.slice(n).forEach((r) => r.players.pop());
    const m = settle({ ...packet(), players: [], rounds });
    assert.equal(m.players[1].eligible, valid);
    m.rounds[1].players[0].team = 3;
    assert.equal(settle(m).players[0].result, undefined);
    m.mixed = true;
    assert.ok(settle(m).players.every((x) => !x.eligible));
    m.mixed = false;
    m.state = 'aborted';
    assert.ok(settle(m).players.every((x) => !x.eligible));
  }
  const r = round(1);
  r.players[0].seconds = 29.4;
  r.players[1].seconds = 30;
  assert.deepEqual(
    settle({ ...packet(), mode: 'infection', rounds: [r], players: [] }).players.map((x) => x.eligible),
    [false, true],
  );
});
test('private collections deduplicate concurrent clicks, 30/31 chars and 100/101 items', async (t) => {
  const store = await fixture(t),
    p = packet();
  const book = { id: p.id, player: b, round: 1, name: '测'.repeat(30), at: 0 };
  await store.ingest(p);
  await Promise.all(Array.from({ length: 4 }, () => store.change(a, [a], book, 'save')));
  assert.equal((await store.bookmarks(a)).length, 1);
  assert.equal((await store.bookmarks(b)).length, 0);
  await assert.rejects(store.change(c, [c], book, 'save'));
  await assert.rejects(store.change(a, [a], { ...book, name: book.name + '多' }, 'rename'));
  for (let i = 2; i <= 101; i++) {
    const q = packet();
    await store.ingest(q);
    const op = store.change(a, [a], { ...book, id: q.id }, 'save');
    if (i === 101) await assert.rejects(op, /limit/);
    else await op;
  }
  assert.equal((await store.bookmarks(a)).length, 100);
  await store.change(a, [a], book, 'remove');
  assert.equal((await store.get(p.id)).rounds.length, 1);
});
test('old fields remain unknown, demo cleanup does not delete match or leak private fields', async (t) => {
  const store = await fixture(t),
    matchId = randomUUID(),
    dir = path.join(store.root, 'old');
  const previous = process.env.CAOREN_RECORDS_ROOT;
  process.env.CAOREN_RECORDS_ROOT = store.root;
  t.after(() => {
    if (previous) process.env.CAOREN_RECORDS_ROOT = previous;
    else delete process.env.CAOREN_RECORDS_ROOT;
  });
  const old = {
    matchId,
    archivedAt: Date.now() - 181 * 86400000,
    scoreA: 13,
    scoreB: 7,
    demos: [],
    players: [
      { steamId: a, name: '旧名', team: 'A', stats: { kills: 11, roundsPlayed: 20, rating: 1.1, secret: 10 } },
    ],
  };
  await fs.mkdir(path.join(dir, matchId), { recursive: true });
  await fs.writeFile(path.join(dir, matchId, 'match.json'), JSON.stringify(old));
  assert.equal((await store.migrate(dir)).imported, 0);
  await store.migrate(dir, false);
  await store.migrate(dir, false);
  assert.equal((await store.list()).length, 1);
  assert.equal(await pruneFormalArchives({ CAOREN_FORMAL_ARCHIVE_ROOT: dir }), 1);
  const row = (await store.get(matchId)).players[0];
  assert.equal(row.stats.rating, 1.1);
  assert.equal(row.stats.deaths, undefined);
  assert.equal(row.stats.secret, undefined);
  assert.deepEqual(fromManifest({ ...old, personalStatsEnabled: false }).players[0].stats, {});
  const local = packet(),
    now = Date.now();
  process.env.CAOREN_RECORDS_DEMO_ROOT = dir;
  t.after(() => {
    delete process.env.CAOREN_RECORDS_DEMO_ROOT;
  });
  await store.ingest({ ...local, start: now - 1000, end: now });
  const demo = 'caorencup_duel_' + local.id + '_part01.dem';
  await fs.writeFile(path.join(dir, demo), 'synthetic');
  assert.deepEqual((await readRecordDemo(local.id, [a])).result.demos, [demo]);
  assert.equal(await readRecordDemo(local.id, [c]), undefined);
  assert.equal(await readRecordDemo(matchId, [a]), undefined);
});
test('all enabled mode IDs; old scoped keys cannot impersonate linked users', async (t) => {
  const s = await fixture(t);
  for (const mode of modes.filter((x) => !['legacy', 'ability'].includes(x)))
    await s.ingest({ ...packet(), mode });
  const all: any = await query(s, { keys: [a] }, { action: 'list', owner: b });
  assert.equal(all.count, 8);
  assert.equal(all.owner, a);
  const other: any = await query(s, { keys: [a] }, { action: 'stats', player: b, mode: 'random' });
  assert.deepEqual(other.data.mates, []);
});

test('opening carnival kills do not enter headshots, weapons or head-to-head results', async (t) => {
  const s = await fixture(t);
  const p = { ...packet(), mode: 'chaos' };
  p.round.gameId = 'F01';
  const scored = p.round.events[0];
  p.round.events.unshift({ ...scored, at: 1, weapon: 'ssg08' });
  await s.ingest(p);
  const stats: any = await query(s, { keys: [a] }, { action: 'stats', mode: 'chaos' });
  assert.equal((await s.get(p.id)).rounds[0].events[0].kind, 'carnivalKill');
  assert.equal(stats.data.total.headShotKills, 1);
  assert.equal(stats.data.total.hs, 1);
  assert.deepEqual(stats.data.weapons.map((w) => w.name), ['ak47']);
  const peer: any = await query(s, { keys: [a] }, { action: 'stats', mode: 'chaos', peer: b });
  assert.equal(peer.data.total.kills, 1);
  assert.equal(peer.data.total.headShotKills, 1);
  // A non-headshot in live combat cannot inherit a headshot from the opening.
  await s.ingest({ ...p, id: randomUUID(), round: { ...p.round, events: [
    { ...scored, at: 1 }, { ...scored, head: false },
  ] } });
  const combined: any = await query(s, { keys: [a] }, { action: 'stats', mode: 'chaos' });
  assert.equal(combined.data.total.headShotKills, 1);
  assert.equal(combined.data.total.hs, 0.5);
});

test('absent random build evidence is partial, unlike an explicit empty build', async (t) => {
  const s = await fixture(t);
  const p = packet();
  for (const player of p.round.players) delete player.cards;
  await s.ingest(p);
  const m = await s.get(p.id);
  assert.equal(m.partial, true);
  assert.ok(m.players.every((row) => !row.eligible));
  const q = packet();
  for (const player of q.round.players) player.cards = [];
  await s.ingest(q);
  assert.equal((await s.get(q.id)).partial, false);
});

test('a clean replacement timeline drops recovery flags but retains gaps in surviving rounds', async (t) => {
  const s = await fixture(t);
  const p = { ...packet(), mode: 'duel' };
  await s.ingest({ ...p, state: 'playing', round: undefined });
  const abort = { ...p, state: 'aborted' as const, partial: true, round: undefined, finalRounds: 1 };
  await s.ingest(abort);
  await s.ingest({ ...p, timeline: 1, start: 2, rewind: 1, finalRounds: 1 });
  await s.ingest(abort);
  const clean = await s.get(p.id);
  assert.equal(clean.state, 'complete');
  assert.equal(clean.partial, false);
  assert.ok(clean.players.every((row) => row.eligible));
  const q = packet();
  await s.ingest({ ...q, round: { ...q.round, partial: true } });
  await s.ingest({ ...q, timeline: 1, rewind: 2, round: round(2) });
  assert.equal((await s.get(q.id)).partial, true);
  const old = packet();
  await s.ingest({ ...old, partial: true });
  await s.ingest({ ...old, timeline: 1, rewind: 2, round: round(2) });
  assert.equal((await s.get(old.id)).partial, true);
  await s.ingest({ ...old, timeline: 2, rewind: 1 });
  assert.equal((await s.get(old.id)).partial, false);
});

test('shelf and comparison read the saved build after a rewind, not a replacement or client payload', async (t) => {
  const s = await fixture(t);
  const p = packet();
  await s.ingest(p);
  const bmark = { id: p.id, round: 1, player: b, name: '保留', at: 0 };
  await query(s, { keys: [a] }, { ...bmark, action: 'save', snapshot: { version: 'forged' } });
  const next = round(1);
  next.players[1].cards[0] = { ...card, name: '重赛后的卡' };
  await s.ingest({ ...p, timeline: 1, rewind: 1, version: 'new', round: next });
  const fresh = new RecordStore(s.root);
  await fresh.change(a, [a], { ...bmark, name: '改名' }, 'rename');
  const result: any = await query(fresh, { keys: [a] }, { action: 'shelf' });
  assert.equal(result.shelf[0].name, '改名');
  assert.equal(result.shelf[0].version, 'test');
  assert.equal(result.shelf[0].revised, true);
  assert.equal(result.shelf[0].line.cards[0].name, card.name);
  assert.equal((await fresh.get(p.id)).rounds[0].players[1].cards[0].name, '重赛后的卡');
  const action = { ...bmark, action: 'saved-build' };
  const saved: any = await query(fresh, { keys: [a] }, action);
  assert.equal(saved.match.rounds[0].players[0].cards[0].name, card.name);
  await assert.rejects(query(fresh, { keys: [b] }, action));
  await assert.rejects(query(fresh, { keys: [c] }, action));
});
