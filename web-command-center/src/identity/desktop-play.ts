import type { GameSession, Player } from '../types';
import {
    IdentityRecord, IdentityStoreData, LobbyMembershipRecord, isVerifiedSteamIdentity, ownsSteamIdentity, verifiedSteamIds,
} from './identity-types';
import type { IdentityStore } from './identity-store';

// Local desktop selection grants a seat, never sign-in, ownership, key or avatar privileges.
export const validSteam = (id: unknown): id is string =>
    typeof id === 'string' && /^7656119\d{10}$/.test(id) && BigInt(id) > 76561197960265728n;
export const declared = (profile: IdentityRecord | undefined, id: string) => !!profile?.desktopSteamIds?.includes(id);
export const canPlay = (profile: IdentityRecord | undefined, id: string) =>
    !!profile && (isVerifiedSteamIdentity(profile, id) || declared(profile, id));
export const playIds = (profile?: IdentityRecord) => [...verifiedSteamIds(profile), ...(profile?.desktopSteamIds ?? [])];

export function validatePlayIdentities(data: IdentityStoreData) {
    const occupied = new Set<string>();
    const profiles = new Set<string>();
    for (const identity of Object.values(data.identities)) {
        const profileId = identity.playerProfileId ?? identity.identityId;
        if (identity.playerProfileId !== undefined && (typeof identity.playerProfileId !== 'string' ||
            !/^[a-f0-9]{32}$/.test(identity.playerProfileId) || data.identities[identity.playerProfileId]))
            throw new Error('invalid player profile');
        if (profiles.has(profileId)) throw new Error('duplicate player profile');
        profiles.add(profileId);
        if (identity.desktopSteamIds !== undefined && !Array.isArray(identity.desktopSteamIds))
            throw new Error('invalid desktop binding');
        for (const id of [identity.steamId, ...(identity.additionalSteamIds ?? [])]) {
            if (id) occupied.add(id);
        }
    }
    for (const identity of Object.values(data.identities)) {
        for (const id of identity.desktopSteamIds ?? []) {
            if (!validSteam(id) || occupied.has(id)) throw new Error('steam_identity_in_use');
            occupied.add(id);
        }
    }
    for (const member of Object.values(data.memberships)) {
        if (member.desktopSteamId !== undefined && (!validSteam(member.desktopSteamId) || member.trustedSteamId))
            throw new Error('invalid desktop membership');
        if (member.playedMatchId !== undefined && (!member.desktopSteamId || typeof member.playedMatchId !== 'string'))
            throw new Error('invalid match receipt');
    }
}

export function claimDesktopSeat(data: IdentityStoreData, id: string, updatedAt: number, steamId: string) {
    if (!validSteam(steamId)) throw new Error('steam_id_invalid');
    const account = data.accounts[id];
    const profile = data.identities[id];
    if (!profile || !account?.enabled || !account.emailVerifiedAt || account.updatedAt !== updatedAt)
        throw new Error('account_unavailable');
    if (!account.age14ConfirmedAt) throw new Error('age_confirmation_required');
    if (canPlay(profile, steamId)) return;
    if (Object.values(data.identities).some(i => ownsSteamIdentity(i, steamId) || declared(i, steamId)))
        throw new Error('steam_identity_in_use');
    (profile.desktopSteamIds ??= []).push(steamId);
    profile.updatedAt = Date.now();
}

export type ArchiveKey = string | { matchId: string; steamId: string };
export function archiveKeys(data: IdentityStoreData, identityId: string): ArchiveKey[] {
    const identity = data.identities[identityId];
    const keys: ArchiveKey[] = verifiedSteamIds(identity);
    for (const m of Object.values(data.memberships)) {
        if (m.identityId === identityId && !m.blockedAt && m.desktopSteamId && m.playedMatchId &&
            declared(identity, m.desktopSteamId) && m.confirmationState === 'confirmed')
            keys.push({ matchId: m.playedMatchId, steamId: m.desktopSteamId });
    }
    return keys;
}

export function keysForMatch(keys: string | readonly ArchiveKey[], matchId: string) {
    const result = new Set<string>();
    for (const key of typeof keys === 'string' ? [keys] : keys) {
        if (typeof key === 'string') result.add(key);
        else if (key.matchId === matchId) result.add(key.steamId);
    }
    return result;
}

function participates(member: LobbyMembershipRecord | undefined, room: GameSession, seat: Player,
    enabled: boolean, identity?: IdentityRecord) {
    return seat.role === 'Player' && (seat.rosterTeam === 'A' || seat.rosterTeam === 'B') &&
        !!member && member.identityId === seat.identityId && member.sessionId === room.sessionId &&
        !member.leftAt && !member.blockedAt && member.desktopSteamId === seat.steamId &&
        enabled && canPlay(identity, seat.steamId);
}

const arrivals = new WeakMap<GameSession, { match: string; time: number; players: Map<string, string> }>();
export function arrived(room: GameSession, seat: Player) {
    const latest = arrivals.get(room);
    return !!latest && latest.match === room.matchId && Date.now() - latest.time < 15_000 &&
        latest.players.get(seat.playerId) === seat.steamId && room.matchRuntime?.matchId === room.matchId &&
        room.matchRuntime?.readySeats?.some(r => r.seatId === seat.playerId && r.connected && r.onExpectedSide);
}

// Keep the HTTP and socket readiness paths consistent for desktop-only declarations.
export function canConfirmSeat(room: GameSession, seat: Player, identity?: IdentityRecord): boolean {
    if (!seat.steamId || !identity || identity.identityId !== seat.identityId) return false;
    return isVerifiedSteamIdentity(identity, seat.steamId)
        || (declared(identity, seat.steamId) && !!arrived(room, seat));
}

// Called only by the authenticated server heartbeat. Never trust the browser's seat list.
export function recordArrivals(store: IdentityStore, room: GameSession, hostMatchId: unknown,
    result: Record<string, boolean> | undefined, fresh: boolean) {
    arrivals.delete(room);
    if (!result || !room.desktopFormalRoom || !room.matchId || room.formalServer?.matchId !== room.matchId ||
        hostMatchId !== room.matchId) return result;
    const match = room.matchId;
    const players = new Map<string, string>();
    arrivals.set(room, { match, players, time: Date.now() });
    const observed: Player[] = [];

    for (const seat of Object.values(room.players)) {
        if (!seat.steamId || !seat.membershipId || !seat.identityId ||
            !Object.prototype.hasOwnProperty.call(result, seat.steamId)) continue;
        const member = store.record('memberships', seat.membershipId);
        if (!member?.desktopSteamId || !participates(member, room, seat,
            store.record('accounts', seat.identityId)?.enabled, store.record('identities', seat.identityId))) continue;
        result[seat.steamId] = true;
        if (!fresh || !Array.isArray(room.matchRuntime?.readySeats)) continue;
        players.set(seat.playerId, seat.steamId);
        if (member.playedMatchId !== match && arrived(room, seat)) observed.push({ ...seat });
    }
    if (observed.length) {
        void store.mutate(draft => {
            if (room.matchId !== match) return;
            for (const seat of observed) {
                const member = draft.memberships[seat.membershipId];
                if (!participates(member, room, seat, draft.accounts[seat.identityId]?.enabled, draft.identities[seat.identityId])) continue;
                member.playedMatchId = match;
                member.confirmationState = 'confirmed';
                member.confirmedAt = Date.now();
            }
        }).catch(() => console.warn('desktop participation receipt deferred'));
    }
    return result;
}
