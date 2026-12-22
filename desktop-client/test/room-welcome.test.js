'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');
const script = fs.readFileSync(path.join(__dirname, '../src/room-welcome.js'), 'utf8');

async function openClient(storage, steamId) {
  const elements = new Map();
  const get = id => {
    if (!elements.has(id)) elements.set(id, {
      addEventListener(name, fn) { this[name] = fn; },
      querySelector: get,
      showModal() { this.open = true; this.shown = true; },
      close() { this.open = false; },
      click() { this.clicked = true; },
      hidePopover() {}, focus() {}, setAttribute() {},
    });
    return elements.get(id);
  };
  get('welcome-next').disabled = true;
  get('welcome-tour').hidden = true;
  get('tutorial-start').hidden = true;
  const document = {
    body: { inert: true },
    getElementById: get,
    addEventListener(name, fn) { this[name] = fn; },
    removeEventListener(name) { delete this[name]; },
  };
  let time = 0, tick;
  vm.runInNewContext(script, {
    document, window: { caorenDesktop: { inspectSteam: async () => ({ ok: !!steamId, steamId }) } },
    performance: { now: () => time },
    localStorage: {
      ...Object.fromEntries(storage),
      getItem: key => storage.get(key),
      setItem: (key, value) => storage.set(key, value),
    },
    setTimeout() {}, setInterval(fn) { tick = fn; }, clearInterval() { tick = null; },
  });
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(document.body.inert, false);
  return {
    get,
    advance(seconds) {
      for (let i = 0; i < seconds; i++) {
        time += 1000;
        tick?.();
      }
    },
    hide(hidden) { document.hidden = hidden; document.visibilitychange?.(); },
  };
}

test('reading resumes, ignores hidden time and completes without opening the walkthrough', async () => {
  const storage = new Map();
  const first = await openClient(storage, 'one');
  let prevented = false;
  first.get('welcome').cancel({ preventDefault() { prevented = true; } });
  assert.ok(prevented);
  first.advance(45);
  first.hide(true);
  first.advance(150);
  first.hide(false);
  assert.equal(first.get('welcome-next').disabled, true);
  const resumed = await openClient(storage, 'one');
  resumed.advance(74);
  assert.equal(resumed.get('welcome-next').disabled, true);
  resumed.advance(1);
  assert.equal(resumed.get('welcome-next').disabled, false);
  resumed.get('welcome-next').onclick();
  assert.equal(resumed.get('welcome-tour').hidden, true);
  assert.equal(resumed.get('welcome').open, false);
  assert.ok(!resumed.get('tutorial-start').clicked);
  assert.equal(storage.get('caoren:welcome:1:one'), 'done');
  const again = await openClient(storage, 'one');
  assert.ok(!again.get('welcome').shown);
  again.get('review-rules').click();
  assert.equal(again.get('welcome').open, true);
  assert.equal(again.get('welcome-next').disabled, false);
  again.get('welcome-next').onclick();
  assert.equal(again.get('welcome').open, false);
  assert.ok(!again.get('tutorial-start').clicked);
  assert.equal((await openClient(storage, 'two')).get('welcome-next').disabled, true);
});

test('a returning 2.8.13 player never sees a startup flash or another timer when Steam goes offline', async () => {
  const storage = new Map([['caoren:welcome:1:one', 'done']]);
  assert.ok(!(await openClient(storage)).get('welcome').shown);
  assert.ok(!(await openClient(storage, 'one')).get('welcome').shown);
  assert.ok((await openClient(storage, 'two')).get('welcome').open);
});

test('a guest reading carries over only to the first Steam account', async () => {
  const storage = new Map();
  const guest = await openClient(storage);
  guest.advance(120);
  guest.get('welcome-next').onclick();
  assert.ok(!(await openClient(storage)).get('welcome').shown);
  assert.ok(!(await openClient(storage, 'one')).get('welcome').shown);
  assert.ok((await openClient(storage, 'two')).get('welcome').open);
});
