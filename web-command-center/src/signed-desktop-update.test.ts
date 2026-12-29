import assert from 'node:assert/strict';
import { createHash, generateKeyPairSync, sign } from 'node:crypto';
import { once } from 'node:events';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import express from 'express';
import { signedDesktopRelease } from './signed-desktop-update';
import { registerBoardPages } from './portal-routes';

test('the updater serves only matching signed metadata and executable; stale cookies do not gate guide assets', async t => {
    const dir = await mkdtemp(path.join(tmpdir(), 'cup-release-'));
    t.after(() => rm(dir, { recursive: true, force: true }));
    const installer = path.join(dir, 'installer.msi');
    const exe = path.join(dir, 'update.exe');
    const manifest = path.join(dir, 'manifest.json');
    const key = path.join(dir, 'public.pem');
    const { privateKey, publicKey } = generateKeyPairSync('ed25519');
    const version = '2.8.8';
    const bytes = Buffer.from('fixture update');
    const sha256 = createHash('sha256').update(bytes).digest('hex');
    const message = Buffer.from(['CaorenCup-Win64', version, bytes.length, sha256].join('\n'));
    const patch = { bytes: bytes.length, sha256, signature: sign(null, message, privateKey).toString('base64') };
    const metadata = { version, minimumVersion: version, patch };
    await Promise.all([
        writeFile(installer, 'fixture'), writeFile(exe, bytes), writeFile(manifest, JSON.stringify(metadata)),
        writeFile(key, publicKey.export({ format: 'pem', type: 'spki' })),
    ]);
    const verify = signedDesktopRelease({ manifest, publicKey: key, executable: exe });
    await verify(version, version);
    await assert.rejects(verify('2.8.9', '2.8.9'), /invalid_update_manifest/);
    await assert.rejects(verify(version, '2.8.7'), /invalid_update_manifest/);
    const app = express();
    registerBoardPages(app, {
        service: {} as any,
        sessions: { use: async () => undefined, revokeCurrent: async () => undefined } as any,
        pagesDirectory: path.resolve(__dirname, '..', 'pages'), installerPath: installer,
        installerVersion: version, minimumDesktopVersion: version, incrementalUpdatePath: exe,
        signedManifestPath: manifest, updatePublicKeyPath: key,
        incrementalMirrorUrl: 'https://example.com/outdated.exe',
    });
    app.use(express.static(path.resolve(__dirname, '..', 'public')));
    const server = app.listen(0, '127.0.0.1');
    t.after(() => new Promise<void>(resolve => server.close(() => resolve())));
    await once(server, 'listening');
    const base = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const get = (url: string, headers?: Record<string, string>) => fetch(base + url, { headers, redirect: 'manual' });
    const route = '/api/public/desktop-installer';
    const download = '/downloads/caotai-cup-update.exe';
    assert.deepEqual(await (await get(route)).json(), { ...metadata, downloadAvailable: true, incrementalAvailable: true });
    const partial = await get(download, { range: 'bytes=0-3' });
    assert.equal(partial.status, 206);
    assert.equal(await partial.text(), 'fixt');
    await writeFile(exe, Buffer.alloc(bytes.length, 1));
    assert.equal((await get(route)).status, 503);
    assert.equal((await get(download)).status, 503);
    assert.doesNotMatch(await (await get('/')).text(), /href="\/desktop-update"/);
    const fallback = await (await get('/desktop-update')).text();
    assert.doesNotMatch(fallback, /caotai-cup-update\.exe|outdated\.exe/);
    assert.match(fallback, /caotai-cup-setup\.msi/);
    await writeFile(exe, bytes);
    assert.match(await (await get('/desktop-update')).text(), /caotai-cup-update\.exe/);
    await writeFile(manifest, JSON.stringify({ ...metadata, patch: { ...patch, signature: 'invalid' } }));
    assert.equal((await get(route)).status, 503);
    await writeFile(manifest, JSON.stringify({ ...metadata, minimumVersion: '2.8.9' }));
    assert.equal((await get(route)).status, 503);
    for (const cookie of ['', 'caoren_player_center=expired']) {
        for (const url of ['/rules', '/rules.html', '/css/app.css', '/css/caoren-2026.css', '/css/client-theme.css',
            '/css/room-icons.css', '/assets/brand.png', '/assets/brand-icon.png', '/assets/beian-police.png',
            '/downloads/caoren-cup-full-rules.pdf']) {
            const response = await get(url, { cookie, 'x-caoren-desktop-version': '2.8.7' });
            assert.equal(response.status, 200, url);
            const body = Buffer.from(await response.arrayBuffer());
            if (url.startsWith('/rules')) assert.match(body.toString(), /caoren-cup-full-rules.pdf/);
            if (url.endsWith('.pdf')) assert.equal(body.subarray(0, 5).toString(), '%PDF-');
            if (url.endsWith('.png')) assert.equal(body.subarray(1, 4).toString(), 'PNG');
            if (url.endsWith('.css')) assert.match(response.headers.get('content-type'), /^text\/css/);
        }
        assert.equal((await get('/profile', { cookie })).status, 303);
    }
});
