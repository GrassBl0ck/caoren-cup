import { V1333_PLUGIN_ONLINE_TTL_MS } from './game-constants';
import { GAME_MODE_MANIFESTS } from './game-mode';
import type { LiveGameData, ServerActivity, ServerActivityMode } from './types';

function readMapName(value: unknown): string | undefined {
    if (typeof value !== 'string') return undefined;
    const name = value.trim();
    return name.length > 0 && name.length <= 128 && !/[\u0000-\u001f\u007f]/.test(name) ? name : undefined;
}

export function normalizeServerActivity(payload: unknown, map: unknown): ServerActivity | undefined {
    if (!payload || typeof payload !== 'object') return undefined;
    const { modeId, phase } = payload as Partial<ServerActivity>;
    if (typeof modeId !== 'string') return undefined;
    const waiting = modeId === 'warmup' || modeId === 'deathmatch';
    if (waiting) {
        if (phase !== 'waiting') return undefined;
    } else if (!Object.prototype.hasOwnProperty.call(GAME_MODE_MANIFESTS, modeId) ||
        (phase !== 'warmup' && phase !== 'live' && phase !== 'stopping')) {
        return undefined;
    }
    return { modeId: modeId as ServerActivityMode, phase, mapName: readMapName(map) };
}

export function applyServerHeartbeatObservation(live: LiveGameData, activity: ServerActivity | undefined,
    map: unknown, now: number): void {
    live.pluginConnected = true;
    live.lastPluginHeartbeatAt = now;
    live.serverActivity = activity;
    const mapName = readMapName(map);
    // The server can change maps in a waiting mode or local duel after recording a formal result.
    // Keep the scorecard's map intact; the public status reads the observation instead.
    if (mapName && activity?.phase !== 'waiting' && activity?.modeId !== 'duel') live.mapName = mapName;
}

export function currentServerActivity(live: LiveGameData | undefined, now: number): ServerActivity | undefined {
    const heartbeatAt = live?.lastPluginHeartbeatAt;
    return live?.pluginConnected === true && heartbeatAt !== undefined &&
        now - heartbeatAt < V1333_PLUGIN_ONLINE_TTL_MS ? live.serverActivity : undefined;
}
