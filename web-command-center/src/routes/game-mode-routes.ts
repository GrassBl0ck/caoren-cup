import type { Express, Request, Response } from 'express';
import { isDuelSelection, WEB_DUEL_DISABLED_MESSAGE } from '../duel-config';
import { poolNotice } from '../entertainment-options';
import { acceptEntertainment, entertainmentFor, isEntertainment, projectEntertainment, versionOf } from '../entertainment-settings';
import { entertainmentOptionError, GAME_MODE_MANIFESTS, isLoadedGameMode, normalizeGameModeOverrides } from '../game-mode';
import { supportsFormalMatchMode } from '../match-runtime-types';
import type { ModeCommandResult } from '../plugin-command-queue';
import { GamePhase, type MatchOptions, type GameModeId } from '../types';

interface RegisterGameModeRoutesDeps {
  isMatchAdmin: (req: Request) => boolean;
  getRoom?: () => object;
  waitForModeCommand: (command: unknown) => ModeCommandResult | Promise<ModeCommandResult>;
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

export interface ModeResult {
  success: boolean;
  status?: number;
  error?: string;
  phase?: GamePhase;
  matchOptions?: MatchOptions;
  pending?: boolean;
}

const requestsDuel = (body: Request['body']): boolean =>
  isDuelSelection(body) || isDuelSelection(body?.matchOptions) || isDuelSelection(body?.gameMode);

const rejected = (status: number, error: string): ModeResult => ({ success: false, status, error });

export function registerGameModeRoutes(app: Express, deps: RegisterGameModeRoutesDeps) {
  // Both host windows must wait for the same game server acknowledgement.
  let pending = false;
  const busy = () => rejected(409, '上一条模式操作仍在等待游戏服确认。');
  function dispatch(type: string, payload: Record<string, unknown>, done: (result: ModeCommandResult) => ModeResult) {
    if (pending) return busy();
    const room = deps.getRoom?.();
    const finish = (result: ModeCommandResult) => {
      if (room !== deps.getRoom?.() || (type !== 'GAME_MODE_START' && type !== 'GAME_MODE_STOP' && deps.getPhase() !== GamePhase.Lobby)) {
        return rejected(409, '比赛状态已改变，请刷新。');
      }
      if (!result.success) return rejected(409, result.message);
      return done(result);
    };
    const result = deps.waitForModeCommand(deps.enqueuePluginCommand(type, payload));
    if (!(result instanceof Promise)) return finish(result);
    pending = true;
    return result.then(finish).finally(() => { pending = false; });
  }

  app.get('/api/match-options', (_req, res) => {
    res.json({ success: true, phase: deps.getPhase(), matchOptions: deps.ensureMatchOptions() });
  });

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

  function select(body: Request['body']) {
    if (pending) return busy();
    if (requestsDuel(body)) return rejected(400, WEB_DUEL_DISABLED_MESSAGE);
    if (deps.getPhase() !== GamePhase.Lobby) return rejected(409, '只能在大厅修改本局模式。');
    const rawOptions = body?.matchOptions && typeof body.matchOptions === 'object' ? body.matchOptions : {};
    const raw = { ...rawOptions, ...(body?.gameMode || {}), ...body };
    const current = deps.ensureMatchOptions();
    const modeId: GameModeId = raw.gameModeId ?? current.gameModeId ?? 'competitive';
    if (typeof modeId !== 'string' || !Object.prototype.hasOwnProperty.call(GAME_MODE_MANIFESTS, modeId)) {
      return rejected(400, '无效的游戏模式。');
    }
    if (modeId === 'duel') return rejected(400, WEB_DUEL_DISABLED_MESSAGE);
    if (!isLoadedGameMode(modeId, deps.getAvailableGameModes?.())) return rejected(400, '模式尚未加载：' + modeId);

    const room = deps.getRoom?.() ?? deps;
    const shared = isEntertainment(modeId) ? entertainmentFor(room) : undefined;
    const reset = body?.resetSettings === true;
    if (body?.resetSettings !== undefined && !reset) return rejected(400, '恢复请求无效。');
    if (reset && (!shared || !body.settingsVersion || current.gameModeId !== modeId ||
        raw.cvarOverrides !== undefined || raw.gameModeCvarOverrides !== undefined))
      return rejected(400, '请在当前玩法中单独恢复服主配置。');
    if (body?.settingsVersion !== undefined && (!shared || body.settingsVersion !== versionOf(shared)))
      return rejected(409, '游戏服设置已经变化，请刷新后重试。');
    // Legacy room forms include an entire old snapshot even for a team-name edit.
    // Only a direct settings action is allowed to write through to the shared store.
    const sameMode = current.gameModeId === modeId;
    if (shared && sameMode) {
      const teamEdit = ['teamAName', 'teamBName'].some(key => {
        const fallback = key === 'teamAName' ? 'A队' : 'B队';
        return typeof rawOptions[key] === 'string' &&
          (rawOptions[key].trim().slice(0, 32) || fallback) !== (current[key] || fallback);
      });
      const embedded = [rawOptions.gameModeCvarOverrides, rawOptions.cvarOverrides, body?.gameModeCvarOverrides,
        body?.gameMode?.cvarOverrides, body?.gameMode?.gameModeCvarOverrides];
      const hasSettings = (value: unknown) => value !== undefined && (value === null || typeof value !== 'object'
        || Object.keys(value).some(key => key !== 'mp_warmuptime'));
      const direct = hasSettings(body?.cvarOverrides);
      if ((direct && (!body.settingsVersion || body.matchOptions)) ||
          (embedded.some(hasSettings) && (!teamEdit || body.settingsVersion))) {
        return rejected(409, '旧表单不能保存本服玩法设置，请刷新或升级客户端后重试。');
      }
    }
    const oldSnapshot = body?.matchOptions || (!sameMode && !body?.settingsVersion);
    const submitted = shared ? (oldSnapshot ? undefined : body?.cvarOverrides)
      : (raw.cvarOverrides !== undefined ? raw.cvarOverrides : raw.gameModeCvarOverrides);
    const error = entertainmentOptionError(modeId, submitted);
    if (error) return rejected(400, error);
    const patch = normalizeGameModeOverrides(modeId, submitted);
    const editing = shared && (reset || Object.keys(patch).length > 0);
    const recovery = shared && isEntertainment(modeId) && shared.recoveryModes.includes(modeId);
    if (shared && !shared.modes[modeId] && !recovery) return rejected(409, '游戏服无法读取该模式，请服主检查原配置和设置目录。');
    if (recovery && editing && !reset) return rejected(409, '已保存的设置损坏，请先恢复服主配置。');
    if (editing && !sameMode) return rejected(409, '请先切换到对应模式。');
    if (shared && submitted && Object.keys(submitted).some(key => key !== 'mp_warmuptime' && !Object.prototype.hasOwnProperty.call(patch, key)))
      return rejected(400, '包含不支持的玩法设置。');
    const cvarOverrides = normalizeGameModeOverrides(modeId, {
      ...(sameMode ? current.gameModeCvarOverrides : {}),
      ...submitted,
    });
    // Warmup is owned by the mode; older hosts can still submit the removed control.
    const duration = GAME_MODE_MANIFESTS[modeId].defaultWarmupSeconds;
    delete cvarOverrides.mp_warmuptime;
    const options = {
      ...current, ...rawOptions, gameModeId: modeId, matchMode: 'competitive', matchController: 'caoren',
      matchRuntimeEnabled: supportsFormalMatchMode(modeId),
      gameModeWarmupSeconds: duration, gameModeCvarOverrides: cvarOverrides,
    };
    const commit = (result?: ModeCommandResult) => {
      if (shared) {
        const expected = { mode: modeId, afterRevision: editing ? shared.revision : undefined, patch, recovery: recovery && !reset };
        if (entertainmentFor(room)?.instance !== shared.instance ||
            (result && !acceptEntertainment(room, result.entertainment, 'ack', expected)))
          return rejected(409, '未收到当前游戏服的完整设置，请刷新核对。');
        projectEntertainment(room, options as MatchOptions);
      }
      const matchOptions = deps.applyMatchOptions(options);
      const warning = poolNotice(matchOptions.gameModeCvarOverrides?.css_random_cards);
      const name = GAME_MODE_MANIFESTS[modeId].displayName;
      if (reset) deps.notify(name + '已恢复服主配置。');
      else if (recovery) deps.notify(name + '设置损坏，请管理员确认恢复后再开赛。');
      else deps.notify('本局模式已选择：' + name + (warning ? '。' + warning : ''));
      deps.broadcastState();
      return { success: true, phase: deps.getPhase(), matchOptions };
    };
    if (options.matchRuntimeEnabled || (shared && sameMode && !editing && !recovery)) return commit();
    if (editing) return dispatch(reset ? 'GAME_MODE_RESET' : 'GAME_MODE_CONFIGURE', {
      modeId, cvarOverrides: patch, settingsVersion: body.settingsVersion,
      label: reset ? '恢复服主配置' : '修改玩法设置',
    }, commit);
    return dispatch('GAME_MODE_SELECT', {
      modeId, warmupSeconds: duration, cvarOverrides: shared ? {} : cvarOverrides, label: '选择 ' + modeId + ' 模式',
    }, commit);
  }

  function start(body: Request['body']) {
    if (pending) return busy();
    if (requestsDuel(body) || isDuelSelection(deps.getMatchOptions())) return rejected(400, WEB_DUEL_DISABLED_MESSAGE);
    if (deps.getPhase() !== GamePhase.Lobby) return rejected(409, '只能在大厅开始热身。');
    const matchOptions = deps.ensureMatchOptions();
    const modeId = matchOptions.gameModeId ?? 'competitive';
    if (supportsFormalMatchMode(modeId)) return rejected(409, '竞技和异能需先完成分队和选图。');
    if (body?.gameModeId && body.gameModeId !== modeId) return rejected(409, '已选模式发生变化，请刷新后重新开始。');
    if (!isLoadedGameMode(modeId, deps.getAvailableGameModes?.())) return rejected(400, '模式尚未加载：' + modeId);
    const shared = isEntertainment(modeId) && entertainmentFor(deps.getRoom?.() ?? deps);
    if (shared && !shared.modes[modeId]) return rejected(409, '游戏服未能读取此模式的设置。');
    const error = entertainmentOptionError(modeId, shared ? undefined : matchOptions.gameModeCvarOverrides);
    if (error) return rejected(400, error);
    const requestedMap = String(body?.mapName || '').trim() || undefined;
    const currentMap = deps.getCurrentMap?.()?.trim().toLowerCase();
    if (modeId === 'infection' && (!currentMap || (requestedMap && requestedMap.toLowerCase() !== currentMap))) {
      return rejected(400, '生化只能在服务器当前已启用的原版地图开赛，请先切图。');
    }
    return dispatch('GAME_MODE_START', {
      modeId, warmupSeconds: GAME_MODE_MANIFESTS[modeId].defaultWarmupSeconds,
      cvarOverrides: shared ? {} : matchOptions.gameModeCvarOverrides,
      mapName: modeId === 'infection' ? currentMap : requestedMap,
      label: '启动 ' + modeId + ' 模式',
    }, () => {
      deps.notify('游戏服已接受 ' + GAME_MODE_MANIFESTS[modeId].displayName + ' 的开赛请求。');
      return { success: true, phase: deps.getPhase(), matchOptions };
    });
  }

  function stop() {
    if (supportsFormalMatchMode(deps.getMatchOptions().gameModeId)) return rejected(409, '请通过正式比赛管理操作结束本局。');
    return dispatch('GAME_MODE_STOP', { label: '停止当前游戏模式' }, result => {
      deps.notify(result.pending ? '游戏服正在停止模式。' : '游戏服已确认停止模式。');
      return { success: true, pending: result.pending, phase: deps.getPhase(), matchOptions: deps.ensureMatchOptions() };
    });
  }

  function adminAction(action: (body: Request['body']) => ModeResult | Promise<ModeResult>) {
    return (req: Request, res: Response) => {
      if (!deps.isMatchAdmin(req)) return res.status(403).json({ success: false, error: '请先以管理员身份登录客户端。' });
      const send = ({ status, ...data }: ModeResult) => status ? res.status(status).json(data) : res.json(data);
      const result = action(req.body);
      return result instanceof Promise ? result.then(send) : send(result);
    };
  }

  app.post('/api/admin/match-options', adminAction(select));
  app.post('/api/admin/game-mode', adminAction(select));
  app.post('/api/admin/game-mode/start', adminAction(start));
  app.post('/api/admin/game-mode/stop', adminAction(stop));
  return { select, start, isPending: () => pending };
}
