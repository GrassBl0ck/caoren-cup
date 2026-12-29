import fs from 'fs';
import path from 'path';
import type { Request, Express } from 'express';
import { sanitizeAnnouncementHtml } from '../announcement-html';
import { writePrivateFile } from '../identity/private-store-files';

export type LobbyAnnouncement = {
  enabled: boolean;
  title: string;
  html: string;
  updatedAt: number | null;
};

type RegisterLobbyAnnouncementRoutesDeps = {
  isMatchAdmin: (req: Request) => boolean;
  notify: (message: string) => void;
  broadcastAnnouncement: (announcement: LobbyAnnouncement) => void;
};

const ANNOUNCEMENT_DIR = path.resolve(__dirname, '..', '..', 'runtime');
const ANNOUNCEMENT_PATH = path.join(ANNOUNCEMENT_DIR, 'lobby-announcement.json');
const MAX_TITLE_LENGTH = 40;
const MAX_HTML_LENGTH = 12000;

const DEFAULT_ANNOUNCEMENT: LobbyAnnouncement = {
  enabled: false,
  title: '大厅公告',
  html: '',
  updatedAt: null,
};

export const sanitizeLobbyAnnouncementHtml = (rawHtml: unknown) =>
  sanitizeAnnouncementHtml(rawHtml, MAX_HTML_LENGTH);

const normalizeAnnouncement = (raw: any, updatedAt = Date.now()): LobbyAnnouncement => {
  const title = String(raw?.title || DEFAULT_ANNOUNCEMENT.title).trim().slice(0, MAX_TITLE_LENGTH);
  return {
    enabled: raw?.enabled === true,
    title: title || DEFAULT_ANNOUNCEMENT.title,
    html: sanitizeLobbyAnnouncementHtml(raw?.html),
    updatedAt,
  };
};

export const readLobbyAnnouncement = (): LobbyAnnouncement => {
  if (!fs.existsSync(ANNOUNCEMENT_PATH)) return { ...DEFAULT_ANNOUNCEMENT };
  try {
    const parsed = JSON.parse(fs.readFileSync(ANNOUNCEMENT_PATH, 'utf8'));
    return normalizeAnnouncement(parsed, Number(parsed?.updatedAt) || null);
  } catch (err) {
    console.warn('[LobbyAnnouncement] failed to read announcement:', err);
    return { ...DEFAULT_ANNOUNCEMENT };
  }
};

const saveLobbyAnnouncement = (announcement: LobbyAnnouncement) => {
  writePrivateFile(fs, ANNOUNCEMENT_PATH, JSON.stringify(announcement, null, 2));
};

export function registerLobbyAnnouncementRoutes(app: Express, deps: RegisterLobbyAnnouncementRoutesDeps) {
  app.get('/api/lobby-announcement', (_req, res) => {
    res.json({
      success: true,
      announcement: readLobbyAnnouncement(),
    });
  });

  app.post('/api/admin/lobby-announcement', (req, res) => {
    if (!deps.isMatchAdmin(req)) {
      return res.status(401).json({
        success: false,
        error: '管理员会话已失效',
      });
    }

    const announcement = normalizeAnnouncement(req.body?.announcement || {});
    try {
      saveLobbyAnnouncement(announcement);
    } catch {
      return res.status(503).json({ success: false, error: '大厅公告未能保存，原公告不变，请稍后重试。' });
    }
    deps.notify(announcement.enabled ? '大厅公告已更新。' : '大厅公告已隐藏。');
    deps.broadcastAnnouncement(announcement);

    res.json({
      success: true,
      announcement,
    });
  });
}
