import { type Metrics, sum, rating, chaosMetrics } from './model';
import { type RecordStore } from './store';

function table() {
  const rows = new Map<string, Metrics>();
  return {
    add(key: string, values: Metrics) {
      if (!key) return;
      if (!rows.has(key)) rows.set(key, {});
      sum(rows.get(key), values);
    },
    rows: () => Array.from(rows, ([name, values]) => ({ name, ...values })),
  };
}
export async function summary(
  store: RecordStore,
  headers: Awaited<ReturnType<RecordStore['list']>>,
  id: string,
  peer?: string,
) {
  const total: Metrics = { matches: 0, wins: 0, losses: 0, draws: 0 };
  const best: Record<string, { value: number; id: string; map: string; date: number }> = {};
  const cards = table(),
    weapons = table(),
    games = table(),
    maps = table(),
    sides = table(),
    mates = table(),
    roles = table();
  const combos = new Map<string, ReturnType<typeof table>>();
  let run = 0,
    streak = 0,
    first = 0,
    last = 0;
  const ratingInputs: Metrics = {};
  for (const h of [...headers].reverse()) {
    const p = h.players.find((x) => x.id === id);
    const friend = peer && h.players.find((x) => x.id === peer);
    if (!p?.eligible || (peer && !friend?.eligible)) continue;
    const m = await store.get(h.id);
    if (!m) continue;
    first ||= m.end;
    last = m.end;
    const record = (key: string, value: number) => {
      if (Number.isFinite(value) && value > 0 && (!best[key] || value > best[key].value))
        best[key] = { value, id: h.id, map: h.map, date: h.end };
    };
    const won = +(p.result === 'win'),
      lost = +(p.result === 'loss'),
      draw = +(p.result === 'draw');
    const same = friend && p.team === friend.team;
    if (friend) {
      const stable = !p.switched && !friend.switched;
      sum(total, { matches: 1, seconds: Math.min(p.stats.seconds, friend.stats.seconds) });
      if (stable && same) {
        streak = won ? streak + 1 : 0;
        total.togetherRun = Math.max(total.togetherRun || 0, streak);
        sum(total, { together: 1, sharedWins: won, sharedRated: +!!p.result });
      } else if (stable) sum(total, { against: 1, wins: won, losses: lost, draws: draw });
      for (const r of m.rounds)
        for (const e of r.events) {
          if (e.kind === 'kill' && e.enemy) {
            if (e.actor === id && e.target === peer) sum(total, { kills: 1, headShotKills: +!!e.head });
            if (e.actor === peer && e.target === id) sum(total, { deaths: 1, headsTaken: +!!e.head });
            if (e.assist === id && e.actor === peer) sum(total, { assists: 1 });
            if (e.assist === peer && e.actor === id) sum(total, { received: 1 });
          }
          if (e.kind === 'damage' && e.actor === id && e.target === peer) sum(total, { damage: e.value });
          if (e.kind === 'damage' && e.actor === peer && e.target === id) sum(total, { taken: e.value });
        }
      continue;
    }
    sum(total, p.stats);
    if (p.stats.rating != null && p.stats.kastRounds != null) sum(ratingInputs, p.stats);
    sum(total, {
      matches: 1,
      wins: won,
      losses: lost,
      draws: draw,
      seconds: p.stats.seconds == null ? m.duration : 0,
    });
    if (p.result) run = won ? run + 1 : 0;
    for (const key of ['kills', 'assists', 'damage', 'healTeam', 'coupons', 'stars', 'rating', 'survivalSeconds'])
      record(key, p.stats[key]);
    if (run) record('streak', run);
    if (p.role)
      roles.add(p.role, {
        matches: 1,
        tasks: m.players.find((player) => player.id === id)?.tasks?.length,
        done: p.tasksDone,
        votes: p.votes,
        correct: p.correct,
      });
    for (const other of h.players)
      if (other.id !== id && other.eligible)
        mates.add(other.id, { matches: 1, together: +(other.team === p.team), against: +(other.team !== p.team) });
    maps.add(h.map, { matches: 1, wins: won, rated: +!!p.result, kills: p.stats.kills, deaths: p.stats.deaths });
    const used = new Map<string, string>();
    const full = new Set<string>(),
      sold = new Set<string>();
    let roundRun = 0;
    const rounds = m.rounds.filter((r) => r.players.some((l) => l.id === id));
    for (const r of rounds) {
      const l = r.players.find((x) => x.id === id);
      const victory = +(l.team === r.winner);
      roundRun = victory ? roundRun + 1 : 0;
      record('roundKills', l.kills);
      record('roundRun', roundRun);
      const score = {
        rounds: 1,
        wins: victory,
        kills: l.kills,
        deaths: l.deaths,
        damage: l.damage,
        stars: +(r.star === id),
      };
      if (m.mode === 'chaos' && (r.title || r.gameId)) {
        const specific = chaosMetrics(r.gameId, l.metrics);
        games.add(r.title || r.gameId, {
          ...score,
          ...specific,
          measuredRounds: +!!Object.keys(specific).length,
        });
      }
      if (m.mode === 'infection') {
        for (const s of l.segments || []) {
          sides.add(s.side === 3 ? '守卫' : '感染者', {
            seconds: Math.round((s.to - s.from) * 1000) / 1000,
            kills: s.kills,
            deaths: s.deaths,
            damage: s.damage,
            infections: s.infections,
            revives: s.revives,
            reduced: s.effectiveKills * 0.5,
          });
        }
      } else if (l.side) sides.add(l.side === 2 ? 'T' : 'CT', score);
      if (m.mode === 'unbalanced') {
        const size = r.players.filter((x) => x.team === l.team).length;
        sides.add(size * 2 === r.players.length ? '等人数' : size * 2 > r.players.length ? '大队' : '小队', score);
      }
      for (const c of l.cards || []) {
        used.set(c.key, c.name);
        if (c.maxLevel > 1 && c.level === c.maxLevel) full.add(c.key);
        if (c.state === '出售' || c.state === '已出售') sold.add(c.key);
      }
      for (const e of r.events) {
        if (e.actor === id && e.kind === 'damage') weapons.add(e.weapon, { damage: e.value });
        if (e.kind === 'kill' && e.enemy && e.actor === id) weapons.add(e.weapon, { kills: 1, heads: +!!e.head });
        if (e.kind === 'kill' && e.enemy && e.target === id) weapons.add(e.weapon, { deaths: 1 });
        if (e.actor === id && e.kind === '购点') sum(total, { buys: 1, cost: e.value });
        if (e.actor === id && e.kind.endsWith('消耗')) sum(total, { points: e.value });
      }
    }
    const end = rounds.at(-1)?.players.find((l) => l.id === id);
    for (const [key, name] of used) {
      const held = end?.cards?.some((c) => c.key === key && ['主动', '被动', '团队'].includes(c.state));
      cards.add(name, {
        matches: 1,
        wins: won,
        rated: +!!p.result,
        held: +!!held,
        max: +full.has(key),
        sold: +sold.has(key),
      });
      if (!combos.has(name)) combos.set(name, table());
      for (const [other, n] of used) if (other !== key) combos.get(name).add(n, { matches: 1 });
    }
  }
  const rate = (a: number, b: number) => (b > 0 && Number.isFinite(a) ? +(a / b).toFixed(3) : null);
  const denominator = (metric: string) =>
    headers.reduce((acc, h) => {
      const p = h.players.find((p) => p.id === id && p.eligible);
      return acc + Number(Number.isFinite(p?.stats[metric]));
    }, 0);
  if (!peer) {
    if (total.rating != null) total.rating = rating(ratingInputs);
    total.avgKills = rate(total.kills, denominator('kills'));
    total.avgDamage = rate(total.damage, denominator('damage'));
    total.avgCoupons = rate(total.coupons, denominator('coupons'));
    for (const [key, num, den] of [
      ['kd', 'kills', 'deaths'],
      ['adr', 'damage', 'roundsPlayed'],
      ['hs', 'headShotKills', 'kills'],
    ]) {
      let a = 0,
        b = 0;
      for (const h of headers) {
        const stats = h.players.find((p) => p.id === id && p.eligible)?.stats;
        if (Number.isFinite(stats?.[num]) && Number.isFinite(stats?.[den])) {
          a += stats[num];
          b += stats[den];
        }
      }
      total[key] = rate(a, b);
    }
  }
  total.rate = rate(total.wins, total.wins + total.losses + total.draws);
  return {
    total,
    first,
    last,
    best,
    roles: roles.rows(),
    weapons: weapons.rows(),
    maps: maps.rows(),
    sides: sides.rows(),
    games: games.rows(),
    mates: mates.rows(),
    cards: cards.rows().map((c) => ({
      ...c,
      combos: combos
        .get(c.name)
        .rows()
        .sort((a: any, b: any) => b.matches - a.matches)
        .slice(0, 3),
    })),
  };
}
