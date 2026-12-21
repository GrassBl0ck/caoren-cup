import { isIP, SocketAddress } from 'node:net';
import type { Express, Request } from 'express';
import { hasPluginHeader } from '../plugin-auth';
import type { GameSession } from '../types';
import { declared, linkedProfileIds, validSteam } from './desktop-play';
import type { PlayerCenterSessionStore } from './player-center-session-store';
import type { BindingDependencies, CenterSession } from './steam-binding-routes';

const lifetime = 60_000;
type Intent = { session: CenterSession; address: string; started: number; match?: string };

// Compare the two server-observed addresses, not an IP supplied by the desktop.
// req.ip is only forwarded by the configured loopback reverse proxy.
function peer(value: unknown): string | undefined {
    if (typeof value !== 'string' || value.includes('%') || !isIP(value)) return;
    const normalized = isIP(value) === 6 ? new SocketAddress({ address: value, family: 'ipv6' }).address : value;
    const ip = normalized.replace(/^::ffff:/i, '');
    if (ip === '::' || ip === '::1' || ip.startsWith('127.') || ip === '0.0.0.0') return;
    return ip;
}

function activeMatch(room: GameSession) {
    return room.formalServer && room.formalServer.stage !== 'closed' ? room.formalServer.matchId : undefined;
}

export function registerDesktopArrivals(
    app: Express, dep: BindingDependencies, sessions: PlayerCenterSessionStore, getSession: () => GameSession,
    desktop: (req: Request, session: CenterSession) => boolean,
) {
    // An ordinary heartbeat or an already-online player never satisfies an intent.
    // This state is deliberately not persisted or included in public lobby snapshots.
    const pending = new Map<string, Intent>();
    app.post('/api/player-center/steam-binding/prepare-play', dep.sameOrigin, async (req, res) => {
        const session = await dep.authenticate(req, res);
        if (!session) return;
        const steamId = req.body?.steamId;
        const identity = dep.service.getIdentity(session.identityId);
        const account = dep.service.getLoginAccount(session.identityId);
        if (!desktop(req, session) || !validSteam(steamId) || req.body?.identityId !== session.identityId ||
            !identity || !account?.enabled || !account.age14ConfirmedAt || account.updatedAt !== session.accountUpdatedAt)
            return res.status(403).json({ success: false, error: 'account_unavailable' });
        if (linkedProfileIds(identity).includes(steamId)) return res.json({ success: true, pending: false });
        if (!account.emailVerifiedAt || (!declared(identity, steamId) && identity.pendingProfileSteamId !== steamId))
            return res.status(403).json({ success: false, error: 'game_binding_required' });
        const address = peer(req.ip);
        if (!address) return res.status(409).json({ success: false, error: 'arrival_unavailable' });
        const previous = pending.get(steamId);
        if (previous && previous.session.identityId !== session.identityId && Date.now() - previous.started < lifetime) {
            // Never pick a winner when two accounts claim the same old profile at once.
            pending.delete(steamId);
            return res.status(409).json({ success: false, error: 'steam_identity_in_use' });
        }
        const intent: Intent = { session, address, started: Date.now(), match: activeMatch(getSession()) };
        pending.set(steamId, intent);
        setTimeout(() => {
            if (pending.get(steamId) === intent) pending.delete(steamId);
        }, lifetime).unref();
        return res.json({ success: true, pending: true });
    });

    app.post('/api/plugin/desktop-arrival', async (req, res) => {
        if (!hasPluginHeader(req)) return res.sendStatus(401);
        const { steamId, address, connectedAt, formalHostMatchId } = req.body ?? {};
        if (!validSteam(steamId) || !Number.isSafeInteger(connectedAt)) return res.sendStatus(400);
        const intent = pending.get(steamId);
        const now = Date.now();
        if (!intent || intent.address !== peer(address) || intent.match !== formalHostMatchId ||
            intent.match !== activeMatch(getSession()) || connectedAt < intent.started || connectedAt > now ||
            now - intent.started >= lifetime || now - connectedAt > 15_000) return res.sendStatus(204);
        pending.delete(steamId);
        const { identityId, sessionId, accountUpdatedAt, currentDeviceTokenId } = intent.session;
        const current = () => sessions.isBoundSessionCurrent(sessionId, identityId, accountUpdatedAt)
            && !dep.service.deviceWasForgotten(currentDeviceTokenId) && activeMatch(getSession()) === intent.match;
        if (!current()) return res.sendStatus(204);
        try {
            const identity = await dep.service.confirmDesktopArrival(identityId, accountUpdatedAt, steamId, current, getSession().sessionId);
            await dep.onBound?.(identity);
            return res.sendStatus(204);
        } catch (err) {
            const reason = err instanceof Error ? err.message : '';
            if (['steam_identity_in_use', 'steam_profile_in_room', 'game_binding_required', 'account_unavailable'].includes(reason))
                return res.sendStatus(409);
            return res.sendStatus(503);
        }
    });
}
