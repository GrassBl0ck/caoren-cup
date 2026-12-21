'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createRequire } = require('node:module');
const test = require('node:test');
const vm = require('node:vm');

const file = path.resolve(__dirname, '../src/main.js');

function startup({ choices = [], managed = false, failDownloads = 0 } = {}) {
  let ready, completeCheck, pendingStatus, quits = 0;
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
    session: { defaultSession: { setPermissionCheckHandler() {}, setPermissionRequestHandler() {} } },
  };
  const mocks = {
    electron,
    'node:fs': { mkdirSync() {} },
    './client-config': { resolveServer: () => ({ origin: 'https://cup.example.org', managed, profile: ['fixture'] }) },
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
    './login-preferences': { registerLoginPreferences() {} },
    './windows-steam': { inspectWindowsSteam: async () => ({ ok: false, reason: 'steam_not_signed_in' }) },
  };
  const context = {
    __dirname: path.dirname(file), process, URL, AbortSignal, AbortController,
    require: name => mocks[name] ?? createRequire(file)(name),
    fetch: () => new Promise(resolve => {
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
