'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { guidePath, matchStep, serverActivityGuide } = require('../src/room-tutorial');

test('match tutorial follows the real room and steam state', () => {
  assert.equal(matchStep({}).target, 'enter-room');
  assert.equal(matchStep({ account: true }).target, 'enter-room');
  const room = { account: true, inRoom: true };
  assert.equal(matchStep(room).target, 'onboarding-action');
  const steam = { ...room, steamBound: true };
  assert.equal(matchStep({ ...steam, canJoin: true }).target, 'join-player');
  assert.equal(matchStep({ ...steam, canReady: true }).target, 'ready');
  assert.equal(matchStep(steam).target, null);
  assert.equal(matchStep({ ...steam, canContinue: true }).target, 'phase-page');
  assert.equal(matchStep({ ...steam, canConnect: true, canContinue: true }).target, 'connect');
  assert.equal(matchStep({ ...steam, canConnect: true, canConfirmGameReady: true, connected: false }).target, 'connect');
  assert.equal(matchStep({ ...steam, canConnect: true, canConfirmGameReady: true, connected: true }).target, 'game-ready');
  assert.equal(matchStep({ ...steam, canConnect: true, canConfirmGameReady: false, connected: true }).target, null);
});

test('the renderer opens only by choice and delegates to enabled controls, including collapsed menu entries', () => {
  const nodes = new Map();
  const handlers = {};
  function get(id) {
    if (!nodes.has(id)) {
      const listeners = {};
      const classes = new Set();
      const element = {
        classes,
        hidden: false,
        disabled: false,
        clicks: 0,
        classList: { add: value => classes.add(value), remove: value => classes.delete(value) },
        closest: () => element.hidden || element.insideHiddenPanel ? element : null,
        getClientRects: () => element.notRendered ? [] : [1],
        focus() {},
        scrollIntoView() {},
        setAttribute() {},
        addEventListener: (name, callback) => { listeners[name] = callback; },
        click: () => { element.clicks++; listeners.click?.(); element.onclick?.(); },
      };
      nodes.set(id, element);
    }
    return nodes.get(id);
  }
  const panel = get('desktop-tutorial');
  panel.hidden = true;
  const keys = get('chapter-keys');
  keys.dataset = { tutorialTopic: 'keys' };
  panel.querySelectorAll = () => [keys];
  const file = path.join(__dirname, '../src/room-tutorial.js');
  vm.runInNewContext(fs.readFileSync(file, 'utf8'), { document: {
    getElementById: get,
    addEventListener: (name, callback) => { handlers[name] = callback; },
  } });

  handlers['caoren-tutorial-state']({ detail: {
    account: true, inRoom: true, steamBound: true, connected: true, canConfirmGameReady: true,
  } });
  const confirm = get('game-ready');
  assert.equal(panel.hidden, true);
  assert.equal(confirm.clicks, 0);
  get('tutorial-start').click();
  assert.equal(panel.hidden, false);
  assert.equal(confirm.classes.has('tutorial-focus'), true);
  assert.equal(confirm.clicks, 0);

  const keyButton = get('keybinds-open');
  const action = get('tutorial-action');
  keyButton.insideHiddenPanel = true;
  keys.click();
  assert.equal(action.hidden, true);
  action.click();
  assert.equal(keyButton.clicks, 0);

  keyButton.insideHiddenPanel = false;
  keyButton.notRendered = true;
  keys.click();
  assert.equal(action.hidden, false);
  assert.equal(get('account-toggle').classes.has('tutorial-focus'), true);
  action.click();
  assert.equal(keyButton.clicks, 1);

  keyButton.notRendered = false;
  keyButton.disabled = true;
  keys.click();
  assert.equal(action.hidden, false);
  assert.equal(action.disabled, true);
  action.click();
  assert.equal(keyButton.clicks, 1);

  keyButton.disabled = false;
  keys.click();
  action.click();
  assert.equal(keyButton.clicks, 2);
  get('tutorial-close').click();
  assert.equal(panel.hidden, true);
  assert.equal(keyButton.classes.has('tutorial-focus'), false);
});

test('an independently running mode has its own guide without replacing the room mode', () => {
  const status = (modeId, phase, online = true) => ({ online, serverActivity: { modeId, phase } });
  assert.deepEqual(serverActivityGuide(status('deathmatch', 'waiting'), 'competitive'),
    { modeId: 'deathmatch', title: '服内：自由死斗 · 指引' });
  assert.deepEqual(serverActivityGuide(status('warmup', 'waiting'), 'random'),
    { modeId: 'warmup', title: '服内：无限热身 · 指引' });
  assert.equal(serverActivityGuide(status('competitive', 'live'), 'competitive'), null);
  assert.equal(serverActivityGuide(status('warmup', 'waiting', false), 'competitive'), null);
  assert.equal(serverActivityGuide(status('deathmatch', 'live'), 'competitive'), null);
  assert.equal(serverActivityGuide(status('https://example.net/', 'live'), 'competitive'), null);
});

test('only known mode names can affect the handbook anchor', () => {
  assert.equal(guidePath('ability'), '/rules.html#guide-ability');
  assert.equal(guidePath('undercover'), '/rules.html#guide-undercover');
  assert.equal(guidePath('deathmatch'), '/rules.html#guide-deathmatch');
  assert.equal(guidePath(undefined), '/rules.html');
  assert.equal(guidePath('https://example.net'), '/rules.html');
});
