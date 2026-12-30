import test from 'node:test';
import assert from 'node:assert/strict';
import { promises as fs } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { RecordStore } from './store';
import { Packet, settle, Match, Round, fromManifest, modes } from './model';
import { query } from './query';
import { formalMatchResult, pruneFormalArchives, readRecordDemo } from '../formal-server-lifecycle';
import { createInitialSession } from '../session-manager';
import { GamePhase } from '../types';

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
  const demo = 'caotaicup_duel_' + local.id + '_part01.dem';
  await fs.writeFile(path.join(dir, demo), 'synthetic');
  assert.deepEqual((await readRecordDemo(local.id, [a])).result.demos, [demo]);
  assert.equal(await readRecordDemo(local.id, [c]), undefined);
  assert.equal(await readRecordDemo(matchId, [a]), undefined);
});
test('all enabled mode IDs; old scoped keys cannot impersonate linked users', async (t) => {
  const s = await fixture(t);
  for (const mode of modes.filter((x) => x !== 'legacy'))
    await s.ingest({ ...packet(), mode });
  const all: any = await query(s, { keys: [a] }, { action: 'list', owner: b });
  assert.equal(all.count, modes.length - 1);
  assert.equal(all.owner, a);
  const other: any = await query(s, { keys: [a] }, { action: 'stats', player: b, mode: 'random' });
  assert.deepEqual(other.data.mates, []);
});

test('ability: role and usage survive roster import, delayed rounds and restart without personal scoring', async (t) => {
  const store = await fixture(t);
  const previous = process.env.CAOREN_RECORDS_ROOT;
  process.env.CAOREN_RECORDS_ROOT = store.root;
  t.after(() => {
    if (previous === undefined) delete process.env.CAOREN_RECORDS_ROOT;
    else process.env.CAOREN_RECORDS_ROOT = previous;
  });
  const room = createInitialSession();
  const p = packet();
  room.matchId = p.id;
  Object.assign(room.matchOptions, { gameModeId: 'ability', matchRuntimeEnabled: true,
    matchController: 'caoren', abilityModeEnabled: true });
  room.abilityAssignments = [{ playerId: 'one', team: 'A', abilityId: 'medic' },
    { playerId: 'two', team: 'B', abilityId: 'tank' }];
  for (const [i, seat] of room.abilityAssignments.entries()) {
    room.players[seat.playerId] = { playerId: seat.playerId, rosterTeam: seat.team,
      steamId: i ? b : a, name: i ? '乙' : '甲', role: 'Player', isReady: true, finalScore: 99 };
  }
  room.phase = GamePhase.AbilityDraft;
  assert.equal(formalMatchResult(room, []).rules['A 队开局职业'], undefined);
  room.phase = GamePhase.Scoreboard;
  const result = formalMatchResult(room, []);
  assert.equal(result.personalStatsEnabled, false);
  assert.equal(result.players[0].finalScore, undefined);
  const manifest = { ...result, archivedAt: Date.now(), mapName: 'de_dust2', scoreA: 1, scoreB: 0 };
  const live: Packet = { ...p, mode: 'ability', round: { ...round(1), rules: { 'A 队 · 甲': '医师 · 已释放' } } };
  live.round.players[0].detail = '医师';
  live.round.players[0].metrics = { abilityUses: 1, abilityPurchases: 1 };
  await store.ingest(live);
  await store.import(manifest);
  await store.ingest(live);
  const fresh = new RecordStore(store.root);
  const list: any = await query(fresh, { keys: [a] }, { action: 'list', mode: 'ability' });
  assert.equal(list.count, 1);
  assert.equal(list.items[0].stats.abilityUses, 1);
  assert.equal(list.items[0].stats.abilityPurchases, 1);
  assert.equal(list.items[0].stats.rating, undefined);
  const { match }: any = await query(fresh, { keys: [a] }, { action: 'detail', id: p.id });
  assert.equal(match.rounds[0].rules['A 队 · 甲'], '医师 · 已释放');
  assert.equal(match.rules['B 队开局职业'], '乙 · 坦克');
  assert.equal(match.players[0].score, undefined);
  assert.equal(match.players[0].result, 'win');
  const late = randomUUID();
  await store.import({ ...manifest, matchId: late, demos: ['game.dem'] });
  await store.ingest({ ...live, id: late, timeline: 1, rewind: 1, rules: { 赛制: '常规赛' } });
  const backfilled = await new RecordStore(store.root).get(late);
  assert.equal(backfilled.rules['A 队开局职业'], '甲 · 医师');
  assert.equal(backfilled.recording, 'ready');
  assert.equal(backfilled.players[0].stats.abilityUses, 1);
  await assert.rejects(query(fresh, { keys: [c] }, { action: 'detail', id: p.id }), /not_found/);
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

test('atlas uses the verified participant, stable keys and active builds across levels, teams and sales', async (t) => {
  const store = await fixture(t);
  const p = packet();
  const first = p.round.players[0];
  first.openingBuild = { extra_jump: [2, 0], team_card: [1, 0] };
  first.cards.push({ ...card, key: 'team_card', state: '团队', level: 1, maxLevel: 1 });
  p.round.players[1].cards = [{ ...card, key: 'other', state: '主动' }];
  await store.ingest(p);
  const upgraded = round(2);
  upgraded.players[0].cards = [{ ...card, name: '改名后', level: 3 }];
  await store.ingest({ ...p, round: upgraded, end: 2000 });
  const sold = round(3);
  sold.players[0].openingBuild = { used: [2, 0] };
  sold.players[0].cards = [
    { ...card, state: '已出售', level: 3 },
    { ...card, key: 'used', state: '已消耗', maxLevel: 2 },
  ];
  await store.ingest({ ...p, round: sold, end: 3000 });
  const q = { action: 'atlas', section: 'cards', key: card.key };
  const viewer = { keys: [a] };
  const reads = t.mock.method(store, 'get');
  const result: any = await query(store, viewer, q);
  assert.equal(result.owner, a);
  assert.deepEqual(result.progress.cards.extra_jump, { matches: 1, rounds: 2, level: 3, maxed: true });
  assert.deepEqual(result.progress.cards.team_card, { matches: 1, rounds: 1, level: 1 });
  assert.deepEqual(result.progress.cards.used, { matches: 1, rounds: 1, level: 2, maxed: true });
  assert.equal(result.progress.cards.other, undefined);
  assert.deepEqual(result.history, [{ id: p.id, end: 3000, map: p.map, rounds: [1, 2] }]);
  assert.deepEqual(result.gaps, []);
  await query(store, viewer, { action: 'atlas' });
  assert.equal(reads.mock.callCount(), 1);
  const renamed: any = await query(store, viewer, { action: 'usage', title: '新显示名', key: card.key });
  assert.equal(renamed.matches, 1);
  assert.equal(renamed.usage[0].id, p.id);
  const legacy: any = await query(store, viewer, { action: 'usage', title: card.name });
  assert.equal(legacy.usage[0].id, p.id);
  const other: any = await query(store, { keys: [a, b] }, { ...q, owner: b });
  assert.equal(other.progress.cards.other.matches, 1);
  assert.equal(other.progress.cards.team_card, undefined);
  for (const invalid of [{ owner: b }, { player: b }, { admin: true }, { peer: b }, { section: 'people' }])
    await assert.rejects(query(store, { ...viewer, admin: 'admin' }, { ...q, ...invalid }));
  await assert.rejects(query(store, { keys: [{ matchId: p.id, steamId: a }] }, q));
  const outsider: any = await query(store, { keys: [c], admin: 'admin' }, q);
  assert.deepEqual(outsider.history, []);
  assert.deepEqual(Object.keys(outsider.progress.cards), []);
});

test('atlas keeps unknown card levels distinct from full levels and missing modifier IDs from empty arrays', async (t) => {
  const store = await fixture(t);
  const p = packet();
  p.round.players[0].cards = [{ ...card, maxLevel: undefined }];
  await store.ingest(p);
  const old = { ...round(1), gameId: 'F04', title: '速度游戏', modifiers: '冰面急停' };
  await store.ingest({ ...packet(), mode: 'chaos', round: old });
  const result: any = await query(store, { keys: [a] }, { action: 'atlas' });
  assert.deepEqual(result.progress.cards.extra_jump, { matches: 1, rounds: 1, level: 2 });
  assert.deepEqual(result.progress.games.F04, { matches: 1, rounds: 1 });
  assert.deepEqual(result.gaps, ['modifiers']);
  assert.deepEqual(Object.keys(result.progress.modifiers), []);
});

test('atlas respects per-player participation, explicit modifiers, legacy gaps, rewind and eligibility changes', async (t) => {
  const store = await fixture(t);
  const p = { ...packet(), mode: 'chaos' };
  const viewer = { keys: [a] };
  const read = (key = 'H01'): Promise<any> => query(store, viewer, { action: 'atlas', section: 'modifiers', key });
  for (const number of [1, 2, 3]) {
    const r = round(number);
    r.gameId = number === 1 ? 'F02' : 'F06';
    r.modifierIds = number === 1 ? ['M04'] : ['H01', 'H01'];
    if (number === 1) r.players.shift();
    await store.ingest({ ...p, round: r, end: number * 1000 });
  }
  const result = await read();
  assert.deepEqual(result.history[0].rounds, [2, 3]);
  assert.deepEqual(result.progress.modifiers.H01, { matches: 1, rounds: 2 });
  assert.deepEqual(result.progress.games.F06, { matches: 1, rounds: 2 });
  assert.equal(result.progress.games.F02, undefined);
  assert.equal(result.progress.modifiers.M04, undefined);
  assert.deepEqual(Object.keys(result.progress.cards), []);
  for (const status of ['test', 'excluded', 'restored']) {
    await store.moderate(p.id, 'host', status, '核对资格');
    assert.equal((await read()).history.length, status === 'restored' ? 1 : 0);
  }
  await store.ingest({ ...p, timeline: 1, rewind: 1, round: { ...round(1), gameId: 'F09', modifierIds: [] } });
  assert.deepEqual((await read()).history, []);
  assert.deepEqual((await read()).gaps, []);
  const old = { ...round(1), title: '瞎子战争', modifiers: 'H01' };
  await store.ingest({ ...p, id: randomUUID(), round: old });
  const missing = await read();
  assert.deepEqual(missing.gaps.sort(), ['games', 'modifiers']);
  assert.deepEqual(Object.keys(missing.progress.games), ['F09']);
  assert.deepEqual(missing.history, []);
  for (const flags of [{ mixed: true }, { state: 'aborted' as const }, { partial: true }])
    await store.ingest({ ...p, ...flags, id: randomUUID(), round: { ...round(1), gameId: 'F16', modifierIds: ['H01'] } });
  assert.deepEqual((await read()).history, []);
  const late = { ...p, id: randomUUID() };
  for (const number of [1, 2, 3]) {
    const r = { ...round(number), gameId: 'F06', modifierIds: ['H01'] };
    if (number < 3) r.players.shift();
    await store.ingest({ ...late, round: r });
  }
  assert.deepEqual((await read()).history, []);
});

test('chaos aggregates only measured live counters: sum, peak streak, fastest first kill and missing evidence', async (t) => {
  const store = await fixture(t);
  const fixtureRows = [
    ['F02', { chaosThrows: 8, chaosGrenadeKills: 2, chaosBlindKills: 100 }],
    ['F04', { chaosSpeedShots: 17, chaosFirstKillMs: 2150 }],
    ['F06', { chaosBlindKills: 0, 'carnival.blindKills': 6 }],
    ['F08', { chaosRamImpacts: 4, chaosRamKills: 1 }],
    ['F09', { chaosStreak: 4, chaosRewinds: 3 }],
    ['F13', { chaosTraps: 2, chaosBoosts: 3, chaosTrapped: 1 }],
    ['F16', { chaosCloakMs: 3027, chaosCloakCost: 1550 }],
    ['F09', { chaosStreak: 2, chaosRewinds: 2 }],
    ['F04', { chaosSpeedShots: 11, chaosFirstKillMs: 5230 }],
    ['F09', {}],
  ] as const;
  for (let match = 0; match < 2; match++) {
    const p = { ...packet(), mode: 'chaos' };
    for (const [i, [gameId, metrics]] of fixtureRows.entries()) {
      const r = round(i + 1);
      r.players[0].metrics = metrics;
      await store.ingest({ ...p, round: { ...r, gameId, title: gameId, modifierIds: [] } });
    }
    const person = (await store.get(p.id)).players[0];
    assert.equal(person.stats.chaosStreak, 4);
    assert.equal(person.stats.chaosFirstKillMs, 2150);
    assert.equal(person.stats.chaosBlindKills, 0);
  }
  const stats: any = await query(store, { keys: [a] }, { action: 'stats', mode: 'chaos' });
  const games = new Map<string, any>(stats.data.games.map((g) => [g.name, g]));
  assert.equal(games.get('F02').chaosThrows, 16);
  assert.equal(games.get('F02').chaosBlindKills, undefined);
  assert.equal(games.get('F04').chaosFirstKillMs, 2150);
  assert.equal(games.get('F06').chaosBlindKills, 0);
  assert.equal(games.get('F08').chaosRamKills, 2);
  assert.equal(games.get('F09').chaosStreak, 4);
  assert.equal(games.get('F09').chaosRewinds, 10);
  assert.equal(games.get('F09').measuredRounds, 4);
  assert.equal(games.get('F09').rounds, 6);
  assert.equal(games.get('F13').chaosBoosts, 6);
  assert.equal(games.get('F16').chaosCloakMs, 6054);
  assert.equal(stats.data.total.chaosStreak, 4);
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

test('archive timestamp is only a fallback when match packets arrive late', async (t) => {
  for (const archiveFirst of [true, false]) {
    const store = await fixture(t);
    const p = { ...packet(), honors: ['MVP'] };
    const manifest = { matchId: p.id, archivedAt: 2000, mode: p.mode, players: [] };
    if (archiveFirst) await store.import(manifest);
    await store.ingest(p);
    if (!archiveFirst) await store.import(manifest);
    const restart = new RecordStore(store.root);
    const match = await restart.get(p.id);
    assert.equal(match.end, p.end);
    assert.deepEqual(match.honors, p.honors);
    assert.equal((await restart.list())[0].end, p.end);
  }
});

test('retrying a torn archive import restores its index without rewriting the match', async (t) => {
  const store = await fixture(t);
  const manifest = { matchId: randomUUID(), archivedAt: 2000, players: [] };
  const index = path.join(store.root, 'index-v1');
  const filename = path.join(store.root, 'matches', manifest.matchId + '.json');
  await fs.writeFile(index, 'prevent directory creation');
  await assert.rejects(store.import(manifest));
  const before = await fs.stat(filename);
  await fs.unlink(index);
  await store.import(manifest);
  assert.equal((await store.list()).length, 1);
  assert.equal((await fs.stat(filename)).mtimeMs, before.mtimeMs);
  assert.equal((await new RecordStore(store.root).list()).length, 1);
});

test('transient record file locks retry atomically, permanent locks keep the old record', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest(p);
  const rename = fs.rename;
  let attempts = 0;
  const stub = t.mock.method(fs, 'rename', async (from: string, to: string) => {
    if (to.endsWith(path.join('matches', p.id + '.json')) && ++attempts < 3)
      throw Object.assign(new Error('locked'), { code: attempts === 1 ? 'EPERM' : 'EBUSY' });
    return rename(from, to);
  });
  await store.ingest({ ...p, end: 2000 });
  assert.equal(attempts, 3);
  stub.mock.mockImplementation(async () => {
    throw Object.assign(new Error('still locked'), { code: 'EPERM' });
  });
  await assert.rejects(store.ingest({ ...p, end: 3000 }), /still locked/);
  stub.mock.restore();
  assert.equal((await store.get(p.id)).end, 2000);
  assert.deepEqual(await fs.readdir(path.join(store.root, 'matches')), [p.id + '.json']);
  await store.ingest({ ...p, end: 3000 });
  assert.equal((await store.get(p.id)).end, 3000);
});

test('collection requests for a stale profile never fall back to another profile', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest(p);
  const ref = { id: p.id, round: 1, player: b, name: '原名' };
  const viewer = { keys: [a] };
  await query(store, viewer, { ...ref, action: 'save' });
  const before = await store.bookmarks(a);
  const stale = { ...ref, owner: b, name: '另一份资料' };
  const attempts = [
    { ...stale, action: 'save', player: a },
    { ...stale, action: 'rename' },
    { ...stale, action: 'saved-build' },
    { ...stale, action: 'shelf' },
    { ...stale, action: 'remove' },
  ];
  for (const request of attempts)
    await assert.rejects(query(store, viewer, request), /not_found/, request.action);
  assert.deepEqual(await new RecordStore(store.root).bookmarks(a), before);
});

test('a rewound match still allows editing existing bookmarks but not saving live builds', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest(p);
  const ref = { id: p.id, round: 1, player: b, name: '原名' };
  const viewer = { keys: [a] };
  await query(store, viewer, { ...ref, action: 'save' });
  await store.ingest({ ...p, timeline: 1, rewind: 1, state: 'playing' });
  const fresh = new RecordStore(store.root);
  const shelf: any = await query(fresh, viewer, { action: 'shelf' });
  assert.equal(shelf.shelf[0].revised, true);
  await assert.rejects(query(fresh, viewer, { ...ref, action: 'save', player: a }), /build/);
  const renamed: any = await query(fresh, viewer, { ...ref, action: 'rename', name: '旧构筑' });
  assert.equal(renamed.shelf[0].name, '旧构筑');
  await query(fresh, viewer, { ...ref, action: 'remove' });
  assert.deepEqual(await new RecordStore(store.root).bookmarks(a), []);
  assert.equal((await fresh.get(p.id)).state, 'playing');
});

test('collection queries serialize repeated saves, edits and removals across profiles and restarts', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest(p);
  const viewer = { keys: [a, b] };
  const ref = { id: p.id, round: 1, player: b, name: '原名' };
  const send = (owner: string, action: string, name = ref.name) =>
    query(store, viewer, { ...ref, owner, action, name });
  await Promise.all([send(a, 'save'), send(b, 'save'), send(a, 'save')]);
  await assert.rejects(send(a, 'rename', '  '), /name/);
  await Promise.all([send(a, 'rename', '新名'), send(a, 'save'), send(b, 'remove'), send(b, 'remove')]);
  const fresh = new RecordStore(store.root);
  assert.deepEqual((await fresh.bookmarks(a)).map((x) => x.name), ['新名']);
  assert.deepEqual(await fresh.bookmarks(b), []);
  await assert.rejects(query(fresh, viewer, { ...ref, owner: b, action: 'saved-build' }), /not_found/);
  const saved: any = await query(fresh, viewer, { ...ref, owner: a, action: 'saved-build' });
  assert.equal(saved.match.rounds[0].players[0].id, b);
});

test('bad match data cannot be overwritten by a retry or redirect a write to another match', async (t) => {
  const store = await fixture(t);
  const p = packet();
  const other = packet();
  await store.ingest(p);
  await store.ingest(other);
  const file = path.join(store.root, 'matches', p.id + '.json');
  const original = await fs.readFile(file, 'utf8');
  const second = await store.get(other.id);
  for (const damaged of ['{', JSON.stringify(second), 'null']) {
    await fs.writeFile(file, damaged);
    await assert.rejects(store.ingest({ ...p, end: 2000 }));
    assert.equal(await fs.readFile(file, 'utf8'), damaged);
    assert.deepEqual(await store.get(other.id), second);
  }
  await fs.writeFile(file, original);
  await store.ingest({ ...p, end: 2000 });
  assert.equal((await store.get(p.id)).end, 2000);
});

test('queued duplicate settlements keep the latest awards and count each round once', async (t) => {
  const store = await fixture(t);
  const p = packet();
  const latest = { ...p, end: 2000, personal: { [a]: ['new'] }, honors: ['new'] };
  const stale = { ...p, personal: { [a]: ['old'] }, honors: ['old'] };
  await Promise.all([store.ingest(latest), store.ingest(latest), store.ingest(stale)]);
  const restart = new RecordStore(store.root);
  const match = await restart.get(p.id);
  assert.equal(match.players[0].stats.kills, 1);
  assert.deepEqual(match.honors, latest.honors);
  assert.deepEqual(match.personal, latest.personal);
  assert.equal((await restart.list()).length, 1);
});

test('rewind before the first replacement round clears the previous score and duration', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest(p);
  await store.ingest({ ...p, state: 'playing', timeline: 1, rewind: 1, round: undefined });
  const [header] = await new RecordStore(store.root).list();
  assert.equal(header.a, undefined);
  assert.equal(header.b, undefined);
  assert.equal(header.duration, undefined);
  await store.ingest({ ...p, timeline: 1, round: { ...round(1), winner: 3 } });
  assert.equal((await store.get(p.id)).b, 1);
});

test('a recovered open marker cannot disqualify a finished match after restart', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest({ ...p, finalRounds: 1 });
  // The outbox can exit after writing the terminal packet but before removing its marker.
  const marker = { ...p, state: 'aborted' as const, round: undefined, partial: true, end: p.end - 1 };
  const restart = new RecordStore(store.root);
  await restart.ingest(marker);
  await restart.ingest(marker);
  const [match] = await new RecordStore(store.root).list();
  assert.equal(match.state, 'complete');
  assert.equal(match.partial, false);
  assert.ok(match.players.every((player) => player.eligible));

  const open = packet();
  await restart.ingest({ ...open, state: 'playing' });
  await restart.ingest({ ...marker, id: open.id, end: open.end });
  assert.equal((await restart.get(open.id)).state, 'aborted');
  assert.equal((await restart.get(open.id)).partial, true);
});

test('a last round delivered in the settlement millisecond adds stats without clearing honors', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.ingest({ ...p, round: undefined, finalRounds: 1, honors: ['MVP'] });
  const late = { ...p, state: 'playing' as const, honors: [] };
  await store.ingest(late);
  await store.ingest(late);
  const match = await new RecordStore(store.root).get(p.id);
  assert.deepEqual(match.honors, ['MVP']);
  assert.equal(match.players[0].stats.kills, 1);
  assert.equal(match.partial, false);
});

test('delayed bridge timelines retain formal recording and rules across modes', async (t) => {
  const store = await fixture(t);
  for (const mode of ['undercover', 'competitive', 'ability']) {
    const p = packet();
    await store.import({
      matchId: p.id, mode, archivedAt: 2000, players: [], scoreA: 1, scoreB: 0,
      demos: ['match.dem'], rules: { warmup: '20' },
    });
    const live = { ...p, mode: mode === 'undercover' ? 'competitive' : mode, rules: { limit: '24' } };
    await store.ingest({ ...live, timeline: 1, rewind: 1 });
    await store.ingest({ ...live, timeline: 2, rewind: 1 });
    const match = await new RecordStore(store.root).get(p.id);
    assert.equal(match.mode, mode);
    assert.equal(match.recording, 'ready');
    assert.deepEqual(match.rules, { warmup: '20', limit: '24' });
  }
});

test('late demo publication does not replace confirmed scores or roster with an incomplete snapshot', async (t) => {
  const store = await fixture(t);
  const p = packet();
  const manifest = {
    matchId: p.id, mode: 'competitive', archivedAt: 2000, recording: 'processing',
    scoreA: 13, scoreB: 7, players: [{ steamId: a, team: 'A', name: '甲', finalScore: 50 }],
  };
  await store.import(manifest);
  await store.import({ matchId: p.id, archivedAt: 3000, demos: ['match.dem'], players: [] });
  const match = await new RecordStore(store.root).get(p.id);
  assert.equal(match.recording, 'ready');
  assert.deepEqual([match.a, match.b], [13, 7]);
  assert.equal(match.players[0].score, 50);
});

test('manual archive retry imports the same undercover rules and mode as automatic import', async (t) => {
  const store = await fixture(t);
  const p = { ...packet(), mode: 'competitive', rules: { limit: '24' } };
  await store.ingest(p);
  const archive = path.join(store.root, 'archive');
  const previous = process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
  process.env.CAOREN_FORMAL_ARCHIVE_ROOT = archive;
  t.after(() => {
    if (previous === undefined) delete process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
    else process.env.CAOREN_FORMAL_ARCHIVE_ROOT = previous;
  });
  await fs.mkdir(path.join(archive, p.id), { recursive: true });
  await fs.writeFile(path.join(archive, p.id, 'match.json'), JSON.stringify({
    matchId: p.id, mode: 'undercover', archivedAt: 2000, rules: { warmup: '20' },
    players: [{ steamId: a, team: 'A', name: '甲' }], scoreA: 1, scoreB: 0,
  }));
  await store.moderate(p.id, 'admin', 'retry', 'retry after recovery');
  const match = await new RecordStore(store.root).get(p.id);
  assert.equal(match.mode, 'undercover');
  assert.deepEqual(match.rules, { warmup: '20', limit: '24' });
  assert.equal(match.audit.length, 1);
});

test('a stale processing notification cannot undo a more recent demo failure', async (t) => {
  const store = await fixture(t);
  const manifest = { matchId: packet().id, archivedAt: 3000, players: [], recording: 'failed' };
  await store.import(manifest);
  await store.import({ ...manifest, archivedAt: 2000, recording: 'processing' });
  const [match] = await new RecordStore(store.root).list();
  assert.equal(match.recording, 'failed');
  assert.equal(match.demoExpiresAt, 3000 + 180 * 86400000);
});

test('a formal score alone does not prove the bridge finished writing rounds', async (t) => {
  const store = await fixture(t);
  const p = packet();
  await store.import({ matchId: p.id, mode: p.mode, archivedAt: 2000, players: [], scoreA: 2, scoreB: 0 });
  await store.ingest({ ...p, state: 'playing' });
  await store.ingest({ ...p, state: 'aborted', round: undefined, partial: true });
  const match = await store.get(p.id);
  assert.equal(match.state, 'complete');
  assert.equal(match.partial, true);
});
