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
    reveal: saved => revealed.push(saved), isFile: saved => saved === target, getSize: () => 100, startTimeoutMs: 25,
  });
  const item = Object.assign(new EventEmitter(), {
    getURLChain: () => [url],
    getContentDisposition: () => disposition,
    getFilename: () => file,
    getSavePath: () => target,
    getReceivedBytes: () => 100,
    cancel: () => { item.cancelled = true; },
  });
  const contents = Object.assign(new EventEmitter(), { session, downloadURL: () => {
    session.emit('will-download', {}, item, {});
    session.emit('will-download', {}, item, contents);
  } });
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
  assert.equal(f.contents.listenerCount('destroyed'), 0);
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

test('closing the source before will-download releases the shared session immediately', async () => {
  const f = fixture();
  f.contents.downloadURL = () => {};
  const pending = f.download();
  const duplicate = f.download();
  assert.equal(f.session.listenerCount('will-download'), 1);
  f.contents.emit('destroyed');
  assert.equal(f.session.listenerCount('will-download'), 0);
  assert.deepEqual(await pending, { status: 'failed' });
  assert.deepEqual(await duplicate, { status: 'failed' });

  const retry = fixture();
  const next = f.manager.download(retry.contents, 'https://cup.example.org/api/demo/match.dem', retry.file);
  retry.finish();
  assert.equal((await next).status, 'completed');
});

test('destroying a source after start releases done and ignores late completion', async () => {
  const f = fixture();
  const pending = f.download();
  f.contents.emit('destroyed');
  f.finish();
  assert.deepEqual(await pending, { status: 'failed' });
  assert.equal(f.manager.completed.size, 0);
  assert.equal(f.item.listenerCount('done'), 0);
  assert.equal(f.contents.listenerCount('destroyed'), 0);
});

test('a delayed start cannot take ownership of a same-name retry', async () => {
  const f = fixture();
  const requests = [];
  f.contents.downloadURL = url => requests.push(url);
  assert.equal((await f.download()).status, 'failed');
  const pending = f.download();
  const stale = Object.assign(new EventEmitter(), {
    getURLChain: () => [requests[0]], getContentDisposition: () => 'attachment',
    getFilename: () => f.file, getSavePath: () => f.target, getReceivedBytes: () => 100,
    cancel() { this.cancelled = true; },
  });
  f.session.emit('will-download', {}, stale, f.contents);
  stale.emit('done', {}, 'cancelled');
  f.item.getURLChain = () => [requests[1]];
  f.session.emit('will-download', {}, f.item, f.contents);
  f.finish();
  const result = await pending;
  assert.equal(result.status, 'completed');
  assert.equal(f.manager.completed.get(result.id).url, requests[0]);
  assert.equal(f.session.listenerCount('will-download'), 0);
});

test('a truncated saved demo is not registered even when Electron reports completed', async () => {
  const f = fixture();
  f.manager.getSize = () => 1;
  const pending = f.download();
  f.finish();
  assert.equal((await pending).status, 'failed');
  assert.equal(f.manager.completed.size, 0);
  f.manager.getSize = () => 100;
  const retry = f.download();
  f.finish();
  const result = await retry;
  assert.equal(result.status, 'completed');
  f.manager.getSize = () => 2;
  assert.equal(f.manager.showInFolder(result.id), false);
});

test('a known incomplete transfer is rejected and an unknown length remains supported', async () => {
  const f = fixture();
  f.item.getTotalBytes = () => 200;
  const pending = f.download();
  f.finish();
  assert.equal((await pending).status, 'failed');
  f.item.getTotalBytes = () => 0;
  const retry = f.download();
  f.finish();
  assert.equal((await retry).status, 'completed');
});
