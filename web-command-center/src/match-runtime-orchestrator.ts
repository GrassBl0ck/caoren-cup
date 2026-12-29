import { isCurrentAbilitySyncConfirmed } from './ability-phase-one-policy';
import { DEFAULT_GAME_MODE_WARMUP_SECONDS, normalizeGameModeOverrides } from './game-mode';
import { isEarlyFormalServerPhase } from './formal-server-lifecycle';
import type { BridgeCommand } from './plugin-command-queue';
import { enqueuePluginCommand } from './plugin-command-queue';
import { getGamePlayers } from './player-utils';
import type { GameSession, Player } from './types';
import { supportsFormalMatchMode, type MatchRuntimeStage } from './match-runtime-types';

export const isBridgeMatchRuntimeEnabled = (session: GameSession): boolean =>
    session.matchOptions?.matchRuntimeEnabled === true
    && session.matchOptions?.matchController === 'caoren'
    && session.matchOptions?.matchMode !== 'duel'
    && supportsFormalMatchMode(session.matchOptions?.gameModeId);

export const MATCH_RUNTIME_COMMAND_TYPE = 'MATCH_RUNTIME_COMMAND';

export const canConfirmUndercoverReady = (session: GameSession, player: Player): boolean =>
    !session.matchOptions.undercoverModeEnabled || (session.rolesReleased && !!player.gameRole &&
        (player.gameRole !== 'Undercover' || player.undercoverTaskAckStage === 'read'));

export type MatchRuntimeAction =
    | 'load'
    | 'begin_warmup'
    | 'begin_ready_check'
    | 'begin_going_live'
    | 'confirm_side_swap'
    | 'set_ready_from_web'
    | 'add_pregame_seat'
    | 'tactical_pause'
    | 'technical_pause'
    | 'confirm_unpause'
    | 'force_pause'
    | 'force_unpause'
    | 'substitute'
    | 'restore'
    | 'abort';

const normalizeMapName = (value: string): string => {
    const normalized = String(value || '').trim().toLowerCase().replace(/[^a-z0-9_]/g, '_');
    if (!normalized) return '';
    return normalized.startsWith('de_') ? normalized : `de_${normalized}`;
};

export const matchDefinitionRevision = (session: GameSession): number =>
    session.matchOptions.abilityModeEnabled === true
        && session.abilitySyncState?.status === 'confirmed'
        && session.abilitySyncState.matchId === session.matchId
        ? session.abilitySyncState.revision
        : Math.max(1, Math.floor(Number(session.matchRuntimeRevision || 1)));

export const buildMatchRuntimeDefinition = (session: GameSession): Record<string, unknown> | null => {
    if ((session.selectedSide !== 'CT' && session.selectedSide !== 'T') || !session.selectedMap) return null;
    const players = getGamePlayers(session).filter(player => player.rosterTeam === 'A' || player.rosterTeam === 'B');
    if (players.length === 0 || players.some(player => !/^7656119[0-9]{10}$/.test(String(player.steamId || '')))) return null;
    if (!players.some(player => player.rosterTeam === 'A') || !players.some(player => player.rosterTeam === 'B')) return null;
    const modeId = session.matchOptions.gameModeId || 'competitive';
    // The hosted controller owns side changes, scoring and the warmup timer.
    const cvarOverrides = Object.fromEntries(Object.entries(
        normalizeGameModeOverrides(modeId, session.matchOptions.gameModeCvarOverrides)
    ).filter(([key]) => ['mp_freezetime', 'mp_roundtime_defuse', 'mp_round_restart_delay',
        'mp_startmoney', 'mp_buytime', 'mp_buy_anywhere'].includes(key)));
    return {
        action: 'load',
        matchRuntimeEnabled: true,
        matchId: session.matchId,
        revision: matchDefinitionRevision(session),
        mapName: normalizeMapName(session.selectedMap),
        modeId,
        ...(Object.keys(cvarOverrides).length ? { cvarOverrides } : {}),
        warmupSeconds: Math.floor(session.matchOptions.gameModeWarmupSeconds ?? DEFAULT_GAME_MODE_WARMUP_SECONDS),
        teamAName: String(session.matchOptions.teamAName || 'A队').trim().slice(0, 32) || 'A队',
        teamBName: String(session.matchOptions.teamBName || 'B队').trim().slice(0, 32) || 'B队',
        teamAInitialSide: session.selectedSide,
        seats: players.map(player => ({
            seatId: player.playerId,
            roster: player.rosterTeam,
            steamId: player.steamId,
            name: player.name,
            isCaptain: session.captains[player.rosterTeam!] === player.playerId,
        })),
    };
};

export const enqueueMatchRuntimeCommand = (
    session: GameSession,
    action: MatchRuntimeAction,
    payload: Record<string, unknown> = {},
    expectedStage?: MatchRuntimeStage,
): BridgeCommand | null => {
    if (!isBridgeMatchRuntimeEnabled(session) || session.bridgeProtocolCapabilities?.matchRuntime !== 1
        || isEarlyFormalServerPhase(session)) return null;
    if (action === 'load') {
        if (session.matchOptions.abilityModeEnabled === true && !isCurrentAbilitySyncConfirmed(session)) return null;
        const loadPayload = buildMatchRuntimeDefinition(session);
        return loadPayload ? enqueuePluginCommand(MATCH_RUNTIME_COMMAND_TYPE, loadPayload) : null;
    }
    const runtime = session.matchRuntime;
    if (!runtime || runtime.matchId !== session.matchId || runtime.runtimeEpoch <= 0) return null;
    // Web and desktop can confirm the same seat before the bridge's first poll.
    // Never suppress a retry after delivery, another action, or a change of match.
    const sameReady = (previous: Readonly<BridgeCommand>) =>
        previous.payload.action === action
        && previous.payload.matchId === runtime.matchId
        && previous.payload.revision === runtime.revision
        && previous.payload.runtimeEpoch === runtime.runtimeEpoch
        && previous.payload.expectedStage === expectedStage
        && previous.payload.steamId === payload.steamId
        && previous.payload.ready === payload.ready;
    return enqueuePluginCommand(MATCH_RUNTIME_COMMAND_TYPE, {
        action,
        matchId: runtime.matchId,
        revision: runtime.revision,
        runtimeEpoch: runtime.runtimeEpoch,
        ...(expectedStage ? { expectedStage } : {}),
        ...payload,
    }, action === 'set_ready_from_web' ? sameReady : undefined);
};
