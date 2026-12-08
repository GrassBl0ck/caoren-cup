import type { Express, Request } from 'express';
import { GamePhase, GameModeId, MatchOptions } from '../types';
import { GAME_MODE_MANIFESTS, isLoadedGameMode } from '../game-mode';
import { isDuelSelection, WEB_DUEL_DISABLED_MESSAGE } from '../duel-config';

type RegisterMatchOptionsRoutesDeps = {
  isMatchAdmin: (req: Request) => boolean;
  getPhase: () => GamePhase;
  getAvailableGameModes?: () => readonly GameModeId[] | undefined;
  ensureMatchOptions: () => MatchOptions;
  applyMatchOptions: (rawOptions: unknown) => MatchOptions;
  notify: (message: string) => void;
  broadcastState: () => void;
};

export function registerMatchOptionsRoutes(app: Express, deps: RegisterMatchOptionsRoutesDeps) {
  app.get('/api/match-options', (_req, res) => {
    res.json({
      success: true,
      phase: deps.getPhase(),
      matchOptions: deps.ensureMatchOptions(),
    });
  });

  app.post('/api/admin/match-options', (req, res) => {
    if (!deps.isMatchAdmin(req)) {
      return res.status(403).json({
        success: false,
        error: '请先以本房间管理员身份登录',
      });
    }

    const phase = deps.getPhase();

    const rawOptions = req.body?.matchOptions || {};
    if (isDuelSelection(rawOptions) || isDuelSelection(req.body)) {
      return res.status(400).json({
        success: false,
        error: WEB_DUEL_DISABLED_MESSAGE,
        phase,
      });
    }

    if (phase !== GamePhase.Lobby) {
      return res.status(400).json({
        success: false,
        error: '只能在大厅阶段修改本局模式',
        phase,
      });
    }

    const modeId = rawOptions.gameModeId;
    if ((modeId === 'chaos' || modeId === 'infection') && !isLoadedGameMode(modeId, deps.getAvailableGameModes?.())) {
      return res.status(400).json({ success: false, error: `${GAME_MODE_MANIFESTS[modeId].displayName}插件尚未加载`, phase });
    }
    const matchOptions = deps.applyMatchOptions(rawOptions);

    deps.notify(
      `本局模式已更新：竞技模式，控制器 ${matchOptions.matchController === 'caoren' ? '草人杯' : 'MatchZy'}，卧底模式${matchOptions.undercoverModeEnabled ? '开启' : '关闭'}，CaorenCup 修改${matchOptions.caorenModifiersEnabled ? '开启' : '关闭'}`
    );

    deps.broadcastState();

    res.json({
      success: true,
      phase: deps.getPhase(),
      matchOptions,
    });
  });
}
