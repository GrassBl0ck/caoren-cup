import { revokeObsoleteLinks, validatePlayIdentities } from './desktop-play';
import fs from 'node:fs';
import path from 'node:path';
import { protectPrivateFile, writePrivateFile } from './private-store-files';
import crypto from 'node:crypto';
import { generateRandomLoginName, validateLoginName } from './account-foundation';
import { IdentityStoreData, IdentityStoreDataLegacy, isDesktopAvatar, LoginAccountRecord } from './identity-types';
import { normalizeEmail } from './email-address';

const createEmptyData = (): IdentityStoreData => ({
    schemaVersion: 4,
    identities: {},
    accounts: {},
    memberships: {},
    deviceTokens: {},
});

const cloneData = (data: IdentityStoreData): IdentityStoreData => JSON.parse(JSON.stringify(data));

const omitLegacyMembershipAuthFields = (data: IdentityStoreData): IdentityStoreData => {
    for (const membership of Object.values(data.memberships)) {
        delete membership.claimedSteamId;
        delete membership.claimPersonaName;
        delete membership.challenge;
    }
    return data;
};

function eraseFromStore(data: IdentityStoreData, id: string) {
    delete data.accounts[id];
    delete data.identities[id];
    revokeObsoleteLinks(data);
    if (data.friendLinks) delete data.friendLinks[id];
    for (const [key, member] of Object.entries(data.memberships)) {
        if (member.identityId === id) delete data.memberships[key];
    }
    for (const [key, device] of Object.entries(data.deviceTokens)) {
        if (device.identityId === id) delete data.deviceTokens[key];
    }
}

const isRecord = (value: unknown): value is Record<string, unknown> =>
    !!value && typeof value === 'object' && !Array.isArray(value);

const isPositiveInteger = (value: unknown, maximum: number): value is number =>
    Number.isInteger(value) && Number(value) > 0 && Number(value) <= maximum;

class IdentityMigrationError extends Error {}

const validatePasswordCredential = (password: Record<string, unknown>): void => {
    const params = password.params;
    if (password.algorithm !== 'scrypt' ||
        typeof password.salt !== 'string' || !/^[A-Za-z0-9_-]+$/.test(password.salt) ||
        typeof password.hash !== 'string' || !/^[A-Za-z0-9_-]+$/.test(password.hash) ||
        typeof password.updatedAt !== 'number' || !Number.isFinite(password.updatedAt) ||
        !isRecord(params) ||
        !isPositiveInteger(params.N, 1_048_576) ||
        !isPositiveInteger(params.r, 32) ||
        !isPositiveInteger(params.p, 16) ||
        !isPositiveInteger(params.keyLength, 128) ||
        !isPositiveInteger(params.maxmem, 256 * 1024 * 1024)) {
        throw new Error('account password credential is invalid');
    }
    const salt = Buffer.from(password.salt, 'base64url');
    const hash = Buffer.from(password.hash, 'base64url');
    if (salt.length !== 32 || hash.length !== params.keyLength) throw new Error('account password credential is invalid');
};

const validateLegacyIdentities = (identities: Record<string, unknown>): void => {
    const steamIdentityIds = new Map<string, string>();
    for (const identityValue of Object.values(identities)) {
        if (!isRecord(identityValue)) throw new Error('identity store schema is invalid');
        if (typeof identityValue.identityId !== 'string') throw new Error('identity store schema is invalid');
        if (typeof identityValue.steamId === 'string' && identityValue.steamId) {
            const existing = steamIdentityIds.get(identityValue.steamId);
            if (existing && existing !== identityValue.identityId) throw new Error('identity SteamID is duplicated');
            steamIdentityIds.set(identityValue.steamId, identityValue.identityId);
        }
        if (identityValue.fixedAccount === undefined) continue;
        const fixedAccount = identityValue.fixedAccount;
        if (!isRecord(fixedAccount) || typeof fixedAccount.enabled !== 'boolean' || !isRecord(fixedAccount.password)) {
            throw new Error('fixed account credential is invalid');
        }
        if (typeof identityValue.steamId !== 'string' || !/^7656119\d{10}$/.test(identityValue.steamId)) {
            throw new Error('fixed account credential is invalid');
        }
        try {
            validatePasswordCredential(fixedAccount.password);
        } catch {
            throw new Error('fixed account credential is invalid');
        }
    }
};

export const validateCurrentData = (parsed: Record<string, unknown>): IdentityStoreData => {
    if (!isRecord(parsed.accounts)) throw new Error('identity store schema is invalid');
    if (parsed.friendLinks !== undefined && (!isRecord(parsed.friendLinks) ||
        Object.values(parsed.friendLinks).some(list => !Array.isArray(list) ||
            list.some(id => typeof id !== 'string' || !/^7656119\d{10}$/.test(id)))))
        throw new Error('invalid identity link data');
    const identities = parsed.identities as Record<string, unknown>;
    const steamIdentityIds = new Map<string, string>();
    for (const [identityKey, identityValue] of Object.entries(identities)) {
        if (!isRecord(identityValue) || identityValue.identityId !== identityKey || typeof identityValue.displayName !== 'string' ||
            typeof identityValue.createdAt !== 'number' || typeof identityValue.updatedAt !== 'number' ||
            identityValue.fixedAccount !== undefined) {
            throw new Error('identity store schema is invalid');
        }
        if (identityValue.steamId !== undefined) {
            if (typeof identityValue.steamId !== 'string' || !/^7656119\d{10}$/.test(identityValue.steamId)) {
                throw new Error('identity SteamID is invalid');
            }
            const existing = steamIdentityIds.get(identityValue.steamId);
            if (existing) throw new Error('identity SteamID is duplicated');
            steamIdentityIds.set(identityValue.steamId, identityKey);
        }
        if (identityValue.additionalSteamIds !== undefined) {
            if (!identityValue.steamId || !Array.isArray(identityValue.additionalSteamIds)) {
                throw new Error('identity additional SteamIDs are invalid');
            }
            for (const steamId of identityValue.additionalSteamIds) {
                if (typeof steamId !== 'string' || !/^7656119\d{10}$/.test(steamId)) {
                    throw new Error('identity additional SteamID is invalid');
                }
                if (steamIdentityIds.has(steamId)) throw new Error('identity SteamID is duplicated');
                steamIdentityIds.set(steamId, identityKey);
            }
        }
        if (identityValue.steamNickname !== undefined && typeof identityValue.steamNickname !== 'string') {
            throw new Error('identity Steam nickname is invalid');
        }
        if ((identityValue.customDisplayName !== undefined && typeof identityValue.customDisplayName !== 'boolean') ||
            (identityValue.avatarJpeg !== undefined && !isDesktopAvatar(identityValue.avatarJpeg)) ||
            (identityValue.steamAvatarEnabled !== undefined && identityValue.steamAvatarEnabled !== true) ||
            (identityValue.avatarLogo !== undefined && identityValue.avatarLogo !== true) ||
            (identityValue.steamAvatarJpegs !== undefined && (!isRecord(identityValue.steamAvatarJpegs) ||
                Object.entries(identityValue.steamAvatarJpegs).some(([id, jpeg]) =>
                    !/^7656119\d{10}$/.test(id) || !isDesktopAvatar(jpeg))))) {
            throw new Error('identity desktop profile is invalid');
        }
    }

    const loginNames = new Set<string>();
    const verifiedEmails = new Set<string>();
    for (const [identityId, accountValue] of Object.entries(parsed.accounts)) {
        const identity = identities[identityId];
        if (!isRecord(accountValue) || accountValue.identityId !== identityId || !isRecord(identity) ||
            typeof accountValue.enabled !== 'boolean' || typeof accountValue.createdAt !== 'number' ||
            typeof accountValue.updatedAt !== 'number') {
            throw new Error('login account schema is invalid');
        }
        if (accountValue.email !== undefined || accountValue.emailVerifiedAt !== undefined) {
            const email = normalizeEmail(accountValue.email);
            if (email !== accountValue.email || typeof accountValue.emailVerifiedAt !== 'number' ||
                !Number.isFinite(accountValue.emailVerifiedAt) || accountValue.emailVerifiedAt <= 0 || verifiedEmails.has(email)) {
                throw new Error('login account email is invalid or duplicated');
            }
            verifiedEmails.add(email);
        }
        if (!identity.steamId && !accountValue.emailVerifiedAt) {
            throw new Error('login account identity has no trusted SteamID');
        }
        if (!identity.steamId && accountValue.passwordState !== 'active') throw new Error('website account has no active password');
        if (accountValue.age14ConfirmedAt !== undefined && (!Number.isSafeInteger(accountValue.age14ConfirmedAt) || Number(accountValue.age14ConfirmedAt) <= 0))
            throw new Error('invalid age declaration');
        const loginName = validateLoginName(accountValue.loginName);
        if (loginNames.has(loginName)) throw new Error('login account name is duplicated');
        loginNames.add(loginName);
        if (accountValue.passwordState === 'recovery_required' || accountValue.passwordState === 'steam_only') {
            if (accountValue.password !== undefined) throw new Error('recovery-required account must not have a password');
        } else if (accountValue.passwordState === 'active' && isRecord(accountValue.password)) {
            validatePasswordCredential(accountValue.password);
        } else {
            throw new Error('login account password state is invalid');
        }
    }
    validatePlayIdentities(parsed as unknown as IdentityStoreData);
    return parsed as unknown as IdentityStoreData;
};

const migrateLegacyData = (legacy: IdentityStoreDataLegacy, randomBytes: (size: number) => Buffer): IdentityStoreData => {
    const identities: IdentityStoreData['identities'] = {};
    const accounts: Record<string, LoginAccountRecord> = {};
    const loginNames = new Set<string>();
    for (const [identityId, legacyIdentity] of Object.entries(legacy.identities)) {
        const { fixedAccount, ...identity } = legacyIdentity;
        const steamId = typeof identity.steamId === 'string' && /^7656119\d{10}$/.test(identity.steamId)
            ? identity.steamId
            : undefined;
        identities[identityId] = {
            ...identity,
            steamId,
        };
        if (!steamId) continue;
        const loginName = generateRandomLoginName(loginNames, randomBytes);
        loginNames.add(loginName);
        accounts[identityId] = {
            identityId,
            loginName,
            enabled: fixedAccount?.enabled ?? true,
            passwordState: 'recovery_required',
            createdAt: identity.createdAt,
            updatedAt: identity.updatedAt,
        };
    }
    return {
        schemaVersion: 4,
        identities,
        accounts,
        memberships: legacy.memberships,
        deviceTokens: {},
    };
};

const parseData = (text: string, randomBytes: (size: number) => Buffer): { data: IdentityStoreData; migrated: boolean } => {
    const parsed: unknown = JSON.parse(text);
    if (!isRecord(parsed) || !isRecord(parsed.identities) || !isRecord(parsed.memberships) || !isRecord(parsed.deviceTokens)) {
        throw new Error('identity store schema is invalid');
    }
    if (parsed.schemaVersion === 4) {
        return { data: validateCurrentData(parsed), migrated: false };
    }
    if (parsed.schemaVersion === 3) {
        try {
            return { data: validateCurrentData({ ...parsed, schemaVersion: 4 }), migrated: true };
        } catch (error) {
            throw new IdentityMigrationError(error instanceof Error ? error.message : 'identity migration failed');
        }
    }
    if (parsed.schemaVersion === 1 || parsed.schemaVersion === 2) {
        try {
            validateLegacyIdentities(parsed.identities);
            const migrated = migrateLegacyData(parsed as unknown as IdentityStoreDataLegacy, randomBytes);
            validateCurrentData(migrated as unknown as Record<string, unknown>);
            return { data: migrated, migrated: true };
        } catch (error) {
            throw new IdentityMigrationError(error instanceof Error ? error.message : 'identity migration failed');
        }
    }
    throw new Error('identity store schema is unsupported');
};

interface IdentityStoreOptions {
    fs?: typeof fs;
    randomBytes?: (size: number) => Buffer;
}

export class IdentityStore {
    private data: IdentityStoreData = createEmptyData();
    private writeChain: Promise<void> = Promise.resolve();
    private readonly fileSystem: typeof fs;
    private readonly randomBytes: (size: number) => Buffer;
    readonly filePath: string;
    readonly previousPath: string;

    constructor(filePath: string, options: IdentityStoreOptions = {}) {
        this.fileSystem = options.fs || fs;
        this.randomBytes = options.randomBytes || crypto.randomBytes;
        this.filePath = path.resolve(filePath);
        const extension = path.extname(this.filePath) || '.json';
        this.previousPath = path.join(
            path.dirname(this.filePath),
            `${path.basename(this.filePath, path.extname(this.filePath))}.previous${extension}`,
        );
    }

    // Keep this directory when restoring an earlier identity database. It contains only random account ID hashes.
    private marker(id: string) {
        return path.join(this.filePath + '.erasures', crypto.createHash('sha256').update(id).digest('hex'));
    }

    wasErased(id: string) {
        return this.fileSystem.existsSync(this.marker(id));
    }

    private applyErasures(data: IdentityStoreData): boolean {
        let changed = false;
        for (const id of Object.keys(data.identities)) {
            if (this.fileSystem.existsSync(this.marker(id))) {
                eraseFromStore(data, id);
                changed = true;
            }
        }
        return changed;
    }

    private scrubPrevious(fallback: IdentityStoreData) {
        if (!this.fileSystem.existsSync(this.previousPath)) return;
        const raw = this.fileSystem.readFileSync(this.previousPath, 'utf8');
        let previous: IdentityStoreData;
        try {
            previous = parseData(raw, this.randomBytes).data;
            if (!this.applyErasures(previous)) return;
        } catch (error) {
            if (error instanceof IdentityMigrationError) throw error;
            previous = fallback;
        }
        writePrivateFile(this.fileSystem, this.previousPath, JSON.stringify(previous));
    }

    async eraseAccount(id: string, expectedHash: string) {
        await this.mutate(draft => {
            if (draft.accounts[id]?.password?.hash !== expectedHash) throw new Error('account_changed');
            const profileId = draft.identities[id]?.playerProfileId;
            const marker = this.marker(id);
            this.fileSystem.mkdirSync(path.dirname(marker), { recursive: true, mode: 0o700 });
            writePrivateFile(this.fileSystem, marker, '');
            if (profileId) writePrivateFile(this.fileSystem, this.marker(profileId), '');
            eraseFromStore(draft, id);
            eraseFromStore(this.data, id);
        });
        this.scrubPrevious(this.data);
    }

    async load(): Promise<void> {
        const primaryExists = protectPrivateFile(this.fileSystem, this.filePath);
        const previousExists = protectPrivateFile(this.fileSystem, this.previousPath);
        if (!primaryExists && !previousExists) {
            this.data = createEmptyData();
            await this.persist(this.data);
            return;
        }

        if (primaryExists) {
            let parsed: { data: IdentityStoreData; migrated: boolean } | undefined;
            try {
                parsed = parseData(this.fileSystem.readFileSync(this.filePath, 'utf8'), this.randomBytes);
            } catch (primaryError) {
                if (primaryError instanceof IdentityMigrationError) throw primaryError;
                if (!previousExists) throw primaryError;
            }
            if (parsed) {
                const erased = this.applyErasures(parsed.data);
                if (parsed.migrated || erased) {
                    omitLegacyMembershipAuthFields(parsed.data);
                    await this.persist(parsed.data);
                }
                if (this.fileSystem.existsSync(this.filePath + '.erasures')) this.scrubPrevious(parsed.data);
                this.data = parsed.data;
                return;
            }
        }

        const restored = omitLegacyMembershipAuthFields(
            parseData(this.fileSystem.readFileSync(this.previousPath, 'utf8'), this.randomBytes).data,
        );
        this.applyErasures(restored);
        const recoveredAt = Date.now();
        for (const account of Object.values(restored.accounts)) {
            account.updatedAt = Math.max(account.updatedAt + 1, recoveredAt);
        }
        for (const device of Object.values(restored.deviceTokens)) {
            device.status = 'revoked';
            device.revokedAt = device.deviceForgottenAt = recoveredAt;
        }
        await this.persist(restored, false);
        if (this.fileSystem.existsSync(this.filePath + '.erasures')) this.scrubPrevious(restored);
        this.data = restored;
    }

    record<K extends 'identities' | 'accounts' | 'memberships' | 'deviceTokens'>(table: K, id: string): IdentityStoreData[K][string] | undefined {
        const row = this.data[table][id];
        return row ? structuredClone(row) as IdentityStoreData[K][string] : undefined;
    }

    snapshot(): IdentityStoreData {
        return cloneData(this.data);
    }

    async mutate<T>(mutator: (draft: IdentityStoreData) => T): Promise<T> {
        let result!: T;
        const operation = this.writeChain.then(async () => {
            const draft = cloneData(this.data);
            result = mutator(draft);
            revokeObsoleteLinks(draft);
            validatePlayIdentities(draft);
            omitLegacyMembershipAuthFields(draft);
            await this.persist(draft);
            this.data = draft;
        });
        this.writeChain = operation.then(() => undefined, () => undefined);
        await operation;
        return result;
    }

    async flush(): Promise<void> {
        await this.writeChain;
    }

    private async persist(data: IdentityStoreData, backupCurrent = true): Promise<void> {
        if (backupCurrent && protectPrivateFile(this.fileSystem, this.filePath)) {
            writePrivateFile(this.fileSystem, this.previousPath, this.fileSystem.readFileSync(this.filePath));
        }
        writePrivateFile(this.fileSystem, this.filePath, JSON.stringify(data, null, 2));
    }
}
