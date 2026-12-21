import type { Socket } from 'socket.io';

import { V1333_PLUGIN_ONLINE_TTL_MS } from '../game-constants';
import type { LobbyIdentityService } from '../identity/identity-service';
import type { PlayerCenterSessionStore } from '../identity/player-center-session-store';
import { lobbyIdentityService, playerCenterSessionStore } from '../identity/identity-runtime';
import { cancelPluginCommands } from '../plugin-command-queue';
import { getSession } from '../session-manager';
import { findPlayerById } from '../player-utils';
import type { Player } from '../types';
import { connectedProfileSteamIds, skinGroupsEnabled } from '../identity/game-profile-sync';
import { linkedProfileIds } from '../identity/desktop-play';
import { verifiedSteamIds } from '../identity/identity-types';
import { resolveSkinActor, type SkinActorPlayer } from './permissions';
import { buildBridgeHealth, publicWeaponPaintsHealth } from './health';
import { weaponPaintsRuntime } from './runtime';
import type { WeaponPaintsSettingsStore } from './settings';
import type { WeaponPaintsService } from './service';
import type { SkinAuditEntry, SkinGroupScope } from './repository';
import { groupIdPattern, sameSkinGroup, validateSkinGroupName, type SkinGroupSource } from './skin-groups';

export const WEAPONPAINTS_ACTION = 'WEAPONPAINTS_ACTION';
export const WEAPONPAINTS_ADMIN = 'WEAPONPAINTS_ADMIN';
export const WEAPONPAINTS_STATUS = 'WEAPONPAINTS_STATUS';

export const executeWeaponPaintsAdminAction = async (
    settings: WeaponPaintsSettingsStore,
    player: SkinActorPlayer | undefined,
    payload: Record<string, any>,
) => {
    if (player?.role !== 'Admin') throw new Error('只有管理员可以修改网页换肤总开关。');
    if (payload?.action !== 'setEnabled') throw new Error('未知的换肤管理操作。');
    if (typeof payload.enabled !== 'boolean') throw new Error('网页换肤总开关必须是布尔值。');
    await settings.setEnabled(payload.enabled);
    const canceledRefreshCommands = payload.enabled ? 0 : cancelPluginCommands((command) =>
        command.type === 'EXECUTE_SERVER_COMMAND' &&
        /^wp_refresh\s/i.test(String(command.payload?.command || '')));
    return { enabled: payload.enabled, canceledRefreshCommands };
};

export const resolvePlayerCenterSkinActor = async (input: {
    socketData: Record<string, any>;
    sessionStore: PlayerCenterSessionStore;
    service: LobbyIdentityService;
    requestedSteamId: unknown;
}) => {
    const identityId = String(input.socketData.identityId || '');
    const session = await input.sessionStore.useBoundSession(
        input.socketData.playerCenterSessionId,
        identityId,
    );
    const account = session ? input.service.getLoginAccount(identityId) : undefined;
    const identity = session ? input.service.getIdentity(identityId) : undefined;
    const usable = account?.passwordState === 'active' ? !!account.password
        : account?.passwordState === 'steam_only' && !!identity?.gameBoundAt;
    if (!session || !account?.enabled || !identity || !usable || account.updatedAt !== session.accountUpdatedAt) {
        delete input.socketData.identityId;
        delete input.socketData.playerCenterSessionId;
        throw new Error('玩家中心会话已失效，请重新登录。');
    }
    const allowed = session.playerOnly ? verifiedSteamIds(identity) : linkedProfileIds(identity);
    const selected = String(input.requestedSteamId || allowed[0] || '');
    const steamId = allowed.includes(selected) ? selected : allowed[0];
    return resolveSkinActor({ identityId, steamId }, input.requestedSteamId, new Set());
};

export const authorizeWeaponPaintsSocketActor = async (input: {
    socketData: Record<string, any>;
    players: Record<string, Player>;
    sessionStore: PlayerCenterSessionStore;
    identityService: LobbyIdentityService;
    requestedSteamId: unknown;
}) => {
    const playerId = String(input.socketData.playerId || '');
    const player = playerId ? input.players[playerId] : undefined;
    if (player?.role === 'Admin') {
        return resolveSkinActor(player, input.requestedSteamId, verifiedSteamIdsFrom(input.players));
    }
    return resolvePlayerCenterSkinActor({
        socketData: input.socketData,
        sessionStore: input.sessionStore,
        service: input.identityService,
        requestedSteamId: input.requestedSteamId,
    });
};

export const resolveWeaponPaintsSocketStatus = async (input: {
    socketData: Record<string, any>;
    players: Record<string, Player>;
    sessionStore: PlayerCenterSessionStore;
    identityService: LobbyIdentityService;
}) => {
    const playerId = String(input.socketData.playerId || '');
    const player = playerId ? input.players[playerId] : undefined;
    if (player?.role === 'Admin') return { isAdmin: true as const };
    const actor = await resolvePlayerCenterSkinActor({
        socketData: input.socketData,
        sessionStore: input.sessionStore,
        service: input.identityService,
        requestedSteamId: undefined,
    });
    return { isAdmin: false as const, actor };
};

const verifiedSteamIdsFrom = (players: Record<string, Player>) => new Set(
    Object.values(players)
        .filter((player) => player.identityLevel === 'longTerm' && player.confirmationState === 'confirmed' && /^7656119\d{10}$/.test(String(player.steamId || '')))
        .map((player) => String(player.steamId)),
);

export const executeWeaponPaintsAction = async (
    service: WeaponPaintsService,
    player: SkinActorPlayer | undefined,
    verifiedSteamIds: ReadonlySet<string>,
    payload: Record<string, any>,
) => {
    const actor = resolveSkinActor(player, payload.targetSteamId, verifiedSteamIds);
    return executeResolvedWeaponPaintsAction(service, actor, payload);
};

const executeResolvedWeaponPaintsAction = async (
    service: WeaponPaintsService,
    actor: ReturnType<typeof resolveSkinActor>,
    payload: Record<string, any>,
    scope?: SkinGroupScope,
    refreshIds?: string[],
) => {
    switch (String(payload.action || '')) {
        case 'load': return service.load(actor, scope);
        case 'saveWeapon': return service.saveWeapon(actor, payload.weapon || {}, scope, refreshIds,
            Number.isInteger(payload.expectedStatTrakCount) ? payload.expectedStatTrakCount : undefined);
        case 'saveCosmetic': return service.saveCosmetic(actor, payload.cosmetic || {}, scope, refreshIds);
        case 'reset': return service.reset(actor, payload.team, scope, refreshIds);
        case 'forceRefresh': return service.forceRefresh(actor);
        default: throw new Error('未知的换肤操作。');
    }
};

const legacyMutations = new Set(['saveWeapon', 'saveCosmetic', 'reset']);
const groupActions = new Set(['createGroup', 'renameGroup', 'activateGroup']);

async function handleSkinGroupAction(
    service: WeaponPaintsService,
    actor: ReturnType<typeof resolveSkinActor>,
    payload: Record<string, any>,
    identityId: string,
) {
    const groups = weaponPaintsRuntime.requireGroupRepository();
    const identity = lobbyIdentityService.getIdentity(identityId);
    if (!identity || !lobbyIdentityService.getLoginAccount(identityId)?.enabled ||
        !linkedProfileIds(identity).includes(actor.targetSteamId)) throw new Error('请先从客户端进入游戏，关联当前 Steam 的换肤资料。');
    identityId = lobbyIdentityService.skinProfileId(identity, actor.targetSteamId);
    const current = await groups.listGroups(identityId);
    const sourceIds = linkedProfileIds(identity).filter(id => lobbyIdentityService.skinProfileId(identity, id) === identityId);
    const refreshIds = connectedProfileSteamIds(getSession(), sourceIds);
    const scope = { identityId, active: current.active };
    const audit = (action: SkinAuditEntry['action']): SkinAuditEntry => ({ ...actor, action });
    if (payload.action === 'load') {
        return { ...await service.load(actor, scope), skinGroups: { ...current, sourceIds } };
    }
    if (legacyMutations.has(payload.action)) {
        const expected = payload.expectedGroup === undefined ? null : payload.expectedGroup;
        if (!sameSkinGroup(current.active, expected)) throw new Error('启用组已变化，请刷新换肤中心后再编辑。');
        return executeResolvedWeaponPaintsAction(service, actor, payload, scope, current.active ? refreshIds : undefined);
    }
    if (payload.action === 'createGroup') {
        let source: SkinGroupSource | undefined;
        if (payload.sourceSteamId !== undefined) {
            if (!sourceIds.includes(payload.sourceSteamId) || payload.sourceGroupId !== undefined) throw new Error('请选择本人已绑定的 Steam 账号。');
            source = { steamId: payload.sourceSteamId };
        } else if (payload.sourceGroupId !== undefined) {
            if (!current.groups.some(group => group.id === payload.sourceGroupId)) throw new Error('找不到这个皮肤组。');
            source = { groupId: payload.sourceGroupId };
        }
        try {
            const created = await groups.createGroup(identityId, validateSkinGroupName(payload.name), source, audit('create_group'));
            if (created.activated) service.refreshPlayers(refreshIds);
            return created;
        } catch (error) {
            if ((error as { code?: string })?.code === 'ER_DUP_ENTRY') throw new Error('这个皮肤组名称已经存在。');
            throw error;
        }
    }
    if (typeof payload.groupId === 'string' && groupIdPattern.test(payload.groupId)) {
        if (payload.action === 'renameGroup') {
            try {
                await groups.renameGroup(identityId, payload.groupId, validateSkinGroupName(payload.name), audit('rename_group'));
                return;
            } catch (error) {
                if ((error as { code?: string })?.code === 'ER_DUP_ENTRY') throw new Error('这个皮肤组名称已经存在。');
                throw error;
            }
        }
        if (payload.action === 'activateGroup') {
            if (await groups.activateGroup(identityId, payload.groupId, payload.expectedGroup, audit('activate_group'))) {
                service.refreshPlayers(refreshIds);
            }
            return;
        }
    }
    throw new Error('未知的皮肤组操作。');
}

export const registerWeaponPaintsSocketHandlers = (socket: Socket) => {
    socket.on(WEAPONPAINTS_STATUS, async (callback?: (response: unknown) => void) => {
        const respond = typeof callback === 'function' ? callback : () => undefined;
        const session = getSession();
        const verified = Object.values(session.players)
            .filter((candidate) => candidate.identityLevel === 'longTerm' && candidate.confirmationState === 'confirmed' && /^7656119\d{10}$/.test(String(candidate.steamId || '')))
            .map((candidate) => ({ steamId: candidate.steamId, name: candidate.name }));
        const health = await weaponPaintsRuntime.health(buildBridgeHealth(
            session.liveGameData,
            Date.now(),
            V1333_PLUGIN_ONLINE_TTL_MS,
        ));
        let statusAccess: Awaited<ReturnType<typeof resolveWeaponPaintsSocketStatus>> | undefined;
        const hadPlayerCenterSession = !!socket.data.identityId || !!socket.data.playerCenterSessionId;
        try {
            statusAccess = await resolveWeaponPaintsSocketStatus({
                socketData: socket.data,
                players: session.players,
                sessionStore: playerCenterSessionStore,
                identityService: lobbyIdentityService,
            });
        } catch {
            if (hadPlayerCenterSession && !socket.data.identityId) socket.emit('PLAYER_CENTER_SESSION_INVALID');
        }
        const isAdmin = statusAccess?.isAdmin === true;
        respond({
            success: true,
            health: publicWeaponPaintsHealth(health),
            isAdmin,
            canUse: health.settings.enabled && !!statusAccess,
            targets: isAdmin ? verified : undefined,
        });
    });

    socket.on(WEAPONPAINTS_ADMIN, async (payload: Record<string, any>, callback?: (response: unknown) => void) => {
        const respond = typeof callback === 'function' ? callback : () => undefined;
        try {
            const session = getSession();
            const player = socket.data.playerId ? findPlayerById(session, socket.data.playerId) : undefined;
            const data = await executeWeaponPaintsAdminAction(
                weaponPaintsRuntime.settings,
                player,
                payload || {},
            );
            respond({ success: true, data });
        } catch (error) {
            respond({ success: false, error: error instanceof Error ? error.message : '换肤管理操作失败。' });
        }
    });

    socket.on(WEAPONPAINTS_ACTION, async (payload: Record<string, any>, callback?: (response: unknown) => void) => {
        const respond = typeof callback === 'function' ? callback : () => undefined;
        const hadPlayerCenterSession = !!socket.data.identityId || !!socket.data.playerCenterSessionId;
        try {
            const session = getSession();
            const actor = await authorizeWeaponPaintsSocketActor({
                socketData: socket.data,
                players: session.players,
                sessionStore: playerCenterSessionStore,
                identityService: lobbyIdentityService,
                requestedSteamId: payload?.targetSteamId ?? payload?.selectedSteamId,
            });
            const service = weaponPaintsRuntime.requireService();
            const input = payload || {};
            let data;
            if (skinGroupsEnabled() && actor.actorRole === 'Player') {
                data = await handleSkinGroupAction(service, actor, input, String(socket.data.identityId));
            } else {
                if (groupActions.has(input.action)) throw new Error('当前身份不能管理共享皮肤组。');
                let scope: SkinGroupScope | undefined;
                if (skinGroupsEnabled() && legacyMutations.has(input.action)) {
                    const owner = lobbyIdentityService.findLinkedProfile(actor.targetSteamId);
                    if (owner) {
                        const identityId = lobbyIdentityService.skinProfileId(owner, actor.targetSteamId);
                        const { active } = await weaponPaintsRuntime.requireGroupRepository().listGroups(identityId);
                        if (active) throw new Error('该玩家正在使用共享组，请由组主人修改。');
                        scope = { identityId, active: null };
                    }
                }
                data = await executeResolvedWeaponPaintsAction(service, actor, input, scope);
            }
            respond({ success: true, data });
        } catch (error) {
            if (hadPlayerCenterSession && !socket.data.identityId) socket.emit('PLAYER_CENTER_SESSION_INVALID');
            respond({ success: false, error: error instanceof Error ? error.message : '换肤操作失败。' });
        }
    });
};
