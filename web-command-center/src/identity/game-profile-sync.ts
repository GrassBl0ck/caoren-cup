import { GamePhase, type GameSession } from '../types';
import type { LobbyIdentityService } from './identity-service';
import { V1333_PLUGIN_ONLINE_TTL_MS } from '../game-constants';
import { connectedSkillKeys } from './skill-key-sync';

export const profileSyncEnabled = () => process.env.CAOREN_CS_PROFILE_SYNC === '1';
export const skinGroupsEnabled = () => process.env.CAOREN_SKIN_GROUPS === '1';
const onlineByMatch = new WeakMap<GameSession, { at: number; ids: Set<string> }>();

export function connectedProfileSteamIds(session: GameSession, ids: readonly string[], now = Date.now()) {
    const presence = onlineByMatch.get(session);
    return presence && now - presence.at < V1333_PLUGIN_ONLINE_TTL_MS
        ? ids.filter(id => presence.ids.has(id)) : [];
}

export function profileHeartbeat(session: GameSession, requested: unknown, service: LobbyIdentityService) {
    if (!Array.isArray(requested)) return;
    const profiles = new Map<string, string>();
    const accounts = service.gameAccountIds(requested, profiles);
    onlineByMatch.set(session, { at: Date.now(), ids: new Set(Object.keys(accounts)) });
    const enabled = profileSyncEnabled();
    const namesLocked = [GamePhase.LiveGame, GamePhase.MidGameQA, GamePhase.PostGameAccusation].includes(session.phase);
    const names = !enabled ? {} : !namesLocked
        ? service.gameDisplayNames(requested) ?? {}
        : Object.fromEntries(Object.values(session.players)
            .filter(seat => seat.role === 'Player' && seat.steamId && accounts[seat.steamId] && seat.identityId === accounts[seat.steamId])
            .map(seat => [seat.steamId!, seat.name]));
    const groups = skinGroupsEnabled();
    const skillKeys = connectedSkillKeys(service, accounts);
    return {
        enabled, namesLocked, names,
        ...(Object.keys(skillKeys).length > 0 && { skillKeys }),
        skinAccounts: Object.fromEntries(Object.entries(accounts).map(([id, owner]) =>
            [id, groups && owner ? profiles.get(id) || owner : null])),
    };
}
