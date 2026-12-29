import { v4 as uuidv4 } from 'uuid';

import { getAbilityCatalog } from './ability-catalog';
import { abilityRolePoolSyncIssue, lockedAbilityRoleIds } from './ability-role-pool';
import {
    ABILITY_SYNC_CATALOG_VERSION,
    ABILITY_SYNC_COMMAND_TYPE,
    AbilitySyncConfig,
    buildAbilitySyncConfig,
    computeAbilityContentDigest,
    createAbilitySyncState,
} from './ability-sync-service';
import { getGamePlayers, normalizeSteamId } from './player-utils';
import { cancelPluginCommands, enqueuePluginCommand } from './plugin-command-queue';
import { GamePhase, type GameSession } from './types';

const getCurrentAbilityConfig = (session: GameSession, revision: number, syncId: string): AbilitySyncConfig => {
    if (session.selectedSide !== 'CT' && session.selectedSide !== 'T') {
        throw new Error('还没有完成选边，不能同步异能职业配置。');
    }
    const players = getGamePlayers(session)
        .filter((player) => player.rosterTeam === 'A' || player.rosterTeam === 'B')
        .map((player) => ({
            playerId: player.playerId,
            steamId: normalizeSteamId(player.steamId),
            rosterTeam: player.rosterTeam!,
        }));
    const assignments = Array.isArray(session.abilityAssignments) ? session.abilityAssignments : [];
    if (assignments.length !== players.length || players.length === 0) {
        throw new Error('职业分配数量与当前比赛席位不一致，无法同步。');
    }
    const allowed = lockedAbilityRoleIds(session);
    if (allowed && assignments.some(assignment => !allowed.includes(assignment.abilityId)))
        throw new Error('阵容包含本场未放行的职业，需重新禁选。');
    return buildAbilitySyncConfig({
        matchId: session.matchId,
        revision,
        syncId,
        catalogVersion: ABILITY_SYNC_CATALOG_VERSION,
        abilityModeEnabled: session.matchOptions.abilityModeEnabled === true,
        bannedAbilityIds: session.abilityDraftState?.bannedAbilityIds || [],
        assignments,
        players,
        teamASide: session.selectedSide,
    });
};

const getNextConfigIdentity = (session: GameSession): { revision: number; syncId: string } => {
    const state = session.abilitySyncState;
    if (state?.matchId === session.matchId && state.revision > 0 && state.syncId) {
        // Retries share the content identity, never the delivery identity.
        return { revision: state.revision, syncId: uuidv4() };
    }
    return {
        revision: Math.max(1, Number(session.abilitySyncRevision || 0) + 1),
        syncId: uuidv4(),
    };
};

const loadedPregameRoster = (session: GameSession) => {
    const runtime = session.matchRuntime;
    return session.phase === GamePhase.PreGameSetup && runtime?.matchId === session.matchId
        && (runtime.stage === 'staging' || runtime.stage === 'warmup' || runtime.stage === 'readyCheck')
        ? runtime : undefined;
};

export const buildCurrentAbilitySyncConfig = (session: GameSession): AbilitySyncConfig => {
    const prior = session.abilitySyncState;
    const loaded = loadedPregameRoster(session);
    if (loaded) {
        // The controller owns the revision once loaded. Renew only the delivery
        // ID so a late ACK cannot unlock a different transaction.
        const locked = getCurrentAbilityConfig(session, loaded.revision, uuidv4());
        if (prior?.matchId !== session.matchId || prior.revision !== loaded.revision
            || prior.contentDigest !== locked.contentDigest)
            throw new Error('异能阵容与比赛服已载入的配置不一致，请终止本局后重新禁选。');
        return locked;
    }
    const identity = getNextConfigIdentity(session);
    const candidate = getCurrentAbilityConfig(session, identity.revision, identity.syncId);
    if (prior?.matchId === session.matchId && prior.contentDigest === candidate.contentDigest) return candidate;
    if (prior?.matchId === session.matchId && prior.revision === identity.revision) {
        return getCurrentAbilityConfig(session, identity.revision + 1, uuidv4());
    }
    return candidate;
};

export const enqueueCurrentAbilitySync = (session: GameSession) => {
    const config = buildCurrentAbilitySyncConfig(session);
    const hostIssue = abilityRolePoolSyncIssue(session);
    cancelPluginCommands(command => command.type === ABILITY_SYNC_COMMAND_TYPE
        && command.payload.matchId === session.matchId && command.status !== 'acked');
    if (session.bridgeProtocolCapabilities?.abilitySync !== 1 || hostIssue) {
        session.abilitySyncRevision = config.revision;
        session.abilitySyncState = createAbilitySyncState(config, '');
        session.abilitySyncState.errorMessage = hostIssue || '等待支持异能同步协议的桥接与异能插件。';
        return { config, queued: null };
    }
    const queued = enqueuePluginCommand(ABILITY_SYNC_COMMAND_TYPE, {
        ...config,
        label: '异能职业配置可靠同步',
    });
    session.abilitySyncRevision = config.revision;
    session.abilitySyncState = createAbilitySyncState(config, queued.id);
    return { config, queued };
};

export const invalidateAbilitySyncForRolePool = (session: GameSession, message: string): void => {
    const state = session.abilitySyncState;
    if (!state || state.status === 'disabled') return;
    session.abilitySyncState = {
        ...state,
        status: 'waiting_bridge',
        syncId: '',
        contentDigest: loadedPregameRoster(session) ? state.contentDigest : '',
        commandId: '',
        appliedSeatCount: undefined,
        errorCode: undefined,
        errorMessage: message,
    };
};

export const isSameAbilitySyncContent = (left: AbilitySyncConfig, right: AbilitySyncConfig): boolean => (
    left.matchId === right.matchId
    && left.revision === right.revision
    && left.catalogVersion === right.catalogVersion
    && left.abilityModeEnabled === right.abilityModeEnabled
    && left.contentDigest === right.contentDigest
    && computeAbilityContentDigest(left) === computeAbilityContentDigest(right)
);

export const getAbilityCatalogVersion = () => getAbilityCatalog()[0]?.catalogVersion || ABILITY_SYNC_CATALOG_VERSION;
