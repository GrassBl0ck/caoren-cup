import { hasPluginHeader } from './plugin-auth';
import { webPlayersEnabled } from './web-player-access';
import type { QuickPlayAccess } from './quick-play';
import express from 'express';
import crypto from 'node:crypto';
import { GamePhase } from './types';
import { getSession } from './session-manager';
import { currentServerActivity } from './server-activity';
import { formalServerLifecycle } from './formal-server-lifecycle';
import { normalizeSteamId, normalizeLoginText } from './player-utils';
import {
    V1333_GAME_LOGIN_CODE_TTL_SECONDS,
    V1333_PLUGIN_ONLINE_TTL_MS,
    V1333_GAME_SERVER_CONNECT_URL,
} from './game-constants';

type GameCodePurpose = 'bind' | 'login';

interface GameLoginTicket {
    purpose: GameCodePurpose;
    code: string;
    steamId: string;
    name: string;
    expiresAt: number;
}

const v1333GameLoginTickets = new Map<string, GameLoginTicket>();

const v1333MakeGameLoginCode = (): string => {
    const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
    for (let attempt = 0; attempt < 20; attempt++) {
        let code = '';
        for (let index = 0; index < 6; index++) code += alphabet[crypto.randomInt(alphabet.length)];
        if (!v1333GameLoginTickets.has(code)) return code;
    }
    throw new Error('game_code_capacity');
};

const v1333CleanupGameLoginTickets = () => {
    const now = Date.now();
    for (const [code, ticket] of v1333GameLoginTickets.entries()) {
        if (ticket.expiresAt <= now) v1333GameLoginTickets.delete(code);
    }
};

export const v1333IssueGameLoginCode = (steamIdRaw: unknown, nameRaw: unknown, purpose: GameCodePurpose = 'bind'): GameLoginTicket => {
    if (purpose !== 'bind' && purpose !== 'login') throw new Error('invalid purpose');
    v1333CleanupGameLoginTickets();
    const steamId = normalizeSteamId(steamIdRaw);
    if (!steamId || !/^7656119\d{10}$/.test(steamId) || BigInt(steamId) <= 76561197960265728n) throw new Error('invalid steamId');
    const name = normalizeLoginText(nameRaw) || `Steam ${steamId.slice(-6)}`;
    for (const [oldCode, ticket] of v1333GameLoginTickets.entries()) {
        if (ticket.steamId === steamId && ticket.purpose === purpose) v1333GameLoginTickets.delete(oldCode);
    }
    const ticket = {
        purpose,
        code: v1333MakeGameLoginCode(),
        steamId,
        name,
        expiresAt: Date.now() + V1333_GAME_LOGIN_CODE_TTL_SECONDS * 1000,
    };
    v1333GameLoginTickets.set(ticket.code, ticket);
    return ticket;
};

// 旧插件只能签发绑定码。用途不匹配不会消费另一流程的票据。
export const v1333ConsumeGameLoginTicket = (codeRaw: unknown, purpose: GameCodePurpose = 'bind'): GameLoginTicket | undefined => {
    v1333CleanupGameLoginTickets();
    const code = normalizeLoginText(codeRaw).toUpperCase();
    if (!code) return undefined;
    const ticket = v1333GameLoginTickets.get(code);
    if (!ticket || ticket.purpose !== purpose) return undefined;
    v1333GameLoginTickets.delete(code);
    return ticket.expiresAt <= Date.now() ? undefined : ticket;
};

export function registerGameCodeLogin(app: express.Express, deps: { quickPlay?: QuickPlayAccess }) {
    app.get('/api/public/server-status', (_req, res) => {
        res.set('Cache-Control', 'no-store');
        const session = getSession();
        const live = session.liveGameData;
        const lastHeartbeatAt = live?.lastPluginHeartbeatAt || null;
        const now = Date.now();
        const heartbeatFresh = !!lastHeartbeatAt && now - Number(lastHeartbeatAt) < V1333_PLUGIN_ONLINE_TTL_MS;
        const pluginReady = live?.pluginConnected === true && heartbeatFresh;
        const serverActivity = currentServerActivity(live, now);
        // Restoring a competitive lobby enables match controls before any server is reserved.
        const unreserved = !session.formalServer || session.formalServer.stage === 'closed';
        const ordinaryLobby = session.phase === GamePhase.Lobby && !session.matchRuntime && unreserved;
        const joinAllowed = !!V1333_GAME_SERVER_CONNECT_URL && (ordinaryLobby
            || !formalServerLifecycle.isAvailableFor(session)
            || session.matchOptions?.matchRuntimeEnabled !== true
            || (pluginReady && session.formalServer?.matchId === session.matchId && session.formalServer.stage === 'ready'));
        // A ready match can reuse the ordinary server's address, but only its players should be directed there.
        const access = deps.quickPlay?.snapshot() ?? { quickPlayOpen: false, quickPlayRevision: 0 };
        const casualJoinAllowed = access.quickPlayOpen && pluginReady && joinAllowed && unreserved;
        res.json({
            success: true,
            ...access,
            matchId: session.matchId,
            online: pluginReady,
            pluginReady,
            joinAllowed,
            casualJoinAllowed,
            pluginConnected: live?.pluginConnected === true,
            heartbeatFresh,
            lastHeartbeatAt,
            mapName: serverActivity?.mapName || live?.mapName || '',
            serverActivity: serverActivity ?? null,
            connectUrl: V1333_GAME_SERVER_CONNECT_URL,
            connectUrlConfigured: !!V1333_GAME_SERVER_CONNECT_URL,
        });
    });

    app.post('/api/plugin/account-register', async (req, res) => {
        if (!hasPluginHeader(req)) {
            return res.status(401).json({ success: false, error: '插件认证失败' });
        }
        return res.status(410).json({ success: false, error: 'account_registration_on_web' });
    });

    app.post('/api/plugin/game-login-code', (req, res) => {
        if (!hasPluginHeader(req)) {
            return res.status(401).json({ success: false, error: '插件认证失败' });
        }
        if (!webPlayersEnabled() && (req.body?.purpose === 'login' || process.env.CAOREN_DESKTOP_PLAY === '1'))
            return res.status(403).json({ success: false, error: 'web_players_paused' });
        try {
            res.set('Cache-Control', 'no-store');
            const ticket = v1333IssueGameLoginCode(req.body?.steamId, req.body?.name, req.body?.purpose);
            return res.json({
                success: true,
                code: ticket.code,
                purpose: ticket.purpose,
                expiresInSeconds: V1333_GAME_LOGIN_CODE_TTL_SECONDS,
                steamId: ticket.steamId,
                name: ticket.name,
            });
        } catch (error) {
            return res.status(400).json({
                success: false,
                error: error instanceof Error ? error.message : 'failed to create game login code',
            });
        }
    });
}
