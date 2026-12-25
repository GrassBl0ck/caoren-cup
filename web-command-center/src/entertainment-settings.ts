import { GAME_MODE_MANIFESTS, normalizeGameModeOverrides } from './game-mode';
import type { GameModeId, MatchOptions } from './types';

export type EntertainmentMode = 'random' | 'chaos';
export const isEntertainment = (mode?: GameModeId): mode is EntertainmentMode => mode === 'random' || mode === 'chaos';

interface Snapshot {
  instance: string;
  revision: number;
  modes: Partial<Record<EntertainmentMode, Record<string, string>>>;
  recoveryModes?: EntertainmentMode[];
}

// This is only a projection of Core. Never restore a write token from a website snapshot.
const projections = new WeakMap<object, Snapshot>();
export const entertainmentFor = (room: object) => projections.get(room);
export const versionOf = (snapshot: Snapshot) => snapshot.instance + ':' + snapshot.revision;

export function acceptEntertainment(room: object, input: unknown, source: 'heartbeat' | 'ack',
    expected?: { mode: GameModeId; afterRevision?: number; patch?: Record<string, string>; recovery?: boolean }): boolean {
  const previous = projections.get(room);
  // Old bridges omit the field; the web serializer emits null while Core reloads.
  // Neither is a command acknowledgement.
  if (input == null && source === 'heartbeat') {
    projections.delete(room);
    return true;
  }
  const data = input as Snapshot;
  if (typeof data?.instance !== 'string' || !/^[a-f0-9]{32}$/.test(data.instance) ||
      !Number.isSafeInteger(data.revision) || data.revision < 0 ||
      !data.modes || typeof data.modes !== 'object' || Array.isArray(data.modes)) return false;
  if (previous && data.instance === previous.instance && data.revision < previous.revision) return false;
  if (source === 'ack' && previous?.instance !== data.instance) return false;
  if (expected?.afterRevision !== undefined && data.revision <= expected.afterRevision) return false;
  if (Object.keys(data.modes).some(mode => mode !== 'random' && mode !== 'chaos')) return false;
  const modes: Snapshot['modes'] = {};
  for (const mode of ['random', 'chaos'] as const) {
    const raw = data.modes[mode];
    if (raw === undefined) continue;
    const values = normalizeGameModeOverrides(mode, raw);
    const count = GAME_MODE_MANIFESTS[mode].cvars.filter(item => item.webEditable).length;
    if (Object.keys(values).length !== count || Object.keys(raw).length !== count) return false;
    modes[mode] = values;
  }
  const recoveryModes = data.recoveryModes ?? [];
  if (!Array.isArray(recoveryModes) || recoveryModes.some(mode => !isEntertainment(mode) || modes[mode])) return false;
  if (expected?.recovery) {
    if (!isEntertainment(expected.mode) || !recoveryModes.includes(expected.mode)) return false;
  } else if (expected) {
    const confirmed = modes[expected.mode];
    if (!confirmed || Object.entries(expected.patch ?? {}).some(([key, value]) => confirmed[key] !== value)) return false;
  }
  projections.set(room, { instance: data.instance, revision: data.revision, modes, recoveryModes });
  return true;
}

export function projectEntertainment(room: object, options: MatchOptions) {
  const mode = options.gameModeId;
  const snapshot = projections.get(room);
  if (!snapshot && options.entertainmentVersion && isEntertainment(mode)) options.gameModeCvarOverrides = {};
  delete options.entertainmentVersion;
  delete options.entertainmentRecovery;
  if (!isEntertainment(mode) || !snapshot) return;
  const values = snapshot.modes[mode];
  options.gameModeCvarOverrides = { ...values };
  if (snapshot.recoveryModes?.includes(mode)) options.entertainmentRecovery = true;
  if (values || options.entertainmentRecovery) options.entertainmentVersion = versionOf(snapshot);
}
