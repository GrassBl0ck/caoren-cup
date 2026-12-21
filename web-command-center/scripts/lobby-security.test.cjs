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
const renderPhases = between("if (state.phase === 'CaptainSelection')", '\n        });');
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

test('chaos exclusive selection defaults on and keeps an explicit zero through the settings panel', () => {
    const select = { reportValidity: () => true };
    const pending = {};
    const ctx = vm.createContext({
        state: { availableGameModes: ['chaos'] }, gameModeId: 'chaos', editable: true,
        document: { getElementById: id => id === 'chaos-exclusive' ? select : null },
        serverOptions: {}, optionValue: (key, fallback) => pending[key] ?? fallback,
        setPendingMatchOption: (key, value) => { pending[key] = value; },
        scheduleMatchOptionsAutosave() {},
    });
    const render = new vm.Script('{' + between('const chaosLoaded =', 'gameModeInput.value = gameModeId') + '}');
    render.runInContext(ctx);
    assert.equal(select.value, '1');
    select.value = '0';
    select.onchange();
    render.runInContext(ctx);
    assert.equal(pending.css_chaos_exclusive, '0');
    assert.equal(select.value, '0');
    delete pending.css_chaos_exclusive;
    ctx.serverOptions.gameModeCvarOverrides = { css_chaos_exclusive: 'false' };
    render.runInContext(ctx);
    assert.equal(select.value, '0');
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
    const state = { phase: 'Lobby', desktopFormalRoom: true, players: { a, b } };
    assert.match(ctx.phaseAction(state).reason, /1 人未准备/);
    b.lobbyReady = 'self';
    assert.match(ctx.phaseAction(state).label, /队长/);
    state.phase = 'PlayerDraft';
    assert.match(ctx.phaseAction(state).reason, /分配 1 人/);
    b.rosterTeam = 'B';
    assert.match(ctx.phaseAction(state).label, /地图/);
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
