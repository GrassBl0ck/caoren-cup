'use strict';

// Hidden, loopback-only Electron regression. Run with electron scripts/test-pages.cjs.
const { app, BrowserWindow, session } = require('electron');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const { setTimeout: wait } = require('node:timers/promises');
const { createPopupManager } = require('../src/popup-windows');
const temp = fs.mkdtempSync(path.join(os.tmpdir(), 'cup-window-test-'));
app.setPath('userData', temp);
app.setPath('sessionData', temp);
const timeout = setTimeout(() => app.exit(2), 25000);

async function until(test) {
  for (let i = 0; i < 100; i++) {
    if (await test()) return;
    await wait(40);
  }
  throw new Error('Timed out: ' + test.toString());
}

async function test() {
  const server = http.createServer((req, res) => {
    res.writeHead(200, {
      'Content-Type': 'text/html; charset=utf-8',
      'Content-Security-Policy': "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'",
    });
    if (req.url === '/') res.end('<body data-page="portal"></body>');
    else if (req.url.startsWith('/cs')) res.end(
      '<body data-page="cs"><header class="site-header"></header><div id="login-area"></div>' +
      '<div id="lobby-area" style="display:block"></div><div id="player-center-home" hidden></div>' +
      '<div id="admin-controls"></div><button id="weaponpaints-open-btn"></button><div id="weaponpaints-panel"><h2 id="weaponpaints-title"></h2></div>' +
      '<button id="weaponpaints-close-btn"></button><button id="weaponpaints-unsaved-cancel"></button></body>'
    );
    else res.end('<body class="rules-page-body"></body>');
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const origin = 'http://127.0.0.1:' + server.address().port;
  session.defaultSession.webRequest.onBeforeRequest({ urls: ['http://*/*', 'https://*/*'] }, (req, done) => {
    done({ cancel: new URL(req.url).origin !== origin });
  });
  const manager = createPopupManager(origin, 'CaorenCupDesktopClient/test');
  const room = new BrowserWindow({ show: false, width: 1000, height: 750 });
  await room.loadURL('data:text/html,<title>Room</title>');
  const open = async (layout, route) => {
    const page = manager.create(room, layout);
    await page.loadURL(origin + route);
    await until(() => page.isVisible() && page.stack.barReady);
    assert.equal(BrowserWindow.getAllWindows().length, 1);
    assert.equal(await page.webContents.executeJavaScript('typeof window.caorenDesktop.keybinds'), 'undefined');
    return page;
  };
  const login = await open('login', '/');
  const bar = login.stack.bar.webContents;
  assert.equal(await bar.executeJavaScript('typeof window.caorenDesktop'), 'undefined');
  await login.webContents.executeJavaScript('setTimeout(() => document.body.classList.add("signed-in"), 25)');
  await until(() => login.isDestroyed());
  const player = await open('phase', '/cs?desktopPlayer=1');
  assert.equal(await player.webContents.executeJavaScript('document.body.classList.contains("desktop-player")'), true);
  await player.webContents.executeJavaScript('window.testTurn = 27');
  const guide = await open('rules', '/rules.html');
  assert.equal(player.isVisible(), false);
  assert.equal(guide.stack.bar.webContents, bar);
  await bar.executeJavaScript('document.querySelector("button").click()');
  await until(() => guide.isDestroyed() && player.isVisible());
  assert.equal(await player.webContents.executeJavaScript('window.testTurn'), 27);
  const host = await open('host', '/cs?desktopHost=1');
  assert.equal(await host.webContents.executeJavaScript('document.body.classList.contains("desktop-host")'), true);
  assert.notEqual(host.webContents.id, player.webContents.id);
  player.close();
  assert.equal(host.isVisible(), true);
  room.setContentSize(980, 710);
  await until(() => host.view.getBounds().width === room.getContentSize()[0]);
  host.close();
  const skins = await open('skins', '/cs?desktopView=skins');
  await skins.webContents.executeJavaScript(
    'document.getElementById("weaponpaints-close-btn").onclick = () => window.closeRequested = true; true'
  );
  skins.close();
  await until(() => skins.webContents.executeJavaScript('window.closeRequested'));
  assert.equal(skins.isDestroyed(), false, 'unsaved skins cannot be silently closed');
  await skins.webContents.executeJavaScript('setTimeout(() => document.getElementById("weaponpaints-panel").hidden = true, 25)');
  await until(() => skins.isDestroyed());
  assert.equal(room.contentView.children.length, 0);
  assert.equal(room.webContents.getTitle(), 'Room');
  const last = await open('rules', '/rules.html');
  room.destroy();
  await until(() => last.isDestroyed() && bar.isDestroyed());
  server.close();
  console.log('OK: login, role isolation, guide/back, resize, skin guard and child cleanup');
}

app.on('window-all-closed', () => {});
app.whenReady().then(test).then(() => {
  clearTimeout(timeout);
  app.exit(0);
}).catch(error => {
  console.error(error);
  app.exit(1);
});
