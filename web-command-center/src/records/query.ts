import { type ArchiveKey } from '../identity/desktop-play';
import { own, RecordStore } from './store';
import { summary } from './summary';
import { videos } from './video';
import { steam } from './model';
import { atlas } from './atlas';

type Viewer = { keys: ArchiveKey[]; admin?: string };
function unavailable(): never {
  throw Error('not_found');
}

export async function query(store: RecordStore, viewer: Viewer, q: any) {
  const { keys, admin } = viewer;
  const all = await store.list();
  const ids = keys.filter((k): k is string => typeof k === 'string' && steam.test(k));
  const owner = ids.includes(q.owner) ? q.owner : ids[0];
  const scope = keys.filter((k) => (typeof k === 'string' ? k === owner : !owner || k.steamId === owner));
  const mine = all.filter((m) => own(m, scope));
  const header = mine.find((h) => h.id === q.id);
  // List navigation can fall back to the first profile, but personal collections must not.
  const selectedOwner = owner && (q.owner == null || q.owner === owner);
  if (q.action === 'atlas') {
    // A seat, shared game, admin access or per-match archive key does not
    // establish ownership of someone's full history.
    if (!selectedOwner || q.player || q.admin || q.peer) unavailable();
    if ((q.section != null || q.key != null) &&
        (!['cards', 'games', 'modifiers'].includes(q.section) || typeof q.key !== 'string' || !q.key)) unavailable();
    return atlas(store, mine, owner, q.section, q.key);
  }
  if (q.action === 'moderate' && admin) {
    await store.moderate(q.id, admin, q.status, q.reason);
    return {};
  }
  if (q.action === 'detail') {
    if (!header && !admin) unavailable();
    const m = await store.get(q.id);
    if (!m || (!admin && !own(m, scope))) unavailable();
    const { formal, audit, personal, ...match } = m;
    const me = own(m, scope)?.id;
    const [video] = await videos([m], scope);
    return { match, me, video, awards: me ? personal?.[me] : undefined, ...(admin && { audit }) };
  }
  if (q.action === 'saved-build') {
    if (!selectedOwner || !header) unavailable();
    const saved = (await store.bookmarks(owner)).find(
      (b) => b.id === q.id && b.round === q.round && b.player === q.player,
    );
    const current = await store.get(q.id);
    if (!saved?.snapshot || !current || !own(current, scope)) unavailable();
    return { match: saved.snapshot };
  }
  if (['shelf', 'save', 'rename', 'remove'].includes(q.action)) {
    if (!selectedOwner) unavailable();
    if (q.action !== 'shelf') await store.change(owner, scope, q, q.action);
    const shelf = await store.bookmarks(owner);
    const personal = [];
    for (const b of shelf) {
      const h = mine.find((h) => h.id === b.id);
      if (!h) continue;
      const current = await store.get(b.id);
      if (!current || !own(current, scope)) continue;
      const { snapshot, ...ref } = b;
      const m = snapshot ?? current;
      const line = m.rounds.find((r) => r.number === b.round)?.players.find((p) => p.id === b.player);
      if (line?.cards)
        personal.push({
          ...ref,
          pinned: !!snapshot,
          revised: m.timeline !== current.timeline,
          line,
          end: m.end,
          version: m.version,
        });
    }
    return { shelf: personal };
  }
  const since = [7, 30, 90].includes(q.days) ? Date.now() - q.days * 86400000 : 0;
  const filter = (m: (typeof all)[number]) => m.end >= since && (!q.mode || m.mode === q.mode);
  if (q.action === 'usage') {
    if (!owner || typeof q.title !== 'string' || (q.key != null && typeof q.key !== 'string')) unavailable();
    const usage = [];
    const evidence: Record<string, number> = {};
    let matches = 0, wins = 0, rated = 0;
    for (const h of mine.filter((x) => x.mode === 'random')) {
      const m = await store.get(h.id);
      const self = m && own(m, scope);
      if (!self || self.id !== owner) continue;
      const card = m.rounds
        .flatMap((r) => r.players.find((l) => l.id === owner)?.cards || [])
        .reverse()
        .find((c) => q.key ? c.key === q.key : c.name === q.title);
      if (!card) continue;
      if (self.eligible) {
        matches++;
        if (self.result) rated++;
        if (self.result === 'win') wins++;
        for (const [key, value] of Object.entries(card.evidence || {})) {
          if (!Number.isFinite(value) || key in Object.prototype) continue;
          evidence[key] = ['height', 'layer', 'peakSpeed', 'topDamage'].includes(key)
            ? Math.max(evidence[key] || 0, value)
            : (evidence[key] || 0) + value;
        }
      }
      usage.push({ id: h.id, end: h.end, map: h.map, contribution: card.contribution });
    }
    return { usage, evidence, matches, wins, rated };
  }
  if (q.action === 'stats') {
    if (!owner) unavailable();
    const id = q.player || owner;
    const shared = (target: string) => mine.some((m) => m.players.some((p) => !p.bot && p.id === target));
    if (id !== owner && !shared(id)) unavailable();
    if (q.peer && (id !== owner || q.peer === owner || !shared(q.peer))) unavailable();
    const rows = (id === owner ? mine : all).filter(filter);
    // The all-modes overview does not need full round payloads or cross-mode combat totals.
    if (!q.mode) {
      const friends = new Map<string, { name: string; matches: number; together: number; against: number }>();
      let first = 0,
        last = 0,
        together = 0,
        against = 0,
        seconds = 0,
        count = 0;
      if (id === owner)
        for (const m of rows) {
          const self = m.players.find((p) => p.id === owner);
          if (!self?.eligible) continue;
          for (const other of m.players) {
            if (other.id === owner || !other.eligible || (q.peer && q.peer !== other.id)) continue;
            const entry = friends.get(other.id) || { name: other.id, matches: 0, together: 0, against: 0 };
            entry.matches++;
            if (!other.switched && !self.switched) {
              if (other.team === self.team) {
                entry.together++;
                together++;
              } else {
                entry.against++;
                against++;
              }
            }
            friends.set(other.id, entry);
            if (q.peer) {
              count++;
              last ||= m.end;
              first = m.end;
              seconds += Math.min(self.stats.seconds || 0, other.stats.seconds || 0);
            }
          }
        }
      return {
        data: { mates: [...friends.values()], first, last, total: { matches: count, seconds, together, against } },
      };
    }
    const data = await summary(store, rows, id, q.peer);
    if (id !== owner) {
      data.mates = [];
      for (const b of Object.values(data.best)) if (!mine.some((m) => m.id === b.id)) delete b.id;
    }
    return { data };
  }
  if (q.action !== 'list') unavailable();
  const items = admin && q.admin ? all : mine;
  const rows = items.filter(
    (m) =>
      filter(m) &&
      (!q.map || q.map === m.map) &&
      (!q.player || m.players.some((p) => p.id === q.player)) &&
      (q.tests || m.admin !== 'test'),
  );
  const page = Number.isSafeInteger(q.page) && q.page >= 0 ? q.page : 0;
  const people = new Map<string, string>();
  const modes = new Map<string, number>(),
    maps = new Map<string, number>();
  let seconds = 0;
  for (const m of mine) {
    for (const p of m.players) if (!p.bot && !people.has(p.id)) people.set(p.id, p.name);
    if (m.end < since || !own(m, scope)?.eligible) continue;
    modes.set(m.mode, (modes.get(m.mode) || 0) + 1);
    maps.set(m.map, (maps.get(m.map) || 0) + 1);
    seconds += own(m, scope).stats.seconds ?? m.duration ?? 0;
  }
  const pageRows = rows.slice(page * 20, page * 20 + 20);
  const pageVideos = await videos(pageRows, scope);
  return {
    owner,
    ids,
    admin: !!admin,
    people: [...people],
    modes: [...modes],
    maps: [...maps],
    seconds,
    mapOptions: [...new Set(items.map((m) => m.map))],
    modeOptions: [...new Set(items.map((m) => m.mode))],
    count: rows.length,
    items: pageRows.map((m, i) => {
      const self = own(m, scope);
      return {
        id: m.id,
        mode: m.mode,
        map: m.map,
        start: m.start,
        end: m.end,
        duration: m.duration,
        a: m.a,
        b: m.b,
        joinedLate: self?.joinedLate,
        leftEarly: self?.leftEarly,
        video: pageVideos[i],
        me: self?.id,
        team: self?.team,
        stats: self?.stats,
        result: self?.result,
        admin: m.admin,
        mixed: m.mixed,
        legacy: m.legacy,
        partial: m.partial,
        state: m.state,
        peerTeam: m.players.find((p) => p.id === q.player)?.team,
      };
    }),
  };
}
