'use strict';
// Run with node scripts/test-records.cjs and jsdom 25 available on NODE_PATH.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const read = file => fs.readFileSync(path.join(__dirname, '../src', file), 'utf8');
const tick = () => new Promise(resolve => setImmediate(resolve));

function setup(t) {
  const { window } = new JSDOM(read('room.html'), { runScripts: 'outside-only', url: 'https://room.invalid/' });
  t.after(() => window.close());
  const dialog = window.HTMLDialogElement.prototype;
  dialog.showModal = function () { this.open = true; };
  dialog.close = function () { this.open = false; };
  const requests = [];
  window.caorenDesktop = {
    roomRequest(route, params) {
      assert.equal(route, 'records');
      return new Promise(resolve => requests.push({ params, resolve }));
    },
  };
  window.eval(read('records.js'));
  const records = window.CupRecords;
  records.session('user', 'a', false, ['a', 'b']);
  const get = selector => window.document.querySelector(selector);
  const click = selector => get(selector).click();
  const open = () => click('#records-open');
  const change = (selector, value) => {
    const control = get(selector);
    control.value = value;
    control.dispatchEvent(new window.Event('change'));
  };
  async function reply(i, body = {}) {
    const { params, resolve } = requests[i];
    resolve({ body: {
      success: true, ids: ['a', 'b'], people: [['a', 'A'], ['b', 'B']], owner: params.owner,
      modeOptions: ['rush'], mapOptions: [], items: [], count: 0, ...body,
    } });
    await tick();
  }
  return { records, get, click, open, change, requests, reply, window };
}

test('profile switch keeps errors visible and retries for the new owner', async t => {
  const { open, change, reply, get, click, requests } = setup(t);
  open();
  await reply(0);
  change('#records-tabs select', 'b');
  assert.equal(requests[1].params.owner, 'b');
  await reply(1, { success: false, error: 'records_disabled' });
  assert.match(get('#records-status').textContent, /尚未开放/);
  click('#records-tabs button');
  assert.equal(requests[2].params.owner, 'b');
  await reply(2);
  assert.equal(get('#records-tabs select').value, 'b');
  assert.equal(get('#records-status').textContent, '');
});

for (const exit of ['close', 'cancel']) {
  test(exit + ' allows immediate reopen; old replies cannot replace a new list', async t => {
    const { open, get, click, requests, reply, window } = setup(t);
    open();
    if (exit === 'close') click('#records-close');
    else {
      const dialog = get('#records');
      if (dialog.dispatchEvent(new window.Event('cancel', { cancelable: true }))) dialog.close();
    }
    open();
    assert.equal(requests.length, 2);
    assert.ok(get('#records').open);
    await reply(1, { count: 7 });
    await reply(0, { count: 9 });
    assert.match(get('#records-page').textContent, /共 7 场/);
    assert.doesNotMatch(get('#records-page').textContent, /共 9 场/);
  });
}

test('switching profiles blocks duplicate refreshes and survives logout mid-request', async t => {
  const { open, get, change, reply, records, requests } = setup(t);
  open();
  await reply(0);
  change('#records-tabs select', 'b');
  assert.equal(get('#records').getAttribute('aria-busy'), 'true');
  await records.profile('seat');
  assert.equal(requests.length, 2);
  records.session();
  assert.ok(get('#records-open').hidden);
  records.session('other', 'c', false, ['c']);
  open();
  assert.equal(requests[2].params.owner, 'c');
  await reply(1, { count: 8 });
  assert.ok(get('#records').hasAttribute('aria-busy'));
  await reply(2, { ids: ['c'], count: 3 });
  assert.match(get('#records-page').textContent, /共 3 场/);
  assert.equal(get('#records-tabs select'), null);
});

test('filter, reset, shelf, back and repeat, with background atlas independent of close', async t => {
  const { open, click, get, change, reply, requests, records } = setup(t);
  for (let i = 0; i < 12; i += 6) {
    open();
    await reply(i);
    change('#records-page select', 'rush');
    assert.equal(requests[i + 1].params.mode, 'rush');
    await reply(i + 1);
    click('#records-page button');
    assert.equal(requests[i + 2].params.mode, undefined);
    await reply(i + 2);
    click('#records-tabs button:nth-child(3)');
    await reply(i + 3);
    assert.equal(requests[i + 4].params.action, 'shelf');
    await reply(i + 4, { shelf: [] });
    assert.match(get('#records-page').textContent, /0 \/ 100/);
    click('#records-tabs button');
    await reply(i + 5);
    assert.match(get('#records-page').textContent, /没有匹配/);
    click('#records-close');
  }
  open();
  const atlas = records.atlas();
  click('#records-close');
  await reply(13);
  assert.equal((await atlas).owner, 'a');
  await reply(12);
});

test('a late lobby poll cannot replace a newer match notification', async t => {
  const { records, get, reply, window } = setup(t);
  let now = 1000000;
  window.Date.now = () => now;
  const poll = () => records.session('user', 'a', true, ['a', 'b']);
  poll();
  now += 16000;
  poll();
  const match = id => ({ id, map: id, mode: 'rush', end: now, a: 1, b: 0 });
  await reply(1, { items: [match('new-map')] });
  await reply(0, { items: [match('old-map')] });
  assert.match(get('#records-toast').textContent, /new-map/);
  get('#records-toast button:last-child').click();
  now += 16000;
  poll();
  await reply(2, { items: [match('new-map')] });
  assert.ok(get('#records-toast').hidden);
});

test('statistics and history keep separate date ranges, even after resetting shared matches', async t => {
  const { open, click, get, change, reply, requests } = setup(t);
  const stats = '#records-tabs button:nth-child(2)';
  const range = '#records-page select:nth-child(2)';
  const overview = { modes: [], maps: [], seconds: 3600 };
  const totals = { data: { mates: [], total: { matches: 0 } } };
  open();
  await reply(0);
  click(stats);
  await reply(1, overview);
  await reply(2, totals);
  change(range, '7');
  assert.equal(requests[3].params.days, 7);
  await reply(3, overview);
  assert.equal(requests[4].params.days, 7);
  await reply(4, totals);

  click('#records-tabs button');
  assert.ok(!requests[5].params.days, 'changing statistics must not hide older matches');
  await reply(5);
  click(stats);
  assert.equal(requests[6].params.days, 7);
  await reply(6, overview);
  await reply(7, totals);
  change('#records-page select:nth-child(3)', 'b');
  await reply(8, overview);
  await reply(9, totals);
  click('#records-page button');
  assert.equal(requests[10].params.player, 'b');
  assert.equal(requests[10].params.days, 7);
  await reply(10);
  const historyRange = '#records-page select[aria-label="时间范围"]';
  assert.equal(get(historyRange).value, '7');
  change(historyRange, '30');
  assert.equal(requests[11].params.days, 30);
  assert.equal(requests[11].params.page, 0);
  await reply(11);
  click('#records-page button');
  assert.ok(!requests[12].params.days);
  await reply(12);
  assert.equal(get(historyRange).value, '0');
  click(stats);
  assert.equal(requests[13].params.days, 7);
  await reply(13, overview);
  await reply(14, totals);
  assert.equal(get(range).value, '7');
  assert.match(get('#records-page').textContent, /1\.0 小时/);
});

test('a moved demo allows a fresh download only while the recording is still available', async t => {
  const { window, open, reply, get, click } = setup(t);
  const room = read('room.js');
  const transfers = new Map();
  window.demoRow = window.Function('desktop', 'demoTransfers',
    room.slice(room.indexOf('function textElement('), room.indexOf('// Rebuild the bulletin')) +
    room.slice(room.indexOf('function demoRow('), room.indexOf('async function showArchive(')) +
    'return demoRow;')(window.caorenDesktop, transfers);
  const file = 'round.dem';
  const saved = { id: 'old', filename: 'local.dem', file };
  const recording = { state: 'ready', files: [file], local: [saved] };
  const downloads = [];
  const reveals = [];
  transfers.set('match/' + file, Promise.resolve({ status: 'completed', ...saved }));
  window.caorenDesktop.revealDemo = async id => {
    reveals.push(id);
    return id === 'new';
  };
  window.caorenDesktop.downloadDemo = async (matchId, name) => {
    downloads.push([matchId, name]);
    return downloads.length === 1 ? { status: 'cancelled' } : { status: 'completed', id: 'new', filename: file };
  };
  const button = '#records-page .rc-video button';
  const entry = { id: 'match', end: 1, mode: 'rush', video: recording };
  open();
  await reply(0, { items: [entry] });
  click(button);
  await tick();
  assert.match(get(button).textContent, /下载录像/);
  assert.ok(!get(button).disabled);
  assert.equal(downloads.length, 0);
  click(button);
  await tick();
  assert.match(get('#records-page').textContent, /已取消下载/);
  click(button);
  await tick();
  assert.deepEqual(downloads, [['match', file], ['match', file]]);
  click(button);
  await tick();
  assert.deepEqual(reveals, ['old', 'new']);
  click('#records-close');
  open();
  await reply(1, { items: [{ ...entry, video: { state: 'expired', files: [], local: [saved] } }] });
  click(button);
  await tick();
  assert.match(get('.rc-video').textContent, /已过期/);
  assert.equal(get(button), null);
});
