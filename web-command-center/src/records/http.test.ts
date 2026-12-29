import test from 'node:test';
import assert from 'node:assert/strict';
import { promises as fs } from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import express from 'express';
import { AddressInfo } from 'node:net';
import { once } from 'node:events';

test('authenticated bridge → permanent record → verified player; unrelated account sees no detail', async (t) => {
  const dir = await fs.mkdtemp(path.join(os.tmpdir(), 'records-http-'));
  const token = randomUUID();
  process.env.PLUGIN_TOKEN = token;
  process.env.CAOREN_RECORDS_ROOT = path.join(dir, 'records');
  // Load after the ephemeral test token is set. No live config or accounts.
  const { registerPluginRoutes } = require('../plugin-api');
  const { createInitialSession } = require('../session-manager');
  const { registerIdentityAuthRoutes } = require('../identity/auth-routes');
  const { IdentityStore } = require('../identity/identity-store');
  const { LobbyIdentityService } = require('../identity/identity-service');
  const { PlayerCenterSessionStore } = require('../identity/player-center-session-store');
  const { EphemeralTicketService } = require('../identity/auth-core');
  const { createTestLoginAccount } = require('../identity/test-account-helper');
  const app = express();
  const lobby = createInitialSession();
  const accounts = new IdentityStore(path.join(dir, 'identity.json'));
  const sessions = new PlayerCenterSessionStore(path.join(dir, 'sessions.json'));
  await Promise.all([accounts.load(), sessions.load()]);
  const service = new LobbyIdentityService(accounts);
  const tickets = new EphemeralTicketService();
  app.use(express.json({ limit: '1mb' }));
  registerPluginRoutes(app, {
    broadcastState() {},
    requestStateBroadcast() {},
    flushStateBroadcast() {},
    notifyMessage() {},
  });
  registerIdentityAuthRoutes(app, {
    service,
    playerCenterSessionStore: sessions,
    playerCenterBootstrapTickets: tickets,
    playerCenterMatchSocketTickets: new EphemeralTicketService(),
    getSession: () => lobby,
  });
  const server = app.listen(0, '127.0.0.1');
  t.after(async () => {
    server.closeAllConnections();
    await new Promise<void>((resolve) => server.close(() => resolve()));
    await fs.rm(dir, { recursive: true, force: true });
  });
  await once(server, 'listening');
  const url = 'http://127.0.0.1:' + (server.address() as AddressInfo).port + '/api/';
  const post = (route: string, body: unknown, headers = {}) =>
    fetch(url + route, {
      method: 'POST',
      headers: { 'content-type': 'application/json', ...headers },
      body: JSON.stringify(body),
    });
  async function login(steamId: string) {
    const { identity, account } = await createTestLoginAccount(service, { steamId, nickname: steamId });
    const issued = tickets.issue({ identityId: identity.identityId, accountUpdatedAt: account.updatedAt }, 30000);
    const res = await post('player-center/session', { sessionBootstrapTicket: issued.ticket });
    assert.equal(res.status, 200);
    return { cookie: res.headers.get('set-cookie')!.split(';')[0] };
  }
  const id = randomUUID(),
    player = '76561198000000001';
  const session = await login(player),
    other = await login('76561198000000002');
  const route = 'player-center/match/records';
  const packet = {
    schema: 1,
    id,
    mode: 'duel',
    map: 'de_dust2',
    start: 1000,
    end: 2000,
    version: 'test',
    state: 'complete',
    timeline: 0,
    round: {
      number: 1,
      seconds: 1,
      winner: 2,
      events: [],
      players: [{ id: player, name: '测试', team: 2, kills: 1, deaths: 0 }],
    },
  };
  const header = { 'x-caoren-plugin-token': token };
  assert.equal((await post('plugin/records', packet)).status, 401);
  const ack = await post('plugin/records', packet, header);
  assert.deepEqual(await ack.json(), { success: true, id });
  assert.equal((await post('plugin/records', { ...packet, start: 500 }, header)).status, 409);
  const details = { action: 'detail', id };
  assert.equal((await post(route, details, other)).status, 400);
  assert.equal((await post(route, { action: 'moderate', id, status: 'test', reason: 'x' }, session)).status, 400);
  const response: any = await (await post(route, details, session)).json();
  assert.equal(response.match.players[0].stats.kills, 1);
  assert.equal(response.match.players[0].result, 'win');
  assert.equal((await post(route, details, { ...session, origin: 'https://unrelated.invalid' })).status, 403);
  const chaos = {
    ...packet, mode: 'chaos', id: randomUUID(),
    round: { ...packet.round, gameId: 'F06', title: '瞎子战争', modifierIds: ['H01'] },
  };
  assert.equal((await post('plugin/records', chaos, header)).status, 200);
  const atlas = { action: 'atlas', section: 'games', key: 'F06' };
  assert.equal((await post(route, { ...atlas, owner: player }, other)).status, 400);
  assert.equal((await post(route, { ...atlas, player }, other)).status, 400);
  assert.notEqual((await post(route, atlas)).status, 200);
  const own: any = await (await post(route, atlas, session)).json();
  assert.equal(own.owner, player);
  assert.equal(own.history[0].id, chaos.id);
  assert.deepEqual(own.progress.games.F06, { matches: 1, rounds: 1 });
  const theirs: any = await (await post(route, atlas, other)).json();
  assert.deepEqual(theirs.history, []);
  assert.deepEqual(theirs.progress.games, {});
});
