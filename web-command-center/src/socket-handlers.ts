import { canConfirmSeat } from './identity/desktop-play';
// socket-handlers.ts
import { Server as SocketIOServer } from 'socket.io';
import { syncRoomPresence } from './desktop-formal-room';
import { v4 as uuidv4 } from 'uuid';
import { RuleResult, CellStatus, GamePhase, GameSession, LiveGameData, Player, RosterTeam, TaskCell, WsEvents } from './types';
import { getSession, resetSessionWithAdmins, terminateAndClear } from './session-manager';
import { removeMatchSeat } from './identity/session-integration';
import {
    findPlayerById,
    getGamePlayers,
    playerTurnKey,
    sanitizeGameStateForViewer,
} from './player-utils';
import { calculateScores } from './scoring';
import {
    advancePhase,
    applyDraftPick,
    getAvailableDraftPlayers,
    finishDraftPick,
    getAvailableMaps,
    isDraftComplete,
    assignPlayerToRoster,
    removePlayerFromRosterTeams,
    randomRemainingRoles,
    resetFormalMatchCounters,
    syncCurrentRoundFromScores,
    updateMatchFinishState,
    prepareReleasedRoleState,
    startMapVote,
    finishSideVote,
    startCaptainDraft,
    startDraftPickTimer,
    syncPendingDraftOrderWithRoster,
    setRosterLiveSides,
    resumeRestoredPregameFlow,
    getLobbyAbilityBanSafeLimit,
    finishAbilityBanIfReady,
    finishAbilityDraftBatch,
} from './game-flow-manager';
import { clearDraftPickTimer, clearMapVoteTimer, clearAllFlowTimers } from './game-timers';
import { desktopVersion } from './web-player-access';
import { supportsFormalMatchMode } from './match-runtime-types';
import { desktopRoomAdmins } from './desktop-formal-room';
import { cancelPluginCommands, enqueuePluginCommand } from './plugin-command-queue';
import { enqueueCurrentAbilitySync } from './ability-sync-orchestrator';
import { canConfirmUndercoverReady, enqueueMatchRuntimeCommand } from './match-runtime-orchestrator';
import { formalServerLifecycle, isEarlyFormalServerPhase } from './formal-server-lifecycle';
import { assignTaskGridToPlayer, isTaskTemplate } from './task-system';
import { loadTaskPresets, createTaskPreset, renameTaskPreset, deleteTaskPreset } from './task-preset-store';
import { isDuelSelection, WEB_DUEL_DISABLED_MESSAGE } from './duel-config';
import {
    lobbyIdentityService,
    playerCenterMatchSocketTickets,
} from './identity/identity-runtime';
import { registerWeaponPaintsSocketHandlers } from './weaponpaints/socket-api';
import {
    clearFlowUndoHistory,
    discardFlowUndoCheckpoint,
    getFlowUndoStatus,
    pushFlowUndoCheckpoint,
    undoLatestFlowAction,
} from './flow-undo-manager';
import { applyAbilityBpAction } from './ability-bp-action';
import {
    AbilitySocketAction,
    shouldFinishAbilityDraftBatchEarly,
} from './ability-socket-policy';
import {
    ABILITY_PHASE_ONE_START_BLOCK_MESSAGE,
    ABILITY_ROSTER_LOCK_MESSAGE,
    isAbilityPhaseOneFormalStartBlocked,
    isProtectedAbilityRosterPlayer,
} from './ability-phase-one-policy';
import {
    applyMatchRuntimeAdminAction,
    matchRuntimeConfirmationStore,
} from './match-runtime-admin-operations';

const createEmptyLiveGameData = (): LiveGameData => ({
    scoreCT: 0,
    scoreT: 0,
    scoreA: 0,
    scoreB: 0,
    currentRound: 0,
    pluginConnected: false,
    winnerTeam: null,
    matchFinished: false,
    winTarget: 13,
    lastScoredRound: 0,
    rawPluginRound: 0,
    roundBaseOffset: undefined,
    killMatrix: {},
    openingKillMatrix: {},
    awpKillMatrix: {},
    firstKillRounds: {},
});

const isUndercoverModeEnabled = () => getSession().matchOptions?.undercoverModeEnabled !== false;
const isDuelMode = () => getSession().matchOptions?.matchMode === 'duel';
const getReadinessBlockers = () => {
    const session = getSession();
    const players = getGamePlayers(session);
    return players.filter(p => !p.isReady || (p.gameRole === 'Undercover' && p.undercoverTaskAckStage !== 'read'));
};

const invalidateReleasedRolesForEditing = (session: GameSession) => {
    if (!session.rolesReleased) return false;
    session.rolesReleased = false;
    for (const player of getGamePlayers(session)) {
        player.isReady = false;
        player.undercoverTaskAckStage = player.gameRole === 'Undercover' ? 'none' : undefined;
        delete player.taskGrid;
        player.taskActionLog = [];
    }
    return true;
};

const roleCountMismatch = (session: GameSession): string | null => {
    const unrostered = getGamePlayers(session).filter(player => player.rosterTeam !== 'A' && player.rosterTeam !== 'B');
    if (unrostered.length > 0) return `还有 ${unrostered.length} 名玩家未分入 A/B 队，不能发放身份。`;
    for (const team of ['A', 'B'] as const) {
        const players = getGamePlayers(session).filter(player => player.rosterTeam === team);
        const undercovers = players.filter(player => player.gameRole === 'Undercover').length;
        const detectives = players.filter(player => player.gameRole === 'Detective').length;
        if (undercovers !== session.undercoverCount || detectives !== session.detectiveCount) {
            return `${team}队身份数量不符合目标：需要 ${session.undercoverCount} 名卧底、${session.detectiveCount} 名侦探；当前为 ${undercovers} 名卧底、${detectives} 名侦探。`;
        }
    }
    return null;
};

const taskActionLabels: Record<string, string> = {
    MARK_COMPLETE: '标记完成',
    UNDO_COMPLETE: '撤销完成',
    ABANDON: '放弃任务',
    REQUEST_HINT: '查看提示',
    REPLACE: '替换任务',
    N_ADD: 'N + 1',
    N_SUB: 'N - 1',
    N_SET: '精准设置 N',
};

const snapshotTaskCellForLog = (cell: TaskCell) => ({
    status: cell.status,
    nValue: Number(cell.nValue || 0),
    completedRound: cell.completedRound,
    isHintUsed: !!cell.isHintUsed,
    isReplaced: !!cell.isReplaced,
    description: cell.description,
});

const didTaskCellChange = (before: ReturnType<typeof snapshotTaskCellForLog>, after: ReturnType<typeof snapshotTaskCellForLog>): boolean =>
    before.status !== after.status ||
    before.nValue !== after.nValue ||
    before.completedRound !== after.completedRound ||
    before.isHintUsed !== after.isHintUsed ||
    before.isReplaced !== after.isReplaced ||
    before.description !== after.description;

const appendTaskActionLog = (player: Player, cell: TaskCell, cellId: string, action: string, before: ReturnType<typeof snapshotTaskCellForLog>, round: number) => {
    const after = snapshotTaskCellForLog(cell);
    if (!didTaskCellChange(before, after)) return;
    if (!player.taskActionLog) player.taskActionLog = [];
    player.taskActionLog.push({
        id: uuidv4(),
        timestamp: Date.now(),
        round,
        playerId: player.playerId,
        playerName: player.name,
        cellId,
        taskDescription: after.description || before.description || '',
        action: taskActionLabels[action] || action,
        beforeStatus: before.status as CellStatus,
        afterStatus: after.status as CellStatus,
        beforeNValue: before.nValue,
        afterNValue: after.nValue,
        beforeCompletedRound: before.completedRound,
        afterCompletedRound: after.completedRound,
        beforeHintUsed: before.isHintUsed,
        afterHintUsed: after.isHintUsed,
        beforeReplaced: before.isReplaced,
        afterReplaced: after.isReplaced,
    });
};

function replaceTaskTemplate(session: GameSession, template: GameSession['taskTemplate']) {
    session.taskTemplate = template;
    for (const player of getGamePlayers(session)) {
        if (player.gameRole !== 'Undercover') continue;
        assignTaskGridToPlayer(player, template);
        player.isReady = false;
        player.undercoverTaskAckStage = 'none';
        player.taskActionLog = [];
        player.abandonCount = 0;
        player.replaceCount = 0;
        player.hintUsedCount = 0;
    }
}

// Stop retrying an abandoned configuration without swallowing a pending shutdown or another match's work.
function cancelMatchProgress(matchId: string) {
    cancelPluginCommands(command => command.payload.matchId === matchId && command.status !== 'acked' && (
        command.type === 'ABILITY_SYNC'
        || (command.type === 'ABILITY_RUNTIME' && command.payload.action !== 'stop')
        || (command.type === 'MATCH_RUNTIME_COMMAND' && command.payload.action !== 'abort')
    ));
}

export function registerSocketHandlers(io: SocketIOServer, deps: {
    modeBusy?: () => boolean;
    hasMatchSocket?: (playerId: string) => boolean;
    broadcastState: () => void;
    notifyMessage: (msg: string) => void;
    persistSessionNow?: () => void;
    blockMembership?: (membershipId: string) => Promise<unknown>;
}) {
    const { broadcastState, notifyMessage, persistSessionNow } = deps;
    const blockMembership = deps.blockMembership
        ?? ((membershipId: string) => lobbyIdentityService.blockMembership(membershipId));

    const sendPrivateData = (socketId: string, playerId: string) => {
        const session = getSession();
        const player = findPlayerById(session, playerId);
        if (!player) return;
        const socket = io.sockets.sockets.get(socketId);
        if (!socket) return;
        const reveal = player.role === 'Admin' || !!session.rolesReleased;
        socket.emit(WsEvents.PRIVATE_DATA, {
            bindCode: player.bindCode,
            taskGrid: reveal ? player.taskGrid : undefined,
            gameRole: reveal ? player.gameRole : undefined,
            undercoverTaskAckStage: player.undercoverTaskAckStage,
        });
    };

    const establishSocketIdentity = (socket: any, player: Player, message: string) => {
        socket.data.playerId = player.playerId;
        socket.data.desktopHost = player.role === 'Admin';
        socket.join(player.playerId);
        socket.emit(WsEvents.LOGIN_RESPONSE, {
            success: true,
            playerId: player.playerId,
            player,
            role: player.role,
            name: player.name,
            bindCode: player.bindCode,
            identityLevel: player.identityLevel,
            confirmationState: player.confirmationState,
            confirmationReason: player.confirmationReason,
            message,
        });
        sendPrivateData(socket.id, player.playerId);
        broadcastState();
    };

    const clearMatchSocketPermissions = (oldSession: ReturnType<typeof getSession>, reason: string, preserveAdmins = false) => {
        for (const connectedSocket of io.sockets.sockets.values()) {
            const playerId = String(connectedSocket.data?.playerId || '');
            const player = playerId ? oldSession.players[playerId] : undefined;
            if (!player || (preserveAdmins && player.role === 'Admin')) continue;
            connectedSocket.leave(playerId);
            connectedSocket.data.playerId = null;
            connectedSocket.emit(WsEvents.LOGIN_RESPONSE, { success: false, resetClient: true, message: reason });
            if (connectedSocket.data.identityId) connectedSocket.emit('PLAYER_CENTER_MATCH_ENDED', { message: reason });
        }
    };

    const closingRooms = new WeakSet<GameSession>();
    const closeRoom = async (room: GameSession, reason: string, preserveAdmins: boolean) => {
        if (getSession() !== room || closingRooms.has(room)) return;
        closingRooms.add(room);
        try {
            await lobbyIdentityService.leaveSessionMemberships(room.sessionId);
        } catch {
            if (getSession() === room) notifyMessage('房间退出记录未保存，请稍后重试关闭房间。');
            return;
        } finally {
            closingRooms.delete(room);
        }
        // An older write must never clear a replacement room's timers or history.
        if (getSession() !== room) return;
        clearAllFlowTimers();
        if (room.rollTimeout) clearTimeout(room.rollTimeout);
        clearFlowUndoHistory();
        cancelMatchProgress(room.matchId);
        clearMatchSocketPermissions(room, reason, preserveAdmins);
        if (preserveAdmins) resetSessionWithAdmins();
        else terminateAndClear();
        notifyMessage(reason);
        broadcastState();
        persistSessionNow?.();
    };

    const resetCurrentGame = async (reason: string) => {
        const oldSession = getSession();
        if (oldSession.formalServer?.openedDuringAbilityDraft && oldSession.formalServer.stage !== 'closed') {
            notifyMessage('本场比赛服务器还未关闭，请等待战绩和 Demo 归档完成。');
            return;
        }
        await closeRoom(oldSession, reason, true);
    };

    const terminateCurrentGameAndKickAll = async (reason: string) => {
        const oldSession = getSession();
        if (oldSession.formalServer?.openedDuringAbilityDraft) {
            if (oldSession.phase === GamePhase.Scoreboard && oldSession.matchRuntime?.stage === 'completed'
                && oldSession.formalServer.stage !== 'closed') {
                notifyMessage('本场已结束，请等待战绩和 Demo 归档后再关闭房间。');
                return;
            }
            try {
                await formalServerLifecycle.retireEarlyServer(oldSession, () => {
                    if (getSession() === oldSession) {
                        persistSessionNow?.();
                        broadcastState();
                    }
                });
            } catch {
                notifyMessage('比赛服务器关服未确认，系统将重试；请稍后再终止本局。');
                return;
            }
            if (getSession() !== oldSession) return;
        }
        await closeRoom(oldSession, reason, false);
    };

    io.on('connection', (socket) => {
        registerWeaponPaintsSocketHandlers(socket);
        console.log(`客户端连接: ${socket.id}`);
        socket.data.playerId = null;
        const isAuthenticatedActor = (claimedPlayerId: unknown): boolean => {
            const authenticatedPlayerId = String(socket.data.playerId || '');
            const claimed = String(claimedPlayerId || '');
            if (authenticatedPlayerId && authenticatedPlayerId === claimed) return true;
            socket.emit(WsEvents.NOTIFICATION, { message: '当前连接无权代替该玩家执行操作，请重新登录。' });
            return false;
        };
        const emitAbilityRuleFailure = (result: RuleResult) => {
            socket.emit(WsEvents.NOTIFICATION, {
                message: result.message || '异能 BP 操作失败，请刷新页面后重试。',
            });
        };
        const currentTurn = (data: { playerTurn?: unknown }): boolean => {
            // Installed clients with an older cached page still rely on the per-action checks.
            if (data?.playerTurn === undefined || data.playerTurn === playerTurnKey(getSession())) return true;
            socket.emit(WsEvents.NOTIFICATION, { message: '比赛阶段已更新，请按当前画面重新操作。' });
            socket.emit(WsEvents.GAME_STATE, sanitizeGameStateForViewer(getSession(), socket.data.playerId));
            return false;
        };
        const finishAbilityBanIfOnlinePlayersReady = (): boolean => {
            syncRoomPresence(getSession(), deps.hasMatchSocket);
            return finishAbilityBanIfReady();
        };

        socket.on(WsEvents.PLAYER_CENTER_MATCH_LOGIN, (data: { ticket?: string }) => {
            const ticket = playerCenterMatchSocketTickets.consume(data?.ticket);
            const session = getSession();
            const identityId = String(socket.data.identityId || '');
            if (ticket?.desktopHost) {
                const host = session.players[ticket.membershipId];
                if (socket.data.playerOnly || !identityId || ticket.identityId !== identityId || ticket.sessionId !== session.sessionId ||
                    host?.role !== 'Admin' || host.identityId !== identityId || !desktopVersion(socket.handshake.headers) ||
                    !lobbyIdentityService.getLoginAccount(identityId)?.enabled || !desktopRoomAdmins.allows(identityId, lobbyIdentityService)) {
                    socket.emit(WsEvents.LOGIN_RESPONSE, { success: false, message: '房间管理员权限失效，请回到客户端重新进入。' });
                    return;
                }
                host.isOnline = true;
                establishSocketIdentity(socket, host, `欢迎，${host.name}！已进入房间管理。`);
                return;
            }
            const membership = ticket ? lobbyIdentityService.getMembership(ticket.membershipId) : undefined;
            const account = ticket ? lobbyIdentityService.getLoginAccount(ticket.identityId) : undefined;
            const identity = ticket ? lobbyIdentityService.getIdentity(ticket.identityId) : undefined;
            const player = ticket ? Object.values(session.players).find((candidate) =>
                candidate.membershipId === ticket.membershipId && candidate.identityId === ticket.identityId,
            ) : undefined;
            if (!ticket || !identityId || ticket.identityId !== identityId || ticket.sessionId !== session.sessionId ||
                !membership || membership.sessionId !== session.sessionId || membership.identityId !== identityId ||
                membership.leftAt || membership.blockedAt || !account?.enabled ||
                (account.passwordState === 'active' && !account.password) || !identity || !player || player.role === 'Admin') {
                socket.emit(WsEvents.LOGIN_RESPONSE, { success: false, message: '比赛登录票据无效或已过期，请回到玩家中心重试。' });
                return;
            }
            player.isOnline = true;
            establishSocketIdentity(socket, player, `欢迎，${player.name}！已加入本场比赛。`);
        });

        socket.on(WsEvents.IDENTITY_ADMIN_ACTION, (data: { action?: string }) => {
            const session = getSession();
            const admin = socket.data.playerId ? findPlayerById(session, socket.data.playerId) : undefined;
            if (socket.data.playerOnly || !socket.data.desktopHost || admin?.role !== 'Admin') {
                socket.emit(WsEvents.IDENTITY_ADMIN_ACTION, { success: false, error: 'admin_required' });
                return;
            }
            if (data?.action !== 'GET_STATUS') {
                socket.emit(WsEvents.IDENTITY_ADMIN_ACTION, { success: false, error: 'unknown_action' });
                return;
            }
            const memberships = lobbyIdentityService.listMemberships(session.sessionId)
                .filter(member => !member.leftAt && !member.blockedAt)
                .map(({ nickname, confirmationState, confirmationReason }) => ({ nickname, confirmationState, confirmationReason }));
            socket.emit(WsEvents.IDENTITY_ADMIN_ACTION, { success: true, action: 'GET_STATUS', memberships });
        });

        socket.on(WsEvents.ADMIN_ACTION, async (data: { playerId: string; action: string; playerTurn?: unknown; payload?: any }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId)) return;
            const admin = findPlayerById(session, data.playerId);
            if (socket.data.playerOnly || !socket.data.desktopHost || admin?.role !== 'Admin') {
                socket.emit(WsEvents.NOTIFICATION, { message: '只有管理员才能执行此操作' });
                return;
            }

            if (data.playerTurn !== undefined && !currentTurn(data)) return;
            if (['DUEL_SET_MAP', 'DUEL_SET_ROUNDS', 'DUEL_SET_UTILITY_MODE'].includes(data.action)) {
                socket.emit(WsEvents.NOTIFICATION, { message: WEB_DUEL_DISABLED_MESSAGE });
                return;
            }

            if (data.action === 'ADD_PREGAME_PLAYER') {
                const targetId = String(data.payload?.playerId || '');
                const team = data.payload?.team;
                const target = findPlayerById(session, targetId);
                const runtime = session.matchRuntime;
                if (session.phase !== GamePhase.PreGameSetup || !session.matchOptions.matchRuntimeEnabled
                    || session.matchOptions.matchController !== 'caoren' || (team !== 'A' && team !== 'B')
                    || !target || target.role !== 'Spectator' || target.rosterTeam
                    || (runtime && !['staging', 'warmup', 'readyCheck'].includes(runtime.stage))) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '只能在正式开赛前添加候场玩家。' });
                    return;
                }
                if (runtime) {
                    const queued = /^7656119[0-9]{10}$/.test(target.steamId || '') && enqueueMatchRuntimeCommand(session,
                        'add_pregame_seat', { seatId: targetId, steamId: target.steamId, name: target.name, roster: team });
                    socket.emit(WsEvents.NOTIFICATION, { message: queued
                        ? '已请求加人，等待游戏服务器确认。' : '请确保玩家已绑定、游戏服务器已就绪后重试。' });
                    return;
                }
                target.role = 'Player';
                target.gameRole = 'Soldier';
                target.isReady = false;
                if (!assignPlayerToRoster(targetId, team)) {
                    target.role = 'Spectator';
                    return;
                }
                broadcastState();
                persistSessionNow?.();
                return;
            }

            if (data.action === 'OPEN_FORMAL_SERVER') {
                try {
                    await formalServerLifecycle.open(session, () => {
                        if (getSession() === session) broadcastState();
                    });
                } catch (error) {
                    socket.emit(WsEvents.NOTIFICATION, {
                        message: session.formalServer?.message || (error instanceof Error ? error.message : '开服失败。'),
                    });
                }
                return;
            }

            const templateEditable = session.phase === GamePhase.Lobby ||
                (session.phase === GamePhase.PreGameSetup && !session.rolesReleased);
            const sendTaskPresets = () => {
                try {
                    socket.emit('TASK_PRESETS', { presets: loadTaskPresets().map(({ taskTemplate, ...meta }) => meta) });
                } catch (error) {
                    socket.emit('TASK_PRESETS', { presets: [] });
                    socket.emit(WsEvents.NOTIFICATION, { message: error instanceof Error ? error.message : '列表读取失败，请重试。' });
                }
            };
            if (data.action === 'LIST_TASK_PRESETS') {
                sendTaskPresets();
                return;
            } else if (['CREATE_TASK_PRESET', 'RENAME_TASK_PRESET', 'DELETE_TASK_PRESET', 'APPLY_TASK_PRESET'].includes(data.action)) {
                if (!templateEditable) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '任务预设只能在大厅或身份发放前管理。' });
                    return;
                }
                try {
                    if (data.action === 'CREATE_TASK_PRESET') {
                        const template = data.payload?.taskTemplate;
                        createTaskPreset(data.payload?.name, template === undefined ? session.taskTemplate! : template);
                        socket.emit(WsEvents.NOTIFICATION, { message: '任务预设已保存。' });
                        sendTaskPresets();
                    } else if (data.action === 'RENAME_TASK_PRESET') {
                        renameTaskPreset(String(data.payload?.id || ''), data.payload?.name);
                        socket.emit(WsEvents.NOTIFICATION, { message: '任务预设名称已更新。' });
                        sendTaskPresets();
                    } else if (data.action === 'DELETE_TASK_PRESET') {
                        deleteTaskPreset(String(data.payload?.id || ''));
                        socket.emit(WsEvents.NOTIFICATION, { message: '任务预设已删除。' });
                        sendTaskPresets();
                    } else {
                        const preset = loadTaskPresets().find(p => p.id === String(data.payload?.id || ''));
                        if (!preset) throw new Error('预设不存在。');
                        replaceTaskTemplate(session, structuredClone(preset.taskTemplate));
                        broadcastState();
                        socket.emit(WsEvents.NOTIFICATION, { message: `已应用任务预设：${preset.name}。` });
                    }
                } catch (error: any) {
                    socket.emit(WsEvents.NOTIFICATION, { message: error?.message || '任务预设操作失败。' });
                }
                return;
            }

            const matchRuntimeResult = applyMatchRuntimeAdminAction(
                session,
                data.action,
                data.payload,
                admin.playerId,
                matchRuntimeConfirmationStore,
            );
            if (matchRuntimeResult.handled) {
                if (matchRuntimeResult.needsConfirmation && matchRuntimeResult.confirmationToken) {
                    socket.emit('MATCH_RUNTIME_CONFIRMATION', {
                        action: data.action,
                        payload: data.payload || {},
                        confirmationToken: matchRuntimeResult.confirmationToken,
                        message: matchRuntimeResult.message,
                    });
                }
                socket.emit(WsEvents.NOTIFICATION, { message: matchRuntimeResult.message });
                if (matchRuntimeResult.ok) {
                    persistSessionNow?.();
                    broadcastState();
                }
                return;
            }

            if (data.action === 'ADVANCE_PHASE') {
                const current = session.phase;
                let nextPhase: GamePhase | null = null;
                const duelMode = isDuelMode();
                if (isDuelSelection(session.matchOptions) && [GamePhase.Lobby, GamePhase.CaptainSelection, GamePhase.Roll,
                    GamePhase.PlayerDraft, GamePhase.MapBan, GamePhase.SidePick, GamePhase.PreGameSetup].includes(current)) {
                    socket.emit(WsEvents.NOTIFICATION, { message: WEB_DUEL_DISABLED_MESSAGE });
                    return;
                }
                if (current === GamePhase.Lobby && (deps.modeBusy?.() || !supportsFormalMatchMode(session.matchOptions.gameModeId))) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '请等待模式保存完成。娱乐模式请直接开始热身。' });
                    return;
                }
                switch (current) {
                    case GamePhase.Lobby: nextPhase = GamePhase.CaptainSelection; break;
                    case GamePhase.CaptainSelection: nextPhase = GamePhase.Roll; break;
                    case GamePhase.Roll: nextPhase = GamePhase.PlayerDraft; break;
                    case GamePhase.PlayerDraft: nextPhase = GamePhase.MapBan; break;
                    case GamePhase.MapBan: nextPhase = GamePhase.SidePick; break;
                    case GamePhase.SidePick:
                        if (session.sideVote) {
                            finishSideVote('admin', admin);
                            persistSessionNow?.();
                            return;
                        }
                        nextPhase = GamePhase.PreGameSetup;
                        break;
                    case GamePhase.AbilityBan:
                        if (session.abilityBanState?.resolvedAbilityIds) nextPhase = GamePhase.AbilityDraft;
                        break;
                    case GamePhase.AbilityDraft: {
                        const draft = session.abilityDraftState;
                        if (draft && draft.currentBatchIndex === draft.batches.length && !draft.failure)
                            nextPhase = GamePhase.PreGameSetup;
                        break;
                    }
                    case GamePhase.PreGameSetup: nextPhase = GamePhase.LiveGame; break;
                    case GamePhase.LiveGame: nextPhase = duelMode ? GamePhase.Scoreboard : (isUndercoverModeEnabled() ? GamePhase.PostGameAccusation : GamePhase.Scoreboard); break;
                    case GamePhase.MidGameQA: nextPhase = duelMode ? GamePhase.Scoreboard : (isUndercoverModeEnabled() ? GamePhase.PostGameAccusation : GamePhase.Scoreboard); break;
                    case GamePhase.PostGameAccusation: nextPhase = GamePhase.Scoreboard; break;
                    case GamePhase.Scoreboard:
                        await resetCurrentGame('管理员开启新一轮');
                        return;
                }

                if (!nextPhase) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '当前阶段无法继续推进。' });
                    return;
                }

                if (current === GamePhase.PreGameSetup && nextPhase === GamePhase.LiveGame) {
                    if (isAbilityPhaseOneFormalStartBlocked(session)) {
                        socket.emit(WsEvents.NOTIFICATION, { message: ABILITY_PHASE_ONE_START_BLOCK_MESSAGE });
                        return;
                    }
                    socket.emit(WsEvents.NOTIFICATION, { message: supportsFormalMatchMode(session.matchOptions.gameModeId) ? '请在总览中检查进服情况。' : '等待游戏服热身结束。' });
                    return;
                }

                if (nextPhase === GamePhase.Scoreboard) {
                    try { calculateScores(session); } catch (err) { console.error('[ADVANCE_PHASE] calculateScores failed:', err); }
                }
                const advanced = advancePhase(current, nextPhase, admin.name, admin.playerId);
                if (!advanced) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '阶段推进未生效，未创建撤销记录。' });
                    return;
                }
                persistSessionNow?.();
                return;
            }

            if (data.action === 'UNDO_FLOW_ACTION') {
                const status = getFlowUndoStatus(session, admin);
                if (!status.canUndo) {
                    socket.emit(WsEvents.NOTIFICATION, { message: status.disabledReason || '当前没有可撤销的操作。' });
                    return;
                }
                const wasInDraft = isEarlyFormalServerPhase(session);
                const priorMatch = session.matchId;
                const priorPhase = session.phase;
                const priorSync = session.abilitySyncState;
                const result = undoLatestFlowAction(session, admin, {
                    expectedPhase: data.payload?.expectedPhase as GamePhase,
                    expectedHistoryDepth: Number(data.payload?.expectedHistoryDepth),
                    expectedEntryId: typeof data.payload?.expectedEntryId === 'string'
                        ? data.payload.expectedEntryId
                        : '',
                });
                if ('reason' in result) {
                    socket.emit(WsEvents.NOTIFICATION, { message: result.reason });
                    broadcastState();
                    return;
                }
                clearAllFlowTimers();
                if (session.rollTimeout) clearTimeout(session.rollTimeout);
                session.rollTimeout = undefined;
                if (priorPhase === GamePhase.PreGameSetup && session.phase !== GamePhase.PreGameSetup) {
                    cancelMatchProgress(priorMatch);
                    // A loaded controller owns this revision. Keep only its identity, never its confirmation.
                    if (session.phase === GamePhase.AbilityDraft && priorSync?.matchId === priorMatch
                        && session.matchRuntime?.matchId === priorMatch && session.matchRuntime.revision === priorSync.revision) {
                        session.abilitySyncState = {
                            ...priorSync, status: 'waiting_bridge', commandId: '', syncId: '', appliedSeatCount: undefined,
                        };
                    }
                }
                if (wasInDraft && !isEarlyFormalServerPhase(session) && session.formalServer?.openedDuringAbilityDraft
                    && session.formalServer.stage !== 'closed') {
                    // A new instance must not accept the old instance's final heartbeat after reselection.
                    session.matchId = uuidv4();
                    void formalServerLifecycle.retireEarlyServer(session, () => {
                        if (getSession() === session) {
                            persistSessionNow?.();
                            broadcastState();
                        }
                    }).catch(() => {});
                }
                resumeRestoredPregameFlow();
                notifyMessage(`${admin.name} 已撤销「${result.entry.summary}」，当前阶段：${session.phase}。`);
                broadcastState();
                persistSessionNow?.();
                return;
            }

            if (data.action === 'ABILITY_SYNC_RETRY') {
                if (session.phase !== GamePhase.PreGameSetup
                    || session.matchOptions.matchMode === 'duel'
                    || session.matchOptions.abilityModeEnabled !== true) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '当前比赛不能重试异能同步。' });
                    return;
                }
                try {
                    const result = enqueueCurrentAbilitySync(session);
                    persistSessionNow?.();
                    if (!result.queued) {
                        socket.emit(WsEvents.NOTIFICATION, { message: session.abilitySyncState?.errorMessage || '异能插件尚未就绪，未下发同步命令。' });
                        broadcastState();
                        return;
                    }
                    notifyMessage(`异能职业配置已重新加入同步队列（${result.config.seats.length} 个席位）。`);
                    broadcastState();
                } catch (err) {
                    socket.emit(WsEvents.NOTIFICATION, {
                        message: err instanceof Error ? err.message : '异能职业配置同步准备失败。',
                    });
                }
            } else if (data.action === 'ABILITY_MODE_DISABLE_FOR_MATCH') {
                if (session.phase !== GamePhase.PreGameSetup
                    || session.matchOptions.matchMode === 'duel'
                    || session.matchOptions.abilityModeEnabled !== true) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '当前比赛不能关闭本局异能模式。' });
                    return;
                }
                const current = session.abilitySyncState;
                session.matchOptions.abilityModeEnabled = false;
                cancelPluginCommands((command) => command.type === 'ABILITY_SYNC'
                    && command.payload?.matchId === session.matchId);
                enqueuePluginCommand('ABILITY_SYNC_CLEAR', {
                    matchId: session.matchId,
                    requestedAt: Date.now(),
                    label: '关闭本局异能模式并清除待同步配置',
                });
                if (current) session.abilitySyncState = { ...current, status: 'disabled', updatedAt: Date.now() };
                persistSessionNow?.();
                notifyMessage('管理员已关闭本局异能模式，本局将按普通比赛继续；迟到 ACK 不会重新打开异能模式。');
                broadcastState();
            } else if (data.action === 'SET_ABILITY_MODE_CONFIG') {
                if (session.phase !== GamePhase.Lobby) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '只能在大厅阶段修改异能模式设置。进入异能 Ban 后配置已锁定。' });
                    return;
                }
                if (session.matchOptions.gameModeId !== 'ability' || session.matchOptions.matchMode === 'duel') {
                    socket.emit(WsEvents.NOTIFICATION, { message: '请先选择异能模式。' });
                    return;
                }
                const payload = data.payload;
                if (!payload || typeof payload.abilityModeEnabled !== 'boolean') {
                    socket.emit(WsEvents.NOTIFICATION, { message: '异能模式开关格式无效。' });
                    return;
                }
                const safeLimit = getLobbyAbilityBanSafeLimit();
                const banCount = payload.abilityBanCountPerTeam;
                if (!Number.isSafeInteger(banCount) || banCount < 0 || banCount > safeLimit) {
                    socket.emit(WsEvents.NOTIFICATION, {
                        message: `Ban 数必须是 0 到 ${safeLimit} 的安全整数；当前最多可 Ban ${safeLimit} 个。`,
                    });
                    return;
                }
                const banSeconds = payload.abilityBanSeconds;
                const draftBatchSeconds = payload.abilityDraftBatchSeconds;
                if (!Number.isSafeInteger(banSeconds) || banSeconds <= 0) {
                    socket.emit(WsEvents.NOTIFICATION, { message: 'Ban 倒计时必须是正整数。' });
                    return;
                }
                if (!Number.isSafeInteger(draftBatchSeconds) || draftBatchSeconds <= 0) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '选角批次倒计时必须是正整数。' });
                    return;
                }

                session.matchOptions.abilityModeEnabled = payload.abilityModeEnabled;
                session.matchOptions.abilityBanCountPerTeam = banCount;
                session.matchOptions.abilityBanSeconds = banSeconds;
                session.matchOptions.abilityDraftBatchSeconds = draftBatchSeconds;
                broadcastState();
                socket.emit(WsEvents.NOTIFICATION, {
                    message: '异能模式设置已保存。',
                });
            } else if (data.action === 'TERMINATE_GAME') {
                await terminateCurrentGameAndKickAll('管理员强制终止本局游戏');
            } else if (data.action === 'RERANDOM_CAPTAIN') {
                if (session.phase !== GamePhase.CaptainSelection) return;
                const target = data.payload?.team;
                const candidates = getGamePlayers(session).filter(p => p.playerId !== session.captains.A && p.playerId !== session.captains.B);
                if ((target === 'A' || target === 'B') && candidates.length > 0) {
                    session.captains[target] = candidates[Math.floor(Math.random() * candidates.length)].playerId;
                    broadcastState();
                }
            } else if (data.action === 'SET_CAPTAIN') {
                if (session.phase !== GamePhase.CaptainSelection) return;
                const { team, playerId: newId } = data.payload || {};
                const targetPlayer = findPlayerById(session, newId);
                if (team !== 'A' && team !== 'B') return;
                if (targetPlayer?.role !== 'Player' || session.captains[team === 'A' ? 'B' : 'A'] === newId) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '请选择未担任对方队长的参赛玩家。' });
                    return;
                }
                session.captains[team as RosterTeam] = newId;
                broadcastState();
            } else if (data.action === 'ADMIN_BAN_MAP') {
                if (session.phase === GamePhase.MapBan && session.mapVote) {
                    const map = data.payload?.map;
                    if (getAvailableMaps().includes(map)) {
                        pushFlowUndoCheckpoint(session, {
                            actionType: 'ADMIN_BAN_MAP',
                            actorId: admin.playerId,
                            actorName: admin.name,
                            summary: `强 Ban 地图 ${map}`,
                        });
                        clearMapVoteTimer();
                        session.bannedMaps.push(map);
                        session.mapVote = undefined;
                        session.currentBanTeam = null;
                        session.timerEndAt = null;
                        session.timerPhase = null;
                        if (getAvailableMaps().length === 1) {
                            session.selectedMap = getAvailableMaps()[0];
                            advancePhase(GamePhase.MapBan, GamePhase.SidePick, admin.name, admin.playerId, false);
                        } else {
                            const nextIdx = session.bannedMaps.length;
                            if (nextIdx < session.banSequence.length) startMapVote(session.banSequence[nextIdx]);
                            broadcastState();
                        }
                        persistSessionNow?.();
                    }
                }
            } else if (data.action === 'SET_ROLES_COUNT') {
                if (!isUndercoverModeEnabled()) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '卧底模式已关闭，本局不需要设置卧底/侦探数量。' });
                    return;
                }
                if (session.phase === GamePhase.Lobby) {
                    const u = data.payload?.undercoverCount;
                    const d = data.payload?.detectiveCount;
                    if (typeof u === 'number' && u >= 0) session.undercoverCount = u;
                    if (typeof d === 'number' && d >= 0) session.detectiveCount = d;
                    broadcastState();
                }
            } else if (data.action === 'SET_PLAYER_ROLE') {
                if (!isUndercoverModeEnabled() || session.phase !== GamePhase.PreGameSetup) return;
                const { playerId: targetId, gameRole } = data.payload || {};
                const player = findPlayerById(session, targetId);
                if (player && ['Undercover', 'Detective', 'Soldier'].includes(gameRole)) {
                    const rolesWereReleased = invalidateReleasedRolesForEditing(session);
                    player.gameRole = gameRole;
                    player.isReady = false;
                    player.undercoverTaskAckStage = gameRole === 'Undercover' ? 'none' : undefined;
                    if (gameRole !== 'Undercover') delete player.taskGrid;
                    if (rolesWereReleased) {
                        socket.emit(WsEvents.NOTIFICATION, { message: '身份已撤回。修改完成后需要重新发放身份。' });
                    }
                    broadcastState();
                }
            } else if (data.action === 'RANDOM_REMAINING_ROLES') {
                if (isUndercoverModeEnabled() && session.phase === GamePhase.PreGameSetup) {
                    const rolesWereReleased = invalidateReleasedRolesForEditing(session);
                    randomRemainingRoles();
                    if (rolesWereReleased) {
                        socket.emit(WsEvents.NOTIFICATION, { message: '身份已撤回并重新补齐。请检查后重新发放身份。' });
                    }
                }
            } else if (data.action === 'RELEASE_ROLES') {
                if (!isUndercoverModeEnabled() || session.phase !== GamePhase.PreGameSetup) return;
                if (session.rolesReleased) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '身份已经发放，无需重复操作。' });
                    return;
                }
                const unassigned = getGamePlayers(session).filter(p => !p.gameRole);
                if (unassigned.length > 0) {
                    socket.emit(WsEvents.NOTIFICATION, { message: `还有 ${unassigned.length} 名玩家未分配身份，不能发放。` });
                    return;
                }
                const mismatch = roleCountMismatch(session);
                if (mismatch) {
                    socket.emit(WsEvents.NOTIFICATION, { message: mismatch });
                    return;
                }
                session.rolesReleased = true;
                prepareReleasedRoleState();
                notifyMessage('管理员已发放身份。玩家现在只能看到自己的身份。');
                broadcastState();
            } else if (data.action === 'ASSIGN_ROSTER_TEAM') {
                const canAssignDuelWaiting = isDuelMode() &&
                    (session.phase === GamePhase.PreGameSetup ||
                        (session.phase === GamePhase.LiveGame && session.liveGameData?.duelWaitingForPlayers === true));
                if (session.phase !== GamePhase.PlayerDraft && !canAssignDuelWaiting) return;
                const targetId = String(data.payload?.playerId || '');
                const team = data.payload?.team as RosterTeam;
                if (team !== 'A' && team !== 'B') return;
                const target = findPlayerById(session, targetId);
                if (target?.rosterTeam === team) {
                    socket.emit(WsEvents.NOTIFICATION, { message: `${target.name} 已经在 ${team} 队，未创建撤销记录。` });
                    return;
                }
                const checkpoint = session.phase === GamePhase.LiveGame
                    ? undefined
                    : pushFlowUndoCheckpoint(session, {
                        actionType: 'ASSIGN_ROSTER_TEAM',
                        actorId: admin.playerId,
                        actorName: admin.name,
                        summary: `将 ${target?.name || '玩家'} 分入 ${team} 队`,
                    });
                if (canAssignDuelWaiting) {
                    if (!target || target.role === 'Admin' || target.role === 'Spectator') {
                        if (checkpoint) discardFlowUndoCheckpoint(checkpoint.id);
                        socket.emit(WsEvents.NOTIFICATION, { message: '无法分配该玩家：管理员或旁观者不能加入单挑队伍。' });
                        return;
                    }
                    removePlayerFromRosterTeams(targetId);
                    target.rosterTeam = team;
                    target.gameRole = 'Soldier';
                    target.isReady = false;
                    if (!session.teams[team].players.includes(targetId)) session.teams[team].players.push(targetId);
                } else if (!assignPlayerToRoster(targetId, team)) {
                    if (checkpoint) discardFlowUndoCheckpoint(checkpoint.id);
                    socket.emit(WsEvents.NOTIFICATION, { message: '\u65e0\u6cd5\u5206\u914d\u8be5\u73a9\u5bb6\uff1a\u961f\u957f\u3001\u7ba1\u7406\u5458\u6216\u65c1\u89c2\u8005\u4e0d\u80fd\u5728\u8fd9\u91cc\u76f4\u63a5\u6539\u961f\u3002' });
                    return;
                }
                syncPendingDraftOrderWithRoster();
                notifyMessage(`\u7ba1\u7406\u5458\u5df2\u5c06 ${target?.name || '\u73a9\u5bb6'} \u5206\u5165 ${team} \u961f\u3002`);
                if (canAssignDuelWaiting) {
                    setRosterLiveSides(session.selectedSide || 'CT');
                    broadcastState();
                } else if (isDraftComplete()) finishDraftPick('manual');
                else if (session.draftCaptainsActive) startDraftPickTimer(true);
                else broadcastState();
                persistSessionNow?.();
            } else if (data.action === 'UNASSIGN_ROSTER_TEAM') {
                const canAssignDuelWaiting = isDuelMode() &&
                    (session.phase === GamePhase.PreGameSetup ||
                        (session.phase === GamePhase.LiveGame && session.liveGameData?.duelWaitingForPlayers === true));
                if (!canAssignDuelWaiting) return;
                const targetId = String(data.payload?.playerId || '');
                const target = findPlayerById(session, targetId);
                if (!target || target.role === 'Admin' || target.role === 'Spectator') return;
                removePlayerFromRosterTeams(targetId);
                target.rosterTeam = undefined;
                target.team = undefined;
                target.gameRole = undefined;
                target.isReady = false;
                syncPendingDraftOrderWithRoster();
                notifyMessage(`管理员已撤销 ${target.name} 的单挑分队。`);
                setRosterLiveSides(session.selectedSide || 'CT');
                broadcastState();
            } else if (data.action === 'START_CAPTAIN_DRAFT') {
                if (session.phase !== GamePhase.PlayerDraft) return;
                if (session.draftCaptainsActive) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '\u961f\u957f\u9009\u4eba\u8ba1\u65f6\u5df2\u7ecf\u5f00\u59cb\u3002' });
                    return;
                }
                if (startCaptainDraft(true)) notifyMessage('\u7ba1\u7406\u5458\u5df2\u5f00\u59cb\u961f\u957f\u9009\u4eba\u8ba1\u65f6\u3002');
            } else if (data.action === 'KICK_PLAYER') {
                const targetId = String(data.payload?.playerId || '');
                const target = findPlayerById(session, targetId);
                if (!target || target.role === 'Admin') return;
                if (isProtectedAbilityRosterPlayer(session, target)) {
                    socket.emit(WsEvents.NOTIFICATION, { message: ABILITY_ROSTER_LOCK_MESSAGE });
                    return;
                }
                const membershipId = target.membershipId;
                removePlayerFromRosterTeams(targetId);
                if (session.captains.A === targetId) session.captains.A = null;
                if (session.captains.B === targetId) session.captains.B = null;
                delete session.accusations[targetId];
                delete session.players[targetId];
                session.playerOrder = session.playerOrder.filter(id => id !== targetId);
                io.to(targetId).emit(WsEvents.LOGIN_RESPONSE, { success: false, resetClient: true, message: '你已被管理员移出房间。' });
                notifyMessage(`管理员已踢出玩家：${target.name}`);
                broadcastState();
                if (membershipId) {
                    try {
                        await blockMembership(membershipId);
                    } catch {
                        socket.emit(WsEvents.NOTIFICATION, {
                            message: '玩家已从本局阵容移除，但身份封禁写入失败；请在玩家与准入页面重试禁用该身份。',
                        });
                    }
                }
            } else if (data.action === 'RESET_FORMAL_MATCH_COUNTERS') {
                if (session.phase !== GamePhase.LiveGame) return;
                if (session.matchOptions?.gameModeId === 'random') {
                    socket.emit(WsEvents.NOTIFICATION, { message: '[草台杯] 随机乱斗按游戏正式回合自动统计，不能把当前回合改为第1回合。' });
                    return;
                }
                const rawPluginRound = resetFormalMatchCounters();
                enqueuePluginCommand('RESET_LIVE_MATCH_STATS', { currentRound: rawPluginRound });
                notifyMessage('管理员已将当前局重置为正式第 1 回合，并重置网页端与插件端战绩。');
                broadcastState();
            } else if (data.action === 'UPDATE_LIVE_DATA') {
                if (![GamePhase.LiveGame, GamePhase.PostGameAccusation, GamePhase.Scoreboard].includes(session.phase)) return;
                if (!session.liveGameData) session.liveGameData = createEmptyLiveGameData();
                const { scoreA, scoreB, scoreCT, scoreT, round } = data.payload || {};
                if (typeof scoreA === 'number') session.liveGameData.scoreA = scoreA;
                if (typeof scoreB === 'number') session.liveGameData.scoreB = scoreB;
                if (typeof scoreCT === 'number') session.liveGameData.scoreCT = scoreCT;
                if (typeof scoreT === 'number') session.liveGameData.scoreT = scoreT;
                if (typeof round === 'number') session.liveGameData.currentRound = round;
                syncCurrentRoundFromScores(session.liveGameData);
                updateMatchFinishState();
                if (session.phase === GamePhase.Scoreboard) calculateScores(session);
                broadcastState();
            } else if (data.action === 'SET_DETECTIVE_QUESTION_COUNT') {
                if (!isUndercoverModeEnabled()) return;
                if (![GamePhase.LiveGame, GamePhase.PostGameAccusation, GamePhase.Scoreboard].includes(session.phase)) return;
                const target = findPlayerById(session, data.payload?.playerId);
                const count = Math.max(0, Math.min(2, Math.floor(Number(data.payload?.count ?? 0))));
                if (!target || target.gameRole !== 'Detective') return;
                target.detectiveQuestionCount = count;
                if (session.phase === GamePhase.Scoreboard) calculateScores(session);
                broadcastState();
            } else if (data.action === 'UPDATE_TASK_TEMPLATE') {
                if (!templateEditable) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '任务模板只能在大厅或身份发放前修改。' });
                    return;
                }
                if (!isTaskTemplate(data.payload?.taskTemplate)) {
                    socket.emit(WsEvents.NOTIFICATION, { message: '任务模板结构不完整，请检查格子、连线和替换任务。' });
                    return;
                }
                replaceTaskTemplate(session, data.payload.taskTemplate);
                broadcastState();
                socket.emit(WsEvents.NOTIFICATION, { message: '任务模板已更新！' });
            } else if (data.action === 'SET_ROSTER_LIVE_SIDES') {
                if (data.payload?.teamASide === 'CT' || data.payload?.teamASide === 'T') {
                    setRosterLiveSides(data.payload.teamASide);
                    broadcastState();
                }
            }
        });

        socket.on('ROLL', (data: { playerTurn?: unknown; playerId: string; value: number }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId) || !currentTurn(data)) return;
            const player = findPlayerById(session, data.playerId);
            if (!player || session.phase !== GamePhase.Roll) return;
            const isCapA = session.captains.A === data.playerId;
            const isCapB = session.captains.B === data.playerId;
            if (!isCapA && !isCapB) return;
            if (isCapA && session.rollValues.A !== null) return;
            if (isCapB && session.rollValues.B !== null) return;
            if (!Number.isInteger(data.value) || data.value < 1 || data.value > 100) return;
            if (isCapA) session.rollValues.A = data.value;
            if (isCapB) session.rollValues.B = data.value;
            if (session.rollValues.A !== null && session.rollValues.B !== null) {
                advancePhase(GamePhase.Roll, GamePhase.PlayerDraft);
            } else {
                broadcastState();
            }
        });

        socket.on(WsEvents.DRAFT_PICK, (data: { playerTurn?: unknown; playerId: string; pickedId: string }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId) || !currentTurn(data)) return;
            const drafter = findPlayerById(session, data.playerId);
            if (!drafter || session.phase !== GamePhase.PlayerDraft) return;
            if (!session.draftCaptainsActive) {
                socket.emit(WsEvents.NOTIFICATION, { message: '\u8bf7\u7b49\u5f85\u7ba1\u7406\u5458\u5f00\u59cb\u961f\u957f\u9009\u4eba\u8ba1\u65f6\u3002' });
                return;
            }
            if (session.draftIndex >= session.draftOrder.length) return;
            const currentTeam = session.draftOrder[session.draftIndex];
            const isCapA = session.captains.A === data.playerId && currentTeam === 'A';
            const isCapB = session.captains.B === data.playerId && currentTeam === 'B';
            if (!isCapA && !isCapB) return;

            // Automatic picks can fall back to random; a manual click must never do that.
            if (!getAvailableDraftPlayers().some(player => player.playerId === data.pickedId)) {
                socket.emit(WsEvents.NOTIFICATION, { message: '该玩家已不可选，请重新选择。' });
                socket.emit(WsEvents.GAME_STATE, sanitizeGameStateForViewer(session, data.playerId));
                return;
            }
            const picked = applyDraftPick(data.pickedId, 'manual');
            if (!picked) {
                broadcastState();
                return;
            }

            if (isDraftComplete()) {
                clearDraftPickTimer();
                session.draftPickTimeoutAt = null;
                session.timerEndAt = null;
                session.timerPhase = null;
                finishDraftPick('manual');
            } else if (session.draftOrder[session.draftIndex] === currentTeam) {
                broadcastState();
            } else {
                finishDraftPick('manual');
            }
        });

        socket.on(WsEvents.VOTE, (data: { playerTurn?: unknown; playerId: string; map: string }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId) || !currentTurn(data)) return;
            if (session.phase !== GamePhase.MapBan || !session.mapVote) return;
            const player = findPlayerById(session, data.playerId);
            if (!player || player.role === 'Spectator' || player.role === 'Admin') return;
            if (!player.rosterTeam || player.rosterTeam !== session.mapVote.team) return;
            if (!getAvailableMaps().includes(data.map)) return;
            session.mapVote.votes[data.playerId] = data.map;
            broadcastState();
        });

        socket.on(WsEvents.SIDE_PICK, (data: { playerTurn?: unknown; playerId: string; side: 'CT' | 'T' }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId) || !currentTurn(data)) return;
            if (session.phase !== GamePhase.SidePick || !session.sideVote) return;
            const player = findPlayerById(session, data.playerId);
            if (!player || player.role === 'Spectator' || player.role === 'Admin') return;
            if (player.rosterTeam !== session.sideVote.team) return;
            if (data.side !== 'CT' && data.side !== 'T') return;
            session.sideVote.votes[data.playerId] = data.side;
            broadcastState();
        });

        const abilityActions: AbilitySocketAction[] = [
            'ABILITY_BAN_UPDATE', 'ABILITY_BAN_CONFIRM', 'ABILITY_PICK_UPDATE', 'ABILITY_PICK_CONFIRM',
        ];
        for (const action of abilityActions) socket.on(WsEvents[action], (data: unknown) => {
            if (!currentTurn(data as { playerTurn?: unknown })) return;
            const session = getSession();
            const actor = findPlayerById(session, String(socket.data.playerId || ''));
            const result = applyAbilityBpAction(session, actor, action, data);
            if (!result.ok) {
                emitAbilityRuleFailure(result);
                if (result.code === 'ABILITY_SELECTION_CHANGED')
                    socket.emit(WsEvents.GAME_STATE, sanitizeGameStateForViewer(session, actor?.playerId));
                return;
            }
            broadcastState();
            if (action === 'ABILITY_BAN_CONFIRM') finishAbilityBanIfOnlinePlayersReady();
            if (action === 'ABILITY_PICK_CONFIRM' && session.abilityDraftState && shouldFinishAbilityDraftBatchEarly(session.abilityDraftState))
                finishAbilityDraftBatch('manual');
        });
        socket.on('MATCH_RUNTIME_PLAYER_READY', (data: { playerId?: string } = {}) => {
            const playerId = data?.playerId;
            if (!playerId || !isAuthenticatedActor(playerId)) return;
            const session = getSession();
            const player = findPlayerById(session, playerId);
            if (!player || player.role === 'Admin' || player.role === 'Spectator'
                || (player.rosterTeam !== 'A' && player.rosterTeam !== 'B')) return;
            const runtime = session.matchRuntime;
            if (!runtime || !['staging', 'warmup', 'readyCheck'].includes(runtime.stage)) {
                socket.emit(WsEvents.NOTIFICATION, { message: '当前阶段不能确认比赛准备。' });
                return;
            }
            if (!/^7656119[0-9]{10}$/.test(player.steamId || '')) {
                socket.emit(WsEvents.NOTIFICATION, { message: '请先绑定 CS 游戏身份，再确认准备。' });
                return;
            }
            if (!player.identityId ||
                !canConfirmSeat(session, player, lobbyIdentityService.getIdentity(player.identityId))) {
                socket.emit(WsEvents.NOTIFICATION, { message: '请先用本场参赛账号进服，并加入指定队伍。' });
                return;
            }
            if (!canConfirmUndercoverReady(session, player)) {
                socket.emit(WsEvents.NOTIFICATION, { message: '请等待身份发放，并确认你的卧底任务。' });
                return;
            }
            const queued = enqueueMatchRuntimeCommand(session, 'set_ready_from_web', {
                steamId: player.steamId,
                ready: true,
            });
            socket.emit(WsEvents.NOTIFICATION, {
                message: queued ? '已提交准备，等待游戏服务器确认。' : '比赛服务器暂不可用，请稍后再试。',
            });
        });

        socket.on('PLAYER_READY', (data: { playerId: string }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId)) return;
            if (session.phase !== GamePhase.PreGameSetup) return;
            const player = findPlayerById(session, data.playerId);
            if (!player || player.role === 'Admin' || player.role === 'Spectator') return;
            if (isUndercoverModeEnabled() && session.rolesReleased && player.gameRole === 'Undercover') {
                socket.emit(WsEvents.NOTIFICATION, { message: '卧底需要先确认任务表，再完成准备。' });
                return;
            }
            if (player.isReady) return;
            player.isReady = true;
            broadcastState();
            if (getGamePlayers(session).every(p => p.isReady)) {
                notifyMessage(isUndercoverModeEnabled() && !session.rolesReleased
                    ? '所有参赛玩家已准备，等待管理员分配并发放身份。'
                    : '所有参赛玩家已准备，管理员可以进入正式比赛。');
            }
        });

        socket.on(WsEvents.UNDERCOVER_TASK_ACK, (data: { playerId: string; expectedStage?: string; playerTurn?: unknown }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId)) return;
            if (session.phase !== GamePhase.PreGameSetup || !session.rolesReleased || !isUndercoverModeEnabled()) return;
            const player = findPlayerById(session, data.playerId);
            if (!player || player.role === 'Admin' || player.role === 'Spectator' || player.gameRole !== 'Undercover') return;
            if (socket.data.playerId !== player.playerId) return;

            if (!player.taskGrid || !currentTurn(data)) return;
            if (data.expectedStage !== undefined && data.expectedStage !== (player.undercoverTaskAckStage ?? 'none')) {
                sendPrivateData(socket.id, player.playerId);
                return;
            }
            if (player.undercoverTaskAckStage === 'read') return;
            if (player.undercoverTaskAckStage === 'received') {
                player.undercoverTaskAckStage = 'read';
                player.isReady = true;
            } else {
                player.undercoverTaskAckStage = 'received';
                player.isReady = false;
            }

            broadcastState();
            if (getReadinessBlockers().length === 0) {
                notifyMessage('所有参赛玩家已准备，管理员可以进入正式比赛。');
            }
        });

        socket.on(WsEvents.TASK_ACTION, (data: { playerId: string; action: string; cellId: string; nValue?: number }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId)) return;
            const player = findPlayerById(session, data.playerId);
            if (!player || !player.taskGrid) return;
            if (!isUndercoverModeEnabled() || !session.rolesReleased || session.phase !== GamePhase.LiveGame
                || player.gameRole !== 'Undercover') return;
            let cell = player.taskGrid[data.cellId];
            if (!cell) return;
            const before = snapshotTaskCellForLog(cell);
            const round = Math.max(0, Number(session.liveGameData?.currentRound || 0));

            switch (data.action) {
                case 'MARK_COMPLETE':
                    if (cell.status === 'Abandoned' || cell.status === 'Complete' || cell.nType !== 'none') return;
                    cell.status = 'Complete';
                    cell.completedRound = session.liveGameData?.currentRound || undefined;
                    if (!cell.borderHistory) cell.borderHistory = [];
                    if (!cell.borderHistory.includes('green')) cell.borderHistory.push('green');
                    break;
                case 'UNDO_COMPLETE':
                    if (cell.status === 'Abandoned' || cell.isReplaced) return;
                    cell.status = 'Incomplete';
                    if (cell.borderHistory) cell.borderHistory = cell.borderHistory.filter(c => c !== 'green' && c !== 'orange');
                    cell.nValue = 0;
                    delete cell.completedRound;
                    cell.progressRounds = [];
                    break;
                case 'ABANDON':
                    if (cell.status === 'Complete' || cell.status === 'Abandoned') return;
                    player.abandonCount = player.abandonCount || 0;
                    if (player.abandonCount >= 1) return;
                    cell.status = 'Abandoned';
                    player.abandonCount++;
                    break;
                case 'REQUEST_HINT':
                    if (cell.status === 'Complete' || cell.status === 'Abandoned' || cell.isHintUsed || !String(cell.hint || '').trim()) return;
                    cell.isHintUsed = true;
                    if (cell.borderHistory) cell.borderHistory = cell.borderHistory.filter(color => color !== 'blue');
                    break;
                case 'REPLACE': {
                    if (cell.status === 'Complete' || cell.status === 'Abandoned') return;
                    player.replaceCount = player.replaceCount || 0;
                    if (player.replaceCount >= 1) return;
                    const repTask = session.taskTemplate?.replacementTask;
                    if (!repTask || cell.level > repTask.level) {
                        socket.emit(WsEvents.NOTIFICATION, { message: '目标任务等级过高，无法替换' });
                        return;
                    }
                    cell = {
                        cellId: data.cellId,
                        description: repTask.description,
                        hint: String(repTask.hint || ''),
                        level: repTask.level,
                        levelLabel: String(repTask.level),
                        type: 'custom',
                        status: 'Incomplete',
                        nType: 'none',
                        nValue: 0,
                        isHintUsed: false,
                        isReplaced: true,
                        borderHistory: ['purple'],
                    };
                    player.taskGrid[data.cellId] = cell;
                    player.replaceCount++;
                    break;
                }
                case 'N_ADD':
                case 'N_SUB':
                case 'N_SET': {
                    if (cell.nType === 'none' || cell.status === 'Abandoned' || cell.status === 'Complete') return;
                    let newVal = cell.nValue || 0;
                    if (data.action === 'N_ADD') newVal++;
                    if (data.action === 'N_SUB') newVal--;
                    if (data.action === 'N_SET' && data.nValue !== undefined) newVal = data.nValue;
                    if (newVal < 0) newVal = 0;
                    if (cell.nMax && newVal > cell.nMax) newVal = cell.nMax;
                    cell.nValue = newVal;
                    if (!cell.borderHistory) cell.borderHistory = [];
                    cell.borderHistory = cell.borderHistory.filter(c => c !== 'green' && c !== 'orange');
                    if (cell.nValue > 0 && cell.nValue === cell.nMax) {
                        cell.status = 'Complete';
                        cell.completedRound = session.liveGameData?.currentRound || undefined;
                        cell.borderHistory.push('green');
                    } else if (cell.nValue > 0 && cell.nValue < (cell.nMax || 99)) {
                        cell.status = 'Incomplete';
                        delete cell.completedRound;
                        if (!cell.progressRounds) cell.progressRounds = [];
                        const currentRound = session.liveGameData?.currentRound || 0;
                        if (currentRound > 0 && !cell.progressRounds.includes(currentRound)) cell.progressRounds.push(currentRound);
                        cell.borderHistory.push('orange');
                    } else {
                        cell.status = 'Incomplete';
                        delete cell.completedRound;
                        cell.progressRounds = [];
                    }
                    break;
                }
            }
            appendTaskActionLog(player, cell, data.cellId, data.action, before, round);
            sendPrivateData(socket.id, player.playerId);
            broadcastState();
        });

        socket.on('ACCUSE', (data: { playerId: string; targetId: string; type: 'own' | 'enemy' }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId)) return;
            if (!isUndercoverModeEnabled() || session.phase !== GamePhase.PostGameAccusation) return;
            const accuser = findPlayerById(session, data.playerId);
            const target = findPlayerById(session, data.targetId);
            if (!accuser || accuser.role === 'Spectator' || accuser.role === 'Admin') return;
            if (!target || target.role === 'Spectator' || target.role === 'Admin') return;
            if (data.type !== 'own' && data.type !== 'enemy') return;
            if (accuser.playerId === target.playerId) return;
            if (!accuser.rosterTeam || !target.rosterTeam) return;
            if (data.type === 'own' && accuser.rosterTeam !== target.rosterTeam) return;
            if (data.type === 'enemy' && accuser.rosterTeam === target.rosterTeam) return;
            if (!session.accusations[data.playerId]) session.accusations[data.playerId] = { own: null, enemy: null };
            if (session.accusations[data.playerId][data.type]) return;
            session.accusations[data.playerId][data.type] = data.targetId;
            broadcastState();
            if (getGamePlayers(session).filter(player => player.isOnline !== false).every(p => {
                const a = session.accusations[p.playerId];
                return a && a.own && a.enemy;
            })) {
                advancePhase(GamePhase.PostGameAccusation, GamePhase.Scoreboard);
            }
        });

        socket.on('PLAYER_QUIT', async (data: { playerId: string; playerTurn?: unknown }) => {
            const session = getSession();
            if (!isAuthenticatedActor(data.playerId) || !currentTurn(data)) return;
            const player = findPlayerById(session, data.playerId);
            if (!player) return;
            if (session.phase !== GamePhase.Lobby) {
                socket.emit(WsEvents.NOTIFICATION, { message: '只有在大厅阶段才能退出' });
                return;
            }
            const membershipId = player.membershipId;
            const canLeave = () => getSession() === session && session.phase === GamePhase.Lobby
                && session.players[player.playerId] === player && player.membershipId === membershipId;
            if (membershipId) {
                try {
                    const left = await lobbyIdentityService.leaveMembership(membershipId, canLeave);
                    if (!left || !canLeave()) {
                        socket.emit(WsEvents.NOTIFICATION, { message: '比赛或席位已变化，请刷新房间状态。' });
                        return;
                    }
                } catch {
                    socket.emit(WsEvents.NOTIFICATION, { message: '暂时无法退出，席位已保留，请重试。' });
                    return;
                }
            }
            removeMatchSeat(session, player);
            for (const peer of io.sockets.sockets.values()) {
                if (peer.data.playerId !== player.playerId) continue;
                peer.leave(player.playerId);
                peer.data.playerId = null;
                peer.data.desktopHost = false;
                peer.emit(WsEvents.LOGIN_RESPONSE, { success: false, message: '你已退出游戏' });
                peer.emit('PLAYER_CENTER_MATCH_ENDED', { message: '你已退出本场比赛。' });
            }
            broadcastState();
            persistSessionNow?.();
        });

        socket.on('disconnect', () => {
            const session = getSession();
            const playerId = socket.data?.playerId;
            const player = playerId ? findPlayerById(session, playerId) : undefined;
            if (player) {
                player.isOnline = [...io.sockets.sockets.values()].some((candidate) =>
                    candidate.id !== socket.id && candidate.data?.playerId === playerId,
                );
            }
            finishAbilityBanIfOnlinePlayersReady();
            console.log(`客户端断开: ${socket.id}`);
            broadcastState();
        });
    });

    return { terminateCurrentGameAndKickAll };
}
