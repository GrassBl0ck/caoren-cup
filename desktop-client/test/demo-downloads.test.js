const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const path = require('node:path');
const test = require('node:test');
const { DemoDownloads } = require('../src/demo-downloads');

function fixture({ disposition = 'attachment; filename="match.dem"', state = 'completed' } = {}) {
  const session = new EventEmitter();
  const file = 'match.dem';
  const url = 'https://cup.example.org/api/demo/' + file;
  const target = path.resolve('downloads', file);
  const revealed = [];
  const manager = new DemoDownloads({
    reveal: saved => revealed.push(saved), isFile: saved => saved === target, startTimeoutMs: 25,
  });
  const item = Object.assign(new EventEmitter(), {
    getURLChain: () => [url],
    getContentDisposition: () => disposition,
    getFilename: () => file,
    getSavePath: () => target,
    getReceivedBytes: () => 100,
    cancel: () => { item.cancelled = true; },
  });
  const contents = { session, downloadURL: () => {
    session.emit('will-download', {}, item, {});
    session.emit('will-download', {}, item, contents);
  } };
  const download = () => manager.download(contents, url, file);
  const finish = () => item.emit('done', {}, state);
  return { download, finish, session, item, contents, file, target, manager, revealed };
}

test('only a completed owned download exposes a reveal handle instead of a filesystem path', async () => {
  const f = fixture();
  const pending = f.download();
  const repeated = f.download();
  assert.equal(f.manager.showInFolder(f.target), false);
  f.finish();
  const result = await pending;
  assert.deepEqual(await repeated, result);
  assert.equal(result.status, 'completed');
  assert.equal(result.filename, f.file);
  assert.notEqual(result.id, f.target);
  assert.equal(f.manager.showInFolder(result.id), true);
  assert.deepEqual(f.revealed, [f.target]);
  assert.equal(f.session.listenerCount('will-download'), 0);
});

test('server errors, cancellation and missing start events leave no reveal handle', async () => {
  const failure = fixture({ disposition: '' });
  assert.deepEqual(await failure.download(), { status: 'failed' });
  assert.equal(failure.item.cancelled, true);
  const cancellation = fixture({ state: 'cancelled' });
  const pending = cancellation.download();
  cancellation.finish();
  assert.deepEqual(await pending, { status: 'cancelled' });
  const unavailable = fixture();
  unavailable.contents.downloadURL = () => {};
  assert.deepEqual(await unavailable.download(), { status: 'failed' });
  assert.equal(unavailable.session.listenerCount('will-download'), 0);
});
