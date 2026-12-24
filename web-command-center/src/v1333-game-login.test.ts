// Load these stateful CommonJS modules through one loader after the test environment is set.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';

test('plugin login tickets are purpose-bound and never create lobby seats', async (t) => {
    const runtimeDir = path.resolve(__dirname, '..', 'runtime', `legacy-socket-test-${process.pid}-${Date.now()}`);
    fs.mkdirSync(runtimeDir, { recursive: true });
    t.after(() => fs.rmSync(runtimeDir, { recursive: true, force: true }));
    process.env.PLUGIN_TOKEN = 'local-test-bridge';
    process.env.IDENTITY_STORE_PATH = path.join(runtimeDir, 'identity-store.json');

    const [{ registerGameCodeLogin, v1333ConsumeGameLoginTicket, v1333IssueGameLoginCode }, identityRuntime, sessionManager, constants] = await Promise.all([
        (require('./v1333-game-login') as typeof import('./v1333-game-login')),
        (require('./identity/identity-runtime') as typeof import('./identity/identity-runtime')),
        (require('./session-manager') as typeof import('./session-manager')),
        (require('./game-constants') as typeof import('./game-constants')),
    ]);
    await identityRuntime.initializeIdentityRuntime();
    const session = sessionManager.createInitialSession();
    sessionManager.setSession(session);
    const routes = new Map<string, any>();
    registerGameCodeLogin({ get() {}, post(route: string, handler: any) { routes.set(route, handler); } } as any, {});
    let registerStatus = 200;
    let registerResponse: any;
    const registerRes = {
        set() { return this; },
        status(code: number) { registerStatus = code; return this; },
        json(body: any) { registerResponse = body; return this; },
    };
    await routes.get('/api/plugin/account-register')({ header: () => constants.PLUGIN_TOKEN, body: {
        steamId: '76561198000000036', name: 'New Player', loginName: 'Should_Not_Register', password: 'not-a-real-password',
    } }, registerRes);
    assert.equal(registerStatus, 410);
    assert.equal(registerResponse.error, 'account_registration_on_web');
    await routes.get('/api/plugin/game-login-code')({ header: () => undefined, query: { token: constants.PLUGIN_TOKEN } }, registerRes);
    assert.equal(registerStatus, 401);
    assert.equal(identityRuntime.lobbyIdentityService.findIdentityBySteamId('76561198000000036'), undefined);

    const issue = routes.get('/api/plugin/game-login-code');
    const request = { header: () => constants.PLUGIN_TOKEN, body: { steamId: '76561198000000036', name: 'player' } };
    await issue(request, registerRes);
    assert.equal(registerResponse.purpose, 'bind');
    assert.equal(v1333ConsumeGameLoginTicket(registerResponse.code, 'login'), undefined);
    await issue({ ...request, body: { ...request.body, purpose: 'login' } }, registerRes);
    assert.equal(registerResponse.purpose, 'login');
    assert.equal(v1333ConsumeGameLoginTicket(registerResponse.code, 'login')?.steamId, request.body.steamId);
    await issue({ ...request, body: { ...request.body, purpose: 'other' } }, registerRes);
    assert.equal(registerStatus, 400);

    const firstCode = v1333IssueGameLoginCode('76561198000000035', 'Legacy Socket Player');
    assert.deepEqual(session.players, {});
    assert.equal(identityRuntime.lobbyIdentityService.findIdentityBySteamId('76561198000000035'), undefined);
    assert.equal(v1333ConsumeGameLoginTicket(firstCode.code)?.steamId, '76561198000000035');
});
