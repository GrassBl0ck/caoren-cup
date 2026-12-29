import { v4 as uuidv4 } from 'uuid';

import { getSession } from './session-manager';
import { canEnqueueServerCommand } from './match-command-policy';
import { recordGameActivity } from './game-inactivity-watchdog';

export type BridgeCommandStatus = 'queued' | 'sent' | 'acked';

export interface BridgeCommand {
  id: string;
  type: string;
  payload: Record<string, any>;
  status: BridgeCommandStatus;
  createdAt: number;
  sentAt?: number;
  ackedAt?: number;
  sendAttempts: number;
  lastSentAt?: number;
}

export interface PluginCommandQueueSummaryItem {
  id: string;
  type: string;
  status: BridgeCommandStatus;
  label: unknown;
  moduleId: unknown;
  createdAt: number;
  sentAt?: number;
  ackedAt?: number;
  sendAttempts: number;
}

const PLUGIN_COMMAND_TTL_MS = Math.max(
  30_000,
  Number(process.env.PLUGIN_COMMAND_TTL_MS || 5 * 60 * 1000)
);

const PLUGIN_COMMAND_RESEND_AFTER_MS = Math.max(
  1_000,
  Number(process.env.PLUGIN_COMMAND_RESEND_AFTER_MS || 10_000)
);

const PLUGIN_COMMAND_MAX_SEND_ATTEMPTS = Math.max(
  1,
  Number(process.env.PLUGIN_COMMAND_MAX_SEND_ATTEMPTS || 3)
);

const pluginCommandQueue: BridgeCommand[] = [];

export const cancelPluginCommands = (
  predicate: (command: Readonly<BridgeCommand>) => boolean
): number => {
  let removed = 0;
  for (let index = pluginCommandQueue.length - 1; index >= 0; index--) {
    if (!predicate(pluginCommandQueue[index])) continue;
    pluginCommandQueue.splice(index, 1);
    removed++;
  }
  return removed;
};

const refreshRetryableCommands = (now: number) => {
  for (const cmd of pluginCommandQueue) {
    if (cmd.status !== 'sent') continue;
    if (cmd.sendAttempts >= PLUGIN_COMMAND_MAX_SEND_ATTEMPTS) continue;
    const lastSentAt = cmd.lastSentAt || cmd.sentAt || cmd.createdAt;
    if (now - lastSentAt >= PLUGIN_COMMAND_RESEND_AFTER_MS) {
      cmd.status = 'queued';
    }
  }
};

export const prunePluginCommandQueue = () => {
  const now = Date.now();
  refreshRetryableCommands(now);

  for (let i = pluginCommandQueue.length - 1; i >= 0; i--) {
    const cmd = pluginCommandQueue[i];
    const maxAge = cmd.status === 'acked' ? 30_000 : PLUGIN_COMMAND_TTL_MS;

    if (now - cmd.createdAt > maxAge) pluginCommandQueue.splice(i, 1);
  }
};

export const enqueuePluginCommand = (
  type: string,
  payload: Record<string, any>,
  coalesceWithPrevious?: (previous: Readonly<BridgeCommand>) => boolean
): BridgeCommand => {
  prunePluginCommandQueue();

  if (type === 'EXECUTE_SERVER_COMMAND') {
    const command = String(payload?.command || '');
    const policy = canEnqueueServerCommand(getSession(), command);
    if (!policy.allowed) {
      throw new Error(policy.reason || '当前比赛模式不允许下发该服务器命令。');
    }
  }

  const previous = pluginCommandQueue[pluginCommandQueue.length - 1];
  if (previous?.type === type && previous.status === 'queued' && previous.sendAttempts === 0
    && coalesceWithPrevious?.(previous)) return previous;

  const cmd: BridgeCommand = {
    id: uuidv4(),
    type,
    payload,
    status: 'queued',
    createdAt: Date.now(),
    sendAttempts: 0,
  };

  pluginCommandQueue.push(cmd);
  recordGameActivity(getSession(), cmd.createdAt);
  return cmd;
};

export const takeQueuedPluginCommands = () => {
  prunePluginCommandQueue();

  const now = Date.now();
  const commands = pluginCommandQueue.filter(cmd => cmd.status === 'queued');

  for (const cmd of commands) {
    cmd.status = 'sent';
    cmd.sentAt = cmd.sentAt || now;
    cmd.lastSentAt = now;
    cmd.sendAttempts += 1;
  }

  return commands.map(cmd => ({
    id: cmd.id,
    type: cmd.type,
    payload: cmd.payload,
  }));
};

export interface ModeCommandResult {
  entertainment?: unknown;
  success: boolean;
  message: string;
  pending?: boolean;
}

const modeReplies = new Map<string, (result: ModeCommandResult) => void>();

// A queue ACK alone means consumed, not necessarily applied. Old bridges and
// timeouts must not turn a rejection into a success in the lobby.
export function waitForModeCommand(command: unknown, timeoutMs = 18000): Promise<ModeCommandResult> {
  const id = (command as BridgeCommand | undefined)?.id;
  if (!id || !getPluginCommand(id)?.type.startsWith('GAME_MODE_'))
    return Promise.resolve({ success: false, message: '模式指令未能入队。' });
  return new Promise(resolve => {
    const timer = setTimeout(() => {
      modeReplies.delete(id);
      cancelPluginCommands(item => item.id === id);
      resolve({ success: false, message: '未收到游戏服确认，请刷新服务器状态后再试。' });
    }, timeoutMs);
    modeReplies.set(id, result => {
      clearTimeout(timer);
      modeReplies.delete(id);
      resolve(result);
    });
  });
}

export const ackPluginCommand = (commandId: unknown, modeResult?: Partial<ModeCommandResult>): boolean => {
  prunePluginCommandQueue();

  const id = String(commandId || '').trim();
  if (!id) return false;

  const cmd = pluginCommandQueue.find(item => item.id === id);
  if (!cmd) return false;

  const isNewAcknowledgement = cmd.status !== 'acked';
  cmd.status = 'acked';
  cmd.ackedAt = Date.now();
  if (isNewAcknowledgement) {
    recordGameActivity(getSession(), cmd.ackedAt);
    modeReplies.get(id)?.({
      ...(modeResult?.entertainment !== undefined ? { entertainment: modeResult.entertainment } : {}),
      success: modeResult?.success === true,
      pending: modeResult?.pending === true,
      message: typeof modeResult?.message === 'string' && modeResult.message
        ? modeResult.message.slice(0, 300) : '游戏服没有返回执行结果，请刷新状态。',
    });
  }
  return true;
};

export const getPluginCommand = (commandId: unknown): Readonly<BridgeCommand> | undefined => {
  prunePluginCommandQueue();
  const id = String(commandId || '').trim();
  if (!id) return undefined;
  return pluginCommandQueue.find(item => item.id === id);
};

export const getPluginCommandQueueSummary = (): PluginCommandQueueSummaryItem[] => {
  prunePluginCommandQueue();

  return pluginCommandQueue.map(cmd => ({
    id: cmd.id,
    type: cmd.type,
    status: cmd.status,
    label: cmd.payload?.label,
    moduleId: cmd.payload?.moduleId,
    createdAt: cmd.createdAt,
    sentAt: cmd.sentAt,
    ackedAt: cmd.ackedAt,
    sendAttempts: cmd.sendAttempts,
  }));
};
