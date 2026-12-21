import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { once } from 'node:events';
import { mkdtemp, rm } from 'node:fs/promises';
import { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test, { TestContext } from 'node:test';
import express from 'express';
import { IdentityStore } from './identity-store';
import { LobbyIdentityService } from './identity-service';
import { PlayerCenterSessionStore } from './player-center-session-store';
import { identityReceiver } from './identity-link';
import { registerLinkedSignup } from './registration-relay';
import { verifiedSteamIds } from './identity-types';

async function fixture(t: TestContext) {
    const folder = await mkdtemp(path.join(tmpdir(), 'cup-link-'));
    t.after(() => rm(folder, { recursive: true, force: true }));
    const store = new IdentityStore(path.join(folder, 'identity.json'));
    const sessions = new PlayerCenterSessionStore(path.join(folder, 'sessions.json'));
    const source = new IdentityStore(path.join(folder, 'source.json'));
    await Promise.all([source.load(), store.load(), sessions.load()]);
    const primary = new LobbyIdentityService(source);
    const service = new LobbyIdentityService(store);
    const registered = await primary.registerVerifiedEmailAccount({ email: 'new@example.com', password: 'test-password', age14: true });
    const id = registered.identity.identityId;
    const ids = new Set<string>();
    const revoked: string[] = [];
    const erased: string[] = [];
    const hooks = { revoke: (e: { identityId: string }) => revoked.push(e.identityId), erase: (id: string) => erased.push(id) };
    const apply = identityReceiver(store, sessions, ids, hooks);
    const snapshot = (): Parameters<typeof apply>[0] => ({
        version: 1, records: [[primary.getLoginAccount(id), primary.getIdentity(id)]], removed: [],
    });
    return { store, source, service, primary, sessions, id, ids, hooks, revoked, erased, apply, snapshot };
}

test('linked signup passes only approved fields, excludes sessions and retries only the local read', async t => {
    const { service, ids, apply, snapshot } = await fixture(t);
    const origin = 'https://entry.example';
    const registrationOrigin = 'https://primary.example';
    const challengeId = 'x'.repeat(32);
    let calls = 0;
    let ready = true;
    const app = express();
    app.set('trust proxy', 'loopback');
    app.use(express.json());
    app.use((req, _res, next) => { req.headers.host = 'entry.example'; next(); });
    registerLinkedSignup(app, { origin, registrationOrigin, ready: () => ready, enrolled: id => ids.has(id) }, service,
        async (url, init) => {
            calls++;
            assert.equal(init.redirect, 'error');
            assert.equal(init.credentials, 'omit');
            assert.deepEqual(init.headers, { Origin: registrationOrigin, 'Content-Type': 'application/json' });
            const body = JSON.parse(String(init.body));
            assert.equal(body.extra, undefined);
            if (url === registrationOrigin + '/api/account-email/code') {
                assert.deepEqual(body, { email: 'new@example.com', purpose: 'register', age14: true });
                return Response.json({ success: true, challengeId, extra: 'omitted', resendAfterSeconds: 10, expiresInSeconds: 60 });
            }
            assert.equal(url, registrationOrigin + '/api/account-auth/register');
            await apply(snapshot());
            return Response.json({ success: true, sessionBootstrapTicket: 'never-forward' },
                { status: 201, headers: { 'set-cookie': 'ignored=secret' } });
        });
    const server = app.listen(0, '127.0.0.1');
    t.after(() => new Promise<void>(resolve => server.close(() => resolve())));
    await once(server, 'listening');
    const url = 'http://127.0.0.1:' + (server.address() as AddressInfo).port;
    const send = (route: string, data: object, site = origin) => fetch(url + route, {
        method: 'POST', headers: { 'x-forwarded-proto': 'https', 'content-type': 'application/json',
            origin: site, cookie: 'old=untrusted', authorization: 'untrusted' }, body: JSON.stringify(data),
    });
    const route = '/api/account-email/code';
    const body = { age14: true, purpose: 'register', email: 'new@example.com', extra: 'omitted' };
    assert.equal((await send(route, body, 'https://wrong.example')).status, 403);
    assert.equal((await send(route, { ...body, purpose: 'reset' })).status, 403);
    assert.equal((await send(route, { ...body, age14: false })).status, 400);
    ready = false;
    assert.equal((await send(route, body)).status, 503);
    assert.equal(calls, 0);
    ready = true;
    const code = await (await send(route, body)).json();
    assert.equal(code.challengeId, challengeId);
    assert.equal(code.extra, undefined);
    const result = await send('/api/account-auth/register', { ...body, password: 'test-password',
        confirmPassword: 'test-password', challengeId, code: '654321' });
    assert.equal(result.headers.get('set-cookie'), null);
    assert.equal(result.status, 201);
    assert.deepEqual(await result.json(), { success: true, ready: true });
    assert.equal(calls, 2);
    assert.ok((await service.authenticateLoginAccount({ email: body.email, password: 'test-password' })).ok);
});

test('projection reconciles local proofs, upgrade and conflicts; suppresses replays and respects erasure after restart', async t => {
    const { store, service, primary, sessions, id, ids, hooks, revoked, erased, apply, snapshot } = await fixture(t);
    assert.equal((await apply(snapshot())).added, 1);
    assert.ok(ids.has(id));
    assert.equal((await apply(snapshot())).changed, false);
    const first = '76561198000007101';
    const second = '76561198000007102';
    const third = '76561198000007103';
    await service.claimDesktopSteam(id, service.getLoginAccount(id).updatedAt, first);
    await service.linkVerifiedSteamIdentity(id, second);
    await primary.linkVerifiedSteamIdentity(id, first);
    const sync = await apply(snapshot());
    assert.equal(sync.conflicts, 0);
    assert.deepEqual(service.getIdentity(id).desktopSteamIds, []);
    assert.deepEqual(verifiedSteamIds(service.getIdentity(id)), [first, second]);
    const other = await service.registerVerifiedEmailAccount({ email: 'other@example.com', password: 'second-password', age14: true });
    await service.claimDesktopSteam(other.identity.identityId, other.account.updatedAt, third);
    await primary.linkVerifiedSteamIdentity(id, third);
    assert.equal((await apply(snapshot())).conflicts, 1);
    assert.deepEqual(verifiedSteamIds(service.getIdentity(id)), [first, second]);
    assert.deepEqual(service.getIdentity(other.identity.identityId).desktopSteamIds, [third]);
    const session = await sessions.create(id, service.getLoginAccount(id).updatedAt);
    await service.issueDeviceToken(id, 'test-device');
    await apply({ version: 1, records: [], removed: [] });
    assert.equal(service.getLoginAccount(id).enabled, false);
    assert.deepEqual(revoked, [id]);
    assert.ok(!await sessions.use(session.rawToken));
    assert.equal(Object.values(store.snapshot().deviceTokens)[0].status, 'revoked');
    await apply(snapshot());
    const restarted = new IdentityStore(store.filePath);
    await restarted.load();
    const enrolled = new Set<string>();
    const replay = identityReceiver(restarted, sessions, enrolled, hooks);
    assert.ok(enrolled.has(id));
    await replay({ version: 1, records: [], removed: [createHash('sha256').update(id).digest('hex')] });
    assert.deepEqual(erased, [id]);
    await replay(snapshot());
    assert.ok(!restarted.record('accounts', id));
    assert.ok(restarted.record('accounts', other.identity.identityId));
});

test('invalid or overlapping declarations cannot partially change linked data', async t => {
    const { store, apply, snapshot } = await fixture(t);
    const bad = snapshot();
    bad.records[0][1].desktopSteamIds = ['76561198000007110'];
    await assert.rejects(apply(bad), /invalid linked account/);
    assert.deepEqual(store.snapshot().accounts, {});
    await apply(snapshot());
    const original = store.snapshot();
    await assert.rejects(store.mutate(data => {
        const profile = Object.values(data.identities)[0];
        profile.steamId = '76561198000007110';
        profile.desktopSteamIds = [profile.steamId];
    }), /steam_identity_in_use/);
    assert.deepEqual(store.snapshot(), original);
});
