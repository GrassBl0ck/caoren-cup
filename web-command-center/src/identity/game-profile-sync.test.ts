import assert from 'node:assert/strict';
import test from 'node:test';
import { createInitialSession } from '../session-manager';
import { GamePhase } from '../types';
import { connectedProfileSteamIds, profileHeartbeat } from './game-profile-sync';
import type { LobbyIdentityService } from './identity-service';
import { connectedSkillKeys, updateSkillKeys } from './skill-key-sync';

test('key hints are private per Steam account, expire and cannot follow a transfer', () => {
    const service = {} as LobbyIdentityService;
    const slots = ['F1', null, ''];
    updateSkillKeys(service, 'a', 'one', slots, 100);
    updateSkillKeys(service, 'b', 'two', ['MOUSE5', 'KP_2', 'MWHEELDOWN'], 100);
    assert.deepEqual(connectedSkillKeys(service, { one: 'a' }, 101), { one: slots });
    assert.deepEqual(connectedSkillKeys(service, { two: 'a' }, 101), {});
    assert.deepEqual(connectedSkillKeys(service, { one: 'a', two: 'b' }, 90100), {});
});

test('profile heartbeat exposes verified identities only and uses a frozen roster fallback during a match', t => {
    const keys = ['CAOREN_CS_PROFILE_SYNC', 'CAOREN_SKIN_GROUPS'];
    const previous = keys.map(key => process.env[key]);
    t.after(() => keys.forEach((key, index) => {
        if (previous[index] === undefined) delete process.env[key];
        else process.env[key] = previous[index];
    }));
    for (const key of keys) process.env[key] = '1';
    const primary = '76561198000000911';
    const extra = '76561198000000912';
    const other = '76561198000000913';
    const accounts = { [primary]: 'owner', [extra]: 'owner', [other]: null };
    const identity = {
        gameAccountIds: (ids: string[]) => Object.fromEntries(ids.map(id => [id, accounts[id] ?? null])),
        gameDisplayNames: (ids: string[]) => Object.fromEntries(ids.filter(id => !!accounts[id]).map(id => [id, '新昵称'])),
    } as LobbyIdentityService;
    const session = createInitialSession();
    session.players.one = { playerId: 'one', identityId: 'owner', role: 'Player', name: '本局昵称', steamId: primary, isReady: false };
    session.players.stale = { playerId: 'stale', identityId: 'older-owner', role: 'Player', name: '旧帐户', steamId: other, isReady: false };
    const ids = [primary, extra, other];
    assert.deepEqual(profileHeartbeat(session, ids, identity), {
        enabled: true, namesLocked: false, names: { [primary]: '新昵称', [extra]: '新昵称' }, skinAccounts: accounts,
    });
    assert.deepEqual(connectedProfileSteamIds(session, [primary, 'not-connected']), [primary]);
    assert.deepEqual(connectedProfileSteamIds(session, [primary], Date.now() + 120_000), []);
    session.phase = GamePhase.LiveGame;
    assert.deepEqual(profileHeartbeat(session, ids, identity)?.names, { [primary]: '本局昵称' });
    assert.equal(profileHeartbeat(session, ids, identity)?.namesLocked, true);
    delete process.env.CAOREN_SKIN_GROUPS;
    delete process.env.CAOREN_CS_PROFILE_SYNC;
    assert.deepEqual(profileHeartbeat(session, ids, identity), {
        enabled: false, namesLocked: true, names: {}, skinAccounts: { [primary]: null, [extra]: null, [other]: null },
    });
});
