const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const test = require('node:test');

const lobby = fs.readFileSync('public/js/lobby-app.js', 'utf8');
function between(start, end) {
    const from = lobby.indexOf(start);
    const to = lobby.indexOf(end, from);
    assert.ok(from >= 0 && to > from, 'expected lobby section ' + start);
    return lobby.slice(from, to);
}

test('account and game binding forms block native submissions even before the handlers load', () => {
    for (const page of ['login', 'profile', 'cs']) {
        const html = fs.readFileSync('pages/' + page + '.html', 'utf8');
        assert.match(html.split('</head>')[0], /<meta http-equiv="Content-Security-Policy" content="form-action 'none'">/);
        const source = page === 'cs' ? lobby : html;
        const forms = [...source.matchAll(/<form\b[^>]*>/g)];
        assert.equal(forms.length, { cs: 1, login: 4, profile: 4 }[page]);
        for (const [tag] of forms) assert.match(tag, /\bmethod="post"/i);
    }
});

const name = "小鱼 <青队> & O'Neil";
const text = '小鱼 &lt;青队&gt; &amp; O&#39;Neil';
const phases = ['CaptainSelection', 'Roll', 'PlayerDraft', 'MapBan', 'SidePick', 'PreGameSetup', 'PostGameAccusation', 'Scoreboard'];
// Each GAME_STATE callback owns a new lexical scope, even when it reuses the same view.
const renderPhases = '{\n' + between("if (state.phase === 'CaptainSelection')", '\n        });') + '\n}';
const helpers = between('function htmlEscape(', 'function renderSafeTaskRichText(') +
    between('const MAP_THUMBNAILS =', 'function getLevelColor(');

test('team-only scoreboard keeps the result and demo without stale scores or import prompts', () => {
    const state = {
        phase: 'Scoreboard', personalStatsEnabled: false, matchId: 'match',
        players: { a: { finalScore: 25, role: 'Player' } },
        liveGameData: { scoreA: 13, scoreB: 8, winnerTeam: 'A', demoSegments: ['match.dem'] },
        formalServer: { stage: 'closed' },
    };
    const extraDiv = { innerHTML: '' };
    const ctx = vm.createContext({ state, extraDiv, isAdmin: true, undercoverEnabled: false,
        isDuel: false, renderPostmatchPanels() {} });
    vm.runInContext(helpers, ctx);
    vm.runInContext(renderPhases, ctx);
    assert.match(extraDiv.innerHTML, /A队 13 : 8 B队/);
    assert.match(extraDiv.innerHTML, /胜者：A队/);
    assert.match(extraDiv.innerHTML, /下载 Demo/);
    assert.doesNotMatch(extraDiv.innerHTML, /score-detail-table|postmatch-panels|导入|等待主裁/);
});

test('chaos rotation preserves a valid interval and ignores removed controls on old rooms', () => {
    const ctx = vm.createContext({ window: {} });
    vm.runInContext(fs.readFileSync('public/js/entertainment-settings.js', 'utf8'), ctx);
    const { read, presetName, presetValues, poolMessage } = ctx.window.CaorenSettings;
    const chaos = read('chaos', { css_chaos_interval: '4' });
    assert.equal(chaos.css_chaos_interval, '4');
    assert.equal(chaos.css_chaos_recent, '1');
    const legacy = read('chaos', { css_chaos_interval: '26', css_chaos_exclusive: 'false' });
    assert.equal(legacy.css_chaos_interval, '1');
    assert.equal(legacy.css_chaos_exclusive, undefined);
    assert.equal(presetName('chaos', legacy), '标准轮盘');
    assert.equal(presetName('random', read('random')), '标准乱斗');
    for (const [label, expected] of Object.entries({
        '标准乱斗': '4.4.2.1.3.4', '富豪乱斗': '8.4.3.2.5.2', '穷鬼乱斗': '3.2.2.1.1.6',
        '原汁原味': '100.0.0.0.0', '标准轮盘': '15.25.35.20.5',
        '疯狂轮盘': '0.10.30.40.20', '彻底疯狂': '0.0.0.0.100',
    })) {
        const mode = label.endsWith('乱斗') ? 'random' : 'chaos';
        const settings = presetValues(mode, label);
        assert.equal(Object.values(settings).join('.'), expected);
        assert.equal(presetName(mode, read(mode, settings)), label);
    }
    const cards = ['B', 'A', 'A', 'S'].map((quality, key) => ({ quality, key: String(key) }));
    assert.match(poolMessage('css_random_cards', cards, new Set(['1', '2', '3'])), /取消首蓝/);
    assert.match(poolMessage('css_random_cards', cards, new Set(['1', '2'])), /至少/);
    assert.match(poolMessage('css_chaos_mods', [], new Set()), /不叠加/);
});


function presetsFixture() {
    const context = vm.createContext({ window: {}, TextEncoder, TextDecoder, atob, btoa });
    for (const script of ['entertainment-catalog', 'entertainment-settings', 'entertainment-presets']) {
        vm.runInContext(fs.readFileSync('public/js/' + script + '.js', 'utf8'), context);
    }
    return context.window.CaorenPresets;
}

test('custom presets round-trip complete panel values without room or administrator data', () => {
    const { snapshot, encode, decode } = presetsFixture();
    const chaos = snapshot('chaos', { css_chaos_recent: 'false', css_chaos_mods: 'none' });
    assert.deepEqual({ ...chaos }, {
        css_chaos_weights: '15.25.35.20.5', css_chaos_recent: '0', css_chaos_interval: '1',
        css_chaos_games: 'all', css_chaos_mods: 'none',
    });
    const random = snapshot('random', { css_random_cards: 'quick_dash.ant.sniper_specialist', css_random_upgrade: '0' });
    assert.equal(Object.keys(random).length, 9);
    assert.equal(random.css_random_freeze, '25');
    for (const [mode, values] of [['random', random], ['chaos', chaos]]) {
        const entry = { version: 1, mode, name: '周六 <队友> 🎲', values };
        const code = encode(entry);
        assert.deepEqual({ ...decode(' ' + code + '\n', mode) }, entry);
        assert.throws(() => decode(code, mode === 'random' ? 'chaos' : 'random'), /不属于/);
        assert.throws(() => decode(code.slice(0, -3), mode), /分享码/);
        assert.throws(() => encode({ ...entry, sessionId: 'private' }), /格式/);
    }
});

test('unsupported and damaged presets cannot be silently repaired by room defaults', () => {
    const { snapshot, decode } = presetsFixture();
    const entry = { version: 1, name: '夜场', mode: 'chaos', values: snapshot('chaos') };
    const code = data => 'CTP1.' + Buffer.from(JSON.stringify(data)).toString('base64url');
    assert.throws(() => decode(code({ ...entry, version: 2 }), 'chaos'), /版本/);
    assert.throws(() => decode(code({ ...entry, values: {} }), 'chaos'), /缺失/);
    assert.throws(() => decode(code({ ...entry, name: '标准轮盘' }), 'chaos'), /内置/);
    for (const patch of [
        { css_chaos_games: 'F01.F99' }, { css_chaos_mods: 'H01.H01' }, { css_chaos_mods: 'retired' },
        { css_chaos_recent: false }, { css_chaos_interval: '6' }, { css_chaos_weights: '15.25.35.20.4' },
        { css_chaos_weights: '00.0.0.0.100' }, { css_random_income: '8' }, { mp_warmuptime: '20' },
    ]) assert.throws(() => decode(code({ ...entry, values: { ...entry.values, ...patch } }), 'chaos'));
    for (const patch of [
        { css_random_cards: 'ant.quick_dash' }, { css_random_cards: 'ant.quick_dash.ant' },
        { css_random_freeze: '14' }, { css_random_income: '5;quit' }, { css_random_income: 8 },
    ]) assert.throws(() => snapshot('random', patch));
});

test('local presets isolate origin, account and mode, and never overwrite stale or failed writes', () => {
    const { snapshot, library } = presetsFixture();
    const records = new Map();
    const storage = { getItem: key => records.get(key) ?? null, setItem: (key, value) => records.set(key, value) };
    const open = (origin = 'https://first.test', user = 'admin', mode = 'random') => library(storage, origin, user, mode);
    const first = open();
    const otherWindow = open();
    const entry = { version: 1, mode: 'random', name: '通宵', values: snapshot('random') };
    assert.equal(first.save(entry), true);
    assert.equal(open().list().length, 1);
    assert.equal(open('https://second.test').list().length, 0);
    assert.equal(open(undefined, 'another').list().length, 0);
    assert.equal(open(undefined, undefined, 'chaos').list().length, 0);
    assert.throws(() => otherWindow.save(entry), /列表已变化/);
    entry.values.css_random_income = '10';
    assert.equal(first.save(entry), false);
    assert.equal(open().list()[0].values.css_random_income, '4');
    assert.equal(first.save(entry, true), true);
    assert.equal(open().list()[0].values.css_random_income, '10');
    const saved = first.list()[0];
    const write = storage.setItem;
    storage.setItem = () => { throw new Error('quota'); };
    assert.throws(() => first.remove(saved), /存储/);
    assert.equal(first.list().length, 1);
    storage.setItem = write;
    first.remove(saved);
    assert.equal(open().list().length, 0);
});

test('a preset uses only the current host proof and confirmed mode fields, without queuing a retry', async () => {
    const requests = [];
    const panel = {};
    const values = presetsFixture().snapshot('chaos');
    const state = { matchOptions: { gameModeId: 'chaos' } };
    const ctx = vm.createContext({
        AbortSignal,
        document: { getElementById: () => panel },
        window: { _currentGameState: state },
        ws: { connected: true, timeout: () => ({ emitWithAck: async () => 'local-proof' }) },
        fetch: async (path, options) => {
            requests.push({ path, body: JSON.parse(options.body) });
            return { ok: true, json: async () => ctx.reply };
        },
        syncMatchOptionsPanel() {},
    });
    vm.runInContext(between('async function postMatchAdmin(', 'async function saveMatchOptions('), ctx);
    const apply = current => ctx.applyEntertainmentPreset('chaos', values, () => current);
    await assert.rejects(apply(false), /变化/);
    assert.equal(requests.length, 0);
    ctx.reply = { success: false, error: '拒绝' };
    await assert.rejects(apply(true), /拒绝/);
    ctx.reply = { success: true, matchOptions: { gameModeId: 'chaos', gameModeCvarOverrides: {} } };
    await assert.rejects(apply(true), /不一致/);
    assert.equal(ctx.window._currentGameState, state);
    assert.equal(ctx.window._pendingMatchOptions, undefined);
    ctx.reply.matchOptions.gameModeCvarOverrides = values;
    const inFlight = apply(true);
    await assert.rejects(apply(true), /当前操作/);
    await inFlight;
    assert.equal(panel.inert, false);
    assert.equal(ctx.window._modeSave, null);
    assert.equal(ctx.window._currentGameState.matchOptions, ctx.reply.matchOptions);
    assert.equal(requests.length, 3);
    for (const request of requests) assert.deepEqual(request, {
        path: '/api/admin/game-mode', body: { gameModeId: 'chaos', cvarOverrides: { ...values } },
    });
});

for (const isAdmin of [false, true]) test('nicknames remain literal text throughout the ' + (isAdmin ? 'admin' : 'player') + ' view', () => {
    const players = {
        a: { playerId: 'a', name, role: 'Player', rosterTeam: 'A', isReady: true },
        b: { playerId: 'b', name, role: 'Player', rosterTeam: 'B', isReady: true },
        c: { playerId: 'c', name, role: 'Player' },
        host: { playerId: 'host', name: 'Host', role: 'Admin' },
    };
    const state = {
        players, captains: { A: 'a', B: 'b' }, rollValues: { A: 1, B: 2 },
        teams: { A: { players: ['a'] }, B: { players: ['b'] } }, draftOrder: ['A'], draftIndex: 0,
        mapPool: ['Mirage'], bannedMaps: [], mapVote: { team: 'A', votes: { a: 'Mirage' } },
        sideVote: { team: 'A', votes: { a: 'CT' } }, accusations: { a: { own: null, enemy: 'b' } },
    };
    const currentPlayer = isAdmin ? players.host : players.a;
    const extraDiv = { innerHTML: '' };
    const ctx = vm.createContext({
        state, extraDiv, currentPlayer, myPlayerId: currentPlayer.playerId, isAdmin,
        undercoverEnabled: true, isDuel: false, getTimerSecondsText: () => '15',
        renderPostmatchPanels() {}, renderDuelControlPanel: () => '', renderCaorenMatchRuntimePanel: () => '',
        resolveAbilityPreGameRenderDecision: () => ({}), getLiveSide: () => '', getExpectedSide: () => ({}), isSideMismatch: () => false,
    });
    vm.runInContext(helpers, ctx);
    for (const phase of phases) {
        state.phase = phase;
        extraDiv.innerHTML = '';
        vm.runInContext(renderPhases, ctx);
        assert.ok(extraDiv.innerHTML.includes(text), phase + ' must display the name');
        assert.ok(!extraDiv.innerHTML.includes('<青队>'), phase + ' must keep punctuation as text');
        assert.ok(!extraDiv.innerHTML.includes('&amp;lt;'), phase + ' must escape exactly once');
        assert.doesNotMatch(extraDiv.innerHTML, /on\w+="[^"]*(?:小鱼|O&#39;Neil)/);
    }
});

test('completed teams show only roster confirmation, including restored or pre-assigned teams', () => {
    const state = {
        phase: 'PlayerDraft', players: {
            a: { playerId: 'a', name: '队长甲', role: 'Player', rosterTeam: 'A' },
            b: { playerId: 'b', name: '队长乙', role: 'Player', rosterTeam: 'B' },
        },
        teams: { A: { players: ['a'] }, B: { players: ['b'] } },
        captains: { A: 'a', B: 'b' }, draftOrder: ['A'], draftIndex: 1,
    };
    for (const isAdmin of [true, false]) {
        const extraDiv = { innerHTML: '' };
        const ctx = vm.createContext({ state, extraDiv, isAdmin, myPlayerId: 'a',
            phaseAction: () => ({}), getTimerSecondsText: () => '0' });
        vm.runInContext(helpers, ctx);
        for (const active of [true, false]) {
            state.draftCaptainsActive = active;
            vm.runInContext(renderPhases, ctx);
            assert.doesNotMatch(extraDiv.innerHTML, /倒计时|等待房主开始|等待管理员开始|当前轮次|本轮选人|预分队/);
            assert.match(extraDiv.innerHTML, /确认分队/);
            assert.equal(extraDiv.innerHTML.includes('advancePhase()'), isAdmin);
        }
        assert.match(extraDiv.innerHTML, /队长甲/);
        assert.match(extraDiv.innerHTML, /队长乙/);
    }
});

test('the kick button resolves the display name as data when clicked', () => {
    const buttonTemplate = between('const kickOp =', 'const adminOps =');
    assert.ok(buttonTemplate.includes('data-kick-player='));
    assert.doesNotMatch(buttonTemplate, /onclick=|p\.name/);
    let click, kicked;
    vm.runInNewContext(between("document.getElementById('player-list').addEventListener", "ws.on('GAME_STATE'"), {
        document: { getElementById: () => ({ addEventListener: (_, handler) => { click = handler; } }) },
        window: { _currentGameState: { players: { a: { playerId: 'a', name } } } },
        kickPlayer: (id, displayName) => { kicked = [id, displayName]; },
    });
    click({ target: { closest: () => ({ dataset: { kickPlayer: 'a' } }) } });
    assert.deepEqual(kicked, ['a', name]);
});

test('match settings send a proof obtained from the current connection', async () => {
    let sent;
    const ctx = vm.createContext({
        ws: { connected: true, timeout: () => ({ emitWithAck: async event => { assert.equal(event, 'MATCH_ADMIN_SESSION'); return 'local-proof'; } }) },
        fetch: (path, options) => { sent = { path, options }; },
    });
    vm.runInContext(between('async function postMatchAdmin(', 'async function saveMatchOptions('), ctx);
    await ctx.postMatchAdmin('/api/admin/game-mode', { gameModeId: 'competitive' });
    assert.equal(sent.options.headers.Authorization, 'Bearer local-proof');
    assert.deepEqual(JSON.parse(sent.options.body), { gameModeId: 'competitive' });
    sent = undefined;
    ctx.ws.connected = false;
    await assert.rejects(ctx.postMatchAdmin('/api/admin/game-mode'));
    assert.equal(sent, undefined);
});

test('the phase prompt only offers an action that can be taken now', () => {
    const ctx = vm.createContext({});
    vm.runInContext(between('function phaseDisplayName(', 'function renderPregameReadinessCard(')
        + between('function readySummary(', 'function renderCaorenMatchRuntimePanel('), ctx);
    const a = { role: 'Player', rosterTeam: 'A', lobbyReady: 'self' };
    const b = { role: 'Player' };
    const state = { phase: 'Lobby', players: { a, b } };
    assert.equal(ctx.phaseAction({ ...state, matchOptions: { gameModeId: 'rush' } }).warmup, true);
    assert.equal(ctx.phaseAction({ ...state, matchOptions: { gameModeId: 'ability' } }).warmup, undefined);
    assert.match(ctx.phaseAction(state).reason, /1 人未准备/);
    b.lobbyReady = 'self';
    assert.match(ctx.phaseAction(state).label, /队长/);
    state.phase = 'PlayerDraft';
    assert.match(ctx.phaseAction(state).reason, /分配 1 人/);
    b.rosterTeam = 'B';
    assert.match(ctx.phaseAction(state).label, /地图/);
    state.phase = 'SidePick';
    state.matchOptions = { gameModeId: 'ability', abilityModeEnabled: true, abilityBanCountPerTeam: 1 };
    assert.match(ctx.phaseAction(state).label, /异能禁用/);
    state.matchOptions.abilityBanCountPerTeam = 0;
    assert.match(ctx.phaseAction(state).label, /异能选角/);
    state.phase = 'AbilityBan';
    assert.ok(ctx.phaseAction(state).reason);
    state.abilityBanState = { resolvedAbilityIds: [] };
    assert.match(ctx.phaseAction(state).label, /异能选角/);
    state.phase = 'AbilityDraft';
    state.abilityDraftState = { currentBatchIndex: 0, batches: [{}] };
    assert.ok(ctx.phaseAction(state).reason);
    state.abilityDraftState.currentBatchIndex++;
    assert.match(ctx.phaseAction(state).label, /赛前配置/);
    state.phase = 'PreGameSetup';
    state.matchOptions = { matchRuntimeEnabled: true, matchController: 'caoren' };
    state.formalServerAvailable = true;
    assert.match(ctx.phaseAction(state).reason, /开服候场/);
    state.formalServer = { stage: 'ready' };
    const seat = { connected: false, confirmed: true, onExpectedSide: true };
    state.matchRuntime = { stage: 'readyCheck', readySeats: [seat] };
    assert.match(ctx.phaseAction(state).reason, /1 人未就绪/);
    seat.connected = true;
    assert.match(ctx.phaseAction(state).reason, /全员就绪/);
    seat.onExpectedSide = false;
    assert.match(ctx.phaseAction(state).reason, /未就绪/);
});

test('a confirmation overlay cannot retarget a replacement room or a newer roster', async () => {
    const listeners = {};
    const calls = [];
    const notices = [];
    const state = { playerTurn: 'room#1' };
    const window = { _currentGameState: state, _currentPlayer: { role: 'Admin' } };
    const ctx = vm.createContext({
        window, myPlayerId: 'host',
        document: {
            getElementById: () => null, querySelector: () => null,
            addEventListener: (name, fn) => { listeners[name] = fn; },
            dispatchEvent: event => listeners[event.type](event),
        },
        CustomEvent: class { constructor(type, data) { this.type = type; this.detail = data.detail; } },
        ws: { connected: true, emit: (_, payload) => calls.push(payload) },
        showLobbyNotice: message => notices.push(message),
        caorenConfirm: async () => true,
    });
    vm.runInContext(fs.readFileSync('public/js/caoren-dialog.js', 'utf8'), ctx);
    listeners.DOMContentLoaded();
    window.caorenConfirm = async () => true;
    vm.runInContext(between("document.addEventListener('caoren:terminate-confirmed'", 'let myPlayerId') +
        between('function emitTurnAction(', 'function doRoll(') + between('async function kickPlayer(', 'function voteMap('), ctx);
    const trigger = { id: 'terminate-game-btn', dataset: { confirmEvent: 'caoren:terminate-confirmed', confirmContext: state.playerTurn } };
    const click = () => listeners.click({ target: { closest: () => trigger }, preventDefault() {}, stopPropagation() {} });
    const staleClose = click();
    const staleKick = ctx.kickPlayer('a', 'A');
    trigger.dataset.confirmContext = state.playerTurn = 'room#2';
    await Promise.all([staleClose, staleKick]);
    assert.equal(calls.length, 0);
    assert.ok(notices.length);
    await click();
    await ctx.kickPlayer('a', 'A');
    assert.deepEqual(calls.map(p => [p.action, p.playerTurn]), [
        ['TERMINATE_GAME', 'room#2'], ['KICK_PLAYER', 'room#2'],
    ]);
});

test('公告旧读取、保存中的新草稿和其他窗口的更新按各自版本显示', async () => {
    const fields = {};
    for (const key of ['public', 'title', 'body', 'enabled', 'title-input', 'editor', 'admin-status'])
        fields[key] = { style: {}, value: '', innerHTML: '', checked: false };
    const replies = [];
    const notices = [];
    const request = () => new Promise(resolve => replies.push(announcement => resolve({
        ok: true, json: async () => ({ success: true, announcement }),
    })));
    const ctx = vm.createContext({
        window: {}, document: { getElementById: id => fields[id.slice('lobby-announcement-'.length)] },
        fetch: request, postMatchAdmin: request, showLobbyNotice: message => notices.push(message),
        caorenConfirm: async () => true,
    });
    vm.runInContext(between('function renderLobbyAnnouncement(', 'function getPendingMatchOptions('), ctx);
    const message = (updatedAt, title) => ({ enabled: true, html: title, title, updatedAt });
    const old = ctx.refreshLobbyAnnouncement();
    ctx.renderLobbyAnnouncement(message(2, '新版'));
    replies.shift()(message(1, '迟到的旧公告'));
    await old;
    assert.equal(fields.title.textContent, '新版');
    const input = fields['title-input'];
    input.value = '编辑中';
    fields.editor.innerHTML = '未保存';
    ctx.renderLobbyAnnouncement(message(3, '另一窗口已保存'));
    assert.equal(fields.title.textContent, '另一窗口已保存');
    assert.equal(input.value, '编辑中');
    assert.equal(fields.editor.innerHTML, '未保存');
    const saving = ctx.saveLobbyAnnouncement();
    const repeat = ctx.saveLobbyAnnouncement();
    assert.equal(replies.length, 1);
    input.value = '继续修改';
    replies.shift()(message(4, '编辑中'));
    await Promise.all([saving, repeat]);
    assert.equal(input.value, '继续修改');
    assert.match(fields['admin-status'].textContent, /未保存|保留/);
    const next = ctx.saveLobbyAnnouncement();
    replies.shift()(message(5, '继续修改'));
    await next;
    assert.equal(fields.title.textContent, '继续修改');
    assert.match(fields['admin-status'].textContent, /已保存/);
});

test('任务编辑器保存的是当前 JSON 草稿；无效输入、存储空间不足和旧确认不丢草稿', async () => {
    const draft = description => ({
        cells: { A1: { description } }, lines: [['A1']], replacementTask: { level: 4, description: '' },
    });
    const fields = new Map();
    function getElementById(id) {
        if (!fields.has(id)) fields.set(id, {
            value: '', style: { display: 'block' }, classList: { add() {}, remove() {} },
        });
        return fields.get(id);
    }
    const text = getElementById('template-json-textarea');
    const storage = new Map();
    const notices = [];
    const calls = [];
    let full = false;
    const window = { _editingTemplate: draft('旧模板'), _currentGameState: { playerTurn: 'first', phase: 'Lobby' } };
    const ctx = vm.createContext({
        window, document: { getElementById }, myPlayerId: 'admin',
        selectTplCell(id) { getElementById('shown').value = window._editingTemplate.cells[id].description; },
        showLobbyNotice: (message, level) => notices.push({ message, level }),
        caorenConfirm: async () => true, caorenPrompt: async () => '命名预设',
        localStorage: {
            setItem(key, value) { if (full) throw new Error('quota'); storage.set(key, value); },
            getItem: key => storage.get(key),
        },
        ws: { connected: true, emit: (name, data) => calls.push({ name, data }) },
    });
    vm.runInContext(between('function emitTurnAction(', 'function doRoll(')
        + between('async function createTaskPresetFromEditor(', 'function selectedTaskPresetId(')
        + between('function switchTemplateTab(', 'function renderTplPreview(')
        + between('function getTemplateExportTarget(', 'Object.assign(window, {')
        + between('function closeTemplateModal(', 'function renderTaskPresetOptions('), ctx);
    text.value = JSON.stringify(draft('新草稿'));
    ctx.saveTemplateToLocal();
    const key = 'caorenCupTaskTemplateBackup';
    assert.deepEqual(JSON.parse(storage.get(key)), draft('新草稿'));
    await ctx.createTaskPresetFromEditor();
    assert.equal(calls[0].data.payload.taskTemplate.cells.A1.description, '新草稿');
    text.value = '{';
    ctx.saveTemplateToLocal();
    assert.equal(notices.at(-1).level, 'error');
    assert.deepEqual(JSON.parse(storage.get(key)), draft('新草稿'));
    text.value = JSON.stringify({ ...draft('坏模板'), lines: [['unknown']] });
    await ctx.saveTemplateFromJson();
    assert.equal(calls.length, 1);
    assert.equal(getElementById('template-modal').style.display, 'block');
    text.value = JSON.stringify(draft('重试'));
    full = true;
    ctx.saveTemplateToLocal();
    assert.equal(notices.at(-1).level, 'error');
    full = false;
    ctx.saveTemplateToLocal();
    assert.deepEqual(JSON.parse(storage.get(key)), draft('重试'));
    storage.set(key, 'null');
    ctx.loadTemplateFromLocal();
    assert.equal(notices.at(-1).level, 'error');
    assert.equal(text.value, JSON.stringify(draft('重试')));
    const save = ctx.saveTemplateFromJson();
    window._currentGameState.playerTurn = 'second';
    await save;
    assert.equal(calls.length, 1);
    assert.equal(getElementById('template-modal').style.display, 'block');
    ctx.switchTemplateTab('visual');
    assert.equal(window._editingTemplate.cells.A1.description, '重试');
    ctx.switchTemplateTab('json');
    const history = [];
    window._taskTemplateHistory = { record: entry => history.push(entry.cells.A1.description), reset() {} };
    text.value = JSON.stringify(draft('未切换的 JSON 草稿'));
    storage.set(key, JSON.stringify(draft('读取备份')));
    ctx.loadTemplateFromLocal();
    assert.deepEqual(history, ['未切换的 JSON 草稿', '读取备份']);
    ctx.switchTemplateTab('visual');
    assert.equal(getElementById('shown').value, '读取备份');
    ctx.ws.connected = false;
    await ctx.saveTemplate();
    assert.equal(calls.length, 1);
    assert.equal(getElementById('template-modal').style.display, 'block');
    ctx.ws.connected = true;
    await ctx.saveTemplate();
    assert.equal(calls[1].data.payload.taskTemplate.cells.A1.description, '读取备份');
    assert.equal(calls[1].data.playerTurn, 'second');
    assert.equal(getElementById('template-modal').style.display, 'none');
});
