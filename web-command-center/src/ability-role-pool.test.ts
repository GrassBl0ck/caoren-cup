import assert from 'node:assert/strict';
import test from 'node:test';
import type { Express } from 'express';
import { confirmAbilityBan, confirmAbilityChoice, updateAbilityBanSelection, updateAbilityChoice } from './ability-draft-service';
import { getAbilityCatalog } from './ability-catalog';
import { enqueueCurrentAbilitySync, invalidateAbilitySyncForRolePool } from './ability-sync-orchestrator';
import { isCurrentAbilitySyncConfirmed } from './ability-phase-one-policy';
import { parseBridgeAbilityRoleIds, readConfiguredAbilityRoleIds } from './ability-role-pool';
import { advancePhase, finishAbilityBan, finishAbilityDraftBatch } from './game-flow-manager';
import { formalServerLifecycle } from './formal-server-lifecycle';
import { clearAllFlowTimers } from './game-timers';
import { enqueueMatchRuntimeCommand } from './match-runtime-orchestrator';
import { registerPluginRoutes } from './plugin-api';
import { cancelPluginCommands } from './plugin-command-queue';
import { createInitialSession, setSession } from './session-manager';
import { deserializeSessionSnapshot, serializeSessionSnapshot } from './session-persistence';
import { type AbilityId, GamePhase } from './types';

test('the default pool includes all thirteen roles and respects opt-outs and unknown IDs', () => {
    const all = getAbilityCatalog().map(role => role.id);
    assert.equal(all.length, 13);
    assert.deepEqual(readConfiguredAbilityRoleIds({}), all);
    const ids = readConfiguredAbilityRoleIds({ medicEnabled: false, istaruEnabled: false, unknownEnabled: true });
    assert.deepEqual(ids, all.filter(id => id !== 'medic' && id !== 'istaru'));
    assert.throws(() => readConfiguredAbilityRoleIds({ medicEnabled: 'false' }), /布尔值/);
    assert.deepEqual(parseBridgeAbilityRoleIds([]), []);
    assert.deepEqual(parseBridgeAbilityRoleIds(ids), ids);
    assert.equal(parseBridgeAbilityRoleIds(['medic', 'medic']), undefined);
    assert.equal(parseBridgeAbilityRoleIds(['not-a-role']), undefined);
    assert.equal(parseBridgeAbilityRoleIds(undefined), undefined);
});

test('5v5 with Ban1 completes the locked draft but cannot load a match until the current host confirms the same pool', t => {
    t.mock.method(formalServerLifecycle, 'isAvailableFor', () => false);
    t.after(() => {
        clearAllFlowTimers();
        cancelPluginCommands(() => true);
    });
    const room = createInitialSession();
    setSession(room);
    room.phase = GamePhase.SidePick;
    room.selectedMap = 'Mirage';
    room.selectedSide = 'CT';
    Object.assign(room.matchOptions, {
        gameModeId: 'ability', abilityModeEnabled: true, matchController: 'caoren',
        matchRuntimeEnabled: true, abilityBanCountPerTeam: 1,
    });
    for (const team of ['A', 'B'] as const) {
        for (let index = 1; index <= 5; index++) {
            const playerId = team + index;
            const steamId = String(76561198000000000n + BigInt(index + (team === 'A' ? 0 : 5)));
            room.players[playerId] = { playerId, name: playerId, role: 'Player', isReady: false, rosterTeam: team, steamId };
            room.teams[team].players.push(playerId);
            room.playerOrder.push(playerId);
        }
        room.captains[team] = team + '1';
    }
    assert.equal(advancePhase(GamePhase.SidePick, GamePhase.PreGameSetup), true);
    assert.equal(room.phase, GamePhase.AbilityBan);
    const ban = room.abilityBanState!;
    const expected = ban.availableAbilityIds!;
    assert.deepEqual(expected, readConfiguredAbilityRoleIds({}));
    for (const [player, role] of [['A1', 'medic'], ['B1', 'berserker']] as const) {
        assert.equal(updateAbilityBanSelection(ban, player, [role]).ok, true);
        assert.equal(confirmAbilityBan(ban, player).ok, true);
    }
    assert.equal(finishAbilityBan('timeout'), true);
    assert.deepEqual(room.abilityDraftState?.availableAbilityIds, expected);
    assert.notEqual(room.abilityDraftState?.availableAbilityIds, expected);
    const draft = room.abilityDraftState!;
    const firstPlayer = draft.batches[0].playerIds[0];
    assert.ok(updateAbilityChoice(draft, firstPlayer, 'istaru').ok);
    assert.ok(confirmAbilityChoice(draft, firstPlayer).ok);
    for (let remaining = room.abilityDraftState!.batches.length; remaining > 0; remaining--)
        finishAbilityDraftBatch('timeout');
    assert.equal(String(room.phase), GamePhase.PreGameSetup);
    assert.equal(room.abilityAssignments?.length, 10);
    assert.equal(room.abilityAssignments!.find(seat => seat.playerId === firstPlayer)?.abilityId, 'istaru');
    assert.equal(room.abilityAssignments!.filter(seat => seat.abilityId === 'istaru').length, 1);
    for (const team of ['A', 'B']) {
        const roles = room.abilityAssignments!.filter(assignment => assignment.team === team).map(assignment => assignment.abilityId);
        assert.equal(roles.length, 5);
        assert.equal(new Set(roles).size, 5);
        assert.ok(roles.every(id => expected.includes(id) && id !== 'medic' && id !== 'berserker'));
    }

    const handlers = new Map<string, (req: unknown, res: unknown) => void>();
    registerPluginRoutes({
        get() {},
        post(route: string, ...chain: Array<(req: unknown, res: unknown) => void>) { handlers.set(route, chain.at(-1)!); },
    } as unknown as Express, { broadcastState() {}, requestStateBroadcast() {}, flushStateBroadcast() {}, notifyMessage() {} });
    const send = (route: string, body: object) => {
        const response = {
            code: 200, body: undefined as any,
            status(code: number) { this.code = code; return this; },
            json(data: unknown) { this.body = data; },
        };
        handlers.get('/api/plugin/' + route)!({ body }, response);
        return response;
    };
    room.formalServer = { matchId: room.matchId, mapName: 'de_mirage', stage: 'starting', openedDuringAbilityDraft: true };
    let sequence = 0;
    const heartbeat = (roles?: AbilityId[], heartbeatSequence = ++sequence, generation = '1') => send('heartbeat', {
        heartbeatInstanceId: 'test-formal-host-' + generation, heartbeatStartedAtTicks: generation, heartbeatSequence,
        formalHostMatchId: room.matchId, mapName: 'de_mirage', matchRuntimeProtocolVersion: 1,
        abilitySyncProtocolVersion: 1, abilityAvailableRoleIds: roles,
    });
    const pendingSync = (reply: ReturnType<typeof heartbeat>) => reply.body.commands.filter((command: { type: string }) => command.type === 'ABILITY_SYNC');
    const ack = (config: { seats: unknown[] }) => send('ability-sync-ack', { ...config, status: 'success', appliedSeatCount: config.seats.length });

    assert.equal(pendingSync(heartbeat()).length, 0);
    assert.match(room.abilitySyncState!.errorMessage!, /等.*实际启用/);
    assert.equal(pendingSync(heartbeat(expected.slice(1))).length, 0);
    assert.match(room.abilitySyncState!.errorMessage!, /名单.*不一致/);
    assert.equal(enqueueMatchRuntimeCommand(room, 'load'), null);
    const initial = pendingSync(heartbeat([...expected].reverse()))[0].payload;
    assert.equal(ack(initial).code, 200);
    assert.equal(isCurrentAbilitySyncConfirmed(room), true);

    const restored = deserializeSessionSnapshot(serializeSessionSnapshot(room))!;
    assert.deepEqual(restored.abilityDraftState!.availableAbilityIds, expected);
    assert.equal(restored.bridgeAbilityRoleIds, undefined);
    assert.equal(restored.abilitySyncState?.commandId, '');
    assert.equal(restored.abilitySyncState?.syncId, '');
    assert.equal(isCurrentAbilitySyncConfirmed(restored), false);

    assert.equal(pendingSync(heartbeat(expected.slice(1))).length, 0);
    assert.equal(heartbeat(expected, sequence - 1).code, 409);
    assert.equal(ack(initial).code, 409);
    assert.equal(isCurrentAbilitySyncConfirmed(room), false);
    const recovered = pendingSync(heartbeat(expected))[0].payload;
    assert.ok(recovered.revision > initial.revision);
    assert.notEqual(recovered.syncId, initial.syncId);
    assert.equal(ack(initial).code, 409);
    assert.equal(ack(recovered).code, 200);
    assert.equal(isCurrentAbilitySyncConfirmed(room), true);
    assert.ok(enqueueMatchRuntimeCommand(room, 'load'));
    const reboot = heartbeat(expected, 1, '2');
    assert.equal(reboot.body.commands.some((command: { type: string }) => command.type === 'MATCH_RUNTIME_COMMAND'), false);
    const afterReboot = pendingSync(reboot)[0].payload;
    assert.ok(afterReboot.revision > recovered.revision);
    assert.equal(ack(recovered).code, 409);
    assert.equal(isCurrentAbilitySyncConfirmed(room), false);
    assert.equal(ack(afterReboot).code, 200);
    assert.equal(isCurrentAbilitySyncConfirmed(room), true);

    // Once the match controller has loaded this revision, restarting the web
    // service must renew the transaction without invalidating the live roster.
    room.matchRuntime = {
        matchId: room.matchId, revision: afterReboot.revision, runtimeEpoch: 1,
        stage: 'warmup', pauseState: 'running', scoreA: 0, scoreB: 0, completedRounds: 0,
        overtimeIndex: 0, overtimeRoundInStage: 0, teamAEngineSide: 'counterTerrorist',
        sideSwapPending: false, currentRoundKey: null, lastEventSequence: 1,
    };
    const warming = deserializeSessionSnapshot(serializeSessionSnapshot(room))!;
    setSession(warming);
    assert.equal(enqueueCurrentAbilitySync(warming).queued, null);
    assert.equal(isCurrentAbilitySyncConfirmed(warming), false);
    const renewed = pendingSync(heartbeat(expected, 2, '2'))[0].payload;
    assert.equal(renewed.revision, warming.matchRuntime!.revision);
    assert.equal(renewed.contentDigest, afterReboot.contentDigest);
    assert.notEqual(renewed.syncId, afterReboot.syncId);
    assert.equal(ack(afterReboot).code, 409);
    assert.equal(ack(renewed).code, 200);
    assert.equal(isCurrentAbilitySyncConfirmed(warming), true);

    invalidateAbilitySyncForRolePool(warming, '重新连接');
    const retry = enqueueCurrentAbilitySync(warming).config;
    assert.equal(retry.revision, renewed.revision);
    assert.notEqual(retry.syncId, renewed.syncId);
    assert.equal(ack(renewed).code, 409);
    assert.equal(ack(retry).code, 200);
    warming.matchRuntime!.revision++;
    assert.equal(isCurrentAbilitySyncConfirmed(warming), false);
    assert.throws(() => enqueueCurrentAbilitySync(warming), /已载入/);
    warming.matchRuntime!.revision--;
    warming.selectedSide = 'T';
    assert.throws(() => enqueueCurrentAbilitySync(warming), /已载入/);
});
