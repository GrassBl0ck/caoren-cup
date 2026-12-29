import { isAbilityFormalRoom } from './formal-server-lifecycle';
import { canPlay } from './identity/desktop-play';
import { isVerifiedSteamIdentity, type IdentityRecord, type LobbyMembershipRecord } from './identity/identity-types';
import { applyAbilityBpAction, matchesAbilitySelection } from './ability-bp-action';
import { getAbilityCatalog } from './ability-catalog';
import { availableAbilityRoleIds } from './ability-role-pool';
import { playerTurnKey, sanitizeForPublic } from './player-utils';
import { GamePhase, type AbilityId, type GameSession, type Player, type RuleResult } from './types';

type IsBound = (seat: Player, steamId: string) => boolean;

// Used only with Steam IDs observed by this match's authenticated game server.
// Drafting precedes the ready check, so it cannot depend on a ready-seat receipt.
export function matchesAbilityGameSeat(
    room: GameSession, seat: Player, steamId: string, member?: LobbyMembershipRecord, identity?: IdentityRecord,
): boolean {
    if (!identity || identity.identityId !== seat.identityId || seat.steamId !== steamId
        || !member || member.membershipId !== seat.membershipId || member.identityId !== identity.identityId
        || member.sessionId !== room.sessionId || member.leftAt || member.blockedAt) return false;
    return member.desktopSteamId
        ? member.desktopSteamId === steamId && canPlay(identity, steamId)
        : member.trustedSteamId === steamId && isVerifiedSteamIdentity(identity, steamId);
}

interface GamePresence {
    host: string;
    matchId: string;
    expiresAt: number;
    steamIds: Set<string>;
}

const presenceByRoom = new WeakMap<GameSession, GamePresence>();
const steamIdPattern = /^7656119\d{10}$/;
const isBpPhase = (session: GameSession) => session.phase === GamePhase.AbilityBan || session.phase === GamePhase.AbilityDraft;

function isAbilityHost(session: GameSession, matchId: unknown, host: unknown): boolean {
    return isAbilityFormalRoom(session)
        && typeof host === 'string' && host.length > 0 && host === session.bridgeHeartbeatInstanceId
        && session.matchId === matchId && session.formalServer?.matchId === matchId && session.formalServer?.stage === 'ready';
}

export function recordAbilityGamePresence(
    session: GameSession, matchId: unknown, host: unknown, connected: unknown, isBound: IsBound, now = Date.now(),
) {
    if (!isAbilityHost(session, matchId, host) || !isBpPhase(session) || !Array.isArray(connected)) {
        presenceByRoom.delete(session);
        return;
    }
    const steamIds = new Set(connected.slice(0, 64).filter((id): id is string =>
        typeof id === 'string' && steamIdPattern.test(id) && !!findBoundSeat(session, id, isBound)));
    presenceByRoom.set(session, { host: host as string, matchId: session.matchId, expiresAt: now + 15_000, steamIds });
}

export function connectedAbilityGameSeats(session: GameSession, now = Date.now()): ReadonlySet<string> {
    const presence = presenceByRoom.get(session);
    return presence && presence.expiresAt > now && isAbilityHost(session, presence.matchId, presence.host)
        ? presence.steamIds : new Set<string>();
}

function findBoundSeat(session: GameSession, steamId: string, isBound: IsBound): Player | undefined {
    const candidates = Object.values(session.players).filter(seat =>
        seat.role === 'Player' && (seat.rosterTeam === 'A' || seat.rosterTeam === 'B') && seat.steamId === steamId);
    return candidates.length === 1 && isBound(candidates[0], steamId) ? candidates[0] : undefined;
}

export function getAbilityGameMenuSnapshot(session: GameSession, matchId: unknown, host: unknown, isBound: IsBound, now = Date.now()) {
    if (!isAbilityHost(session, matchId, host)) return undefined;
    const available = availableAbilityRoleIds(session);
    const catalog = getAbilityCatalog().map(role => ({
        id: role.id, name: role.name, passive: role.passiveDescription, active: role.activeDescription,
        available: available.includes(role.id), globalUnique: role.globalUnique === true,
    }));
    const seats = [...connectedAbilityGameSeats(session, now)].flatMap(steamId => {
        const player = findBoundSeat(session, steamId, isBound);
        if (!player) return [];
        const view = sanitizeForPublic(session, player.playerId);
        const ban = view.abilityBanState as GameSession['abilityBanState'];
        const draft = view.abilityDraftState as GameSession['abilityDraftState'];
        const batch = draft?.batches[draft.currentBatchIndex];
        const deadline = ban?.timeoutAt ?? draft?.timeoutAt ?? 0;
        const mode = ban ? 'ban' : 'pick';
        const confirmed = !!(ban ?? draft)?.confirmedPlayerIds.includes(player.playerId);
        const canAct = !ban?.resolvedAbilityIds && now < deadline && !confirmed && (ban
            ? ban.orderedPlayers[player.rosterTeam!].includes(player.playerId)
            : batch?.playerIds.includes(player.playerId) === true);
        const selected = ban?.selections[player.playerId] ?? (draft?.choices[player.playerId] ? [draft.choices[player.playerId]] : []);
        const blocked = draft ? catalog.filter(role => draft.bannedAbilityIds.includes(role.id)
            || draft.assignments.some(seat => seat.playerId !== player.playerId && seat.abilityId === role.id
                && (seat.team === player.rosterTeam || role.globalUnique))).map(role => role.id) : [];
        const teammates = Object.values(view.players as GameSession['players'])
            .filter(seat => seat.role === 'Player' && seat.rosterTeam === player.rosterTeam && seat.playerId !== player.playerId)
            .map(seat => {
                const choices = ban?.selections[seat.playerId] ?? (draft?.choices[seat.playerId] ? [draft.choices[seat.playerId]] : []);
                return { name: seat.name, choices, confirmed: !!(ban ?? draft)?.confirmedPlayerIds.includes(seat.playerId) };
            });
        return [{
            steamId, mode, canAct, confirmed, deadline, limit: ban?.banCountPerTeam ?? 1,
            batch: draft ? draft.currentBatchIndex + 1 : 0, batchCount: draft?.batches.length ?? 0,
            selected, blocked, teammates,
        }];
    });
    return {
        matchId: session.matchId, turn: playerTurnKey(session), phase: session.phase,
        banned: session.abilityDraftState?.bannedAbilityIds ?? [], catalog, seats,
    };
}

export function submitAbilityGameAction(session: GameSession, input: unknown, isBound: IsBound, now = Date.now()): RuleResult {
    const body = input as { matchId?: unknown; host?: unknown; turn?: unknown; steamId?: unknown;
        action?: unknown; abilityId?: unknown; selected?: unknown; expectedSelection?: unknown } | null;
    if (!body || !isAbilityHost(session, body.matchId, body.host) || !isBpPhase(session) || body.turn !== playerTurnKey(session))
        return { ok: false, code: 'ABILITY_TURN_CHANGED', message: '本场禁选阶段已更新，请重新查看。' };
    if (typeof body.steamId !== 'string' || !connectedAbilityGameSeats(session, now).has(body.steamId))
        return { ok: false, code: 'ABILITY_GAME_SEAT_REQUIRED', message: '请使用本场已绑定的参赛 Steam 账号进服。' };
    const actor = findBoundSeat(session, body.steamId, isBound);
    if (!actor) return { ok: false, code: 'ABILITY_GAME_SEAT_REQUIRED', message: '未找到本场有效参赛席位。' };
    const playerId = actor.playerId;
    const ban = session.phase === GamePhase.AbilityBan;
    const choice = session.abilityDraftState?.choices[playerId];
    const selected = ban ? session.abilityBanState?.selections[playerId] ?? [] : choice ? [choice] : [];
    if (body.action === 'confirm') {
        const expected = body.expectedSelection;
        if (!matchesAbilitySelection(expected, selected))
            return { ok: false, code: 'ABILITY_SELECTION_CHANGED', message: '你的选择已在另一入口更新，请查看后再确认。' };
        return applyAbilityBpAction(session, actor, ban ? 'ABILITY_BAN_CONFIRM' : 'ABILITY_PICK_CONFIRM', { playerId }, now);
    }
    if (body.action !== 'select' || typeof body.abilityId !== 'string' || (ban && typeof body.selected !== 'boolean'))
        return { ok: false, code: 'INVALID_ABILITY_PAYLOAD', message: '无效的异能选择。' };
    const abilityId = body.abilityId as AbilityId;
    if (!availableAbilityRoleIds(session).includes(abilityId))
        return { ok: false, code: 'INVALID_ABILITY', message: '所选职业在本场未开放。' };
    const picks = new Set(selected);
    if (body.selected === false) picks.delete(abilityId);
    else picks.add(abilityId);
    return applyAbilityBpAction(session, actor, ban ? 'ABILITY_BAN_UPDATE' : 'ABILITY_PICK_UPDATE',
        { playerId, abilityId, selectedAbilityIds: [...picks] }, now);
}
