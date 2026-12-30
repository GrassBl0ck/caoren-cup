import { readPlayerCookie } from './identity/session-cookies';
import { signedDesktopRelease } from './signed-desktop-update';
import { webPlayerGate, webPlayersEnabled } from './web-player-access';
import express from 'express';
import path from 'node:path';
import { readFile, stat } from 'node:fs/promises';
import { LobbyIdentityService } from './identity/identity-service';
import { PlayerCenterSessionStore } from './identity/player-center-session-store';

const versionPattern = /^\d{1,5}\.\d{1,5}\.\d{1,5}$/;

function downloadMirror(raw: string | undefined, extension: string): string | undefined {
    if (!raw) return undefined;
    try {
        const url = new URL(raw.trim());
        if (url.protocol === 'https:' && !url.username && !url.password && !url.hash &&
            url.pathname.toLowerCase().endsWith(extension)) return url.href;
    } catch { /* Invalid optional configuration leaves the original download in place. */ }
    return undefined;
}

function withDownloadLink(html: string, route: string, url: string | undefined): string {
    if (!url) return html;
    const value = url.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
    return html.replace(`href="${route}"`, () => `href="${value}"`);
}

function olderThan(current: string, required: string) {
    const installed = current.split('.').map(Number);
    return (required.split('.').map((part, index) => Number(part) - installed[index]).find(value => value !== 0) ?? 0) > 0;
}

export function registerBoardPages(app: express.Express, options: {
    service: LobbyIdentityService;
    sessions: PlayerCenterSessionStore;
    pagesDirectory: string;
    installerPath?: string;
    installerVersion?: string;
    minimumDesktopVersion?: string;
    incrementalUpdatePath?: string;
    signedManifestPath?: string;
    updatePublicKeyPath?: string;
    installerMirrorUrl?: string;
    incrementalMirrorUrl?: string;
}) {
    const publicDirectory = path.resolve(options.pagesDirectory, '..', 'public');
    app.use(webPlayerGate);
    async function sendPlayerPage(res: express.Response, file: string) {
        const location = path.join(options.pagesDirectory, file);
        if (webPlayersEnabled()) return res.sendFile(location, { cacheControl: false });
        try {
            const content = await readFile(location, 'utf8');
            const desktop = content.replace(/<!-- web-players:start -->[\s\S]*?<!-- web-players:end -->/g, '');
            return res.type('html').send(process.env.CAOREN_DESKTOP_PLAY === '1'
                ? desktop.replace(/<!-- legacy-bind:start -->[\s\S]*?<!-- legacy-bind:end -->/g, '') : desktop);
        } catch {
            return res.status(503).type('text').send('暂时无法打开此页面。');
        }
    }
    const installerRoute = '/downloads/caotai-cup-setup.msi';
    const updateRoute = '/downloads/caotai-cup-update.exe';
    const installerMirror = downloadMirror(options.installerMirrorUrl ?? process.env.CAOTAI_INSTALLER_MIRROR_URL, '.msi');
    const installer = options.installerPath || process.env.CAOTAI_INSTALLER_PATH ||
        path.join(publicDirectory, installerRoute.slice(1));
    const configuredVersion = (options.installerVersion ?? process.env.CAOTAI_INSTALLER_VERSION ?? '').trim();
    const installerVersion = versionPattern.test(configuredVersion) ? configuredVersion : null;
    const updatePath = options.incrementalUpdatePath ?? process.env.CAOTAI_DESKTOP_PATCH_PATH;
    const downloadInfo = async (filePath: string | undefined) => {
        const file = filePath ? await stat(filePath).catch(() => null) : null;
        return file?.isFile() && file.size > 0 ? file : null;
    };
    const configuredMinimum = (options.minimumDesktopVersion ?? process.env.CAOTAI_DESKTOP_MIN_VERSION ?? '').trim();
    const minimumVersion = versionPattern.test(configuredMinimum) ? configuredMinimum : null;
    const manifest = options.signedManifestPath ?? process.env.CAOTAI_DESKTOP_MANIFEST_PATH;
    const publicKey = options.updatePublicKeyPath ?? process.env.CAOTAI_DESKTOP_PUBLIC_KEY_PATH;
    const signedPatch = manifest || publicKey ? signedDesktopRelease({ manifest, publicKey, executable: updatePath }) : undefined;
    // Managed clients reject redirects. Serve the same local file whose bytes were verified.
    const updateMirror = signedPatch ? undefined
        : downloadMirror(options.incrementalMirrorUrl ?? process.env.CAOTAI_DESKTOP_PATCH_MIRROR_URL, '.exe');
    const patchInfo = async () => {
        const file = await downloadInfo(updatePath);
        if (file && signedPatch) {
            try { await signedPatch(installerVersion, minimumVersion); }
            catch { return null; }
        }
        return file;
    };
    const unavailable = (res: express.Response) => res.status(503).set('Cache-Control', 'no-store')
        .json({ success: false, error: 'desktop_update_unavailable' });
    const sendUpdatePage = async (res: express.Response, status: number) => {
        const file = path.join(publicDirectory, 'desktop-update.html');
        res.status(status).set('Cache-Control', 'no-store');
        try {
            const [template, patch, setup] = await Promise.all([readFile(file, 'utf8'), patchInfo(), downloadInfo(installer)]);
            const heading = status === 426 ? '草台杯客户端需要更新' : '草台杯客户端更新';
            const canInstall = setup || installerMirror;
            if (!patch && !updateMirror) {
                const fallback = canInstall
                    ? '<p>本站暂未提供增量包。</p><a class="download" href="/downloads/caotai-cup-setup.msi" download>下载 Windows 客户端安装包</a>'
                    : '<p>客户端安装包和增量包暂不可用，请稍后刷新重试。</p><a class="download" href="/desktop-update">重新检查</a>';
                const page = template.replace('{{updateHeading}}', heading)
                    .replace(/<!-- package-actions -->[\s\S]*?<!-- end-package-actions -->/, fallback);
                return res.type('html').send(withDownloadLink(page, installerRoute, installerMirror));
            }
            const notes = installerVersion === '2.8.6'
                ? '<p>官网版 2.7.0、2.8.0 和 2.8.2 可直接更新。新版支持在「账户中心 → 游戏键位」分别设置随机乱斗的三个主动键，提供空闲键推荐和冲突提示。</p>'
                : '';
            const html = template
                .replace('{{updateHeading}}', heading + (installerVersion ? ' · v' + installerVersion : ''))
                .replace('<!-- update-notes -->', notes)
                .replace('<!-- installer-note -->', canInstall
                    ? '<p>首次安装或增量包提示不匹配时，请<a href="/">下载 Windows 安装包</a>。</p>' : '')
                .replace('{{updateSize}}', patch ? ' · ' + Math.ceil(patch.size / 1024) + ' KiB' : '');
            return res.type('html').send(withDownloadLink(html, updateRoute, updateMirror));
        } catch {
            return res.status(503).type('text').send('暂时无法读取客户端更新页面。');
        }
    };
    const showRequiredUpdate = (res: express.Response) => sendUpdatePage(res, 426);
    const isDesktopView = (req: express.Request) => /(?:^|\s)Cao(?:tai|ren)CupDesktopClient\/\d+\.\d+\.\d+(?:\s|$)/.test(req.get('User-Agent') || '');
    const clientVersion = (req: express.Request) => {
        const header = req.get('X-Caoren-Desktop-Version');
        const agent = req.get('User-Agent') || '';
        return header && versionPattern.test(header) ? header
            : /(?:^|\s)(?:Cao(?:tai|ren)CupDesktopClient|cao(?:tai|ren)-cup-desktop-client)\/(\d{1,5}\.\d{1,5}\.\d{1,5})(?:\s|$)/i.exec(agent)?.[1];
    };
    if (minimumVersion) app.use((req, res, next) => {
        const version = clientVersion(req);
        const stale = !!version && olderThan(version, minimumVersion);
        const desktopRoom = /^\/api\/player-center\/desktop-room(?:\/|$)/i.test(req.path);
        if (desktopRoom && (!version || stale)) {
            // The shipped 2.7 client uses 401 on /visit to reopen its login window.
            const legacyVisit = stale && req.method === 'POST' && /^\/api\/player-center\/desktop-room\/visit\/?$/i.test(req.path);
            return res.status(legacyVisit ? 401 : 426).set('Cache-Control', 'no-store')
                .json({ success: false, error: 'desktop_update_required', minimumVersion });
        }
        if (!stale) return next();
        if (req.path === '/api/lobby-announcement') {
            const host = req.hostname.toLowerCase();
            const link = host === 'caorencup.icu' ? 'https://www.caorencup.icu/desktop-update'
                : host === 'www.caorencup.icu' ? 'https://caorencup.icu/desktop-update' : '/desktop-update';
            return res.set('Cache-Control', 'no-store').json({ success: true, announcement: {
                enabled: true, title: '草台杯客户端需要更新',
                html: '<p>旧版客户端已停止进入大厅，请先运行小更新包，再重新打开客户端。</p><p><a href="' + link + '">下载增量更新</a></p>',
            } });
        }
        if (req.path === '/' || req.path.toLowerCase() === '/index.html') return showRequiredUpdate(res);
        if (/^\/(?:api\/player-center(?:\/|$)|login(?:\/|$)|profile(?:[/.]|$)|cs(?:[/.]|$)|admin(?:[/.]|$)|room(?:[/.]|$)|phase(?:[/.]|$)|skins(?:[/.]|$))/i.test(req.path)) {
            res.set('Cache-Control', 'no-store');
            if (req.path.toLowerCase().startsWith('/api/')) return res.status(426).json({ success: false, error: 'desktop_update_required', minimumVersion });
            return showRequiredUpdate(res);
        }
        next();
    });
    app.get('/api/public/desktop-installer', async (_req, res) => {
        const downloadAvailable = !!installerMirror || !!await downloadInfo(installer);
        res.setHeader('Cache-Control', 'no-store');
        if (signedPatch) {
            try {
                const patch = await signedPatch(installerVersion, minimumVersion);
                return res.json({ version: installerVersion, minimumVersion, downloadAvailable,
                    incrementalAvailable: true, patch });
            } catch { return unavailable(res); }
        }
        const update = await downloadInfo(updatePath);
        res.json({ version: downloadAvailable ? installerVersion : null, downloadAvailable,
            ...(minimumVersion && { minimumVersion }),
            ...((updatePath || updateMirror) && { incrementalAvailable: !!update || !!updateMirror }) });
    });
    app.get([installerRoute, '/downloads/caoren-cup-setup.msi'], async (_req, res) => {
        if (installerMirror) return res.set('Cache-Control', 'no-store').redirect(302, installerMirror);
        if (!await downloadInfo(installer)) return res.set('Cache-Control', 'no-store').sendStatus(404);
        res.set('Cache-Control', 'no-cache');
        res.download(installer, '草台杯客户端-安装程序.msi');
    });

    app.get('/desktop-update', (_req, res) => sendUpdatePage(res, 200));
    app.get([updateRoute, '/downloads/caoren-cup-update.exe'], async (_req, res) => {
        if (signedPatch) {
            try { await signedPatch(installerVersion, minimumVersion); }
            catch { return unavailable(res); }
        }
        if (updateMirror) return res.set('Cache-Control', 'no-store').redirect(302, updateMirror);
        if (!updatePath || !await downloadInfo(updatePath)) return res.set('Cache-Control', 'no-store').sendStatus(404);
        res.set('Cache-Control', 'no-cache').download(updatePath, '草台杯客户端-增量更新.exe');
    });
    // The shipped client uses the same page URLs. This marker selects the UI only.
    const home = ['/', '/index.html'];
    const features = ['cs', 'profile', 'admin', 'rules', 'mc'].flatMap(name => ['/' + name, '/' + name + '.html']);
    app.get([...home, ...features], async (req, res, next) => {
        res.vary('User-Agent');
        res.set('Cache-Control', 'private, no-store');
        const desktop = isDesktopView(req);
        const page = req.path.toLowerCase().replace(/\/+$/, '') || '/';
        if (home.includes(page)) {
            if (desktop) return sendPlayerPage(res, 'login.html');
            try {
                const [template, file, patch] = await Promise.all([
                    readFile(webPlayersEnabled() ? path.join(publicDirectory, 'index.html')
                        : path.join(options.pagesDirectory, 'download-only.html'), 'utf8'),
                    downloadInfo(installer),
                    patchInfo(),
                ]);
                const html = template.replace('<!-- incremental-update-link -->', patch || updateMirror
                    ? '<p class="details"><a class="web-entry" href="/desktop-update">已安装客户端？下载增量更新</a></p>'
                    : '');
                if (!file && !installerMirror) {
                    const fallback = html.replace('{{installerVersion}}', '').replace(' · {{installerSize}}', '')
                        .replace('href="/downloads/caotai-cup-setup.msi" download', 'aria-disabled="true"')
                        .replace('下载 Windows 客户端（推荐）', '客户端安装包暂不可用');
                    return res.type('html').send(fallback);
                }
                return res.type('html').send(withDownloadLink(html, installerRoute, installerMirror)
                    .replace('{{installerVersion}}', installerVersion ? ' v' + installerVersion : '')
                    .replace(' · {{installerSize}}', file ? ' · ' + (file.size / 1048576).toFixed(1) + ' MiB' : ''));
            } catch {
                return res.status(503).type('text').send('草台杯安装包暂时无法下载，请稍后重试。');
            }
        }
        if (/^\/(?:mc|admin)(?:\.html)?$/.test(page)) return res.redirect(303, '/');
        if (!desktop && /^\/cs(?:\.html)?$/.test(page)) return res.redirect(303, '/room');
        if (page === '/rules' || page === '/rules.html') {
            return res.sendFile(path.join(publicDirectory, 'rules.html'), { cacheControl: false });
        }
        next();
    });
    async function authenticated(req: express.Request) {
        const token = readPlayerCookie(req.header('cookie'));
        const session = await options.sessions.use(token);
        const account = session ? options.service.getLoginAccount(session.identityId) : undefined;
        const identity = session ? options.service.getIdentity(session.identityId) : undefined;
        if (!session || !account?.enabled || !identity || account.updatedAt !== session.accountUpdatedAt ||
            (account.passwordState === 'active' && !account.password)) {
            if (token) await options.sessions.revokeCurrent(token);
            return false;
        }
        return true;
    }
    app.get('/login', (_req, res) => {
        res.setHeader('Cache-Control', 'private, no-store');
        return sendPlayerPage(res, 'login.html');
    });
    for (const board of ['cs', 'profile', 'room', 'phase', 'skins'] as const) {
        app.get([`/${board}`, `/${board}/`, `/${board}.html`], async (req, res) => {
            res.setHeader('Cache-Control', 'no-store');
            try {
                if (!await authenticated(req)) {
                    const desktop = isDesktopView(req);
                    const entry = desktop ? '/' : '/login';
                    const view = desktop && board === 'cs' ? req.query.desktopView : undefined;
                    const next = view === 'skins' || view === 'updates' ? 'cs-' + view : board;
                    return res.redirect(303, entry + '?next=' + next);
                }
                if (board === 'profile') return sendPlayerPage(res, 'profile.html');
                return res.sendFile(path.resolve(options.pagesDirectory, (board === 'phase' || board === 'skins' ? 'cs' : board) + '.html'));
            } catch {
                return res.status(503).type('text').send('[草台杯]暂时无法读取登录状态，请稍后重试。');
            }
        });
    }
    app.get('/api/mc/info', async (req, res) => {
        res.setHeader('Cache-Control', 'no-store');
        try {
            if (!await authenticated(req)) return res.status(401).json({ success: false, error: 'player_center_session_invalid' });
            const serverAddress = process.env.MC_SERVER_ADDRESS?.trim();
            if (!serverAddress) return res.status(503).json({ success: false, error: 'mc_address_unconfigured' });
            const version = process.env.MC_SERVER_VERSION || '26.4.1';
            if (!/^[A-Za-z0-9.:[\]_-]{1,254}$/.test(serverAddress) || !/^\d+(?:\.\d+){1,3}$/.test(version)) {
                return res.status(503).json({ success: false, error: 'mc_info_unavailable' });
            }
            return res.json({ success: true, serverAddress, version, edition: 'java', premiumOnly: true, liveStatus: 'unknown' });
        } catch { return res.status(503).json({ success: false, error: 'mc_info_unavailable' }); }
    });
}
