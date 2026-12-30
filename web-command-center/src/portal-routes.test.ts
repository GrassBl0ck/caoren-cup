import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import os from 'node:os';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { once } from 'node:events';
import type { AddressInfo } from 'node:net';
import express from 'express';
import { registerBoardPages } from './portal-routes';
import { desktopVersion, webPlayersEnabled } from './web-player-access';

test('pausing browser play removes public entry points and rejects old sessions without breaking the desktop or downloads', async t => {
    const previous = process.env.CAOREN_WEB_PLAYERS;
    t.after(() => {
        if (previous === undefined) delete process.env.CAOREN_WEB_PLAYERS;
        else process.env.CAOREN_WEB_PLAYERS = previous;
    });
    process.env.CAOREN_WEB_PLAYERS = '0';
    const app = express();
    const pagesDirectory = path.resolve(__dirname, '..', 'pages');
    const fixture = path.join(pagesDirectory, 'profile.html');
    registerBoardPages(app, {
        service: { getLoginAccount: () => ({ enabled: true, updatedAt: 1 }), getIdentity: () => ({}) } as any,
        sessions: { use: async () => ({ identityId: 'fixture', accountUpdatedAt: 1 }) } as any,
        pagesDirectory, installerPath: fixture, incrementalUpdatePath: fixture, installerVersion: '2.8.11',
    });
    app.use(express.static(path.join(pagesDirectory, '../public')));
    app.use((_req, res) => res.sendStatus(204));
    const server = app.listen(0, '127.0.0.1');
    await once(server, 'listening');
    t.after(() => { server.closeAllConnections(); server.close(); });
    const origin = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const request = (route: string, headers = {}, method = 'GET') => fetch(origin + route, {
        method, headers: { cookie: 'caoren_player_center=fixture', ...headers }, redirect: 'manual',
    });
    const desktop = { 'user-agent': 'Electron/45 CaotaiCupDesktopClient/2.8.11' };
    assert.equal(webPlayersEnabled(), false);
    assert.equal(desktopVersion(desktop), '2.8.11');
    for (const route of ['/', '/index.html?next=room']) {
        const html = await (await request(route)).text();
        assert.match(html, /下载 Windows 客户端/);
        assert.match(html, /使用指引/);
        assert.match(html, /隐私说明/);
        assert.match(html, /\/desktop-update/);
        assert.doesNotMatch(html, /登录|网页端|steam:\/\/|\/room|\/login|portal\.js|复制连接|\/skins/i);
    }
    for (const route of ['/login?next=cs', '/cs.html', '/room/', '/phase', '/skins', '/profile', '/%69ndex.html',
        '/admin', '/api/steam-auth/web/start', '/api/steam-auth/callback']) {
        const res = await request(route);
        assert.equal(res.status, 303, route);
        assert.equal(res.headers.get('location'), '/');
    }
    for (const route of ['/api/player-center/me', '/api/player-center/room', '/api/player-center/match/archive',
        '/api/desktop-auth/account-login', '/api/account-auth/login', '/api/account-auth/register', '/api/mc/info']) {
        assert.equal((await request(route, {}, 'POST')).status, 403, route);
    }
    assert.equal((await request('/api/player-center/me')).status, 403);
    assert.equal((await request('/api/account-auth/game-login', desktop, 'POST')).status, 403);
    assert.equal((await request('/api/player-center/me', { 'x-caoren-desktop-version': '2.8.11' })).status, 204);
    assert.equal((await request('/api/plugin/heartbeat', {}, 'POST')).status, 204);
    for (const path of ['/rules.html', '/privacy.html', '/api/public/desktop-installer', '/desktop-update',
        '/downloads/caotai-cup-update.exe', '/downloads/caotai-cup-setup.msi']) {
        assert.equal((await request(path)).status, 200, path);
    }
    const login = await (await request('/', desktop)).text();
    assert.match(login, /id="login-form"/);
    assert.doesNotMatch(login, /id="game-login|id="steam-login/);
    const profile = await (await request('/profile', desktop)).text();
    assert.doesNotMatch(profile, /browser-room-link/);
    assert.equal((await request('/cs?desktopHost=1', desktop)).status, 200);
    process.env.CAOREN_WEB_PLAYERS = '1';
    assert.match(await (await request('/')).text(), /使用网页端/);
    assert.match(await (await request('/login')).text(), /game-login-form/);
    assert.equal((await request('/room')).status, 200);
});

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
    const desktop = { 'User-Agent': 'Electron/31.0 CaotaiCupDesktopClient/2.2.4' };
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
    const originalVersion = process.env.MC_SERVER_VERSION;
    try {
        delete process.env.MC_SERVER_ADDRESS;
        const unconfigured = await get('/api/mc/info', signedIn);
        assert.equal(unconfigured.status, 503);
        assert.equal((await unconfigured.json()).error, 'mc_address_unconfigured');
        process.env.MC_SERVER_ADDRESS = 'mc.example.org:25572';
        delete process.env.MC_SERVER_VERSION;
        const info = await (await get('/api/mc/info', signedIn)).json();
        assert.equal(info.serverAddress, 'mc.example.org:25572');
        assert.equal(info.version, '26.4.1');
        process.env.MC_SERVER_VERSION = '26.3';
        assert.equal((await (await get('/api/mc/info', signedIn)).json()).version, '26.3');
    } finally {
        if (originalVersion === undefined) delete process.env.MC_SERVER_VERSION;
        else process.env.MC_SERVER_VERSION = originalVersion;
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
    for (const path of ['/admin', '/admin.html']) {
        const response = await get(path, desktop);
        assert.equal(response.status, 303);
        assert.equal(response.headers.get('location'), '/');
    }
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

test('empty downloads stay unavailable until the files are restored', async t => {
    const folder = await mkdtemp(path.join(os.tmpdir(), 'caotai-empty-'));
    t.after(() => rm(folder, { recursive: true, force: true }));
    const installerPath = path.join(folder, 'fixture.msi');
    const incrementalUpdatePath = path.join(folder, 'fixture.exe');
    const app = express();
    registerBoardPages(app, {
        service: {} as any, sessions: {} as any, pagesDirectory: path.resolve(__dirname, '..', 'pages'),
        installerPath, incrementalUpdatePath,
    });
    const server = app.listen(0, '127.0.0.1');
    await once(server, 'listening');
    t.after(() => new Promise<void>(resolve => server.close(() => resolve())));
    const base = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const get = (url: string) => fetch(base + url, { redirect: 'manual' });
    const setup = '/downloads/caotai-cup-setup.msi';
    const update = '/downloads/caotai-cup-update.exe';
    await Promise.all([writeFile(installerPath, ''), writeFile(incrementalUpdatePath, '')]);
    const info = await (await get('/api/public/desktop-installer')).json();
    assert.deepEqual(info, { version: null, downloadAvailable: false, incrementalAvailable: false });
    assert.doesNotMatch(await (await get('/')).text(), /href="\/downloads\/|href="\/desktop-update"/);
    assert.equal((await get(setup)).status, 404);
    assert.equal((await get(update)).status, 404);
    await rm(installerPath);
    const missing = await get('/desktop-update');
    assert.match(missing.headers.get('content-type') || '', /^text\/html/);
    const retry = await missing.text();
    assert.match(retry, /稍后刷新重试/);
    assert.match(retry, /href="\/desktop-update"/);
    assert.doesNotMatch(retry, /href="\/downloads\/|\{\{/);
    await writeFile(installerPath, 'installer');
    assert.match(await (await get('/desktop-update')).text(), /caotai-cup-setup\.msi/);
    assert.equal(await (await get(setup)).text(), 'installer');
    await writeFile(incrementalUpdatePath, 'update');
    assert.equal(await (await get(update)).text(), 'update');
    assert.match(await (await get('/desktop-update')).text(), /caotai-cup-update\.exe/);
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
    assert.equal(await (await get('/downloads/caoren-cup-update.exe')).text(), 'test patch');
    assert.match(await (await get('/')).text(), /href="\/desktop-update"/);
    const page = await (await get('/desktop-update')).text();
    assert.match(page, /href="\/downloads\/caotai-cup-update\.exe"/);
    assert.match(page, /草台杯客户端更新 · v2\.8\.2/);
    assert.doesNotMatch(page, /需要更新|\{\{/);
    await rm(installerPath);
    const mirrored = await (await get('/')).text();
    assert.match(mirrored, /https:\/\/files\.example\.org\/caotai\/2\.8\.2\/setup\.msi/);
    assert.doesNotMatch(mirrored, /暂不可用|\{\{|MiB/);
    const metadata = await (await get('/api/public/desktop-installer')).json();
    assert.equal(metadata.downloadAvailable, true);
    assert.equal(metadata.version, '2.8.2');
    await rm(incrementalUpdatePath);
    assert.match(await (await get('/desktop-update')).text(), /https:\/\/files\.example\.org\/caotai\/2\.8\.2\/setup\.msi/);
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
