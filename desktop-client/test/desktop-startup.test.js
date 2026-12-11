'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createRequire } = require('node:module');
const test = require('node:test');
const vm = require('node:vm');

const file = path.resolve(__dirname, '../src/main.js');

function startup() {
  let ready, completeCheck, pendingStatus, quits = 0;
  const navigations = [], windows = [], handlers = new Map();
  const app = {
    whenReady: () => ({ then(callback) { ready = callback; } }),
    getVersion: () => '2.8.2', getPath: () => 'fixture',
    on() {}, commandLine: { appendSwitch() {} }, setAppUserModelId() {},
    quit: () => { quits++; },
  };
  class BrowserWindow {
    constructor() {
      windows.push(this);
      this.webContents = {
        getUserAgent: () => 'Fixture',
        setUserAgent() {}, setWindowOpenHandler() {}, on() {},
      };
    }
    isDestroyed() { return false; }
    async loadURL(url) { navigations.push(url); }
  }
  const electron = {
    app, BrowserWindow,
    ipcMain: { on() {}, handle(name, handler) { handlers.set(name, handler); } },
    screen: { getPrimaryDisplay: () => ({ workArea: { width: 1280, height: 800 } }) },
    dialog: { showMessageBox: async () => ({ response: 1 }) },
    protocol: { registerSchemesAsPrivileged() {} },
    session: { defaultSession: { setPermissionCheckHandler() {}, setPermissionRequestHandler() {} } },
  };
  const mocks = {
    electron,
    './client-config': { readServerOrigin: () => 'https://caorencup.icu' },
    './popup-windows': { createPopupManager: () => ({}), noticePage: () => 'data:text/html,checking' },
    './local-images': { installLocalImages() {} },
    './login-preferences': { registerLoginPreferences() {} },
    './windows-steam': { inspectWindowsSteam: async () => ({ ok: false, reason: 'steam_not_signed_in' }) },
  };
  const context = {
    __dirname: path.dirname(file), process, URL, AbortSignal,
    require: name => mocks[name] ?? createRequire(file)(name),
    fetch: () => new Promise(resolve => { completeCheck = resolve; }),
    setTimeout(callback) { pendingStatus = callback; return 1; },
    clearTimeout() { pendingStatus = undefined; },
  };
  vm.runInNewContext(fs.readFileSync(file, 'utf8'), context);
  return {
    launch: () => ready(), showPending: () => pendingStatus(), windows, navigations, handlers,
    setMinimum: minimumVersion => completeCheck({ ok: true, json: async () => ({ minimumVersion }) }),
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
  const mainFrame = { url: 'https://caorencup.icu/cs' };
  const sender = { mainFrame, isDestroyed: () => false };
  const embedded = { url: mainFrame.url, parent: mainFrame };
  await assert.rejects(handler({ sender, senderFrame: embedded }), /IPC_SOURCE_NOT_ALLOWED/);
  assert.equal((await handler({ sender, senderFrame: mainFrame })).reason, 'steam_not_signed_in');
});
