import type { WeaponUpdate } from './validation';

export type CosmeticKind = 'Knife' | 'Glove' | 'Agent' | 'MusicKit' | 'Pin';

export interface CosmeticUpdate {
    team: 2 | 3;
    kind: CosmeticKind;
    itemKey: string;
}

export interface WeaponLoadout extends WeaponUpdate {}

// A knife model and its finish are one edit. Older callers can still update just the finish.
export interface WeaponWrite extends WeaponUpdate {
    knifeKey?: string;
}

export interface PlayerCosmetic extends CosmeticUpdate {}

export interface PlayerLoadout {
    steamId: string;
    weapons: WeaponLoadout[];
    cosmetics: PlayerCosmetic[];
}

export interface SkinGroupSelection {
    id: string;
    version: number;
}

export interface SkinGroupScope {
    identityId: string;
    active: SkinGroupSelection | null;
}

export interface SkinGroupList {
    groups: { id: string; name: string }[];
    active: SkinGroupSelection | null;
}

export interface SkinAuditEntry {
    actorPlayerId: string;
    actorRole: 'Admin' | 'Player';
    targetSteamId: string;
    action: 'save_weapon' | 'save_cosmetic' | 'reset' | 'force_refresh' | 'create_group' | 'rename_group' | 'activate_group';
    details?: Record<string, unknown>;
}

export interface LoadoutRepository {
    health(): Promise<{ ok: boolean; error?: string }>;
    load(steamId: string, scope?: SkinGroupScope): Promise<PlayerLoadout>;
    saveWeapon(steamId: string, update: WeaponWrite, audit: SkinAuditEntry, scope?: SkinGroupScope, expectedCount?: number): Promise<void>;
    saveCosmetic(steamId: string, update: CosmeticUpdate, audit: SkinAuditEntry, scope?: SkinGroupScope): Promise<void>;
    reset(steamId: string, team: 2 | 3 | undefined, audit: SkinAuditEntry, scope?: SkinGroupScope): Promise<void>;
    audit(entry: SkinAuditEntry): Promise<void>;
}
