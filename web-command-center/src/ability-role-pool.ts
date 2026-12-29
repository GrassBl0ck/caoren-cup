import { readFileSync } from 'node:fs';
import { getAbilityCatalog } from './ability-catalog';
import releasedRoles from './released-ability-roles.json';
import type { AbilityId, GameSession } from './types';

const catalogIds = new Set(getAbilityCatalog().map(({ id }) => id));
const releaseEntries = Object.entries(releasedRoles) as [AbilityId, string][];

export const readConfiguredAbilityRoleIds = (settings: unknown): AbilityId[] => {
    if (settings === null || typeof settings !== 'object' || Array.isArray(settings))
        throw new Error('职业配置需要是 JSON 对象。');
    const flags = settings as Record<string, unknown>;
    return releaseEntries.filter(([, flag]) => {
        if (!Object.prototype.hasOwnProperty.call(flags, flag)) return true;
        if (typeof flags[flag] !== 'boolean') throw new Error(`职业开关 ${flag} 需要是布尔值。`);
        return flags[flag];
    }).map(([id]) => id);
};

const loadAbilityRolePool = (): { ids: AbilityId[]; error?: string } => {
    const file = process.env.CAOREN_ABILITY_ROLE_SETTINGS_PATH?.trim();
    if (!file) return { ids: readConfiguredAbilityRoleIds({}) };
    try {
        return { ids: readConfiguredAbilityRoleIds(JSON.parse(readFileSync(file, 'utf8').replace(/^\uFEFF/, ''))) };
    } catch {
        return { ids: [], error: '无法读取游戏服职业配置，请管理员核对配置文件后重启网页服务。' };
    }
};

export const configuredAbilityRolePool = loadAbilityRolePool();

export const lockedAbilityRoleIds = (session: GameSession): AbilityId[] | undefined =>
    session.abilityDraftState?.availableAbilityIds ?? session.abilityBanState?.availableAbilityIds;

export const availableAbilityRoleIds = (session: GameSession): AbilityId[] =>
    lockedAbilityRoleIds(session) ?? configuredAbilityRolePool.ids;

export const parseBridgeAbilityRoleIds = (value: unknown): AbilityId[] | undefined => {
    if (!Array.isArray(value) || value.length > catalogIds.size || new Set(value).size !== value.length
        || !value.every((id): id is AbilityId => catalogIds.has(id))) return undefined;
    return value;
};

export const abilityRolePoolSyncIssue = (session: GameSession): string | undefined => {
    const expected = lockedAbilityRoleIds(session);
    if (!expected) return undefined;
    const actual = session.bridgeAbilityRoleIds;
    if (!actual) return '等待本场游戏服报告实际启用的职业名单。';
    if (actual.length !== expected.length || !expected.every(id => actual.includes(id)))
        return '本场锁定职业名单与游戏服不一致。请核对游戏服职业配置；名单改变后需重新禁选。';
};
