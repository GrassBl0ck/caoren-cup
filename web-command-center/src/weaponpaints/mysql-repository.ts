import mysql, { Pool, PoolConnection, RowDataPacket } from 'mysql2/promise';
import { randomBytes } from 'node:crypto';

import type {
    CosmeticUpdate,
    LoadoutRepository,
    PlayerLoadout,
    SkinAuditEntry,
    SkinGroupList,
    SkinGroupScope,
    SkinGroupSelection,
    WeaponWrite,
} from './repository';
import { groupImportStatements, sameSkinGroup, scopedLoadoutSql, SKIN_GROUP_SCHEMA, type SkinGroupSource } from './skin-groups';

const DATABASE_NAME = 'caoren_weaponpaints';

export const WEAPONPAINTS_WEB_SCHEMA_SQL = `
CREATE TABLE IF NOT EXISTS \`web_audit_log\` (
    \`id\` BIGINT UNSIGNED NOT NULL AUTO_INCREMENT,
    \`actor_player_id\` VARCHAR(64) NOT NULL,
    \`actor_role\` VARCHAR(16) NOT NULL,
    \`target_steamid\` VARCHAR(18) NOT NULL,
    \`action\` VARCHAR(32) NOT NULL,
    \`details_json\` TEXT NOT NULL,
    \`created_at\` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (\`id\`),
    KEY \`idx_web_audit_target_created\` (\`target_steamid\`, \`created_at\`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci`;

export const WEAPONPAINTS_RESET_SQL = `
UPDATE \`weapon_loadouts\` SET \`paint_id\` = 0, \`wear\` = 0, \`seed\` = 0,
    \`name_tag\` = '', \`stattrak_enabled\` = 0, \`stattrak_count\` = 0,
    \`keychain_id\` = 0, \`keychain_offset_x\` = 0, \`keychain_offset_y\` = 0,
    \`keychain_offset_z\` = 0, \`keychain_seed\` = 0 WHERE \`steamid\` = ?;
UPDATE \`weapon_stickers\` SET \`sticker_id\` = 0, \`sticker_schema\` = 0,
    \`offset_x\` = 0, \`offset_y\` = 0, \`wear\` = 0, \`scale\` = 1, \`rotation\` = 0
    WHERE \`steamid\` = ?;
UPDATE \`player_cosmetics\` SET \`item_key\` = '' WHERE \`steamid\` = ?`;

export const createWeaponPaintsConnectionOptions = (env: Record<string, string | undefined>) => {
    const database = String(env.WEAPONPAINTS_DB_NAME || DATABASE_NAME).trim();
    if (database !== DATABASE_NAME) throw new Error(`WEAPONPAINTS_DB_NAME 必须为 ${DATABASE_NAME}，禁止连接旧换肤数据库。`);
    return {
        host: String(env.WEAPONPAINTS_DB_HOST || '127.0.0.1'),
        port: Math.max(1, Number(env.WEAPONPAINTS_DB_PORT || 3306)),
        user: String(env.WEAPONPAINTS_DB_USER || ''),
        password: String(env.WEAPONPAINTS_DB_PASSWORD || ''),
        database,
        charset: 'utf8mb4',
        connectionLimit: Math.max(1, Number(env.WEAPONPAINTS_DB_POOL_SIZE || 5)),
        decimalNumbers: true,
    };
};

const AUDIT_SQL = `INSERT INTO \`web_audit_log\`
    (\`actor_player_id\`, \`actor_role\`, \`target_steamid\`, \`action\`, \`details_json\`)
    VALUES (?, ?, ?, ?, ?)`;

const insertAudit = async (connection: Pool | PoolConnection, entry: SkinAuditEntry) => {
    await connection.execute(AUDIT_SQL, [
        entry.actorPlayerId,
        entry.actorRole,
        entry.targetSteamId,
        entry.action,
        JSON.stringify(entry.details || {}),
    ]);
};

export class MySqlLoadoutRepository implements LoadoutRepository {
    private readonly pool: Pool;

    constructor(options: ReturnType<typeof createWeaponPaintsConnectionOptions>) {
        if (!options.user) throw new Error('未配置 WEAPONPAINTS_DB_USER。');
        this.pool = mysql.createPool(options);
    }

    async initialize(groups = false): Promise<void> {
        await this.pool.execute(WEAPONPAINTS_WEB_SCHEMA_SQL);
        if (groups) for (const statement of SKIN_GROUP_SCHEMA) await this.pool.execute(statement);
    }

    async health(): Promise<{ ok: boolean; error?: string }> {
        try {
            await this.pool.query('SELECT 1');
            const [rows] = await this.pool.query<RowDataPacket[]>(
                `SELECT COUNT(*) AS table_count FROM information_schema.tables
                 WHERE table_schema = ? AND table_name IN
                 ('weapon_loadouts', 'weapon_stickers', 'player_cosmetics', 'web_audit_log')`,
                [DATABASE_NAME],
            );
            const count = Number(rows[0]?.table_count || 0);
            return count === 4 ? { ok: true } : { ok: false, error: `换肤数据库表不完整（${count}/4）。` };
        } catch (error) {
            return { ok: false, error: error instanceof Error ? error.message : '数据库连接失败。' };
        }
    }

    async load(steamId: string, scope?: SkinGroupScope): Promise<PlayerLoadout> {
        const group = scope?.active?.id;
        return group ? this.transaction(connection => this.loadRows(connection, steamId, group))
            : this.loadRows(this.pool, steamId);
    }

    private async loadRows(connection: Pool | PoolConnection, steamId: string, groupId?: string): Promise<PlayerLoadout> {
        const query = (sql: string) => connection.query<RowDataPacket[]>(scopedLoadoutSql(sql, !!groupId), [groupId ?? steamId]);
        const [weaponRows] = await query(
            `SELECT \`team\`, \`weapon_defindex\`, \`paint_id\`, \`wear\`, \`seed\`, \`name_tag\`,
                    \`stattrak_enabled\`, \`stattrak_count\`, \`keychain_id\`, \`keychain_offset_x\`,
                    \`keychain_offset_y\`, \`keychain_offset_z\`, \`keychain_seed\`
             FROM \`weapon_loadouts\` WHERE \`steamid\` = ? ORDER BY \`team\`, \`weapon_defindex\``,
        );
        const [stickerRows] = await query(
            `SELECT \`team\`, \`weapon_defindex\`, \`slot\`, \`sticker_id\`, \`sticker_schema\`,
                    \`offset_x\`, \`offset_y\`, \`wear\`, \`scale\`, \`rotation\`
             FROM \`weapon_stickers\` WHERE \`steamid\` = ? ORDER BY \`team\`, \`weapon_defindex\`, \`slot\``,
        );
        const stickersByWeapon = new Map<string, RowDataPacket[]>();
        for (const row of stickerRows) {
            const key = `${row.team}:${row.weapon_defindex}`;
            const list = stickersByWeapon.get(key) || [];
            list.push(row);
            stickersByWeapon.set(key, list);
        }
        const weapons = weaponRows.map((row) => ({
            team: Number(row.team) as 2 | 3,
            weaponDefIndex: Number(row.weapon_defindex),
            paintId: Number(row.paint_id),
            wear: Number(row.wear),
            seed: Number(row.seed),
            nameTag: String(row.name_tag || ''),
            statTrakEnabled: !!row.stattrak_enabled,
            statTrakCount: Number(row.stattrak_count),
            keychain: Number(row.keychain_id) ? {
                id: Number(row.keychain_id), offsetX: Number(row.keychain_offset_x),
                offsetY: Number(row.keychain_offset_y), offsetZ: Number(row.keychain_offset_z), seed: Number(row.keychain_seed),
            } : undefined,
            stickers: (stickersByWeapon.get(`${row.team}:${row.weapon_defindex}`) || [])
                .filter((sticker) => Number(sticker.sticker_id) !== 0)
                .map((sticker) => ({
                    slot: Number(sticker.slot), id: Number(sticker.sticker_id), schema: Number(sticker.sticker_schema),
                    offsetX: Number(sticker.offset_x), offsetY: Number(sticker.offset_y), wear: Number(sticker.wear),
                    scale: Number(sticker.scale), rotation: Number(sticker.rotation),
                })),
        }));
        const [cosmeticRows] = await query(
            `SELECT \`team\`, \`kind\`, \`item_key\` FROM \`player_cosmetics\`
             WHERE \`steamid\` = ? ORDER BY \`team\`, \`kind\``,
        );
        return {
            steamId,
            weapons,
            cosmetics: cosmeticRows.map((row) => ({
                team: Number(row.team) as 2 | 3,
                kind: String(row.kind) as CosmeticUpdate['kind'],
                itemKey: String(row.item_key || ''),
            })),
        };
    }

    async saveWeapon(steamId: string, update: WeaponWrite, audit: SkinAuditEntry, scope?: SkinGroupScope, expectedCount?: number): Promise<void> {
        await this.transaction(async (connection) => {
            const key = await this.writeKey(connection, steamId, scope);
            const execute = (sql: string, params: (string | number)[]) =>
                connection.execute(scopedLoadoutSql(sql, !!scope?.active), params);
            const keychain = update.keychain;
            let count = update.statTrakCount;
            if (scope?.active) {
                const [rows] = await connection.query<RowDataPacket[]>(
                    'SELECT stattrak_count FROM skin_group_weapon_loadouts WHERE steamid = ? AND team = ? AND weapon_defindex = ? FOR UPDATE',
                    [key, update.team, update.weaponDefIndex]);
                const current = Number(rows[0]?.stattrak_count ?? 0);
                if (expectedCount === undefined || update.statTrakCount === expectedCount) count = current;
                else if (expectedCount !== current) throw new Error('StatTrak 计数已变化，请重新打开这件武器后再修改。');
            }
            await execute(
                `INSERT INTO \`weapon_loadouts\`
                 (\`steamid\`, \`team\`, \`weapon_defindex\`, \`paint_id\`, \`wear\`, \`seed\`, \`name_tag\`,
                  \`stattrak_enabled\`, \`stattrak_count\`, \`keychain_id\`, \`keychain_offset_x\`,
                  \`keychain_offset_y\`, \`keychain_offset_z\`, \`keychain_seed\`)
                 VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                 ON DUPLICATE KEY UPDATE \`paint_id\`=VALUES(\`paint_id\`), \`wear\`=VALUES(\`wear\`),
                  \`seed\`=VALUES(\`seed\`), \`name_tag\`=VALUES(\`name_tag\`),
                  \`stattrak_enabled\`=VALUES(\`stattrak_enabled\`), \`stattrak_count\`=VALUES(\`stattrak_count\`),
                  \`keychain_id\`=VALUES(\`keychain_id\`), \`keychain_offset_x\`=VALUES(\`keychain_offset_x\`),
                  \`keychain_offset_y\`=VALUES(\`keychain_offset_y\`), \`keychain_offset_z\`=VALUES(\`keychain_offset_z\`),
                  \`keychain_seed\`=VALUES(\`keychain_seed\`)`,
                [key, update.team, update.weaponDefIndex, update.paintId, update.wear, update.seed, update.nameTag,
                    update.statTrakEnabled ? 1 : 0, count, keychain?.id || 0, keychain?.offsetX || 0,
                    keychain?.offsetY || 0, keychain?.offsetZ || 0, keychain?.seed || 0],
            );
            const stickers = new Map(update.stickers.map((sticker) => [sticker.slot, sticker]));
            for (let slot = 0; slot < 5; slot++) {
                const sticker = stickers.get(slot);
                await execute(
                    `INSERT INTO \`weapon_stickers\`
                     (\`steamid\`, \`team\`, \`weapon_defindex\`, \`slot\`, \`sticker_id\`, \`sticker_schema\`,
                      \`offset_x\`, \`offset_y\`, \`wear\`, \`scale\`, \`rotation\`)
                     VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                     ON DUPLICATE KEY UPDATE \`sticker_id\`=VALUES(\`sticker_id\`), \`sticker_schema\`=VALUES(\`sticker_schema\`),
                      \`offset_x\`=VALUES(\`offset_x\`), \`offset_y\`=VALUES(\`offset_y\`), \`wear\`=VALUES(\`wear\`),
                      \`scale\`=VALUES(\`scale\`), \`rotation\`=VALUES(\`rotation\`)`,
                    [key, update.team, update.weaponDefIndex, slot, sticker?.id || 0, sticker?.schema || 0,
                        sticker?.offsetX || 0, sticker?.offsetY || 0, sticker?.wear || 0, sticker?.scale ?? 1, sticker?.rotation || 0],
                );
            }
            if (update.knifeKey) {
                const knife: CosmeticUpdate = { team: update.team, kind: 'Knife', itemKey: update.knifeKey };
                await this.writeCosmetic(connection, key, knife, {
                    ...audit, action: 'save_cosmetic', details: { ...knife },
                }, scope);
            }
            await insertAudit(connection, audit);
        });
    }

    async saveCosmetic(steamId: string, update: CosmeticUpdate, audit: SkinAuditEntry, scope?: SkinGroupScope): Promise<void> {
        await this.transaction(async (connection) => {
            const key = await this.writeKey(connection, steamId, scope);
            await this.writeCosmetic(connection, key, update, audit, scope);
        });
    }

    private async writeCosmetic(connection: PoolConnection, key: string, update: CosmeticUpdate,
        audit: SkinAuditEntry, scope?: SkinGroupScope): Promise<void> {
        const sql = `INSERT INTO \`player_cosmetics\` (\`steamid\`, \`team\`, \`kind\`, \`item_key\`)
            VALUES (?, ?, ?, ?) ON DUPLICATE KEY UPDATE \`item_key\`=VALUES(\`item_key\`)`;
        await connection.execute(scopedLoadoutSql(sql, !!scope?.active), [key, update.team, update.kind, update.itemKey]);
        await insertAudit(connection, audit);
    }

    async reset(steamId: string, team: 2 | 3 | undefined, audit: SkinAuditEntry, scope?: SkinGroupScope): Promise<void> {
        await this.transaction(async (connection) => {
            const key = await this.writeKey(connection, steamId, scope);
            await this.resetRows(connection, key, team, !!scope?.active);
            await insertAudit(connection, audit);
        });
    }

    async pruneExpiredAudit(): Promise<void> {
        await this.pool.execute('DELETE FROM web_audit_log WHERE created_at < CURRENT_TIMESTAMP - INTERVAL 180 DAY');
    }

    async audit(entry: SkinAuditEntry): Promise<void> {
        await insertAudit(this.pool, entry);
    }

    private async resetRows(connection: PoolConnection, steamId: string, team?: 2 | 3, group = false) {
        const suffix = team ? ' AND `team` = ?' : '';
        const params = team ? [steamId, team] : [steamId];
        const execute = (sql: string) => connection.execute(scopedLoadoutSql(sql, group), params);
        await execute(
            `UPDATE \`weapon_loadouts\` SET \`paint_id\`=0,\`wear\`=0,\`seed\`=0,\`name_tag\`='',\`stattrak_enabled\`=0,\`stattrak_count\`=0,\`keychain_id\`=0,\`keychain_offset_x\`=0,\`keychain_offset_y\`=0,\`keychain_offset_z\`=0,\`keychain_seed\`=0 WHERE \`steamid\` = ?${suffix}`,
        );
        await execute(
            `UPDATE \`weapon_stickers\` SET \`sticker_id\`=0,\`sticker_schema\`=0,\`offset_x\`=0,\`offset_y\`=0,\`wear\`=0,\`scale\`=1,\`rotation\`=0 WHERE \`steamid\` = ?${suffix}`,
        );
        await execute(`UPDATE \`player_cosmetics\` SET \`item_key\`='' WHERE \`steamid\` = ?${suffix}`);
    }

    async listGroups(identityId: string): Promise<SkinGroupList> {
        return this.transaction(async connection => {
            const [rows] = await connection.query<RowDataPacket[]>(
                'SELECT id, name FROM skin_groups WHERE identity_id = ? ORDER BY name, id', [identityId]);
            return { groups: rows.map(row => ({ id: String(row.id), name: String(row.name) })),
                active: await this.readActiveGroup(connection, identityId) };
        });
    }

    async createGroup(identityId: string, name: string, source: SkinGroupSource | undefined, audit: SkinAuditEntry) {
        return this.transaction(async connection => {
            const current = await this.lockActiveGroup(connection, identityId);
            if (!current && (!source || !('steamId' in source))) {
                throw new Error('请先选择一个已绑定的 Steam 账号作为第一组的来源。');
            }
            const id = randomBytes(8).toString('hex');
            await connection.execute('INSERT INTO skin_groups (id, identity_id, name) VALUES (?, ?, ?)', [id, identityId, name]);
            if (source) {
                if ('groupId' in source) await this.requireOwnedGroup(connection, identityId, source.groupId);
                for (const sql of groupImportStatements('groupId' in source)) {
                    await connection.execute(sql, [id, 'steamId' in source ? source.steamId : source.groupId]);
                }
            }
            if (!current) await this.activate(connection, identityId, id);
            await insertAudit(connection, { ...audit, details: { groupId: id, source } });
            return { id, activated: !current };
        });
    }

    async renameGroup(identityId: string, id: string, name: string, audit: SkinAuditEntry) {
        await this.transaction(async connection => {
            await this.requireOwnedGroup(connection, identityId, id);
            await connection.execute('UPDATE skin_groups SET name = ? WHERE identity_id = ? AND id = ?', [name, identityId, id]);
            await insertAudit(connection, { ...audit, details: { groupId: id } });
        });
    }

    async activateGroup(identityId: string, id: string, expected: unknown, audit: SkinAuditEntry) {
        return this.transaction(async connection => {
            const current = await this.lockActiveGroup(connection, identityId);
            if (!sameSkinGroup(current, expected)) throw new Error('启用组已变化，请刷新换肤中心后再切换。');
            await this.requireOwnedGroup(connection, identityId, id);
            if (current?.id === id) return false;
            await this.activate(connection, identityId, id);
            await insertAudit(connection, { ...audit, details: { groupId: id } });
            return true;
        });
    }

    private async writeKey(connection: PoolConnection, steamId: string, scope?: SkinGroupScope) {
        if (!scope) return steamId;
        const current = await this.lockActiveGroup(connection, scope.identityId);
        if (!sameSkinGroup(current, scope.active)) throw new Error('启用组已变化，请刷新换肤中心后再编辑。');
        return current?.id ?? steamId;
    }

    private async readActiveGroup(connection: PoolConnection, identityId: string, lock = false): Promise<SkinGroupSelection | null> {
        const [rows] = await connection.query<RowDataPacket[]>(
            'SELECT group_id, revision FROM skin_group_active WHERE identity_id = ?' + (lock ? ' FOR UPDATE' : ''), [identityId]);
        return rows[0]?.group_id ? { id: String(rows[0].group_id), version: Number(rows[0].revision) } : null;
    }

    private async lockActiveGroup(connection: PoolConnection, identityId: string) {
        await connection.execute('INSERT IGNORE INTO skin_group_active (identity_id) VALUES (?)', [identityId]);
        return this.readActiveGroup(connection, identityId, true);
    }

    private async requireOwnedGroup(connection: PoolConnection, identityId: string, id: string) {
        const [rows] = await connection.query<RowDataPacket[]>('SELECT id FROM skin_groups WHERE identity_id = ? AND id = ?', [identityId, id]);
        if (!rows.length) throw new Error('找不到这个皮肤组。');
    }

    private async activate(connection: PoolConnection, identityId: string, id: string) {
        await connection.execute('UPDATE skin_group_active SET group_id = ?, revision = revision + 1 WHERE identity_id = ?', [id, identityId]);
    }

    private async transaction<T>(work: (connection: PoolConnection) => Promise<T>): Promise<T> {
        const connection = await this.pool.getConnection();
        try {
            await connection.beginTransaction();
            const result = await work(connection);
            await connection.commit();
            return result;
        } catch (error) {
            await connection.rollback();
            throw error;
        } finally {
            connection.release();
        }
    }
}
