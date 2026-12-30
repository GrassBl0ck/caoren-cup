import { type ArchiveKey, keysForMatch } from './identity/desktop-play';
import { records, own } from './records/store';
import { publicMatchStats } from './match-stat-fields';
import { settlesPersonalStats } from './game-mode';
import { getAbilityCatalog } from './ability-catalog';
import { execFile } from 'node:child_process';
import { promises as fs } from 'node:fs';
import path from 'node:path';
import { promisify } from 'node:util';
import { randomUUID } from 'node:crypto';
import { supportsFormalMatchMode } from './match-runtime-types';
import { GamePhase, type GameSession, type RosterTeam } from './types';

export type FormalServerStage = 'starting' | 'ready' | 'cancelling' | 'archiving' | 'stopping' | 'closed' | 'error';

export interface FormalServerState {
    matchId: string;
    mapName: string;
    stage: FormalServerStage;
    message?: string;
    startRequestedAt?: number;
    openedDuringAbilityDraft?: boolean;
}

export function archiveRetentionDeadlines(archivedAt: number) {
    const date = new Date(archivedAt);
    const month = date.getUTCMonth();
    date.setUTCFullYear(date.getUTCFullYear() + 3);
    // A leap-day archive expires on the last day of February three years later.
    if (date.getUTCMonth() !== month) date.setUTCDate(0);
    return { serverExpiresAt: archivedAt + 180 * 24 * 60 * 60 * 1000, cloudExpiresAt: date.getTime() };
}

interface FormalServerActions {
    start(matchId: string, mapName: string): Promise<void>;
    archive(session: GameSession, isCurrent: () => boolean): Promise<boolean>;
    stop(matchId: string): Promise<void>;
}

const matchIdPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const mapPattern = /^[a-z0-9][a-z0-9_]{0,63}$/;

export const isFormalMatchId = (value: unknown): value is string =>
    typeof value === 'string' && matchIdPattern.test(value);

export const isAbilityFormalRoom = ({ matchOptions }: GameSession): boolean =>
    matchOptions.gameModeId === 'ability' && matchOptions.abilityModeEnabled === true
    && matchOptions.matchMode !== 'duel' && matchOptions.matchRuntimeEnabled === true
    && matchOptions.matchController === 'caoren';

export const isEarlyFormalServerPhase = (session: GameSession): boolean =>
    isAbilityFormalRoom(session) && (session.phase === GamePhase.AbilityBan || session.phase === GamePhase.AbilityDraft);

const selectedServerMap = (session: GameSession): string => {
    const name = session.selectedMap?.trim().toLowerCase() || '';
    return name && !name.startsWith('de_') ? 'de_' + name : name;
};

export class FormalServerLifecycle {
    private readonly busy = new Set<string>();
    private readonly launches = new Map<string, Promise<void>>();
    private readonly cancellations = new Map<string, Promise<void>>();

    constructor(
        private readonly actions: FormalServerActions | undefined,
        private readonly now: () => number = Date.now,
    ) {}

    isAvailableFor(session: GameSession): boolean {
        return !!this.actions && session.matchOptions.matchMode !== 'duel'
            && supportsFormalMatchMode(session.matchOptions.gameModeId);
    }

    private canLaunch(session: GameSession): boolean {
        return this.isAvailableFor(session)
            && (session.phase === GamePhase.PreGameSetup || isEarlyFormalServerPhase(session))
            && session.matchOptions.matchRuntimeEnabled === true && session.matchOptions.matchController === 'caoren'
            && isFormalMatchId(session.matchId) && mapPattern.test(selectedServerMap(session))
            && (session.selectedSide === 'CT' || session.selectedSide === 'T');
    }

    canRequestOpen(session: GameSession): boolean {
        const state = session.formalServer;
        return this.canLaunch(session) && (!state || state.stage === 'error');
    }

    openAutomatically(session: GameSession, changed: () => void): void {
        if (!session.formalServer && isAbilityFormalRoom(session) && this.canLaunch(session)) {
            // The explicit retry button owns failures; repeated polls do not restart a failed instance.
            void this.open(session, changed).catch(() => {});
        }
    }

    acceptsHeartbeat(session: GameSession, instanceMatchId: unknown, mapName: unknown): boolean {
        const state = session.formalServer;
        if (!state || state.stage === 'closed') {
            const awaitingAbilityHost = isAbilityFormalRoom(session) && this.canLaunch(session);
            return !instanceMatchId && !awaitingAbilityHost;
        }
        return state.stage !== 'cancelling' && state.matchId === session.matchId && state.matchId === instanceMatchId
            && (!state.openedDuringAbilityDraft || (typeof mapName === 'string' && mapName.toLowerCase() === state.mapName));
    }

    async open(session: GameSession, changed: () => void): Promise<void> {
        if (!this.actions || !this.isAvailableFor(session)) throw new Error('当前模式的自动开服尚不可用。');
        if (!this.canLaunch(session))
            throw new Error('请先确认正式局的地图和选边。');

        const { matchId } = session;
        const mapName = selectedServerMap(session);
        const current = session.formalServer;
        if (this.launches.has(matchId) || !this.canRequestOpen(session)) return;
        const state: FormalServerState = {
            matchId, mapName, stage: 'starting', startRequestedAt: this.now(),
            openedDuringAbilityDraft: current?.openedDuringAbilityDraft || isEarlyFormalServerPhase(session),
        };
        session.formalServer = state;
        const launch = Promise.resolve().then(() => this.actions!.start(matchId, mapName));
        this.launches.set(matchId, launch);
        changed();
        try {
            await launch;
        } catch (error) {
            if (session.formalServer !== state || state.stage !== 'starting'
                || session.matchId !== matchId || state.matchId !== matchId) return;
            state.stage = 'error';
            state.message = '启动失败，请检查比赛服务配置后重试。';
            changed();
            throw error;
        } finally {
            this.launches.delete(matchId);
        }
    }

    async retireEarlyServer(session: GameSession, changed: () => void): Promise<void> {
        const actions = this.actions;
        const state = session.formalServer;
        if (!actions || !state?.openedDuringAbilityDraft || !['starting', 'ready', 'error', 'cancelling'].includes(state.stage)) return;
        const { matchId } = state;
        const isCurrent = () => session.formalServer === state && state.matchId === matchId && state.stage === 'cancelling';
        const pending = this.cancellations.get(matchId);
        if (pending) return pending;

        state.stage = 'cancelling';
        state.message = '正在关闭已撤销的比赛服务器。';
        const close = (async () => {
            // Stop after the in-flight start has returned, so a late start cannot leak an instance.
            await this.launches.get(matchId)?.catch(() => {});
            await actions.stop(matchId);
            if (isCurrent()) {
                if (session.matchId !== matchId) session.formalServer = undefined;
                else {
                    state.stage = 'closed';
                    state.message = '已关闭撤销的比赛服务器。';
                }
                changed();
            }
        })();
        this.cancellations.set(matchId, close);
        changed();
        try {
            await close;
        } catch (error) {
            if (isCurrent()) {
                state.message = '关服未确认，系统将重试。';
                changed();
            }
            throw error;
        } finally {
            this.cancellations.delete(matchId);
        }
    }

    observe(session: GameSession, instanceMatchId: unknown, mapName: unknown, changed: () => void): void {
        const state = session.formalServer;
        if (!this.actions || !state || state.stage === 'closed' || !this.acceptsHeartbeat(session, instanceMatchId, mapName)
            || typeof mapName !== 'string' || mapName.toLowerCase() !== state.mapName) return;

        if (state.stage === 'starting' || (state.stage === 'error' && this.canLaunch(session))) {
            state.stage = 'ready';
            delete state.message;
            changed();
        }

        this.poll(session, changed);
    }

    poll(session: GameSession, changed: () => void): void {
        this.openAutomatically(session, changed);
        const state = session.formalServer;
        if (state?.stage === 'cancelling') {
            if (!this.cancellations.has(state.matchId)) void this.retireEarlyServer(session, changed).catch(() => {});
            return;
        }
        if (!this.actions || !state || state.matchId !== session.matchId || state.stage === 'closed'
            || this.busy.has(state.matchId) || this.launches.has(state.matchId)) return;
        if (state.stage === 'starting') {
            state.startRequestedAt ??= this.now();
            if (this.now() - state.startRequestedAt >= 45_000) {
                state.stage = 'error';
                state.message = '等待正式服就绪超时，请检查服务器状态后重试。';
                changed();
            }
            return;
        }

        const runtime = this.settledRuntime(session, state.matchId);
        if (!runtime) return;
        if (this.missingStats(session)) {
            const message = '服务器检测到战斗事件缺失，请管理员核对战绩。';
            if (state.message !== message) {
                state.stage = 'error';
                state.message = message;
                changed();
            }
            return;
        }

        this.busy.add(state.matchId);
        void this.finalize(session, state, runtime, changed);
    }

    private settledRuntime(session: GameSession, matchId: string) {
        const runtime = session.matchRuntime;
        if (runtime?.matchId !== matchId || runtime.stage !== 'completed' || session.phase !== GamePhase.Scoreboard
            || runtime.lastEventSequence < 1 || (session.matchRuntimeLastEventSequence ?? 0) < runtime.lastEventSequence
            || session.liveGameData?.formalTelemetryPending === true)
            return undefined;
        return runtime;
    }

    private missingStats(session: GameSession): boolean {
        return session.liveGameData?.formalTelemetryIncomplete === true && settlesPersonalStats(session.matchOptions);
    }

    private readonly recorded = new Set<string>();
    private async finalize(session: GameSession, state: FormalServerState,
        runtime: NonNullable<GameSession['matchRuntime']>, changed: () => void): Promise<void> {
        const { matchId, revision, runtimeEpoch, lastEventSequence, scoreA, scoreB } = runtime;
        let expectedStage: FormalServerStage = state.stage === 'stopping' ? 'stopping' : 'archiving';
        const isCurrent = () => session.formalServer === state && state.matchId === matchId
            && session.matchId === matchId && state.stage === expectedStage;
        // Heartbeats replace snapshots; compare the settlement, not the snapshot reference.
        const sameSettlement = () => {
            const current = this.settledRuntime(session, matchId);
            return isCurrent() && !!current && current.revision === revision && current.runtimeEpoch === runtimeEpoch
                && current.scoreA === scoreA && current.scoreB === scoreB
                && current.lastEventSequence === lastEventSequence && !this.missingStats(session);
        };
        let stopping = false;
        const actions = this.actions!;
        try {
            if (state.stage !== 'archiving' && state.stage !== 'stopping') {
                state.stage = 'archiving';
                state.message = settlesPersonalStats(session.matchOptions) ? '正在确认战绩和 Demo。' : '正在确认比分和 Demo。';
                changed();
            }
            // A delayed or missing GOTV file must not delay the scoreboard.
            const store = records();
            if (store && !this.recorded.has(matchId)) {
                this.recorded.add(matchId);
                const manifest = {...formalMatchResult(session, []), archivedAt:Date.now()};
                void store.import(manifest).catch(()=>{
                    this.recorded.delete(matchId);
                    console.warn('战绩等待重新归档', matchId);
                });
            }
            const archived = await actions.archive(session, sameSettlement);
            if (!sameSettlement()) {
                this.recorded.delete(matchId);
                return;
            }
            if (!archived) return;
            this.recorded.delete(matchId);
            state.stage = expectedStage = 'stopping';
            delete state.message;
            changed();
            stopping = true;
            await actions.stop(matchId);
            if (!isCurrent()) return;
            state.stage = 'closed';
            changed();
        } catch (error) {
            if (stopping ? !isCurrent() : !sameSettlement()) {
                this.recorded.delete(matchId);
                return;
            }
            if (state.stage==='archiving') {
                const store=records();
                if(store) void store.import({...formalMatchResult(session,[]),archivedAt:Date.now(),recording:'failed'})
                  .catch(()=>console.warn('录像失败状态等待同步',matchId));
            }
            console.warn('[草台杯] 正式局归档或关服失败:', error);
            state.stage = 'error';
            state.message = error instanceof ArchiveConflict ? error.message : '归档或关服待处理，网页将自动重试。';
            changed();
        } finally {
            this.busy.delete(matchId);
        }
    }
}

const run = promisify(execFile);

const writeAtomic = async (file: string, content: string, isCurrent = () => true): Promise<boolean> => {
    const temporary = file + '.' + randomUUID() + '.tmp';
    const handle = await fs.open(temporary, 'wx', 0o600);
    let published = false;
    try {
        try {
            await handle.writeFile(content, 'utf8');
            await handle.sync();
        } finally {
            await handle.close();
        }
        if (!isCurrent()) return false;
        await fs.rename(temporary, file);
        published = true;
    } finally {
        // Retention deliberately skips folders with unknown files.
        if (!published) await fs.rm(temporary, { force: true });
    }
    if (process.platform === 'linux') {
        const parent = await fs.open(path.dirname(file), 'r');
        try { await parent.sync(); } finally { await parent.close(); }
    }
    return true;
};

const fileNamePattern = /^[\p{L}\p{N}_-]{1,176}\.dem$/u;

class ArchiveConflict extends Error {
    constructor() {
        super('已有归档与本场结算不符或录像不完整，已保留原件。请检查归档目录，修复后将自动重试。');
    }
}

async function demoStat(file: string) {
    try {
        const stat = await fs.lstat(file);
        if (!stat.isFile() || stat.size < 32) return;
        const handle = await fs.open(file, 'r');
        try {
            const header = Buffer.alloc(8);
            await handle.read(header, 0, header.length, 0);
            if (header.toString('ascii') === 'PBDEMS2\0') return stat;
        } finally {
            await handle.close();
        }
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
    }
}

// On retry, the source may already be gone. Trust only an intact published
// result for this match, never the mere presence of a manifest.
async function publishedArchive(file: string, session: GameSession) {
    let saved: FormalArchiveManifest;
    try {
        if (!(await fs.lstat(file)).isFile()) throw new ArchiveConflict();
        saved = JSON.parse(await fs.readFile(file, 'utf8'));
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code === 'ENOENT') return false;
        if (error instanceof SyntaxError) throw new ArchiveConflict();
        throw error;
    }
    const demos = archiveDemos(saved?.demos, session.matchId);
    const expected = archiveDemos(session.liveGameData?.demoSegments, session.matchId);
    if (!demos?.length || saved.matchId !== session.matchId || !Array.isArray(saved.players)
        || !Number.isSafeInteger(saved.archivedAt) || saved.archivedAt <= 0
        || saved.scoreA !== session.matchRuntime?.scoreA || saved.scoreB !== session.matchRuntime?.scoreB
        || saved.mapName !== session.formalServer?.mapName || expected?.some(name => !demos.includes(name)))
        throw new ArchiveConflict();
    for (const name of demos) {
        if (!await demoStat(path.join(path.dirname(file), name))) throw new ArchiveConflict();
    }
    return true;
}

export const createFormalArchiveWriter = (demoRoot: string, archiveRoot: string, now: () => number = Date.now) => {
    const candidates = new Map<string, { fingerprint: string; observedAt: number }>();
    const manifest = (matchId: string) => path.join(archiveRoot, matchId, 'match.json');
    return async (session: GameSession, isCurrent: () => boolean = () => true): Promise<boolean> => {
        const { matchId } = session;
        if (!isFormalMatchId(matchId)) return false;
        if (!isCurrent()) return false;
        if (await publishedArchive(manifest(matchId), session)) {
            candidates.delete(matchId);
            return isCurrent();
        }

        const files = archiveDemos(session.liveGameData?.demoSegments, matchId);
        if (!files?.length) return false;
        const sourceStats: Array<{ size: number; mtimeMs: number }> = [];
        for (const name of files) {
            const stat = await demoStat(path.join(demoRoot, name));
            if (!stat) return false;
            sourceStats.push(stat);
        }
        if (!isCurrent()) return false;
        const settlement = () => JSON.stringify(formalMatchResult(session, files));
        const result = settlement();
        const unchanged = () => isCurrent() && session.matchId === matchId && result === settlement()
            && JSON.stringify(files) === JSON.stringify(archiveDemos(session.liveGameData?.demoSegments, matchId));
        const fingerprint = JSON.stringify([result, files.map((name, index) =>
            [name, sourceStats[index].size, sourceStats[index].mtimeMs])]);
        const previous = candidates.get(matchId);
        if (previous?.fingerprint !== fingerprint) {
            candidates.set(matchId, { fingerprint, observedAt: now() });
            return false;
        }
        if (now() - previous.observedAt < 1500) return false;

        const directory = path.join(archiveRoot, matchId);
        await fs.mkdir(directory, { recursive: true, mode: 0o700 });
        for (const [index, name] of files.entries()) {
            const source = path.join(demoRoot, name);
            const destination = path.join(directory, name);
            await fs.copyFile(source, destination);
            await fs.chmod(destination, 0o600);
            const recording = await fs.open(destination, 'r+');
            try { await recording.sync(); } finally { await recording.close(); }
            const after = await fs.stat(source);
            if (after.size !== sourceStats[index].size || after.mtimeMs !== sourceStats[index].mtimeMs) return false;
        }
        if (!unchanged()) return false;
        const archivedAt = now();
        const data = { ...JSON.parse(result), archivedAt, ...archiveRetentionDeadlines(archivedAt) };
        if (!await writeAtomic(manifest(matchId), JSON.stringify(data), unchanged)) return false;
        const store = records();
        if (store) void store.import(data).catch(() => console.warn('战绩归档待补录', matchId));
        candidates.delete(matchId);
        return true;
    };
};

const createActions = (): FormalServerActions | undefined => {
    const unitPrefix = process.env.CAOREN_FORMAL_UNIT_PREFIX?.trim();
    const launchRoot = process.env.CAOREN_FORMAL_LAUNCH_ROOT?.trim();
    const demoRoot = process.env.CAOREN_FORMAL_DEMO_ROOT?.trim();
    const archiveRoot = process.env.CAOREN_FORMAL_ARCHIVE_ROOT?.trim();
    if (process.platform !== 'linux' || !unitPrefix || !/^[a-z][a-z0-9_-]{0,63}$/.test(unitPrefix)
        || !launchRoot || !demoRoot || !archiveRoot
        || ![launchRoot, demoRoot, archiveRoot].every(dir => path.isAbsolute(dir))) return undefined;

    const unit = (matchId: string) => `${unitPrefix}@${matchId}.service`;

    return {
        async start(matchId, mapName) {
            await fs.mkdir(launchRoot, { recursive: true });
            await writeAtomic(path.join(launchRoot, matchId + '.env'),
                `CAOREN_FORMAL_MATCH_ID=${matchId}\nCAOREN_FORMAL_MAP=${mapName}\n`);
            await run('systemctl', ['start', unit(matchId)], { timeout: 30_000 });
        },

        archive: createFormalArchiveWriter(demoRoot, archiveRoot),

        async stop(matchId) {
            if (!isFormalMatchId(matchId)) throw new Error('Invalid formal match ID');
            await run('systemctl', ['stop', unit(matchId)], { timeout: 30_000 });
        },
    };
};

function abilityRosterRules(session: GameSession): Record<string, string> {
    if (!isAbilityFormalRoom(session) || session.phase !== GamePhase.Scoreboard || !session.abilityAssignments?.length)
        return {};
    const roles = new Map(getAbilityCatalog().map(role => [role.id, role.name]));
    const rules: Record<string, string> = {};
    for (const team of ['A', 'B'] as const) {
        const roster = session.abilityAssignments.flatMap(seat => {
            const player = session.players[seat.playerId];
            const role = roles.get(seat.abilityId);
            return seat.team === team && player?.rosterTeam === team && role ? [player.name + ' · ' + role] : [];
        });
        if (roster.length) rules[team + ' 队开局职业'] = roster.join('、');
    }
    return rules;
}

export function formalMatchResult(session: GameSession, demos: string[]) {
    const personalStatsEnabled = settlesPersonalStats(session.matchOptions);
    return {
        matchId: session.matchId, mapName: session.formalServer?.mapName,
        ...(records() && { mode: session.matchOptions.undercoverModeEnabled ? 'undercover' : session.matchOptions.gameModeId || 'competitive' }),
        scoreA: session.matchRuntime?.scoreA, scoreB: session.matchRuntime?.scoreB,
        winnerTeam: session.liveGameData?.winnerTeam,
        personalStatsEnabled, demos,
        ...(records() && {
            recording: demos.length ? 'ready' : session.liveGameData?.demoSegments?.length ? 'processing' : 'none',
            rules: { ...session.matchOptions.gameModeCvarOverrides, ...abilityRosterRules(session), ...(session.matchOptions.gameModeWarmupSeconds != null &&
              { '热身秒数':String(session.matchOptions.gameModeWarmupSeconds) }) },
        }),
        players: Object.values(session.players)
            .filter(player => player.rosterTeam === 'A' || player.rosterTeam === 'B')
            .map(player => ({
                steamId: player.steamId, name: player.name, team: player.rosterTeam,
                ...(personalStatsEnabled && {
                    stats: player.stats, finalScore: player.finalScore, scoreBreakdown: player.scoreBreakdown,
                    ...(records() && session.matchOptions.undercoverModeEnabled && session.phase === GamePhase.Scoreboard && {
                        revealed: {role:player.gameRole,
                            vote:Object.values(session.accusations?.[player.playerId] || {}).map(id=>session.players[id]?.name).filter(Boolean).join('、'),
                            votes:Object.values(session.accusations?.[player.playerId] || {}).filter(Boolean).length,
                            correct:Object.values(session.accusations?.[player.playerId] || {}).filter(id=>session.players[id]?.gameRole==='Undercover').length,
                            tasksDone:Object.values(player.taskGrid || {}).filter(t=>t.status==='Complete').length,
                            question:[session.currentQuestion,session.questionAnswer].filter(Boolean).join(' · '),
                            tasks:Object.values(player.taskGrid || {}).map(t=>t.description+' · '+t.status)}
                    }),
                }),
            })),
    };
}

interface FormalArchiveManifest {
    matchId: string;
    mapName: string;
    scoreA: number;
    scoreB: number;
    archivedAt: number;
    personalStatsEnabled?: boolean;
    winnerTeam?: RosterTeam | null;
    demos: string[];
    players: Array<{ steamId?: string; name: string; team: 'A' | 'B'; stats?: unknown; finalScore?: number; scoreBreakdown?: unknown }>;
}

export const readFormalArchive = async (matchId: unknown, steamIds: string | readonly ArchiveKey[] | undefined) => {
    if (!steamIds || !isFormalMatchId(matchId)) return undefined;
    const root = await existingArchiveRoot(process.env.CAOREN_FORMAL_ARCHIVE_ROOT);
    if (!root) return undefined;
    const owns = keysForMatch(steamIds, matchId);
    const directory = path.join(root, matchId);
    try {
        if (path.relative(directory, await fs.realpath(directory))) return undefined;
        const manifestFile = path.join(directory, 'match.json');
        if (!(await fs.lstat(manifestFile)).isFile()) return undefined;
        const manifest = JSON.parse(await fs.readFile(manifestFile, 'utf8')) as FormalArchiveManifest;
        if (!Number.isSafeInteger(manifest.archivedAt) || manifest.archivedAt <= 0 || manifest.archivedAt > Date.now()) return undefined;
        const { serverExpiresAt } = archiveRetentionDeadlines(manifest.archivedAt);
        if (Date.now() >= serverExpiresAt) return undefined;
        if (manifest.matchId !== matchId || !Array.isArray(manifest.players)
            || !manifest.players.some(player => typeof player.steamId === 'string' && owns.has(player.steamId))) return undefined;
        const demos = Array.isArray(manifest.demos) ? manifest.demos.filter(name =>
            typeof name === 'string' && fileNamePattern.test(name) && name.includes('_' + matchId + '_')) : [];
        const personalStatsEnabled = manifest.personalStatsEnabled !== false;
        return {
            directory,
            result: {
                personalStatsEnabled,
                winnerTeam: manifest.winnerTeam,
                matchId, mapName: manifest.mapName, scoreA: manifest.scoreA, scoreB: manifest.scoreB,
                archivedAt: manifest.archivedAt, serverExpiresAt, demos,
                players: manifest.players.map(({ name, team, stats, finalScore, scoreBreakdown }) => ({
                    name, team, ...(personalStatsEnabled && stats && { stats: publicMatchStats(stats) }),
                    ...(personalStatsEnabled && finalScore !== undefined && { finalScore }),
                    ...(personalStatsEnabled && scoreBreakdown && { scoreBreakdown }),
                })),
            },
        };
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code !== 'ENOENT')
            console.warn('[草台杯] 读取比赛归档失败:', error);
        return undefined;
    }
};

// Local gamemodes do not own a formal-server manifest. Only expose files with
// the full match UUID from an explicitly configured, already managed demo root.
export const recordDemoDirectory=()=>existingArchiveRoot(process.env.CAOREN_RECORDS_DEMO_ROOT);
export const localDemoName=(name:string,matchId:string)=>fileNamePattern.test(name) &&
    name.includes('_'+matchId+'_') && /^cao(?:tai|ren)cup_/.test(name);
export async function readRecordDemo(matchId:string,keys:readonly ArchiveKey[]) {
    const store=records();
    if(!store || !isFormalMatchId(matchId))return;
    try {
        const root=await recordDemoDirectory();
        if(!root)return;
        const m=await store.get(matchId);
        if(!m || m.state==='playing' || m.formal || !own(m,[...keys]))return;
        const {serverExpiresAt}=archiveRetentionDeadlines(m.end);
        if(Date.now()>=serverExpiresAt)return;
        const demos=(await fs.readdir(root,{withFileTypes:true})).filter(f=>f.isFile() &&
            localDemoName(f.name,matchId))
            .map(f=>f.name).sort();
        return {directory:root,result:{matchId,demos,serverExpiresAt,mapName:m.map,scoreA:m.a,scoreB:m.b,players:[]}};
    } catch { return; }
}

export async function isRegularArchiveDemo(directory: string, name: string): Promise<boolean> {
    if (!fileNamePattern.test(name)) return false;
    try {
        return (await fs.lstat(path.join(directory, name))).isFile();
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code === 'ENOENT') return false;
        throw error;
    }
}

export async function listFormalArchives(steamIds: readonly ArchiveKey[]) {
    const root = process.env.CAOREN_FORMAL_ARCHIVE_ROOT?.trim();
    if (!steamIds.length || !root || !path.isAbsolute(root)) return [];
    let entries;
    try {
        entries = await fs.readdir(root, { withFileTypes: true });
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code === 'ENOENT') return [];
        throw error;
    }
    const matchIds = entries.filter(entry => entry.isDirectory() && isFormalMatchId(entry.name)).map(entry => entry.name);
    const summaries = [];
    for (let offset = 0; offset < matchIds.length; offset += 16) {
        const batch = await Promise.all(matchIds.slice(offset, offset + 16).map(matchId => readFormalArchive(matchId, steamIds)));
        for (const archive of batch) {
            if (!archive) continue;
            const { matchId, mapName, scoreA, scoreB, archivedAt } = archive.result;
            summaries.push({ matchId, mapName, scoreA, scoreB, archivedAt });
        }
    }
    return summaries.sort((a, b) => b.archivedAt - a.archivedAt).slice(0, 30);
}

type ArchiveTier = 'server' | 'private';

async function existingArchiveRoot(value?: string): Promise<string | undefined> {
    const directory = value?.trim();
    if (!directory || !path.isAbsolute(directory)) return;
    const root = path.resolve(directory);
    if (path.dirname(root) === root) throw new Error('Invalid managed archive root');
    try {
        if (path.relative(root, await fs.realpath(root)) || !(await fs.lstat(root)).isDirectory())
            throw new Error('Managed archive root must be a real directory');
        return root;
    } catch (error) {
        if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
    }
}

function archiveDemos(value: unknown, matchId: string): string[] | undefined {
    if (!Array.isArray(value) || value.some(name =>
        typeof name !== 'string' || !fileNamePattern.test(name) || !name.includes('_' + matchId + '_'))) return;
    return [...new Set(value)] as string[];
}

async function pruneExpiredArchiveRoot(root: string, tier: ArchiveTier, now: number, sourceRoot?: string): Promise<number> {
    let removed = 0;
    const folders = await fs.readdir(root, { withFileTypes: true });
    for (const folder of folders) {
        const matchId = folder.name;
        if (!folder.isDirectory() || !isFormalMatchId(matchId)) continue;
        const directory = path.join(root, matchId);
        if (path.relative(directory, await fs.realpath(directory))) continue;
        const manifest = path.join(directory, 'match.json');
        const entries = await fs.readdir(directory, { withFileTypes: true });
        if (!entries.some(entry => entry.name === 'match.json' && entry.isFile())) continue;
        let record: FormalArchiveManifest;
        try { record = JSON.parse(await fs.readFile(manifest, 'utf8')); }
        catch (error) {
            if (error instanceof SyntaxError) continue;
            throw error;
        }
        if (!record || record.matchId !== matchId || !Number.isSafeInteger(record.archivedAt)
            || record.archivedAt <= 0 || record.archivedAt > now) continue;
        const deadlines = archiveRetentionDeadlines(record.archivedAt);
        if (now < (tier === 'server' ? deadlines.serverExpiresAt : deadlines.cloudExpiresAt)) continue;
        const demos = archiveDemos(record.demos, matchId);
        if (!demos || entries.some(entry => !entry.isFile() || (entry.name !== 'match.json' && !demos.includes(entry.name)))) continue;

        // Expiring a demo must never remove the last structured result.
        const store = records();
        if (store) {
            try {
                if (!(await store.get(matchId))?.formal) await store.import(record);
            } catch {
                // Keep this match's originals if its result cannot be read or saved.
                continue;
            }
        }
        for (const name of demos) {
            for (const storage of new Set([directory, sourceRoot].filter((storage): storage is string => !!storage))) {
                const file = path.join(storage, name);
                try {
                    const info = await fs.lstat(file);
                    if (info.isFile()) await fs.unlink(file);
                } catch (error) {
                    if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error;
                }
            }
        }
        await fs.unlink(manifest);
        await fs.rmdir(directory);
        removed++;
    }
    return removed;
}

export async function pruneFormalArchives(env: NodeJS.ProcessEnv = process.env, now = Date.now()): Promise<number> {
    const server = await existingArchiveRoot(env.CAOREN_FORMAL_ARCHIVE_ROOT);
    const privateArchive = await existingArchiveRoot(env.CAOREN_FORMAL_PRIVATE_ARCHIVE_ROOT);
    const demo = await existingArchiveRoot(env.CAOREN_FORMAL_DEMO_ROOT);
    if (privateArchive && (privateArchive === server || privateArchive === demo))
        throw new Error('Private archive requires a separate managed directory');
    const removed = server ? await pruneExpiredArchiveRoot(server, 'server', now, demo) : 0;
    return removed + (privateArchive ? await pruneExpiredArchiveRoot(privateArchive, 'private', now) : 0);
}

export const formalServerLifecycle = new FormalServerLifecycle(createActions());
