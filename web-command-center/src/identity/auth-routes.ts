import { PLAYER_CENTER_COOKIE, readPlayerCookie } from './session-cookies';
import { canPlay, linkedProfileIds, playIds } from './desktop-play';
import { gameAvatars, syncSavedGameAvatar } from '../game-avatars';
import express from 'express';
import path from 'node:path';
import { getSession } from '../session-manager';
import {
    AccountRecoveryTicket,
    EphemeralTicketService,
    isDeviceAuthTransportAllowed,
    isLoopbackAddress,
    PlayerCenterBootstrapTicket,
    PlayerCenterMatchSocketTicket,
} from './auth-core';
import {
    accountRecoveryTickets,
    accountEmailCodes,
    lobbyIdentityService,
    playerCenterBootstrapTickets,
    playerCenterMatchSocketTickets,
    playerCenterSessionStore,
} from './identity-runtime';
import { LobbyIdentityService } from './identity-service';
import { AccountLoginGuard, validateAccountPassword } from './password-auth';
import { PlayerCenterSessionRecord, PlayerCenterSessionStore } from './player-center-session-store';
import { LobbyMembershipRecord, verifiedSteamIds } from './identity-types';
import { desktopRoomAdmins } from '../desktop-formal-room';
import { EmailAuthError, EmailCodeService, EmailCodePurpose } from './email-codes';
import { normalizeEmail } from './email-address';
import { records } from '../records/store';
import { query as queryRecords } from '../records/query';
import { isRegularArchiveDemo, listFormalArchives, readFormalArchive, readRecordDemo } from '../formal-server-lifecycle';
import { registerSteamBindingRoutes } from './steam-binding-routes';
import { registerDesktopRoomRoutes, type DesktopRoomDependencies } from './desktop-room-routes';
import { desktopVersion, webPlayersEnabled } from '../web-player-access';


// This chooses the session's interface. Hosting also requires a configured admin account and verified Steam identity.
const usesPlayerView = (req: express.Request) =>
    req.query.view === 'player' || !/\b(?:CaorenCupDesktopClient|Electron)\/\d/.test(req.get('User-Agent') || '');

const defaultAccountLoginGuard = new AccountLoginGuard();

export interface IdentityAuthRouteDependencies {
    service?: LobbyIdentityService;
    getSession?: typeof getSession;
    accountLoginGuard?: AccountLoginGuard;
    desktopLoginGuard?: AccountLoginGuard;
    playerCenterBootstrapTickets?: EphemeralTicketService<PlayerCenterBootstrapTicket>;
    playerCenterMatchSocketTickets?: EphemeralTicketService<PlayerCenterMatchSocketTicket>;
    playerCenterSessionStore?: PlayerCenterSessionStore;
    accountRecoveryTickets?: EphemeralTicketService<AccountRecoveryTicket>;
    getPlayerCenterMatchStatus?: () => 'waiting' | 'started' | 'ended';
    onPlayerCenterSessionsRevoked?: (event: {
        identityId: string;
        preserveSessionId?: string;
        revokedSessionId?: string;
    }) => void | Promise<void>;
    onPlayerCenterMatchJoined?: (membership: LobbyMembershipRecord) => void | Promise<void>;
    onAccountErased?: (identityId: string) => void | Promise<void>;
    onPlayerCenterMatchLeft?: (identityId: string, membershipId: string) => void | Promise<void>;
    consumeGameLoginTicket?: (code: unknown, purpose?: 'bind' | 'login') => { steamId: string; name: string; purpose?: 'bind' | 'login' } | undefined;
    desktopRoomActions?: Pick<DesktopRoomDependencies, 'quickPlay' | 'hasMatchSocket' | 'publish' | 'start' | 'changeMode' | 'warmup' | 'modeBusy'>;
    emailCodes?: EmailCodeService;
    onDesktopAuthAudit?: (event: {
        action: 'account_login' | 'device_login' | 'rotation_confirm' | 'logout';
        outcome: 'success' | 'rejected';
        reason?: string;
        identityId?: string;
        tokenId?: string;
        transport: 'https' | 'http_unencrypted';
    }) => void;
}

const bearerToken = (req: express.Request): string => {
    const authorization = String(req.header('authorization') || '');
    return authorization.startsWith('Bearer ') ? authorization.slice(7).trim() : '';
};

const requestIsSecure = (req: express.Request): boolean => req.secure;

const setPlayerCenterCookie = (req: express.Request, res: express.Response, rawToken: string, maxAge?: number) => {
    res.cookie(PLAYER_CENTER_COOKIE, rawToken, {
        httpOnly: true,
        sameSite: 'lax',
        secure: requestIsSecure(req),
        path: '/',
        maxAge,
    });
};

const clearPlayerCenterCookie = (req: express.Request, res: express.Response) => {
    res.clearCookie(PLAYER_CENTER_COOKIE, {
        httpOnly: true,
        sameSite: 'lax',
        secure: requestIsSecure(req),
        path: '/',
    });
};

const deviceAuthAllowed = (req: express.Request): boolean =>
    (requestIsSecure(req) || isLoopbackAddress(req.socket.remoteAddress)) && isDeviceAuthTransportAllowed({
    production: process.env.NODE_ENV === 'production',
    secure: requestIsSecure(req),
    hostname: req.hostname,
});

const requireAllowedDeviceAuthTransport: express.RequestHandler = (req, res, next) => {
    if (!deviceAuthAllowed(req)) {
        res.status(403).json({ success: false, error: 'DEVICE_AUTH_TRANSPORT_NOT_ALLOWED', message: '账号和设备操作需要通过安全连接访问。' });
        return;
    }
    next();
};

export const registerIdentityAuthRoutes = (app: express.Express, dependencies: IdentityAuthRouteDependencies = {}) => {
    app.use(['/api/account-auth', '/api/account-email', '/api/account-recovery', '/api/player-center', '/api/desktop-auth'], (_req, res, next) => {
        res.setHeader('Cache-Control', 'no-store');
        next();
    }, requireAllowedDeviceAuthTransport);
    const service = dependencies.service || lobbyIdentityService;
    const getActiveSession = dependencies.getSession || getSession;
    const accountGuard = dependencies.accountLoginGuard || defaultAccountLoginGuard;
    const desktopGuard = dependencies.desktopLoginGuard || new AccountLoginGuard();
    const bootstrapTickets = dependencies.playerCenterBootstrapTickets || playerCenterBootstrapTickets;
    const matchSocketTickets = dependencies.playerCenterMatchSocketTickets || playerCenterMatchSocketTickets;
    const centerSessions = dependencies.playerCenterSessionStore || playerCenterSessionStore;
    const recoveryTickets = dependencies.accountRecoveryTickets || accountRecoveryTickets;
    const emailCodes = dependencies.emailCodes || accountEmailCodes;
    const bindingGuard = new AccountLoginGuard();
    const auditDesktopAuth = (
        req: express.Request,
        event: Omit<Parameters<NonNullable<IdentityAuthRouteDependencies['onDesktopAuthAudit']>>[0], 'transport'>,
    ) => dependencies.onDesktopAuthAudit?.({
        ...event,
        transport: requestIsSecure(req) ? 'https' : 'http_unencrypted',
    });
    const getMatchStatus = dependencies.getPlayerCenterMatchStatus || (() => {
        const phase = getActiveSession().phase;
        if (phase === 'Lobby') return 'waiting';
        if (phase === 'Scoreboard') return 'ended';
        return 'started';
    });

    const allowsPendingBinding = (session: ReturnType<typeof getSession>): boolean =>
        session.matchOptions?.matchRuntimeEnabled === true && session.matchOptions?.matchController === 'caoren';

    const canJoinLateRoom = (session: ReturnType<typeof getSession>): boolean =>
        allowsPendingBinding(session) && ['PreGameSetup', 'LiveGame'].includes(session.phase);

    const playerCenterMatchView = (identityId: string) => {
        const activeSession = getActiveSession();
        const matchStatus = getMatchStatus();
        const memberships = service.listMemberships(activeSession.sessionId).filter(m => m.identityId === identityId);
        const joined = memberships.some(m => !m.blockedAt);
        const blocked = memberships.some(m => !!m.blockedAt);
        const waiting = matchStatus === 'waiting';
        const identity = service.getIdentity(identityId);
        const joinUnavailableReason = joined ? 'already_joined' : blocked ? 'blocked_for_session'
            : matchStatus === 'ended' ? 'match_ended' : !waiting && !canJoinLateRoom(activeSession) ? 'match_started'
            : (!identity?.steamId || !identity.gameBoundAt) && !allowsPendingBinding(activeSession)
                ? 'game_binding_required' : null;
        return {
            matchStatus,
            joinAvailable: joinUnavailableReason === null,
            joinUnavailableReason,
            leaveAvailable: waiting && joined,
            joined,
        };
    };

    const issuePlayerCenterMatchSocketTicket = (identityId: string, membership: LobbyMembershipRecord) => {
        const issued = matchSocketTickets.issue({
            identityId,
            sessionId: membership.sessionId,
            membershipId: membership.membershipId,
        }, 30_000);
        return {
            socketTicket: issued.ticket,
            socketTicketExpiresAt: issued.expiresAt,
        };
    };

    const playerCenterProfile = (identityId: string, playerOnly = false) => {
        const identity = service.getIdentity(identityId);
        const account = service.getLoginAccount(identityId);
        if (!identity || !account) return undefined;
        return {
            displayName: identity.displayName,
            steamNickname: identity.gameBoundAt ? (identity.steamNickname || identity.displayName) : '',
            hasBackupPassword: account.passwordState === 'active',
            email: account.email,
            emailVerified: !!account.emailVerifiedAt,
            ageConfirmed: !!account.age14ConfirmedAt,
            hasSteamBinding: playerOnly ? !!identity.gameBoundAt && !!identity.steamId : playIds(identity).length > 0,
            hasVerifiedSteamBinding: verifiedSteamIds(identity).length > 0,
            desktopPlayEnabled: process.env.CAOREN_DESKTOP_PLAY === '1' && !playerOnly,
            hasLinkedSteamProfile: (playerOnly ? verifiedSteamIds(identity) : linkedProfileIds(identity)).length > 0,
            hasPendingDesktopBinding: !playerOnly && (!!identity.pendingProfileSteamId ||
                !!identity.desktopSteamIds?.some(id => !identity.linkedDesktopSteamIds?.includes(id))),
        };
    };

    const requirePlayerCenterSession = async (
        req: express.Request,
        res: express.Response,
    ): Promise<PlayerCenterSessionRecord | undefined> => {
        const rawToken = readPlayerCookie(req.header('cookie'));
        const session = await centerSessions.use(rawToken);
        const account = session ? service.getLoginAccount(session.identityId) : undefined;
        const identity = session ? service.getIdentity(session.identityId) : undefined;
        if (!session || !account || !identity || !account.enabled ||
            (account.passwordState === 'active' && !account.password) || account.updatedAt !== session.accountUpdatedAt) {
            if (rawToken) await centerSessions.revokeCurrent(rawToken);
            clearPlayerCenterCookie(req, res);
            res.status(401).json({ success: false, error: 'player_center_session_invalid' });
            return undefined;
        }
        if (service.deviceWasForgotten(session.currentDeviceTokenId)) {
            clearPlayerCenterCookie(req, res);
            res.status(401).json({ success: false, error: 'player_center_session_invalid' });
            return undefined;
        }
        const roomData = /^\/api\/player-center\/(match|desktop-room|room)(?:\/|$)/i.test(req.path);
        if (roomData && !account.age14ConfirmedAt && !/^\/api\/player-center\/desktop-room\/account\/?$/i.test(req.path)) {
            res.status(403).json({ success: false, error: 'age_confirmation_required' });
            return undefined;
        }
        return session;
    };

    const sameOrigin: express.RequestHandler = (req, res, next) => {
        const origin = req.header('origin');
        if (origin && origin !== `${req.protocol}://${req.get('host')}`) {
            res.status(403).json({ success: false, error: 'origin_not_allowed' });
            return;
        }
        res.setHeader('Cache-Control', 'no-store');
        next();
    };
    const emailFailure = (res: express.Response, error: unknown) => {
        if (error instanceof EmailAuthError && error.retryAfter) res.setHeader('Retry-After', String(error.retryAfter));
        const safeErrors = new Set([
            'email_invalid', 'password_invalid', 'login_name_invalid', 'login_name_taken',
            'registration_unavailable', 'current_password_incorrect', 'account_changed',
            'email_already_bound', 'email_unavailable', 'recovery_unavailable',
            'email_service_unavailable', 'email_service_busy', 'email_delivery_failed',
            'email_rate_limited', 'email_code_invalid',
        ]);
        const code = error instanceof Error && safeErrors.has(error.message) ? error.message : 'account_request_failed';
        return res.status(error instanceof EmailAuthError ? error.status : code === 'account_request_failed' ? 500 : 400)
            .json({ success: false, error: code });
    };

    registerSteamBindingRoutes(app, {
        service,
        sessions: centerSessions,
        getSession: getActiveSession,
        authenticate: requirePlayerCenterSession,
        sameOrigin,
        publicOrigin: process.env.STEAM_BINDING_ORIGIN,
        desktopPlay: process.env.CAOREN_DESKTOP_PLAY === '1',
        proxyUrl: process.env.STEAM_BINDING_PROXY_URL,
        onBound: syncSavedGameAvatar,
    });
    if (dependencies.desktopRoomActions) registerDesktopRoomRoutes(app, {
        ...dependencies.desktopRoomActions,
        service, authenticate: requirePlayerCenterSession, sameOrigin,
        getSession: getActiveSession,
        onPlayerJoined: (membership) => dependencies.onPlayerCenterMatchJoined?.(membership),
        issuePlayerSocketTicket: issuePlayerCenterMatchSocketTicket,
    });

    app.get('/api/public/account-capabilities', (_req, res) => {
        res.setHeader('Cache-Control', 'no-store');
        res.json({ success: true, emailRegistrationAvailable: emailCodes.enabled, steamQuickLoginAvailable: false,
            webPlayersEnabled: webPlayersEnabled() });
    });

    app.post('/api/account-email/code', sameOrigin, async (req, res) => {
        try {
            const purpose = req.body?.purpose as EmailCodePurpose;
            if (!['register', 'bind-email', 'reset-password'].includes(purpose)) {
                return res.status(400).json({ success: false, error: 'email_purpose_invalid' });
            }
            if (purpose === 'register' && req.body?.age14 !== true) return res.status(400).json({ success: false, error: 'age_confirmation_required' });
            const email = normalizeEmail(req.body?.email);
            let principal: string | undefined;
            if (purpose === 'bind-email') {
                const session = await requirePlayerCenterSession(req, res);
                if (!session) return;
                if (service.getLoginAccount(session.identityId)?.email) throw new Error('email_already_bound');
                principal = session.identityId;
            }
            const existing = service.findAccountByEmail(email);
            const eligible = purpose === 'reset-password' ? !!existing?.enabled : !existing;
            const challenge = await emailCodes.request({
                email, purpose, principal, eligible, ip: req.ip || req.socket.remoteAddress || 'unknown',
            });
            return res.json({ success: true, ...challenge });
        } catch (error) { return emailFailure(res, error); }
    });

    app.post('/api/account-auth/register', sameOrigin, async (req, res) => {
        try {
            if (req.body?.age14 !== true) return res.status(400).json({ success: false, error: 'age_confirmation_required' });
            validateAccountPassword(req.body?.password);
            if (req.body?.password !== req.body?.confirmPassword) {
                return res.status(400).json({ success: false, error: 'password_confirmation_mismatch' });
            }
            const email = emailCodes.consume({ ...req.body, purpose: 'register', principal: '', ip: req.ip || 'unknown' });
            const created = await service.registerVerifiedEmailAccount({
                email, password: req.body.password, age14: true,
            });
            const issued = await centerSessions.create(created.identity.identityId, created.account.updatedAt, undefined, usesPlayerView(req));
            setPlayerCenterCookie(req, res, issued.rawToken, issued.session.absoluteExpiresAt - Date.now());
            return res.status(201).json({ success: true, profile: playerCenterProfile(created.identity.identityId) });
        } catch (error) { return emailFailure(res, error); }
    });

    app.post('/api/player-center/account/email', sameOrigin, async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        try {
            const email = emailCodes.consume({ ...req.body, purpose: 'bind-email', principal: session.identityId, ip: req.ip || 'unknown' });
            const account = await service.bindVerifiedEmail({
                identityId: session.identityId, email, currentPassword: req.body?.currentPassword,
            });
            await centerSessions.applyAccountChange(session.identityId, session.sessionId, account.updatedAt);
            await dependencies.onPlayerCenterSessionsRevoked?.({ identityId: session.identityId, preserveSessionId: session.sessionId });
            return res.json({ success: true, profile: playerCenterProfile(session.identityId, session.playerOnly) });
        } catch (error) { return emailFailure(res, error); }
    });

    app.post('/api/account-recovery/email', sameOrigin, async (req, res) => {
        try {
            validateAccountPassword(req.body?.newPassword);
            if (req.body?.newPassword !== req.body?.confirmPassword) {
                return res.status(400).json({ success: false, error: 'password_confirmation_mismatch' });
            }
            const email = emailCodes.consume({ ...req.body, purpose: 'reset-password', principal: '', ip: req.ip || 'unknown' });
            const account = await service.resetPasswordByVerifiedEmail(email, req.body.newPassword);
            await centerSessions.applyAccountChange(account.identityId, undefined, account.updatedAt);
            await dependencies.onPlayerCenterSessionsRevoked?.({ identityId: account.identityId });
            clearPlayerCenterCookie(req, res);
            return res.json({ success: true });
        } catch (error) { return emailFailure(res, error); }
    });

    app.post('/api/player-center/account/steam', sameOrigin, async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        const keys = [`ip:${req.ip || 'unknown'}`, `account:${session.identityId}`];
        if (bindingGuard.check(keys).blocked) return res.status(429).json({ success: false, error: 'rate_limited' });
        const ticket = dependencies.consumeGameLoginTicket?.(req.body?.code, 'bind');
        if (!ticket) {
            bindingGuard.recordFailure(keys);
            return res.status(400).json({ success: false, error: 'game_code_invalid' });
        }
        try {
            const activeSessionId = getActiveSession().sessionId;
            const identity = await service.bindVerifiedGameIdentity(session.identityId, ticket.steamId, ticket.name, activeSessionId);
            await syncSavedGameAvatar(identity);
            bindingGuard.clear(keys);
            if (getActiveSession().sessionId === activeSessionId) {
                const membership = service.listMemberships(activeSessionId).find(candidate =>
                    candidate.identityId === session.identityId && !candidate.blockedAt);
                if (membership) await dependencies.onPlayerCenterMatchJoined?.(membership);
            }
            return res.json({ success: true, profile: playerCenterProfile(session.identityId, session.playerOnly) });
        } catch (error) {
            const reason = error instanceof Error ? error.message : '';
            const known = ['steam_identity_in_use', 'steam_already_bound', 'steam_profile_in_room', 'blocked_for_session'];
            return res.status(409).json({ success: false, error: known.includes(reason) ? reason : 'steam_binding_failed' });
        }
    });

    app.get('/api/public/auth-capabilities', (req, res) => {
        const deviceAuthAvailable = deviceAuthAllowed(req);
        res.json({
            success: true,
            deviceAuthAvailable,
            requiresHttps: !deviceAuthAvailable,
            developmentHttp: process.env.NODE_ENV !== 'production' && !requestIsSecure(req),
            deviceAuthTransport: requestIsSecure(req) ? 'https' : 'http_unencrypted',
            deviceAuthWarning: requestIsSecure(req) ? undefined :
                'HTTP 不提供传输加密，长期设备令牌可能被局域网或链路攻击者窃取。轮换、短时票据与撤销只能降低后果。',
        });
    });

    const gameLoginGuard = new AccountLoginGuard();
    app.post('/api/account-auth/game-login', sameOrigin, async (req, res) => {
        const keys = [`game:${req.ip || req.socket.remoteAddress || 'unknown'}`];
        if (gameLoginGuard.check(keys).blocked) return res.status(429).json({ success: false, error: 'rate_limited' });
        const code = typeof req.body?.code === 'string' ? req.body.code.trim().toUpperCase() : '';
        const ticket = /^[A-Z2-9]{6}$/.test(code) && dependencies.consumeGameLoginTicket?.(code, 'login');
        if (!ticket || ticket.purpose !== 'login') {
            const blocked = gameLoginGuard.recordFailure(keys).blocked;
            return res.status(blocked ? 429 : 401).json({ success: false, error: blocked ? 'rate_limited' : 'game_code_invalid_or_expired' });
        }
        try {
            const { identity, account } = await service.findOrCreateSteamAccount(ticket.steamId, { name: ticket.name });
            const issued = bootstrapTickets.issue({
                identityId: identity.identityId, accountUpdatedAt: account.updatedAt, playerOnly: true,
            }, 30_000);
            gameLoginGuard.clear(keys);
            return res.json({ success: true, sessionBootstrapTicket: issued.ticket, sessionBootstrapExpiresAt: issued.expiresAt });
        } catch (err) {
            const reason = err instanceof Error ? err.message : '';
            if (reason === 'account_disabled') return res.status(403).json({ success: false, error: reason });
            if (reason === 'steam_identity_in_use') return res.status(409).json({ success: false, error: reason });
            return res.status(503).json({ success: false, error: 'game_login_unavailable' });
        }
    });

    app.post('/api/account-auth/login', sameOrigin, async (req, res) => {
        const email = typeof req.body?.email === 'string' ? req.body.email.trim().toLowerCase() : '';
        const keys = [`ip:${req.ip || req.socket.remoteAddress || 'unknown'}`, `account:${email.slice(0, 254)}`];
        const limited = accountGuard.check(keys);
        if (limited.blocked) {
            return res.status(429).json({ success: false, error: 'rate_limited', retryAt: limited.retryAt });
        }
        const result = await service.authenticateLoginAccount({
            email,
            password: req.body?.password,
        });
        if (!result.ok) {
            if (result.reason === 'invalid_credentials') {
                const failure = accountGuard.recordFailure(keys);
                if (failure.blocked) {
                    return res.status(429).json({ success: false, error: 'rate_limited', retryAt: failure.retryAt });
                }
            }
            return res.status(result.reason === 'account_disabled' ? 403 : 401).json({ success: false, error: result.reason });
        }
        accountGuard.clear(keys);
        const issued = bootstrapTickets.issue({
            identityId: result.identity.identityId,
            accountUpdatedAt: result.account.updatedAt,
        }, 30_000);
        return res.json({
            success: true,
            sessionBootstrapTicket: issued.ticket,
            sessionBootstrapExpiresAt: issued.expiresAt,
        });
    });

    app.post('/api/player-center/session', sameOrigin, async (req, res) => {
        const ticket = bootstrapTickets.consume(req.body?.sessionBootstrapTicket);
        if (!ticket || service.deviceWasForgotten(ticket.currentDeviceTokenId)) return res.status(401).json({ success: false, error: 'session_bootstrap_invalid' });
        const account = service.getLoginAccount(ticket.identityId);
        const identity = service.getIdentity(ticket.identityId);
        if (!account || !identity || !account.enabled ||
            (account.passwordState === 'active' && !account.password) || account.updatedAt !== ticket.accountUpdatedAt) {
            return res.status(401).json({ success: false, error: 'session_bootstrap_invalid' });
        }
        try {
            const created = await centerSessions.create(ticket.identityId, account.updatedAt, ticket.currentDeviceTokenId, ticket.playerOnly || usesPlayerView(req));
            if (service.deviceWasForgotten(ticket.currentDeviceTokenId)) {
                await centerSessions.revokeCurrent(created.rawToken);
                return res.status(401).json({ success: false, error: 'session_bootstrap_invalid' });
            }
            setPlayerCenterCookie(req, res, created.rawToken, req.body?.temporary === true ? undefined : created.session.absoluteExpiresAt - Date.now());
            return res.json({
                success: true,
                profile: playerCenterProfile(ticket.identityId, created.session.playerOnly),
                ...playerCenterMatchView(ticket.identityId),
            });
        } catch {
            return res.status(503).json({ success: false, error: 'player_center_session_unavailable' });
        }
    });

    app.post('/api/player-center/match/records', sameOrigin, async (req,res) => {
        const session=await requirePlayerCenterSession(req,res);
        if (!session) return;
        const store=records();
        if (!store) return res.status(503).json({success:false,error:'records_disabled'});
        try {
            const admin=!session.playerOnly && desktopRoomAdmins.allows(session.identityId,service)
                && verifiedSteamIds(service.getIdentity(session.identityId)).length>0 ? session.identityId : undefined;
            const request = req.body;
            if (request.action==='seat') {
                const room = getActiveSession();
                const target = room.players[request.seatId];
                if (!target?.steamId || !Object.values(room.players).some(p=>p.identityId===session.identityId))
                    return res.status(404).json({success:false});
                const keys = archiveSteamIds(session.identityId);
                const matches = await store.list();
                const shared = matches.some(m=>m.players.some(p=>p.id===target.steamId) &&
                    m.players.some(p=>p.id===request.owner && keys.includes(p.id)));
                return res.json(shared ? {success:true,player:target.steamId} : {success:false,error:'no_shared_match'});
            }
            const data=await queryRecords(store,{keys:archiveSteamIds(session.identityId),admin},request);
            return res.json({success:true,...data});
        } catch(error) {
            const reason=['name','limit','bookmark','audit'].includes(error.message)?error.message:'unavailable';
            return res.status(400).json({success:false,error:reason});
        }
    });

    app.get('/api/player-center/match/archive', async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        try {
            const matches = await listFormalArchives(archiveSteamIds(session.identityId));
            return res.json({ success: true, matches });
        } catch {
            return res.status(503).json({ success: false, error: 'match_archive_unavailable' });
        }
    });

    app.get('/api/player-center/match/archive/:matchId', async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        const keys=archiveSteamIds(session.identityId);
        const archive = await readFormalArchive(req.params.matchId, keys) ?? await readRecordDemo(req.params.matchId,keys);
        if (!archive) return res.status(404).json({ success: false, error: 'match_archive_unavailable' });
        return res.json({ success: true, ...archive.result });
    });

    app.get('/api/player-center/match/archive/:matchId/demo/:file', async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        const keys=archiveSteamIds(session.identityId);
        const archive = await readFormalArchive(req.params.matchId, keys) ?? await readRecordDemo(req.params.matchId,keys);
        const requestedFile = req.params.file;
        if (!archive || !archive.result.demos.includes(requestedFile) || !await isRegularArchiveDemo(archive.directory, requestedFile))
            return res.status(404).json({ success: false, error: 'match_archive_unavailable' });
        return res.download(path.join(archive.directory, requestedFile));
    });

    function archiveSteamIds(identityId: string) {
        return service.archiveKeys(identityId);
    }

    app.get('/api/player-center/me', async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        return res.json({
            success: true,
            profile: playerCenterProfile(session.identityId, session.playerOnly),
            ...playerCenterMatchView(session.identityId),
        });
    });

    app.post('/api/player-center/match/join', async (req, res) => {
        const centerSession = await requirePlayerCenterSession(req, res);
        if (!centerSession) return;
        const activeSession = getActiveSession();
        if (activeSession.phase !== 'Lobby' && !canJoinLateRoom(activeSession)) {
            return res.status(409).json({ success: false, error: 'match_not_waiting' });
        }
        const joined = await service.joinPlayerCenterMatch(centerSession.identityId, activeSession.sessionId,
            false);
        if (!joined.ok) {
            const status = joined.reason === 'blocked_for_session' ? 403 : joined.reason === 'nickname_in_use' ? 409 : joined.reason === 'game_binding_required' ? 409 : 401;
            return res.status(status).json({ success: false, error: joined.reason });
        }
        await dependencies.onPlayerCenterMatchJoined?.(joined.membership);
        return res.json({
            success: true,
            ...issuePlayerCenterMatchSocketTicket(centerSession.identityId, joined.membership),
            ...playerCenterMatchView(centerSession.identityId),
        });
    });

    app.post('/api/player-center/desktop-room/host-ticket', sameOrigin, async (req, res) => {
        const centerSession = await requirePlayerCenterSession(req, res);
        if (!centerSession) return;
        const identity = service.getIdentity(centerSession.identityId);
        const steamId: unknown = req.body?.steamId;
        const room = getActiveSession();
        const host = Object.values(room.players).find(player => player.role === 'Admin' && player.identityId === centerSession.identityId);
        if (centerSession.playerOnly || !desktopVersion(req.headers) || !host || !identity || typeof steamId !== 'string' ||
            host.steamId !== steamId || !desktopRoomAdmins.allows(centerSession.identityId, service) ||
            !canPlay(identity, steamId)) {
            return res.status(403).json({ success: false, error: 'admin_required' });
        }
        const issued = matchSocketTickets.issue({
            identityId: centerSession.identityId, sessionId: room.sessionId,
            membershipId: host.playerId, desktopHost: true,
        }, 30_000);
        return res.json({ success: true, socketTicket: issued.ticket });
    });

    app.post('/api/player-center/match/socket-ticket', async (req, res) => {
        const centerSession = await requirePlayerCenterSession(req, res);
        if (!centerSession) return;
        const activeSession = getActiveSession();
        const membership = service.listMemberships(activeSession.sessionId).find((candidate) =>
            candidate.identityId === centerSession.identityId && !candidate.blockedAt,
        );
        if (!membership) {
            return res.status(403).json({ success: false, error: 'match_membership_required' });
        }
        return res.json({
            success: true,
            ...issuePlayerCenterMatchSocketTicket(centerSession.identityId, membership),
        });
    });

    const leaveMatch = (specificSeat: boolean): express.RequestHandler => async (req, res) => {
        const centerSession = await requirePlayerCenterSession(req, res);
        if (!centerSession) return;
        const activeSession = getActiveSession();
        const { sessionId, matchId, playerId } = req.body ?? {};
        const membership = service.listMemberships(activeSession.sessionId).find((candidate) =>
            candidate.identityId === centerSession.identityId && !candidate.blockedAt,
        );
        const stillSameRoom = () => getActiveSession() === activeSession &&
            (!specificSeat || (sessionId === activeSession.sessionId && matchId === activeSession.matchId));
        const stillSameSeat = () => {
            if (!specificSeat) return true;
            const seat = typeof playerId === 'string' ? activeSession.players[playerId] : undefined;
            return !!membership && seat?.role === 'Player' && seat.membershipId === membership.membershipId;
        };
        const roomChanged = () => res.status(409).json({ success: false, error: 'room_changed' });
        if (!stillSameRoom() || !stillSameSeat()) return roomChanged();
        const stillWaiting = () => activeSession.phase === 'Lobby';
        const matchStarted = () => res.status(409).json({ success: false, error: 'match_not_waiting' });
        if (!stillWaiting()) return matchStarted();
        if (membership) {
            let left: boolean;
            try {
                left = await service.leaveMembership(membership.membershipId, () =>
                    stillSameRoom() && stillSameSeat() && stillWaiting());
            } catch {
                return res.status(503).json({ success: false, error: 'match_leave_unavailable' });
            }
            if (left) await dependencies.onPlayerCenterMatchLeft?.(centerSession.identityId, membership.membershipId);
            else if (!stillSameRoom() || !stillSameSeat()) return roomChanged();
            else if (!stillWaiting()) return matchStarted();
        }
        return res.json({ success: true, ...playerCenterMatchView(centerSession.identityId) });
    };
    app.post('/api/player-center/match/leave', sameOrigin, leaveMatch(false));
    app.post(['/api/player-center/desktop-room/leave', '/api/player-center/room/leave'], sameOrigin, leaveMatch(true));

    app.post('/api/player-center/account/erase', sameOrigin, async (req, res) => {
        const current = await requirePlayerCenterSession(req, res);
        if (!current) return;
        if (req.body?.confirm !== true) return res.status(400).json({ success: false, error: 'confirmation_required' });
        const keys = ['erase:' + current.identityId];
        if (accountGuard.check(keys).blocked) return res.status(429).json({ success: false, error: 'rate_limited' });
        try {
            const identity = await service.eraseAccount(current.identityId, req.body?.password);
            await centerSessions.applyAccountChange(current.identityId, undefined, Date.now());
            await dependencies.onPlayerCenterSessionsRevoked?.({ identityId: current.identityId });
            await dependencies.onAccountErased?.(current.identityId);
            if (identity) await gameAvatars.forget(identity, id => !!service.findLinkedProfile(id));
            clearPlayerCenterCookie(req, res);
            return res.json({ success: true });
        } catch (error) {
            if (error instanceof Error && error.message === 'current_password_incorrect') accountGuard.recordFailure(keys);
            return emailFailure(res, error);
        }
    });

    app.post('/api/player-center/account/age', sameOrigin, async (req, res) => {
        const current = await requirePlayerCenterSession(req, res);
        if (!current) return;
        if (req.body?.age14 !== true) return res.status(400).json({ success: false, error: 'age_confirmation_required' });
        await service.confirmMinimumAge(current.identityId);
        res.json({ success: true });
    });

    app.get('/api/player-center/devices', sameOrigin, async (req, res) => {
        const current = await requirePlayerCenterSession(req, res);
        if (current) res.json({ success: true, devices: service.rememberedDevices(current.identityId, current.currentDeviceTokenId) });
    });

    app.post('/api/player-center/devices/forget', sameOrigin, async (req, res) => {
        const current = await requirePlayerCenterSession(req, res);
        if (!current) return;
        const ids = await service.forgetDevice(current.identityId, req.body?.id);
        if (!ids.length) return res.status(404).json({ success: false, error: 'device_unknown' });
        const tokens = new Set(ids);
        // The durable device revocation already invalidates these sessions on every entry point.
        const sessions = Object.values(centerSessions.snapshot().sessions)
            .filter(session => session.identityId === current.identityId && session.currentDeviceTokenId && tokens.has(session.currentDeviceTokenId))
            .map(session => session.sessionId);
        try { await centerSessions.revokeDeviceSessions(current.identityId, tokens); }
        catch { console.warn('[PlayerCenter] 已撤销设备，会话文件将在后续访问时整理。'); }
        for (const revokedSessionId of sessions) {
            await dependencies.onPlayerCenterSessionsRevoked?.({ identityId: current.identityId, revokedSessionId });
        }
        if (sessions.includes(current.sessionId)) clearPlayerCenterCookie(req, res);
        res.json({ success: true, signedOut: sessions.includes(current.sessionId) });
    });

    app.post('/api/player-center/logout', sameOrigin, async (req, res) => {
        const rawToken = readPlayerCookie(req.header('cookie'));
        const current = await centerSessions.use(rawToken);
        await centerSessions.revokeCurrent(rawToken);
        if (current) await dependencies.onPlayerCenterSessionsRevoked?.({
            identityId: current.identityId,
            revokedSessionId: current.sessionId,
        });
        clearPlayerCenterCookie(req, res);
        return res.json({ success: true });
    });

    app.patch('/api/player-center/account/login-name', (_req, res) => {
        return res.status(410).json({ success: false, error: 'endpoint_retired' });
    });

    app.post('/api/player-center/account/password', sameOrigin, async (req, res) => {
        const session = await requirePlayerCenterSession(req, res);
        if (!session) return;
        if (req.body?.newPassword !== req.body?.confirmPassword) {
            return res.status(400).json({ success: false, error: 'password_confirmation_mismatch' });
        }
        try {
            validateAccountPassword(req.body?.newPassword);
        } catch {
            return res.status(400).json({ success: false, error: 'password_invalid' });
        }
        try {
            const result = await service.changeAccountPassword({
                identityId: session.identityId,
                currentPassword: req.body?.currentPassword,
                newPassword: req.body?.newPassword,
                currentSessionId: session.sessionId,
                currentDeviceTokenId: session.currentDeviceTokenId,
            });
            const account = service.getLoginAccount(session.identityId)!;
            const webRevocation = await centerSessions.applyAccountChange(session.identityId, session.sessionId, account.updatedAt);
            await dependencies.onPlayerCenterSessionsRevoked?.({
                identityId: session.identityId,
                preserveSessionId: session.sessionId,
            });
            return res.json({
                success: true,
                profile: playerCenterProfile(session.identityId, session.playerOnly),
                revocation: {
                    revokeOtherPlayerCenterSessions: true,
                    otherWebSessionsRevoked: webRevocation.revokedSessionIds.length,
                    otherDevicesRevoked: result.revocation.revokedDeviceTokenIds.length,
                },
            });
        } catch (error) {
            const reason = error instanceof Error ? error.message : 'password_change_failed';
            return res.status(reason === 'current_password_incorrect' ? 401 : 400).json({ success: false, error: reason });
        }
    });

    for (const endpoint of ['/api/account-recovery/game-code', '/api/account-recovery/complete']) {
        app.post(endpoint, (_req, res) => res.status(410).json({ success: false, error: 'endpoint_retired' }));
    }

    app.post('/api/desktop-auth/account-login', async (req, res) => {
        const email = typeof req.body?.email === 'string' ? req.body.email.trim().toLowerCase() : '';
        const keys = [`desktop-ip:${req.ip || req.socket.remoteAddress || 'unknown'}`, `desktop-account:${email.slice(0, 254)}`];
        const limited = desktopGuard.check(keys);
        if (limited.blocked) {
            auditDesktopAuth(req, { action: 'account_login', outcome: 'rejected', reason: 'rate_limited' });
            return res.status(429).json({ success: false, error: 'rate_limited', retryAt: limited.retryAt });
        }
        const result = await service.authenticateLoginAccount({ email, password: req.body?.password });
        if (!result.ok) {
            const failure = desktopGuard.recordFailure(keys);
            const reason = failure.blocked ? 'rate_limited' : result.reason;
            auditDesktopAuth(req, { action: 'account_login', outcome: 'rejected', reason });
            return res.status(failure.blocked ? 429 : result.reason === 'account_disabled' ? 403 : 401)
                .json({ success: false, error: reason, ...(failure.blocked ? { retryAt: failure.retryAt } : {}) });
        }
        desktopGuard.clear(keys);
        const issuedDevice = await service.issueDeviceToken(result.identity.identityId, req.body?.deviceId);
        const issuedBootstrap = bootstrapTickets.issue({
            identityId: result.identity.identityId,
            accountUpdatedAt: result.account.updatedAt,
            currentDeviceTokenId: issuedDevice.tokenId,
        }, 30_000);
        auditDesktopAuth(req, {
            action: 'account_login', outcome: 'success', identityId: result.identity.identityId, tokenId: issuedDevice.tokenId,
        });
        return res.json({
            success: true,
            deviceToken: issuedDevice.rawToken,
            deviceTokenExpiresAt: issuedDevice.idleExpiresAt,
            sessionBootstrapTicket: issuedBootstrap.ticket,
            sessionBootstrapExpiresAt: issuedBootstrap.expiresAt,
        });
    });

    app.post('/api/desktop-auth/login', async (req, res) => {
        const token = bearerToken(req);
        const keys = [`desktop-ip:${req.ip || req.socket.remoteAddress || 'unknown'}`];
        const limited = desktopGuard.check(keys);
        if (limited.blocked) {
            auditDesktopAuth(req, { action: 'device_login', outcome: 'rejected', reason: 'rate_limited' });
            return res.status(429).json({ success: false, error: 'rate_limited', retryAt: limited.retryAt });
        }
        const result = await service.authenticatePlayerCenterDeviceToken(token);
        if (!result.ok) {
            const failure = desktopGuard.recordFailure(keys);
            const reason = failure.blocked ? 'rate_limited' : result.reason;
            auditDesktopAuth(req, { action: 'device_login', outcome: 'rejected', reason });
            return res.status(failure.blocked ? 429 : result.reason === 'account_disabled' ? 403 : 401)
                .json({ success: false, error: reason, ...(failure.blocked ? { retryAt: failure.retryAt } : {}) });
        }
        desktopGuard.clear(keys);
        const rotated = await service.beginDeviceTokenRotation(token);
        if (!rotated.ok) {
            auditDesktopAuth(req, { action: 'device_login', outcome: 'rejected', reason: rotated.reason });
            return res.status(409).json({ success: false, error: rotated.reason });
        }
        const issuedBootstrap = bootstrapTickets.issue({
            identityId: result.identity.identityId,
            accountUpdatedAt: result.account.updatedAt,
            currentDeviceTokenId: rotated.tokenId,
        }, 30_000);
        auditDesktopAuth(req, {
            action: 'device_login', outcome: 'success', identityId: result.identity.identityId, tokenId: rotated.tokenId,
        });
        return res.json({
            success: true,
            sessionBootstrapTicket: issuedBootstrap.ticket,
            sessionBootstrapExpiresAt: issuedBootstrap.expiresAt,
            rotation: { rawToken: rotated.rawToken, tokenId: rotated.tokenId },
        });
    });

    app.post('/api/desktop-auth/rotation/confirm', async (req, res) => {
        const confirmed = await service.confirmDeviceTokenRotation(bearerToken(req));
        auditDesktopAuth(req, {
            action: 'rotation_confirm', outcome: confirmed ? 'success' : 'rejected',
            reason: confirmed ? undefined : 'rotation_invalid',
        });
        return confirmed
            ? res.json({ success: true })
            : res.status(400).json({ success: false, error: 'rotation_invalid' });
    });

    app.post('/api/desktop-auth/logout', async (req, res) => {
        const revoked = await service.revokeDeviceToken(bearerToken(req));
        auditDesktopAuth(req, {
            action: 'logout', outcome: revoked ? 'success' : 'rejected', reason: revoked ? undefined : 'token_invalid',
        });
        return revoked
            ? res.json({ success: true })
            : res.status(401).json({ success: false, error: 'token_invalid' });
    });
};
