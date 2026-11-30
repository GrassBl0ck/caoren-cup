import type { SkinGroupSelection } from './repository';

export const groupIdPattern = /^[a-f0-9]{16}$/;

export const sameSkinGroup = (a: SkinGroupSelection | null, b: unknown): boolean =>
    a === null ? b === null : !!b && typeof b === 'object' &&
        'id' in b && 'version' in b && b.id === a.id && b.version === a.version;

export function validateSkinGroupName(raw: unknown): string {
    const name = typeof raw === 'string' ? raw.trim().normalize('NFC') : '';
    if (!name || [...name].length > 32 || /[\p{Cc}\p{Cf}]/u.test(name)) {
        throw new Error('请输入 1 至 32 个有效字符作为皮肤组名称。');
    }
    return name;
}

// Column layouts match the legacy tables, but only the new tables store group keys.
export const groupTables = {
    weapon_loadouts: 'skin_group_weapon_loadouts',
    weapon_stickers: 'skin_group_weapon_stickers',
    player_cosmetics: 'skin_group_player_cosmetics',
} as const;

export const SKIN_GROUP_SCHEMA = [
    `CREATE TABLE IF NOT EXISTS skin_groups (
         id CHAR(16) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
         identity_id VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
         name VARCHAR(32) NOT NULL,
         UNIQUE KEY skin_group_owner_name (identity_id, name)
     ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci`,
    `CREATE TABLE IF NOT EXISTS skin_group_active (
         identity_id VARCHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
         group_id CHAR(16) CHARACTER SET ascii COLLATE ascii_bin NULL,
         revision INT UNSIGNED NOT NULL DEFAULT 0
     ) ENGINE=InnoDB`,
    ...Object.entries(groupTables).map(([old, group]) => `CREATE TABLE IF NOT EXISTS ${group} LIKE ${old}`),
];

export type SkinGroupSource = { steamId: string } | { groupId: string };

const importColumns = {
    weapon_loadouts: 'team, weapon_defindex, paint_id, wear, seed, name_tag, stattrak_enabled, stattrak_count, keychain_id, keychain_offset_x, keychain_offset_y, keychain_offset_z, keychain_seed',
    weapon_stickers: 'team, weapon_defindex, slot, sticker_id, sticker_schema, offset_x, offset_y, wear, scale, rotation',
    player_cosmetics: 'team, kind, item_key',
} as const;

export function groupImportStatements(fromGroup: boolean): string[] {
    return Object.entries(groupTables).map(([old, group]) => {
        const columns = importColumns[old as keyof typeof importColumns];
        return `INSERT INTO ${group} (steamid, ${columns})
                SELECT ?, ${columns} FROM ${fromGroup ? group : old} WHERE steamid = ?`;
    });
}

export const scopedLoadoutSql = (sql: string, group: boolean) =>
    group ? sql.replace(/\x60(weapon_loadouts|weapon_stickers|player_cosmetics)\x60/g,
        (_all, table: keyof typeof groupTables) => '\x60' + groupTables[table] + '\x60') : sql;
