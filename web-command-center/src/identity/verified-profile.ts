import type { IdentityStoreData } from './identity-types';
import { ownsSteamIdentity } from './identity-types';
import { declared, removeDesktopClaim } from './desktop-play';

// Only a consumed binding ticket or completed OpenID flow can reach this transaction.
// The email account keeps its login ID and devices. The original player's skin group key is stable.
export function prepareVerifiedLink(data: IdentityStoreData, id: string, steamId: string) {
    const target = data.identities[id];
    const account = data.accounts[id];
    if (!target || !account?.enabled) throw new Error('account_unavailable');
    if (Object.values(data.identities).some(i => i.identityId !== id && i.webProfileLink?.steamId === steamId))
        throw new Error('steam_identity_in_use');
    const previous = Object.values(data.identities).find(i => ownsSteamIdentity(i, steamId))
        ?? Object.values(data.identities).find(i => declared(i, steamId));
    if (previous && previous.identityId !== id) {
        const oldId = previous.identityId;
        const old = data.accounts[oldId];
        const exclusiveWebProfile = old?.enabled && old.passwordState === 'steam_only' && !old.email &&
            !old.password && previous.steamId === steamId && previous.gameBoundAt &&
            !previous.additionalSteamIds?.length && !previous.desktopSteamIds?.length;
        const freshAccount = account.emailVerifiedAt && !target.steamId && !target.playerProfileId &&
            !target.additionalSteamIds?.length && !target.desktopSteamIds?.some(s => s !== steamId);
        if (!exclusiveWebProfile || !freshAccount || data.friendLinks?.[oldId]) throw new Error('steam_identity_in_use');
        const members = Object.values(data.memberships);
        if (members.some(m => m.identityId === oldId && !m.leftAt && !m.blockedAt))
            throw new Error('steam_profile_in_room');
        if (members.some(m => m.identityId === id && !m.leftAt &&
            members.some(other => other.identityId === oldId && other.blockedAt && other.sessionId === m.sessionId)))
            throw new Error('blocked_for_session');
        for (const m of members) if (m.identityId === oldId) m.identityId = id;
        for (const [key, token] of Object.entries(data.deviceTokens))
            if (token.identityId === oldId) delete data.deviceTokens[key];
        target.playerProfileId = previous.playerProfileId || oldId;
        target.createdAt = Math.min(previous.createdAt, target.createdAt);
        if (!target.customDisplayName) {
            target.displayName = previous.displayName;
            target.customDisplayName = previous.customDisplayName;
        }
        target.steamNickname ??= previous.steamNickname;
        if (!target.avatarJpeg && !target.avatarLogo && !target.steamAvatarEnabled) {
            target.avatarJpeg = previous.avatarJpeg;
            target.avatarLogo = previous.avatarLogo;
            target.steamAvatarEnabled = previous.steamAvatarEnabled;
            target.steamAvatarJpegs = previous.steamAvatarJpegs;
        }
        delete data.accounts[oldId];
        delete data.identities[oldId];
    }
    removeDesktopClaim(target, steamId);
    return target;
}
