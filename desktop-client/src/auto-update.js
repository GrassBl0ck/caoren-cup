'use strict';
const crypto = require('node:crypto');
const path = require('node:path');
const fs = require('node:fs/promises');
const { spawn } = require('node:child_process');
const { once } = require('node:events');

const maxPatchBytes = 16 * 1024 * 1024;

function validateManifest(manifest, publicKey) {
  const { version, minimumVersion, patch } = manifest || {};
  if (typeof version !== 'string' || !/^\d{1,5}\.\d{1,5}\.\d{1,5}$/.test(version) || version !== minimumVersion ||
      !Number.isSafeInteger(patch?.bytes) || patch.bytes <= 0 || patch.bytes > maxPatchBytes ||
      !/^[a-f0-9]{64}$/.test(patch.sha256) || typeof patch.signature !== 'string') {
    throw new Error('invalid_manifest');
  }
  const message = Buffer.from(['CaorenCup-Win64', version, patch.bytes, patch.sha256].join('\n'));
  if (!crypto.verify(null, message, publicKey, Buffer.from(patch.signature, 'base64'))) {
    throw new Error('invalid_signature');
  }
  return patch;
}

async function fetchUpdate(manifest, { origin, publicKey }, directory, progress, request = globalThis.fetch) {
  const patch = validateManifest(manifest, publicKey);
  const response = await request(new URL('/downloads/caotai-cup-update.exe', origin), {
    redirect: 'error', cache: 'no-store', credentials: 'omit', signal: AbortSignal.timeout(90000),
  });
  if (response.status !== 200 || !response.body) throw new Error('download_failed');
  const chunks = [];
  let received = 0;
  for await (const part of response.body) {
    received += part.length;
    if (received > patch.bytes) throw new Error('too_large');
    chunks.push(part);
    progress(received / patch.bytes);
  }
  const payload = Buffer.concat(chunks);
  if (received !== patch.bytes || crypto.createHash('sha256').update(payload).digest('hex') !== patch.sha256) {
    throw new Error('invalid_package');
  }
  await fs.mkdir(directory, { recursive: true });
  const target = path.join(directory, 'update-' + crypto.randomUUID() + '.exe');
  const file = await fs.open(target, 'wx', 0o700);
  try {
    try {
      await fs.writeFile(file, payload);
    } finally {
      await file.close();
    }
  } catch (error) {
    await fs.unlink(target).catch(() => {});
    throw error;
  }
  return target;
}

async function launchUpdater(file, installation, pid) {
  const child = spawn(file, ['--update-client', installation, String(pid)], {
    detached: true, windowsHide: true, stdio: 'ignore', shell: false,
  });
  await once(child, 'spawn');
  child.unref();
}

module.exports = { validateManifest, fetchUpdate, launchUpdater };
