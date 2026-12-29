import { configuredSite } from './identity/linked-site';
import { registerLinkedSignup } from './identity/registration-relay';
import { restoreRoomNames } from './identity/room-names';
import type { TLSSocket } from 'node:tls';
import { isLoopbackAddress, isSocketAuthTransportSecure } from './identity/auth-core';
// server.ts
import { createServer } from 'http';
import path from 'node:path';
import express from 'express';
import { registerSourcePage } from './source-page';
import { Server as SocketIOServer } from 'socket.io';
import {
    GamePhase,
    WsEvents,
} from './types';
import { getSession } from './session-manager';
import { restoreSessionSnapshot, saveSessionSnapshotNow, scheduleSessionSnapshotSave } from './session-persistence';
import { formalServerLifecycle, pruneFormalArchives } from './formal-server-lifecycle';
import { loadTaskPresets } from './task-preset-store';
import { generateBindCode, sanitizeGameStateForViewer } from './player-utils';
import { desktopRoomAdmins } from './desktop-formal-room';
import { registerMatchAdminSessions } from './routes/match-admin-session';
import { registerGameModeRoutes } from './routes/game-mode-routes';
import {
    LobbyAnnouncement,
    readLobbyAnnouncement,
    registerLobbyAnnouncementRoutes,
} from './routes/lobby-announcement-routes';
import { registerUpdateAnnouncementRoutes } from './routes/update-announcement-routes';
import { registerPluginRoutes } from './plugin-api';
import { PluginStateBroadcastScheduler } from './plugin-broadcast-scheduler';
import { registerSocketHandlers } from './socket-handlers';
import { syncRoomPresence } from './desktop-formal-room';
import { registerGameCodeLogin, v1333ConsumeGameLoginTicket } from './v1333-game-login';
import {
    injectFlowBroadcast,
    injectNotify,
    applyMatchOptions,
    advancePhase,
    finishDraftPick,
    finishMapVote,
    finishSideVote,
    resumeRestoredPregameFlow,
    pollAbilityFlowTimeouts,
} from './game-flow-manager';
import {
    enqueuePluginCommand,
    waitForModeCommand,
} from './plugin-command-queue';
import { enqueueCurrentAbilitySync } from './ability-sync-orchestrator';
import {
    ABILITY_BAN_DEFAULT_SECONDS,
    ABILITY_DRAFT_BATCH_DEFAULT_SECONDS,
} from './game-constants';
import { DUEL_DEFAULT_MAP, DUEL_DEFAULT_ROUND_TIME_MINUTES, DUEL_DEFAULT_UTILITY_MODE, DUEL_DEFAULT_WORKSHOP_ID, getDefaultDuelRounds, normalizeDuelMap, normalizeDuelRoundTimeMinutes, normalizeDuelRounds, normalizeDuelUtilityMode, normalizeDuelWorkshopId } from './duel-config';
import { registerSteamAuthRoutes } from './identity/steam-auth-routes';
import { registerIdentityAuthRoutes } from './identity/auth-routes';
import { registerBoardPages } from './portal-routes';
import { QuickPlayAccess } from './quick-play';
import { desktopVersion, webPlayersEnabled } from './web-player-access';
import { normalizeUnbalancedRosterOptions } from './unbalanced-roster';
import { DEFAULT_GAME_MODE_WARMUP_SECONDS, GAME_MODE_MANIFESTS, normalizeGameModeId, normalizeGameModeOverrides, modeUsesUndercoverFlow, modeUsesUnbalancedRoster } from './game-mode';
import { gameAvatars } from './game-avatars';
import { initializeIdentityRuntime, identityStore, lobbyIdentityService, playerCenterBootstrapTickets, playerCenterMatchSocketTickets, playerCenterSessionStore } from './identity/identity-runtime';
import { bindPlayerCenterSocketIdentity } from './identity/player-center-socket';
import { attachMembershipToSession, detachMatchMembershipsForScoreboard, removeIdentityFromSession } from './identity/session-integration';
import { registerWeaponPaintsHttpRoutes } from './weaponpaints/http-routes';
import { initializeWeaponPaintsRuntime, weaponPaintsRuntime } from './weaponpaints/runtime';
import { UpdateAnnouncementService } from './update-announcements/update-announcement-service';
import { UpdateAnnouncementStore } from './update-announcements/update-announcement-store';
import { registerUpdateAnnouncementAdminSocketHandlers } from './update-announcements/update-announcement-admin-socket';
import type { PublicUpdateAnnouncement } from './update-announcements/update-announcement-types';
import {
    GAME_INACTIVITY_CHECK_INTERVAL_MS,
    GameInactivityMonitor,
    GameInactivityTracker,
} from './game-inactivity-watchdog';

const app = express();
const quickPlay = new QuickPlayAccess(path.join(path.dirname(identityStore.filePath), 'quick-play.json'));
if (configuredSite) app.use((req, res, next) => {
    if (isLoopbackAddress(req.socket.remoteAddress) && /^\/api\/plugin(?:\/|$)/i.test(req.path) && !req.secure)
        return next();
    if (!req.secure || 'https://' + req.get('host') !== configuredSite.origin ||
        /^\/(?:api\/plugin(?:\/|$)|admin(?:[/.]|$))/i.test(req.path)) return res.sendStatus(404);
    next();
});
if (process.env.TRUST_PROXY === 'loopback') app.set('trust proxy', 'loopback');
app.use((req, res, next) => {
    if (req.secure) return next();
    if (/^\/api\/plugin(?:\/|$)/i.test(req.path)) {
        if (isLoopbackAddress(req.socket.remoteAddress)) return next();
        return res.status(403).json({ success: false, error: 'HTTPS_REQUIRED' });
    }
    if (process.env.NODE_ENV !== 'production' || (req.method === 'GET' && req.path === '/api/public/server-status')) return next();
    // Do not render credential forms or accept account data on a plaintext production site.
    return res.status(403).set('Cache-Control', 'no-store').send('请通过 HTTPS 访问草台杯。');
});
app.use(express.json({ limit: '1mb' }));
// Public downloads still go through the origin and HTTPS checks above.
registerSourcePage(app);
registerBoardPages(app, {
    service: lobbyIdentityService,
    sessions: playerCenterSessionStore,
    pagesDirectory: path.resolve(__dirname, '..', 'pages'),
});
// Keep external thumbnail storage reachable at the same URLs as the desktop image bundle.
if (process.env.WEAPONPAINTS_IMAGE_ROOT) {
    for (const pack of ['base', 'stickers']) {
        app.use('/weaponpaints/' + pack + '/images', express.static(
            path.resolve(process.env.WEAPONPAINTS_IMAGE_ROOT, pack, 'images'), { index: false, redirect: false }));
    }
}
app.use(express.static('public', {
    setHeaders: (res, filePath) => {
        const normalizedFilePath = filePath.replace(/\\/g, '/');
        if (normalizedFilePath.endsWith('.html')) {
            res.setHeader('Content-Type', 'text/html; charset=utf-8');
        }
        if (normalizedFilePath.endsWith('.js')) {
            res.setHeader('Content-Type', 'application/javascript; charset=utf-8');
        }
        if (normalizedFilePath.endsWith('.css')) {
            res.setHeader('Content-Type', 'text/css; charset=utf-8');
        }
        if (normalizedFilePath.endsWith('.json')) {
            res.setHeader('Content-Type', 'application/json; charset=utf-8');
        }
        res.setHeader('Cache-Control', 'no-cache');
    }
}));
// Older catalogs and the desktop cache use the original PNG paths. In web
// distribution packages the same images are stored with a WebP suffix.
app.get(/^\/weaponpaints\/(base|stickers)\/images\/([\w-]+\.(?:png|jpe?g|webp))$/i, (req, res, next) => {
    const images = process.env.WEAPONPAINTS_IMAGE_ROOT || path.resolve('public', 'weaponpaints');
    const root = path.resolve(images, req.params[0], 'images');
    res.sendFile(req.params[1] + '.webp', { root, maxAge: '1d' }, err => {
        if (err && !res.headersSent) next();
    });
});
const httpServer = createServer(app);
const io = new SocketIOServer(httpServer, {
    cors: { origin: configuredSite?.origin ?? '*', methods: ['GET', 'POST'] },
});

io.use(async (socket, next) => {
    if (!webPlayersEnabled() && !desktopVersion(socket.handshake.headers)) return next(new Error('WEB_PLAYERS_PAUSED'));
    const connection = socket.request.socket;
    if (configuredSite && (socket.handshake.headers.origin !== configuredSite.origin ||
        'https://' + socket.handshake.headers.host !== configuredSite.origin)) return next(new Error('DENIED'));
    if (process.env.NODE_ENV === 'production' && !isSocketAuthTransportSecure({
        encrypted: (connection as TLSSocket).encrypted === true,
        trustLoopbackProxy: process.env.TRUST_PROXY === 'loopback',
        remoteAddress: connection.remoteAddress,
        forwardedProtocol: socket.request.headers['x-forwarded-proto'],
    })) return next(new Error('HTTPS_REQUIRED'));
    try {
        const result = await bindPlayerCenterSocketIdentity({
            cookieHeader: socket.handshake.headers.cookie,
            socketData: socket.data,
            sessionStore: playerCenterSessionStore,
            service: lobbyIdentityService,
        });
        if (configuredSite && result !== 'authenticated') return next(new Error('DENIED'));
        socket.data.playerCenterSessionInvalid = result === 'invalid';
        next();
    } catch (error) {
        console.error('[PlayerCenter] Socket 会话认证失败：', error);
        if (configuredSite) return next(new Error('DENIED'));
        socket.data.playerCenterSessionInvalid = true;
        next();
    }
});

const updateAnnouncementStore = new UpdateAnnouncementStore(
    process.env.UPDATE_ANNOUNCEMENT_STORE_PATH
        || path.resolve(__dirname, '..', 'runtime', 'update-announcements.json'),
);
const updateAnnouncementService = new UpdateAnnouncementService(updateAnnouncementStore);

const broadcastUpdateAnnouncements = (announcements: PublicUpdateAnnouncement[]) => {
    io.emit(WsEvents.UPDATE_ANNOUNCEMENTS, { announcements });
};

let scoreboardCleanupSessionId = '';
const gameInactivityTracker = new GameInactivityTracker();

const hasMatchSocket = (playerId: string) => !!io.sockets.adapter.rooms.get(playerId)?.size;
const roomViewerId = (socket: import('socket.io').Socket, room: ReturnType<typeof getSession>) => {
    const seat = room.players[socket.data.playerId];
    if (!seat) return null;
    if (seat.role === 'Admin' && (!seat.identityId || socket.data.playerOnly ||
        !socket.data.desktopHost || !desktopVersion(socket.handshake.headers))) return null;
    if (seat.identityId) {
        const account = lobbyIdentityService.getLoginAccount(seat.identityId);
        if (socket.data.playerCenterSessionInvalid || socket.data.identityId !== seat.identityId || !account?.age14ConfirmedAt || !account.enabled ||
            !playerCenterSessionStore.isBoundSessionCurrent(socket.data.playerCenterSessionId, seat.identityId, account.updatedAt)) return null;
        if (seat.membershipId) {
            const member = lobbyIdentityService.getMembership(seat.membershipId);
            if (member?.sessionId !== room.sessionId || member.leftAt || member.blockedAt) return null;
        }
        if (seat.role === 'Admin' && !desktopRoomAdmins.allows(seat.identityId, lobbyIdentityService)) return null;
    }
    return seat.playerId;
};

const broadcastState = () => {
    const session = getSession();
    syncRoomPresence(session, hasMatchSocket);
    gameInactivityTracker.observe(session);
    for (const socket of io.sockets.sockets.values()) {
        const viewerId = roomViewerId(socket, session);
        socket.emit(WsEvents.GAME_STATE, sanitizeGameStateForViewer(session, viewerId));
    }
    scheduleSessionSnapshotSave();
    if (session.phase === GamePhase.Scoreboard && scoreboardCleanupSessionId !== session.sessionId) {
        scoreboardCleanupSessionId = session.sessionId;
        void finalizeScoreboardMemberships(session).catch((error) => {
            console.error('[PlayerCenter] 结算阶段成员清理失败：', error);
            if (scoreboardCleanupSessionId === session.sessionId) scoreboardCleanupSessionId = '';
        });
    }
};

const pluginStateBroadcastScheduler = new PluginStateBroadcastScheduler(broadcastState, 500);

const notifyMessage = (msg: string) => {
    const room = getSession();
    for (const socket of io.sockets.sockets.values()) {
        if (roomViewerId(socket, room)) socket.emit(WsEvents.NOTIFICATION, { message: msg });
    }
};

const clearSocketMatchPermission = (socket: any, message: string) => {
    const playerId = String(socket.data.playerId || '');
    if (playerId) socket.leave(playerId);
    socket.data.playerId = null;
    socket.data.desktopHost = false;
    socket.emit(WsEvents.LOGIN_RESPONSE, { success: false, resetClient: true, message });
};

const finalizeScoreboardMemberships = async (scoreboardSession: ReturnType<typeof getSession>) => {
    await lobbyIdentityService.leaveSessionMemberships(scoreboardSession.sessionId);
    if (getSession().sessionId !== scoreboardSession.sessionId || scoreboardSession.phase !== GamePhase.Scoreboard) return;
    const detachedPlayerIds = new Set(detachMatchMembershipsForScoreboard(scoreboardSession));
    for (const socket of io.sockets.sockets.values()) {
        if (!detachedPlayerIds.has(String(socket.data.playerId || ''))) continue;
        clearSocketMatchPermission(socket, '本场比赛已结束，你已返回玩家中心。');
        socket.emit('PLAYER_CENTER_MATCH_ENDED', { message: '本场比赛已结束。' });
    }
    saveSessionSnapshotNow();
    broadcastState();
};

const invalidatePlayerCenterSockets = (event: { identityId: string; preserveSessionId?: string; revokedSessionId?: string }) => {
    for (const socket of io.sockets.sockets.values()) {
        if (socket.data.identityId !== event.identityId) continue;
        if (event.preserveSessionId && socket.data.playerCenterSessionId === event.preserveSessionId) continue;
        if (event.revokedSessionId && socket.data.playerCenterSessionId !== event.revokedSessionId) continue;
        clearSocketMatchPermission(socket, '玩家中心会话已失效，比赛权限已清除。');
        delete socket.data.identityId;
        delete socket.data.playerCenterSessionId;
        socket.emit('PLAYER_CENTER_SESSION_INVALID');
    }
};

const detachRemovedAccount = (identityId: string) => {
    const room = getSession();
    removeIdentityFromSession(room, identityId);
    for (const seat of Object.values(room.players)) {
        if (seat.identityId !== identityId) continue;
        if (seat.role === 'Admin') {
            delete room.players[seat.playerId];
            room.playerOrder = room.playerOrder.filter(id => id !== seat.playerId);
        } else {
            // Preserve a locked draft slot and its match-local key while removing account details.
            seat.name = '已注销玩家';
            seat.isOnline = false;
            delete seat.membershipId;
            delete seat.identityId;
            delete seat.steamId;
            delete seat.bindCode;
            delete seat.sessionCode;
        }
    }
    saveSessionSnapshotNow();
    broadcastState();
};

if (configuredSite) registerLinkedSignup(app, configuredSite, lobbyIdentityService);
registerSteamAuthRoutes(app, {
    service: lobbyIdentityService, sessions: playerCenterSessionStore,
    bootstrapTickets: playerCenterBootstrapTickets, webOnly: true,
    publicBaseUrl: process.env.STEAM_BINDING_ORIGIN, proxyUrl: process.env.STEAM_BINDING_PROXY_URL,
});
registerIdentityAuthRoutes(app, {
    consumeGameLoginTicket: v1333ConsumeGameLoginTicket,
    playerCenterMatchSocketTickets,
    onPlayerCenterSessionsRevoked: invalidatePlayerCenterSockets,
    desktopRoomActions: {
        quickPlay,
        hasMatchSocket,
        publish: broadcastState,
        start: (host) => advancePhase(GamePhase.Lobby, GamePhase.CaptainSelection, host.name, host.playerId),
        changeMode: (modeId, cvarOverrides, settings) => lobbyModes.select({ gameModeId: modeId, cvarOverrides, ...settings }),
        warmup: modeId => lobbyModes.start({ gameModeId: modeId }),
        modeBusy: () => lobbyModes.isPending(),
    },
    onDesktopAuthAudit: (event) => {
        // 不记录 Bearer、完整 SteamID 或 Cookie；HTTP 风险由 transport 字段明确保留。
        console.info('[DesktopAuthAudit]', JSON.stringify(event));
    },
    onPlayerCenterMatchJoined: (membership) => {
        const player = attachMembershipToSession(getSession(), membership);
        if (!player.bindCode) player.bindCode = generateBindCode();
        broadcastState();
        saveSessionSnapshotNow();
    },
    onAccountErased: detachRemovedAccount,
    onPlayerCenterMatchLeft: (identityId, membershipId) => {
        const room = getSession();
        const seat = Object.values(room.players).find(player => player.role !== 'Admin' &&
            player.identityId === identityId && player.membershipId === membershipId);
        if (!seat || !removeIdentityFromSession(room, identityId)) return;
        for (const socket of io.sockets.sockets.values()) {
            if (socket.data.identityId !== identityId || socket.data.playerId !== seat.playerId) continue;
            clearSocketMatchPermission(socket, '你已退出本场比赛，玩家中心账号仍保持登录。');
            socket.emit('PLAYER_CENTER_MATCH_ENDED', { message: '你已退出本场比赛。' });
        }
        broadcastState();
        saveSessionSnapshotNow();
    },
});

const broadcastAnnouncement = (announcement: LobbyAnnouncement) => {
    io.emit(WsEvents.LOBBY_ANNOUNCEMENT, { announcement });
};

injectFlowBroadcast(broadcastState);
injectNotify(notifyMessage);
const resumeRestoredRoom = () => {
    resumeRestoredPregameFlow();
    const restoredSession = getSession();
    if (restoredSession.phase === GamePhase.PreGameSetup
        && restoredSession.matchOptions.matchMode !== 'duel'
        && restoredSession.matchOptions.abilityModeEnabled === true
        && restoredSession.abilitySyncState?.status !== 'disabled') {
        try {
            enqueueCurrentAbilitySync(restoredSession);
        } catch (error) {
            console.error('[AbilitySync] 恢复同步队列失败：', error);
        }
    }
};

const ensureMatchOptions = () => {
    const session = getSession();
    if (!session.matchOptions) {
        session.matchOptions = {
            gameModeId: 'competitive',
            gameModeWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
            gameModeCvarOverrides: {},
            matchMode: 'competitive',
            matchController: 'caoren',
            undercoverModeEnabled: false,
            caorenModifiersEnabled: false,
            duelMap: DUEL_DEFAULT_MAP,
            duelMapWorkshopId: DUEL_DEFAULT_WORKSHOP_ID,
            duelRoundTimeMinutes: DUEL_DEFAULT_ROUND_TIME_MINUTES,
            duelRounds: getDefaultDuelRounds(),
            duelUtilityMode: DUEL_DEFAULT_UTILITY_MODE,
            unbalancedModeEnabled: false,
            unbalancedTeamASize: 3,
            unbalancedTeamBSize: 5,
        };
    }
    const gameModeId = normalizeGameModeId(session.matchOptions.gameModeId, session.matchOptions);
    const gameModeManifest = GAME_MODE_MANIFESTS[gameModeId];
    session.matchOptions.gameModeId = gameModeId;
    session.matchOptions.gameModeWarmupSeconds = Math.max(1, Math.min(300, Math.floor(Number(session.matchOptions.gameModeWarmupSeconds || gameModeManifest.defaultWarmupSeconds))));
    session.matchOptions.gameModeCvarOverrides = normalizeGameModeOverrides(gameModeId, session.matchOptions.gameModeCvarOverrides);
    session.matchOptions.matchMode = session.matchOptions.matchMode === 'duel' ? 'duel' : 'competitive';
    const restoredCaorenRuntime = session.matchOptions.matchRuntimeEnabled === true
        && ['competitive','ability'].includes(gameModeId)
        && session.matchOptions.matchMode !== 'duel'
        && session.matchOptions.matchController === 'caoren';
    session.matchOptions.matchController = 'caoren';
    session.matchOptions.matchRuntimeEnabled = restoredCaorenRuntime;
    session.matchOptions.abilityModeEnabled = session.matchOptions.matchMode === 'duel'
        ? false
        : session.matchOptions.abilityModeEnabled === true;
    const abilityBanCount = Number(session.matchOptions.abilityBanCountPerTeam);
    session.matchOptions.abilityBanCountPerTeam = Number.isFinite(abilityBanCount)
        ? Math.max(0, Math.floor(abilityBanCount))
        : 1;
    const abilityBanSeconds = Number(session.matchOptions.abilityBanSeconds);
    session.matchOptions.abilityBanSeconds = Number.isFinite(abilityBanSeconds)
        ? Math.max(1, Math.floor(abilityBanSeconds))
        : ABILITY_BAN_DEFAULT_SECONDS;
    const abilityDraftBatchSeconds = Number(session.matchOptions.abilityDraftBatchSeconds);
    session.matchOptions.abilityDraftBatchSeconds = Number.isFinite(abilityDraftBatchSeconds)
        ? Math.max(1, Math.floor(abilityDraftBatchSeconds))
        : ABILITY_DRAFT_BATCH_DEFAULT_SECONDS;
    session.matchOptions.undercoverModeEnabled = session.matchOptions.matchMode === 'duel' ? false : modeUsesUndercoverFlow(gameModeId);
    session.matchOptions.caorenModifiersEnabled = false;
    session.matchOptions.unbalancedModeEnabled = modeUsesUnbalancedRoster(gameModeId);
    session.matchOptions.duelMap = normalizeDuelMap(session.matchOptions.duelMap);
    session.matchOptions.duelMapWorkshopId = normalizeDuelWorkshopId(session.matchOptions.duelMapWorkshopId) || DUEL_DEFAULT_WORKSHOP_ID;
    session.matchOptions.duelRoundTimeMinutes = normalizeDuelRoundTimeMinutes(session.matchOptions.duelRoundTimeMinutes);
    session.matchOptions.duelRounds = normalizeDuelRounds(session.matchOptions.duelRounds);
    session.matchOptions.duelUtilityMode = normalizeDuelUtilityMode(session.matchOptions.duelUtilityMode);
    Object.assign(session.matchOptions, normalizeUnbalancedRosterOptions(session.matchOptions));
    return session.matchOptions;
};

// Recheck the live account and room seat before every socket action.
io.on('connection', socket => {
    socket.use((_packet, next) => {
        if (socket.data.playerId && !roomViewerId(socket, getSession())) {
            clearSocketMatchPermission(socket, '房间会话已失效，请重新进入。');
            return;
        }
        next();
    });
});

const isMatchAdmin = registerMatchAdminSessions(io, getSession, (identityId, centerSessionId) => {
    const account = lobbyIdentityService.getLoginAccount(identityId);
    return !!account?.enabled && playerCenterSessionStore.isBoundSessionCurrent(centerSessionId, identityId, account.updatedAt) &&
        desktopRoomAdmins.allows(identityId, lobbyIdentityService);
});

const lobbyModes = registerGameModeRoutes(app, {
    waitForModeCommand,
    getRoom: getSession,
    isMatchAdmin,
    getPhase: () => getSession().phase,
    getAvailableGameModes: () => getSession().availableGameModes,
    getCurrentMap: () => {
        const live = getSession().liveGameData;
        return live?.serverActivity?.mapName ?? live?.mapName;
    },
    getMatchOptions: () => getSession().matchOptions,
    ensureMatchOptions,
    applyMatchOptions,
    enqueuePluginCommand,
    notify: notifyMessage,
    broadcastState,
});

registerLobbyAnnouncementRoutes(app, {
    isMatchAdmin,
    notify: notifyMessage,
    broadcastAnnouncement,
});

registerUpdateAnnouncementRoutes(app, {
    isMatchAdmin,
    service: updateAnnouncementService,
    broadcastPublic: broadcastUpdateAnnouncements,
});

registerUpdateAnnouncementAdminSocketHandlers({
    io,
    service: updateAnnouncementService,
    getSession,
    broadcastPublic: broadcastUpdateAnnouncements,
});

registerPluginRoutes(app, {
    broadcastState,
    requestStateBroadcast: () => pluginStateBroadcastScheduler.request(),
    flushStateBroadcast: () => pluginStateBroadcastScheduler.flush(),
    notifyMessage,
});

registerWeaponPaintsHttpRoutes(app);

const socketHandlers = registerSocketHandlers(io, {
    modeBusy: () => lobbyModes.isPending(),
    hasMatchSocket,
    broadcastState,
    notifyMessage,
    persistSessionNow: saveSessionSnapshotNow,
});

const gameInactivityMonitor = new GameInactivityMonitor(
    gameInactivityTracker,
    getSession,
    socketHandlers.terminateCurrentGameAndKickAll,
    scheduleSessionSnapshotSave,
);

const checkInactivity = () => {
    void gameInactivityMonitor.tick().catch((error) => {
        console.error('[GameInactivity] 自动结束无操作比赛失败：', error);
    });
};

io.on('connection', (socket) => {
    if (socket.data.playerCenterSessionInvalid) socket.emit('PLAYER_CENTER_SESSION_INVALID');
    socket.emit(WsEvents.LOBBY_ANNOUNCEMENT, { announcement: readLobbyAnnouncement() });
    if (updateAnnouncementService.isAvailable()) {
        socket.emit(WsEvents.UPDATE_ANNOUNCEMENTS, {
            announcements: updateAnnouncementService.listPublic(),
        });
    }
});

registerGameCodeLogin(app, { quickPlay });

const pollPhaseDeadlines = () => {
    const session = getSession();
    const now = Date.now();
    if (session.phase === GamePhase.PlayerDraft && session.draftPickTimeoutAt && now > session.draftPickTimeoutAt) {
        finishDraftPick('timeout');
    }
    if (session.phase === GamePhase.MapBan && session.mapVote && now > session.mapVote.timeoutAt) {
        finishMapVote('timeout');
    }
    if (session.phase === GamePhase.SidePick && session.sideVote && now > session.sideVote.timeoutAt) {
        finishSideVote('timeout');
    }
    pollAbilityFlowTimeouts(now);
};

const enforceRetention = () => {
    void pruneFormalArchives().catch(() => console.warn('[Retention] 正式比赛归档清理失败。'));
    void weaponPaintsRuntime.pruneExpiredAudit().catch(() => console.warn('[Retention] 换肤审计清理失败。'));
};

const PORT = process.env.PORT || 3000;
Promise.all([
    initializeIdentityRuntime().then(() => gameAvatars.initialize(lobbyIdentityService.avatarIdentities())),
    initializeWeaponPaintsRuntime(),
    updateAnnouncementService.initialize(),
])
    .then(async () => {
        const restored = restoreSessionSnapshot();
        try { loadTaskPresets(); }
        catch (error) { console.warn('[TaskPresetStore] 预设暂不可用，打开列表时将重试。', error); }
        const namesChanged = restored && await restoreRoomNames(getSession(), identityStore);
        const host = process.env.WEB_BIND_HOST || '127.0.0.1';
        // An instance that failed to start must never advance or save the room.
        httpServer.listen({ port: Number(PORT), host }, () => {
            configuredSite?.start(identityStore, playerCenterSessionStore, {
                revoke: invalidatePlayerCenterSockets, erase: detachRemovedAccount,
            });
            if (restored) resumeRestoredRoom();
            if (namesChanged) saveSessionSnapshotNow();
            setInterval(checkInactivity, GAME_INACTIVITY_CHECK_INTERVAL_MS);
            setInterval(pollPhaseDeadlines, 1000);
            setInterval(() => formalServerLifecycle.poll(getSession(), broadcastState), 2500);
            enforceRetention();
            setInterval(enforceRetention, 24 * 60 * 60 * 1000).unref();
            console.log(`草台杯指挥台已启动: http://${host}:${PORT}`);
        });
    })
    .catch((error) => {
        console.error('[Startup] 核心服务初始化失败，服务未启动：', error);
        process.exitCode = 1;
    });
