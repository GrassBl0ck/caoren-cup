import type { RequestHandler } from 'express';
import type { IncomingHttpHeaders } from 'node:http';

// This switch controls the player interface, never authentication or permissions.
export function webPlayersEnabled(): boolean {
    const setting = process.env.CAOREN_WEB_PLAYERS;
    if (setting === '0' || setting === '1') return setting === '1';
    return process.env.CAOREN_DESKTOP_PLAY !== '1';
}

export function desktopVersion(headers: IncomingHttpHeaders): string | undefined {
    const version = headers['x-caoren-desktop-version'];
    if (typeof version === 'string' && /^\d{1,5}\.\d{1,5}\.\d{1,5}$/.test(version)) return version;
    return /(?:^|\s)Cao(?:tai|ren)CupDesktopClient\/(\d{1,5}\.\d{1,5}\.\d{1,5})(?:\s|$)/.exec(headers['user-agent'] || '')?.[1];
}

export const webPlayerGate: RequestHandler = (req, res, next) => {
    if (webPlayersEnabled()) return next();
    const path = req.path.toLowerCase().replace(/\/+$/, '') || '/';
    if (path.startsWith('/api/plugin/')) return next(); // The bridge still requires its own authenticated channel.
    const read = req.method === 'GET' || req.method === 'HEAD';
    if (read && (path === '/api/public/desktop-installer' || path === '/api/public/server-status' ||
        path === '/desktop-update' || path.startsWith('/downloads/') || path.startsWith('/official/'))) return next();
    res.vary('User-Agent');
    res.vary('X-Caoren-Desktop-Version');
    const browserLogin = path === '/api/account-auth/game-login' || path.startsWith('/api/steam-auth/') ||
        (path === '/api/player-center/steam-binding/start' && req.body?.mode === 'browser');
    if (desktopVersion(req.headers) && !browserLogin) return next();
    res.set('Cache-Control', 'private, no-store');
    if (read && (path === '/' || path === '/index.html' || path === '/rules' || path === '/rules.html' ||
        path === '/privacy.html' || path === '/js/client-theme.js' || path === '/favicon.ico' ||
        /^\/(?:css|assets|fonts|images|icons)\//.test(path))) return next();
    if (read && (!path.startsWith('/api/') || path.startsWith('/api/steam-auth/'))) return res.redirect(303, '/');
    return res.status(403).json({ success: false, error: 'web_players_paused' });
};
