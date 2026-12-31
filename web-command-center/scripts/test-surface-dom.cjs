// Run with jsdom 25 on NODE_PATH, like test-records.cjs. No resource loading.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { JSDOM } = require('jsdom');
const tick = () => new Promise(resolve => setImmediate(resolve));
const read = file => readFileSync(join(__dirname, '..', file), 'utf8');
const response = data => ({ ok: true, json: async () => ({ success: true, ...data }) });

function page(t, home = false) {
    const html = read(home ? 'public/index.html' : 'pages/cs.html');
    const { window } = new JSDOM(html, {
        url: home ? 'https://test.invalid/' : 'https://test.invalid/cs',
        runScripts: 'outside-only'
    });
    t.after(() => window.close());
    const query = selector => window.document.querySelector(selector);
    const load = name => window.eval(read('public/js/' + name + '.js'));
    return { window, query, load };
}

test('首页：轮询失败禁用连接，恢复后复制与桌面连接失败可重试', async t => {
    const { window, query, load } = page(t, true);
    let poll;
    window.setInterval = fn => { poll = fn; };
    const online = { pluginReady: true, joinAllowed: true, connectUrl: 'steam://connect/test.invalid:1' };
    window.fetch = async () => response(online);
    let attempts = 0;
    window.caorenDesktop = { connectGameServer: async () => ++attempts === 1 ? { message: '模拟失败' } : { ok: true } };
    load('access-admin');
    await tick();
    const connect = query('#v1333-connect-server-btn');
    const message = query('#server-connect-message');
    connect.click();
    await tick();
    assert.equal(message.textContent, '模拟失败');
    connect.click();
    await tick();
    assert.match(message.textContent, /已交给 Steam/);
    query('#copy-server-command').click();
    await tick();
    assert.match(message.textContent, /手动复制：connect test.invalid:1/);
    window.fetch = async () => response({ success: false });
    await poll();
    assert.ok(connect.disabled && query('#copy-server-command').disabled);
    window.fetch = async () => response(online);
    await poll();
    assert.equal(connect.disabled, false);
    const slow = Promise.withResolvers();
    window.fetch = () => slow.promise;
    const stale = poll();
    window.fetch = async () => response({ ...online, joinAllowed: false });
    await poll();
    slow.resolve(response(online));
    await stale;
    assert.equal(connect.disabled, true, '旧轮询不能重新启用连接');
});

test('动效：初始禁图不闪，新增禁图仅一次；兼容脚本不插入面板', async t => {
    const { window, query, load } = page(t);
    const body = window.document.body;
    const before = body.innerHTML;
    load('match-options-panel');
    load('match-options-panel');
    assert.equal(body.innerHTML, before);
    let frame;
    window.requestAnimationFrame = fn => { frame = fn; };
    const card = name => '<div class="map-card banned"><span class="map-card-slug">' + name + '</span></div>';
    body.insertAdjacentHTML('beforeend', card('A'));
    load('caoren-motion');
    await tick();
    assert.equal(query('.cc-newly-banned'), null);
    body.insertAdjacentHTML('beforeend', card('B'));
    await tick();
    frame();
    assert.equal(query('.cc-newly-banned').textContent, 'B');
    query('.cc-newly-banned').classList.remove('cc-newly-banned');
    window.CaorenMotion.refresh();
    assert.equal(query('.cc-newly-banned'), null);
});

test('动效：减少动态效果时不启动增强', async t => {
    const { window, load } = page(t);
    window.matchMedia = () => ({ matches: true });
    load('caoren-motion');
    await tick();
    assert.ok(window.document.documentElement.classList.contains('cc-reduce-motion'));
    assert.equal(window.CaorenMotion, undefined);
});

async function skins(t, confirm) {
    const { window, query, load } = page(t);
    window.caorenConfirm = confirm;
    const id = key => query('#weaponpaints-' + key);
    const session = active => window.dispatchEvent(new window.CustomEvent('caoren:player-center-session', { detail: { active } }));
    const actions = [];
    const api = {
        status: cb => cb({ success: true, canUse: true }),
        action: (payload, cb) => cb({ success: true, data: {
            cosmetics: [{ team: 3, kind: 'MusicKit', itemKey: '1' }], weapons: []
        } })
    };
    window.__caotaiCupLobbySocket = { emit(event, payload, cb) {
        if (event === 'WEAPONPAINTS_STATUS') return api.status(payload);
        actions.push(payload);
        api.action(payload, cb);
    } };
    window.HTMLElement.prototype.scrollIntoView = () => {};
    window.fetch = async url => {
        const params = new URL(url, window.location.href).searchParams;
        const offset = Number(params.get('offset'));
        const items = Array.from({ length: 61 }, (_, i) => ({ key: String(i + 1), name: '项目' + (i + 1) }));
        return response({ offset, total: items.length, items: items.slice(offset, offset + 60), groups: [] });
    };
    load('weaponpaints-draft');
    load('weaponpaints-entry');
    load('weaponpaints-app');
    await tick();
    assert.ok(id('open-btn').hidden);
    session(true);
    assert.equal(id('open-btn').hidden, false);
    const click = async selector => { query(selector).click(); await tick(); };
    const open = () => click('#weaponpaints-open-btn');
    const music = () => click('[data-wp-category="music"]');
    return { window, query, id, session, actions, api, click, open, music };
}

test('换肤：音乐盒虚拟默认项不占服务端分页位置', async t => {
    const { open, music, click, id } = await skins(t);
    await open();
    await music();
    await click('#weaponpaints-more-btn');
    assert.ok(id('grid').textContent.includes('项目61'));
    assert.ok(id('more-btn').hidden);
});

test('换肤：恢复默认也是草稿，取消、保存失败、重试后再切换', async t => {
    const { open, music, click, id, api, actions } = await skins(t);
    await open();
    await music();
    await click('[data-wp-item="0"]');
    const switchTab = () => click('[data-wp-category="pin"]');
    await switchTab();
    assert.equal(id('unsaved-dialog').hidden, false);
    await click('#weaponpaints-unsaved-cancel');
    assert.ok(id('unsaved-dialog').hidden);
    assert.equal(actions.length, 1);
    await switchTab();
    const normal = api.action;
    api.action = (_, cb) => cb({ success: false, error: '模拟失败' });
    await click('#weaponpaints-unsaved-save');
    assert.match(id('unsaved-error').textContent, /模拟失败/);
    api.action = normal;
    await click('#weaponpaints-unsaved-save');
    assert.ok(id('unsaved-dialog').hidden);
    assert.equal(actions[2].cosmetic.itemKey, '');
    assert.equal(id('categories').querySelector('.active').dataset.wpCategory, 'pin');
});

test('换肤：旧搜索晚到不覆盖新搜索', async t => {
    const { window, open, music, click, id } = await skins(t);
    await open();
    await music();
    const slow = Promise.withResolvers();
    window.fetch = () => slow.promise;
    id('search').value = '旧';
    await click('#weaponpaints-search-btn');
    const result = name => response({ items: [{ key: name, name }], offset: 0, total: 1 });
    window.fetch = async () => result('新');
    id('search').value = '新';
    await click('#weaponpaints-search-btn');
    slow.resolve(result('旧'));
    await tick();
    assert.match(id('grid').textContent, /新/);
});

test('换肤：退出后迟到的管理员状态不能覆盖新玩家', async t => {
    const { open, session, api, id, actions } = await skins(t);
    const normal = api.status;
    let late;
    api.status = cb => { late = cb; };
    await open();
    session(false);
    assert.ok(id('panel').hidden && id('open-btn').hidden);
    session(true);
    api.status = normal;
    await open();
    late({ success: true, canUse: true, isAdmin: true, targets: [{ steamId: 'A', name: '模拟' }] });
    await tick();
    assert.ok(id('admin-bar').hidden);
    assert.equal(actions.length, 1);
});

test('换肤：重置取消不写入，身份失效清理确认框', async t => {
    const { open, session, id, click, actions } = await skins(t);
    await open();
    await click('#weaponpaints-reset-team-btn');
    await click('#weaponpaints-reset-team-cancel');
    assert.ok(id('reset-team-dialog').hidden);
    await click('#weaponpaints-reset-team-btn');
    session(false);
    session(true);
    await open();
    assert.equal(actions.some(payload => payload.action === 'reset'), false);
    assert.ok(id('reset-team-dialog').hidden);
});

test('换肤：管理员切换目标失败不能保留上个目标的物品', async t => {
    const { open, id, music, api, window } = await skins(t);
    api.status = cb => cb({ success: true, canUse: true, isAdmin: true,
        targets: ['A', 'B'].map(steamId => ({ steamId, name: steamId })) });
    await open();
    assert.equal(id('admin-bar').hidden, false);
    await music();
    assert.ok(id('grid').querySelector('[data-wp-item]'));
    api.action = (_, cb) => cb({ success: false, error: '读取失败' });
    id('target').value = 'B';
    id('target').dispatchEvent(new window.Event('change'));
    await tick();
    assert.match(id('notice').textContent, /读取失败/);
    assert.equal(id('grid').querySelector('[data-wp-item]'), null);
});

test('换肤：旧涂装晚到不替换新型号的浮层', async t => {
    const { open, id, window, click } = await skins(t);
    const slow = Promise.withResolvers();
    window.fetch = async url => {
        const params = new URL(url, window.location.href).searchParams;
        const name = params.get('query') || '旧';
        if (params.has('defIndex')) return params.get('defIndex') === '1'
            ? slow.promise : response({ items: [{ id: 2, name: '新涂装' }] });
        const group = { key: name, name, defIndex: name === '旧' ? 1 : 2, representative: { id: 1, name } };
        return response({ groups: [group], total: 1, offset: 0 });
    };
    await open();
    await click('[data-wp-finish-trigger]');
    id('search').value = '新';
    await click('#weaponpaints-search-btn');
    await click('[data-wp-finish-trigger]');
    slow.resolve(response({ items: [{ id: 1, name: '旧涂装' }] }));
    await tick();
    assert.match(id('grid').querySelector('[data-wp-finish-options]').textContent, /新涂装/);
});

test('换肤：管理员先选 B 再选 A，B 迟到不能重绘 A 的搜索结果', async t => {
    const { open, id, api, window } = await skins(t);
    api.status = cb => cb({ success: true, canUse: true, isAdmin: true,
        targets: ['A', 'B'].map(steamId => ({ steamId, name: steamId })) });
    const normal = api.action;
    let late;
    api.action = (payload, cb) => {
        if (payload.targetSteamId === 'B') late = cb;
        else normal(payload, cb);
    };
    let requests = 0;
    const fetch = window.fetch;
    window.fetch = url => { requests++; return fetch(url); };
    await open();
    for (const target of ['B', 'A']) {
        id('target').value = target;
        id('target').dispatchEvent(new window.Event('change'));
        await tick();
    }
    assert.equal(requests, 2);
    late({ success: true, data: { cosmetics: [], weapons: [] } });
    await tick();
    assert.equal(requests, 2);
});

test('换肤：关闭再开时服务不可用，不显示旧代管目标', async t => {
    const { open, id, api, click } = await skins(t);
    api.status = cb => cb({ success: true, canUse: true, isAdmin: true,
        targets: [{ steamId: 'A', name: '模拟' }] });
    await open();
    await click('#weaponpaints-close-btn');
    api.status = cb => cb({ success: true, canUse: false, health: { settings: { enabled: false } } });
    await open();
    assert.match(id('health').textContent, /已关闭/);
    assert.ok(id('admin-bar').hidden);
    assert.equal(id('target').options.length, 0);
});

test('换刀和涂装由一次保存发出，失败后保留预览', async t => {
    const { window, open, click, api, actions, query, id } = await skins(t);
    window.fetch = async url => {
        const params = new URL(url, window.location.href).searchParams;
        const model = { key: '500:0', weaponKey: 'weapon_bayonet', defIndex: 500, name: '刀具', id: 0 };
        return params.has('defIndex') ? response({ items: [model] })
            : response({ groups: [{ ...model, representative: model }], offset: 0, total: 1 });
    };
    await open();
    await click('[data-wp-category="knife"]');
    await click('[data-wp-finish-trigger]');
    await click('[data-wp-finish-item="0"]');
    api.action = (payload, done) => done(payload.action === 'saveWeapon'
        ? { success: false, error: '模拟中断' } : { success: true });
    await click('#wp-save-weapon');
    assert.deepEqual(actions.map(a => a.action), ['load', 'saveWeapon']);
    assert.equal(actions[1].weapon.knifeKey, 'weapon_bayonet');
    assert.match(id('notice').textContent, /模拟中断/);
    assert.ok(query('#wp-save-weapon'));
});

test('同次装饰保存不能连发，退出再进入时旧回包不刷新或清除新草稿', async t => {
    const { open, session, id, api, actions, click, music } = await skins(t);
    const normal = api.action;
    await open();
    await music();
    await click('[data-wp-item="2"]');
    let reply;
    api.action = (_, done) => { reply = done; };
    await click('#wp-save-cosmetic');
    await click('#wp-save-cosmetic');
    assert.equal(actions.filter(payload => payload.action === 'saveCosmetic').length, 1);
    session(false);
    session(true);
    api.action = normal;
    await open();
    await music();
    await click('[data-wp-item="3"]');
    const editor = id('editor').textContent;
    const count = actions.length;
    reply({ success: true });
    await tick();
    assert.equal(id('editor').textContent, editor);
    assert.equal(actions.length, count);
    await click('[data-wp-category="pin"]');
    assert.equal(id('unsaved-dialog').hidden, false);
});

test('代管重置和立即刷新确认期间换目标，旧确认不能提交给下一位', async t => {
    let resolve;
    const { open, api, id, actions, click, window } = await skins(t, () => new Promise(done => { resolve = done; }));
    api.status = cb => cb({ success: true, canUse: true, isAdmin: true,
        targets: ['A', 'B'].map(steamId => ({ steamId, name: steamId })) });
    await open();
    for (const name of ['reset', 'force']) {
        await click('#weaponpaints-' + name + '-btn');
        id('target').value = id('target').value === 'A' ? 'B' : 'A';
        id('target').dispatchEvent(new window.Event('change'));
        await tick();
        resolve(true);
        await tick();
    }
    assert.equal(actions.some(p => p.action === 'reset' || p.action === 'forceRefresh'), false);
    await click('#weaponpaints-reset-btn');
    resolve(true);
    await tick();
    assert.equal(actions.filter(p => p.action === 'reset').length, 1);
});

test('写入已完成但刷新失败，说明结果且不要求重复提交', async t => {
    const { open, api, id, actions, click, music } = await skins(t);
    await open();
    await music();
    await click('[data-wp-item="2"]');
    api.action = (payload, done) => done(payload.action === 'load'
        ? { success: false, error: '暂时离线' } : { success: true });
    await click('#wp-save-cosmetic');
    assert.match(id('notice').textContent, /已保存.*刷新/);
    assert.equal(actions.filter(p => p.action === 'saveCosmetic').length, 1);
    assert.equal(id('editor').querySelector('#wp-save-cosmetic'), null);
});

test('清空阵营前切换目标会取消旧确认，旧操作结束也不能影响重新进入的页面', async t => {
    const { open, api, id, actions, click, window, session } = await skins(t);
    api.status = cb => cb({ success: true, canUse: true, isAdmin: true,
        targets: ['A', 'B'].map(steamId => ({ steamId, name: steamId })) });
    await open();
    await click('#weaponpaints-reset-team-btn');
    id('target').value = 'B';
    id('target').dispatchEvent(new window.Event('change'));
    await tick();
    assert.equal(id('reset-team-dialog').hidden, true);
    await click('#weaponpaints-reset-team-confirm');
    assert.equal(actions.some(p => p.action === 'reset'), false);
    let reply;
    const normal = api.action;
    api.action = (payload, cb) => {
        if (payload.action === 'reset') reply = cb;
        else normal(payload, cb);
    };
    await click('#weaponpaints-reset-team-btn');
    await click('#weaponpaints-reset-team-confirm');
    const sent = actions.at(-1);
    assert.deepEqual([sent.action, sent.targetSteamId, sent.team], ['reset', 'B', 3]);
    session(false);
    session(true);
    await open();
    const count = actions.length;
    reply({ success: true });
    await tick();
    assert.equal(actions.length, count);
    assert.equal(id('reset-team-confirm').disabled, false);
    assert.doesNotMatch(id('notice').textContent, /已全部恢复/);
});

test('公告：失败保留草稿，写入成功后列表刷新失败不能重复提交旧操作', async t => {
    const { window, query, load } = page(t);
    const el = suffix => query('#update-announcement-' + suffix);
    const calls = [];
    const pending = [];
    window.__caotaiCupLobbySocket = {
        connected: true,
        emit(event, payload, callback) {
            calls.push(event.replace('UPDATE_ANNOUNCEMENT_ADMIN_', ''));
            pending.push(callback);
        },
    };
    let confirmed = false;
    window.caorenConfirm = async () => confirmed;
    load('update-announcement-admin-mutation-state');
    load('update-announcement-admin');
    async function reply(data) {
        pending.shift()(data);
        await tick();
    }
    const draft = { id: '1', status: 'draft', version: 'v1', title: '练习局', updatedAt: 1, sections: {} };
    el('new-btn').click();
    el('title-input').value = draft.title;
    el('version-input').value = draft.version;
    el('save-btn').click();
    el('save-btn').click();
    assert.deepEqual(calls, ['SAVE']);
    await reply({ success: false, error: '模拟保存失败' });
    assert.equal(el('editor-form').hidden, false);
    assert.equal(el('title-input').value, draft.title);
    assert.equal(el('save-btn').disabled, false);
    el('save-btn').click();
    await reply({ success: true });
    await reply({ success: false, error: '模拟读取失败' });
    assert.equal(el('editor-form').hidden, true);
    assert.match(el('admin-status').textContent, /已保存.*刷新/);
    el('refresh-btn').click();
    await reply({ success: true, announcements: [draft] });
    assert.match(el('admin-list').textContent, /练习局/);
    const publish = el('admin-list').querySelector('button:last-child');
    publish.click();
    await tick();
    assert.deepEqual(calls, ['SAVE', 'SAVE', 'LIST', 'LIST']);
    confirmed = true;
    publish.click();
    await tick();
    await reply({ success: true });
    await reply({ success: false, error: '模拟读取失败' });
    assert.match(el('admin-status').textContent, /已发布.*刷新/);
    assert.equal(el('admin-list').querySelector('button'), null);
    el('refresh-btn').click();
    await reply({ success: true, announcements: [{ ...draft, status: 'published' }] });
    assert.match(el('admin-list').textContent, /已发布/);
    assert.deepEqual(calls, ['SAVE', 'SAVE', 'LIST', 'LIST', 'SET_STATUS', 'LIST', 'LIST']);
});

test('官网直连：点击前重查开关、占服和地址，迟到轮询与双击不能恢复旧操作', async t => {
    const { window, query, load } = page(t, true);
    let poll;
    window.setInterval = fn => { poll = fn; };
    const open = {
        quickPlayOpen: true, pluginReady: true, online: true, joinAllowed: true,
        casualJoinAllowed: true, connectUrl: 'steam://connect/play.invalid:27015',
    };
    const connect = query('#v1333-connect-server-btn');
    const copy = query('#copy-server-command');
    const command = query('#server-connect-command');
    const launches = [];
    const clipboard = [];
    window.caorenDesktop = { connectGameServer: async url => { launches.push(url); return { ok: true }; } };
    window.navigator.clipboard = { writeText: async text => clipboard.push(text) };
    window.fetch = async () => response(open);
    load('access-admin');
    await tick();
    for (const state of [
        { quickPlayOpen: false, casualJoinAllowed: false },
        { casualJoinAllowed: false },
        { online: false, pluginReady: false },
        { joinAllowed: false },
        { success: false },
    ]) {
        for (const button of [copy, connect]) {
            window.fetch = async () => response(open);
            await poll();
            assert.ok(!button.disabled);
            window.fetch = async () => response({ ...open, ...state });
            button.click();
            await tick();
            assert.ok(connect.disabled && copy.disabled);
            assert.doesNotMatch(command.textContent, /play\.invalid/);
        }
    }
    assert.deepEqual([launches, clipboard], [[], []]);
    const next = { ...open, connectUrl: 'steam://connect/other.invalid:27015' };
    window.fetch = async () => response(open);
    await poll();
    window.fetch = async () => response(next);
    connect.click();
    await tick();
    assert.deepEqual(launches, []);
    assert.match(query('#server-connect-message').textContent, /地址.*变化|地址.*变更/);
    const slow = Promise.withResolvers();
    window.fetch = () => slow.promise;
    const old = poll();
    window.fetch = async () => response(next);
    connect.click();
    connect.click();
    copy.click();
    await tick();
    slow.resolve(response(open));
    await old;
    assert.deepEqual(launches, [next.connectUrl]);
    assert.deepEqual(clipboard, []);
    copy.click();
    await tick();
    assert.deepEqual(clipboard, ['connect other.invalid:27015']);
    window.fetch = async () => { throw new Error('offline'); };
    await poll();
    assert.ok(connect.disabled && copy.disabled);
    assert.doesNotMatch(query('.quick-play').textContent, /other\.invalid/);
    window.fetch = async () => response(next);
    await poll();
    assert.ok(!connect.disabled && !copy.disabled);
});
