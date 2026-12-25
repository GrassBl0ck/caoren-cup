import { promises as fs } from 'node:fs';
import {
  archiveRetentionDeadlines,
  readFormalArchive,
  isRegularArchiveDemo,
  recordDemoDirectory,
  localDemoName,
} from '../formal-server-lifecycle';
import type { ArchiveKey } from '../identity/desktop-play';
import { own, type Header } from './store';

export type Video = {
  state: 'recording' | 'processing' | 'ready' | 'expired' | 'none' | 'failed' | 'unavailable';
  files: string[];
};
const state = (value: Video['state']): Video => ({ state: value, files: [] });

// Only check the authorized page, not every match. Directory entries are shared
// by the page and are never exposed without the same participant check as downloads.
export async function videos(rows: Header[], keys: ArchiveKey[], now = Date.now()) {
  let local: Promise<string[]> | undefined;
  return Promise.all(
    rows.map(async (row): Promise<Video> => {
      if (!own(row, keys)) return state('unavailable');
      if (row.state === 'playing')
        return state(
          row.recording === 'recording'
            ? 'recording'
            : row.recording === 'failed'
              ? 'failed'
              : row.recording === 'none'
                ? 'none'
                : 'processing',
        );
      if (row.recording === 'none') return state('none');
      if (now >= (row.demoExpiresAt ?? archiveRetentionDeadlines(row.end).serverExpiresAt))
        return state('expired');
      try {
        if (row.demoExpiresAt || row.legacy) {
          const archive = await readFormalArchive(row.id, keys);
          if (archive) {
            const files = [];
            for (const file of archive.result.demos)
              if (await isRegularArchiveDemo(archive.directory, file)) files.push(file);
            if (files.length) return { state: 'ready', files };
            if (archive.result.demos.length) return state('failed');
          }
        } else if (process.env.CAOREN_RECORDS_DEMO_ROOT) {
          local ??= recordDemoDirectory().then(async (dir) =>
            dir
              ? (await fs.readdir(dir, { withFileTypes: true })).filter((f) => f.isFile()).map((f) => f.name)
              : [],
          );
          const files = (await local).filter((file) => localDemoName(file, row.id)).sort();
          if (files.length) return { state: 'ready', files };
        }
        if (row.recording === 'failed' || row.recording === 'ready') return state('failed');
        if (row.recording === 'processing' || row.recording === 'recording') return state('processing');
        return state('none');
      } catch {
        return state('failed');
      }
    }),
  );
}
