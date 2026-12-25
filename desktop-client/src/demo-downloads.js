const path = require('node:path');
const fs = require('node:fs');
const { randomUUID } = require('node:crypto');

class DemoDownloads {
  constructor({ reveal, isFile, library, startTimeoutMs = 30_000 }) {
    this.reveal = reveal;
    this.isFile = isFile;
    this.startTimeoutMs = startTimeoutMs;
    this.active = new WeakMap();
    this.completed = new Map();
    this.library = library;
    if (library && fs.existsSync(library)) {
      try {
        const entries = JSON.parse(fs.readFileSync(library, 'utf8'));
        for (const entry of entries.slice(-100)) {
          if (typeof entry.url === 'string' && path.isAbsolute(entry.saved) && /\.dem$/i.test(entry.saved))
            this.completed.set(randomUUID(), entry);
        }
      } catch { /* Invalid local metadata never blocks the lobby. */ }
    }
  }

  download(contents, url, filename) {
    let jobs = this.active.get(contents);
    if (!jobs) this.active.set(contents, jobs = new Map());
    if (jobs.has(url)) return jobs.get(url);
    const result = this.startDownload(contents, url, filename);
    jobs.set(url, result);
    return result.finally(() => jobs.delete(url));
  }

  startDownload(contents, url, filename) {
    const session = contents.session;
    return new Promise(resolve => {
      const stopWaiting = () => {
        clearTimeout(timer);
        session.removeListener('will-download', started);
      };
      const failToStart = () => {
        stopWaiting();
        resolve({ status: 'failed' });
      };
      const started = (_event, item, source) => {
        if (source !== contents) return;
        const chain = item.getURLChain();
        if (chain[0] !== url) return;
        stopWaiting();
        if (chain.length !== 1 || !/^attachment\b/i.test(item.getContentDisposition()) || item.getFilename() !== filename) {
          item.cancel();
          resolve({ status: 'failed' });
          return;
        }
        item.once('done', (_downloadEvent, status) => {
          const saved = status === 'completed' ? item.getSavePath() : '';
          if (!path.isAbsolute(saved) || item.getReceivedBytes() === 0) {
            resolve({ status: status === 'cancelled' ? 'cancelled' : 'failed' });
            return;
          }
          const id = randomUUID();
          for (const [oldId, entry] of this.completed)
            if (entry.url === url || entry.saved === saved) this.completed.delete(oldId);
          this.completed.set(id, { url, saved });
          if (this.completed.size > 100) this.completed.delete(this.completed.keys().next().value);
          this.persist();
          resolve({ status: 'completed', id, filename: path.basename(saved) });
        });
      };
      const timer = setTimeout(failToStart, this.startTimeoutMs);
      session.on('will-download', started);
      try { contents.downloadURL(url); }
      catch { failToStart(); }
    });
  }

  persist() {
    if (!this.library) return;
    try {
      fs.writeFileSync(this.library + '.tmp', JSON.stringify([...this.completed.values()]), {mode:0o600});
      fs.renameSync(this.library + '.tmp', this.library);
    } catch { /* A completed download is still available for this session. */ }
  }

  localFiles(base, matchId) {
    const prefix = new URL('/api/player-center/match/archive/' + matchId + '/demo/', base).href;
    const matches = [];
    for (const [id, { url, saved }] of this.completed) {
      if (!url.startsWith(prefix)) continue;
      try {
        if (this.isFile(saved)) matches.push({id, filename:path.basename(saved), file:decodeURIComponent(url.slice(prefix.length))});
      } catch { /* Missing drive or unavailable file. */ }
    }
    return matches;
  }

  showInFolder(id) {
    const saved = this.completed.get(id)?.saved;
    if (!saved || !this.isFile(saved)) return false;
    this.reveal(saved);
    return true;
  }
}

module.exports = { DemoDownloads };
