// session-manager.ts
import { v4 as uuidv4 } from 'uuid';
import { GameSession, GamePhase, Player, RosterTeam } from './types';
import { DEFAULT_GAME_MODE_WARMUP_SECONDS } from './game-mode';
import { getDefaultTaskTemplate } from './task-system';
import { DUEL_DEFAULT_MAP, DUEL_DEFAULT_ROUND_TIME_MINUTES, DUEL_DEFAULT_UTILITY_MODE, DUEL_DEFAULT_WORKSHOP_ID, getDefaultDuelRounds } from './duel-config';

let gameSession: GameSession;

export const createInitialSession = (): GameSession => {
    const mapPool = ['Dust II', 'Inferno', 'Mirage', 'Ancient', 'Anubis', 'Nuke', 'Overpass', 'Cache', 'Train'];
    const baseOrder: RosterTeam[] = ['A', 'B'];
    const banSequence: RosterTeam[] = [];
    while (banSequence.length < mapPool.length - 1) { banSequence.push(...baseOrder); }
    banSequence.length = mapPool.length - 1;

    return {
        sessionId: uuidv4(),
        phase: GamePhase.Lobby,
        matchId: uuidv4(),
        matchOptions: {
            gameModeId: 'competitive',
            gameModeWarmupSeconds: DEFAULT_GAME_MODE_WARMUP_SECONDS,
            gameModeCvarOverrides: {},
            matchMode: 'competitive',
            matchController: 'caoren',
            matchRuntimeEnabled: false,
            teamAName: 'A队',
            teamBName: 'B队',
            abilityModeEnabled: false,
            abilityBanCountPerTeam: 1,
            abilityBanSeconds: 45,
            abilityDraftBatchSeconds: 30,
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
        },
        players: {},
        playerOrder: [],
        teams: {
            A: { name: 'A', players: [] },
            B: { name: 'B', players: [] },
        },
        captains: { A: null, B: null },
        rollValues: { A: null, B: null },
        draftOrder: [],
        draftOriginalOrder: [],
        draftIndex: 0,
        draftCaptainsActive: false,
        mapPool: mapPool,
        bannedMaps: [],
        selectedMap: null,
        currentBanTeam: null,
        banSequence: banSequence,
        sidePickTeam: 'A',
        selectedSide: null,
        undercoverCount: 1,
        detectiveCount: 0,
        rolesReleased: false,
        taskTemplate: getDefaultTaskTemplate(),
        questionsUsed: 0,
        currentQuestion: null,
        questionAnswer: null,
        secondQuestionAnswered: false,
        accusations: {},
        timerEndAt: null,
        timerPhase: null,
        adminLock: { holderId: null, acquiredAt: null },
        liveGameData: undefined,
        rollTimeout: undefined as any,
        createdAt: Date.now(),
        autoClearMinutes: 15,
    };
};

// Initialize the session on module load.
gameSession = createInitialSession();

export const getSession = (): GameSession => gameSession;

export const setSession = (session: GameSession): void => {
    gameSession = session;
};

// Create a new room and reset all in-memory state.
export const resetSessionWithPlayers = (reason?: string): GameSession => {
    const oldPlayers = gameSession.players;
    const oldOrder = gameSession.playerOrder;
    const newSession = createInitialSession();
    newSession.players = {};
    newSession.playerOrder = [];
    for (const playerId of oldOrder) {
        const old = oldPlayers[playerId];
        if (!old) continue;
        const resetPlayer: Player = {
            playerId: old.playerId,
            name: old.name,
            role: old.role,
            steamId: old.steamId,
            identityId: old.identityId,
            identityLevel: old.identityLevel,
            confirmationState: old.identityLevel === 'longTerm' ? 'pending' : old.confirmationState,
            confirmationReason: old.identityLevel === 'longTerm' ? undefined : old.confirmationReason,
            bindCode: old.bindCode || Math.floor(1000 + Math.random() * 9000).toString(),
            isReady: false,
        };
        newSession.players[playerId] = resetPlayer;
        newSession.playerOrder.push(playerId);
    }
    gameSession = newSession;
    return gameSession;
};

export const resetSessionWithAdmins = (): GameSession => {
    const oldSession = gameSession;
    const newSession = createInitialSession();
    for (const playerId of oldSession.playerOrder) {
        const old = oldSession.players[playerId];
        if (!old || old.role !== 'Admin' || !old.identityId) continue;
        newSession.players[playerId] = {
            playerId,
            name: old.name,
            identityId: old.identityId,
            steamId: old.steamId,
            role: 'Admin',
            bindCode: old.bindCode || Math.floor(1000 + Math.random() * 9000).toString(),
            isReady: false,
            isOnline: old.isOnline,
        };
        newSession.playerOrder.push(playerId);
    }
    gameSession = newSession;
    return gameSession;
};

// Full reset used by forced termination and room cleanup.
export const terminateAndClear = (): GameSession => {
    gameSession = createInitialSession();
    return gameSession;
};
