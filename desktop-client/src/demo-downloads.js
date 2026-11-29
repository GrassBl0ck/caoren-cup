const path = require('node:path');
const { randomUUID } = require('node:crypto');

class DemoDownloads {
  constructor({ reveal, isFile, startTimeoutMs = 30_000 }) {
    this.reveal = reveal;
    this.isFile = isFile;
    this.startTimeoutMs = startTimeoutMs;
    this.active = new WeakMap();
    this.completed = new Map();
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
          this.completed.set(id, saved);
          if (this.completed.size > 100) this.completed.delete(this.completed.keys().next().value);
          resolve({ status: 'completed', id, filename: path.basename(saved) });
        });
      };
      const timer = setTimeout(failToStart, this.startTimeoutMs);
      session.on('will-download', started);
      try { contents.downloadURL(url); }
      catch { failToStart(); }
    });
  }

  showInFolder(id) {
    const saved = this.completed.get(id);
    if (!saved || !this.isFile(saved)) return false;
    this.reveal(saved);
    return true;
  }
}

module.exports = { DemoDownloads };
