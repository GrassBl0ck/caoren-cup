import { WeaponPaintsCatalog } from './catalog';
import type { CosmeticKind, CosmeticUpdate, LoadoutRepository, SkinAuditEntry, SkinGroupScope, WeaponWrite } from './repository';
import type { ResolvedSkinActor } from './permissions';
import { isWeaponAvailableForTeam } from './team-policy';
import { validateTeam, validateWeaponUpdate } from './validation';

const auditFor = (
    actor: ResolvedSkinActor,
    action: SkinAuditEntry['action'],
    details?: Record<string, unknown>,
): SkinAuditEntry => ({ ...actor, action, details });

export class WeaponPaintsService {
    constructor(
        readonly catalog: WeaponPaintsCatalog,
        private readonly repository: LoadoutRepository,
        private readonly enqueueRefresh: (command: string) => void,
    ) {}

    health() {
        return this.repository.health();
    }

    load(actor: ResolvedSkinActor, scope?: SkinGroupScope) {
        return this.repository.load(actor.targetSteamId, scope);
    }

    async saveWeapon(actor: ResolvedSkinActor, raw: Record<string, any>, scope?: SkinGroupScope, refreshIds?: string[], expectedCount?: number) {
        const update: WeaponWrite = validateWeaponUpdate(raw);
        if (!this.catalog.hasWeaponPaint(update.weaponDefIndex, update.paintId)) {
            throw new Error('所选武器皮肤不在服务器本地目录中。');
        }
        const isGun = this.catalog.isGunDefIndex(update.weaponDefIndex);
        if (raw.knifeKey !== undefined) {
            if (isGun || typeof raw.knifeKey !== 'string' || !this.catalog.hasKnifeKey(raw.knifeKey, update.weaponDefIndex))
                throw new Error('所选刀型与涂装不匹配，请重新选择。');
            update.knifeKey = raw.knifeKey;
        }
        if (isGun && !isWeaponAvailableForTeam(update.weaponDefIndex, update.team)) {
            throw new Error('所选枪械不可用于当前阵营。');
        }
        if (!isGun && update.stickers.some((sticker) => sticker.id)) {
            throw new Error('只有枪械可以使用印花。');
        }
        if (!isGun && update.keychain?.id) {
            throw new Error('只有枪械可以使用挂件。');
        }
        for (const sticker of update.stickers) {
            if (sticker.id && !this.catalog.hasSimpleItem('sticker', sticker.id)) throw new Error(`印花槽 ${sticker.slot + 1} 的 ID 不在服务器本地目录中。`);
        }
        if (update.keychain?.id && !this.catalog.hasSimpleItem('keychain', update.keychain.id)) {
            throw new Error('所选挂件不在服务器本地目录中。');
        }
        await this.repository.saveWeapon(actor.targetSteamId, update, auditFor(actor, 'save_weapon', {
            team: update.team,
            weaponDefIndex: update.weaponDefIndex,
            paintId: update.paintId,
        }), scope, expectedCount);
        this.refreshPlayers(refreshIds ?? [actor.targetSteamId]);
        return update;
    }

    async saveCosmetic(actor: ResolvedSkinActor, raw: Record<string, any>, scope?: SkinGroupScope, refreshIds?: string[]) {
        const team = validateTeam(raw.team);
        const kind = String(raw.kind || '') as CosmeticKind;
        const itemKey = String(raw.itemKey || '').trim();
        if (!(['Knife', 'Glove', 'Agent', 'MusicKit', 'Pin'] as CosmeticKind[]).includes(kind)) throw new Error('装饰品分类无效。');
        const valid = kind === 'Knife'
            ? this.catalog.hasKnifeKey(itemKey)
            : kind === 'Glove'
                ? this.catalog.hasItemKey('glove', itemKey)
                : kind === 'Agent'
                    ? this.catalog.hasItemKey('agent', itemKey, team)
                    : !itemKey || this.catalog.hasSimpleItem(kind === 'MusicKit' ? 'music' : 'pin', Number(itemKey));
        if (!valid) throw new Error('所选装饰品不在服务器本地目录中，或不适用于当前阵营。');
        const update: CosmeticUpdate = { team, kind, itemKey };
        await this.repository.saveCosmetic(actor.targetSteamId, update, auditFor(actor, 'save_cosmetic', { team, kind, itemKey }), scope);
        this.refreshPlayers(refreshIds ?? [actor.targetSteamId]);
        return update;
    }

    async reset(actor: ResolvedSkinActor, teamRaw?: unknown, scope?: SkinGroupScope, refreshIds?: string[]) {
        const team = teamRaw === undefined || teamRaw === null || teamRaw === '' ? undefined : validateTeam(teamRaw);
        if (actor.actorRole !== 'Admin' && team === undefined) {
            throw new Error('玩家只能清空自己的当前阵营配置。');
        }
        await this.repository.reset(actor.targetSteamId, team, auditFor(actor, 'reset', { team: team || 'all' }), scope);
        this.refreshPlayers(refreshIds ?? [actor.targetSteamId]);
    }

    async forceRefresh(actor: ResolvedSkinActor) {
        this.requireAdmin(actor);
        await this.repository.audit(auditFor(actor, 'force_refresh'));
        this.enqueueRefresh(`wp_refresh ${actor.targetSteamId}`);
    }

    refreshPlayers(steamIds: readonly string[]) {
        for (const id of new Set(steamIds)) {
            if (/^7656119\d{10}$/.test(id)) this.enqueueRefresh(`wp_refresh ${id} safe`);
        }
    }

    private requireAdmin(actor: ResolvedSkinActor) {
        if (actor.actorRole !== 'Admin') throw new Error('只有管理员可以执行此操作。');
    }
}
