import path from 'node:path';
import { existsSync } from 'node:fs';

import { enqueuePluginCommand } from '../plugin-command-queue';
import { WeaponPaintsCatalog } from './catalog';
import { buildWeaponPaintsHealth, type WeaponPaintsHealthInput } from './health';
import { createWeaponPaintsConnectionOptions, MySqlLoadoutRepository } from './mysql-repository';
import { WeaponPaintsService } from './service';
import { requireWeaponPaintsWebEnabled, WeaponPaintsSettingsStore } from './settings';
import { skinGroupsEnabled } from '../identity/game-profile-sync';

export const resolveWeaponPaintsDataRoot = (cwd: string, configuredRoot?: string) => {
    if (configuredRoot) return path.resolve(cwd, configuredRoot);
    const packagedRoot = path.resolve(cwd, 'weaponpaints-data');
    if (existsSync(packagedRoot)) return packagedRoot;
    return path.resolve(cwd, '..', 'cs', 'game-plugin', 'PluginSplit', 'CaorenCupQOLs', 'CaorenWeaponPaints', 'data');
};

export class WeaponPaintsRuntime {
    catalog?: WeaponPaintsCatalog;
    service?: WeaponPaintsService;
    readonly settings: WeaponPaintsSettingsStore;
    private repository?: MySqlLoadoutRepository;
    private catalogError?: string;
    private databaseError?: string;

    constructor(settings?: WeaponPaintsSettingsStore) {
        this.settings = settings || new WeaponPaintsSettingsStore(
            path.resolve(__dirname, '..', '..', 'runtime', 'weaponpaints-settings.json'),
        );
    }

    async initialize() {
        await this.settings.initialize();
        const dataRoot = resolveWeaponPaintsDataRoot(process.cwd(), process.env.WEAPONPAINTS_DATA_ROOT);
        const imageRoot = process.env.WEAPONPAINTS_IMAGE_ROOT
            ? path.resolve(process.env.WEAPONPAINTS_IMAGE_ROOT)
            : path.resolve(process.cwd(), 'public', 'weaponpaints');
        try {
            this.catalog = await WeaponPaintsCatalog.load(dataRoot, imageRoot);
            this.catalogError = undefined;
        } catch (error) {
            this.catalog = undefined;
            this.catalogError = error instanceof Error ? error.message : '本地物品目录加载失败。';
        }
        if (!this.catalog) return;
        try {
            const options = createWeaponPaintsConnectionOptions(process.env);
            this.repository = new MySqlLoadoutRepository(options);
            await this.repository.initialize(skinGroupsEnabled());
            this.service = new WeaponPaintsService(this.catalog, this.repository, (command) => {
                enqueuePluginCommand('EXECUTE_SERVER_COMMAND', { command, label: '换肤配置刷新' });
            });
            this.databaseError = undefined;
        } catch (error) {
            this.databaseError = error instanceof Error ? error.message : '换肤数据库初始化失败。';
        }
    }

    async pruneExpiredAudit(): Promise<void> {
        if (this.repository && !this.databaseError) await this.repository.pruneExpiredAudit();
    }

    requireCatalog() {
        requireWeaponPaintsWebEnabled(this.settings);
        if (!this.catalog) throw new Error(this.catalogError || '本地物品目录尚未就绪。');
        return this.catalog;
    }

    requireService() {
        requireWeaponPaintsWebEnabled(this.settings);
        if (!this.service) throw new Error(this.databaseError || this.catalogError || '换肤服务尚未配置。');
        return this.service;
    }

    requireGroupRepository() {
        this.requireService();
        if (!skinGroupsEnabled() || !this.repository) throw new Error('本站尚未启用皮肤组。');
        return this.repository;
    }

    async health(bridge: WeaponPaintsHealthInput['bridge'] = { ok: false, lastHeartbeatAt: null }) {
        const database = this.repository ? await this.repository.health() : { ok: false, error: this.databaseError || '未配置换肤数据库。' };
        return buildWeaponPaintsHealth({
            settings: this.settings.snapshot(),
            catalog: this.catalog
                ? { ok: true, counts: this.catalog.summary() }
                : { ok: false, error: this.catalogError || '本地物品目录未加载。' },
            database,
            bridge,
        });
    }
}

export const weaponPaintsRuntime = new WeaponPaintsRuntime();
export const initializeWeaponPaintsRuntime = () => weaponPaintsRuntime.initialize();
