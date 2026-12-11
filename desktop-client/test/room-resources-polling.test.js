'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

const code = fs.readFileSync(path.resolve(__dirname, '../src/room-resources.js'), 'utf8');

test('workshop status polls slowly when idle and stops on close', async () => {
  let state = 'available';
  let next;
  const elements = new Map();
  function node() {
    return { open: false, append() {}, setAttribute() {},
      addEventListener(event, callback) { this[event] = callback; },
      showModal() { this.open = true; },
    };
  }
  function get(id) {
    if (!elements.has(id)) elements.set(id, node());
    return elements.get(id);
  }
  vm.runInNewContext(code, {
    document: { getElementById: get, createElement: node },
    window: { addEventListener() {}, caorenDesktop: {
      workshopMaps: async () => ({ rows: [{ id: '1', title: 'Map', name: 'map', bytes: 1, state }] }),
    } },
    setTimeout(callback, delay) { next = { callback, delay }; return 1; },
    clearTimeout() { next = undefined; },
  });
  const dialog = get('resources-dialog');
  get('resources-open').onclick();
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(next.delay, 15000);
  state = 'pending';
  await next.callback();
  assert.equal(next.delay, 2200);
  dialog.open = false;
  dialog.close();
  assert.equal(next, undefined);
});
