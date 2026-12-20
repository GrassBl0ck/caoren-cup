import { publicMatchStats } from './match-stat-fields';
import { settlesPersonalStats } from './game-mode';
// player-utils.ts
import { formalServerLifecycle } from './formal-server-lifecycle';
import {
    AbilityBanState,
    AbilityDraftState,
    GamePhase,
    GameSession,
    Player,
    Team,
    RosterTeam,
} from './types';
import { getFlowUndoStatus } from './flow-undo-manager';
import { getAbilityCatalog } from './ability-catalog';
import { getAbilityPhaseOnePublicPolicy } from './ability-phase-one-policy';

// ========== Player utilities ==========
export const findPlayerById = (session: GameSession, id: string): Player | undefined =>
    session.players[id];

export const generateBindCode = (): string =>
    Math.floor(1000 + Math.random() * 9000).toString();

export const normalizeLoginText = (value: unknown): string => String(value || '').trim();

export const findPlayerByBindCode = (session: GameSession, bindCode: unknown): Player | undefined => {
    const code = normalizeLoginText(bindCode);
    if (!code) return undefined;
    return Object.values(session.players).find(p => p.bindCode === code);
};

export const findPlayerByName = (session: GameSession, name: unknown): Player | undefined => {
    const normalized = normalizeLoginText(name);
    if (!normalized) return undefined;
    return Object.values(session.players).find(p => p.name === normalized);
};

export const getGamePlayers = (session: GameSession): Player[] =>
    Object.values(session.players).filter(p => p.role !== 'Spectator' && p.role !== 'Admin');

export const getDuelParticipants = (session: GameSession): Player[] =>
    getGamePlayers(session).filter(p => p.rosterTeam === 'A' || p.rosterTeam === 'B');

// Keep this helper session-scoped so callers do not read stale global state.
export const hasAnyDetective = (session: GameSession): boolean =>
    Object.values(session.players).some(p => p.gameRole === 'Detective' && p.role !== 'Spectator' && p.role !== 'Admin');

// Player queries
export const getTeamPlayers = (session: GameSession, team: RosterTeam): Player[] =>
    getGamePlayers(session).filter(p => p.rosterTeam === team || session.teams[team].players.includes(p.playerId));

// ========== Steam ID / team normalization ==========
export const normalizeSteamId = (steamId: unknown): string => String(steamId || '').replace(/[^0-9]/g, '');

export const findPlayerBySteamId = (session: GameSession, steamId: unknown): Player | undefined => {
    const normalized = normalizeSteamId(steamId);
    if (!normalized) return undefined;
    return getGamePlayers(session).find(p => normalizeSteamId(p.steamId) === normalized);
};

export const normalizeTeam = (team: unknown): Team | undefined => {
    const value = String(team || '').toUpperCase();
    if (value === 'CT' || value === 'COUNTERTERRORIST' || value === 'COUNTER_TERRORIST' || value === '3') return 'CT';
    if (value === 'T' || value === 'TERRORIST' || value === '2') return 'T';
    return undefined;
};

export const otherRosterTeam = (team: RosterTeam): RosterTeam => team === 'A' ? 'B' : 'A';
export const oppositeSide = (side: Team): Team => side === 'CT' ? 'T' : 'CT';

// ========== Permissions / public state helpers ==========
export const shouldRevealRoleToViewer = (viewer: Player | undefined, target: Player, rolesReleased: boolean): boolean => {
    if (!target.gameRole) return false;
    if (viewer?.role === 'Admin') return true;
    if (viewer?.playerId === target.playerId && rolesReleased) return true;
    return false;
};

export const shouldRevealTaskGridToViewer = (viewer: Player | undefined, target: Player, rolesReleased: boolean): boolean => {
    if (!target.taskGrid) return false;
    if (viewer?.role === 'Admin') return true;
    if (viewer?.playerId === target.playerId && rolesReleased) return true;
    return false;
};

export const shouldRevealTaskActionLogToViewer = (viewer: Player | undefined, target: Player, rolesReleased: boolean): boolean => {
    if (!target.taskActionLog) return false;
    if (viewer?.role === 'Admin') return true;
    if (viewer?.playerId === target.playerId && rolesReleased) return true;
    return false;
};

const viewerRosterTeam = (viewer: Player | undefined): RosterTeam | undefined => (
    viewer?.role === 'Player' && (viewer.rosterTeam === 'A' || viewer.rosterTeam === 'B')
        ? viewer.rosterTeam
        : undefined
);

const sanitizeAbilityBanState = (
    session: GameSession,
    viewer: Player | undefined,
): AbilityBanState | undefined => {
    const state = session.abilityBanState;
    if (!state || session.phase !== GamePhase.AbilityBan) return undefined;

    const isAdmin = viewer?.role === 'Admin';
    const team = viewerRosterTeam(viewer);
    const visiblePlayerIds = team ? new Set(state.orderedPlayers[team]) : new Set<string>();
    const selections: AbilityBanState['selections'] = {};
    for (const [playerId, abilityIds] of Object.entries(state.selections)) {
        if (isAdmin || visiblePlayerIds.has(playerId)) selections[playerId] = [...abilityIds];
    }

    return {
        orderedPlayers: {
            A: [...state.orderedPlayers.A],
            B: [...state.orderedPlayers.B],
        },
        banCountPerTeam: state.banCountPerTeam,
        selections,
        confirmedPlayerIds: state.confirmedPlayerIds.filter((playerId) => (
            isAdmin || visiblePlayerIds.has(playerId)
        )),
        timeoutAt: state.timeoutAt,
    };
};

const sanitizeAbilityDraftState = (
    state: AbilityDraftState | undefined,
    viewer: Player | undefined,
): AbilityDraftState | undefined => {
    if (!state) return undefined;

    const isAdmin = viewer?.role === 'Admin';
    const team = viewerRosterTeam(viewer);
    const batchIndexByPlayerId = new Map<string, number>();
    state.batches.forEach((batch, batchIndex) => {
        batch.playerIds.forEach((playerId) => batchIndexByPlayerId.set(playerId, batchIndex));
    });
    const canSeePlayerChoice = (playerId: string): boolean => {
        if (isAdmin || viewer?.playerId === playerId) return true;
        const batchIndex = batchIndexByPlayerId.get(playerId);
        if (batchIndex === undefined) return false;
        if (batchIndex < state.currentBatchIndex) return true;
        return batchIndex === state.currentBatchIndex && state.batches[batchIndex]?.team === team;
    };

    const choices: AbilityDraftState['choices'] = {};
    for (const [playerId, abilityId] of Object.entries(state.choices)) {
        if (canSeePlayerChoice(playerId)) choices[playerId] = abilityId;
    }

    return {
        batches: state.batches.map((batch) => ({
            team: batch.team,
            playerIds: [...batch.playerIds],
        })),
        currentBatchIndex: state.currentBatchIndex,
        bannedAbilityIds: [...state.bannedAbilityIds],
        choices,
        confirmedPlayerIds: state.confirmedPlayerIds.filter(canSeePlayerChoice),
        assignments: state.assignments
            .filter((assignment) => canSeePlayerChoice(assignment.playerId))
            .map((assignment) => ({
                playerId: assignment.playerId,
                team: assignment.team,
                abilityId: assignment.abilityId,
            })),
        timeoutAt: state.timeoutAt,
        failure: state.failure ? { ...state.failure } : undefined,
    };
};

function publicLiveData(session: GameSession, personalStats: boolean) {
    const live = session.liveGameData;
    if (!live) return;
    const result: Record<string, unknown> = {};
    for (const key of [
        'scoreCT', 'scoreT', 'scoreA', 'scoreB', 'currentRound', 'lastScoredRound', 'pluginConnected',
        'winnerTeam', 'matchFinished', 'winTarget', 'roundLimit', 'halftimeEnabled', 'halftimeRound',
        'mapName', 'duelWaitingForPlayers', 'statsUnavailableReason',
    ]) result[key] = live[key];
    if (session.phase !== GamePhase.Scoreboard) return result;
    result.demoSegments = live.demoSegments;
    if (!personalStats) return result;
    const seats = new Map(Object.values(session.players).filter(p => p.steamId).map(p => [p.steamId, p.playerId]));
    for (const key of ['killMatrix', 'awpKillMatrix', 'openingKillMatrix'] as const) {
        const matrix: Record<string, Record<string, number>> = {};
        for (const [attacker, victims] of Object.entries(live[key] || {})) {
            const attackerSeat = seats.get(attacker);
            if (!attackerSeat) continue;
            const row: Record<string, number> = {};
            for (const [victim, count] of Object.entries(victims)) {
                const victimSeat = seats.get(victim);
                if (victimSeat && Number.isFinite(count)) row[victimSeat] = count;
            }
            matrix[attackerSeat] = row;
        }
        result[key] = matrix;
    }
    return result;
}

export const sanitizeForPublic = (session: GameSession, viewerId?: string | null): any => {
    const viewer = viewerId ? session.players[viewerId] : undefined;
    const revealAllPostgame = !!viewer && session.phase === GamePhase.Scoreboard;
    const s: Record<string, any> = {};
    const personalStats = settlesPersonalStats(session.matchOptions);
    const showStats = session.phase !== GamePhase.Scoreboard || personalStats;
    s.personalStatsEnabled = personalStats;
    for (const key of [
        'sessionId', 'matchId', 'phase', 'desktopFormalRoom', 'matchOptions', 'availableGameModes', 'gameModeRuntime',
        'formalServer', 'abilitySyncState', 'playerOrder', 'teams', 'captains', 'rollValues', 'draftOrder',
        'draftIndex', 'draftCaptainsActive', 'draftPickTimeoutAt', 'mapPool', 'bannedMaps', 'selectedMap', 'currentBanTeam',
        'banSequence', 'mapVote', 'sidePickTeam', 'sideVote', 'selectedSide', 'undercoverCount', 'detectiveCount',
        'rolesReleased', 'timerEndAt', 'timerPhase',
    ]) s[key] = session[key];
    if (session.matchRuntime) {
        const runtime = session.matchRuntime;
        s.matchRuntime = {
            matchId: runtime.matchId, stage: runtime.stage, pauseState: runtime.pauseState,
            scoreA: runtime.scoreA, scoreB: runtime.scoreB, runtimeEpoch: runtime.runtimeEpoch,
            currentRoundKey: runtime.currentRoundKey, warmupEndsAtUnixMs: runtime.warmupEndsAtUnixMs,
            readySeats: runtime.readySeats?.map(({ seatId, confirmed, connected, onExpectedSide }) =>
                ({ seatId, confirmed, connected, onExpectedSide })),
        };
    }
    if (viewer?.role === 'Admin') s.taskTemplate = session.taskTemplate;
    s.accusations = Object.fromEntries(Object.entries(session.accusations || {}).map(([id, vote]) => [
        id, viewer?.role === 'Admin' || id === viewerId || revealAllPostgame ? vote : { own: !!vote.own, enemy: !!vote.enemy },
    ]));
    s.liveGameData = publicLiveData(session, personalStats);
    s.serverNow = Date.now();
    s.formalServerAvailable = formalServerLifecycle.isAvailableFor(session);
    s.abilityCatalog = getAbilityCatalog().map((ability) => ({
        id: ability.id,
        name: ability.name,
        passiveDescription: ability.passiveDescription,
        activeDescription: ability.activeDescription,
        chargeModel: ability.chargeModel,
        catalogVersion: ability.catalogVersion,
        ...(ability.globalUnique ? { globalUnique: true } : {}),
    }));
    s.abilityPhaseOnePolicy = getAbilityPhaseOnePublicPolicy(session);
    s.players = {};
    for (const [id, p] of Object.entries(session.players)) {
        const revealRole = revealAllPostgame || shouldRevealRoleToViewer(viewer, p, session.rolesReleased);
        const revealTaskGrid = revealAllPostgame || shouldRevealTaskGridToViewer(viewer, p, session.rolesReleased);
        const revealTaskActionLog = revealAllPostgame || shouldRevealTaskActionLogToViewer(viewer, p, session.rolesReleased);
        s.players[id] = {
            playerId: p.playerId, name: p.name, role: p.role,
            isTestBot: p.isTestBot === true,
            identityLevel: p.identityLevel,
            confirmationState: p.confirmationState,
            confirmationReason: viewer?.role === 'Admin' || p.playerId === viewerId ? p.confirmationReason : undefined,
            gameRole: revealRole ? p.gameRole : undefined,
            rosterTeam: p.rosterTeam, team: p.team, isReady: p.isReady, lobbyReady: p.lobbyReady, isOnline: p.isOnline,
            undercoverTaskAckStage: revealRole ? p.undercoverTaskAckStage : undefined,
            steamIdBound: !!p.steamId,
            ...(personalStats && { finalScore: p.finalScore, scoreBreakdown: p.scoreBreakdown }),
            ...(showStats && {
                stats: publicMatchStats(p.stats),
                sideStats: p.sideStats && { CT: publicMatchStats(p.sideStats.CT), T: publicMatchStats(p.sideStats.T) },
            }),
            detectiveQuestionCount: revealAllPostgame || viewer?.role === 'Admin' || p.playerId === viewerId ? p.detectiveQuestionCount : undefined,
            taskGrid: revealTaskGrid ? p.taskGrid : undefined,
            taskActionLog: revealTaskActionLog ? p.taskActionLog : undefined,
        };
    }
    s.abilityBanState = sanitizeAbilityBanState(session, viewer);
    s.abilityDraftState = sanitizeAbilityDraftState(session.abilityDraftState, viewer);
    if (session.abilityAssignments) {
        s.abilityAssignments = session.abilityAssignments.map((assignment) => ({
            playerId: assignment.playerId,
            team: assignment.team,
            abilityId: assignment.abilityId,
        }));
    }
    s.duelAdminOnline = Object.values(session.players).some(p => p.role === 'Admin' && p.isOnline);
    return s;
};

// Identifies the turn the player saw, including consecutive picks by the same team.
export function playerTurnKey(room: GameSession): string {
    return JSON.stringify([room.sessionId, room.matchId, room.phase, room.timerEndAt,
        room.draftIndex, room.mapVote?.team, room.mapVote?.timeoutAt, room.mapVote?.banCount,
        room.sideVote?.timeoutAt, room.abilityBanState?.timeoutAt,
        room.abilityDraftState?.currentBatchIndex, room.abilityDraftState?.timeoutAt]);
}

export const sanitizeGameStateForViewer = (session: GameSession, viewerId?: string | null): any => {
    const viewer = viewerId ? session.players[viewerId] : undefined;
    if (!viewer) {
        return {
            matchStatus: session.phase === 'Lobby' ? 'waiting' : session.phase === 'Scoreboard' ? 'ended' : 'started',
        };
    }
    const state = sanitizeForPublic(session, viewerId);
    state.playerTurn = playerTurnKey(session);
    if (viewer?.role === 'Admin') {
        state.flowUndoStatus = getFlowUndoStatus(session, viewer);
    }
    return state;
};

// ========== CSV export helpers ==========
export const toNumber = (value: unknown): number => {
    const n = Number(String(value ?? '').trim());
    return Number.isFinite(n) ? n : 0;
};

export const parseCsvLine = (line: string): string[] => {
    const result: string[] = [];
    let current = '';
    let inQuotes = false;
    for (let i = 0; i < line.length; i++) {
        const ch = line[i];
        const next = line[i + 1];
        if (ch === '"' && inQuotes && next === '"') { current += '"'; i++; continue; }
        if (ch === '"') { inQuotes = !inQuotes; continue; }
        if (ch === ',' && !inQuotes) { result.push(current.trim()); current = ''; continue; }
        current += ch;
    }
    result.push(current.trim());
    return result;
};
