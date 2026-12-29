import { recordArrivals } from './identity/desktop-play';
import { applyRuntimeCombatStatistics, RUNTIME_COMBAT_EVENT_TYPES } from './match-runtime-statistics';
import {
    updateLivePlayersFromSnapshot, isFormalStatsStarted,
    applyKillEvent, applyDamageEvent, applyBlindEvent, applyWeaponFireEvent, applyJumpEvent, applyCrouchSampleEvent,
    getRoundStats, rawRoundKey, isAlreadyScoredRound, markScoredRound,
    applyRoundStatisticsStart, applyRoundStatisticsEnd,
} from './plugin-round-statistics';
import { cancelPluginCommands } from './plugin-command-queue';
import { enqueueCurrentAbilitySync, invalidateAbilitySyncForRolePool } from './ability-sync-orchestrator';
import { abilityRolePoolSyncIssue, lockedAbilityRoleIds, parseBridgeAbilityRoleIds } from './ability-role-pool';
import { matchesAbilityGameSeat, getAbilityGameMenuSnapshot, recordAbilityGamePresence, submitAbilityGameAction } from './ability-game-bp';
import { shouldFinishAbilityDraftBatchEarly } from './ability-socket-policy';
import { isBridgeMatchRuntimeEnabled } from './match-runtime-orchestrator';
import { advancePhase, finishAbilityBanIfReady, finishAbilityDraftBatch } from './game-flow-manager';
import { formalServerLifecycle } from './formal-server-lifecycle';
// plugin-api.ts
import express from 'express';
import { GamePhase, WsEvents, LiveGameData, type Player } from './types';
import { getSession } from './session-manager';
import type { GameModeId, GameModeLifecycle, GameModeRuntimeState } from './types';
import {
    getGamePlayers,
    normalizeTeam,
    findPlayerBySteamId,
} from './player-utils';
import {
    takeQueuedPluginCommands,
    ackPluginCommand,
    getPluginCommand,
} from './plugin-command-queue';
import {
    applyAbilitySyncFinalAck,
    markAbilitySyncBridgeReceived,
    markAbilitySyncPluginValidating,
} from './ability-sync-service';
import {
    normalizePluginRound,
    updateMatchFinishState,
    resolveRosterTeamByInitialSide,
    synchronizeGameModeRuntime,
} from './game-flow-manager';
import { hasPluginHeader } from './plugin-auth';
import { WEB_DUEL_DISABLED_MESSAGE } from './duel-config';
import { lobbyIdentityService, identityStore } from './identity/identity-runtime';
import { applyMembershipToPlayer } from './identity/session-integration';
import { GAME_MODE_MANIFESTS, normalizeGameModeOverrides } from './game-mode';
import { acceptEntertainment, projectEntertainment } from './entertainment-settings';
import { normalizeServerActivity, applyServerHeartbeatObservation } from './server-activity';
import { PluginHeartbeatOrder } from './plugin-heartbeat-order';
import { saveSessionSnapshotNow, scheduleSessionSnapshotSave } from './session-persistence';
import { profileHeartbeat } from './identity/game-profile-sync';
import { enqueueAbilityRuntimeStop } from './ability-runtime-orchestrator';
import {
    applyMatchCombatBatch, applyMatchRuntimeHeartbeat,
} from './match-runtime-projection';
import type { MatchRuntimeEvent, MatchRuntimeSnapshot } from './match-runtime-types';
import { isCurrentAbilitySyncConfirmed } from './ability-phase-one-policy';
import { buildMatchRuntimeDefinition } from './match-runtime-orchestrator';

function canUseGameAbilitySeat(seat: Player, steamId: string): boolean {
    if (!seat.identityId || !seat.membershipId || !lobbyIdentityService.getLoginAccount(seat.identityId)?.enabled)
        return false;
    return matchesAbilityGameSeat(getSession(), seat, steamId,
        lobbyIdentityService.getMembership(seat.membershipId), lobbyIdentityService.getIdentity(seat.identityId));
}


export interface PluginTelemetryEvent {
    type: string;
    payload: any;
}

export const HIGH_FREQUENCY_PLUGIN_EVENTS = new Set([
    'weapon_fire',
    'player_hurt',
    'player_jump',
    'player_crouch_sample',
]);

const isPluginLivePhase = (phase: GamePhase) =>
    [GamePhase.LiveGame, GamePhase.MidGameQA].includes(phase);

const isPluginStatsLocked = (session: any): boolean =>
    session.phase === GamePhase.PostGameAccusation ||
    session.phase === GamePhase.Scoreboard ||
    (!isBridgeMatchRuntimeEnabled(session) && (session.liveGameData?.matchFinished === true || session.liveGameData?.statsLocked === true));

const createEmptyLiveGameData = (): LiveGameData => ({
    scoreCT: 0, scoreT: 0, scoreA: 0, scoreB: 0,
    currentRound: 0, pluginConnected: false, winnerTeam: null, matchFinished: false,
    winTarget: 0, roundLimit: 0, halftimeEnabled: false, halftimeRound: 0,
    lastScoredRound: 0, rawPluginRound: 0, roundBaseOffset: undefined,
    formalRoundStartRaw: undefined, formalStatsStarted: false, statsLocked: false,
    killMatrix: {}, openingKillMatrix: {}, awpKillMatrix: {}, firstKillRounds: {},
});

import { records } from './records/store';
import { checkPacket } from './records/model';

const requirePluginAuth = (req: any, res: any, next: any) => {
    if (!hasPluginHeader(req)) return res.status(401).json({ success: false, error: '插件认证失败' });
    next();
};

export function registerPluginRoutes(app: express.Express, deps: {
    broadcastState: () => void;
    requestStateBroadcast: () => void;
    flushStateBroadcast: () => void;
    notifyMessage: (msg: string) => void;
}) {
    const { broadcastState, requestStateBroadcast, flushStateBroadcast, notifyMessage } = deps;
    const heartbeatOrder = new PluginHeartbeatOrder();
    void records()?.prepare().catch(() => console.warn('战绩索引初始化失败，请离线校验或修复索引。'));

    app.post('/api/plugin/records', requirePluginAuth, async (req,res) => {
        const store = records();
        if (!store) return res.sendStatus(503);
        if (!checkPacket(req.body)) return res.sendStatus(400);
        try {
            await store.ingest(req.body);
            return res.json({success:true,id:req.body.id});
        } catch (error) {
            return res.sendStatus(['collision','packet','checkpoint'].includes(error.message)?409:503);
        }
    });

    app.get('/api/plugin/state', requirePluginAuth, (req, res) => {
        const session = getSession();
        res.json({
            success: true,
            generatedAt: Date.now(),
            sessionId: session.sessionId,
            matchId: session.matchId,
            phase: session.phase,
            selectedMap: session.selectedMap,
            selectedSide: session.selectedSide,
            liveGameData: session.liveGameData,
            lobbySteamIds: lobbyIdentityService.listLobbySteamIds(session.sessionId),
            players: getGamePlayers(session).map(p => ({
                playerId: p.playerId,
                name: p.name,
                steamId: p.steamId,
                rosterTeam: p.rosterTeam,
                team: p.team,
                gameRole: p.gameRole,
                isReady: p.isReady,
                undercoverTaskAckStage: p.undercoverTaskAckStage,
            })),
        });
    });

    app.post('/api/plugin/heartbeat', requirePluginAuth, (req, res) => {
        const session = getSession();
        if (!formalServerLifecycle.acceptsHeartbeat(session, req.body?.formalHostMatchId, req.body?.mapName)) {
            return res.status(409).json({ success: false, ignored: true, error: '本场正由指定的正式服实例提供。' });
        }
        // Reject before touching the session or taking commands from the outbound queue.
        if (!heartbeatOrder.accept(req.body)) {
            return res.status(409).json({ success: false, ignored: true, error: '过期或无效的插件心跳' });
        }
        // A command ACK may have overtaken an older, otherwise ordered heartbeat.
        if (!acceptEntertainment(session, req.body?.entertainment, 'heartbeat')) {
            return res.status(409).json({ success: false, ignored: true, error: '玩法设置已过期或格式无效' });
        }
        const previousBridge = session.bridgeHeartbeatInstanceId;
        session.bridgeHeartbeatInstanceId = req.body?.heartbeatInstanceId;
        session.bridgeProtocolCapabilities = {
            matchRuntime: req.body?.matchRuntimeProtocolVersion === 1 ? 1 : 0,
            abilitySync: req.body?.abilitySyncProtocolVersion === 1 ? 1 : 0,
        };
        session.bridgeAbilityRoleIds = session.bridgeProtocolCapabilities.abilitySync === 1
            ? parseBridgeAbilityRoleIds(req.body?.abilityAvailableRoleIds) : undefined;
        const isAbilityPregame = session.phase === GamePhase.PreGameSetup && session.matchOptions.abilityModeEnabled === true;
        const rolePoolIssue = isAbilityPregame
            ? abilityRolePoolSyncIssue(session) : undefined;
        const bridgeChanged = previousBridge && previousBridge !== session.bridgeHeartbeatInstanceId;
        const roleSyncReset = rolePoolIssue || (isAbilityPregame && bridgeChanged && lockedAbilityRoleIds(session)
            ? '游戏服重新连接，正在重新确认职业配置。' : undefined);
        if (session.bridgeProtocolCapabilities.matchRuntime !== 1) cancelPluginCommands(command => command.type === 'MATCH_RUNTIME_COMMAND');
        if (session.bridgeProtocolCapabilities.abilitySync !== 1) {
            cancelPluginCommands(command => command.type === 'ABILITY_SYNC' || command.type === 'ABILITY_RUNTIME');
            if (session.matchOptions.abilityModeEnabled === true && session.abilitySyncState) {
                session.abilitySyncState.status = 'waiting_bridge';
                session.abilitySyncState.commandId = '';
                session.abilitySyncState.errorMessage = '等待支持异能同步协议的桥接与异能插件。';
            }
        }
        if (roleSyncReset && session.abilitySyncState) {
            cancelPluginCommands(command => command.payload?.matchId === session.matchId
                && ['ABILITY_SYNC', 'ABILITY_RUNTIME', 'MATCH_RUNTIME_COMMAND'].includes(command.type));
            if (session.abilitySyncState.commandId || session.abilitySyncState.errorMessage !== roleSyncReset)
                invalidateAbilitySyncForRolePool(session, roleSyncReset);
        }
        if (!rolePoolIssue && session.bridgeProtocolCapabilities.abilitySync === 1
            && session.abilitySyncState?.status === 'waiting_bridge' && !session.abilitySyncState.commandId) {
            try { enqueueCurrentAbilitySync(session); } catch { /* keep the explicit waiting state until roster is valid */ }
        }

        if (!session.liveGameData) session.liveGameData = createEmptyLiveGameData();
        if (Array.isArray(req.body?.availableGameModes)) {
            session.availableGameModes = req.body.availableGameModes.filter((id: unknown): id is GameModeId =>
                typeof id === 'string' && Object.prototype.hasOwnProperty.call(GAME_MODE_MANIFESTS, id));
        } else if (req.body && Object.prototype.hasOwnProperty.call(req.body, 'availableGameModes')) {
            session.availableGameModes = [];
        }
        const activity = normalizeServerActivity(req.body?.serverActivity, req.body?.mapName);
        const runtime = req.body?.gameMode;
        if (runtime && typeof runtime === 'object' &&
            typeof runtime.modeId === 'string' &&
            Object.prototype.hasOwnProperty.call(GAME_MODE_MANIFESTS, runtime.modeId) &&
            ['Lobby', 'Warmup', 'Live', 'Stopped', 'Error'].includes(runtime.lifecycle) &&
            Number.isFinite(Number(runtime.warmupSeconds)) &&
            Number.isFinite(Number(runtime.revision)) &&
            (activity?.phase !== 'waiting' || runtime.lifecycle === 'Lobby')) {
            const runtimeState: GameModeRuntimeState = {
                modeId: runtime.modeId as GameModeId,
                lifecycle: runtime.lifecycle as GameModeLifecycle,
                warmupSeconds: Math.max(1, Math.floor(Number(runtime.warmupSeconds))),
                revision: Math.max(0, Math.floor(Number(runtime.revision))),
                ...(runtime.cvarOverrides && typeof runtime.cvarOverrides === 'object'
                    ? { cvarOverrides: normalizeGameModeOverrides(runtime.modeId, runtime.cvarOverrides) } : {}),
                ...(typeof runtime.error === 'string' ? { error: runtime.error } : {}),
            };
            if (activity?.phase === 'waiting' && [GamePhase.Scoreboard, GamePhase.PostGameAccusation].includes(session.phase))
                session.gameModeRuntime = runtimeState;
            else synchronizeGameModeRuntime(runtimeState);
        } else if (activity?.phase === 'waiting') {
            synchronizeGameModeRuntime(undefined);
        }
        projectEntertainment(session, session.matchOptions);
        // A newly confirmed Live transition replaces liveGameData; apply heartbeat
        // metadata to the new object rather than the discarded pregame snapshot.
        applyServerHeartbeatObservation(session.liveGameData, activity, req.body?.mapName, Date.now());
        const projection = applyMatchRuntimeHeartbeat(session, {
            matchRuntimeEnabled: req.body?.matchRuntimeEnabled === true && req.body?.matchRuntimeProtocolVersion === 1,
            matchRuntime: req.body?.matchRuntime as MatchRuntimeSnapshot | undefined,
            matchRuntimeEvents: req.body?.matchRuntimeEvents as MatchRuntimeEvent[] | undefined,
            demoSegments: req.body?.demoSegments,
            restorePoints: req.body?.matchRestorePoints,
        });
        const combatThrough = projection.snapshotApplied ? applyMatchCombatBatch(session, req.body?.matchCombatBatch) : 0;
        if (projection.snapshotApplied || projection.eventsApplied > 0) scheduleSessionSnapshotSave();
        if (projection.snapshotApplied && session.formalServer && session.formalServer.matchId === req.body?.formalHostMatchId && session.matchRuntime?.stage === 'completed'
            && (session.matchRuntimeLastEventSequence ?? 0) >= session.matchRuntime.lastEventSequence
            && session.liveGameData?.formalTelemetryPending !== true && session.phase === GamePhase.LiveGame) {
            advancePhase(GamePhase.LiveGame, session.matchOptions.undercoverModeEnabled
                ? GamePhase.PostGameAccusation : GamePhase.Scoreboard);
        }
        formalServerLifecycle.observe(session, req.body?.formalHostMatchId, req.body?.mapName, () => {
            if (getSession() === session) broadcastState();
        });
        const gameBp = req.body?.gameAbilityBpVersion === 1;
        recordAbilityGamePresence(session, req.body?.formalHostMatchId, req.body?.heartbeatInstanceId,
            gameBp ? req.body?.bindingCheckSteamIds : undefined, canUseGameAbilitySeat);
        const gameAbilityMenu = gameBp ? getAbilityGameMenuSnapshot(
            session, req.body?.formalHostMatchId, req.body?.heartbeatInstanceId, canUseGameAbilitySeat) : undefined;
        broadcastState();
        res.json({
            success: true,
            matchId: session.matchId,
            phase: session.phase,
            bindingStatus: recordArrivals(identityStore, session, req.body?.formalHostMatchId,
                lobbyIdentityService.checkCsBindings(req.body?.bindingCheckSteamIds),
                projection.snapshotApplied && Array.isArray(req.body?.matchRuntime?.readySeats)),
            playerProfiles: req.body?.playerProfileProtocolVersion === 1
                ? profileHeartbeat(session, req.body?.bindingCheckSteamIds, lobbyIdentityService)
                : undefined,
            gameModeId: session.gameModeRuntime?.modeId ?? session.matchOptions.gameModeId,
            gameModeRevision: session.gameModeRuntime?.revision,
            scoreCT: session.liveGameData.scoreCT || 0,
            scoreT: session.liveGameData.scoreT || 0,
            currentRound: session.liveGameData.currentRound || 0,
            matchFinished: session.liveGameData.matchFinished === true,
            matchController: session.matchOptions.matchController || 'caoren',
            matchRuntimeEnabled: session.matchOptions.matchRuntimeEnabled === true,
            matchRuntime: session.matchRuntime,
            matchCombatThrough: combatThrough > 0 && saveSessionSnapshotNow() ? combatThrough : 0,
            matchRuntimeDefinition: session.matchRuntime ? buildMatchRuntimeDefinition(session) : undefined,
            matchRestorePoints: session.matchRestorePoints || [],
            abilityModeEnabled: session.matchOptions.abilityModeEnabled === true,
            abilitySyncConfirmed: isCurrentAbilitySyncConfirmed(session),
            gameAbilityMenu,
            commands: takeQueuedPluginCommands(),
        });
    });

    app.post('/api/plugin/ability-bp-action', requirePluginAuth, (req, res) => {
        const session = getSession();
        const result = submitAbilityGameAction(session, req.body, canUseGameAbilitySeat);
        if (!result.ok) return res.status(409).json(result);
        broadcastState();
        if (req.body.action === 'confirm') {
            if (session.phase === GamePhase.AbilityBan) finishAbilityBanIfReady();
            else if (session.abilityDraftState && shouldFinishAbilityDraftBatchEarly(session.abilityDraftState))
                finishAbilityDraftBatch('manual');
        }
        return res.json({ ok: true, message: req.body.action === 'confirm' ? '异能选择已锁定。' : '选择已更新。' });
    });

    app.post('/api/plugin/command-ack', requirePluginAuth, (req, res) => {
        const commandId = req.body?.commandId;
        const command = getPluginCommand(commandId);
        const ok = ackPluginCommand(commandId, req.body?.modeResult);
        if (!ok) return res.status(404).json({ success: false, error: '未找到要确认的插件命令' });
        const session = getSession();
        if (command?.type === 'ABILITY_SYNC') {
            const nextState = markAbilitySyncBridgeReceived(session.abilitySyncState, String(commandId || '').trim());
            if (nextState !== session.abilitySyncState) {
                session.abilitySyncState = nextState;
                scheduleSessionSnapshotSave();
                broadcastState();
            }
        }
        res.json({ success: true });
    });

    app.post('/api/plugin/ability-sync-ack', requirePluginAuth, (req, res) => {
        const body = req.body || {};
        const status = body.status === 'success' || body.status === 'failed' ? body.status : null;
        const ack = {
            status,
            syncId: String(body.syncId || '').trim(),
            matchId: String(body.matchId || '').trim(),
            revision: Number(body.revision),
            contentDigest: String(body.contentDigest || '').trim(),
            appliedSeatCount: Number(body.appliedSeatCount),
            ...(typeof body.errorCode === 'string' ? { errorCode: body.errorCode.slice(0, 80) } : {}),
            ...(typeof body.errorMessage === 'string' ? { errorMessage: body.errorMessage.slice(0, 240) } : {}),
        } as const;
        if (!ack.status || !ack.syncId || !ack.matchId || !Number.isSafeInteger(ack.revision)
            || !/^([a-f0-9]{64})$/.test(ack.contentDigest)
            || !Number.isSafeInteger(ack.appliedSeatCount) || ack.appliedSeatCount < 0) {
            return res.status(400).json({ success: false, error: '异能同步最终 ACK 格式无效' });
        }
        const session = getSession();
        if (session.phase !== GamePhase.PreGameSetup || session.matchOptions.abilityModeEnabled !== true) {
            return res.status(409).json({ success: false, error: '当前比赛已不再接收异能同步最终 ACK' });
        }
        const rolePoolIssue = abilityRolePoolSyncIssue(session);
        if (rolePoolIssue) return res.status(409).json({ success: false, error: rolePoolIssue });
        const result = applyAbilitySyncFinalAck(session.abilitySyncState, ack);
        if (!result.accepted || !result.state) {
            return res.status(409).json({ success: false, error: '异能同步最终 ACK 已过期或不属于当前比赛' });
        }
        session.abilitySyncState = result.state;
        scheduleSessionSnapshotSave();
        broadcastState();
        res.json({ success: true, status: result.state.status });
    });

    app.post('/api/plugin/ability-sync-progress', requirePluginAuth, (req, res) => {
        const body = req.body || {};
        const input = {
            syncId: String(body.syncId || '').trim(),
            matchId: String(body.matchId || '').trim(),
            revision: Number(body.revision),
            contentDigest: String(body.contentDigest || '').trim(),
        };
        if (!input.syncId || !input.matchId || !Number.isSafeInteger(input.revision)
            || !/^([a-f0-9]{64})$/.test(input.contentDigest)) {
            return res.status(400).json({ success: false, error: '异能同步进度格式无效' });
        }
        const session = getSession();
        if (session.phase !== GamePhase.PreGameSetup || session.matchOptions.abilityModeEnabled !== true) {
            return res.status(409).json({ success: false, error: '当前比赛已不再接收异能同步进度' });
        }
        const rolePoolIssue = abilityRolePoolSyncIssue(session);
        if (rolePoolIssue) return res.status(409).json({ success: false, error: rolePoolIssue });
        const nextState = markAbilitySyncPluginValidating(session.abilitySyncState, input);
        if (nextState === session.abilitySyncState) {
            return res.status(409).json({ success: false, error: '异能同步进度已过期或不属于当前比赛' });
        }
        session.abilitySyncState = nextState;
        scheduleSessionSnapshotSave();
        broadcastState();
        res.json({ success: true, status: nextState?.status });
    });

    app.post('/api/plugin/duel-map', requirePluginAuth, (_req, res) => {
        res.status(410).json({ success: false, error: WEB_DUEL_DISABLED_MESSAGE });
    });

    let nextSnapshot = 0;
    let lastAppliedSnapshot = 0;
    app.post('/api/plugin/snapshot', requirePluginAuth, async (req, res) => {
        const session = getSession();
        const { matchId, phase } = session;
        if (req.body?.matchId && req.body.matchId !== matchId)
            return res.status(409).json({ success: false, error: 'matchId 不匹配' });

        const sequence = ++nextSnapshot;
        const players = Array.isArray(req.body?.players) ? req.body.players : [];
        let confirmedMemberships: Awaited<ReturnType<typeof lobbyIdentityService.confirmLongTermPresence>>;
        try {
            confirmedMemberships = await lobbyIdentityService.confirmLongTermPresence(session.sessionId, players);
        } catch {
            return res.status(503).json({ success: false, error: '玩家到场信息未能保存，请稍后重试。' });
        }

        // A later snapshot without a membership write can finish before this one.
        if (getSession() !== session || session.matchId !== matchId)
            return res.json({ success: true, ignored: true, reason: '比赛已变更' });
        for (const membership of confirmedMemberships) {
            const sessionPlayer = Object.values(session.players).find(player => player.membershipId === membership.membershipId);
            if (sessionPlayer) applyMembershipToPlayer(sessionPlayer, membership);
        }
        if (session.phase !== phase || sequence < lastAppliedSnapshot) {
            if (confirmedMemberships.length) broadcastState();
            return res.json({ success: true, ignored: true, reason: '比赛阶段或快照已更新' });
        }
        lastAppliedSnapshot = sequence;
        const runtimeProjection = applyMatchRuntimeHeartbeat(session, {
            matchRuntimeEnabled: req.body?.matchRuntimeEnabled === true && req.body?.matchRuntimeProtocolVersion === 1,
            matchRuntime: req.body?.matchRuntime as MatchRuntimeSnapshot | undefined,
            matchRuntimeEvents: req.body?.matchRuntimeEvents as MatchRuntimeEvent[] | undefined,
            demoSegments: req.body?.demoSegments,
            restorePoints: req.body?.matchRestorePoints,
        });
        if (runtimeProjection.snapshotApplied || runtimeProjection.eventsApplied > 0) scheduleSessionSnapshotSave();
        if (!isPluginLivePhase(session.phase)) {
            if (confirmedMemberships.length > 0) broadcastState();
            return res.json({
                success: true,
                ignored: true,
                reason: `当前阶段 ${session.phase} 不接收实时战绩`,
            });
        }
        if (!session.liveGameData) session.liveGameData = createEmptyLiveGameData();
        if (isPluginStatsLocked(session)) return res.json({ success: true, ignored: true, reason: '赛后战绩已锁定' });
        if (typeof req.body?.currentRound === 'number' && !isFormalStatsStarted(session)) {
            session.liveGameData.currentRound = Math.max(session.liveGameData.currentRound || 0, normalizePluginRound(req.body.currentRound));
        }
        if (!isFormalStatsStarted(session) && typeof req.body?.scoreCT === 'number') session.liveGameData.scoreCT = Math.max(0, Math.floor(req.body.scoreCT));
        if (!isFormalStatsStarted(session) && typeof req.body?.scoreT === 'number') session.liveGameData.scoreT = Math.max(0, Math.floor(req.body.scoreT));
        if (req.body?.mapName) session.liveGameData.mapName = String(req.body.mapName);
        session.liveGameData.pluginConnected = true;
        session.liveGameData.lastPluginHeartbeatAt = Date.now();
        updateLivePlayersFromSnapshot(session, players, { updateStats: false });
        updateMatchFinishState();
        broadcastState();
        res.json({
            success: true,
            matchedPlayers: getGamePlayers(session).filter(p => p.steamId && p.stats).length,
        });
    });

    app.post('/api/plugin/event', requirePluginAuth, (req, res) => {
        const session = getSession();
        if (req.body?.matchId && req.body.matchId !== session.matchId)
            return res.status(409).json({ success: false, error: 'matchId 不匹配' });
        const type = String(req.body?.type || '');
        const payload = req.body?.payload || {};

        const projection = applyMatchRuntimeHeartbeat(session, {
            matchRuntimeEnabled: req.body?.matchRuntimeEnabled === true && req.body?.matchRuntimeProtocolVersion === 1,
            matchRuntime: req.body?.matchRuntime as MatchRuntimeSnapshot | undefined,
            matchRuntimeEvents: req.body?.matchRuntimeEvents as MatchRuntimeEvent[] | undefined,
            demoSegments: req.body?.demoSegments,
            restorePoints: req.body?.matchRestorePoints,
        });
        if (projection.snapshotApplied || projection.eventsApplied > 0) scheduleSessionSnapshotSave();

        if (!isPluginLivePhase(session.phase) && !(isBridgeMatchRuntimeEnabled(session) && session.phase === GamePhase.PreGameSetup && session.matchRuntime)) return res.json({ success: true, ignored: true, reason: `当前阶段 ${session.phase} 不接收实时事件` });
        if (!session.liveGameData) session.liveGameData = createEmptyLiveGameData();
        if (isPluginStatsLocked(session)) return res.json({ success: true, ignored: true, reason: '赛后战绩已锁定' });
        session.liveGameData.pluginConnected = true;
        session.liveGameData.lastPluginHeartbeatAt = Date.now();

        if (!isFormalStatsStarted(session) && !isBridgeMatchRuntimeEnabled(session)) {
            if (type === 'round_start' && Array.isArray(payload.players)) {
                updateLivePlayersFromSnapshot(session, payload.players, { updateStats: false });
            }
            if (HIGH_FREQUENCY_PLUGIN_EVENTS.has(type)) requestStateBroadcast();
            else flushStateBroadcast();
            return res.json({ success: true, ignored: true, reason: '正式统计尚未开始' });
        }

        if (!applyPluginEvent(session, type, payload, notifyMessage)) {
            return res.status(400).json({ success: false, error: `未知事件: ${type}` });
        }
        if (HIGH_FREQUENCY_PLUGIN_EVENTS.has(type)) requestStateBroadcast();
        else flushStateBroadcast();
        res.json({ success: true });
    });

    app.post('/api/plugin/events', requirePluginAuth, (req, res) => {
        const session = getSession();
        const events = Array.isArray(req.body?.events) ? req.body.events : [];
        if (events.length === 0 || events.length > 4096) {
            return res.status(400).json({ success: false, error: '批量事件数量必须在 1～4096 条之间' });
        }
        if (!isPluginLivePhase(session.phase) && !(isBridgeMatchRuntimeEnabled(session) && session.phase === GamePhase.PreGameSetup && session.matchRuntime)) {
            return res.json({ success: true, ignored: true, reason: `当前阶段 ${session.phase} 不接收实时事件` });
        }
        if (req.body?.matchId && req.body.matchId !== session.matchId) {
            return res.status(409).json({ success: false, error: 'matchId 不匹配' });
        }
        if (!session.liveGameData) session.liveGameData = createEmptyLiveGameData();
        if (isPluginStatsLocked(session)) return res.json({ success: true, ignored: true, reason: '赛后战绩已锁定' });
        session.liveGameData.pluginConnected = true;
        session.liveGameData.lastPluginHeartbeatAt = Date.now();
        if (!isFormalStatsStarted(session) && !isBridgeMatchRuntimeEnabled(session)) {
            requestStateBroadcast();
            return res.json({ success: true, ignored: true, reason: '正式统计尚未开始' });
        }
        try {
            const processed = applyPluginTelemetryBatch(session, events);
            requestStateBroadcast();
            return res.json({ success: true, processed });
        } catch (error) {
            const message = error instanceof Error ? error.message : '批量事件无效';
            return res.status(400).json({ success: false, error: message });
        }
    });
}

function applyPluginEvent(session: any, type: string, payload: any, notifyMessage: (msg: string) => void): boolean {
    if (session.gameModeRuntime?.modeId === 'infection') {
        return type === 'round_start' || type === 'round_end' || RUNTIME_COMBAT_EVENT_TYPES.has(type);
    }
    if (isBridgeMatchRuntimeEnabled(session)) {
        if (type === 'round_start' || type === 'round_end') return true;
        if (!RUNTIME_COMBAT_EVENT_TYPES.has(type)) return false;
        applyRuntimeCombatStatistics(session, type, payload);
        return true;
    }
    switch (type) {
        case 'round_start': applyRoundStartEvent(session, payload); return true;
        case 'player_death': applyKillEvent(session, payload); return true;
        case 'player_hurt': applyDamageEvent(session, payload); return true;
        case 'player_blind': applyBlindEvent(session, payload); return true;
        case 'weapon_fire': applyWeaponFireEvent(session, payload); return true;
        case 'player_jump': applyJumpEvent(session, payload); return true;
        case 'player_crouch_sample': applyCrouchSampleEvent(session, payload); return true;
        case 'round_end': applyRoundEndEvent(session, payload, notifyMessage); return true;
        default: return false;
    }
}

export function applyPluginTelemetryBatch(session: any, events: PluginTelemetryEvent[]): number {
    for (const event of events) {
        if (!event || !HIGH_FREQUENCY_PLUGIN_EVENTS.has(String(event.type || ''))) {
            throw new Error(`不允许批量处理的插件事件: ${String(event?.type || '')}`);
        }
    }
    for (const event of events) {
        applyPluginEvent(session, event.type, event.payload || {}, () => undefined);
    }
    return events.length;
}

function applyRoundStartEvent(session: any, payload: any) {
    const live = session.liveGameData;
    const round = Math.max(1, normalizePluginRound(Number(payload.round || live?.currentRound || 1)));
    live.currentRound = Math.max(Number(live.currentRound || 0), round);
    const roundStats = getRoundStats(live, round);
    if (roundStats.roundStartApplied) return;
    applyRoundStatisticsStart(session, payload, round);
}

function applyRoundEndEvent(session: any, payload: any, notify: (msg: string) => void) {
    const live = session.liveGameData;
    const formalRound = typeof payload.round === 'number' ? normalizePluginRound(payload.round) : live?.currentRound || 0;
    if (formalRound) live.currentRound = Math.max(Number(live.currentRound || 0), formalRound);
    const winnerSide = normalizeTeam(payload.winner);
    const rawKey = rawRoundKey(payload, formalRound);
    const alreadyProcessed = !!formalRound && isAlreadyScoredRound(live, rawKey);
    if (winnerSide && !alreadyProcessed) {
        if (formalRound) applyRoundStatisticsEnd(session, payload, formalRound, winnerSide, rawKey);
        if (winnerSide === 'CT') live.scoreCT += 1;
        else if (winnerSide === 'T') live.scoreT += 1;
        let winnerRoster = resolveRosterTeamByInitialSide(winnerSide, formalRound);
        if (!winnerRoster) {
            const players = payload.players || [];
            const votes: Record<string, number> = { A: 0, B: 0 };
            for (const raw of players) {
                const side = normalizeTeam(raw.team);
                if (side !== winnerSide) continue;
                const player = findPlayerBySteamId(session, raw.steamId);
                if (player?.rosterTeam) votes[player.rosterTeam] += 1;
            }
            if (votes.A === 0 && votes.B === 0) {
                for (const player of getGamePlayers(session)) {
                    if (player.team === winnerSide && player.rosterTeam) votes[player.rosterTeam] += 1;
                }
            }
            if (votes.A > votes.B) winnerRoster = 'A';
            else if (votes.B > votes.A) winnerRoster = 'B';
        }
        if (winnerRoster && !live.matchFinished) {
            if (winnerRoster === 'A') live.scoreA += 1;
            else live.scoreB += 1;
        }
        if (formalRound) markScoredRound(live, rawKey, formalRound);
    }
    const wasFinished = live.matchFinished === true;
    updateMatchFinishState();
    if (live.matchFinished) live.statsLocked = true;
    if (!wasFinished && live.matchFinished) enqueueAbilityRuntimeStop(session, 'match_finished');
    if (live.matchFinished && session.phase === GamePhase.LiveGame) {
        const result = live.winnerTeam ? `${live.winnerTeam}队获胜` : '双方平局';
        notify(`比赛结束：${result}，比分 ${live.scoreA}:${live.scoreB}`);
    }
}
