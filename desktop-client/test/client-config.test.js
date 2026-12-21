const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { readServerOrigin, installSiteHeaders } = require('../src/client-config');

test('only exact site requests and its WebSocket receive desktop headers, including redirects', () => {
  let listener;
  installSiteHeaders({ webRequest: { onBeforeSendHeaders(fn) { listener = fn; } } },
    'https://cup.example.org:8000', '2.8.11');
  function headers(url) {
    const requestHeaders = {
      'User-Agent': 'Electron CaorenCupDesktopClient/2.8.11',
      'x-caoren-desktop-version': 'old',
    };
    let sent;
    listener({ url, requestHeaders }, result => { sent = result.requestHeaders; });
    return sent;
  }
  for (const url of ['https://cup.example.org:8000/demo', 'wss://cup.example.org:8000/socket.io/']) {
    const sent = headers(url);
    assert.equal(sent['X-Caoren-Desktop-Version'], '2.8.11');
    assert.equal(sent['x-caoren-desktop-version'], undefined);
    assert.match(sent['User-Agent'], /CaorenCupDesktopClient/);
  }
  for (const url of ['https://cup.example.org/', 'https://other.example.org:8000/',
    'http://cup.example.org:8000/', 'ws://cup.example.org:8000/']) {
    assert.deepEqual(headers(url), { 'User-Agent': 'Electron' });
  }
});

test('site selection stays local until the operator supplies a valid origin', t => {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'cup-server-config-'));
  t.after(() => fs.rmSync(directory, { recursive: true }));
  const config = path.join(directory, 'server.json');
  assert.equal(readServerOrigin(directory), null);
  fs.writeFileSync(config, 'invalid');
  assert.equal(readServerOrigin(directory), null);
  fs.writeFileSync(config, '\uFEFF{"website":"https://custom.example.org:8443/"}');
  assert.equal(readServerOrigin(directory), 'https://custom.example.org:8443');
  assert.equal(readServerOrigin(directory, 'http://127.0.0.1:3000'), 'http://127.0.0.1:3000');
  for (const bad of ['', 'http://custom.example.org', 'https://user@custom.example.org', 'https://custom.example.org/path']) {
    assert.equal(readServerOrigin(directory, bad), null);
  }
});
