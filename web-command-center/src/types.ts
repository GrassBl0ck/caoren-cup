import type { MatchRuntimeSnapshot, MatchRuntimeRoundStatisticsJournal } from './match-runtime-types';

export enum GamePhase {
    Lobby = 'Lobby',
    CaptainSelection = 'CaptainSelection',
    Roll = 'Roll',
    PlayerDraft = 'PlayerDraft',
    MapBan = 'MapBan',
    SidePick = 'SidePick',
    AbilityBan = 'AbilityBan',
    AbilityDraft = 'AbilityDraft',
    PreGameSetup = 'PreGameSetup',
    LiveGame = 'LiveGame',
    MidGameQA = 'MidGameQA',
    PostGameAccusation = 'PostGameAccusation',
    Scoreboard = 'Scoreboard',
}

export type PlayerRole = 'Player' | 'Spectator' | 'Admin';
export type GameRole = 'Soldier' | 'Undercover' | 'Detective';
export type Team = 'CT' | 'T' | 'Unassigned';
export type RosterTeam = 'A' | 'B';
export type MatchMode = 'competitive' | 'duel';
export type MatchController = 'caoren';
export type GameModeId = 'competitive' | 'rush' | 'duel' | 'ability' | 'undercover' | 'unbalanced' | 'random' | 'chaos' | 'infection';
export type GameModeLifecycle = 'Lobby' | 'Warmup' | 'Live' | 'Stopped' | 'Error';
export type AbilityId =
    | 'medic'
    | 'berserker'
    | 'assassin'
    | 'tank'
    | 'istaru'
    | 'capitalist'
    | 'balance'
    | 'glass_cannon'
    | 'utility_specialist'
    | 'commander'
    | 'sky_courier'
    | 'snow_golem'
    | 'witch';
export interface AbilityBanState {
    availableAbilityIds?: AbilityId[];
    // A completed vote restored by undo must not roll a tie a second time.
    resolvedAbilityIds?: AbilityId[];
    orderedPlayers: Record<RosterTeam, string[]>;
    banCountPerTeam: number;
    selections: Record<string, AbilityId[]>;
    confirmedPlayerIds: string[];
    timeoutAt: number;
}
export interface AbilityDraftBatch {
    team: RosterTeam;
    playerIds: string[];
}
export interface AbilityAssignment {
    playerId: string;
    team: RosterTeam;
    abilityId: AbilityId;
}
export interface AbilityDraftState {
    availableAbilityIds?: AbilityId[];
    batches: AbilityDraftBatch[];
    currentBatchIndex: number;
    bannedAbilityIds: AbilityId[];
    choices: Record<string, AbilityId>;
    confirmedPlayerIds: string[];
    assignments: AbilityAssignment[];
    timeoutAt: number;
    failure?: {
        code: string;
        message: string;
        failedAt: number;
    };
}
export interface AbilityBanResolution {
    teamBans: Record<RosterTeam, AbilityId[]>;
    bannedAbilityIds: AbilityId[];
    votes: Record<RosterTeam, Partial<Record<AbilityId, number>>>;
}
export interface AbilityPhaseOnePublicPolicy {
    formalMatchStartBlocked: boolean;
    rosterMutationBlocked: boolean;
    formalMatchStartMessage: string;
    rosterMutationMessage: string;
}
export type AbilitySyncStatus =
    | 'not_started'
    | 'waiting_bridge'
    | 'bridge_received'
    | 'plugin_validating'
    | 'confirmed'
    | 'failed'
    | 'disabled';
export interface AbilitySyncState {
    status: AbilitySyncStatus;
    syncId: string;
    matchId: string;
    revision: number;
    catalogVersion: string;
    contentDigest: string;
    seatCount: number;
    commandId?: string;
    appliedSeatCount?: number;
    errorCode?: string;
    errorMessage?: string;
    updatedAt?: number;
}
export interface RuleResult {
    ok: boolean;
    code?: string;
    message?: string;
}
export type ChargeModel = 'A' | 'B' | 'C';
export type CellStatus = 'Incomplete' | 'Partial' | 'Complete' | 'Abandoned';
export type UndercoverTaskAckStage = 'none' | 'received' | 'read';
export type IdentityLevel = 'temporary' | 'longTerm';
export type ConfirmationState = 'pending' | 'confirmed' | 'unavailable' | 'mismatch';

export type NTaskType = '3N_multi' | '3N_single' | '5_4N_multi' | '5_4N_single' | 'none';

export interface TaskActionLogEntry {
    id: string;
    timestamp: number;
    round: number;
    playerId: string;
    playerName: string;
    cellId: string;
    taskDescription: string;
    action: string;
    beforeStatus: CellStatus;
    afterStatus: CellStatus;
    beforeNValue?: number;
    afterNValue?: number;
    beforeCompletedRound?: number;
    afterCompletedRound?: number;
    beforeHintUsed?: boolean;
    afterHintUsed?: boolean;
    beforeReplaced?: boolean;
    afterReplaced?: boolean;
}

export interface TaskCell {
    cellId: string;
    description: string;
    hint?: string;
    level: number;
    levelLabel?: string;
    type: 'count' | 'damage' | 'custom';
    targetCount?: number;
    currentCount?: number;
    status: CellStatus;

    nType: NTaskType;
    nMin?: number;
    nMax?: number;
    baseLevel?: number;
    extraLevel?: number;
    nValue?: number;

    isHintUsed: boolean;
    isReplaced?: boolean;
    borderHistory?: string[];

    requiresN?: boolean;
    completedRound?: number;
    progressRounds?: number[];
}

export interface MatchStats {
    kills: number;
    deaths: number;
    assists: number;
    damage: number;
    [key: string]: any;
}

export interface SideMatchStats {
    CT: MatchStats;
    T: MatchStats;
}

export interface Player {
    playerId: string;
    name: string;
    role: PlayerRole;
    gameRole?: GameRole;
    steamId?: string;
    identityId?: string;
    membershipId?: string;
    identityLevel?: IdentityLevel;
    confirmationState?: ConfirmationState;
    confirmationReason?: string;
    sessionCode?: string;
    bindCode?: string;
    rosterTeam?: RosterTeam;
    team?: Team;
    isReady: boolean;
    lobbyReady?: 'self' | 'forced';
    undercoverTaskAckStage?: UndercoverTaskAckStage;
    stats?: MatchStats;
    sideStats?: SideMatchStats;
    taskGrid?: Record<string, TaskCell>;
    taskActionLog?: TaskActionLogEntry[];
    abandonCount?: number;
    replaceCount?: number;
    hintUsedCount?: number;
    detectiveQuestionCount?: number;
    finalScore?: number;
    scoreBreakdown?: Record<string, number>;
    [key: string]: any;
}

export interface TeamData {
    name: RosterTeam;
    players: string[];
}

export interface AdminLock {
    holderId: string | null;
    acquiredAt: number | null;
}

export interface TaskTemplate {
    cells: Record<string, Partial<TaskCell>>;
    lines: string[][];
    replacementTask: { level: number; description: string; hint?: string };
}

export interface MapVoteState {
    team: RosterTeam;
    votes: Record<string, string>;
    timeoutAt: number;
    banCount?: number;
}

export interface SideVoteState {
    team: RosterTeam;
    votes: Record<string, 'CT' | 'T'>;
    timeoutAt: number;
}

export type FlowUndoActionType = 'ADVANCE_PHASE' | 'ADMIN_BAN_MAP' | 'ASSIGN_ROSTER_TEAM';

export interface FlowUndoRequest {
    expectedPhase: GamePhase;
    expectedHistoryDepth: number;
    expectedEntryId: string;
}

export interface FlowUndoStatus {
    count: number;
    historyDepth: number;
    canUndo: boolean;
    targetPhase: GamePhase | null;
    disabledReason?: string;
    latest?: {
        id: string;
        actionType: FlowUndoActionType;
        summary: string;
        actorId: string;
        actorName: string;
        createdAt: number;
        restorePhase: GamePhase;
    };
}

export interface DuelRoundConfig {
    pistol: number;
    rifle: number;
    sniper: number;
}

export type DuelUtilityMode = 'none' | 'random1' | 'random2' | 'random3' | 'full';

export interface DuelMapConfig {
    id: string;
    name: string;
    workshopId?: string;
    command: string;
}

export interface PluginLivePlayer {
    steamId: string;
    name: string;
    team?: Team;
    kills: number;
    deaths: number;
    assists: number;
    damage: number;
    isAlive?: boolean;
}

export type ServerActivityMode = GameModeId | 'deathmatch' | 'warmup';
export interface ServerActivity {
    modeId: ServerActivityMode;
    phase: 'waiting' | 'warmup' | 'live' | 'stopping';
    mapName?: string;
}

export interface LiveGameData {
    scoreCT: number;
    scoreT: number;
    scoreA: number;
    scoreB: number;
    currentRound: number;
    pluginConnected: boolean;
    lastPluginHeartbeatAt?: number;
    serverActivity?: ServerActivity;
    winnerTeam: RosterTeam | null;
    matchFinished: boolean;
    winTarget: number;
    roundLimit?: number;
    halftimeEnabled?: boolean;
    halftimeRound?: number;
    lastScoredRound: number;
    mapName?: string;
    players?: Record<string, PluginLivePlayer>;
    killMatrix?: Record<string, Record<string, number>>;
    openingKillMatrix?: Record<string, Record<string, number>>;
    awpKillMatrix?: Record<string, Record<string, number>>;
    firstKillRounds?: Record<string, boolean>;
    suppressSnapshotStatsUntil?: number;
    rawPluginRound?: number;
    roundBaseOffset?: number;
    formalRoundStartRaw?: number;
    formalStatsStarted?: boolean;
    formalTelemetryPending?: boolean;
    formalTelemetryIncomplete?: boolean;
    statsUnavailableReason?: string;
    [key: string]: any;
}
export interface GameModeCvarOverride {
    name: string;
    value: string;
}

export interface GameModeRuntimeState {
    cvarOverrides?: Record<string, string>;
    modeId: GameModeId;
    lifecycle: GameModeLifecycle;
    warmupSeconds: number;
    revision: number;
    error?: string;
}

export interface MatchOptions {
    entertainmentVersion?: string;
    entertainmentRecovery?: boolean;
    gameModeId?: GameModeId;
    gameModeWarmupSeconds?: number;
    gameModeCvarOverrides?: Record<string, string>;
    matchMode?: MatchMode;
    matchController?: MatchController;
    matchRuntimeEnabled?: boolean;
    teamAName?: string;
    teamBName?: string;
    abilityModeEnabled?: boolean;
    abilityBanCountPerTeam?: number;
    abilityBanSeconds?: number;
    abilityDraftBatchSeconds?: number;
    undercoverModeEnabled: boolean;
    caorenModifiersEnabled: boolean;
    duelMap?: string;
    duelMapWorkshopId?: string;
    duelRoundTimeMinutes?: number;
    duelRounds?: DuelRoundConfig;
    duelUtilityMode?: DuelUtilityMode;
    unbalancedModeEnabled?: boolean;
    unbalancedTeamASize?: number;
    unbalancedTeamBSize?: number;
}

export interface GameSession {
    sessionId: string;
    phase: GamePhase;
    matchId: string;
    matchOptions: MatchOptions;
    gameModeRuntime?: GameModeRuntimeState;
    formalServer?: import('./formal-server-lifecycle').FormalServerState;
    availableGameModes?: GameModeId[];
    players: Record<string, Player>;
    playerOrder: string[];
    teams: {
        A: TeamData;
        B: TeamData;
    };
    captains: {
        A: string | null;
        B: string | null;
    };
    rollValues: { A: number | null; B: number | null };
    draftOrder: RosterTeam[];
    draftOriginalOrder?: RosterTeam[];
    draftIndex: number;
    draftCaptainsActive?: boolean;
    draftPickTimeoutAt?: number | null;
    mapPool: string[];
    bannedMaps: string[];
    selectedMap: string | null;
    currentBanTeam: RosterTeam | null;
    banSequence: RosterTeam[];
    mapVote?: MapVoteState;
    sidePickTeam: RosterTeam | null;
    sideVote?: SideVoteState;
    selectedSide: 'CT' | 'T' | null;
    abilityBanState?: AbilityBanState;
    abilityDraftState?: AbilityDraftState;
    abilityAssignments?: AbilityAssignment[];
    abilitySyncRevision?: number;
    abilitySyncState?: AbilitySyncState;
    abilityPhaseOnePolicy?: AbilityPhaseOnePublicPolicy;
    bridgeProtocolCapabilities?: { matchRuntime: number; abilitySync: number };
    bridgeAbilityRoleIds?: AbilityId[];
    bridgeHeartbeatInstanceId?: string;
    undercoverCount: number;
    detectiveCount: number;
    rolesReleased?: boolean;
    taskTemplate?: TaskTemplate;
    questionsUsed: number;
    currentQuestion: string | null;
    questionAnswer: string | null;
    secondQuestionAnswered?: boolean;
    accusations: Record<string, { own: string | null; enemy: string | null }>;
    timerEndAt: number | null;
    timerPhase: GamePhase | null;
    adminLock: AdminLock;
    liveGameData?: LiveGameData;
    matchRuntime?: MatchRuntimeSnapshot;
    matchRuntimeRevision?: number;
    matchRuntimeEventEpoch?: number;
    matchRuntimeLastEventSequence?: number;
    matchRuntimeStatsJournal?: Record<number, MatchRuntimeRoundStatisticsJournal>;
    matchRuntimeStatsCheckpoints?: Record<number, {
        liveGameData?: LiveGameData;
        players: Record<string, { stats?: any; sideStats?: any }>;
    }>;
    matchRestorePoints?: any[];
    rollTimeout?: any;
    createdAt: number;
    autoClearMinutes: number;
    lastActivityAt?: number;
    [key: string]: any;
}

export enum WsEvents {
    RESUME = 'RESUME',
    ADMIN_ACTION = 'ADMIN_ACTION',
    VOTE = 'VOTE',
    DRAFT_PICK = 'DRAFT_PICK',
    SIDE_PICK = 'SIDE_PICK',
    ABILITY_BAN_UPDATE = 'ABILITY_BAN_UPDATE',
    ABILITY_BAN_CONFIRM = 'ABILITY_BAN_CONFIRM',
    ABILITY_PICK_UPDATE = 'ABILITY_PICK_UPDATE',
    ABILITY_PICK_CONFIRM = 'ABILITY_PICK_CONFIRM',
    TASK_ACTION = 'TASK_ACTION',
    SUBMIT_QUESTION = 'SUBMIT_QUESTION',
    UNDERCOVER_TASK_ACK = 'UNDERCOVER_TASK_ACK',
    LOGIN_RESPONSE = 'LOGIN_RESPONSE',
    PLAYER_CENTER_MATCH_LOGIN = 'PLAYER_CENTER_MATCH_LOGIN',
    IDENTITY_ADMIN_ACTION = 'IDENTITY_ADMIN_ACTION',
    GAME_STATE = 'GAME_STATE',
    PRIVATE_DATA = 'PRIVATE_DATA',
    NOTIFICATION = 'NOTIFICATION',
    LOBBY_ANNOUNCEMENT = 'LOBBY_ANNOUNCEMENT',
    UPDATE_ANNOUNCEMENTS = 'UPDATE_ANNOUNCEMENTS',
    UPDATE_ANNOUNCEMENT_ADMIN_LIST = 'UPDATE_ANNOUNCEMENT_ADMIN_LIST',
    UPDATE_ANNOUNCEMENT_ADMIN_SAVE = 'UPDATE_ANNOUNCEMENT_ADMIN_SAVE',
    UPDATE_ANNOUNCEMENT_ADMIN_SET_STATUS = 'UPDATE_ANNOUNCEMENT_ADMIN_SET_STATUS',
}
