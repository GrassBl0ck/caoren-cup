import { promises as fs } from 'node:fs';
import path from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { createHash, randomUUID } from 'node:crypto';
import { keysForMatch, type ArchiveKey } from '../identity/desktop-play';
import { type Match, type Packet, checkPacket, fromManifest, settle, uuid, steam } from './model';

async function save(file: string, data: unknown) {
  await fs.mkdir(path.dirname(file), { recursive: true, mode: 0o700 });
  const temp = file + '.' + randomUUID() + '.pending';
  try {
    const h = await fs.open(temp, 'wx', 0o600);
    try {
      await h.writeFile(JSON.stringify(data));
      await h.sync();
    } finally {
      await h.close();
    }
    // Mirror private-store-files' short sharing-violation retries without blocking the server.
    const waits = [10, 25, 50];
    for (let attempt = 0; ; attempt++) {
      try {
        await fs.rename(temp, file);
        break;
      } catch (error) {
        if ((error.code !== 'EPERM' && error.code !== 'EBUSY') || attempt >= waits.length) throw error;
        await delay(waits[attempt]);
      }
    }
  } finally {
    await fs.rm(temp, { force: true });
  }
}
async function read<T>(file: string): Promise<T | undefined> {
  try {
    return JSON.parse(await fs.readFile(file, 'utf8'));
  } catch (e) {
    if (e.code !== 'ENOENT') throw e;
  }
}
export type Header = Omit<Match, 'rounds' | 'formal' | 'audit' | 'personal' | 'rules'>;
function summarize(m: Match): Header {
  const { rounds, formal, audit, personal, rules, ...header } = m;
  if (formal && !header.demoExpiresAt) header.demoExpiresAt = header.end + 180 * 86400000;
  return { ...header, players: m.players.map(({ tasks, breakdown, question, vote, awards, ...p }) => p) };
}
type Entry = { schema: 1; stamp: string; digest: string; header: Header };
const checksum = (value: unknown) => createHash('sha256').update(JSON.stringify(value)).digest('hex');
async function sourceStamp(file: string) {
  const stat = await fs.lstat(file, { bigint: true });
  if (!stat.isFile()) throw Error('invalid match file');
  return [stat.size, stat.mtimeNs, stat.ino].join(':');
}
async function matchIds(dir: string) {
  try {
    return (await fs.readdir(dir, { withFileTypes: true }))
      .filter((f) => f.isFile() && f.name.endsWith('.json') && uuid.test(f.name.slice(0, -5)))
      .map((f) => f.name.slice(0, -5));
  } catch (error) {
    if (error.code === 'ENOENT') return [];
    throw error;
  }
}
export interface Bookmark {
  id: string;
  player: string;
  round: number;
  name: string;
  at: number;
  snapshot?: ReturnType<typeof buildSnapshot>;
}

// A saved build contains only the selected player's history up to this round.
function buildSnapshot(m: Match, player: string, round: number) {
  const rounds = m.rounds
    .filter((r) => r.number <= round)
    .map((r) => ({ number: r.number, players: r.players.filter((p) => p.id === player) }))
    .filter((r) => r.players.length);
  if (!rounds.some((r) => r.number === round && r.players[0].cards)) return;
  return { id: m.id, end: m.end, version: m.version, timeline: m.timeline, rounds };
}
export function own(m: Header, keys: ArchiveKey[]) {
  const ids = keysForMatch(keys, m.id);
  return m.players.find((p) => !p.bot && ids.has(p.id));
}
function applyArchive(m: Match, source: Match) {
  m.recording = source.recording;
  m.demoExpiresAt = source.demoExpiresAt;
  if (m.formal) {
    // A later demo notification can be a thinner snapshot than the scoreboard.
    if (!m.formal.length) m.formal = source.formal;
    m.a ??= source.a;
    m.b ??= source.b;
    m.rules = { ...source.rules, ...m.rules };
  } else {
    m.formal = source.formal;
    m.a = source.a;
    m.b = source.b;
    m.rules = { ...m.rules, ...source.rules };
    m.state = 'complete';
  }
  if (source.mode === 'undercover') m.mode = 'undercover';
}

export class RecordStore {
  // One web process owns the directory. Only compact summaries are kept resident.
  private queue = Promise.resolve();
  private index = new Map<string, Header>();
  private ready?: Promise<void>;
  constructor(readonly root: string) {}
  private serial<T>(task: () => Promise<T>) {
    const op = this.queue.then(task);
    this.queue = op.then(
      () => {},
      () => {},
    );
    return op;
  }
  private file(id: string) {
    if (typeof id !== 'string' || !uuid.test(id)) throw Error('match');
    return path.join(this.root, 'matches', id + '.json');
  }
  get(id: string) {
    return read<Match>(this.file(id)).then((m) => {
      if (m === undefined) return;
      // Only ENOENT means a new match. Never let a damaged file redirect persist() to another ID.
      if (!m || m.id !== id || !Array.isArray(m.rounds) || !Array.isArray(m.players)) throw Error('bad match');
      // Apply corrected evidence rules to older files without rewriting them on read.
      if ((m.mode === 'chaos' || m.mode === 'random') && !m.legacy) return settle(m);
      return m;
    });
  }
  private summaryFile(id: string) {
    return path.join(this.root, 'index-v1', id + '.json');
  }
  private async currentEntry(id: string, stamp: string) {
    const entry = await read<Entry>(this.summaryFile(id)).catch((error) => {
      if (!(error instanceof SyntaxError)) throw error;
      return undefined;
    });
    if (entry?.schema === 1 && entry.stamp === stamp && entry.header?.id === id &&
        entry.digest === checksum(entry.header)) return entry;
  }
  private async writeEntry(m: Match, stamp: string) {
    const header = summarize(m);
    const entry: Entry = { schema: 1, stamp, digest: checksum(header), header };
    await save(this.summaryFile(m.id), entry);
    this.index.set(m.id, header);
  }
  private async persist(m: Match) {
    const file = this.file(m.id);
    await save(file, settle(m));
    // A stale or interrupted summary write is recoverable from the authoritative match.
    this.index.delete(m.id);
    try {
      await this.writeEntry(m, await sourceStamp(file));
    } catch (error) {
      this.ready = undefined;
      throw error;
    }
  }
  private async scanIndex(mode: 'load' | 'repair' | 'verify' | 'dry-run' | 'startup') {
    const report = { total: 0, valid: 0, rebuilt: 0, stale: [] as string[], failed: [] as string[] };
    const ids = await matchIds(path.join(this.root, 'matches'));
    report.total = ids.length;
    const loaded = new Map<string, Header>();
    for (const id of ids) {
      try {
        const stamp = await sourceStamp(this.file(id));
        const entry = await this.currentEntry(id, stamp);
        if (entry && (mode === 'load' || mode === 'startup')) {
          loaded.set(id, entry.header);
          report.valid++;
          continue;
        }
        if (mode === 'load') {
          report.stale.push(id);
          continue;
        }
        const match = await this.get(id);
        if (!match) throw Error('bad match');
        if (entry && entry.digest === checksum(summarize(match))) {
          loaded.set(id, entry.header);
          report.valid++;
          continue;
        }
        if (mode === 'repair' || mode === 'startup') {
          await this.writeEntry(match, stamp);
          loaded.set(id, this.index.get(id)!);
          report.rebuilt++;
        } else report.stale.push(id);
      } catch {
        report.failed.push(id);
      }
    }
    if ((mode === 'load' || mode === 'repair' || mode === 'startup') && !report.failed.length && !report.stale.length)
      this.index = loaded;
    return report;
  }
  async inspectIndex(mode: 'dry-run' | 'repair' | 'verify') {
    return this.serial(() => this.scanIndex(mode));
  }
  prepare(repair = true) {
    if (!this.ready)
      this.ready = this.serial(async () => {
        const result = await this.scanIndex(repair ? 'startup' : 'load');
        if (result.stale.length || result.failed.length) throw Error('records_index_incomplete');
      }).catch((error) => {
        this.ready = undefined;
        throw error;
      });
    return this.ready;
  }
  async list() {
    // Backfill belongs to startup or the migration command, never a list request.
    await this.prepare(false);
    return [...this.index.values()].sort((a, b) => b.end - a.end || a.id.localeCompare(b.id));
  }
  ingest(p: Packet) {
    return this.serial(async () => {
      if (!checkPacket(p)) throw Error('packet');
      const old = await this.get(p.id);
      const sameMode =
        !old || old.mode === p.mode || (old.mode === 'undercover' && p.mode === 'competitive' && old.formal);
      if (old && !old.legacy && (!sameMode || (old.start !== p.start && p.timeline === old.timeline)))
        throw Error('collision');
      if (old && p.timeline < old.timeline) return;
      // An outbox crash between persisting the terminal packet and deleting the
      // open marker can replay a synthetic abort after a confirmed settlement.
      if (
        old && p.timeline === old.timeline && p.end <= old.end &&
        (old.state === 'complete' || old.state === 'surrender') && (!old.formal || old.finalRounds != null) &&
        p.state === 'aborted' && p.partial && !p.round && p.finalRounds == null
      ) return;
      const m: Match = old || {
        id: p.id,
        mode: p.mode,
        map: p.map,
        start: p.start,
        end: p.end,
        version: p.version,
        timeline: 0,
        state: 'playing',
        rounds: [],
        players: [],
      };
      if (m.legacy)
        Object.assign(m, {
          legacy: false,
          start: p.start,
          end: p.end, // Manifest timestamps represent archival, not gameplay.
          mode: m.mode === 'undercover' ? m.mode : p.mode,
          version: p.version,
        });
      if (p.timeline > m.timeline) {
        const from = p.rewind ?? p.round?.number;
        if (!from) throw Error('checkpoint');
        if (m.mode === 'random') await this.pinLegacyBookmarks(m);
        m.rounds = m.rounds.filter((r) => r.number < from);
        if (!m.rounds.length) {
          delete m.duration;
          if (!m.formal) {
            delete m.a;
            delete m.b;
          }
        }
        m.timeline = p.timeline;
        // An old unlocated gap can only be cleared by replaying from the start.
        if (from <= (m.sourceGapAt ?? 1)) {
          m.sourceGap = false;
          delete m.sourceGapAt;
        }
        if (from === 1) m.mixed = false;
        m.end = p.end;
        m.version = p.version;
        m.state = m.formal ? 'complete' : 'playing';
        m.start = p.start;
        m.honors = [];
        delete m.personal;
        // Formal results can reach disk before the bridge drains its first timeline.
        if (!m.formal) {
          delete m.recording;
          delete m.rules;
        }
        m.finalRounds = undefined;
      }
      if (p.round && !m.rounds.some((r) => r.number === p.round.number)) {
        m.rounds.push(p.round);
        m.rounds.sort((a, b) => a.number - b.number);
      }
      if (
        p.end >= m.end &&
        p.state !== 'playing' &&
        !m.formal &&
        (m.state === 'playing' || m.state === 'aborted' || p.state !== 'aborted')
      )
        m.state = p.state;
      if (p.personal && p.state !== 'playing' && (!m.personal || p.end >= m.end)) m.personal = p.personal;
      if (p.end >= m.end && p.honors && (m.state === 'playing' || p.state !== 'playing'))
        m.honors = p.honors;
      if (p.recording && p.end >= m.end && !m.formal && (m.state === 'playing' || p.state !== 'playing'))
        m.recording = p.recording;
      m.end = Math.max(p.end, m.end);
      if (p.rules && (p.end >= m.end || !m.rules)) m.rules = m.formal ? { ...p.rules, ...m.rules } : p.rules;
      m.mixed ||= p.mixed;
      if (p.partial) {
        const firstMissing = p.round?.number ?? p.finalRounds ?? (m.rounds.at(-1)?.number ?? 0) + 1;
        m.sourceGapAt = m.sourceGap ? Math.min(m.sourceGapAt ?? 1, firstMissing) : firstMissing;
        m.sourceGap = true;
      }
      if (p.finalRounds && p.state !== 'playing') m.finalRounds = Math.max(m.finalRounds || 0, p.finalRounds);
      m.partial =
        !!m.sourceGap ||
        (m.finalRounds || 0) > m.rounds.length ||
        m.rounds.some((r, i) => r.partial || r.number !== i + 1);
      await this.persist(m);
    });
  }
  import(raw: unknown) {
    return this.serial(async () => {
      const legacy = fromManifest(raw);
      const m = await this.get(legacy.id);
      if (!m) return this.persist(legacy);
      // Both deadlines derive from archivedAt with the same retention period.
      const staleStatus = legacy.recording !== 'ready' && legacy.demoExpiresAt < m.demoExpiresAt;
      if (m.formal && (staleStatus || !legacy.recording || m.recording === 'ready' || m.recording === legacy.recording)) {
        // A prior import can have committed the match but failed to publish its summary.
        const stamp = await sourceStamp(this.file(m.id));
        const entry = await this.currentEntry(m.id, stamp);
        if (!entry || entry.digest !== checksum(summarize(m)))
          await this.writeEntry(m, stamp);
        return;
      }
      applyArchive(m, legacy);
      await this.persist(m);
    });
  }
  async readManifest(dir: string, id: string) {
    if (!uuid.test(id) || !path.isAbsolute(dir)) throw Error('manifest');
    const folder = path.join(dir, id);
    if (path.relative(folder, await fs.realpath(folder))) throw Error('manifest');
    const file = path.join(folder, 'match.json');
    if (!(await fs.lstat(file)).isFile()) throw Error('manifest');
    const data = await read<{ matchId: string }>(file);
    if (data?.matchId !== id) throw Error('id');
    return fromManifest(data);
  }
  async migrate(dir: string, dryRun = true) {
    const report = { found: 0, imported: 0, failed: [] as string[] };
    for (const entry of await fs.readdir(dir, { withFileTypes: true })) {
      if (!entry.isDirectory() || !uuid.test(entry.name)) continue;
      report.found++;
      try {
        const record = await this.readManifest(dir, entry.name);
        if (!dryRun) {
          await this.serial(async () => {
            if (!(await this.get(entry.name))) {
              await this.persist(record);
              report.imported++;
            }
          });
        }
      } catch {
        report.failed.push(entry.name);
      }
    }
    return report;
  }
  moderate(id: string, by: string, action: string, reason: string) {
    return this.serial(async () => {
      if (!by || typeof reason !== 'string' || !reason.trim() || reason.length > 200) throw Error('audit');
      let m = await this.get(id);
      const before = m?.admin ?? 'default';
      if (action === 'retry') {
        const source = await this.readManifest(process.env.CAOREN_FORMAL_ARCHIVE_ROOT || '', id);
        if (!m) m = source;
        else applyArchive(m, source);
      }
      if (!m) throw Error('audit');
      if (action === 'test' || action === 'excluded' || action === 'restored') m.admin = action;
      else if (action !== 'rebuild' && action !== 'retry') throw Error('action');
      (m.audit ??= []).push({ by, at: Date.now(), action, reason, before, after: m.admin ?? 'default' });
      await this.persist(m);
    });
  }
  private shelf(id: string) {
    if (!steam.test(id)) throw Error('owner');
    return path.join(this.root, 'shelves', id + '.json');
  }
  async bookmarks(owner: string) {
    return (await read<Bookmark[]>(this.shelf(owner))) ?? [];
  }
  private async pinLegacyBookmarks(m: Match) {
    // Old shelves referenced live rounds. Freeze them before the first rewind.
    for (const player of m.players) {
      if (player.bot || !steam.test(player.id)) continue;
      const shelf = await this.bookmarks(player.id);
      let changed = false;
      for (const entry of shelf) {
        if (entry.id !== m.id || entry.snapshot) continue;
        entry.snapshot = buildSnapshot(m, entry.player, entry.round);
        if (entry.snapshot) changed = true;
      }
      if (changed) await save(this.shelf(player.id), shelf);
    }
  }
  change(owner: string, keys: ArchiveKey[], b: Bookmark, action: string) {
    return this.serial(async () => {
      const m = await this.get(b.id);
      if (
        !m ||
        (action === 'save' && m.state === 'playing') ||
        m.mode !== 'random' ||
        !keysForMatch(keys, b.id).has(owner) ||
        !m.players.some((p) => p.id === owner && !p.bot)
      )
        throw Error('build');
      const shelf = await this.bookmarks(owner);
      const i = shelf.findIndex((x) => x.id === b.id && x.round === b.round && x.player === b.player);
      if (action === 'remove') {
        if (i >= 0) shelf.splice(i, 1);
      } else {
        const name = typeof b.name === 'string' ? b.name.trim() : '';
        if (!name || [...name].length > 30) throw Error('name');
        if (action === 'rename' && i >= 0) shelf[i].name = name;
        else if (action === 'save' && i < 0) {
          if (shelf.length >= 100) throw Error('limit');
          const snapshot = buildSnapshot(m, b.player, b.round);
          if (!snapshot) throw Error('build');
          shelf.unshift({ id: b.id, player: b.player, round: b.round, name, at: Date.now(), snapshot });
        } else if (action !== 'save') throw Error('bookmark');
      }
      await save(this.shelf(owner), shelf);
      return shelf;
    });
  }
}
const stores = new Map<string, RecordStore>();
export function records() {
  const dir = process.env.CAOREN_RECORDS_ROOT;
  if (!dir || !path.isAbsolute(dir)) return;
  if (!stores.has(dir)) stores.set(dir, new RecordStore(dir));
  return stores.get(dir);
}
