import { isBridgeMatchRuntimeEnabled } from './match-runtime-orchestrator';
// scoring.ts
import { GameSession, Player, RosterTeam } from './types';
import { findPlayerById, getGamePlayers, getTeamPlayers } from './player-utils';
import { getGameModeRoundRules, getRoundOutcome } from './game-mode-rounds';
import { settlesPersonalStats } from './game-mode';

// ========== 计分核心 ==========

export const calculateScores = (session: GameSession): void => {
    if (!settlesPersonalStats(session.matchOptions)) {
        for (const player of Object.values(session.players)) {
            delete player.finalScore;
            delete player.scoreBreakdown;
        }
        return;
    }
    const players = getGamePlayers(session);
    const { accusations, liveGameData, taskTemplate } = session;
    const live = liveGameData;
    const scoreA = live?.scoreA ?? 0;
    const scoreB = live?.scoreB ?? 0;
    const winnerRoster = live?.winnerTeam ?? getMatchWinner(session, scoreA, scoreB);

    const getRoundRecord = (player: Player): { won: number; lost: number } => {
        if (player.rosterTeam === 'A') return { won: scoreA, lost: scoreB };
        if (player.rosterTeam === 'B') return { won: scoreB, lost: scoreA };
        return { won: 0, lost: 0 };
    };

    const getSideSize = (player: Player): number => {
        if (!player.rosterTeam) return Math.max(1, Math.ceil(players.length / 2));
        const n = players.filter(p => p.rosterTeam === player.rosterTeam).length;
        return Math.max(1, n);
    };

    const isCorrectUndercoverTarget = (targetId: string | null): boolean => {
        if (!targetId) return false;
        const target = findPlayerById(session, targetId);
        return !!target && target.gameRole === 'Undercover';
    };

    const getAccuseVoteWeight = (accuser: Player, type: 'own' | 'enemy'): number => {
        if (accuser.gameRole === 'Detective') return type === 'own' ? 4 : 2;
        return type === 'own' ? 2 : 1;
    };

    const countCorrectAccuseVotes = (accuser: Player): number => {
        const acc = accusations[accuser.playerId];
        if (!acc) return 0;
        let votes = 0;
        if (isCorrectUndercoverTarget(acc.own)) votes += getAccuseVoteWeight(accuser, 'own');
        if (isCorrectUndercoverTarget(acc.enemy)) votes += getAccuseVoteWeight(accuser, 'enemy');
        if (accuser.gameRole === 'Soldier') votes = Math.min(votes, 3);
        return votes;
    };

    const countReceivedAccuseVotes = (targetPlayerId: string): number => {
        let votes = 0;
        for (const [accuserId, acc] of Object.entries(accusations)) {
            const accuser = findPlayerById(session, accuserId);
            if (!accuser || accuser.role === 'Spectator' || accuser.role === 'Admin') continue;
            if (acc.own === targetPlayerId) votes += getAccuseVoteWeight(accuser, 'own');
            if (acc.enemy === targetPlayerId) votes += getAccuseVoteWeight(accuser, 'enemy');
        }
        return votes;
    };

    const countLines = (player: Player): number => {
        if (!player.taskGrid || !taskTemplate) return 0;
        const grid = player.taskGrid;
        const lines = taskTemplate.lines;
        let completedLines = 0;
        for (const line of lines) {
            if (line.every(cellId => grid[cellId] && (grid[cellId].status === 'Complete' || (grid[cellId].nValue && grid[cellId].nValue! > 0))))
                completedLines++;
        }
        return completedLines;
    };

    for (const player of players) {
        const stats = player.stats;
        const role = player.gameRole;
        const breakdown: Record<string, number> = {};
        if (!stats || !role) {
            player.finalScore = undefined;
            player.scoreBreakdown = breakdown;
            continue;
        }

        const { kills, deaths, assists, damage } = stats;
        const roundRecord = getRoundRecord(player);
        const didWin = !!winnerRoster && player.rosterTeam === winnerRoster;
        const gameResultScore = winnerRoster ? (didWin ? 1 : -1) : 0;
        let score = 0;

        if (!session.matchOptions?.undercoverModeEnabled) {
            // 非卧底模式的计分（与原逻辑一致）
            breakdown.kills = kills * 5;
            breakdown.deaths = deaths * -2;
            breakdown.assists = assists * 2;
            breakdown.gameResult = gameResultScore > 0 ? 30 : (gameResultScore < 0 ? -10 : 0);
            breakdown.roundResult = roundRecord.won * 10 + roundRecord.lost * -4;
            breakdown.damage = Math.floor(damage / 100) * 1;
            score = breakdown.kills + breakdown.deaths + breakdown.assists + breakdown.gameResult + breakdown.roundResult + breakdown.damage;
            player.finalScore = Math.round(score * 100) / 100;
            player.scoreBreakdown = breakdown;
            continue;
        }

        // 卧底模式计分
        if (role === 'Soldier') {
            breakdown.kills = kills * 5;
            breakdown.deaths = deaths * -2;
            breakdown.assists = assists * 2;
            breakdown.gameResult = gameResultScore > 0 ? 30 : (gameResultScore < 0 ? -10 : 0);
            breakdown.roundResult = roundRecord.won * 10 + roundRecord.lost * -4;
            breakdown.damage = Math.floor(damage / 100) * 1;
            const correctVotes = countCorrectAccuseVotes(player);
            breakdown.correctAccuseVotes = correctVotes;
            breakdown.correctAccuse = correctVotes * 15;
            score = breakdown.kills + breakdown.deaths + breakdown.assists + breakdown.gameResult + breakdown.roundResult + breakdown.damage + breakdown.correctAccuse;
        } else if (role === 'Undercover') {
            breakdown.kills = kills * -2;
            breakdown.deaths = deaths * 5;
            breakdown.assists = assists * -1;
            breakdown.gameResult = gameResultScore > 0 ? -10 : (gameResultScore < 0 ? 40 : 0);
            breakdown.roundResult = roundRecord.won * -4 + roundRecord.lost * 10;
            breakdown.damage = Math.floor(damage / 100) * -0.75;
            const receivedVotes = countReceivedAccuseVotes(player.playerId);
            breakdown.receivedAccuseVotes = receivedVotes;
            breakdown.receivedAccuse = receivedVotes * -5;
            const exposeThreshold = getSideSize(player) * 2;
            breakdown.exposurePenalty = receivedVotes >= exposeThreshold ? -50 : 0;
            let taskCellScore = 0, lineCount = 0;
            if (player.taskGrid) {
                for (const cell of Object.values(player.taskGrid)) {
                    const count = cell.nValue ?? 0;
                    if (cell.status !== 'Complete' && count <= 0) continue;
                    // Completing the last repetition must not reset a progressive task to its first level.
                    const levels = count > 0 && cell.baseLevel
                        ? cell.baseLevel + (count - 1) * (cell.extraLevel ?? 0)
                        : cell.level;
                    taskCellScore += levels * 5;
                }
                lineCount = countLines(player);
            }
            breakdown.taskLevel = taskCellScore;
            breakdown.lineCount = lineCount;
            breakdown.lineBonus = lineCount * 14;
            breakdown.taskTotal = taskCellScore + breakdown.lineBonus;
            score = breakdown.kills + breakdown.deaths + breakdown.assists + breakdown.gameResult + breakdown.roundResult + breakdown.damage + breakdown.receivedAccuse + breakdown.exposurePenalty + breakdown.taskTotal;
        } else if (role === 'Detective') {
            breakdown.kills = kills * 4;
            breakdown.deaths = deaths * -2;
            breakdown.assists = assists * 2;
            breakdown.gameResult = gameResultScore > 0 ? 30 : 0;
            breakdown.roundResult = roundRecord.won * 8 + roundRecord.lost * -4;
            breakdown.damage = Math.floor(damage / 100) * 0.9;
            breakdown.questionCount = Math.max(0, Math.min(2, Number(player.detectiveQuestionCount || 0)));
            breakdown.questionPenalty = breakdown.questionCount >= 2 ? -12 : 0;
            const correctVotes = countCorrectAccuseVotes(player);
            breakdown.correctAccuseVotes = correctVotes;
            breakdown.correctAccuse = correctVotes * 20;
            score = breakdown.kills + breakdown.deaths + breakdown.assists + breakdown.gameResult + breakdown.roundResult + breakdown.damage + breakdown.questionPenalty + breakdown.correctAccuse;
        }

        player.finalScore = Math.round(score * 100) / 100;
        player.scoreBreakdown = breakdown;
    }
};

// 工具函数
const getMatchWinner = (session: GameSession, scoreA: number, scoreB: number): RosterTeam | null => {
    if (isBridgeMatchRuntimeEnabled(session)) return session.matchRuntime?.stage === 'completed' ? session.liveGameData?.winnerTeam || null : null;
    const rules = getGameModeRoundRules(session.matchOptions?.gameModeId, session.matchOptions);
    if (rules.playAllRounds) return session.liveGameData?.formalStatsStarted === true
        ? getRoundOutcome(rules, scoreA, scoreB, session.liveGameData.lastScoredRound || 0).winner : null;
    if (rules.isDuel && scoreA + scoreB < rules.maxRounds) return null;
    if (scoreA >= rules.winTarget && scoreA > scoreB) return 'A';
    if (scoreB >= rules.winTarget && scoreB > scoreA) return 'B';
    return null;
};
