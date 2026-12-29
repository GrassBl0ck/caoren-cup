const assert = require('node:assert/strict');
const test = require('node:test');
const { connectGameServer, connectCasualGame, copyCasualCommand, parseDestination, steamAddress } = require('../src/game-connect');
const { inspectWindowsSteam, readPersonaName, steamIdFromAccountId } = require('../src/windows-steam');

const publicServer = {
  success: true, online: true, joinAllowed: true, connectUrl: 'steam://connect/play.example.org:39841',
};
const lookup = async () => [{ address: '192.0.2.18', family: 4 }];

test('quick play checks the administrator switch before starting CS2 and immediately before Steam dispatch', async () => {
  const closed = { ...publicServer, quickPlayOpen: false, quickPlayRevision: 2 };
  const open = { ...publicServer, quickPlayOpen: true, quickPlayRevision: 1 };
  const launches = [];
  const shell = { openExternal: async url => launches.push(url) };
  let state = closed;
  const read = async () => state;
  const steam = {
    inspect: async () => ({ ok: true, steamId: 'current', running: false }),
    prepareWorkshop: async () => { state = closed; return { ok: true }; },
    launchWorldwide: async () => launches.push('launch'),
    lookup,
  };
  assert.equal((await connectCasualGame(shell, read, steam)).reason, 'quick_play_closed');
  state = open;
  assert.equal((await connectCasualGame(shell, read, steam)).reason, 'quick_play_closed');
  state = open;
  const running = {
    inspect: async () => ({ ok: true, running: true, steamId: 'current' }), lookup,
    preparePlay: async () => { state = closed; },
  };
  assert.equal((await connectCasualGame(shell, read, running)).reason, 'quick_play_closed');
  assert.deepEqual(launches, []);
  assert.equal((await connectGameServer(shell, publicServer.connectUrl, running, 'current')).ok, true);
  assert.deepEqual(launches, ['steam://connect/192.0.2.18:39841']);
});

test('home copy is checked after DNS and fails closed on revocation, an unavailable service or a new revision', async () => {
  const copied = [];
  const clipboard = { writeText: text => copied.push(text) };
  const open = { ...publicServer, quickPlayOpen: true, quickPlayRevision: 1 };
  for (const latest of [null, { ...open, quickPlayOpen: false }, { ...open, quickPlayRevision: 3 }]) {
    let state = open;
    const result = await copyCasualCommand(clipboard, async () => state, async () => {
      state = latest;
      return lookup();
    });
    assert.equal(result.ok, false);
  }
  assert.deepEqual(copied, []);
  assert.equal((await copyCasualCommand(clipboard, async () => open, lookup)).ok, true);
  assert.deepEqual(copied, ['connect 192.0.2.18:39841']);
});

test('play preparation is awaited after resolution; switching Steam or cancelling prevents dispatch', async () => {
  const order = [];
  const id = '76561198000000001';
  let current = id;
  const controller = new AbortController();
  const steam = {
    inspect: async () => ({ ok: true, running: true, steamId: current }),
    lookup: async () => { order.push('resolve'); return [{ address: '192.0.2.42' }]; },
    preparePlay: async steamId => {
      await new Promise(resolve => setImmediate(resolve));
      order.push(steamId);
    },
  };
  const join = () => connectGameServer({ openExternal: async () => order.push('dispatch') },
    'steam://connect/example.invalid:39841', steam, id, controller.signal);
  assert.equal((await join()).ok, true);
  assert.deepEqual(order, ['resolve', id, 'dispatch']);
  order.length = 0;
  steam.lookup = async () => { current = '76561198000000002'; return [{ address: '192.0.2.42' }]; };
  assert.equal((await join()).reason, 'match_steam_locked');
  assert.deepEqual(order, []);
  current = id;
  steam.lookup = async () => [{ address: '192.0.2.42' }];
  steam.preparePlay = async () => { controller.abort(); };
  assert.equal((await join()).reason, 'game_connect_cancelled');
  assert.deepEqual(order, []);
});

test('quick play uses the configured server with the active Steam account and prepares workshop resources', async () => {
  const events = [];
  const steam = {
    lookup,
    inspect: async () => ({ ok: true, running: true, steamId: 'active' }),
    prepareWorkshop: async (state, address) => {
      events.push([state.steamId, address]);
      return { ok: true };
    },
  };
  const shell = { openExternal: async url => events.push(url) };
  const read = async () => { events.push('status'); return publicServer; };
  assert.deepEqual(await connectCasualGame(shell, read, steam), { ok: true });
  assert.deepEqual(events, ['status', ['active', 'play.example.org:39841'], 'status', 'steam://connect/192.0.2.18:39841']);
});

test('Steam handoff refreshes dynamic DNS, prefers IPv4 and never dispatches an unresolved name', async () => {
  const opened = [];
  const shell = { openExternal: async url => opened.push(url) };
  let ip = '192.0.2.12';
  const steam = {
    inspect: async () => ({ ok: true, running: true }),
    lookup: async host => {
      assert.equal(host, 'play.example.org');
      if (!ip) throw Error('unavailable');
      return [{ address: '2001:db8::1' }, { address: ip }];
    },
  };
  const join = () => connectCasualGame(shell, async () => publicServer, steam);
  assert.equal((await join()).ok, true);
  ip = '192.0.2.13';
  assert.equal((await join()).ok, true);
  ip = undefined;
  assert.equal((await join()).reason, 'game_dns_failed');
  assert.deepEqual(opened, ['steam://connect/192.0.2.12:39841', 'steam://connect/192.0.2.13:39841']);
});

test('literal destinations do not need DNS; invalid ports, paths and commands are rejected', async () => {
  const noLookup = async () => { throw Error('unexpected DNS lookup'); };
  for (const address of ['127.0.0.1:27015', '[2001:db8::2]:39841', '192.0.2.1']) {
    assert.equal(await steamAddress(parseDestination('steam://connect/' + address), noLookup), address);
  }
  for (const address of ['host:0', 'host:65536', 'host:abc', 'host/extra', '[xx]:27015', 'host;quit']) {
    assert.equal(parseDestination('steam://connect/' + address), null);
  }
});

test('quick play never opens Steam for an offline, reserved or malformed destination', async () => {
  const calls = [];
  const shell = { openExternal: async url => calls.push(url) };
  const steam = { inspect: async () => calls.push('inspect') };
  for (const [fields, reason] of [
    [{ success: false }, 'server_status_unavailable'],
    [{ online: false }, 'server_offline'],
    [{ joinAllowed: false, casualJoinAllowed: true }, 'casual_unavailable'],
    [{ casualJoinAllowed: false }, 'casual_unavailable'],
    [{ connectUrl: 'https://example.org/' }, 'game_connect_url_invalid'],
  ]) {
    const result = await connectCasualGame(shell, async () => ({ ...publicServer, ...fields }), steam);
    assert.deepEqual(result, { ok: false, reason });
  }
  assert.deepEqual(calls, []);
});

test('quick play checks the server again after launch and does not follow a changed address or a newly reserved match', async () => {
  const opened = [];
  for (const change of [{ casualJoinAllowed: false }, { connectUrl: 'steam://connect/other.example.org' }, null]) {
    let running = false;
    const steam = {
      lookup,
      inspect: async () => ({ ok: true, running, steamId: 'current' }),
      launchWorldwide: async () => { running = true; },
      waitForGame: async () => true,
    };
    const read = async () => {
      if (!running) return publicServer;
      if (!change) throw Error('unreachable');
      return { ...publicServer, ...change };
    };
    const result = await connectCasualGame({ openExternal: async url => opened.push(url) }, read, steam);
    assert.equal(running, true);
    assert.equal(result.ok, false);
  }
  assert.deepEqual(opened, []);
});

test('game connection waits for the OS launch request and surfaces failure', async () => {
  const url = 'steam://connect/192.0.2.1:27015';
  const opened = [];
  assert.deepEqual(await connectGameServer({ openExternal: async value => opened.push(value) }, url), { ok: true });
  assert.deepEqual(opened, [url]);
  assert.deepEqual(await connectGameServer({ openExternal: async () => { throw Error('No Steam handler'); } }, url),
    { ok: false, reason: 'steam_launch_failed' });
});

test('an absent or non-game connection address produces no launch', async () => {
  let launches = 0;
  for (const url of [undefined, '', 'https://cup.example.org/', 'steam://']) {
    assert.deepEqual(await connectGameServer({ openExternal: async () => launches++ }, url),
      { ok: false, reason: 'game_connect_url_invalid' });
  }
  assert.equal(launches, 0);
});

test('leaving during a cold start cancels the wait and permits another join', async () => {
  const controller = new AbortController();
  const sent = [];
  const shell = { openExternal: async url => sent.push(url) };
  const steam = {
    inspect: async () => ({ ok: true, running: false, steamId: 'current' }),
    launchWorldwide: async () => {},
    waitForGame: async signal => {
      assert.equal(signal, controller.signal);
      controller.abort();
      return !signal.aborted;
    },
    lookup,
  };
  const connect = signal => connectGameServer(shell, publicServer.connectUrl, steam, 'current', signal);
  assert.equal((await connect(controller.signal)).reason, 'game_connect_cancelled');
  assert.deepEqual(sent, []);
  steam.inspect = async () => ({ ok: true, running: true, steamId: 'current' });
  assert.equal((await connect(new AbortController().signal)).ok, true);
  assert.equal(sent.length, 1);
});

test('cold start uses the worldwide launch route and a running game receives the connect link', async () => {
  const url = 'steam://connect/192.0.2.1:27015';
  const calls = [];
  const shell = { openExternal: async value => calls.push(['existing', value]) };
  const steamExe = 'D:/Steam/steam.exe';
  const steam = {
    inspect: async () => ({ ok: true, steamExe, running: false }),
    launchWorldwide: async executable => calls.push(['worldwide', executable]),
    waitForGame: async () => {
      calls.push(['waiting']);
      steam.inspect = async () => ({ ok: true, steamExe, running: true, perfectWorld: false });
      return true;
    },
  };
  assert.deepEqual(await connectGameServer(shell, url, steam), { ok: true });
  steam.inspect = async () => ({ ok: true, steamExe, running: true, perfectWorld: false });
  assert.deepEqual(await connectGameServer(shell, url, steam), { ok: true });
  steam.inspect = async () => ({ ok: true, steamExe, running: true, perfectWorld: true });
  assert.deepEqual(await connectGameServer(shell, url, steam), { ok: false, reason: 'cs2_perfect_world_running' });
  assert.deepEqual(calls, [
    ['worldwide', steamExe],
    ['waiting'],
    ['existing', url],
    ['existing', url],
  ]);
});

test('Steam detection executes under Windows PowerShell even if CS2 is not running',
  { skip: process.platform !== 'win32' }, async () => {
    const state = await inspectWindowsSteam();
    assert.notEqual(state.reason, 'steam_detection_failed');
  });

test('the active account selects its own persona independent of most recent flags', () => {
  const steamId = steamIdFromAccountId(1);
  assert.equal(steamId, '76561197960265729');
  assert.equal(steamIdFromAccountId(0), undefined);
  const loginUsers = '"users"\n{\n  "' + steamId + '"\n  {\n    "PersonaName" "当前玩家"\n  }\n'
    + '  "76561197960265730"\n  {\n    "PersonaName" "另一个用户"\n    "MostRecent" "1"\n  }\n}';
  assert.equal(readPersonaName(loginUsers, steamId), '当前玩家');
  assert.equal(readPersonaName(loginUsers, '76561197960265731'), undefined);
});

test('connection is not dispatched for the wrong account or if the game never finishes starting', async () => {
  const url = 'steam://connect/127.0.0.1:27015';
  const shell = { openExternal: () => assert.fail('unexpected connect request') };
  const steam = {
    inspect: async () => ({ ok: true, steamId: '76561198000000001', running: false }),
    launchWorldwide: async () => {},
    waitForGame: async () => false,
  };
  assert.deepEqual(await connectGameServer(shell, url, steam, '76561198000000002'), { ok: false, reason: 'match_steam_locked' });
  assert.deepEqual(await connectGameServer(shell, url, steam, '76561198000000001'), { ok: false, reason: 'cs2_start_timeout' });
});

test('resource preparation blocks launching before verification or after a canceled join', async () => {
  const url = 'steam://connect/play.caorencup.icu:27015';
  const shell = { openExternal: () => assert.fail('unexpected connection') };
  const controller = new AbortController();
  const steam = {
    inspect: async () => ({ ok: true, steamId: '76561198000000001', running: false }),
    launchWorldwide: () => assert.fail('unexpected game launch'),
    prepareWorkshop: async () => ({ ok: false, reason: 'workshop_update_failed' }),
  };
  assert.deepEqual(await connectGameServer(shell, url, steam), { ok: false, reason: 'workshop_update_failed' });
  steam.prepareWorkshop = async (_state, address, signal) => {
    assert.equal(address, 'play.caorencup.icu:27015');
    assert.equal(signal, controller.signal);
    controller.abort();
    return { ok: true };
  };
  assert.deepEqual(await connectGameServer(shell, url, steam, undefined, controller.signal),
    { ok: false, reason: 'game_connect_cancelled' });
});

test('after preparing official resources, the client checks the Steam account again before connecting', async () => {
  const url = 'steam://connect/play.caorencup.icu:27015';
  const calls = [];
  let account = '76561198000000001';
  const shell = { openExternal: async address => calls.push(['connect', address]) };
  const steam = {
    lookup,
    inspect: async () => ({ ok: true, steamId: account, steamExe: 'D:/Steam/steam.exe', running: true }),
    prepareWorkshop: async () => { calls.push(['verified']); return { ok: true }; },
  };
  assert.deepEqual(await connectGameServer(shell, url, steam, account), { ok: true });
  assert.deepEqual(calls, [['verified'], ['connect', 'steam://connect/192.0.2.18:27015']]);
  steam.prepareWorkshop = async () => { account = '76561198000000002'; return { ok: true }; };
  assert.deepEqual(await connectGameServer(shell, url, steam, account), { ok: false, reason: 'match_steam_locked' });
  assert.equal(calls.length, 2);
});
