import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import os from 'node:os';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { once } from 'node:events';
import type { AddressInfo } from 'node:net';
import express from 'express';
import { registerBoardPages } from './portal-routes';

test('public downloads and existing desktop pages share URLs without sharing presentation or authority', async (t) => {
    const folder = await mkdtemp(path.join(os.tmpdir(), 'caotai-download-'));
    const installerPath = path.join(folder, 'fixture.msi');
    const bytes = Buffer.alloc(1024 * 1024, 42);
    await writeFile(installerPath, bytes);
    const app = express();
    registerBoardPages(app, {
        service: { getLoginAccount: () => ({ enabled: true, updatedAt: 1 }), getIdentity: () => ({}) } as any,
        sessions: { use: async (token: string) => token === 'fixture' ? { identityId: 'player', accountUpdatedAt: 1 } : null } as any,
        pagesDirectory: path.resolve(__dirname, '..', 'pages'),
        installerPath,
        installerVersion: '2.10.0',
    });
    const server = app.listen(0, '127.0.0.1');
    t.after(async () => { await new Promise<void>(resolve => server.close(() => resolve())); await rm(folder, { recursive: true }); });
    await once(server, 'listening');
    const origin = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const desktop = { 'User-Agent': 'Electron/31.0 CaorenCupDesktopClient/2.2.4' };
    const get = (url: string, headers: Record<string, string> = {}) => fetch(origin + url, { headers, redirect: 'manual' });
    for (const url of ['/', '/index.html', '/?next=cs']) {
        const browser = await get(url);
        assert.equal(browser.status, 200);
        const html = await browser.text();
        assert.match(html, /下载 Windows 客户端/);
        assert.match(html, /1\.0 MiB/);
        assert.match(html, /客户端 v2\.10\.0/);
        assert.doesNotMatch(html, /href="\/desktop-update"/);
        assert.doesNotMatch(html, /login-form|board-picker/);
        const client = await get(url, desktop);
        assert.match(await client.text(), /id="login-form"/);
        for (const response of [browser, client]) {
            assert.match(response.headers.get('vary') || '', /User-Agent/i);
            assert.match(response.headers.get('cache-control') || '', /no-store/);
        }
    }
    for (const name of ['mc', 'admin']) {
        for (const suffix of ['', '/', '.html', '.html/?next=cs']) {
            const response = await get('/' + name + suffix, { Cookie: 'caoren_player_center=fixture' });
            assert.equal(response.status, 303);
            assert.equal(response.headers.get('location'), '/');
        }
    }
    for (const name of ['profile', 'cs']) {
        const guest = await get('/' + name, desktop);
        assert.equal(guest.status, 303);
        assert.equal(guest.headers.get('location'), '/?next=' + name);
        assert.match(await (await get('/' + name, { ...desktop, Cookie: 'caoren_player_center=fixture' })).text(),
            new RegExp('data-page="' + name + '"'));
    }
    for (const view of ['skins', 'updates']) {
        assert.equal((await get('/cs?desktopView=' + view, desktop)).headers.get('location'), '/?next=cs-' + view);
        assert.equal((await get('/cs?desktopView=' + view, desktop)).status, 303);
    }
    assert.equal((await get('/cs?desktopView=https://other.invalid', desktop)).headers.get('location'), '/?next=cs');
    const signedIn = { Cookie: 'caoren_player_center=fixture' };
    const originalAddress = process.env.MC_SERVER_ADDRESS;
    try {
        delete process.env.MC_SERVER_ADDRESS;
        const unconfigured = await get('/api/mc/info', signedIn);
        assert.equal(unconfigured.status, 503);
        assert.equal((await unconfigured.json()).error, 'mc_address_unconfigured');
        process.env.MC_SERVER_ADDRESS = 'mc.example.org:25572';
        assert.equal((await (await get('/api/mc/info', signedIn)).json()).serverAddress, 'mc.example.org:25572');
    } finally {
        if (originalAddress === undefined) delete process.env.MC_SERVER_ADDRESS;
        else process.env.MC_SERVER_ADDRESS = originalAddress;
    }
    for (const page of ['room', 'phase', 'skins', 'profile']) {
        assert.equal((await get('/' + page)).headers.get('location'), '/login?next=' + page);
        const response = await get('/' + page, signedIn);
        assert.equal(response.status, 200);
        assert.match(await response.text(), page === 'room' ? /id="steam"/ : page === 'profile' ? /id="account-settings"/ : /id="player-center-home"/);
    }
    assert.equal((await get('/cs.html', signedIn)).headers.get('location'), '/room');
    assert.match(await (await get('/login?next=room')).text(), /id="login-form"/);
    assert.match(await (await get('/rules')).text(), /id="rules-join"/);
    const admin = await (await get('/admin.html', desktop)).text();
    assert.match(admin, /<body\b[^>]*data-page="admin"/);
    assert.match(admin, /id="admin-login-password"/);
    assert.doesNotMatch(admin, /id="player-center-login-name"/);
    assert.match(await (await get('/rules.html', desktop)).text(), /id="rules-join"/);
    assert.equal((await get('/mc', desktop)).headers.get('location'), '/');
    const download = await get('/downloads/caotai-cup-setup.msi');
    assert.deepEqual(Buffer.from(await download.arrayBuffer()), bytes);
    const part = await get('/downloads/caotai-cup-setup.msi', { Range: 'bytes=0-15' });
    assert.equal(part.status, 206);
    assert.equal((await part.arrayBuffer()).byteLength, 16);
    assert.match(download.headers.get('content-disposition') || '', /attachment/);
    const info = await get('/api/public/desktop-installer');
    const noPatch = await (await get('/desktop-update')).text();
    assert.match(noPatch, /caotai-cup-setup\.msi/);
    assert.doesNotMatch(noPatch, /caotai-cup-update\.exe/);
    assert.equal(info.status, 200);
    assert.match(info.headers.get('cache-control') || '', /no-store/);
    assert.deepEqual(await info.json(), { version: '2.10.0', downloadAvailable: true });
    await rm(installerPath);
    assert.deepEqual(await (await get('/api/public/desktop-installer')).json(), { version: null, downloadAvailable: false });
    const fallback = await (await get('/')).text();
    assert.match(fallback, /客户端安装包暂不可用/);
    assert.match(fallback, /id="web-entry"/);
});

test('configured installer mirrors are linked directly while an invalid mirror leaves downloads local', async (t) => {
    const folder = await mkdtemp(path.join(os.tmpdir(), 'caotai-mirror-'));
    const installerPath = path.join(folder, 'fixture.msi');
    const incrementalUpdatePath = path.join(folder, 'fixture.exe');
    await Promise.all([writeFile(installerPath, 'test installer'), writeFile(incrementalUpdatePath, 'test patch')]);
    const app = express();
    const mirror = 'https://files.example.org/caotai/2.8.2/setup.msi?a=1&b=2';
    registerBoardPages(app, {
        service: {} as any, sessions: {} as any, pagesDirectory: path.resolve(__dirname, '..', 'pages'),
        installerPath, installerVersion: '2.8.2', installerMirrorUrl: mirror,
        incrementalUpdatePath, incrementalMirrorUrl: 'http://files.example.org/unsigned/patch.exe',
    });
    const server = app.listen(0, '127.0.0.1');
    await once(server, 'listening');
    t.after(async () => { await new Promise<void>(resolve => server.close(() => resolve())); await rm(folder, { recursive: true }); });
    const base = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const get = (route: string) => fetch(base + route, { redirect: 'manual' });
    assert.match(await (await get('/')).text(), /href="https:\/\/files\.example\.org\/caotai\/2\.8\.2\/setup\.msi\?a=1&amp;b=2"/);
    const download = await get('/downloads/caotai-cup-setup.msi');
    assert.equal(download.status, 302);
    assert.equal(download.headers.get('location'), mirror);
    assert.equal(await (await get('/downloads/caotai-cup-update.exe')).text(), 'test patch');
    assert.match(await (await get('/')).text(), /href="\/desktop-update"/);
    const page = await (await get('/desktop-update')).text();
    assert.match(page, /href="\/downloads\/caotai-cup-update\.exe"/);
    assert.match(page, /草台杯客户端更新 · v2\.8\.2/);
    assert.doesNotMatch(page, /需要更新|\{\{/);
});

test('minimum client version blocks old desktop requests but keeps browser access and the small installer', async (t) => {
    const folder = await mkdtemp(path.join(os.tmpdir(), 'caotai-required-update-'));
    const patch = path.join(folder, 'patch.exe');
    await writeFile(patch, 'delta test');
    const app = express();
    registerBoardPages(app, {
        service: {} as any, sessions: { use: async () => null } as any,
        pagesDirectory: path.resolve(__dirname, '..', 'pages'),
        installerPath: path.join(folder, 'missing.msi'), minimumDesktopVersion: '2.8.0', incrementalUpdatePath: patch,
    });
    app.get('/api/player-center/desktop-room/account', (_req, res) => { res.json({ success: true }); });
    const server = app.listen(0, '127.0.0.1');
    await once(server, 'listening');
    t.after(async () => { await new Promise<void>(resolve => server.close(() => resolve())); await rm(folder, { recursive: true }); });
    const base = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const old = { 'User-Agent': 'Mozilla/5.0 caoren-cup-desktop-client/2.7.0 Electron/45.4.1' };
    const newClient = { 'X-Caoren-Desktop-Version': '2.8.0' };
    const get = (route: string, headers: Record<string, string> = {}) => fetch(base + route, { headers, redirect: 'manual' });
    assert.equal((await get('/api/player-center/desktop-room/account', old)).status, 426);
    assert.equal((await get('/api/player-center/desktop-room/account', newClient)).status, 200);
    const notice = await (await get('/api/lobby-announcement', old)).json();
    assert.match(notice.announcement.title, /需要更新/);
    for (const login of ['/', '/cs']) {
        const blocked = await get(login, old);
        assert.equal(blocked.status, 426);
        assert.match(await blocked.text(), /草台杯客户端需要更新/);
    }
    assert.equal((await fetch(base + '/api/player-center/desktop-room/visit', { headers: old, method: 'POST' })).status, 401);
    assert.equal((await get('/room')).headers.get('location'), '/login?next=room');
    assert.equal(await (await get('/downloads/caotai-cup-update.exe', old)).text(), 'delta test');
    assert.equal((await (await get('/api/public/desktop-installer')).json()).incrementalAvailable, true);
});
