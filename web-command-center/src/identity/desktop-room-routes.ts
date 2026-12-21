import { canConfirmSeat, canPlay, linkedProfileIds, playIds } from './desktop-play';
import { resolveRoomName } from './room-names';
import { gameAvatars, syncSavedGameAvatar, validateAvatarJpeg } from '../game-avatars';
import { profileSyncEnabled } from './game-profile-sync';
import { updateSkillKeys } from './skill-key-sync';
import type { QuickPlayAccess } from '../quick-play';
import { desktopVersion } from '../web-player-access';
import { randomUUID } from 'node:crypto';
import type { Express, Request, RequestHandler, Response } from 'express';
import { canStartDesktopRoom, ForceRoomReady, desktopRoomAdmins, markRoomPresent, roomActionReminder, syncRoomPresence } from '../desktop-formal-room';
import { formalServerLifecycle } from '../formal-server-lifecycle';
import { GAME_MODE_MANIFESTS } from '../game-mode';
import { canConfirmUndercoverReady, enqueueMatchRuntimeCommand } from '../match-runtime-orchestrator';
import { supportsFormalMatchMode } from '../match-runtime-types';
import { sanitizeForPublic } from '../player-utils';
import { GamePhase, type GameModeId, type GameSession, type Player } from '../types';
import type { LobbyIdentityService } from './identity-service';
import { isVerifiedSteamIdentity, verifiedSteamIds, type IdentityRecord, type LobbyMembershipRecord } from './identity-types';

interface DesktopRoomDependencies {
    quickPlay?: QuickPlayAccess;
    service: LobbyIdentityService;
    authenticate: (req: Request, res: Response) => Promise<{ identityId: string; playerOnly?: true } | undefined>;
    sameOrigin: RequestHandler;
    getSession: () => GameSession;
    onPlayerJoined: (membership: LobbyMembershipRecord) => void | Promise<void>;
    issuePlayerSocketTicket: (identityId: string, membership: LobbyMembershipRecord) => object;
    hasMatchSocket?: (playerId: string) => boolean;
    publish: () => void;
    start: (host: Player) => boolean;
    changeMode: (modeId: GameModeId) => void;
}

const prefix = '/api/player-center/desktop-room';
const playerPrefix = '/api/player-center/room';
const canAuthenticateSteam = (steamId: unknown): steamId is string =>
    typeof steamId === 'string' && /^7656119\d{10}$/.test(steamId);

function bindingSummary(identity: IdentityRecord, playerOnly = false) {
    const verified = verifiedSteamIds(identity);
    const desktop = !playerOnly && process.env.CAOREN_DESKTOP_PLAY === '1';
    return {
        boundSteamIds: playerOnly ? verified : playIds(identity),
        verifiedSteamIds: verified,
        profileSteamIds: desktop ? playIds(identity) : verified,
        linkedSteamIds: desktop ? linkedProfileIds(identity) : verified,
        pendingProfileSteamId: desktop ? identity?.pendingProfileSteamId : undefined,
    };
}

function canSetPreferences(identity: IdentityRecord, steamId: string, playerOnly = false) {
    return !playerOnly && process.env.CAOREN_DESKTOP_PLAY === '1'
        ? canPlay(identity, steamId) : isVerifiedSteamIdentity(identity, steamId);
}

export function registerDesktopRoomRoutes(app: Express, dep: DesktopRoomDependencies): void {
    const force = new ForceRoomReady();
    const fail = (res: Response, status: number, error: string) => res.status(status).json({ success: false, error });
    const findSeat = (room: GameSession, identityId: string, admin: boolean) =>
        Object.values(room.players).find(player => {
            if (player.identityId !== identityId || (player.role === 'Admin') !== admin) return false;
            if (admin) return true;
            const membership = player.membershipId && dep.service.getMembership(player.membershipId);
            return !!membership && membership.sessionId === room.sessionId && membership.identityId === identityId &&
                !membership.leftAt && !membership.blockedAt;
        });

    app.get(`${prefix}/account`, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const identity = dep.service.getIdentity(account.identityId);
        if (!identity) return fail(res, 401, 'account_unavailable');
        res.setHeader('Cache-Control', 'no-store');
        return res.json({ success: true, ageConfirmed: !!dep.service.getLoginAccount(account.identityId)?.age14ConfirmedAt, identityId: account.identityId, name: identity.displayName,
            ...bindingSummary(identity, account.playerOnly),
            canHost: !account.playerOnly && desktopRoomAdmins.allows(account.identityId, dep.service),
            steamAvatarEnabled: identity.steamAvatarEnabled === true, avatarLogo: identity.avatarLogo, avatarJpeg: identity.avatarJpeg, guidePending: identity.desktopRoomGuide === 'pending' });
    });

    app.post(`${prefix}/quick-play`, dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        if (account.playerOnly || !desktopVersion(req.headers) || account.identityId !== req.body?.identityId ||
            !desktopRoomAdmins.allows(account.identityId, dep.service))
            return fail(res, 403, 'admin_required');
        if (!dep.quickPlay) return fail(res, 503, 'quick_play_unavailable');
        const { open, revision } = req.body;
        if (typeof open !== 'boolean' || !Number.isSafeInteger(revision) || revision < 0)
            return fail(res, 400, 'invalid_quick_play_setting');
        try {
            if (!dep.quickPlay.update(open, revision)) return res.status(409).json({
                success: false, error: 'quick_play_changed', ...dep.quickPlay.snapshot(),
            });
            return res.json({ success: true, ...dep.quickPlay.snapshot() });
        } catch {
            return fail(res, 503, 'quick_play_save_failed');
        }
    });

    app.post(`${prefix}/visit`, dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const status = await dep.service.visitDesktopRoom(account.identityId, req.body?.readGuide === true);
        return res.json({ success: true, guidePending: status === 'pending' });
    });

    app.get([prefix, playerPrefix], async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const room = dep.getSession();
        const player = findSeat(room, account.identityId, false);
        const authorized = !account.playerOnly && req.path === prefix && desktopRoomAdmins.allows(account.identityId, dep.service);
        const admin = authorized ? findSeat(room, account.identityId, true) : undefined;
        markRoomPresent(player, admin);
        syncRoomPresence(room, dep.hasMatchSocket);
        const publicState = sanitizeForPublic(room, player?.playerId);
        const state = {
            sessionId: room.sessionId,
            matchId: room.matchId,
            phase: room.phase,
            selectedMap: room.selectedMap,
            selectedSide: room.selectedSide,
            matchOptions: {
                gameModeId: room.matchOptions?.gameModeId,
                gameModeWarmupSeconds: room.matchOptions?.gameModeWarmupSeconds,
                gameModeCvarOverrides: room.matchOptions?.gameModeCvarOverrides,
            },
            players: player ? publicState.players : Object.fromEntries(Object.values(room.players).map(seat => [
                seat.playerId, { playerId: seat.playerId, name: seat.name, role: seat.role, rosterTeam: seat.rosterTeam,
                    isReady: seat.isReady, lobbyReady: seat.lobbyReady, isOnline: seat.isOnline },
            ])) as typeof publicState.players,
            formalServer: room.formalServer,
            formalServerAvailable: publicState.formalServerAvailable,
            matchRuntime: room.matchRuntime && {
                stage: room.matchRuntime.stage,
                readySeats: publicState.matchRuntime?.readySeats?.filter((seat: { seatId: string }) => seat.seatId === player?.playerId),
            },
        };
        const ids = Object.values(room.players).flatMap(seat => seat.identityId ? [seat.identityId] : []);
        const profiles = dep.service.desktopRoomProfiles(ids);
        for (const seat of Object.values(room.players)) {
            const view = state.players[seat.playerId];
            if (!seat.identityId || !view) continue;
            const identity = profiles[seat.identityId];
            view.avatarLogo = identity?.avatarLogo;
            view.avatarJpeg = identity?.avatarLogo ? undefined : identity?.avatarJpeg ?? (identity?.steamAvatarEnabled && seat.steamId ? identity.steamAvatarJpegs?.[seat.steamId] : undefined);
        }
        const identity = dep.service.getIdentity(account.identityId);
        res.setHeader('Cache-Control', 'no-store');
        return res.json({
            success: true,
            canHost: authorized,
            identityId: account.identityId,
            hosting: !!admin,
            playerId: player?.playerId,
            selectedSteamId: player?.steamId,
            // findSeat has already checked current membership for this exact snapshot.
            ...(req.path === prefix && bindingSummary(identity, account.playerOnly)),
            actionReminder: req.path === prefix ? roomActionReminder(room, player) : undefined,
            state,
            profile: { name: identity?.displayName, avatarJpeg: identity?.avatarJpeg, avatarLogo: identity?.avatarLogo, steamAvatarEnabled: identity?.steamAvatarEnabled === true },
            modes: Object.values(GAME_MODE_MANIFESTS).map(mode => ({
                id: mode.id, name: mode.displayName, available: supportsFormalMatchMode(mode.id),
            })),
        });
    });

    app.post(`${prefix}/skill-keys`, dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const steamId = req.body?.steamId;
        const identity = dep.service.getIdentity(account.identityId);
        if (!identity || !canAuthenticateSteam(steamId) || !canSetPreferences(identity, steamId, account.playerOnly))
            return fail(res, 403, 'game_binding_required');
        if (!updateSkillKeys(dep.service, account.identityId, steamId, req.body.keys))
            return fail(res, 400, 'invalid_skill_keys');
        return res.json({ success: true });
    });

    app.post(`${prefix}/steam-avatar`, dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const steamId = req.body?.steamId;
        const identity = dep.service.getIdentity(account.identityId);
        if (!identity || !canAuthenticateSteam(steamId) || !canSetPreferences(identity, steamId, account.playerOnly))
            return fail(res, 403, 'game_binding_required');
        try {
            if (!identity.steamAvatarEnabled) return fail(res, 403, 'steam_avatar_disabled');
            if (req.body?.jpeg !== null) validateAvatarJpeg(req.body?.jpeg);
            await gameAvatars.sync(await dep.service.rememberSteamAvatar(account.identityId, steamId, req.body.jpeg));
            return res.json({ success: true });
        } catch (error) {
            if (error instanceof Error && error.message === 'steam_avatar_disabled') return fail(res, 403, 'steam_avatar_disabled');
            if (error instanceof Error && error.message === 'avatar_invalid') return fail(res, 400, 'avatar_invalid');
            return fail(res, 503, 'avatar_sync_unavailable');
        }
    });

    app.post([prefix + '/profile', playerPrefix + '/profile'], dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        try {
            if (req.body?.avatarJpeg != null) validateAvatarJpeg(req.body.avatarJpeg);
            const previousRoom = dep.getSession();
            const canRenameSeats = (phase: GamePhase) => phase === GamePhase.Lobby ||
                (profileSyncEnabled() && phase === GamePhase.PreGameSetup);
            const identity = await dep.service.updateDesktopProfile(account.identityId, req.body?.name,
                req.body?.avatarJpeg, req.body?.avatarMode, () =>
                    dep.getSession() === previousRoom && canRenameSeats(previousRoom.phase) ? previousRoom.sessionId : undefined);
            const room = dep.getSession();
            if (room === previousRoom && canRenameSeats(room.phase)) {
                for (const seat of Object.values(room.players)) {
                    if (seat.identityId === account.identityId) seat.name = identity.displayName;
                }
                dep.publish();
            }
            const avatarSyncPending = !await syncSavedGameAvatar(identity);
            return res.json({ success: true, name: identity.displayName,
                gameProfileSync: { nickname: profileSyncEnabled(), avatar: gameAvatars.configured, avatarSyncPending } });
        } catch (error) {
            const reason = error instanceof Error ? error.message : '';
            return fail(res, 400, ['display_name_invalid', 'avatar_invalid', 'nickname_in_use'].includes(reason) ? reason : 'profile_unavailable');
        }
    });

    app.post([prefix + '/join', playerPrefix + '/join'], dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const room = dep.getSession();
        if (req.body?.sessionId !== room.sessionId) return fail(res, 409, 'room_changed');
        const steamId: unknown = req.body?.steamId;
        const identity = dep.service.getIdentity(account.identityId);
        if (!identity || !canAuthenticateSteam(steamId) || !(account.playerOnly || req.path.startsWith(playerPrefix + '/')
            ? isVerifiedSteamIdentity(identity, steamId) : canPlay(identity, steamId))) {
            return fail(res, 409, 'game_binding_required');
        }
        if (req.body?.as === 'admin') {
            if (account.playerOnly || req.path === playerPrefix + '/join') return fail(res, 403, 'player_only');
            if (!desktopRoomAdmins.allows(account.identityId, dep.service)) return fail(res, 403, 'admin_required');
            const label = await resolveRoomName(identity, steamId);
            if (dep.getSession() !== room) return fail(res, 409, 'room_changed');
            const current = dep.service.getIdentity(account.identityId);
            if (!desktopRoomAdmins.allows(account.identityId, dep.service) || !current || !canPlay(current, steamId))
                return fail(res, 403, 'admin_required');
            const previous = findSeat(room, account.identityId, true);
            if (previous) {
                if (previous.steamId !== steamId) return fail(res, 409, 'match_steam_locked');
                return res.json({ success: true });
            }
            const playerId = randomUUID();
            room.players[playerId] = {
                playerId, identityId: account.identityId, steamId,
                name: current.customDisplayName ? current.displayName : label || current.displayName,
                role: 'Admin', isReady: false, isOnline: true,
            };
            room.playerOrder.push(playerId);
            markRoomPresent(room.players[playerId]);
            if (room.phase === GamePhase.Lobby) room.desktopFormalRoom = true;
            dep.publish();
            return res.json({ success: true });
        }
        if (req.body?.as !== 'player') return fail(res, 400, 'invalid_room_role');
        if (room.phase !== GamePhase.Lobby && !findSeat(room, account.identityId, false)) {
            return fail(res, 409, 'match_not_waiting');
        }
        try { await gameAvatars.sync(identity); }
        catch { return fail(res, 503, 'avatar_sync_unavailable'); }
        const joined = await dep.service.joinPlayerCenterMatch(account.identityId, room.sessionId, false, steamId,
            !account.playerOnly && req.path === prefix + '/join');
        if (!joined.ok) return fail(res, 409, joined.reason);
        const replaced = dep.getSession() !== room;
        if (replaced || (room.phase !== GamePhase.Lobby && !findSeat(room, account.identityId, false))) {
            if (joined.created) await dep.service.leaveMembership(joined.membership.membershipId);
            return fail(res, 409, replaced ? 'room_changed' : 'match_not_waiting');
        }
        if (room.phase === GamePhase.Lobby && desktopRoomAdmins.configured()) room.desktopFormalRoom = true;
        const host = findSeat(room, account.identityId, true);
        if (host && host.steamId === steamId) host.name = joined.membership.nickname;
        await dep.onPlayerJoined(joined.membership);
        markRoomPresent(findSeat(room, account.identityId, false));
        return res.json({ success: true, ...dep.issuePlayerSocketTicket(account.identityId, joined.membership) });
    });

    app.post([prefix + '/action', playerPrefix + '/action'], dep.sameOrigin, async (req, res) => {
        const account = await dep.authenticate(req, res);
        if (!account) return;
        const room = dep.getSession();
        if (req.body?.sessionId !== room.sessionId) return fail(res, 409, 'room_changed');
        const action: unknown = req.body?.action;
        if (req.path === playerPrefix + '/action' && req.body?.phase !== room.phase) return fail(res, 409, 'room_phase_locked');
        if (!room.desktopFormalRoom && action !== 'ready') return fail(res, 409, 'room_phase_locked');
        const steamId: unknown = req.body?.steamId;
        const identity = dep.service.getIdentity(account.identityId);
        if (!identity || !canAuthenticateSteam(steamId) || !(account.playerOnly || req.path.startsWith(playerPrefix + '/')
            ? isVerifiedSteamIdentity(identity, steamId) : canPlay(identity, steamId))) {
            return fail(res, 409, 'game_binding_required');
        }
        if (action === 'ready') {
            if (room.phase !== GamePhase.Lobby) return fail(res, 409, 'room_phase_locked');
            const player = findSeat(room, account.identityId, false);
            if (!player || player.role !== 'Player' || player.steamId !== steamId) return fail(res, 409, 'player_seat_required');
            if (typeof req.body?.ready !== 'boolean') return fail(res, 400, 'invalid_ready_state');
            player.lobbyReady = req.body.ready ? 'self' : undefined;
            dep.publish();
            return res.json({ success: true });
        }
        if (action === 'game-ready') {
            const player = findSeat(room, account.identityId, false);
            if (!player || player.role !== 'Player' || player.steamId !== steamId ||
                (player.rosterTeam !== 'A' && player.rosterTeam !== 'B')) return fail(res, 409, 'player_seat_required');
            if (!canConfirmSeat(room, player, identity)) return fail(res, 409, 'player_seat_required');
            if (!canConfirmUndercoverReady(room, player)) {
                return fail(res, 409, 'undercover_task_unread');
            }
            const runtime = room.matchRuntime;
            if (!runtime || !['staging', 'warmup', 'readyCheck'].includes(runtime.stage)) return fail(res, 409, 'room_phase_locked');
            if (!enqueueMatchRuntimeCommand(room, 'set_ready_from_web', { steamId, ready: true })) {
                return fail(res, 409, 'match_server_unavailable');
            }
            dep.publish();
            return res.json({ success: true, pending: true });
        }
        if (account.playerOnly || req.path === playerPrefix + '/action') return fail(res, 403, 'player_only');
        const admin = desktopRoomAdmins.allows(account.identityId, dep.service) ? findSeat(room, account.identityId, true) : undefined;
        if (!admin || admin.steamId !== steamId) return fail(res, 403, 'admin_required');
        if (action === 'open-server') {
            try { await formalServerLifecycle.open(room, dep.publish); }
            catch { return fail(res, 409, 'match_server_unavailable'); }
            return res.json({ success: true });
        }
        if (room.phase !== GamePhase.Lobby) return fail(res, 409, 'room_phase_locked');
        if (action === 'change-mode') {
            const modeId: unknown = req.body?.modeId;
            if (typeof modeId !== 'string' || !Object.prototype.hasOwnProperty.call(GAME_MODE_MANIFESTS, modeId) ||
                !supportsFormalMatchMode(modeId)) {
                return fail(res, 409, 'match_mode_unavailable');
            }
            dep.changeMode(modeId as GameModeId);
            dep.publish();
            return res.json({ success: true });
        }
        if (action === 'force-ready-preview') {
            const preview = force.preview(room, account.identityId);
            return preview ? res.json({ success: true, ...preview }) : fail(res, 409, 'no_unready_players');
        }
        if (action === 'force-ready-confirm') {
            if (!force.confirm(room, account.identityId, req.body?.token)) return fail(res, 409, 'force_ready_preview_changed');
        } else if (action === 'start') {
            if (!canStartDesktopRoom(room)) return fail(res, 409, 'room_not_ready');
            const modeId = room.matchOptions.gameModeId ?? 'competitive';
            if (!supportsFormalMatchMode(modeId)) return fail(res, 409, 'match_mode_unavailable');
            dep.changeMode(modeId);
            if (!dep.start(admin)) return fail(res, 409, 'room_not_ready');
        } else {
            return fail(res, 400, 'invalid_room_action');
        }
        dep.publish();
        return res.json({ success: true });
    });
}
