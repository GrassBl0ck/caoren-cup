import type { Express, Request } from 'express';
import { isDuelSelection, WEB_DUEL_DISABLED_MESSAGE } from '../duel-config';
import { GamePhase, MatchOptions, GameModeId } from '../types';
import {
  GAME_MODE_MANIFESTS,
  isLoadedGameMode,
  normalizeGameModeId,
  normalizeGameModeOverrides,
} from '../game-mode';

interface RegisterGameModeRoutesDeps {
  isMatchAdmin: (req: Request) => boolean;
  isAbilitySyncConfirmed?: () => boolean;
  getPhase: () => GamePhase;
  getAvailableGameModes?: () => readonly GameModeId[] | undefined;
  getCurrentMap?: () => string | undefined;
  getMatchOptions: () => MatchOptions;
  ensureMatchOptions: () => MatchOptions;
  applyMatchOptions: (rawOptions: unknown) => MatchOptions;
  enqueuePluginCommand: (type: string, payload: Record<string, any>) => unknown;
  notify: (message: string) => void;
  broadcastState: () => void;
}

const canChangeMode = (phase: GamePhase) => phase === GamePhase.Lobby || phase === GamePhase.PreGameSetup;
const requestsDuel = (body: Request['body']): boolean =>
  isDuelSelection(body) || isDuelSelection(body?.matchOptions) || isDuelSelection(body?.gameMode);

export function registerGameModeRoutes(app: Express, deps: RegisterGameModeRoutesDeps) {
  app.get('/api/game-modes', (_req, res) => {
    const options = deps.ensureMatchOptions();
    res.json({
      success: true,
      phase: deps.getPhase(),
      current: options.gameModeId,
      modes: Object.values(GAME_MODE_MANIFESTS).filter(mode => mode.id !== 'duel').map(mode => ({
        ...mode,
        available: isLoadedGameMode(mode.id, deps.getAvailableGameModes?.()),
      })),
    });
  });

  app.post('/api/admin/game-mode', (req, res) => {
    if (!deps.isMatchAdmin(req)) {
      return res.status(403).json({ success: false, error: '请先以本房间管理员身份登录' });
    }
    const phase = deps.getPhase();
    if (requestsDuel(req.body)) {
      return res.status(400).json({ success: false, error: WEB_DUEL_DISABLED_MESSAGE, phase });
    }
    if (!canChangeMode(phase)) {
      return res.status(400).json({ success: false, error: 'Warmup 或正式比赛开始后不能切换模式', phase });
    }

    const rawOptions = req.body?.matchOptions && typeof req.body.matchOptions === 'object' ? req.body.matchOptions : {};
    const raw = { ...rawOptions, ...(req.body?.gameMode || {}), ...req.body };
    const modeId = normalizeGameModeId(raw.gameModeId, rawOptions);
    if (!isLoadedGameMode(modeId, deps.getAvailableGameModes?.())) {
      return res.status(400).json({ success: false, error: `模式尚未加载：${modeId}`, phase });
    }

    const matchOptions = deps.applyMatchOptions({
      ...deps.ensureMatchOptions(),
      ...rawOptions,
      gameModeId: modeId,
      matchMode: 'competitive',
      gameModeWarmupSeconds: raw.warmupSeconds ?? raw.gameModeWarmupSeconds,
      gameModeCvarOverrides: normalizeGameModeOverrides(modeId, raw.cvarOverrides ?? raw.gameModeCvarOverrides),
    });
    deps.enqueuePluginCommand('GAME_MODE_SELECT', {
      modeId,
      warmupSeconds: matchOptions.gameModeWarmupSeconds,
      cvarOverrides: matchOptions.gameModeCvarOverrides,
      label: `选择 ${modeId} 模式`,
    });
    deps.notify(`本局模式已选择：${GAME_MODE_MANIFESTS[modeId].displayName}`);
    deps.broadcastState();
    return res.json({ success: true, phase: deps.getPhase(), matchOptions });
  });

  app.post('/api/admin/game-mode/start', (req, res) => {
    if (!deps.isMatchAdmin(req)) {
      return res.status(403).json({ success: false, error: '请先以本房间管理员身份登录' });
    }
    const phase = deps.getPhase();
    if (requestsDuel(req.body) || isDuelSelection(deps.getMatchOptions())) {
      return res.status(400).json({ success: false, error: WEB_DUEL_DISABLED_MESSAGE, phase });
    }
    if (!canChangeMode(phase)) {
      return res.status(400).json({ success: false, error: '只能在大厅或赛前配置阶段开始模式', phase });
    }
    const matchOptions = deps.ensureMatchOptions();
    if (matchOptions.abilityModeEnabled === true && deps.isAbilitySyncConfirmed?.() !== true) return res.status(409).json({ success: false, error: '异能职业配置尚未确认，不能开始正式模式。' });
    if (matchOptions.matchRuntimeEnabled === true) return res.status(409).json({ success: false, error: '测试比赛运行时已选中，请使用其准备与开赛入口，不能同时启动 Core 模式。' });
    if (!isLoadedGameMode(matchOptions.gameModeId!, deps.getAvailableGameModes?.())) {
      return res.status(400).json({ success: false, error: `模式尚未加载：${matchOptions.gameModeId}`, phase });
    }
    const requestedMap = String(req.body?.mapName || '').trim() || undefined;
    const infectionMap = deps.getCurrentMap?.()?.trim().toLowerCase() || GAME_MODE_MANIFESTS.infection.requiredMap;
    if (matchOptions.gameModeId === 'infection' && requestedMap && requestedMap.toLowerCase() !== infectionMap) {
      return res.status(400).json({ success: false, error: '生化只能在服务器当前已启用的原版地图开赛，请先切图。', phase });
    }
    deps.enqueuePluginCommand('GAME_MODE_START', {
      modeId: matchOptions.gameModeId,
      warmupSeconds: matchOptions.gameModeWarmupSeconds,
      cvarOverrides: matchOptions.gameModeCvarOverrides,
      mapName: matchOptions.gameModeId === 'infection' ? infectionMap : requestedMap,
      label: `启动 ${matchOptions.gameModeId} 模式`,
    });
    deps.notify(`正在启动 ${GAME_MODE_MANIFESTS[matchOptions.gameModeId].displayName}，即将进入 Warmup。`);
    return res.json({ success: true, phase, matchOptions });
  });

  app.post('/api/admin/game-mode/stop', (req, res) => {
    if (!deps.isMatchAdmin(req)) {
      return res.status(403).json({ success: false, error: '请先以本房间管理员身份登录' });
    }
    deps.enqueuePluginCommand('GAME_MODE_STOP', { label: '停止当前游戏模式' });
    deps.notify('已请求停止当前游戏模式并恢复托管 CVar。');
    return res.json({ success: true, phase: deps.getPhase(), matchOptions: deps.ensureMatchOptions() });
  });
}
