import type { Express, Request, Response } from 'express';
import type { ModeCommandResult } from '../plugin-command-queue';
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
  getRoom?: () => object;
  waitForModeCommand: (command: unknown) => ModeCommandResult | Promise<ModeCommandResult>;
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
  let pending = false;
  function dispatch(res: Response, type: string, payload: Record<string, unknown>, done: (result: ModeCommandResult) => Response) {
    if (pending) return res.status(409).json({ success: false, error: '上一条模式操作仍在等待游戏服确认。' });
    const room = deps.getRoom?.();
    const finish = (result: ModeCommandResult) => {
      if (room !== deps.getRoom?.()) return res.status(409).json({ success: false, error: '房间已切换，请刷新。' });
      if (!result.success) return res.status(409).json({ success: false, error: result.message });
      return done(result);
    };
    const result = deps.waitForModeCommand(deps.enqueuePluginCommand(type, payload));
    if (!(result instanceof Promise)) return finish(result);
    pending = true;
    return result.then(finish).finally(() => { pending = false; });
  }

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

    const current = deps.ensureMatchOptions();
    const sameMode = current.gameModeId === modeId;
    const cvarOverrides = normalizeGameModeOverrides(modeId, {
      ...(sameMode ? current.gameModeCvarOverrides : {}),
      ...(raw.cvarOverrides ?? raw.gameModeCvarOverrides),
    });
    const duration = Number(raw.warmupSeconds ?? raw.gameModeWarmupSeconds ?? cvarOverrides.mp_warmuptime
      ?? (sameMode ? current.gameModeWarmupSeconds : undefined) ?? GAME_MODE_MANIFESTS[modeId].defaultWarmupSeconds);
    if (!Number.isInteger(duration) || duration < 1 || duration > 300)
      return res.status(400).json({ success: false, error: '热身秒数必须是 1 至 300 的整数。' });
    delete cvarOverrides.mp_warmuptime;
    const options = {
      ...current, ...rawOptions, gameModeId: modeId, matchMode: 'competitive',
      gameModeWarmupSeconds: duration, gameModeCvarOverrides: cvarOverrides,
    };
    const commit = () => {
      const matchOptions = deps.applyMatchOptions(options);
      deps.notify(`本局模式已选择：${GAME_MODE_MANIFESTS[modeId].displayName}`);
      deps.broadcastState();
      return res.json({ success: true, phase: deps.getPhase(), matchOptions });
    };
    // Hosted rooms prepare a separate server later; don't select an unrelated lobby mode.
    if (options.matchRuntimeEnabled === true && options.matchController === 'caoren' &&
        (modeId === 'competitive' || modeId === 'ability')) return commit();
    return dispatch(res, 'GAME_MODE_SELECT', {
      modeId, warmupSeconds: duration, cvarOverrides, label: `选择 ${modeId} 模式`,
    }, commit);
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
    const infectionMap = deps.getCurrentMap?.()?.trim().toLowerCase();
    if (matchOptions.gameModeId === 'infection' && (!infectionMap || (requestedMap && requestedMap.toLowerCase() !== infectionMap))) {
      return res.status(400).json({ success: false, error: '生化只能在服务器当前已启用的原版地图开赛，请先切图。', phase });
    }
    if (req.body?.gameModeId && req.body.gameModeId !== matchOptions.gameModeId)
      return res.status(409).json({ success: false, error: '已选模式发生变化，请刷新后重新开始。' });
    return dispatch(res, 'GAME_MODE_START', {
      modeId: matchOptions.gameModeId,
      warmupSeconds: matchOptions.gameModeWarmupSeconds,
      cvarOverrides: matchOptions.gameModeCvarOverrides,
      mapName: matchOptions.gameModeId === 'infection' ? infectionMap : requestedMap,
      label: `启动 ${matchOptions.gameModeId} 模式`,
    }, () => {
      deps.notify(`游戏服已接受 ${GAME_MODE_MANIFESTS[matchOptions.gameModeId!].displayName} 的开赛请求。`);
      return res.json({ success: true, phase: deps.getPhase(), matchOptions });
    });
  });

  app.post('/api/admin/game-mode/stop', (req, res) => {
    if (!deps.isMatchAdmin(req)) {
      return res.status(403).json({ success: false, error: '请先以本房间管理员身份登录' });
    }
    return dispatch(res, 'GAME_MODE_STOP', { label: '停止当前游戏模式' }, result => {
      deps.notify(result.pending ? '游戏服正在停止模式。' : '游戏服已确认停止模式。');
      return res.json({ success: true, pending: result.pending, phase: deps.getPhase(), matchOptions: deps.ensureMatchOptions() });
    });
  });
}
