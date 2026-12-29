import type { Match, Member } from './model';
import type { Header, RecordStore } from './store';

type Section = 'cards' | 'games' | 'modifiers';
type Experience = { level?: number; maxed?: boolean };
type Entry = Experience & { rounds: number[] };
type Progress = Experience & { matches: number; rounds: number };
type Facts = {
  entries: Map<Section, Map<string, Entry>>;
  gaps: Set<Section>;
};

// RecordStore replaces a header (and its members) on rewind, correction or
// moderation. Only retain compact evidence for that exact revision and player.
const cache = new WeakMap<Member, Facts>();

function accumulate(target: Experience, value: Experience) {
  if (value.level > (target.level ?? 0)) target.level = value.level;
  if (value.maxed) target.maxed = true;
}

function extract(match: Match, owner: string): Facts {
  const entries = new Map<Section, Map<string, Entry>>();
  const gaps = new Set<Section>();
  for (const round of match.rounds) {
    const player = round.players.find((p) => !p.bot && p.id === owner);
    if (!player) continue;
    function record(section: Section, key: string, level?: number, maxLevel?: number) {
      if (typeof key !== 'string' || !key.trim()) {
        gaps.add(section);
        return;
      }
      if (!entries.has(section)) entries.set(section, new Map());
      const items = entries.get(section);
      const item = items.get(key) ?? { rounds: [] };
      if (item.rounds.at(-1) !== round.number) item.rounds.push(round.number);
      if (Number.isSafeInteger(level) && level > 0 && (!maxLevel || level <= maxLevel))
        accumulate(item, { level, maxed: level > 1 && level === maxLevel });
      items.set(key, item);
    }
    if (match.mode === 'random') {
      // A sold/consumed card stays in every subsequent recap. Count only the
      // player's actual opening or active build, never the running archive.
      if (!Array.isArray(player.cards)) gaps.add('cards');
      const limits = new Map<string, number>();
      for (const card of player.cards ?? []) {
        limits.set(card.key, card.maxLevel);
        if (['主动', '被动', '团队'].includes(card.state))
          record('cards', card.key, card.level, card.maxLevel);
        else if (!player.openingBuild && !entries.get('cards')?.has(card.key)) gaps.add('cards');
      }
      for (const [key, value] of Object.entries(player.openingBuild ?? {}))
        if (Array.isArray(value) && Number.isSafeInteger(value[0]) && value[0] > 0)
          record('cards', key, value[0], limits.get(key));
    } else {
      if (typeof round.gameId === 'string' && /^F\d{2}$/.test(round.gameId)) record('games', round.gameId);
      else gaps.add('games');
      if (!Array.isArray(round.modifierIds)) gaps.add('modifiers');
      else for (const key of round.modifierIds) {
        if (/^[A-Z]\d{2}$/.test(key)) record('modifiers', key);
        else gaps.add('modifiers');
      }
    }
  }
  return { entries, gaps };
}

export async function atlas(store: RecordStore, mine: Header[], owner: string, section?: Section, key?: string) {
  const progress: Record<Section, Record<string, Progress>> = {
    cards: Object.create(null),
    games: Object.create(null),
    modifiers: Object.create(null),
  };
  const gaps = new Set<Section>();
  const history: { id: string; end: number; map: string; rounds: number[] }[] = [];
  for (const header of mine) {
    if (!['random', 'chaos', 'legacy'].includes(header.mode)) continue;
    if (!['complete', 'surrender'].includes(header.state) || header.mixed ||
        header.admin === 'excluded' || header.admin === 'test') continue;
    const member = header.players.find((p) => p.id === owner && !p.bot);
    if (!member) continue;
    if (header.legacy || header.partial || header.mode === 'legacy') {
      if (header.mode !== 'chaos') gaps.add('cards');
      if (header.mode !== 'random') {
        gaps.add('games');
        gaps.add('modifiers');
      }
      continue;
    }
    if (!member.eligible) continue;
    let facts = cache.get(member);
    if (!facts) {
      const match = await store.get(header.id);
      if (!match || match.id !== header.id || match.mode !== header.mode || match.timeline !== header.timeline ||
          !match.players.some((p) => p.id === owner && !p.bot && p.eligible)) throw Error('unavailable');
      facts = extract(match, owner);
      cache.set(member, facts);
    }
    for (const gap of facts.gaps) gaps.add(gap);
    for (const [type, entries] of facts.entries) {
      for (const [id, item] of entries) {
        const total = progress[type][id] ??= { matches: 0, rounds: 0 };
        total.matches++;
        total.rounds += item.rounds.length;
        accumulate(total, item);
        if (type === section && id === key)
          history.push({ id: header.id, end: header.end, map: header.map, rounds: item.rounds });
      }
    }
  }
  return { owner, progress, gaps: [...gaps], history };
}
