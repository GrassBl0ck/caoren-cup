import { GamePhase, type GameSession } from '../types';
import type { IdentityRecord, IdentityStoreData, LobbyMembershipRecord } from './identity-types';
import { canPlay, validSteam } from './desktop-play';
import type { IdentityStore } from './identity-store';

const cache = new Map<string, { name: string; expiry: number }>();
const pending = new Map<string, Promise<string>>();

export function cleanRoomName(input?: string) {
    const plain = String(input || '').normalize('NFC').replace(/[\p{Cc}\p{Cf}<>]/gu, '').trim();
    return Array.from(plain).slice(0, 32).join('').trim();
}

async function fetchName(id: string) {
    const response = await fetch('https://steamcommunity.com/profiles/' + id + '/?xml=1', {
        signal: AbortSignal.timeout(3000), redirect: 'error', credentials: 'omit',
    });
    if (!response.ok) return '';
    const xml = await response.text();
    if (!xml.includes('<steamID64>' + id + '</steamID64>')) return '';
    return cleanRoomName(/<steamID><!\[CDATA\[([\s\S]*?)\]\]><\/steamID>/.exec(xml)?.[1]);
}

export async function resolveRoomName(identity: IdentityRecord | undefined, steamId?: string) {
    if (!identity || identity.customDisplayName || !validSteam(steamId) || !canPlay(identity, steamId)) return '';
    const fallback = identity.steamId === steamId ? cleanRoomName(identity.steamNickname) : '';
    if (process.env.CAOREN_STEAM_ROOM_NAMES !== '1') return fallback;
    const known = cache.get(steamId);
    if (known && known.expiry > Date.now()) return known.name || fallback;
    let task = pending.get(steamId);
    if (!task) {
        task = fetchName(steamId).catch(() => '').then(name => {
            if (cache.size >= 1024) cache.delete(cache.keys().next().value);
            const result = name || known?.name || '';
            cache.set(steamId, { name: result, expiry: Date.now() + (name ? 300_000 : 15_000) });
            return result;
        }).finally(() => pending.delete(steamId));
        pending.set(steamId, task);
    }
    return await task || fallback;
}

// Disambiguate only room labels. No permissions or IDs are derived from a nickname.
export function uniqueRoomName(preferred: string, memberships: Record<string, LobbyMembershipRecord>,
    sessionId: string, identityId: string) {
    const occupied = new Set(Object.values(memberships).filter(m => m.sessionId === sessionId &&
        m.identityId !== identityId && !m.leftAt && !m.blockedAt).map(m => m.nickname));
    const base = cleanRoomName(preferred) || '玩家';
    if (!occupied.has(base)) return base;
    for (let n = 2; ; n++) {
        const suffix = ' (' + n + ')';
        const candidate = Array.from(base).slice(0, 32 - suffix.length).join('') + suffix;
        if (!occupied.has(candidate)) return candidate;
    }
}

export async function restoreRoomNames(room: GameSession, store: IdentityStore) {
    if (room.phase !== GamePhase.Lobby || !room.desktopFormalRoom) return false;
    const seats = Object.values(room.players).filter(p => p.identityId && p.steamId);
    const names = await Promise.all(seats.map(p => resolveRoomName(store.record('identities', p.identityId), p.steamId)));
    const updates = new Map<string, string>();
    if (!seats.length) return false;
    await store.mutate((data: IdentityStoreData) => {
        for (const [index, seat] of seats.entries()) {
            const id = seat.identityId;
            const identity = data.identities[id];
            if (!identity || !data.accounts[id]?.enabled || !canPlay(identity, seat.steamId)) continue;
            const member = data.memberships[seat.membershipId];
            if (seat.role !== 'Admin' && (!member || member.identityId !== id || member.leftAt || member.blockedAt ||
                member.sessionId !== room.sessionId || (member.desktopSteamId || member.trustedSteamId) !== seat.steamId)) continue;
            const preferred = identity.customDisplayName ? identity.displayName : names[index] || member?.nickname || seat.name;
            const name = uniqueRoomName(preferred, data.memberships, room.sessionId, id);
            if (seat.role !== 'Admin' && member.nickname !== name) {
                member.nickname = name;
                member.updatedAt = Date.now();
            }
            updates.set(seat.playerId, name);
        }
    });
    for (const [id, name] of updates) room.players[id].name = name;
    for (const host of seats.filter(p => p.role === 'Admin')) {
        const participant = seats.find(p => p.role === 'Player' && p.identityId === host.identityId && p.steamId === host.steamId);
        if (participant) host.name = participant.name;
    }
    return updates.size > 0;
}
