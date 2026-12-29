import fs from 'fs';
import path from 'path';
import { randomUUID } from 'crypto';
import { GamePhase, GameSession } from './types';
import { createInitialSession, getSession, setSession } from './session-manager';
import { readStoredTaskTemplate } from './task-system';
import { clearFlowUndoHistory } from './flow-undo-manager';
import { GAME_MODE_MANIFESTS, modeUsesUndercoverFlow, modeUsesUnbalancedRoster, normalizeGameModeId, normalizeGameModeOverrides } from './game-mode';

import { isFormalMatchId } from './formal-server-lifecycle';
import { supportsFormalMatchMode } from './match-runtime-types';
import { lockedAbilityRoleIds } from './ability-role-pool';
import { invalidateAbilitySyncForRolePool } from './ability-sync-orchestrator';

const SNAPSHOT_VERSION = 3;
const SNAPSHOT_DIR = path.resolve(__dirname, '..', 'runtime');
const SNAPSHOT_PATH = path.join(SNAPSHOT_DIR, 'live-session-snapshot.json');

let saveTimer: NodeJS.Timeout | null = null;
const retryDelays = [100, 300, 750];
const retryableErrors = new Set(['EBUSY', 'EPERM', 'EACCES', 'EMFILE', 'ENFILE', 'EIO', 'ENOSPC']);

function cancelScheduledSave() {
    if (saveTimer) clearTimeout(saveTimer);
    saveTimer = null;
}

const clonePlain = <T>(value: T): T => JSON.parse(JSON.stringify(value));

const sanitizePlayersForSnapshot = (players: GameSession['players']) => {
    const result: GameSession['players'] = {};
    for (const [playerId, player] of Object.entries(players || {})) {
        const {
            sessionCode,
            bindCode,
            ...safePlayer
        } = player;
        result[playerId] = safePlayer;
    }
    return result;
};

export interface SessionSnapshotPayloadV3 {
    version: 3;
    savedAt: number;
    session: Record<string, any>;
}

export const buildSessionSnapshotPayload = (
    session: GameSession,
    savedAt = Date.now(),
): SessionSnapshotPayloadV3 => ({
    version: SNAPSHOT_VERSION,
    savedAt,
    session: {
        sessionId: session.sessionId,
        phase: session.phase,
        matchId: session.matchId,
        players: sanitizePlayersForSnapshot(session.players),
        playerOrder: session.playerOrder,
        teams: session.teams,
        captains: session.captains,
        rollValues: session.rollValues,
        draftOrder: session.draftOrder,
        draftOriginalOrder: session.draftOriginalOrder,
        draftIndex: session.draftIndex,
        draftCaptainsActive: session.draftCaptainsActive,
        draftPickTimeoutAt: session.draftPickTimeoutAt,
        mapPool: session.mapPool,
        bannedMaps: session.bannedMaps,
        selectedMap: session.selectedMap,
        currentBanTeam: session.currentBanTeam,
        banSequence: session.banSequence,
        mapVote: session.mapVote,
        sidePickTeam: session.sidePickTeam,
        sideVote: session.sideVote,
        selectedSide: session.selectedSide,
        matchOptions: session.matchOptions,
        undercoverCount: session.undercoverCount,
        detectiveCount: session.detectiveCount,
        rolesReleased: session.rolesReleased,
        abilityBanState: session.abilityBanState,
        abilityDraftState: session.abilityDraftState,
        abilityAssignments: session.abilityAssignments,
        abilitySyncRevision: session.abilitySyncRevision,
        abilitySyncState: session.abilitySyncState,
        liveGameData: session.liveGameData && { ...session.liveGameData, serverActivity: undefined },
        formalServer: session.formalServer,
        matchRuntime: session.matchRuntime,
        matchRuntimeRevision: session.matchRuntimeRevision,
        matchRuntimeEventEpoch: session.matchRuntimeEventEpoch,
        matchRuntimeLastEventSequence: session.matchRuntimeLastEventSequence,
        matchRuntimeStatsCheckpoints: session.matchRuntimeStatsCheckpoints,
        matchRuntimeStatsJournal: session.matchRuntimeStatsJournal,
        matchRestorePoints: session.matchRestorePoints,
        accusations: session.accusations,
        taskTemplate: session.taskTemplate,
        questionsUsed: session.questionsUsed,
        currentQuestion: session.currentQuestion,
        questionAnswer: session.questionAnswer,
        secondQuestionAnswered: session.secondQuestionAnswered,
        adminLock: session.adminLock,
        createdAt: session.createdAt,
        autoClearMinutes: session.autoClearMinutes,
        lastActivityAt: session.lastActivityAt,
    },
});

export const serializeSessionSnapshot = buildSessionSnapshotPayload;

const normalizeRestoredSession = (raw: any, version: 1 | 2 | 3): GameSession => {
    const base = createInitialSession();
    const allowedRaw = buildSessionSnapshotPayload(raw as GameSession).session;
    const restored = {
        ...base,
        ...clonePlain(allowedRaw),
        rollTimeout: undefined,
    } as GameSession;

    restored.players = restored.players || {};
    restored.playerOrder = Array.isArray(raw.playerOrder) ? restored.playerOrder : Object.keys(restored.players);
    for (const [id, seat] of Object.entries(restored.players)) {
        if (seat.role === 'Admin' && !seat.identityId) delete restored.players[id];
    }
    restored.playerOrder = restored.playerOrder.filter(id => restored.players[id]);
    restored.teams = restored.teams || base.teams;
    restored.captains = restored.captains || base.captains;
    restored.rollValues = restored.rollValues || base.rollValues;
    restored.draftOrder = Array.isArray(restored.draftOrder) ? restored.draftOrder : base.draftOrder;
    restored.draftOriginalOrder = Array.isArray(restored.draftOriginalOrder) ? restored.draftOriginalOrder : base.draftOriginalOrder;
    restored.draftIndex = Number.isFinite(restored.draftIndex) ? restored.draftIndex : base.draftIndex;
    restored.mapPool = Array.isArray(restored.mapPool) ? restored.mapPool : base.mapPool;
    restored.bannedMaps = Array.isArray(restored.bannedMaps) ? restored.bannedMaps : base.bannedMaps;
    restored.banSequence = Array.isArray(restored.banSequence) ? restored.banSequence : base.banSequence;
    restored.matchOptions = {
        ...base.matchOptions,
        ...(restored.matchOptions || {}),
    };
    // Older snapshots may contain fields removed from the current session model. Restoring
    // through the current snapshot whitelist keeps those fields out of memory and broadcasts.
    const gameModeId = normalizeGameModeId(restored.matchOptions.gameModeId, restored.matchOptions);
    const gameModeManifest = GAME_MODE_MANIFESTS[gameModeId];
    restored.matchOptions.gameModeId = gameModeId;
    restored.matchOptions.gameModeWarmupSeconds = Math.max(1, Math.min(300, Math.floor(Number(restored.matchOptions.gameModeWarmupSeconds || gameModeManifest.defaultWarmupSeconds))));
    restored.matchOptions.gameModeCvarOverrides = normalizeGameModeOverrides(gameModeId, restored.matchOptions.gameModeCvarOverrides);
    delete restored.matchOptions.entertainmentVersion;
    delete restored.matchOptions.entertainmentRecovery;
    if (gameModeId === 'random' || gameModeId === 'chaos') restored.matchOptions.gameModeCvarOverrides = {};
    restored.matchOptions.matchMode = restored.matchOptions.matchMode === 'duel' ? 'duel' : 'competitive';
    restored.bridgeProtocolCapabilities = { matchRuntime: 0, abilitySync: 0 };
    restored.bridgeAbilityRoleIds = undefined;
    restored.bridgeHeartbeatInstanceId = undefined;
    if (restored.phase === GamePhase.PreGameSetup && restored.matchOptions.abilityModeEnabled === true && lockedAbilityRoleIds(restored))
        invalidateAbilitySyncForRolePool(restored, '网页服务已恢复，等待本场游戏服重新确认职业配置。');
    const host = restored.formalServer;
    const pendingEarlyCancellation = host?.stage === 'cancelling' && host.openedDuringAbilityDraft === true;
    if (!isFormalMatchId(host?.matchId) || (!pendingEarlyCancellation && host?.matchId !== restored.matchId))
        restored.formalServer = undefined;
    const canRestoreFormalMatch = restored.matchOptions.matchRuntimeEnabled === true
        && supportsFormalMatchMode(gameModeId)
        && version === 3
        && restored.matchOptions.matchMode !== 'duel'
        && restored.matchOptions.matchController === 'caoren';
    const validCaorenRuntime = canRestoreFormalMatch
        && restored.matchRuntime?.matchId === restored.matchId
        && Number.isSafeInteger(restored.matchRuntime?.revision)
        && Number.isSafeInteger(restored.matchRuntime?.runtimeEpoch)
        && Number(restored.matchRuntime?.runtimeEpoch) > 0;
    const awaitingLaunch = [GamePhase.Lobby, GamePhase.CaptainSelection, GamePhase.Roll, GamePhase.PlayerDraft, GamePhase.MapBan,
            GamePhase.SidePick, GamePhase.AbilityBan, GamePhase.AbilityDraft, GamePhase.PreGameSetup].includes(restored.phase);
    restored.matchOptions.matchController = 'caoren';
    if (restored.liveGameData?.matchController) restored.liveGameData.matchController = 'caoren';
    restored.matchOptions.caorenModifiersEnabled = false;
    if (restored.phase === GamePhase.Lobby && gameModeId !== 'ability') {
        restored.matchOptions.abilityModeEnabled = false;
    }
    restored.matchOptions.matchRuntimeEnabled = validCaorenRuntime ||
        (awaitingLaunch && restored.matchOptions.matchMode !== 'duel' && supportsFormalMatchMode(gameModeId));
    if (!validCaorenRuntime) {
        restored.matchRuntime = undefined;
        restored.matchRuntimeEventEpoch = undefined;
        restored.matchRuntimeLastEventSequence = undefined;
        restored.matchRuntimeStatsCheckpoints = undefined;
        restored.matchRuntimeStatsJournal = undefined;
        restored.matchRestorePoints = undefined;
    }
    restored.matchRuntimeRevision = Number.isSafeInteger(restored.matchRuntimeRevision)
        ? Math.max(1, Math.floor(restored.matchRuntimeRevision!))
        : 1;
    restored.sidePickTeam = version >= 2 && (restored.sidePickTeam === 'A' || restored.sidePickTeam === 'B')
        ? restored.sidePickTeam
        : null;
    if (version === 1) {
        if (restored.phase === GamePhase.AbilityBan || restored.phase === GamePhase.AbilityDraft) {
            restored.phase = GamePhase.PreGameSetup;
        }
        restored.matchOptions.abilityModeEnabled = false;
        restored.matchOptions.abilityBanCountPerTeam = base.matchOptions.abilityBanCountPerTeam;
        restored.matchOptions.abilityBanSeconds = base.matchOptions.abilityBanSeconds;
        restored.matchOptions.abilityDraftBatchSeconds = base.matchOptions.abilityDraftBatchSeconds;
        restored.abilityBanState = undefined;
        restored.abilityDraftState = undefined;
        restored.abilityAssignments = undefined;
    }
    restored.matchOptions.undercoverModeEnabled = restored.matchOptions.matchMode === 'duel' ? false : modeUsesUndercoverFlow(gameModeId);
    restored.matchOptions.unbalancedModeEnabled = modeUsesUnbalancedRoster(gameModeId);
    restored.accusations = restored.accusations || {};
    restored.adminLock = restored.adminLock || { holderId: null, acquiredAt: null };
    restored.timerEndAt = null;
    restored.timerPhase = null;
    if (version >= 2
        && restored.phase === GamePhase.AbilityBan
        && !restored.abilityBanState?.resolvedAbilityIds
        && typeof restored.abilityBanState?.timeoutAt === 'number'
        && Number.isFinite(restored.abilityBanState.timeoutAt)) {
        restored.timerEndAt = restored.abilityBanState.timeoutAt;
        restored.timerPhase = GamePhase.AbilityBan;
    } else if (version >= 2
        && restored.phase === GamePhase.AbilityDraft
        && restored.abilityDraftState
        && !restored.abilityDraftState.failure
        && restored.abilityDraftState.currentBatchIndex < restored.abilityDraftState.batches.length
        && typeof restored.abilityDraftState.timeoutAt === 'number'
        && Number.isFinite(restored.abilityDraftState.timeoutAt)) {
        restored.timerEndAt = restored.abilityDraftState.timeoutAt;
        restored.timerPhase = GamePhase.AbilityDraft;
    }
    restored.rollTimeout = undefined;
    // Presence belongs to the current process. Readiness and scores belong to the room.
    if (restored.liveGameData) {
        restored.liveGameData.pluginConnected = false;
        delete restored.liveGameData.lastPluginHeartbeatAt;
    }
    for (const player of Object.values(restored.players)) {
        player.isOnline = false;
        if (player.gameRole !== 'Undercover') player.undercoverTaskAckStage = undefined;
        else if (player.undercoverTaskAckStage !== 'received' && player.undercoverTaskAckStage !== 'read') player.undercoverTaskAckStage = 'none';
    }
    return restored;
};

const validBpState = (room: Partial<GameSession>): boolean => {
    const ban = room.abilityBanState;
    const draft = room.abilityDraftState;
    if (room.phase === GamePhase.AbilityBan && !ban) return false;
    if (room.phase === GamePhase.AbilityDraft && !draft) return false;
    const strings = (list: unknown) => Array.isArray(list) && list.every(item => typeof item === 'string');
    const record = (value: unknown) => !!value && typeof value === 'object' && !Array.isArray(value);
    if (ban && (!Number.isFinite(ban.timeoutAt) || !strings(ban.orderedPlayers?.A) || !strings(ban.orderedPlayers?.B)
        || !record(ban.selections) || !Object.values(ban.selections).every(strings)
        || !strings(ban.confirmedPlayerIds) || (ban.resolvedAbilityIds !== undefined && !strings(ban.resolvedAbilityIds)))) return false;
    if (!draft) return true;
    return Number.isFinite(draft.timeoutAt) && Array.isArray(draft.batches)
        && draft.batches.every(batch => (batch?.team === 'A' || batch?.team === 'B') && strings(batch.playerIds))
        && Number.isInteger(draft.currentBatchIndex) && draft.currentBatchIndex >= 0 && draft.currentBatchIndex <= draft.batches.length
        && strings(draft.bannedAbilityIds) && strings(draft.confirmedPlayerIds) && record(draft.choices)
        && Array.isArray(draft.assignments) && draft.assignments.every(seat => seat && typeof seat.playerId === 'string');
};

export const deserializeSessionSnapshot = (snapshot: unknown): GameSession | null => {
    if (!snapshot || typeof snapshot !== 'object') return null;
    const parsed = snapshot as { version?: unknown; session?: unknown };
    if ((parsed.version !== 1 && parsed.version !== 2 && parsed.version !== 3)
        || !parsed.session
        || typeof parsed.session !== 'object'
        || Array.isArray(parsed.session)) {
        return null;
    }
    const room = parsed.session as Partial<GameSession>;
    if (room.phase === undefined || !Object.values(GamePhase).includes(room.phase)
        || !room.players || typeof room.players !== 'object' || Array.isArray(room.players)
        || Object.values(room.players).some(seat => !seat || typeof seat !== 'object' || Array.isArray(seat))
        || (room.teams != null && (!Array.isArray(room.teams.A?.players) || !Array.isArray(room.teams.B?.players)))) {
        return null;
    }
    try {
        if (parsed.version >= 2 && !validBpState(room)) return null;
        const restored = normalizeRestoredSession(room, parsed.version);
        restored.taskTemplate = readStoredTaskTemplate(restored.taskTemplate);
        return restored.taskTemplate ? restored : null;
    } catch {
        return null;
    }
};

export const restoreSessionSnapshotData = (parsed: unknown): boolean => {
    const restored = deserializeSessionSnapshot(parsed);
    if (!restored) return false;
    cancelScheduledSave();
    setSession(restored);
    clearFlowUndoHistory();
    return true;
};

export interface SnapshotFileSystem {
    mkdirSync: (directoryPath: string, options: { recursive: true }) => unknown;
    writeFileSync: (filePath: string, data: string, encoding: 'utf8') => unknown;
    renameSync: (oldPath: string, newPath: string) => unknown;
    unlinkSync: (filePath: string) => unknown;
}

const assertValidBpTimeouts = (payload: unknown) => {
    if (!payload || typeof payload !== 'object') return;
    const snapshot = payload as { version?: unknown; session?: unknown };
    if (snapshot.version !== SNAPSHOT_VERSION || !snapshot.session || typeof snapshot.session !== 'object') return;
    const session = snapshot.session as Record<string, unknown>;
    for (const stateKey of ['abilityBanState', 'abilityDraftState'] as const) {
        const state = session[stateKey];
        if (state === undefined) continue;
        const timeoutAt = state && typeof state === 'object'
            ? (state as { timeoutAt?: unknown }).timeoutAt
            : undefined;
        if (typeof timeoutAt !== 'number' || !Number.isFinite(timeoutAt)) {
            throw new TypeError(`${stateKey}.timeoutAt must be a finite number.`);
        }
    }
};

export const writeSnapshotAtomically = (
    snapshotPath: string,
    payload: unknown,
    fileSystem: SnapshotFileSystem = fs,
) => {
    assertValidBpTimeouts(payload);
    const snapshotDir = path.dirname(snapshotPath);
    const tempPath = path.join(
        snapshotDir,
        `.${path.basename(snapshotPath)}.${process.pid}.${Date.now()}.${randomUUID()}.tmp`,
    );
    let tempMayExist = false;
    try {
        fileSystem.mkdirSync(snapshotDir, { recursive: true });
        const serialized = JSON.stringify(payload, null, 2);
        if (serialized === undefined) throw new TypeError('Snapshot payload cannot be serialized.');
        tempMayExist = true;
        fileSystem.writeFileSync(tempPath, serialized, 'utf8');
        fileSystem.renameSync(tempPath, snapshotPath);
        tempMayExist = false;
    } catch (err) {
        if (tempMayExist) {
            try {
                fileSystem.unlinkSync(tempPath);
            } catch {
                // Best-effort cleanup only; preserve the original write error.
            }
        }
        throw err;
    }
};

// A boot into an empty lobby must not overwrite the only copy of an unreadable or newer snapshot.
let snapshotWriteBlocked = false;

export const restoreSessionSnapshot = (): boolean => {
    snapshotWriteBlocked = false;
    let raw: string;
    try {
        raw = fs.readFileSync(SNAPSHOT_PATH, 'utf8');
    } catch (err) {
        if ((err as NodeJS.ErrnoException).code === 'ENOENT') return false;
        snapshotWriteBlocked = true;
        console.warn('[SessionPersistence] cannot read snapshot; writes suspended to preserve the original:', err);
        return false;
    }
    try {
        if (restoreSessionSnapshotData(JSON.parse(raw))) return true;
    } catch (err) {
        if (!(err instanceof SyntaxError)) throw err;
    }
    const backup = SNAPSHOT_PATH + '.unrestored-' + randomUUID();
    try {
        fs.copyFileSync(SNAPSHOT_PATH, backup, fs.constants.COPYFILE_EXCL);
        console.warn('[SessionPersistence] invalid or unsupported snapshot preserved at', backup);
    } catch (err) {
        snapshotWriteBlocked = true;
        console.warn('[SessionPersistence] backup failed; snapshot saves suspended until restore succeeds:', err);
    }
    return false;
};

function saveSnapshot(attempt: number): boolean {
    cancelScheduledSave();
    if (snapshotWriteBlocked) return false;
    try {
        const payload = serializeSessionSnapshot(getSession());
        writeSnapshotAtomically(SNAPSHOT_PATH, payload);
        return true;
    } catch (err) {
        if (attempt < retryDelays.length && retryableErrors.has((err as NodeJS.ErrnoException)?.code)) {
            saveTimer = setTimeout(() => saveSnapshot(attempt + 1), retryDelays[attempt]);
        } else {
            console.warn('[SessionPersistence] failed to save snapshot:', err);
        }
        return false;
    }
}

export const saveSessionSnapshotNow = () => saveSnapshot(0);

export const scheduleSessionSnapshotSave = () => {
    // Coalesce into the first deadline, so a steady stream of updates cannot postpone it forever.
    if (!saveTimer && !snapshotWriteBlocked) saveTimer = setTimeout(saveSessionSnapshotNow, 500);
};
