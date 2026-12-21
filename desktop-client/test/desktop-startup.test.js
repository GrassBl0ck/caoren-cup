'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createRequire } = require('node:module');
const test = require('node:test');
const vm = require('node:vm');

const file = path.resolve(__dirname, '../src/main.js');

function startup({ choices = [], managed = false, failDownloads = 0, inspectSteam, onAuth } = {}) {
  let ready, completeCheck, pendingStatus, authClient, quits = 0;
  const navigations = [], windows = [], handlers = new Map();
  const prompts = [], updates = [], external = [];
  const app = {
    whenReady: () => ({ then(callback) { ready = callback; } }),
    getVersion: () => '2.8.2', getPath: () => 'fixture',
    on() {}, setPath() {}, commandLine: { appendSwitch() {} }, setAppUserModelId() {},
    quit: () => { quits++; },
  };
  class BrowserWindow {
    constructor() {
      windows.push(this);
      this.webContents = {
        getURL: () => navigations.at(-1), getUserAgent: () => 'Fixture',
        setUserAgent() {}, setWindowOpenHandler() {}, on() {},
      };
    }
    setTitle() {}
    setProgressBar() {}
    isDestroyed() { return false; }
    async loadURL(url) { navigations.push(url); }
  }
  const electron = {
    app, BrowserWindow,
    ipcMain: { on() {}, handle(name, handler) { handlers.set(name, handler); } },
    screen: { getPrimaryDisplay: () => ({ workArea: { width: 1280, height: 800 } }) },
    dialog: { showMessageBox: async (_win, { buttons }) => {
      prompts.push([...buttons]);
      return { response: choices.shift() ?? 1 };
    } },
    shell: { openExternal: async url => { external.push(url); } },
    protocol: { registerSchemesAsPrivileged() {} },
    session: { defaultSession: { webRequest: { onBeforeSendHeaders() {} }, setPermissionCheckHandler() {}, setPermissionRequestHandler() {} } },
  };
  const mocks = {
    electron,
    'node:fs': { mkdirSync() {} },
    './client-config': { ...createRequire(file)('./client-config'), resolveServer: () => ({ origin: 'https://cup.example.org', managed, profile: ['fixture'] }) },
    './auto-update': {
      async fetchUpdate() {
        updates.push('download');
        if (failDownloads-- > 0) throw new Error('failed');
        return 'verified-file';
      },
      async launchUpdater(file) { updates.push(file); },
    },
    './popup-windows': { createPopupManager: () => ({}), noticePage: () => 'data:text/html,checking' },
    './local-images': { installLocalImages() {} },
    './login-preferences': { registerLoginPreferences(options) { authClient = options.authClient; } },
    './windows-steam': { inspectWindowsSteam: inspectSteam || (async () => ({ ok: false, reason: 'steam_not_signed_in' })) },
    './workshop-maps': { WorkshopMaps: class { async prepareOfficialResources() { return { ok: true }; } } },
  };
  const context = {
    __dirname: path.dirname(file), process, URL, AbortSignal, AbortController,
    require: name => mocks[name] ?? createRequire(file)(name),
    fetch: (url, options) => new Promise(resolve => {
      assert.equal(options.redirect, 'error');
      assert.equal(options.headers['X-Caoren-Desktop-Version'], '2.8.2');
      if (onAuth && new URL(url).pathname !== '/api/public/desktop-installer') {
        resolve(onAuth(url, options));
        return;
      }
      if (completeCheck) resolve(completeCheck);
      else completeCheck = resolve;
    }),
    setTimeout(callback) { pendingStatus = callback; return 1; },
    clearTimeout() { pendingStatus = undefined; },
  };
  vm.runInNewContext(fs.readFileSync(file, 'utf8'), context);
  return {
    launch: () => ready(), showPending: () => pendingStatus(), windows, navigations, handlers,
    prompts, updates, external,
    get authClient() { return authClient; },
    setMinimum(minimumVersion) {
      const response = { ok: true, json: async () => ({ minimumVersion, version: minimumVersion, incrementalAvailable: true }) };
      completeCheck(response);
      completeCheck = response;
    },
    quitCount: () => quits,
  };
}

test('startup can paint a local status before the network check but the room waits for approval', async () => {
  const client = startup();
  const launched = client.launch();
  assert.equal(client.windows.length, 1);
  assert.deepEqual(client.navigations, []);
  client.showPending();
  assert.deepEqual(client.navigations, ['data:text/html,checking']);
  client.setMinimum('2.8.1');
  await launched;
  assert.match(client.navigations.at(-1), /^file:\/\/.*\/room\.html$/);
  assert.equal(client.quitCount(), 0);
});

test('a required update still blocks the room and privileged IPC initialization', async () => {
  const client = startup();
  const launched = client.launch();
  client.showPending();
  client.setMinimum('2.8.3');
  await launched;
  assert.deepEqual(client.navigations, ['data:text/html,checking']);
  assert.equal(client.quitCount(), 1);
  assert.equal(client.handlers.size, 0);
});

test('desktop account login uses the configured site and a versioned Node request', async () => {
  const checked = [];
  const client = startup({ onAuth(url, options) {
    checked.push([url, options.headers['X-Caoren-Desktop-Version'], options.redirect]);
    return Response.json({ success: true, sessionBootstrapTicket: 'fixture' });
  } });
  const launched = client.launch();
  client.setMinimum('2.8.1');
  await launched;
  const senderFrame = { url: 'https://cup.example.org/' };
  const result = await client.handlers.get('caoren:player-center:account-login')(
    { senderFrame, sender: { mainFrame: senderFrame, isDestroyed: () => false } }, { email: 'test@example.org', password: 'fixture' });
  assert.equal(result.ok, true);
  assert.deepEqual(checked, [['https://cup.example.org/api/account-auth/login', '2.8.2', 'error']]);
});

test('remembered-device authentication, rotation and logout send the version and keep their own credentials', async () => {
  const seen = [];
  const client = startup({ onAuth(url, options) {
    seen.push([new URL(url).pathname, options.headers.Authorization, options.headers['X-Caoren-Desktop-Version']]);
    return Response.json({ success: true, rotation: { rawToken: 'next' }, sessionBootstrapTicket: 'fixture' });
  } });
  const launched = client.launch();
  client.setMinimum('2.8.1');
  await launched;
  let credential = { deviceId: 'fixture', deviceToken: 'first' };
  client.authClient.credentialStore = {
    load: () => ({ ok: true, credential }),
    save: value => { credential = value; return { ok: true }; },
    clear: () => ({ ok: true }),
  };
  assert.equal((await client.authClient.authenticateDevice()).ok, true);
  assert.equal((await client.authClient.logoutDevice()).ok, true);
  assert.deepEqual(seen, [
    ['/api/desktop-auth/login', 'Bearer first', '2.8.2'],
    ['/api/desktop-auth/rotation/confirm', 'Bearer next', '2.8.2'],
    ['/api/desktop-auth/logout', 'Bearer next', '2.8.2'],
  ]);
});

test('a same-origin embedded frame is not trusted for desktop IPC', async () => {
  const client = startup();
  const launched = client.launch();
  client.setMinimum('2.8.1');
  await launched;
  const handler = client.handlers.get('caoren:steam:status');
  const mainFrame = { url: 'https://cup.example.org/cs' };
  const sender = { mainFrame, isDestroyed: () => false };
  const embedded = { url: mainFrame.url, parent: mainFrame };
  await assert.rejects(handler({ sender, senderFrame: embedded }), /IPC_SOURCE_NOT_ALLOWED/);
  assert.equal((await handler({ sender, senderFrame: mainFrame })).reason, 'steam_not_signed_in');
});

test('only the local home page can request quick play and it uses a public request without cookies', async () => {
  const client = startup();
  const launched = client.launch();
  client.setMinimum('2.8.1');
  await launched;
  const handler = client.handlers.get('caoren:game:connect');
  const sender = client.windows[0].webContents;
  const requests = [];
  Object.assign(sender, {
    isDestroyed: () => false, once() {}, removeListener() {},
    session: { async fetch(url, options) {
      requests.push([url, options.credentials, options.redirect, options.cache]);
      return { ok: true, json: async () => ({ success: true, online: false }) };
    } },
  });
  const request = () => handler({ sender, senderFrame: sender.mainFrame }, { casual: true, connectUrl: 'steam://connect/ignored' });
  sender.mainFrame = { parent: null, url: 'https://cup.example.org/cs' };
  await assert.rejects(request(), /IPC_SOURCE_NOT_ALLOWED/);
  sender.mainFrame = { parent: null, url: client.navigations.at(-1) };
  assert.equal((await request()).reason, 'server_offline');
  assert.deepEqual(requests, [['https://cup.example.org/api/public/server-status', 'omit', 'error', 'no-store']]);
  assert.deepEqual(client.external, []);
});

test('only a signed-in local player prepares the current Steam account before dispatch', async () => {
  const id = '76561198000000001';
  const current = id;
  let account;
  let failed = false;
  const client = startup({ inspectSteam: async () => ({ ok: true, running: true, steamId: current }) });
  const launched = client.launch();
  client.setMinimum('2.8.1');
  await launched;
  const sender = client.windows[0].webContents;
  const handler = client.handlers.get('caoren:game:connect');
  const calls = [];
  const url = 'steam://connect/192.0.2.1:39841';
  Object.assign(sender, {
    isDestroyed: () => false, once() {}, removeListener() {},
    mainFrame: { parent: null, url: client.navigations.at(-1) },
    session: { async fetch(endpoint, options) {
      calls.push({ endpoint, options, opened: client.external.length });
      if (endpoint.endsWith('/server-status')) {
        return Response.json({ success: true, online: true, joinAllowed: true, connectUrl: url });
      }
      if (endpoint.endsWith('/account')) return Response.json(account);
      if (failed) throw Error('old site');
      return Response.json({ success: true, pending: true });
    } },
  });
  const play = payload => handler({ sender, senderFrame: sender.mainFrame }, payload);
  const start = { casual: true, identityId: 'player', steamId: '76561198000000002' };
  const prepared = () => calls.filter(c => c.endpoint.endsWith('/prepare-play'));
  await play({ casual: true });
  assert.deepEqual(client.external, [url]);
  assert.ok(calls.every(c => c.options.credentials === 'omit'));
  for (const info of [{ identityId: 'other', boundSteamIds: [id] },
    { identityId: 'player', boundSteamIds: [] }, { identityId: 'player', boundSteamIds: ['76561198000000002'] }]) {
    account = { success: true, ...info };
    assert.equal((await play(start)).ok, true);
  }
  assert.equal(prepared().length, 0);
  account = { identityId: 'player', success: true, boundSteamIds: [id] };
  await play(start);
  const [first] = prepared();
  assert.equal(first.endpoint, 'https://cup.example.org/api/player-center/steam-binding/prepare-play');
  assert.equal(first.opened, 4);
  assert.equal(first.options.method, 'POST');
  assert.equal(first.options.credentials, 'include');
  assert.equal(first.options.redirect, 'error');
  assert.equal(first.options.headers['X-Caoren-Desktop-Version'], '2.8.2');
  assert.equal(first.options.headers['content-type'], 'application/json');
  assert.deepEqual(JSON.parse(first.options.body), { steamId: id, identityId: 'player' });
  account = { identityId: 'player', success: true, boundSteamIds: [], pendingProfileSteamId: id };
  await play(start);
  failed = true;
  const room = { connectUrl: url, expectedSteamId: id, identityId: 'player' };
  assert.equal((await play(room)).ok, true, 'link service failure cannot block the game');
  assert.equal(prepared().length, 3);
  assert.equal(client.external.length, 7);
  sender.mainFrame = { parent: null, url: 'https://cup.example.org/cs' };
  await play(room);
  assert.equal(prepared().length, 3);
});

test('managed client retries a failed update in the app, never exposing the room or opening a browser', async () => {
  const client = startup({ managed: true, choices: [0, 0], failDownloads: 1 });
  const launched = client.launch();
  client.setMinimum('2.8.9');
  await launched;
  assert.deepEqual(client.prompts, [['更新', '退出'], ['重试', '退出']]);
  assert.deepEqual(client.updates, ['download', 'download', 'verified-file']);
  assert.deepEqual(client.external, []);
  assert.equal(client.quitCount(), 1);
  assert.equal(client.handlers.size, 0);
});

test('exit skips a managed update and self-hosted downloads stay outside the installer', async () => {
  for (const managed of [true, false]) {
    const client = startup({ managed, choices: [managed ? 1 : 0] });
    const launched = client.launch();
    client.setMinimum('2.8.9');
    await launched;
    assert.deepEqual(client.external, managed ? [] : ['https://cup.example.org/downloads/caotai-cup-update.exe']);
    assert.deepEqual(client.updates, []);
    assert.equal(client.quitCount(), 1);
    assert.equal(client.handlers.size, 0);
  }
});
