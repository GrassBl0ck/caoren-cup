import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import fs from 'node:fs';
import path from 'node:path';
import { identityReceiver, type LinkHooks } from './identity-link';
import type { IdentityStore } from './identity-store';
import type { PlayerCenterSessionStore } from './player-center-session-store';
import { writePrivateFile } from './private-store-files';

interface SiteConfig {
    origin: string;
    registrationOrigin: string;
    directory: string;
    sshTarget: string;
    enrolledFile: string;
    pinnedHostsFile: string;
}
function readIds(file: string) {
    if (!path.isAbsolute(file)) throw new Error('absolute identity list path required');
    const ids = JSON.parse(fs.readFileSync(file, 'utf8'));
    if (!Array.isArray(ids) || ids.some(id => typeof id !== 'string' || !/^[a-zA-Z0-9_-]{16,128}$/.test(id)))
        throw new Error('invalid identity list');
    return new Set<string>(ids);
}

// Optional migration-only adapter. Normal standalone installs have no remote login dependency.
export function linkedSite(configPath: string | undefined) {
    if (!configPath) return;
    const config: SiteConfig = JSON.parse(fs.readFileSync(configPath, 'utf8'));
    const { directory, sshTarget, origin, registrationOrigin } = config;
    if (!path.isAbsolute(directory) || !/^[a-z_][a-z0-9_-]*@[a-zA-Z0-9][a-zA-Z0-9.-]*$/.test(sshTarget))
        throw new Error('invalid identity link configuration');
    const ids = readIds(config.enrolledFile);
    const hosts = readIds(config.pinnedHostsFile);
    let lastSuccess = 0;
    let started = false;
    return {
        origin, registrationOrigin,
        enrolled: (id: string) => ids.has(id),
        host: (id: string) => hosts.has(id),
        ready: () => lastSuccess > 0 && Date.now() - lastSuccess < 65_000,
        start(store: IdentityStore, sessions: PlayerCenterSessionStore, hooks: LinkHooks) {
            if (started) throw new Error('identity link already running');
            started = true;
            const apply = identityReceiver(store, sessions, ids, hooks);
            const status = path.join(directory, 'status.json');
            let latest: Awaited<ReturnType<typeof apply>>;
            let lastReport = 0;
            const report = (online: boolean) => {
                lastReport = Date.now();
                writePrivateFile(fs, status, JSON.stringify({ ...latest, online, at: lastReport }));
            };
            async function run() {
                const child = spawn('/usr/bin/ssh', [
                    '-T', '-F', '/dev/null', '-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes',
                    '-o', 'StrictHostKeyChecking=yes', '-o', 'UpdateHostKeys=no',
                    '-o', 'UserKnownHostsFile=' + path.join(directory, 'hosts'),
                    '-o', 'ServerAliveInterval=10', '-o', 'ServerAliveCountMax=2', '-o', 'ConnectTimeout=7',
                    '-i', path.join(directory, 'reader'), sshTarget, 'read-v1',
                ], { stdio: ['ignore', 'pipe', 'ignore'] });
                child.on('error', () => child.stdout.destroy());
                const lines = createInterface({ input: child.stdout, crlfDelay: Infinity });
                const timeout = setTimeout(() => child.kill(), 30_000);
                let received = false;
                try {
                    for await (const line of lines) {
                        timeout.refresh();
                        if (line !== 'ping') {
                            latest = await apply(JSON.parse(line));
                            received = true;
                        }
                        if (!received) continue;
                        lastSuccess = Date.now();
                        if (line !== 'ping' || lastSuccess - lastReport >= 25_000) report(true);
                    }
                } catch { /* Do not log identity data. Reconnect for a fresh snapshot. */ }
                finally {
                    lastSuccess = 0;
                    clearTimeout(timeout);
                    lines.close();
                    child.kill();
                    try { report(false); } catch { console.warn('Identity link status unavailable'); }
                    setTimeout(run, 4000).unref();
                }
            }
            void run();
        },
    };
}
export const configuredSite = linkedSite(process.env.CAOREN_IDENTITY_LINK_CONFIG);
