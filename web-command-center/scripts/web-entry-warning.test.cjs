const { test } = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

test('web entry is disabled for 15 seconds and canceling resets the countdown', () => {
  let now = 0;
  let tick;
  const visits = [];
  const elements = new Map();
  for (const id of ['web-entry', 'web-entry-warning', 'web-entry-confirm']) {
    const events = {};
    elements.set(id, { events, open: false, addEventListener: (name, cb) => { events[name] = cb; },
      showModal() { this.open = true; }, close() { this.open = false; events.close(); } });
  }
  vm.runInNewContext(readFileSync(path.join(__dirname, '../public/js/web-entry-warning.js'), 'utf8'), {
    document: { getElementById: id => elements.get(id) }, window: { location: { assign: url => visits.push(url) } },
    performance: { now: () => now }, setInterval: cb => { tick = cb; return 1; }, clearInterval: () => { tick = null; },
  });
  const [open, dialog, confirm] = elements.values();
  open.events.click();
  assert.equal(confirm.textContent, '确认进入（15）');
  assert.equal(confirm.disabled, true);
  now = 14_999;
  tick();
  confirm.events.click();
  assert.deepEqual(visits, []);
  dialog.close();
  assert.equal(tick, null);
  open.events.click();
  assert.equal(confirm.textContent, '确认进入（15）');
  now = 29_999;
  tick();
  assert.equal(confirm.disabled, false);
  confirm.events.click();
  assert.deepEqual(visits, ['/room']);
});
