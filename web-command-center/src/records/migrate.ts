import { promises as fs } from 'node:fs';
import path from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import { RecordStore } from './store';
import { uuid } from './model';

export async function migrateRecords(root: string, archive: string | undefined, mode: string) {
  if (!['dry-run', 'apply', 'verify'].includes(mode)) throw Error('expected dry-run, apply or verify');
  if (!root || !path.isAbsolute(root) || path.dirname(path.resolve(root)) === path.resolve(root))
    throw Error('set CAOREN_RECORDS_ROOT to a dedicated absolute directory');
  const store = new RecordStore(root);
  const report = {
    mode,
    sources: 0,
    existing: 0,
    missing: 0,
    imported: 0,
    conflicts: [] as string[],
    invalid: [] as string[],
  };
  if (archive) {
    if (
      !path.isAbsolute(archive) ||
      path.relative(archive, await fs.realpath(archive)) ||
      [path.relative(archive, root), path.relative(root, archive)].some(
        (p) => !p || (!p.startsWith('..') && !path.isAbsolute(p)),
      )
    )
      throw Error('archive and records directories must be separate');
    const folders = await fs.readdir(archive, { withFileTypes: true });
    for (const folder of folders) {
      const id = folder.name;
      if (!uuid.test(id)) continue;
      report.sources++;
      try {
        if (!folder.isDirectory()) throw Error('invalid source');
        const source = await store.readManifest(archive, id);
        const current = await store.get(id);
        if (!current) {
          report.missing++;
          continue;
        }
        // Never replace a richer live record. Flag differences for manual review.
        const ids = (m: typeof source) =>
          m.players
            .filter((p) => !p.bot)
            .map((p) => p.id)
            .sort();
        if (
          current.id !== id ||
          current.a !== source.a ||
          current.b !== source.b ||
          !isDeepStrictEqual(ids(current), ids(source)) ||
          (current.legacy && !isDeepStrictEqual(current.formal, JSON.parse(JSON.stringify(source.formal))))
        )
          report.conflicts.push(id);
        else report.existing++;
      } catch {
        report.invalid.push(id);
      }
    }
    if (mode === 'apply' && !report.invalid.length && !report.conflicts.length) {
      const result = await store.migrate(archive, false);
      report.imported = result.imported;
      report.invalid.push(...result.failed);
    }
  }
  const index = await store.inspectIndex(mode === 'apply' ? 'repair' : mode === 'verify' ? 'verify' : 'dry-run');
  const ok =
    !report.invalid.length &&
    !report.conflicts.length &&
    !index.failed.length &&
    (mode === 'dry-run' || (report.missing === report.imported && !index.stale.length));
  return { ok, ...report, index };
}

if (require.main === module) {
  const [mode = 'dry-run', source, ...extra] = process.argv.slice(2);
  if (extra.length || !['--archives', '--index-only'].includes(source)) {
    console.error('usage: migrate.ts dry-run|apply|verify --archives|--index-only');
    process.exitCode = 2;
  } else {
    const dir = process.env.CAOREN_FORMAL_ARCHIVE_ROOT;
    if (source === '--archives' && !dir) throw Error('missing CAOREN_FORMAL_ARCHIVE_ROOT');
    migrateRecords(process.env.CAOREN_RECORDS_ROOT || '', source === '--archives' ? dir : undefined, mode)
      .then((report) => {
        console.log(JSON.stringify(report, null, 2));
        if (!report.ok) process.exitCode = 1;
      })
      .catch((error) => {
        console.error(error.message);
        process.exitCode = 1;
      });
  }
}
