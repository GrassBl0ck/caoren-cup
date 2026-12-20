import type { GameModeId, MatchOptions } from './types';

export const DEFAULT_GAME_MODE_WARMUP_SECONDS = 20;

export type GameModeAvailability = 'available' | 'planned';

export interface GameModeCvarDefinition {
  name: string;
  type: 'integer' | 'decimal' | 'boolean';
  defaultValue: string;
  min?: number;
  max?: number;
  webEditable: boolean;
}

export interface GameModeManifest {
  id: GameModeId;
  displayName: string;
  pluginKey: string;
  availability: GameModeAvailability;
  requiredMap?: string;
  defaultWarmupSeconds: number;
  cvars: GameModeCvarDefinition[];
}

const standardCvars = (overrides: Partial<Record<GameModeId, GameModeCvarDefinition[]>> = {}) =>
  overrides;

export const GAME_MODE_MANIFESTS: Record<GameModeId, GameModeManifest> = {
  chaos: {
    id: 'chaos', displayName: '规则轮盘', pluginKey: 'CaorenCupGamemode_Chaos',
    availability: 'available', defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [
      { name: 'mp_freezetime', type: 'integer', defaultValue: '15', min: 15, max: 15, webEditable: false },
      { name: 'css_chaos_interval', type: 'integer', defaultValue: '1', min: 1, max: 30, webEditable: true },
      { name: 'css_chaos_budget', type: 'integer', defaultValue: '7', min: 1, webEditable: true },
      { name: 'css_chaos_exclusive', type: 'boolean', defaultValue: '1', webEditable: true },
    ],
  },
  infection: {
    id: 'infection', displayName: '生化模式', pluginKey: 'CaorenCupGamemode_Infection',
    availability: 'available', defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS, cvars: [],
  },
  random: {
    id: 'random', displayName: '随机乱斗', pluginKey: 'CaorenCupGamemode_Random',
    availability: 'available', defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [
      { name: 'mp_maxrounds', type: 'integer', defaultValue: '24', min: 24, max: 24, webEditable: false },
      { name: 'mp_halftime', type: 'boolean', defaultValue: '1', webEditable: false },
      { name: 'mp_freezetime', type: 'integer', defaultValue: '25', min: 25, max: 25, webEditable: false },
      { name: 'mp_match_can_clinch', type: 'boolean', defaultValue: '0', webEditable: false },
      { name: 'mp_overtime_enable', type: 'boolean', defaultValue: '0', webEditable: false },
      { name: 'mp_startmoney', type: 'integer', defaultValue: '0', min: 0, max: 0, webEditable: false },
    ],
  },
  competitive: {
    id: 'competitive',
    displayName: 'Competitive',
    pluginKey: 'CaorenCupGamemode_Competitive',
    availability: 'available',
    defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [
      { name: 'mp_freezetime', type: 'integer', defaultValue: '12', min: 0, max: 60, webEditable: true },
      { name: 'mp_roundtime_defuse', type: 'decimal', defaultValue: '1.92', min: 0.1, max: 15, webEditable: true },
      { name: 'mp_round_restart_delay', type: 'decimal', defaultValue: '7', min: 0, max: 30, webEditable: true },
      { name: 'mp_maxrounds', type: 'integer', defaultValue: '24', min: 1, max: 100, webEditable: true },
      { name: 'mp_halftime', type: 'boolean', defaultValue: '1', webEditable: true },
      { name: 'mp_warmuptime', type: 'integer', defaultValue: String(DEFAULT_GAME_MODE_WARMUP_SECONDS), min: 1, max: 300, webEditable: true },
      { name: 'mp_warmup_pausetimer', type: 'boolean', defaultValue: '1', webEditable: false },
      { name: 'mp_startmoney', type: 'integer', defaultValue: '800', min: 0, max: 65535, webEditable: true },
      { name: 'mp_buytime', type: 'decimal', defaultValue: '20', min: 0, max: 99999, webEditable: true },
      { name: 'mp_buy_anywhere', type: 'boolean', defaultValue: '0', webEditable: true },
    ],
  },
  rush: {
    id: 'rush',
    displayName: 'RUSH',
    pluginKey: 'CaorenCupGamemode_RUSH',
    availability: 'available',
    requiredMap: 'rush_001',
    defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [
      { name: 'mp_freezetime', type: 'integer', defaultValue: '12', min: 0, max: 60, webEditable: true },
      { name: 'mp_roundtime_defuse', type: 'decimal', defaultValue: '1.5', min: 0.1, max: 15, webEditable: true },
      { name: 'mp_maxrounds', type: 'integer', defaultValue: '15', min: 1, max: 100, webEditable: true },
      { name: 'mp_halftime', type: 'boolean', defaultValue: '1', webEditable: true },
      { name: 'mp_warmuptime', type: 'integer', defaultValue: String(DEFAULT_GAME_MODE_WARMUP_SECONDS), min: 1, max: 300, webEditable: true },
      { name: 'mp_warmup_pausetimer', type: 'boolean', defaultValue: '1', webEditable: false },
      { name: 'mp_autoteambalance', type: 'boolean', defaultValue: '0', webEditable: true },
      { name: 'mp_limitteams', type: 'integer', defaultValue: '10', min: 0, max: 10, webEditable: true },
    ],
  },
  duel: {
    id: 'duel',
    displayName: 'Duel（单挑）',
    pluginKey: 'CaorenDuel',
    availability: 'available',
    defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [],
  },
  ability: {
    id: 'ability',
    displayName: 'Ability（异能）',
    pluginKey: 'CaorenCupGamemode_Ability',
    availability: 'available',
    defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [
      { name: 'mp_freezetime', type: 'integer', defaultValue: '12', min: 0, max: 60, webEditable: true },
      { name: 'mp_roundtime_defuse', type: 'decimal', defaultValue: '1.92', min: 0.1, max: 15, webEditable: true },
      { name: 'mp_round_restart_delay', type: 'decimal', defaultValue: '7', min: 0, max: 30, webEditable: true },
      { name: 'mp_maxrounds', type: 'integer', defaultValue: '24', min: 1, max: 100, webEditable: true },
      { name: 'mp_halftime', type: 'boolean', defaultValue: '1', webEditable: true },
      { name: 'mp_warmuptime', type: 'integer', defaultValue: String(DEFAULT_GAME_MODE_WARMUP_SECONDS), min: 1, max: 300, webEditable: true },
      { name: 'mp_warmup_pausetimer', type: 'boolean', defaultValue: '1', webEditable: false },
      { name: 'mp_startmoney', type: 'integer', defaultValue: '800', min: 0, max: 65535, webEditable: true },
      { name: 'mp_buytime', type: 'decimal', defaultValue: '20', min: 0, max: 99999, webEditable: true },
      { name: 'mp_buy_anywhere', type: 'boolean', defaultValue: '0', webEditable: true },
    ],
  },
  undercover: {
    id: 'undercover',
    displayName: 'Undercover（卧底）',
    pluginKey: 'CaorenCupGamemode_Undercover',
    availability: 'planned',
    defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [],
  },
  unbalanced: {
    id: 'unbalanced',
    displayName: 'Unbalanced（非对称竞技）',
    pluginKey: 'CaorenCupGamemode_Unbalanced',
    availability: 'available',
    defaultWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
    cvars: [{ name: 'mp_freezetime', type: 'integer', defaultValue: '15', min: 15, max: 15, webEditable: false }],
  },
};

// Keep this exported so future mode manifests can be assembled without duplicating
// the standard CVar shape. It is intentionally unused until another mode is shipped.
export const GAME_MODE_STANDARD_CVARS = standardCvars();

export const isAvailableGameMode = (modeId: GameModeId): boolean =>
  GAME_MODE_MANIFESTS[modeId].availability === 'available';

// Optional modes require a heartbeat from their installed game provider.
const modesRequiringHeartbeat = new Set<GameModeId>(['random', 'unbalanced', 'chaos', 'infection']);
export const isLoadedGameMode = (modeId: GameModeId, loaded?: readonly GameModeId[]): boolean =>
  isAvailableGameMode(modeId) && (!modesRequiringHeartbeat.has(modeId) || loaded?.includes(modeId) === true);

export const normalizeGameModeId = (raw: unknown, legacy?: Partial<MatchOptions>): GameModeId => {
  if (typeof raw === 'string' && raw in GAME_MODE_MANIFESTS) return raw as GameModeId;
  if (legacy?.matchMode === 'duel') return 'competitive';
  if (legacy?.undercoverModeEnabled === true) return 'undercover';
  if (legacy?.unbalancedModeEnabled === true) return 'unbalanced';
  return 'competitive';
};

export const normalizeGameModeOverrides = (modeId: GameModeId, raw: unknown): Record<string, string> => {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return {};
  const allowed = new Map(
    GAME_MODE_MANIFESTS[modeId].cvars
      .filter(item => item.webEditable)
      .map(item => [item.name, item]),
  );
  const result: Record<string, string> = {};
  for (const [name, value] of Object.entries(raw as Record<string, unknown>)) {
    const definition = allowed.get(name);
    if (!definition || typeof value !== 'string') continue;
    if (!validateModeCvar(definition, value)) continue;
    result[name] = name === 'css_chaos_exclusive' ? value.toLowerCase() : value;
  }
  return result;
};

export const validateModeCvar = (definition: GameModeCvarDefinition, value: string): boolean => {
  if (definition.type === 'boolean') return ['0', '1', 'true', 'false'].includes(value.toLowerCase());
  // Match the game command's Int32 representation without advertising a gameplay ceiling.
  if (definition.name === 'css_chaos_budget' && (!/^\d+$/.test(value) || Number(value) > 2147483647)) return false;
  const numeric = Number(value);
  if (!Number.isFinite(numeric)) return false;
  if (definition.type === 'integer' && !Number.isInteger(numeric)) return false;
  if (definition.min !== undefined && numeric < definition.min) return false;
  if (definition.max !== undefined && numeric > definition.max) return false;
  return true;
};

export const modeUsesUndercoverFlow = (modeId: GameModeId): boolean => modeId === 'undercover';
export const modeUsesUnbalancedRoster = (modeId: GameModeId): boolean => modeId === 'unbalanced';
export const modeUsesAbilityFlow = (modeId: GameModeId): boolean => modeId === 'ability';

const teamResultsOnly = new Set<GameModeId>(['duel', 'ability', 'chaos', 'random', 'infection']);

// Older duel rooms can have gameModeId=competitive and matchMode=duel.
export function settlesPersonalStats(options?: Partial<MatchOptions>): boolean {
  if (options?.matchMode === 'duel') return false;
  if (!options?.gameModeId) return !options?.abilityModeEnabled;
  return !teamResultsOnly.has(options.gameModeId);
}
