'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

function snippet(file, start, end) {
  const source = fs.readFileSync(path.resolve(__dirname, '../src', file), 'utf8');
  const from = source.indexOf(start);
  const to = source.indexOf(end, from);
  assert.ok(from >= 0 && to > from);
  return source.slice(from, to);
}

test('room shortcut opens only the current host’s loaded entertainment mode', () => {
  const code = snippet('room.js', 'const canOpenPresets =', 'settings.inert = busy');
  const calls = [];
  for (const [mode, hosting, available, expected] of [
    ['random', true, true, true], ['chaos', true, true, true],
    ['chaos', false, true, false], ['random', true, false, false], ['rush', true, true, false],
  ]) {
    const button = {};
    const state = { sessionId: 'one', phase: 'Lobby', matchOptions: { gameModeId: mode } };
    const room = { state, hosting };
    vm.runInNewContext(code, {
      room, state, changeMode: hosting, busy: false, currentMode: { available }, selectedModeId: mode,
      scope: 'host', byId: () => button, setVisible: (_, value) => { button.hidden = !value; },
      desktop: { openRoomPage: (...args) => calls.push(args) },
    });
    assert.equal(button.hidden, !expected);
    button.onclick();
    room.state = { ...state, sessionId: 'other' };
    button.onclick();
  }
  assert.deepEqual(calls, [['host', 'presets'], ['host', 'presets']]);
});

for (const file of ['../src/entertainment-settings.js', '../../web-command-center/public/js/entertainment-settings.js']) {
  test('recovery only offers a confirmed reset and discards stale dialogs: ' + file, () => {
    function element(tag) {
      return {
        tag, children: [], dataset: {}, setAttribute() {},
        append(...children) { this.children.push(...children); },
        replaceChildren() { this.children = []; },
        querySelector() { return this.children.find(child => child.tag === 'dialog' && child.open); },
        showModal() { this.open = true; },
        close() { this.open = false; },
      };
    }
    const window = {};
    vm.runInNewContext(fs.readFileSync(path.resolve(__dirname, file), 'utf8'), {
      window, document: { createElement: element },
    });
    const saves = [];
    const root = element('div');
    const sync = version => window.CaorenSettings.sync(root, 'chaos', {}, (...args) => saves.push(args), 'room', version, true);
    const open = () => {
      const buttons = root.children.filter(child => child.tag === 'button');
      assert.deepEqual(buttons.map(b => b.textContent), ['恢复服主配置']);
      buttons[0].onclick();
      const dialog = root.querySelector();
      assert.match(dialog.children[1].children[0].textContent, /保留损坏文件的备份/);
      return dialog.children[2].children;
    };
    sync('old');
    open()[0].onclick();
    const confirmOld = open()[1];
    sync('new');
    confirmOld.onclick();
    assert.deepEqual(saves, []);
    const confirm = open()[1];
    confirm.onclick();
    confirm.onclick();
    assert.deepEqual(saves, [[undefined, true]]);
  });
}

test('the preset destination survives both host creation and reuse', () => {
  const code = snippet('main.js', 'function openRoleWindow(', 'async function openCommandCenterSubwindow(');
  const sent = [];
  const host = {
    webContents: {
      ipc: { on() {} }, isLoadingMainFrame: () => false,
      send: (...args) => sent.push(args),
    },
    once() {}, focus() {}, isDestroyed: () => false,
    loadURL: url => { sent.push(url); return Promise.resolve(); },
  };
  const ctx = vm.createContext({
    roleWindows: new Map(), popups: { create: () => host }, mainWindow: {},
    commandCenterUrl: 'https://cup.test', URL,
  });
  vm.runInContext(code, ctx);
  ctx.openRoleWindow('host', 'presets', 'host');
  ctx.openRoleWindow('host', 'presets', 'host');
  assert.deepEqual(sent, ['https://cup.test/cs?desktopHost=1#presets', ['caoren:popup:admin-section', 'presets']]);
});

test('new and existing host windows wait for a confirmed seat, then open presets in setup', () => {
  const code = snippet('preload.js', 'let requested = location.hash', 'const updates = page');
  const calls = [];
  const controls = {
    classList: { contains: () => false },
    querySelectorAll: () => ['overview', 'setup'].map(adminView => ({
      dataset: { adminView }, click: () => calls.push(adminView), getAttribute: () => 'setup-panel',
    })),
  };
  let update, select;
  vm.runInNewContext('{' + code, {
    controls, location: { hash: '#presets' }, window: { addEventListener() {} },
    document: { getElementById: () => null },
    byId: id => ({ click: () => calls.push(id) }),
    MutationObserver: class { constructor(callback) { update = callback; } observe() {} },
    ipcRenderer: { on: (_, callback) => { select = callback; } },
  });
  assert.deepEqual(calls, []);
  controls.classList.contains = () => true;
  update();
  update();
  select({}, 'presets');
  select({}, 'overview');
  assert.deepEqual(calls, ['setup', 'open-entertainment-presets', 'setup', 'open-entertainment-presets', 'overview']);
});
