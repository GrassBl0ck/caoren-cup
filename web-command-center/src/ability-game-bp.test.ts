import assert from 'node:assert/strict';
import test from 'node:test';
import { applyAbilityBpAction } from './ability-bp-action';
import { matchesAbilityGameSeat, connectedAbilityGameSeats, getAbilityGameMenuSnapshot, recordAbilityGamePresence, submitAbilityGameAction } from './ability-game-bp';
import { createAbilityBanState } from './ability-draft-service';
import { readConfiguredAbilityRoleIds } from './ability-role-pool';
import { finishAbilityBanIfReady, finishAbilityDraftBatch } from './game-flow-manager';
import { clearAllFlowTimers } from './game-timers';
import type { LobbyMembershipRecord } from './identity/identity-types';
import { playerTurnKey, sanitizeForPublic } from './player-utils';
import { createInitialSession, setSession } from './session-manager';
import { GamePhase, type Player } from './types';

const host = 'game-bp-host';
const steamIds = ['76561198000000011', '76561198000000012', '76561198000000013', '76561198000000014'];
const verified = (seat: Player, steamId: string) => seat.steamId === steamId && seat.identityId === seat.playerId;

function createBanRoom(settings: Record<string, boolean> = {}) {
    const room = createInitialSession();
    room.phase = GamePhase.AbilityBan;
    room.matchOptions.matchRuntimeEnabled = true;
    room.matchOptions.gameModeId = 'ability';
    room.matchOptions.abilityModeEnabled = true;
    room.selectedSide = 'CT';
    room.sidePickTeam = 'B';
    room.selectedMap = 'Mirage';
    room.captains = { A: 'a1', B: 'b1' };
    room.teams.A.players = ['a1', 'a2'];
    room.teams.B.players = ['b1'];
    room.bridgeHeartbeatInstanceId = host;
    room.formalServer = { matchId: room.matchId, mapName: 'de_mirage', stage: 'ready', openedDuringAbilityDraft: true };
    room.abilityBanState = createAbilityBanState({
        orderedA: room.teams.A.players, orderedB: room.teams.B.players,
        availableAbilityIds: readConfiguredAbilityRoleIds(settings), banCountPerTeam: 1, timeoutAt: Date.now() + 60_000,
    });
    for (const [index, id] of ['a1', 'a2', 'b1', 'guest'].entries()) {
        room.players[id] = {
            playerId: id, name: id, role: id === 'guest' ? 'Spectator' : 'Player',
            rosterTeam: id === 'guest' ? undefined : id.startsWith('a') ? 'A' : 'B',
            steamId: steamIds[index], identityId: id, isOnline: id !== 'a2', isReady: false,
        };
    }
    setSession(room);
    return room;
}

test('desktop draft requires both the locked membership and a current in-game Steam ID', t => {
    const room = createBanRoom();
    t.after(clearAllFlowTimers);
    const seat = room.players.a1;
    seat.membershipId = 'member';
    const identity = { identityId: 'a1', displayName: 'A', createdAt: 1, updatedAt: 1, desktopSteamIds: [steamIds[0]] };
    const member: LobbyMembershipRecord = {
        membershipId: 'member', sessionId: room.sessionId, identityId: 'a1', nickname: 'A', identityLevel: 'longTerm',
        confirmationState: 'pending', desktopSteamId: steamIds[0], joinedAt: 1, updatedAt: 1,
    };
    const matches = (player: Player, id: string) => matchesAbilityGameSeat(room, player, id, member, identity);
    const action = { matchId: room.matchId, host, turn: playerTurnKey(room), steamId: steamIds[0],
        action: 'select', abilityId: 'medic', selected: true };
    assert.equal(submitAbilityGameAction(room, action, matches).ok, false);
    recordAbilityGamePresence(room, room.matchId, host, steamIds, matches);
    assert.equal(submitAbilityGameAction(room, action, matches).ok, true);
    assert.equal(member.confirmationState, 'pending');
    for (const changes of [{ sessionId: 'old' }, { leftAt: 1 }, { blockedAt: 1 }, { desktopSteamId: steamIds[1] }])
        assert.equal(matchesAbilityGameSeat(room, seat, steamIds[0], { ...member, ...changes }, identity), false);
    const trusted = { ...member, desktopSteamId: undefined, trustedSteamId: steamIds[0] };
    assert.equal(matchesAbilityGameSeat(room, seat, steamIds[0], trusted, identity), false);
    assert.equal(matchesAbilityGameSeat(room, seat, steamIds[0], trusted,
        { ...identity, steamId: steamIds[0], gameBoundAt: 1 }), true);
    identity.desktopSteamIds = [];
    assert.equal(submitAbilityGameAction(room, action, matches).ok, false);
});

test('game and web edit the same sealed vote and never project another team’s choices', t => {
    const room = createBanRoom();
    t.after(clearAllFlowTimers);
    recordAbilityGamePresence(room, room.matchId, host, steamIds, verified);
    const submit = (index: number, input: object) => submitAbilityGameAction(
        room, { matchId: room.matchId, host, steamId: steamIds[index], turn: playerTurnKey(room), ...input }, verified,
    );
    assert.equal(applyAbilityBpAction(room, room.players.a1, 'ABILITY_BAN_UPDATE', { playerId: 'a1', selectedAbilityIds: ['medic'] }).ok, true);
    assert.equal(submit(2, { action: 'select', abilityId: 'tank', selected: true }).ok, true);
    const view = getAbilityGameMenuSnapshot(room, room.matchId, host, verified)!;
    assert.equal(view.seats.length, 3);
    assert.deepEqual(view.seats.find(seat => seat.steamId === steamIds[0])?.selected, ['medic']);
    assert.deepEqual(view.seats.find(seat => seat.steamId === steamIds[1])?.teammates, [{ name: 'a1', choices: ['medic'], confirmed: false }]);
    assert.deepEqual(view.seats.find(seat => seat.steamId === steamIds[2])?.teammates, []);
    assert.equal(view.catalog.length, 13);
    assert.ok(view.catalog.every(role => role.available));
    assert.equal(submit(0, { action: 'confirm', expectedSelection: [] }).code, 'ABILITY_SELECTION_CHANGED');
    assert.equal(submit(0, { action: 'select', abilityId: 'medic', selected: false }).ok, true);
    assert.equal(submit(0, { action: 'select', abilityId: 'commander', selected: true }).ok, true);
    assert.deepEqual(sanitizeForPublic(room, 'a2').abilityBanState.selections, { a1: ['commander'] });
    assert.equal(applyAbilityBpAction(room, room.players.a1, 'ABILITY_BAN_CONFIRM', { playerId: 'a1' }).ok, true);
    assert.equal(submit(2, { action: 'confirm', expectedSelection: ['tank'] }).ok, true);
    assert.equal(finishAbilityBanIfReady(), false, 'in-game seat without a web socket still has to confirm');
    assert.equal(submit(1, { action: 'confirm', expectedSelection: [] }).ok, true);
    assert.equal(finishAbilityBanIfReady(), true);
    assert.deepEqual(new Set(room.abilityDraftState?.bannedAbilityIds), new Set(['commander', 'tank']));
    const beforeBatch = playerTurnKey(room);
    assert.equal(submit(0, { action: 'select', abilityId: 'witch', selected: true }).ok, true);
    assert.equal(applyAbilityBpAction(room, room.players.a1, 'ABILITY_PICK_CONFIRM', { playerId: 'a1' }).ok, true);
    finishAbilityDraftBatch('manual');
    assert.equal(submit(0, { action: 'confirm', expectedSelection: ['witch'], turn: beforeBatch }).code, 'ABILITY_TURN_CHANGED');
});

test('only a current formal host and a connected, verified seat can send game actions', t => {
    const room = createBanRoom({ witchEnabled: false });
    t.after(clearAllFlowTimers);
    const now = Date.now();
    recordAbilityGamePresence(room, room.matchId, host, steamIds, verified, now);
    const menu = getAbilityGameMenuSnapshot(room, room.matchId, host, verified, now)!;
    assert.equal(menu.catalog.find(role => role.id === 'witch')?.available, false);
    const request = { matchId: room.matchId, host, turn: playerTurnKey(room), steamId: steamIds[0],
        action: 'select', abilityId: 'medic', selected: true };
    for (const override of [
        { host: 'wrong-host' }, { matchId: 'wrong-match' }, { turn: 'wrong-turn' },
        { steamId: steamIds[3] }, { abilityId: 'witch' },
    ]) assert.equal(submitAbilityGameAction(room, { ...request, ...override }, verified, now).ok, false);
    assert.equal(submitAbilityGameAction(room, request, () => false, now).ok, false);
    assert.deepEqual(room.abilityBanState?.selections, {});
    assert.ok(connectedAbilityGameSeats(room, now).has(steamIds[1]));
    assert.equal(submitAbilityGameAction(room, request, verified, now + 15_001).code, 'ABILITY_GAME_SEAT_REQUIRED');
    assert.equal(getAbilityGameMenuSnapshot(room, room.matchId, 'wrong-host', verified), undefined);
    room.abilityBanState!.timeoutAt = now - 1;
    assert.equal(submitAbilityGameAction(room, { ...request, turn: playerTurnKey(room) }, verified, now).code, 'ABILITY_TURN_EXPIRED');
});

test('a stale web confirmation cannot lock a choice made from the other window', t => {
    t.after(clearAllFlowTimers);
    const room = createBanRoom();
    const actor = room.players.a1;
    const playerId = actor.playerId;
    const ban = room.abilityBanState!;
    assert.ok(applyAbilityBpAction(room, actor, 'ABILITY_BAN_UPDATE', { playerId, selectedAbilityIds: ['tank'] }).ok);
    const stale = applyAbilityBpAction(room, actor, 'ABILITY_BAN_CONFIRM', { playerId, expectedSelection: [] });
    assert.equal(stale.code, 'ABILITY_SELECTION_CHANGED');
    assert.deepEqual(ban.confirmedPlayerIds, []);
    const staleChange = applyAbilityBpAction(room, actor, 'ABILITY_BAN_UPDATE', {
        playerId, selectedAbilityIds: ['medic'], expectedSelection: [],
    });
    assert.equal(staleChange.code, 'ABILITY_SELECTION_CHANGED');
    assert.deepEqual(ban.selections.a1, ['tank']);
    assert.ok(applyAbilityBpAction(room, actor, 'ABILITY_BAN_CONFIRM', { playerId, expectedSelection: ['tank'] }).ok);
    ban.confirmedPlayerIds.push('b1');
    assert.ok(finishAbilityBanIfReady());
    const draft = room.abilityDraftState!;
    const active = draft.batches[0].playerIds[0];
    const current = draft.availableAbilityIds!.filter(id => !draft.bannedAbilityIds.includes(id));
    const pick = (id: string) => applyAbilityBpAction(room, room.players[active], 'ABILITY_PICK_UPDATE', { playerId: active, abilityId: id });
    assert.ok(pick(current[0]).ok);
    assert.ok(pick(current[1]).ok);
    const confirm = (id: string) => applyAbilityBpAction(room, room.players[active], 'ABILITY_PICK_CONFIRM',
        { playerId: active, expectedSelection: [id] });
    assert.equal(confirm(current[0]).code, 'ABILITY_SELECTION_CHANGED');
    assert.deepEqual(draft.confirmedPlayerIds, []);
    assert.ok(confirm(current[1]).ok);
});
