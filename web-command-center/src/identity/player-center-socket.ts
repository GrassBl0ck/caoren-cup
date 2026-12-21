import { readPlayerCookie } from './session-cookies';
import { LobbyIdentityService } from './identity-service';
import { PlayerCenterSessionStore } from './player-center-session-store';

export const bindPlayerCenterSocketIdentity = async (input: {
    cookieHeader: string | undefined;
    socketData: Record<string, any>;
    sessionStore: PlayerCenterSessionStore;
    service: LobbyIdentityService;
}): Promise<'missing' | 'invalid' | 'authenticated'> => {
    const rawToken = readPlayerCookie(input.cookieHeader);
    if (!rawToken) return 'missing';
    const session = await input.sessionStore.use(rawToken);
    const account = session ? input.service.getLoginAccount(session.identityId) : undefined;
    const identity = session ? input.service.getIdentity(session.identityId) : undefined;
    if (!session || !account || !identity || !account.enabled ||
        (account.passwordState === 'active' && !account.password) || account.updatedAt !== session.accountUpdatedAt) {
        await input.sessionStore.revokeCurrent(rawToken);
        delete input.socketData.identityId;
        delete input.socketData.playerCenterSessionId;
        return 'invalid';
    }
    if (!account.age14ConfirmedAt || input.service.deviceWasForgotten(session.currentDeviceTokenId)) return 'invalid';
    if (session.playerOnly) input.socketData.playerOnly = true;
    input.socketData.identityId = session.identityId;
    input.socketData.playerCenterSessionId = session.sessionId;
    return 'authenticated';
};
