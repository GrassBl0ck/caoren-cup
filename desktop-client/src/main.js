const { app, BrowserWindow, clipboard, dialog, shell, ipcMain, safeStorage, protocol, session, screen } = require('electron');
const { installLocalImages } = require('./local-images');
protocol.registerSchemesAsPrivileged([{ scheme: 'caoren-image', privileges: { standard: true, secure: true } }]);
const fs = require('node:fs');
const path = require('node:path');
const { fileURLToPath, pathToFileURL } = require('node:url');
const { createPopupManager, showNotice, noticePage } = require('./popup-windows');
const { resolveServer, installSiteHeaders } = require('./client-config');
const { fetchUpdate, launchUpdater } = require('./auto-update');
const { createHash } = require('node:crypto');
const { DeviceCredentialStore } = require('./device-credentials');
const { registerLoginPreferences } = require('./login-preferences');
const { DesktopAuthClient } = require('./desktop-auth-client');
const { GameKeybinds } = require('./game-keybinds');
const { connectGameServer, connectCasualGame, copyCasualCommand, casualTarget, parseDestination, steamAddress } = require('./game-connect');
const { inspectWindowsSteam, launchWorldwide, waitForCs2Window } = require('./windows-steam');
const { steamProfile } = require('./steam-avatar');
const { WorkshopMaps } = require('./workshop-maps');
const { DemoDownloads } = require('./demo-downloads');
const { MatchAttention } = require('./match-attention');

const DESKTOP_CLIENT_USER_AGENT_TOKEN = 'CaotaiCupDesktopClient/' + app.getVersion();
const clientDir = app.isPackaged
  ? process.env.PORTABLE_EXECUTABLE_DIR || path.dirname(app.getPath('exe'))
  : path.resolve(__dirname, '..');
const server = resolveServer(clientDir, process.env.CAOREN_COMMAND_CENTER_URL, require('../package.json').managedDistribution);
const commandCenterUrl = server.origin;
if (server.managed) {
  // Keep existing credentials, key preferences and cookies in the distribution's isolated profile.
  const profile = path.join(process.env.LOCALAPPDATA || app.getPath('appData'), ...server.profile);
  fs.mkdirSync(profile, { recursive: true });
  app.setPath('userData', profile);
  app.setPath('sessionData', profile);
}
const roomPage = path.join(__dirname, 'room.html');
const roomPageUrl = pathToFileURL(roomPage).href;
const roomEndpoints = new Map([
  ['account', ['/api/player-center/desktop-room/account', 'GET']],
  ['membership', ['/api/player-center/me', 'GET']],
  ['visit', ['/api/player-center/desktop-room/visit', 'POST']],
  ['room', ['/api/player-center/desktop-room', 'GET']],
  ['join', ['/api/player-center/desktop-room/join', 'POST']],
  ['leave', ['/api/player-center/desktop-room/leave', 'POST']],
  ['steamAvatar', ['/api/player-center/desktop-room/steam-avatar', 'POST']],
  ['skillKeys', ['/api/player-center/desktop-room/skill-keys', 'POST']],
  ['profile', ['/api/player-center/desktop-room/profile', 'POST']],
  ['action', ['/api/player-center/desktop-room/action', 'POST']],
  ['bindings', ['/api/player-center/steam-binding', 'GET']],
  ['bindStart', ['/api/player-center/steam-binding/start', 'POST']],
  ['bindComplete', ['/api/player-center/steam-binding/complete', 'POST']],
  ['server', ['/api/public/server-status', 'GET']],
  ['setQuickPlay', ['/api/player-center/desktop-room/quick-play', 'POST']],
  ['announcement', ['/api/lobby-announcement', 'GET']],
  ['history', ['/api/player-center/match/archive', 'GET']],
  ['records', ['/api/player-center/match/records', 'POST']],
  ['installer', ['/api/public/desktop-installer', 'GET']],
]);
const archiveIdPattern = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const demoNamePattern = /^[\p{L}\p{N}_-]{1,176}\.dem$/u;

const popups = commandCenterUrl && createPopupManager(new URL(commandCenterUrl).origin, DESKTOP_CLIENT_USER_AGENT_TOKEN);
let mainWindow = null;
let deviceCredentialStore = null;
let desktopAuthClient = null;

function isSameCommandCenterUrl(targetUrl) {
  if (!commandCenterUrl) return false;

  try {
    const target = new URL(targetUrl);
    const allowed = new URL(commandCenterUrl);
    return target.protocol === allowed.protocol && target.host === allowed.host;
  } catch (_err) {
    return false;
  }
}

function isExternalProtocol(targetUrl) {
  return /^(steam|steamlink):\/\//i.test(targetUrl);
}

function isTrustedIpcEvent(event) {
  if (!commandCenterUrl || !event.senderFrame || event.senderFrame !== event.sender.mainFrame) return false;
  if (isLocalRoomEvent(event)) return true;
  try {
    return new URL(event.senderFrame.url).origin === new URL(commandCenterUrl).origin;
  } catch (_error) {
    return false;
  }
}

function isLocalRoomEvent(event) {
  if (!mainWindow || mainWindow.isDestroyed() || event.sender.isDestroyed()) return false;
  const frame = event.senderFrame;
  if (event.sender !== mainWindow.webContents || !frame || frame.parent !== null) return false;
  try {
    const url = new URL(frame.url);
    // Chromium and Node can spell the same short Windows path with "~" or "%7E".
    return url.protocol === 'file:' && !url.host && !url.search && !url.hash &&
      fileURLToPath(url) === roomPage;
  } catch {
    return false;
  }
}

function requireTrustedIpc(event) {
  if (!isTrustedIpcEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
}

// Reload replaces the document without destroying its WebContents. In-page
// navigation, on the other hand, keeps the same renderer and its requests.
function onDocumentEnd(sender, stop) {
  const events = ['did-navigate', 'render-process-gone', 'destroyed'];
  function dispose() {
    for (const name of events) sender.removeListener(name, finish);
  }
  function finish() {
    dispose();
    stop();
  }
  for (const name of events) sender.once(name, finish);
  return dispose;
}

function registerDesktopIpc() {
  const demoDownloads = new DemoDownloads({
    reveal: saved => shell.showItemInFolder(saved),
    library: path.join(app.getPath('userData'), 'recording-library.json'),
    isFile: saved => fs.statSync(saved, { throwIfNoEntry: false })?.isFile() === true,
  });
  const attention = new MatchAttention(
    () => !!BrowserWindow.getFocusedWindow(),
    () => {
      if (mainWindow && !mainWindow.isDestroyed()) mainWindow.flashFrame(true);
    },
  );
  app.on('browser-window-focus', () => {
    if (mainWindow && !mainWindow.isDestroyed()) mainWindow.flashFrame(false);
  });
  ipcMain.on('caoren:room:attention', (event, matchId, action) => {
    if (!isLocalRoomEvent(event) || typeof matchId !== 'string' || !archiveIdPattern.test(matchId)) return;
    if (typeof action === 'string' && /^(?:roll|draft:\d{1,4}|map:[AB]:\d{1,4}|side:[AB]|ability-ban|ability-draft:\d{1,4}|join-server)$/.test(action)) {
      attention.consider(matchId, action);
    }
  });
  ipcMain.handle('caoren:room:app-version', event => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    return app.getVersion();
  });
  ipcMain.handle('caoren:room:open-installer', async event => {
    if (!isLocalRoomEvent(event) || !commandCenterUrl) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    await shell.openExternal(new URL(server.managed ? '/official/caotai-cup-setup.msi' : '/downloads/caotai-cup-setup.msi', commandCenterUrl).href);
  });
  const workshop = new WorkshopMaps({ managed: server.managed });
  ipcMain.handle('caoren:workshop-maps', (event, operation, id) => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    if (operation === 'list') return workshop.list();
    if (operation === 'download') return workshop.download(id);
    throw new Error('无效的地图操作');
  });
  const keybinds = new GameKeybinds(app.getPath('userData'));
  ipcMain.handle('caoren:keybinds', async (event, operation, request) => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    const steam = await inspectWindowsSteam();
    if (!steam.ok) return { error: '请打开 Steam，登录要设置按键的账号。' };
    try {
      if (operation === 'list') return await keybinds.list(steam);
      if (operation === 'review' || operation === 'save') return await keybinds.change(steam, request, operation === 'save');
      return { error: '无效的键位操作。' };
    } catch (e) {
      return { error: /[\u3400-\u9fff]/.test(e.message) && !e.code ? e.message : '无法读写键位设置，请重新打开游戏键位后重试。' };
    }
  });
  ipcMain.on('caoren:room:player-action', (event, action) => {
    if (!isLocalRoomEvent(event)) return;
    roleWindows.get('player')?.webContents.send('caoren:popup:player-action', action);
  });
  const gameConnections = new Map();
  async function readCasualStatus(sender, signal) {
    const url = new URL(roomEndpoints.get('server')[0], commandCenterUrl);
    const timeout = AbortSignal.timeout(8000);
    const response = await sender.session.fetch(url.href, {
      credentials: 'omit', cache: 'no-store', redirect: 'error',
      headers: { 'X-Caoren-Desktop-Version': app.getVersion() },
      signal: signal ? AbortSignal.any([signal, timeout]) : timeout,
    });
    const status = response.ok ? await response.json() : null;
    // Older, independently hosted sites may only return the original join flags.
    if (server.managed && (typeof status?.quickPlayOpen !== 'boolean' || !Number.isSafeInteger(status.quickPlayRevision))) return null;
    return status;
  }
  // Poll in the main process so minimized clients don't depend on Chromium's
  // background timer budget. No account cookie is needed for this read.
  const watching = new WeakMap();
  ipcMain.on('caoren:game:watch-quick-play', event => {
    if (!isLocalRoomEvent(event)) return;
    const sender = event.sender;
    if (watching.has(sender)) return void watching.get(sender)();
    let pending = false;
    async function poll() {
      if (pending || sender.isDestroyed() || watching.get(sender) !== poll) return;
      pending = true;
      let status;
      try { status = await readCasualStatus(sender, AbortSignal.timeout(1900)); }
      catch { status = null; }
      finally { pending = false; }
      if (sender.isDestroyed() || watching.get(sender) !== poll) return;
      sender.send('caoren:game:quick-play-state', status?.success === true ? {
        open: status.quickPlayOpen ?? (status.joinAllowed === true),
        revision: status.quickPlayRevision,
        online: status.online === true,
        available: status.quickPlayOpen !== false && status.online === true &&
          status.joinAllowed === true && status.casualJoinAllowed !== false,
      } : null);
    }
    watching.set(sender, poll);
    const interval = setInterval(poll, 2000);
    onDocumentEnd(sender, () => {
      clearInterval(interval);
      watching.delete(sender);
    });
    void poll();
  });
  ipcMain.handle('caoren:game:copy-casual', async event => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    return copyCasualCommand(clipboard, () => readCasualStatus(event.sender));
  });
  async function preparePlay(sender, identityId, steamId, signal) {
    if (!/^7656119[0-9]{10}$/.test(steamId)) return;
    const deadline = AbortSignal.any([signal, AbortSignal.timeout(1800)]);
    const account = await roomRequest(sender.session, roomEndpoints.get('account'), undefined, deadline);
    const current = account.body;
    if (!current.success || current.identityId !== identityId ||
        !(current.boundSteamIds?.includes(steamId) || current.pendingProfileSteamId === steamId)) return;
    // Only the server may match a real arrival. No client request confirms ownership.
    await roomRequest(sender.session, ['/api/player-center/steam-binding/prepare-play', 'POST'],
      { steamId, identityId }, deadline);
  }
  ipcMain.handle('caoren:game:casual-target', async event => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    return casualTarget(() => readCasualStatus(event.sender));
  });
  ipcMain.on('caoren:game:cancel-connect', event => {
    if (isLocalRoomEvent(event)) gameConnections.get(event.sender)?.abort();
  });
  ipcMain.handle('caoren:game:connect', async (event, payload) => {
    requireTrustedIpc(event);
    const casual = payload?.casual === true;
    if (casual && !isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    const sender = event.sender;
    if (gameConnections.has(sender)) {
      return { ok: false, reason: 'game_connect_in_progress', message: '进服准备正在进行，请稍等。' };
    }
    const controller = new AbortController();
    const dispose = onDocumentEnd(sender, () => controller.abort());
    gameConnections.set(sender, controller);
    try {
      const steam = {
        inspect: inspectWindowsSteam, prepareKeys: state => keybinds.prepare(state), launchWorldwide, waitForGame: waitForCs2Window,
        prepareWorkshop: (state, address, signal) => workshop.prepareOfficialResources(address, state, signal),
      };
      if (isLocalRoomEvent(event) && typeof payload?.identityId === 'string' && payload.identityId) {
        steam.preparePlay = steamId => preparePlay(sender, payload.identityId, steamId, controller.signal);
      }
      if (casual) {
        const readStatus = () => readCasualStatus(sender, controller.signal);
        return await connectCasualGame(shell, readStatus, steam, controller.signal);
      }
      return await connectGameServer(shell, payload?.connectUrl, steam,
        isLocalRoomEvent(event) ? payload?.expectedSteamId : undefined, controller.signal);
    } finally {
      dispose();
      gameConnections.delete(sender);
    }
  });
  ipcMain.handle('caoren:steam:status', async (event, avatarSteamIds) => {
    requireTrustedIpc(event);
    const state = await inspectWindowsSteam();
    if (!state.ok) return state;
    const profile = isLocalRoomEvent(event) && Array.isArray(avatarSteamIds) && avatarSteamIds.includes(state.steamId) ? await steamProfile(state.steamExe, state.steamId) : {};
    const skillKeys = isLocalRoomEvent(event) ? await keybinds.activeSkillKeys(state) : undefined;
    return { ok: true, steamId: state.steamId, personaName: state.personaName || profile.personaName,
      avatarSrc: profile.avatarSrc, cs2Running: state.running, skillKeys };
  });
  ipcMain.handle('caoren:room:request', async (event, name, payload) => {
    if (!isLocalRoomEvent(event) || !commandCenterUrl) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    const route = name === 'archive' && typeof payload?.matchId === 'string' && archiveIdPattern.test(payload.matchId)
      ? ['/api/player-center/match/archive/' + payload.matchId, 'GET'] : roomEndpoints.get(name);
    if (!route) throw new Error('ROOM_OPERATION_NOT_ALLOWED');
    const result = await roomRequest(event.sender.session, route, payload);
    if (name === 'records' && result.body?.success) {
      const {items,match,me,video} = result.body;
      for (const item of items || [{id:match?.id,me,video}]) {
        if (item.me && item.video && archiveIdPattern.test(item.id))
          item.video.local = demoDownloads.localFiles(commandCenterUrl,item.id);
      }
    }
    if (name === 'setQuickPlay') void watching.get(event.sender)?.();
    return result;
  });
  async function roomRequest(session, route, payload, signal = AbortSignal.timeout(8000)) {
    const [endpoint, method] = route;
    const url = new URL(endpoint, commandCenterUrl);
    const options = {
      method, credentials: 'include', redirect: 'error', cache: 'no-store', signal,
      headers: { 'X-Caoren-Desktop-Version': app.getVersion(), ...(method === 'POST' && { 'content-type': 'application/json' }) },
      ...(method === 'POST' && { body: JSON.stringify(payload ?? {}) }),
    };
    const response = await session.fetch(url.href, options);
    if (!response.headers.get('content-type')?.includes('application/json')) {
      return { status: response.status, body: { success: false, error: 'server_response_unavailable' } };
    }
    return { status: response.status, body: await response.json(), origin: url.origin };
  }
  ipcMain.handle('caoren:room:steam-authorization', async (event, target) => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    const url = new URL(target);
    if (url.origin !== 'https://steamcommunity.com' || url.pathname !== '/openid/login' || url.username || url.password) {
      throw new Error('STEAM_AUTH_URL_INVALID');
    }
    await shell.openExternal(url.href);
  });
  ipcMain.handle('caoren:room:open-page', (event, page, section) => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    if (page === 'login') openCommandCenterSubwindow('/');
    else if (page === 'account') openCommandCenterSubwindow('/profile');
    else if (page === 'rules') return openCommandCenterSubwindow(require('./room-tutorial').guidePath(section));
    else if (page === 'skins') openCommandCenterSubwindow('/cs?desktopView=skins');
    else if (page === 'phase') openRoleWindow('player');
    else if (page === 'close-player' || page === 'close-host') {
      roleWindows.get(page === 'close-player' ? 'player' : 'host')?.close();
    }
    else if (page === 'close-roles') {
      for (const win of roleWindows.values()) win.close();
    }
    else if (page === 'updates') openCommandCenterSubwindow('/cs?desktopView=updates');
    else if (['host', 'host-only', 'host-with-room'].includes(page)) {
      openRoleWindow('host', section, page);
    }
  });
  ipcMain.handle('caoren:room:copy-connect', async (event, url) => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    const target = parseDestination(url);
    if (!target) return false;
    const address = await steamAddress(target);
    clipboard.writeText('connect ' + (address || target.address));
    return true;
  });
  ipcMain.handle('caoren:room:download-demo', (event, matchId, file) => {
    if (!isLocalRoomEvent(event) || !commandCenterUrl) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    if (typeof matchId !== 'string' || !archiveIdPattern.test(matchId) ||
        typeof file !== 'string' || !demoNamePattern.test(file) || !file.includes('_' + matchId + '_')) return { status: 'failed' };
    const endpoint = '/api/player-center/match/archive/' + matchId + '/demo/' + encodeURIComponent(file);
    return demoDownloads.download(event.sender, new URL(endpoint, commandCenterUrl).href, file);
  });
  ipcMain.handle('caoren:room:reveal-demo', (event, id) => {
    if (!isLocalRoomEvent(event)) throw new Error('IPC_SOURCE_NOT_ALLOWED');
    return typeof id === 'string' && demoDownloads.showInFolder(id);
  });
  ipcMain.handle('caoren:player-center:auto-login', async (event) => {
    requireTrustedIpc(event);
    return { ok: false, reason: 'manual_login' };
  });
  ipcMain.handle('caoren:player-center:account-login', async (event, payload) => {
    requireTrustedIpc(event);
    return desktopAuthClient.loginAccount(payload?.email, payload?.password, false);
  });
  ipcMain.handle('caoren:player-center:clear-rejected-device', (event) => {
    requireTrustedIpc(event);
    return desktopAuthClient.clearRejectedDeviceCredential();
  });
  ipcMain.handle('caoren:auth:logout', async (event) => {
    requireTrustedIpc(event);
    for (const win of roleWindows.values()) win.close();
    return desktopAuthClient.logoutDevice();
  });
}

function createMissingConfigWindow() {
  mainWindow = new BrowserWindow({
    width: 760,
    height: 420,
    minWidth: 640,
    minHeight: 360,
    title: '草台杯桌面客户端',
    icon: path.join(__dirname, 'brand-icon.png'),
    autoHideMenuBar: true,
    webPreferences: {
      nodeIntegration: false,
      contextIsolation: true,
      sandbox: true,
      preload: path.join(__dirname, 'preload.js')
    }
  });

  mainWindow.loadURL(noticePage('未配置服务器', `客户端版本：${app.getVersion()}\n\n请在程序旁新建 server.json，将 {"website":"https://cup.example.org"} 中的网址换成服主提供的地址，保存后重新启动。也可设置环境变量 CAOREN_COMMAND_CENTER_URL。`));

}

function roomMinimumSize(area) {
  return { minWidth: Math.min(960, area.width), minHeight: Math.min(640, area.height) };
}

function createCommandCenterWindow() {
  const area = screen.getPrimaryDisplay().workArea;
  mainWindow = new BrowserWindow({
    width: Math.min(1280, area.width),
    height: Math.min(860, area.height),
    ...roomMinimumSize(area),
    title: '草台杯桌面客户端',
    icon: path.join(__dirname, 'brand-icon.png'),
    autoHideMenuBar: true,
    backgroundColor: '#151c25',
    webPreferences: {
      // The room heartbeat must keep running while players have the game in front.
      backgroundThrottling: false,
      nodeIntegration: false,
      contextIsolation: true,
      sandbox: true,
      preload: path.join(__dirname, 'preload.js')
    }
  });

  mainWindow.webContents.setUserAgent(`${mainWindow.webContents.getUserAgent()} ${DESKTOP_CLIENT_USER_AGENT_TOKEN}`);

  function openRoomLink(url) {
    if (url === 'https://caorencup.icu/source#cs') {
      void shell.openExternal(url).catch(() => showNotice(mainWindow, '无法打开源码页', '请访问 https://caorencup.icu/source'));
      return;
    }
    if (isSameCommandCenterUrl(url)) {
      const target = new URL(url);
      if (popups.returnsToRoom(target)) { mainWindow.focus(); return; }
      if (popups.supports(target) && target.pathname !== '/') openCommandCenterSubwindow(target.href);
    } else if (/^https?:\/\//i.test(url) || isExternalProtocol(url)) {
      void shell.openExternal(url).catch(() => showNotice(mainWindow, '无法打开链接', '请检查对应应用是否已安装。'));
    }
  }
  mainWindow.webContents.setWindowOpenHandler(({ url }) => {
    openRoomLink(url);
    return { action: 'deny' };
  });
  mainWindow.webContents.on('will-navigate', (event, url) => {
    event.preventDefault();
    openRoomLink(url);
  });

  mainWindow.webContents.on('did-fail-load', (_event, errorCode, errorDescription, validatedUrl) => {
    if (errorCode === -3 || !validatedUrl || validatedUrl.startsWith('data:') || isExternalProtocol(validatedUrl)) return;
    showNotice(mainWindow,
      '草台杯指挥台连接失败',
      `无法打开草台杯指挥台。\n\n地址：${validatedUrl}\n错误：${errorDescription} (${errorCode})`
    );
  });

  return mainWindow;
}

let commandCenterSubwindow = null;
const roleWindows = new Map();
let roomBounds;

function restoreRoomBounds() {
  if (!roomBounds || mainWindow.isDestroyed()) return;
  const area = screen.getDisplayMatching(roomBounds).workArea;
  const { minWidth, minHeight } = roomMinimumSize(area);
  const width = Math.min(roomBounds.width, area.width);
  const height = Math.min(roomBounds.height, area.height);
  mainWindow.setMinimumSize(minWidth, minHeight);
  mainWindow.setBounds({
    width, height,
    x: Math.max(area.x, Math.min(roomBounds.x, area.x + area.width - width)),
    y: Math.max(area.y, Math.min(roomBounds.y, area.y + area.height - height)),
  });
  roomBounds = undefined;
}

function tileHost(host) {
  const area = screen.getDisplayMatching(mainWindow.getBounds()).workArea;
  const width = Math.floor(area.width / 2);
  if (width < 580 || mainWindow.isMaximized()) return;
  roomBounds = mainWindow.getBounds();
  mainWindow.setMinimumSize(540, Math.min(560, area.height));
  mainWindow.setBounds({ x: area.x, y: area.y, width, height: area.height });
  host.setBounds({ x: area.x + width, y: area.y, width: area.width - width, height: area.height });
}

function openRoleWindow(role, section, mode) {
  const host = role === 'host';
  const view = ['overview', 'access', 'setup', 'presets', 'announcement', 'tasks', 'mods'].includes(section) ? section : '';
  let win = roleWindows.get(role);
  if (win && !win.isDestroyed()) {
    if (host && view) {
      const select = () => { if (!win.isDestroyed()) win.webContents.send('caoren:popup:admin-section', view); };
      if (win.webContents.isLoadingMainFrame()) win.webContents.once('did-finish-load', select);
      else select();
    }
    win.focus();
    return;
  }

  // Only a host who is also playing needs a second, side-by-side role.
  const separate = host && (mode === 'host-with-room' || roleWindows.has('player'));
  win = popups.create(mainWindow, host ? 'host' : 'phase', separate);
  roleWindows.set(role, win);
  if (!host) {
    win.webContents.on('did-finish-load', () => {
      if (!mainWindow.isDestroyed()) mainWindow.webContents.send('caoren:room:use-player-action', null);
    });
    win.webContents.ipc.on('caoren:popup:use-player-action', (event, action) => {
      if (event.senderFrame !== win.webContents.mainFrame || !isTrustedIpcEvent(event)) return;
      if (['ready', 'connect', 'game-ready'].includes(action?.id)) mainWindow.webContents.send('caoren:room:use-player-action', action);
    });
  }
  win.webContents.ipc.on('caoren:popup:guide', event => {
    if (event.senderFrame !== win.webContents.mainFrame || !isTrustedIpcEvent(event)) return;
    mainWindow.webContents.send('caoren:room:guide');
  });
  win.once('closed', () => {
    roleWindows.delete(role);
    if (separate) restoreRoomBounds();
    if (!mainWindow.isDestroyed()) mainWindow.webContents.send('caoren:room:home');
  });
  if (separate) tileHost(win);
  const url = new URL(host ? '/cs?desktopHost=1' : '/cs?desktopPlayer=1', commandCenterUrl);
  if (host) url.hash = view || 'overview';
  void win.loadURL(url.href).catch(() => {});
}

async function openCommandCenterSubwindow(route) {
  if (!commandCenterUrl) return;
  const target = new URL(route, commandCenterUrl);
  if (!commandCenterSubwindow || commandCenterSubwindow.isDestroyed()) {
    const layout = target.pathname === '/' ? 'login' : target.pathname === '/profile' ? 'profile' :
      target.pathname === '/rules.html' ? 'rules' : target.searchParams.get('desktopView') === 'skins' ? 'skins' :
      target.searchParams.get('desktopView') === 'updates' ? 'updates' :
      target.searchParams.has('desktopHost') ? 'host' : 'phase';
    const parent = mainWindow;
    const opener = BrowserWindow.getFocusedWindow();
    const secondary = opener && opener === roleWindows.get('host');
    commandCenterSubwindow = popups.create(secondary ? opener : mainWindow, layout);
    commandCenterSubwindow.once('closed', () => {
      commandCenterSubwindow = null;
      if (parent.isDestroyed() || parent.webContents.isDestroyed()) return;
      parent.webContents.send('caoren:room:home');
      if (secondary && !opener.isDestroyed() && opener.isVisible()) opener.focus();
    });
  }
  const win = commandCenterSubwindow;
  win.focus();
  if (win.webContents.getURL() === target.href) return true;
  if (!await popups.canNavigate(win) || win.isDestroyed()) return false;
  return win.loadURL(target.href).then(() => true, () => false);
}

// Node fetch does not pass through Electron's session hooks.
function requestSite(url, options) {
  if (!isSameCommandCenterUrl(url)) throw new Error('SITE_REQUEST_NOT_ALLOWED');
  return fetch(url, {
    ...options, redirect: 'error',
    headers: { ...options.headers, 'X-Caoren-Desktop-Version': app.getVersion() },
  });
}

async function checkClientVersion() {
  const response = await requestSite(new URL('/api/public/desktop-installer', commandCenterUrl), {
    redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(8000),
  });
  if (!response.ok) throw new Error('Version check failed');
  const manifest = await response.json();
  if (typeof manifest?.minimumVersion !== 'string' || !/^\d{1,5}\.\d{1,5}\.\d{1,5}$/.test(manifest.minimumVersion)) {
    throw new Error('Invalid minimum version');
  }
  const current = app.getVersion().split('.').map(Number);
  const comparison = manifest.minimumVersion.split('.').map((part, index) => Number(part) - current[index])
    .find(value => value !== 0) ?? 0;
  return comparison > 0 ? manifest : null;
}

async function allowClientStartup(win) {
  if (!win) return true;
  if (!server.managed) {
    // A self-hosted site may advertise a download, but can never install an executable.
    const update = await checkClientVersion().catch(() => null);
    if (!update || win.isDestroyed()) return true;
    const choice = await dialog.showMessageBox(win, {
      type: 'info', title: '草台杯客户端', message: '此站点需要新版客户端',
      buttons: ['前往更新', '退出'], cancelId: 1, noLink: true,
    });
    if (choice.response === 0) {
      const route = update.incrementalAvailable ? '/downloads/caotai-cup-update.exe' : '/';
      await shell.openExternal(new URL(route, commandCenterUrl).href).catch(() => {});
    }
    return false;
  }

  let accepted = false;
  while (!win.isDestroyed()) {
    try {
      const update = await checkClientVersion();
      if (win.isDestroyed()) return false;
      if (!update) return true;
      if (!accepted) {
        const { response } = await dialog.showMessageBox(win, {
          type: 'info', title: '草台杯客户端', message: '发现新版本 ' + update.minimumVersion,
          detail: '当前版本 ' + app.getVersion() + '。更新后客户端会自动重开。',
          buttons: ['更新', '退出'], defaultId: 0, cancelId: 1, noLink: true,
        });
        if (response !== 0 || win.isDestroyed()) return false;
        accepted = true;
      }
      await win.loadURL(noticePage('正在更新草台杯', '更新完成后客户端会自动重开。'));
      const file = await fetchUpdate(update, server, path.join(app.getPath('userData'), 'updates'), fraction => {
        if (!win.isDestroyed()) {
          win.setTitle('正在更新草台杯 · ' + Math.floor(100 * fraction) + '%');
          win.setProgressBar(fraction);
        }
      }, requestSite);
      if (win.isDestroyed()) return false;
      await launchUpdater(file, path.dirname(app.getPath('exe')), process.pid);
      return false;
    } catch {
      if (win.isDestroyed()) return false;
      win.setProgressBar(-1);
      const { response } = await dialog.showMessageBox(win, {
        type: 'warning', title: '草台杯客户端', message: '更新未完成，请检查网络后重试。',
        buttons: ['重试', '退出'], defaultId: 0, cancelId: 1, noLink: true,
      });
      if (response !== 0) return false;
    }
  }
  return false;
}

app.whenReady().then(async () => {
  if (commandCenterUrl) installSiteHeaders(session.defaultSession, commandCenterUrl, app.getVersion());
  session.defaultSession.setPermissionCheckHandler(() => false);
  session.defaultSession.setPermissionRequestHandler((_contents, _permission, respond) => respond(false));
  if (process.platform === 'win32') {
    app.setAppUserModelId('com.caorencup.client');
  }

  const roomWindow = commandCenterUrl ? createCommandCenterWindow() : null;
  const pending = roomWindow && setTimeout(() => {
    if (!roomWindow.isDestroyed() && !roomWindow.webContents.getURL()) {
      void roomWindow.loadURL(noticePage('正在检查客户端版本', '检查完成后会自动进入草台杯。')).catch(() => {});
    }
  }, 150);
  const allowed = await allowClientStartup(roomWindow);
  if (pending) clearTimeout(pending);
  if (!allowed) {
    app.quit();
    return;
  }
  if (roomWindow?.isDestroyed()) return;

  deviceCredentialStore = new DeviceCredentialStore({
    fs,
    safeStorage,
    filePath: path.join(app.getPath('userData'), 'device-' + createHash('sha256').update(commandCenterUrl || '').digest('hex') + '.dat'),
  });
  desktopAuthClient = new DesktopAuthClient({
    baseUrl: commandCenterUrl || '',
    fetch: requestSite,
    credentialStore: deviceCredentialStore,
  });
  registerDesktopIpc();
  if (commandCenterUrl) registerLoginPreferences({
    ipcMain, safeStorage, userData: app.getPath('userData'), origin: new URL(commandCenterUrl).origin,
    getWindow: () => commandCenterSubwindow, authClient: desktopAuthClient, credentialStore: deviceCredentialStore,
  });

  if (commandCenterUrl) {
    // The portable launcher extracts Electron to a temporary directory. The gallery stays beside the launcher.
    const clientDir = app.isPackaged
      ? process.env.PORTABLE_EXECUTABLE_DIR || path.dirname(app.getPath('exe'))
      : path.resolve(__dirname, '../dist');
    try {
      installLocalImages(session.defaultSession, path.join(clientDir, 'image-bundle'), new URL(commandCenterUrl).origin);
    } catch (error) {
      console.warn('本地图库无法读取，使用网站图片。', error.message);
    }
    // Load the exact trusted URL, including its Windows path spelling in portable builds.
    void roomWindow.loadURL(roomPageUrl).catch(() => {});
  }
  else createMissingConfigWindow();

  app.on('activate', () => {
    if (BrowserWindow.getAllWindows().length === 0) {
      if (commandCenterUrl) void createCommandCenterWindow().loadURL(roomPageUrl).catch(() => {});
      else createMissingConfigWindow();
    }
  });
});

app.on('window-all-closed', () => {
  if (process.platform !== 'darwin') app.quit();
});
