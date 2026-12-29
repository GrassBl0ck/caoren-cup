import { publicMatchStats } from '../match-stat-fields';

export const modes = [
  'competitive',
  'rush',
  'duel',
  'random',
  'chaos',
  'undercover',
  'unbalanced',
  'infection',
  'ability',
  'legacy',
];
export const uuid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i;
export const steam = /^\d{17}$/;
export type Metrics = Record<string, number>;
export interface Card {
  key: string;
  name: string;
  quality: string;
  level: number;
  state: string;
  evidence?: Metrics;
  contribution: string;
  description?: string;
  core?: boolean;
  growth?: number;
  maxLevel?: number;
}
export type Recording = 'recording' | 'processing' | 'none' | 'ready' | 'failed';
export interface InfectionSegment {
  side: 2 | 3;
  from: number;
  to: number;
  kills: number;
  deaths: number;
  damage: number;
  revives: number;
  infections: number;
  effectiveKills: number;
}
export interface Line {
  segments?: InfectionSegment[];
  id: string;
  name: string;
  team: number;
  side?: number;
  bot?: boolean;
  openingBuild?: Record<string, number[]>;
  openingSlots?: string[];
  kills?: number;
  deaths?: number;
  assists?: number;
  damage?: number;
  detail?: string;
  economy?: string;
  cards?: Card[];
  slots?: string[];
  levels?: Metrics;
  metrics?: Metrics;
  trades?: string[];
  tickets?: { balance: number };
  seconds?: number;
  purchases?: string[];
  equipment?: number;
}
export interface Action {
  kind: string;
  at: number;
  actor?: string;
  target?: string;
  assist?: string;
  weapon?: string;
  head?: boolean;
  wall?: boolean;
  enemy?: boolean;
  value?: number;
  flash?: boolean;
  description?: string;
  side?: number;
  balanceBefore?: number;
  balanceAfter?: number;
  moneyBefore?: number;
  moneyAfter?: number;
  pauseRequested?: boolean;
}
export interface Round {
  number: number;
  winner: number;
  seconds: number;
  players: Line[];
  events: Action[];
  title?: string;
  objective?: string;
  star?: string;
  starReason?: string;
  modifiers?: string;
  featured?: string;
  gameId?: string;
  group?: number;
  ruleVersion?: string;
  rules?: Record<string, string>;
  modifierIds?: string[];
  reason?: string;
  partial?: boolean;
}
export interface Member {
  id: string;
  name: string;
  team: number;
  bot?: boolean;
  switched?: boolean;
  stats: Metrics;
  eligible?: boolean;
  result?: 'win' | 'loss' | 'draw';
  awards?: string[];
  joinedLate?: boolean;
  leftEarly?: boolean;
  role?: string;
  tasks?: string[];
  tasksDone?: number;
  votes?: number;
  correct?: number;
  question?: string;
  vote?: string;
  score?: number;
  breakdown?: Metrics;
}
export interface Match {
  id: string;
  mode: string;
  map: string;
  start: number;
  end: number;
  version: string;
  timeline: number;
  state: 'playing' | 'complete' | 'surrender' | 'aborted';
  rounds: Round[];
  players: Member[];
  a?: number;
  b?: number;
  mixed?: boolean;
  sourceGap?: boolean;
  sourceGapAt?: number;
  finalRounds?: number;
  legacy?: boolean;
  recording?: Recording;
  demoExpiresAt?: number;
  partial?: boolean;
  rules?: Record<string, string>;
  honors?: string[];
  personal?: Record<string, string[]>;
  formal?: Member[];
  admin?: 'test' | 'excluded' | 'restored';
  duration?: number;
  audit?: { by: string; at: number; action: string; reason: string; before?: string; after?: string }[];
}
export interface Packet {
  schema: number;
  id: string;
  mode: string;
  map: string;
  start: number;
  end: number;
  version: string;
  timeline: number;
  state: Match['state'];
  round?: Round;
  mixed?: boolean;
  honors?: string[];
  rules?: Match['rules'];
  recording?: Recording;
  partial?: boolean;
  rewind?: number;
  finalRounds?: number;
  personal?: Record<string, string[]>;
}
export function validSegments(segments: InfectionSegment[], seconds: number) {
  return (
    Array.isArray(segments) &&
    segments.length > 0 &&
    segments.length <= 2048 &&
    segments.every(
      (s, i) =>
        !!s &&
        [2, 3].includes(s.side) &&
        Number.isFinite(s.from) &&
        Number.isFinite(s.to) &&
        s.from >= (segments[i - 1]?.to ?? 0) &&
        s.to >= s.from &&
        s.to <= seconds + 0.001 &&
        [s.kills, s.deaths, s.damage, s.revives, s.infections, s.effectiveKills].every(
          (n) => Number.isSafeInteger(n) && n >= 0,
        ),
    )
  );
}

export function checkPacket(p: Packet) {
  if (
    !p ||
    typeof p.id !== 'string' ||
    !uuid.test(p.id) ||
    p.schema !== 1 ||
    !modes.includes(p.mode) ||
    !['playing', 'complete', 'aborted', 'surrender'].includes(p.state) ||
    !Number.isSafeInteger(p.timeline) ||
    p.timeline < 0 ||
    typeof p.map !== 'string' ||
    typeof p.version !== 'string' ||
    !Number.isSafeInteger(p.start) ||
    p.start < 1 ||
    !Number.isSafeInteger(p.end) ||
    p.end < p.start ||
    p.end > Date.now() + 300000 ||
    (p.recording != null && !['recording', 'processing', 'none', 'ready', 'failed'].includes(p.recording)) ||
    (p.finalRounds != null && (!Number.isSafeInteger(p.finalRounds) || p.finalRounds < 0)) ||
    (p.personal != null &&
      Object.entries(p.personal).some(
        ([id, items]) =>
          !steam.test(id) || !Array.isArray(items) || items.some((value) => typeof value !== 'string'),
      )) ||
    (p.honors != null && (!Array.isArray(p.honors) || p.honors.some((x) => typeof x !== 'string'))) ||
    (p.rewind != null && (!Number.isInteger(p.rewind) || p.rewind < 1))
  )
    return false;
  const r = p.round;
  if (!r) return true;
  return (
    (r.ruleVersion == null || typeof r.ruleVersion === 'string') &&
    (r.modifierIds == null ||
      (Array.isArray(r.modifierIds) && r.modifierIds.every((id) => typeof id === 'string'))) &&
    Number.isInteger(r.number) &&
    r.number > 0 &&
    r.number <= 1000 &&
    [0, 2, 3].includes(r.winner) &&
    Number.isFinite(r.seconds) &&
    r.seconds >= 0 &&
    Array.isArray(r.players) &&
    r.players.length <= 128 &&
    Array.isArray(r.events) &&
    r.players.every(
      (l) =>
        l &&
        typeof l.name === 'string' &&
        typeof l.id === 'string' &&
        (l.bot ? /^bot:\d+$/.test(l.id) : steam.test(l.id)) &&
        [2, 3].includes(l.team) &&
        [l.kills, l.deaths, l.assists, l.damage, l.seconds].every(
          (x) => x == null || (Number.isFinite(x) && x >= 0),
        ) &&
        (l.segments == null || (p.mode === 'infection' && validSegments(l.segments, r.seconds))) &&
        (!l.trades || Array.isArray(l.trades)) &&
        (!l.slots || Array.isArray(l.slots)) &&
        (!l.cards || (Array.isArray(l.cards) && l.cards.every((c) => c && typeof c.key === 'string'))),
    ) &&
    new Set(r.players.map((l) => l.id)).size === r.players.length &&
    r.events.every((e) => e && typeof e.kind === 'string' && Number.isFinite(e.at))
  );
}

const chaosFields: Record<string, string[]> = {
  F02: ['chaosThrows', 'chaosGrenadeKills'],
  F04: ['chaosSpeedShots', 'chaosFirstKillMs'],
  F06: ['chaosBlindKills'],
  F08: ['chaosRamImpacts', 'chaosRamKills'],
  F09: ['chaosStreak', 'chaosRewinds'],
  F13: ['chaosTraps', 'chaosTrapped', 'chaosBoosts'],
  F16: ['chaosCloakMs', 'chaosCloakCost'],
};

export function chaosMetrics(gameId: string, metrics?: Metrics) {
  const result: Metrics = {};
  if (!metrics || !Array.isArray(chaosFields[gameId])) return result;
  for (const key of chaosFields[gameId]) {
    const value = metrics[key];
    if (Number.isSafeInteger(value) && value >= 0 && (key !== 'chaosFirstKillMs' || value > 0))
      result[key] = value;
  }
  return result;
}

export function sum(target: Metrics, source: Metrics) {
  for (const [key, value] of Object.entries(source || {})) {
    if (!Number.isFinite(value) || key in Object.prototype) continue;
    if (key === 'chaosStreak') target[key] = Math.max(target[key] ?? 0, value);
    else if (key === 'chaosFirstKillMs') target[key] = Math.min(target[key] ?? value, value);
    else target[key] = (target[key] || 0) + value;
  }
}
export function countEvents(r: Round, id: string) {
  const kills = r.events.filter((e) => e.kind === 'kill' && e.enemy);
  const mine = kills.filter((e) => e.actor === id);
  return {
    headShotKills: mine.filter((e) => e.head).length,
    entryWins: +(kills[0]?.actor === id),
    firstDeaths: +(kills[0]?.target === id),
    multi: +(mine.length >= 2),
    flashAssists: kills.filter((e) => e.assist === id && e.flash).length,
    stars: +(r.star === id),
    plants: r.events.filter((e) => e.kind === 'plant' && e.actor === id).length,
    defuses: r.events.filter((e) => e.kind === 'defuse' && e.actor === id).length,
  };
}
// Match the existing lobby-app.js display floor and KAST-based rating.
export function rating(s: Metrics) {
  const n = s.roundsPlayed;
  if (!n || ![s.kills, s.deaths, s.assists, s.damage, s.kastRounds].every(Number.isFinite)) return;
  const impact = (2.13 * s.kills) / n + (0.42 * s.assists) / n - 0.41;
  return Math.max(
    0.1,
    (0.0073 * Math.min(n, s.kastRounds) * 100) / n +
      (0.3591 * s.kills) / n -
      (0.5329 * s.deaths) / n +
      0.2372 * impact +
      (0.0032 * s.damage) / n +
      0.1587,
  );
}
// Earlier bridges logged the unscored carnival before live combat. The mode's
// settled kills exclude that opening. Keep the scored suffix for each attacker,
// so every projection (including weapon and peer stats) uses the same events.
function normalizeRoundEvidence(m: Match) {
  if (m.mode === 'random') {
    for (const r of m.rounds) {
      if (!r.players.some((player) => Array.isArray(player.cards))) {
        r.partial = true;
        m.partial = true;
      }
    }
  }
  if (m.mode !== 'chaos') return;
  for (const r of m.rounds) {
    const remaining = new Map(r.players.map((p) => [p.id, p.kills]));
    const opening = new Set<Action>();
    for (let i = r.events.length - 1; i >= 0; i--) {
      const e = r.events[i];
      if (e.kind !== 'kill' || !e.enemy) continue;
      const count = remaining.get(e.actor);
      if (count == null) continue;
      if (count > 0) remaining.set(e.actor, count - 1);
      else opening.add(e);
    }
    if (opening.size) r.events = r.events.map((e) => (opening.has(e) ? { ...e, kind: 'carnivalKill' } : e));
  }
}

export function settle(m: Match) {
  normalizeRoundEvidence(m);
  const roster = new Map<string, Member>();
  let a = 0,
    b = 0,
    duration = 0;
  for (const r of m.rounds) {
    if (r.winner === 2) a++;
    if (r.winner === 3) b++;
    duration += r.seconds;
    for (const l of r.players) {
      let row = roster.get(l.id);
      if (!row) {
        row = { id: l.id, name: l.name, team: l.team, bot: l.bot, stats: {} };
        roster.set(l.id, row);
      }
      if ((row.team !== l.team || l.metrics?.changedSide) && m.mode !== 'infection') row.switched = true;
      row.name = l.name;
      if (m.mode === 'infection' && l.segments?.length) {
        const totals: Metrics = {
          guardSeconds: 0,
          infectedSeconds: 0,
          infections: 0,
          revives: 0,
          effectiveKills: 0,
        };
        for (const s of l.segments) {
          totals[s.side === 3 ? 'guardSeconds' : 'infectedSeconds'] += s.to - s.from;
          totals.infections += s.infections;
          totals.revives += s.revives;
          totals.effectiveKills += s.effectiveKills;
        }
        l.seconds = totals.guardSeconds + totals.infectedSeconds;
        l.metrics = { ...l.metrics, ...totals, survivalSeconds: totals.guardSeconds };
      }
      sum(row.stats, {
        kills: l.kills,
        deaths: l.deaths,
        assists: l.assists,
        damage: l.damage,
        roundsPlayed: 1,
        seconds: l.seconds ?? r.seconds,
        ...countEvents(r, l.id),
      });
      const extra = { ...l.metrics };
      if (m.mode === 'chaos') {
        for (const key of Object.keys(extra)) if (key.startsWith('chaos')) delete extra[key];
        Object.assign(extra, chaosMetrics(r.gameId, l.metrics));
      }
      for (const key of ['kills', 'deaths', 'assists', 'damage', 'roundsPlayed', 'seconds', 'stars'])
        delete extra[key];
      sum(row.stats, extra);

      if (m.mode === 'infection') row.stats.reduced = (row.stats.effectiveKills || 0) * 0.5;
    }
  }
  if (m.rounds.length) {
    m.duration = duration;
    if (!m.formal) {
      m.a = a;
      m.b = b;
    }
  }
  for (const f of m.formal || []) {
    const row = roster.get(f.id);
    roster.set(f.id, { ...row, ...f, stats: { ...row?.stats, ...f.stats } });
  }
  m.players = Array.from(roster.values());
  const valid =
    ['complete', 'surrender'].includes(m.state) &&
    !m.mixed &&
    !m.partial &&
    m.admin !== 'test' &&
    m.admin !== 'excluded';
  for (const row of m.players) {
    if (m.mode === 'competitive' && row.stats.rating == null) {
      const value = rating(row.stats);
      if (value !== undefined) row.stats.rating = value;
    }
    const played = m.rounds.length
      ? m.rounds.filter((r) => r.players.some((l) => l.id === row.id)).length
      : row.stats.roundsPlayed;
    if (m.rounds.length) {
      row.joinedLate = !m.rounds[0].players.some((l) => l.id === row.id);
      row.leftEarly = !m.rounds.at(-1).players.some((l) => l.id === row.id);
    }
    const enough =
      m.mode === 'infection'
        ? duration > 0 && row.stats.seconds * 2 >= duration
        : m.rounds.length
          ? played * 2 >= m.rounds.length
          : Number.isFinite(m.a) && Number.isFinite(m.b) && m.a + m.b > 0 && played * 2 >= m.a + m.b;
    row.eligible = valid && !row.bot && enough;
    delete row.result;
    if (row.eligible && !row.switched && m.a != null && m.b != null) {
      const diff = (m.a - m.b) * (row.team === 2 ? 1 : -1);
      row.result = diff === 0 ? 'draw' : diff > 0 ? 'win' : 'loss';
    }
  }
  return m;
}

// Old manifests have no reliable mode or team-side history. Do not infer either from a map.
export function fromManifest(raw: any): Match {
  if (
    !raw ||
    typeof raw.matchId !== 'string' ||
    !uuid.test(raw.matchId) ||
    !Array.isArray(raw.players) ||
    !Number.isSafeInteger(raw.archivedAt) ||
    raw.archivedAt <= 0 ||
    raw.archivedAt > Date.now()
  )
    throw Error('manifest');
  const formal: Member[] = raw.players
    .filter((p) => typeof p.steamId === 'string' && steam.test(p.steamId) && ['A', 'B'].includes(p.team))
    .map((p) => {
      const show = raw.personalStatsEnabled !== false;
      const stats = show && p.stats ? publicMatchStats(p.stats) : {};
      const clean: Metrics = {};
      for (const [k, v] of Object.entries(stats))
        if (Number.isFinite(v) && Number.isFinite(p.stats[k])) clean[k] = Number(v);
      if (show && Number.isFinite(p.stats?.rating)) clean.rating = p.stats.rating;
      if (clean.headShotKills == null && clean.head_shot_kills != null)
        clean.headShotKills = clean.head_shot_kills;
      return {
        id: p.steamId,
        name: String(p.name),
        team: p.team === 'A' ? 2 : 3,
        stats: clean,
        ...(show && { score: p.finalScore, breakdown: p.scoreBreakdown, ...p.revealed }),
      };
    });
  return settle({
    id: raw.matchId,
    mode: modes.includes(raw.mode) ? raw.mode : 'legacy',
    map: raw.mapName || '—',
    version: raw.version || '旧版本',
    recording: raw.demos?.length ? 'ready' : (raw.recording ?? 'none'),
    demoExpiresAt: raw.archivedAt + 180 * 86400000,
    rules: raw.rules,
    start: raw.archivedAt,
    end: raw.archivedAt,
    state: 'complete',
    timeline: 0,
    a: raw.scoreA,
    b: raw.scoreB,
    legacy: true,
    formal,
    players: [],
    rounds: [],
  });
}
