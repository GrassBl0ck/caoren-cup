const path = require('node:path');
const fs = require('node:fs');
const { randomUUID } = require('node:crypto');

class DemoDownloads {
  constructor({ reveal, isFile, library, getSize = saved => fs.statSync(saved).size, startTimeoutMs = 30_000 }) {
    this.reveal = reveal;
    this.isFile = isFile;
    this.getSize = getSize;
    this.timedOut = new WeakSet();
    this.startTimeoutMs = startTimeoutMs;
    this.active = new WeakMap();
    this.completed = new Map();
    this.library = library;
    if (library && fs.existsSync(library)) {
      try {
        const entries = JSON.parse(fs.readFileSync(library, 'utf8'));
        for (const entry of entries.slice(-100)) {
          if (typeof entry?.url === 'string' && typeof entry.saved === 'string' &&
              path.isAbsolute(entry.saved) && /\.dem$/i.test(entry.saved))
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
    // A timed-out downloadURL can still emit will-download during a retry.
    const request = new URL(url);
    if (this.timedOut.has(contents)) request.searchParams.set('attempt', randomUUID());
    return new Promise(resolve => {
      let activeItem;
      const finish = result => {
        clearTimeout(timer);
        session.removeListener('will-download', started);
        contents.removeListener('destroyed', fail);
        activeItem?.removeListener('done', done);
        resolve(result);
      };
      const fail = () => finish({ status: 'failed' });
      const done = (_event, status) => {
        if (status !== 'completed') return finish({ status: status === 'cancelled' ? 'cancelled' : 'failed' });
        try {
          const saved = activeItem.getSavePath();
          const bytes = activeItem.getReceivedBytes();
          const total = activeItem.getTotalBytes?.();
          if (!path.isAbsolute(saved) || !Number.isSafeInteger(bytes) || bytes <= 0 ||
              (total > 0 && bytes !== total) || !this.available({ saved, bytes })) return fail();
          const id = randomUUID();
          for (const [oldId, entry] of this.completed)
            if (entry.url === url || entry.saved === saved) this.completed.delete(oldId);
          this.completed.set(id, { url, saved, bytes });
          if (this.completed.size > 100) this.completed.delete(this.completed.keys().next().value);
          this.persist();
          finish({ status: 'completed', id, filename: path.basename(saved) });
        } catch { fail(); }
      };
      const started = (_event, item, source) => {
        if (source !== contents) return;
        const chain = item.getURLChain();
        if (chain[0] !== request.href) return;
        clearTimeout(timer);
        session.removeListener('will-download', started);
        if (chain.length !== 1 || !/^attachment\b/i.test(item.getContentDisposition()) || item.getFilename() !== filename) {
          fail();
          item.cancel();
          return;
        }
        activeItem = item;
        item.once('done', done);
      };
      const timer = setTimeout(() => {
        this.timedOut.add(contents);
        fail();
      }, this.startTimeoutMs);
      contents.once('destroyed', fail);
      session.on('will-download', started);
      try { contents.downloadURL(request.href); }
      catch { fail(); }
    });
  }

  available({ saved, bytes }) {
    try {
      return this.isFile(saved) && (bytes === undefined || this.getSize(saved) === bytes);
    } catch { return false; }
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
    for (const [id, entry] of this.completed) {
      const { url, saved } = entry;
      if (!url.startsWith(prefix)) continue;
      try {
        if (this.available(entry)) matches.push({id, filename:path.basename(saved), file:decodeURIComponent(url.slice(prefix.length))});
      } catch { /* Missing drive or unavailable file. */ }
    }
    return matches;
  }

  showInFolder(id) {
    const entry = this.completed.get(id);
    if (!entry || !this.available(entry)) return false;
    this.reveal(entry.saved);
    return true;
  }
}

module.exports = { DemoDownloads };
