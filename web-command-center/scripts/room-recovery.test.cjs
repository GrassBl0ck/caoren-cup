'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');
const html = fs.readFileSync(path.join(__dirname, '../pages/room.html'), 'utf8');
const script = fs.readFileSync(path.join(__dirname, '../public/js/web-room.js'), 'utf8');
const flush = () => new Promise(setImmediate);
const reply = data => ({ ok: true, status: 200, json: async () => ({ success: true, ...data }) });
const roomState = (identityId, name) => ({ identityId, playerId: null, selectedSteamId: '', profile: { name },
  modes: [{ id: 'competitive', name: '竞技', formal: true }],
  state: { sessionId: 'lobby', matchId: 'match', phase: 'Lobby', players: {}, matchOptions: {} } });
const detail = id => ({ mapName: id, scoreA: 1, scoreB: 0, demos: [],
  players: [{ team: 'A', name: '详情-' + id, stats: { kills: 1, deaths: 0, assists: 0 } }] });
async function boot(initial) {
  const dom = new JSDOM(html, { url: 'https://example.test/room', runScripts: 'outside-only', pretendToBeVisual: true });
  const w = dom.window;
  w.setInterval = () => 0;
  const ctx = { current: initial, pending: null };
  w.fetch = async url => {
    if (url === '/api/player-center/room/profile') {
      return new Promise(resolve => { ctx.saved = () => resolve(reply({})); });
    }
    if (url === '/api/player-center/match/archive' && ctx.deferList) {
      return new Promise(resolve => { ctx.list = () => resolve(reply({ matches: [{ matchId: 'old', mapName: '旧地图' }] })); });
    }
    if (url === '/api/player-center/room') return reply(ctx.current);
    if (url === '/api/player-center/steam-binding') return reply({ available: true, steamIds: ctx.profile ? [] : ['76561198000000000'] });
    if (url === '/api/player-center/me') return reply({ profile: ctx.profile });
    if (url === '/api/public/server-status') return reply({ online: false });
    if (url === '/api/player-center/match/archive')
      return reply({ matches: [{ matchId: 'm0', archivedAt: '2026-01-01' }, { matchId: 'm1', archivedAt: '2026-01-02' }] });
    if (url === '/api/player-center/match/archive/m1')
      return new Promise(resolve => { ctx.pending = () => resolve(reply(detail('迟到旧详情'))); });
    if (url.startsWith('/api/player-center/match/archive/')) return reply(detail('旧详情'));
    throw new Error('未预期请求：' + url);
  };
  w.eval(script);
  await flush();
  ctx.dom = w; ctx.focus = async () => { w.dispatchEvent(new w.Event('focus')); await flush(); };
  return ctx;
}

test('同账号 focus 刷新保留昵称草稿，换号后清理昵称与头像选择', async () => {
  const ctx = await boot(roomState('a', '甲玩家'));
  try {
    const w = ctx.dom, editor = w.document.getElementById('profile-editor');
    editor.open = true;
    const name = w.document.getElementById('nickname');
    const mode = w.document.getElementById('avatar-mode');
    name.value = '未提交草稿'; mode.value = 'custom'; mode.dispatchEvent(new w.Event('change'));
    await ctx.focus();
    assert.equal(name.value, '未提交草稿');
    assert.equal(mode.value, 'custom');
    ctx.current = roomState('b', '乙玩家');
    await ctx.focus();
    assert.equal(name.value, '乙玩家');
    assert.equal(mode.value, '');
    assert.equal(w.document.getElementById('avatar-file').hidden, true);
  } finally { ctx.dom.close(); }
});

test('换号清空战绩列表与旧详情，迟到的旧账号详情不得覆盖', async () => {
  const ctx = await boot(roomState('a', '甲玩家'));
  try {
    const w = ctx.dom, history = w.document.getElementById('history');
    history.open = true;
    await new Promise(resolve => history.addEventListener('toggle', resolve, { once: true }));
    await flush();
    const items = w.document.getElementById('matches');
    assert.equal(items.children.length, 2);
    items.children[0].querySelector('button').click(); await flush();
    assert.match(w.document.getElementById('archive').textContent, /旧详情/);
    items.children[1].querySelector('button').click(); await flush();
    ctx.current = roomState('b', '乙玩家');
    await ctx.focus();
    assert.equal(items.childElementCount, 0);
    assert.equal(w.document.getElementById('archive').textContent, '');
    ctx.pending(); await flush();
    assert.equal(w.document.getElementById('archive').textContent, '');
    assert.equal(history.open, false);
  } finally { ctx.dom.close(); }
});

test('换号后旧账号返回的资料保存和战绩列表不能污染新账号', async t => {
  const ctx = await boot(roomState('a', '甲玩家'));
  const w = ctx.dom;
  t.after(() => w.close());
  const get = id => w.document.getElementById(id);
  get('profile-editor').open = true;
  get('nickname').value = '甲的新昵称';
  get('edit-profile').requestSubmit();
  ctx.deferList = true;
  get('history').open = true;
  await new Promise(resolve => get('history').addEventListener('toggle', resolve, { once: true }));
  ctx.current = roomState('b', '乙玩家');
  await ctx.focus();
  get('profile-editor').open = true;
  get('avatar-mode').value = 'custom';
  ctx.saved();
  ctx.list();
  await flush();
  assert.equal(get('matches').childElementCount, 0);
  assert.equal(get('profile-result').textContent, '');
  assert.equal(get('avatar-mode').value, 'custom');
  assert.equal(get('edit-profile').querySelector('button').disabled, false);
});

test('退赛确认只在原场次、原席位有效，切换后必须重新确认', async t => {
  const current = roomState('a', '甲玩家');
  current.playerId = 'one';
  current.state.players.one = { playerId: 'one', name: '甲玩家', role: 'Player' };
  const ctx = await boot(current);
  const w = ctx.dom;
  t.after(() => w.close());
  const leave = w.document.getElementById('leave');
  const dialog = w.document.getElementById('leave-confirmation');
  dialog.showModal = () => { dialog.open = true; };
  dialog.close = () => { dialog.open = false; };
  leave.click();
  assert.ok(dialog.open);
  await ctx.focus();
  assert.ok(dialog.open);
  ctx.current = { ...current, state: { ...current.state, matchId: 'next' } };
  await ctx.focus();
  assert.equal(dialog.open, false);
  leave.click();
  assert.ok(dialog.open);
});

test('只有已登记的旧档案不显示可参赛，绑定后才提示可用客户端参赛', async t => {
  const ctx = await boot(roomState('a', '甲玩家'));
  t.after(() => ctx.dom.close());
  const get = id => ctx.dom.document.getElementById(id);
  ctx.profile = { desktopPlayEnabled: true, hasPendingDesktopBinding: true, hasSteamBinding: false };
  await ctx.focus();
  assert.match(get('room-next').textContent, /已登记.*开放直连.*进入游戏/);
  assert.doesNotMatch(get('room-next').textContent, /已可/);
  assert.match(get('steam').selectedOptions[0].text, /已登记/);
  assert.equal(get('join').disabled, true);
  ctx.profile.hasSteamBinding = true;
  await ctx.focus();
  assert.match(get('room-next').textContent, /已可在客户端参赛/);
  assert.match(get('steam').selectedOptions[0].text, /已在客户端绑定/);
});
