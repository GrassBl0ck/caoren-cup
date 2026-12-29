'use strict';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const test = require('node:test');
const { resolveServer } = require('../src/client-config');
const { fetchUpdate, validateManifest } = require('../src/auto-update');

const { publicKey, privateKey } = crypto.generateKeyPairSync('ed25519');
const settings = {
  origin: 'https://play.example.org:1234', aliases: ['https://previous.example.org'],
  profile: ['Local', 'UserData'], publicKey: publicKey.export({ type: 'spki', format: 'pem' }),
};

function directory(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'cup-update-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  return root;
}

test('only a packaged distribution can enable managed updates; overrides never inherit its settings', t => {
  const dir = directory(t);
  const file = path.join(dir, 'server.json');
  assert.deepEqual(resolveServer(dir), { origin: null, managed: false });
  assert.deepEqual(resolveServer(dir, undefined, settings), { ...settings, managed: true });
  fs.writeFileSync(file, JSON.stringify({ website: settings.aliases[0], managedDistribution: settings }));
  assert.deepEqual(resolveServer(dir), { origin: settings.aliases[0], managed: false });
  assert.deepEqual(resolveServer(dir, undefined, settings), { ...settings, managed: true });
  const custom = 'https://lan.example.org';
  assert.deepEqual(resolveServer(dir, custom, settings), { origin: custom, managed: false });
  assert.throws(() => resolveServer(dir, undefined, { ...settings, profile: ['..'] }));
  assert.throws(() => resolveServer(dir, undefined, { ...settings, origin: 'http://insecure.example.org' }));
  assert.throws(() => resolveServer(dir, undefined, { ...settings, publicKey: 'invalid' }));
});

test('managed manifest authenticates the version, size and digest before any update can be saved', async t => {
  const dir = directory(t);
  const payload = Buffer.from('test patch');
  const sha256 = crypto.createHash('sha256').update(payload).digest('hex');
  const bytes = payload.length;
  const version = '2.8.9';
  const message = Buffer.from(['CaorenCup-Win64', version, bytes, sha256].join('\n'));
  const signature = crypto.sign(null, message, privateKey).toString('base64');
  const patch = { bytes, sha256, signature };
  const release = { version, minimumVersion: version, patch };
  for (const tampered of [
    { ...release, version: '2.9.0', minimumVersion: '2.9.0' },
    { ...release, patch: { ...patch, bytes: bytes + 1 } },
    { ...release, patch: { ...patch, sha256: 'a'.repeat(64) } },
    { ...release, patch: { ...patch, signature: 'wrong' } },
  ]) assert.throws(() => validateManifest(tampered, settings.publicKey), /invalid_signature/);
  assert.throws(() => validateManifest({ ...release, minimumVersion: '2.8.8' }, settings.publicKey), /invalid_manifest/);
  assert.throws(() => validateManifest({ ...release, patch: { ...patch, bytes: 50000000 } }, settings.publicKey), /invalid_manifest/);
  for (const invalid of [payload.subarray(1), Buffer.alloc(bytes), Buffer.alloc(bytes + 1)]) {
    await assert.rejects(fetchUpdate(release, settings, dir, () => {}, async () => new Response(invalid)),
      /invalid_package|too_large/);
  }
  assert.deepEqual(fs.readdirSync(dir), []);
  let progress = 0;
  const file = await fetchUpdate(release, settings, dir, value => { progress = value; }, async (url, options) => {
    assert.equal(url.href, settings.origin + '/downloads/caotai-cup-update.exe');
    assert.equal(options.redirect, 'error');
    assert.equal(options.credentials, 'omit');
    return new Response(payload);
  });
  assert.equal(progress, 1);
  assert.deepEqual(fs.readFileSync(file), payload);
});

test('partial update writes leave no debris and retries never overwrite another download', async t => {
  const dir = directory(t);
  const payload = Buffer.from('retry fixture');
  const version = '2.8.9';
  const bytes = payload.length;
  const sha256 = crypto.createHash('sha256').update(payload).digest('hex');
  const message = Buffer.from(['CaorenCup-Win64', version, bytes, sha256].join('\n'));
  const signature = crypto.sign(null, message, privateKey).toString('base64');
  const release = { version, minimumVersion: version, patch: { bytes, sha256, signature } };
  const download = () => fetchUpdate(release, settings, dir, () => {}, async () => new Response(payload));
  const files = require('node:fs/promises');
  const write = files.writeFile;
  const full = Object.assign(new Error('disk full'), { code: 'ENOSPC' });
  const fault = t.mock.method(files, 'writeFile', async (file, data, options) => {
    await write(file, data.subarray(0, 2), options);
    throw full;
  });
  await assert.rejects(download(), full);
  fault.mock.restore();
  assert.deepEqual(fs.readdirSync(dir), []);

  const id = crypto.randomUUID();
  t.mock.method(crypto, 'randomUUID', () => id);
  const attempts = await Promise.allSettled([download(), download()]);
  assert.equal(attempts.filter(result => result.status === 'fulfilled').length, 1);
  assert.equal(attempts.find(result => result.status === 'rejected').reason.code, 'EEXIST');
  assert.deepEqual(fs.readFileSync(path.join(dir, 'update-' + id + '.exe')), payload);
});
