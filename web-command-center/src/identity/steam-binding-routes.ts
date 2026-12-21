import { playIds, validSteam } from './desktop-play';
import { registerDesktopArrivals } from './desktop-arrival';
import type { PlayerCenterSessionStore } from './player-center-session-store';
import type { GameSession } from '../types';
import { randomBytes } from 'node:crypto';
import type { Express, Request, RequestHandler, Response } from 'express';
import type { LobbyIdentityService } from './identity-service';
import { isVerifiedSteamIdentity, verifiedSteamIds, type IdentityRecord } from './identity-types';
import { steamProvider, steamOpenIdUrl, verifySteamOpenIdAssertion } from './steam-openid';

export type CenterSession = { identityId: string; sessionId: string; playerOnly?: true; accountUpdatedAt?: number; currentDeviceTokenId?: string };
type BindingFlow = CenterSession & { steamId?: string; browser: boolean; expiresAt: number; verified: boolean };

export interface BindingDependencies {
    service: LobbyIdentityService;
    authenticate: (req: Request, res: Response) => Promise<CenterSession | undefined>;
    sameOrigin: RequestHandler;
    publicOrigin?: string;
    desktopPlay?: boolean;
    sessions?: PlayerCenterSessionStore;
    getSession?: () => GameSession;
    proxyUrl?: string;
    verify?: typeof verifySteamOpenIdAssertion;
    onBound?: (identity: IdentityRecord) => Promise<boolean>;
}

const PREFIX = '/api/player-center/steam-binding';
const STEAM_ID = /^7656119\d{10}$/;

function getOrigin(raw: string | undefined): string | undefined {
    try {
        if (!raw) return;
        const url = new URL(raw);
        if (url.protocol === 'https:' && !url.username && !url.password && url.pathname === '/' && !url.search && !url.hash) {
            return url.origin;
        }
    } catch { /* Invalid configuration leaves browser authorization unavailable. */ }
}

export function registerSteamBindingRoutes(app: Express, dependencies: BindingDependencies): void {
    const origin = getOrigin(dependencies.publicOrigin);
    const provider = steamProvider(dependencies.proxyUrl);
    const available = !!origin && provider.enabled;
    const flows = new Map<string, BindingFlow>();
    const verify = dependencies.verify ?? verifySteamOpenIdAssertion;
    const callbackUrl = (flowId: string) => `${origin}${PREFIX}/callback?flow=${flowId}`;

    const matchesSite = (req: Request) => !!origin && req.secure && `${req.protocol}://${req.get('host')}` === origin;
    const authorizedOrigin = (req: Request) => available && matchesSite(req);
    const desktop = (req: Request, session: CenterSession) => dependencies.desktopPlay &&
        matchesSite(req) && !session.playerOnly && /^\d+\.\d+\.\d+$/.test(req.get('X-Caoren-Desktop-Version') || '');
    const error = (res: Response, status: number, code: string) =>
        res.status(status).json({ success: false, error: code });
    app.use(PREFIX, (_req, res, next) => {
        res.setHeader('Cache-Control', 'no-store');
        next();
    });
    if (dependencies.desktopPlay && dependencies.sessions && dependencies.getSession) {
        registerDesktopArrivals(app, dependencies, dependencies.sessions, dependencies.getSession, desktop);
    }

    function expireFlows(now: number): void {
        for (const [id, flow] of flows) if (flow.expiresAt <= now) flows.delete(id);
    }

    app.get(PREFIX, async (req, res) => {
        const session = await dependencies.authenticate(req, res);
        if (!session) return;
        const identity = dependencies.service.getIdentity(session.identityId);
        res.json({ success: true, available: authorizedOrigin(req), steamIds: desktop(req, session) ? playIds(identity) : verifiedSteamIds(identity) });
    });

    app.post(`${PREFIX}/start`, dependencies.sameOrigin, async (req, res) => {
        if (!matchesSite(req)) return error(res, 503, 'steam_binding_unavailable');
        const session = await dependencies.authenticate(req, res);
        if (!session) return;
        const steamId: unknown = req.body?.steamId;
        if (req.body?.identityId !== undefined && req.body.identityId !== session.identityId)
            return error(res, 403, 'account_unavailable');
        const browser = req.body?.mode === 'browser' && steamId === undefined;
        if ((!dependencies.desktopPlay || browser) && !available) return error(res, 503, 'steam_binding_unavailable');
        if (!browser && (typeof steamId !== 'string' || !STEAM_ID.test(steamId))) return error(res, 400, 'steam_id_invalid');
        const identity = dependencies.service.getIdentity(session.identityId);
        if (identity && typeof steamId === 'string' && isVerifiedSteamIdentity(identity, steamId)) return res.json({ success: true, alreadyBound: true });
        if (dependencies.desktopPlay && !browser) {
            if (!desktop(req, session)) return error(res, 403, 'desktop_required');
            if (!validSteam(steamId)) return error(res, 400, 'steam_id_invalid');
            try {
                const pendingProfile = await dependencies.service.claimDesktopSteam(session.identityId, session.accountUpdatedAt, steamId, true);
                for (const [id, flow] of flows) if (flow.identityId === session.identityId) flows.delete(id);
                return res.json({ success: true, alreadyBound: true, source: 'desktop', pendingProfile });
            } catch (err) {
                const reason = err instanceof Error ? err.message : '';
                if (reason === 'steam_identity_in_use') return error(res, 409, reason);
                if (reason === 'account_unavailable' || reason === 'age_confirmation_required') return error(res, 403, reason);
                return error(res, 503, 'steam_binding_unavailable');
            }
        }
        const now = Date.now();
        expireFlows(now);
        for (const [id, flow] of flows) if (flow.identityId === session.identityId) flows.delete(id);
        const flowId = randomBytes(24).toString('base64url');
        const expiresAt = now + 5 * 60_000;
        flows.set(flowId, { identityId: session.identityId, sessionId: session.sessionId, browser, steamId: typeof steamId === 'string' ? steamId : undefined, expiresAt, verified: false });
        return res.json({ success: true, flowId, expiresAt, authUrl: steamOpenIdUrl(callbackUrl(flowId), origin!) });
    });

    app.get(`${PREFIX}/callback`, async (req, res) => {
        if (!authorizedOrigin(req)) return res.status(503).end();
        res.setHeader('Referrer-Policy', 'no-referrer');
        expireFlows(Date.now());
        const query = new URL(req.originalUrl, origin).searchParams;
        const ids = query.getAll('flow');
        const flowId = ids[0];
        const flow = ids.length === 1 ? flows.get(flowId) : undefined;
        if (!flow || flow.verified) return res.status(409).type('text').send('这次 Steam 绑定已经结束，请返回草台杯。');
        if (flow.browser) {
            const session = await dependencies.authenticate(req, res);
            if (!session) return;
            if (session.identityId !== flow.identityId || session.sessionId !== flow.sessionId) {
                return res.status(403).type('text').send('请使用发起绑定的草台杯账号和浏览器重试。');
            }
        }
        query.delete('flow');
        const claimedSteamId = query.get('openid.claimed_id');
        if (!flow.browser && claimedSteamId !== `https://steamcommunity.com/openid/id/${flow.steamId}` &&
            claimedSteamId !== `http://steamcommunity.com/openid/id/${flow.steamId}`) {
            return res.status(400).type('text').send('授权的 Steam 账号与客户端检测的账号不同，请切到正确的账号重试。');
        }
        const steamId = await verify(query, callbackUrl(flowId), provider.send);
        if (flows.get(flowId) !== flow || flow.expiresAt <= Date.now() || !steamId || (!flow.browser && steamId !== flow.steamId)) {
            return res.status(400).type('text').send('Steam 校验失败，请返回草台杯后重试。');
        }
        flow.steamId = steamId;
        flow.verified = true;
        if (flow.browser) return res.redirect(303, '/room');
        return res.type('text').send('Steam 校验通过。请回到草台杯客户端完成绑定。');
    });

    app.post(`${PREFIX}/complete`, dependencies.sameOrigin, async (req, res) => {
        if (!authorizedOrigin(req)) return error(res, 503, 'steam_binding_unavailable');
        const session = await dependencies.authenticate(req, res);
        if (!session) return;
        expireFlows(Date.now());
        const flowId: unknown = req.body?.flowId;
        if (typeof flowId !== 'string') return error(res, 400, 'steam_binding_expired');
        const flow = flows.get(flowId);
        if (!flow || flow.identityId !== session.identityId || flow.sessionId !== session.sessionId) {
            return error(res, 409, 'steam_binding_expired');
        }
        if (!flow.verified || !flow.steamId) return res.status(202).json({ success: false, pending: true });
        flows.delete(flowId);
        try {
            const identity = await dependencies.service.linkVerifiedSteamIdentity(session.identityId, flow.steamId);
            // Binding is already committed. A file write failure must not turn it into a failed binding.
            const avatarSync = await dependencies.onBound?.(identity).catch(() => false);
            return res.json({ success: true, steamId: flow.steamId, ...(avatarSync === false && { avatarSyncPending: true }) });
        } catch (err) {
            const reason = err instanceof Error ? err.message : '';
            const known = ['steam_identity_in_use', 'steam_profile_in_room', 'blocked_for_session'];
            return error(res, 409, known.includes(reason) ? reason : 'steam_binding_failed');
        }
    });
}
