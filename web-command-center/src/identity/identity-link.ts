import { createHash } from 'node:crypto';
import { isDeepStrictEqual as equal } from 'node:util';
import { removeDesktopClaim } from './desktop-play';
import { validateCurrentData, type IdentityStore } from './identity-store';
import type { PlayerCenterSessionStore } from './player-center-session-store';
import { verifiedSteamIds, type IdentityStoreData, type IdentityRecord, type LoginAccountRecord } from './identity-types';

type Projection = { version: number; records: [LoginAccountRecord, IdentityRecord][]; removed: string[] };
export interface LinkHooks {
    revoke: (event: { identityId: string }) => void;
    erase: (identityId: string) => void;
}
const unchanged = Symbol('unchanged');
const marker = (id: string) => createHash('sha256').update(id).digest('hex');

function parse(payload: Projection) {
    const { version, records, removed } = payload;
    if (version !== 1 || !Array.isArray(records) || !Array.isArray(removed) ||
        removed.some(x => typeof x !== 'string' || !/^[a-f0-9]{64}$/.test(x))) throw new Error('invalid projection');
    const accounts: Record<string, LoginAccountRecord> = {};
    const identities: Record<string, IdentityRecord> = {};
    for (const [account, identity] of records) {
        const id = account.identityId;
        if (typeof id !== 'string' || !/^[a-zA-Z0-9_-]{16,128}$/.test(id) || accounts[id] || !account.emailVerifiedAt ||
            !account.email || account.passwordState !== 'active' || identity.identityId !== id ||
            (identity.steamId && !identity.gameBoundAt) || identity.desktopSteamIds || identity.playerProfileId ||
            identity.linkedDesktopSteamIds || identity.pendingProfileSteamId || identity.webProfileLink)
            throw new Error('invalid linked account');
        accounts[id] = structuredClone(account);
        identities[id] = structuredClone(identity);
    }
    validateCurrentData({ schemaVersion: 4, accounts, identities, memberships: {}, deviceTokens: {} });
    return { accounts, identities, removed: new Set(removed) };
}

function invalidate(data: IdentityStoreData, account: LoginAccountRecord, revoked: Set<string>) {
    account.updatedAt = Math.max(Date.now(), account.updatedAt + 1);
    revoked.add(account.identityId);
    for (const token of Object.values(data.deviceTokens)) {
        if (token.identityId !== account.identityId) continue;
        token.status = 'revoked';
        token.revokedAt = Date.now();
        token.deviceForgottenAt = token.revokedAt;
    }
}

// Only remove associations that were supplied by this source. Preserve independent proofs.
function reconcileBindings(data: IdentityStoreData, id: string, source: IdentityRecord, conflicts: Set<string>) {
    const target = data.identities[id];
    const local = verifiedSteamIds(target);
    const previous = data.friendLinks[id] ?? [];
    const occupied = new Set(Object.values(data.identities).filter(i => i.identityId !== id)
        .flatMap(i => [i.steamId, ...(i.additionalSteamIds ?? []), ...(i.desktopSteamIds ?? [])]));
    const trusted = verifiedSteamIds(source);
    const available = trusted.filter(s => !occupied.has(s));
    if (available.length !== trusted.length) conflicts.add(id);
    for (const steamId of available) removeDesktopClaim(target, steamId);
    const next = [...new Set([...available, ...local.filter(s => !previous.includes(s))])];
    data.friendLinks[id] = available;
    if (equal(next, local)) return false;
    delete target.additionalSteamIds;
    if (next[0] !== target.steamId) {
        delete target.steamNickname;
        delete target.steamId;
        delete target.gameBoundAt;
        if (next.length) {
            target.steamId = next[0];
            target.gameBoundAt = source.gameBoundAt || Date.now();
            if (source.steamNickname && source.steamId === next[0]) target.steamNickname = source.steamNickname;
        }
    }
    if (next.length > 1) target.additionalSteamIds = next.slice(1);
    target.updatedAt = Date.now();
    return local.some(s => !next.includes(s));
}

export function identityReceiver(store: IdentityStore, sessions: PlayerCenterSessionStore, ids: Set<string>, hooks: LinkHooks) {
    for (const id of Object.keys(store.snapshot().friendLinks ?? {})) ids.add(id);
    return async (payload: Projection) => {
        const source = parse(payload);
        const conflicts = new Set<string>();
        const revoked = new Set<string>();
        const enrolled = new Set<string>();
        let changed = false;
        for (const id of ids) {
            if (!source.removed.has(marker(id))) continue;
            const account = store.record('accounts', id);
            if (!account) continue;
            await store.eraseAccount(id, account.password?.hash);
            hooks.revoke({ identityId: id });
            hooks.erase(id);
            await sessions.applyAccountChange(id, undefined, Date.now());
            changed = true;
        }
        try {
            await store.mutate(data => {
                data.friendLinks ??= {};
                // An absent source entry disables login. Only an explicit tombstone erases a record.
                for (const id of ids) {
                    const account = data.accounts[id];
                    if (account?.enabled && !source.accounts[id]) {
                        account.enabled = false;
                        invalidate(data, account, revoked);
                    }
                }
                for (const [id, account] of Object.entries(source.accounts)) {
                    if (source.removed.has(marker(id)) || store.wasErased(id)) continue;
                    let current = data.accounts[id];
                    if ((current || data.identities[id]) && !ids.has(id)) {
                        conflicts.add(id);
                        continue;
                    }
                    if (Object.values(data.accounts).some(a => a.identityId !== id &&
                        (a.email === account.email || a.loginName === account.loginName))) {
                        conflicts.add(id);
                        if (current?.enabled) {
                            current.enabled = false;
                            invalidate(data, current, revoked);
                        }
                        continue;
                    }
                    const identity = source.identities[id];
                    if (!current) {
                        current = data.accounts[id] = structuredClone(account);
                        data.identities[id] = { identityId: id, displayName: identity.displayName, createdAt: identity.createdAt,
                            updatedAt: identity.updatedAt, desktopRoomGuide: identity.desktopRoomGuide };
                        enrolled.add(id);
                    }
                    const securityChange = current.enabled !== account.enabled || !equal(current.password, account.password) ||
                        current.passwordState !== account.passwordState || current.email !== account.email ||
                        current.emailVerifiedAt !== account.emailVerifiedAt;
                    if (securityChange) Object.assign(current, { enabled: account.enabled, password: account.password,
                        passwordState: account.passwordState, email: account.email, emailVerifiedAt: account.emailVerifiedAt });
                    if (account.age14ConfirmedAt) current.age14ConfirmedAt ??= account.age14ConfirmedAt;
                    const lostBinding = reconcileBindings(data, id, identity, conflicts);
                    if (lostBinding || securityChange) invalidate(data, current, revoked);
                }
                validateCurrentData({ ...data });
                if (equal(data, store.snapshot())) throw unchanged;
            });
            changed = true;
        } catch (err) {
            if (err !== unchanged) throw err;
        }
        for (const id of enrolled) ids.add(id);
        for (const id of revoked) {
            hooks.revoke({ identityId: id });
            await sessions.applyAccountChange(id, undefined, Date.now());
        }
        return { count: Object.keys(source.accounts).length, added: enrolled.size, changed, conflicts: conflicts.size };
    };
}
