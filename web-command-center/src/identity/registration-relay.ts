import type { Express, RequestHandler } from 'express';
import { setTimeout as delay } from 'node:timers/promises';
import type { LobbyIdentityService } from './identity-service';
import { desktopVersion, webPlayersEnabled } from '../web-player-access';

export interface RegistrationLink {
    origin: string;
    registrationOrigin: string;
    ready: () => boolean;
    enrolled: (id: string) => boolean;
}

const codeRoute = '/api/account-email/code';
const signupRoute = '/api/account-auth/register';
const safeErrors = new Set([
    'email_invalid', 'email_code_invalid', 'email_rate_limited', 'email_service_busy',
    'email_service_unavailable', 'email_delivery_failed', 'registration_unavailable',
    'password_invalid', 'password_confirmation_mismatch', 'age_confirmation_required',
]);

// No incoming cookies, bootstrap tickets, sessions or arbitrary request headers cross sites.
export function registerLinkedSignup(app: Express, link: RegistrationLink, service: LobbyIdentityService, send = fetch) {
    if (link.registrationOrigin === link.origin ||
        [link.origin, link.registrationOrigin].some(raw => !raw.startsWith('https://') || new URL(raw).origin !== raw))
        throw new Error('invalid identity link origins');
    const guard: RequestHandler = (req, res, next) => {
        res.set('Cache-Control', 'no-store');
        if (!req.secure || 'https://' + req.get('host') !== link.origin || (req.method === 'POST' &&
            (req.get('origin') !== link.origin || !req.is('application/json')))) {
            res.status(403).json({ success: false, error: 'origin_not_allowed' });
            return;
        }
        next();
    };
    app.get('/api/public/account-capabilities', guard, (_req, res) => {
        res.json({ success: true, emailRegistrationAvailable: link.ready(), accountChangesAvailable: false,
            steamQuickLoginAvailable: false, webPlayersEnabled: webPlayersEnabled() });
    });
    app.post([codeRoute, signupRoute], guard, async (req, res) => {
        const code = req.path === codeRoute;
        const fail = (status: number, error: string) => res.status(status).json({ success: false, error });
        if (!code && req.path !== signupRoute) return fail(404, 'unavailable');
        const { purpose, age14, email, password, confirmPassword, challengeId, code: digits } = req.body || {};
        if (age14 !== true) return fail(400, 'age_confirmation_required');
        if (typeof email !== 'string' || email.length > 254) return fail(400, 'email_invalid');
        if (code && purpose !== 'register') return fail(403, 'email_purpose_invalid');
        if (!code) {
            if (typeof password !== 'string' || password.length < 8 || password.length > 128) return fail(400, 'password_invalid');
            if (password !== confirmPassword) return fail(400, 'password_confirmation_mismatch');
            if (typeof challengeId !== 'string' || !/^[\w-]{32}$/.test(challengeId) ||
                typeof digits !== 'string' || !/^\d{6}$/.test(digits)) return fail(400, 'email_code_invalid');
        }
        if (!link.ready()) return fail(503, 'email_service_unavailable');
        const body = code ? { email, age14, purpose: 'register' } : { email, age14, password, confirmPassword, challengeId, code: digits };
        try {
            const version = desktopVersion(req.headers);
            const reply = await send(link.registrationOrigin + (code ? codeRoute : signupRoute), {
                method: 'POST', redirect: 'error', credentials: 'omit', cache: 'no-store',
                headers: { 'Content-Type': 'application/json', Origin: link.registrationOrigin,
                    ...(version && { 'X-Caoren-Desktop-Version': version }) },
                signal: AbortSignal.timeout(18_000), body: JSON.stringify(body),
            });
            const data = await reply.json();
            if (!reply.ok || !data.success) {
                return fail([400, 403, 409, 429, 503].includes(reply.status) ? reply.status : 502,
                    safeErrors.has(data.error) ? data.error : 'registration_unavailable');
            }
            if (code) {
                if (typeof data.challengeId !== 'string' || !/^[\w-]{32}$/.test(data.challengeId))
                    return fail(502, 'email_delivery_failed');
                return res.json({ success: true, challengeId: data.challengeId,
                    resendAfterSeconds: Number(data.resendAfterSeconds), expiresInSeconds: Number(data.expiresInSeconds) });
            }
            if (reply.status !== 201) return fail(502, 'registration_unavailable');
            for (let n = 0; n < 30; n++) {
                const local = service.findAccountByEmail(email);
                if (local?.enabled && link.enrolled(local.identityId)) return res.status(201).json({ success: true, ready: true });
                if (res.destroyed) return;
                await delay(200);
            }
            return res.status(201).json({ success: true, ready: false });
        } catch {
            return fail(503, code ? 'email_service_unavailable' : 'registration_result_unknown');
        }
    });
    // In linked mode the primary remains the only writer of account credentials.
    app.use(['/api/account-recovery', '/api/player-center/account/email', '/api/player-center/account/password',
        '/api/player-center/account/erase'], (_req, res) => res.status(403).json({ success: false, error: 'primary_account_required' }));
}
