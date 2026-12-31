const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../public/js/portal.js'), 'utf8');
const html = fs.readFileSync(path.join(__dirname, '../pages/login.html'), 'utf8');

async function page({ bridge, signedIn = false, responses = {}, hash = '', pathname = '/', search = '', profilePage = false } = {}) {
  const elements = new Map();
  const requests = [];
  const redirects = [];
  const pageHtml = profilePage ? fs.readFileSync(path.join(__dirname, '../pages/profile.html'), 'utf8') : html;
  for (const match of pageHtml.matchAll(/\bid="([^"]+)"/g)) elements.set(match[1], element());
  function element() {
    return {
      hidden: false, textContent: '', dataset: {}, handlers: {}, disabled: false, fields: {},
      remove() { this.removed = true; },
      scrollIntoView() { this.scrolled = true; },
      addEventListener(event, handler) { this.handlers[event] = handler; },
      querySelector() { return this.submit || (this.submit = element()); },
      querySelectorAll() { return Object.values(this.fields).filter((item) => item.type === 'password'); },
      reset() { for (const input of Object.values(this.fields)) input.value = ''; },
    };
  }
  for (const match of pageHtml.matchAll(/<form\b[^>]*\bid="([^"]+)"[^>]*>([\s\S]*?)<\/form>/g)) {
    const form = elements.get(match[1]);
    for (const input of match[2].matchAll(/<input\b([^>]+)>/g)) {
      const name = input[1].match(/\bname="([^"]+)"/)?.[1];
      if (name) form.fields[name] = { value: '', type: input[1].match(/\btype="([^"]+)"/)?.[1] || 'text' };
    }
  }
  const tabs = ['login', 'register', 'reset-password', 'legacy'].map((name) => ({ ...element(), dataset: { authTab: name }, setAttribute() {} }));
  const panels = ['login', 'register', 'reset-password', 'legacy'].map((name) => ({ ...element(), dataset: { authPanel: name } }));
  const codeButtons = [];
  for (const match of pageHtml.matchAll(/<button[^>]*data-send-code="([^"]+)"/g)) { const button=element();button.dataset.sendCode=match[1];button.closest=()=>elements.get(match[1]==='register'?'register-form':match[1]==='bind-email'?'bind-email-form':'reset-form');codeButtons.push(button); }
  for(const form of elements.values()) { form.elements={namedItem(name){return form.fields[name]}};for(const field of Object.values(form.fields)) field.reportValidity=()=>true; }
  const fetch = async (url, options = {}) => {
    const body = options.body ? JSON.parse(options.body) : undefined;
    requests.push({ url, method: options.method || 'GET', body });
    let status = 200;
    let data = { success: true };
    if (url === '/api/public/account-capabilities') data.emailRegistrationAvailable = true;
    else if (url === '/api/player-center/me') {
      if (!signedIn) { status = 401; data.success = false; data.error = 'player_center_session_invalid'; }
      else data.profile = { displayName: 'Player', email: 'test@example.com', emailVerified: false, hasSteamBinding: false };
    } else if (url === '/api/account-email/code') data={success:true,challengeId:'email-challenge',resendAfterSeconds:60};
    else if (url === '/api/account-auth/register') signedIn=true;
    else if (url === '/api/account-auth/login') data.sessionBootstrapTicket = 'web-ticket';
    else if (url === '/api/player-center/session' || url === '/api/player-center/session?view=player') signedIn = true;
    else if (url === '/api/player-center/logout') signedIn = false;
    else if (url === '/api/player-center/account/login-name') data.profile = { displayName: 'Player', loginName: body.newLoginName, emailVerified: false, hasSteamBinding: false };
    else if (url === '/api/player-center/account/password') data.profile = { displayName: 'Player', loginName: 'Test_Player', emailVerified: false, hasSteamBinding: false };
    if (responses[url]) ({ status, data } = responses[url]);
    return { ok: status < 400, status, json: async () => data };
  };
  class FormData {
    constructor(form) { this.form = form; }
    forEach(callback) { for (const [name, input] of Object.entries(this.form.fields)) if (input.type !== 'checkbox' || input.checked) callback(input.value, name); }
  }
  const events = {};
  const window = { caorenDesktop: bridge, addEventListener(name, fn) { events[name] = fn; }, location: { search, pathname, hash, replace: (url) => redirects.push(url) } };
  vm.runInNewContext(source, {
    window, fetch, FormData, WeakSet, URLSearchParams, setInterval() { return 1; }, clearInterval() {}, setTimeout,
    document: {
      getElementById(id) { return elements.get(id) || null; },
      querySelector(selector) { return selector.includes('reset-password') ? tabs[2] : null; },
      querySelectorAll(selector) { return selector === '[data-auth-tab]' ? tabs : selector === '[data-auth-panel]' ? panels : selector === '[data-send-code]' ? codeButtons : []; },
      body: { dataset: { page: profilePage ? 'profile' : 'portal' }, classList: { add() {}, remove() {}, contains() { return signedIn; } } },
    },
  });
  await new Promise(setImmediate);
  const login = elements.get('login-form');
  if (login) login.fields = {
    email: { value: 'test@example.com', type: 'email' }, password: { value: 'test-password', type: 'password' },
    rememberDevice: { value: 'on', type: 'checkbox', checked: !!bridge },
  };
  return {
    requests, redirects, elements, login, codeButtons, events, submit: () => login.handlers.submit({ preventDefault() {} }),
    async submitForm(id, input) {
      const form = elements.get(id);
      assert.ok(form, `Missing real HTML form: ${id}`);
      for (const [name, value] of Object.entries(input)) {
        assert.ok(form.fields[name], `Missing real HTML field: ${id}.${name}`);
        form.fields[name].value = value;
      }
      await form.handlers.submit({ preventDefault() {} });
    },
  };
}

test('email login exchanges a ticket and never auto joins a match', async () => {
 const p = await page(); await p.submit();
 assert.deepEqual(p.requests.find(r => r.url === '/api/account-auth/login').body, { email: 'test@example.com', password: 'test-password' });
 assert.equal(p.elements.get('board-picker').hidden, false);
 assert.equal(p.login.fields.password.value, '');
 assert.equal(p.requests.some(r => r.url.includes('/match/')), false);
 assert.equal(p.elements.get('profile-link').hidden, false);
});
test('desktop login uses email and existing bridge signature', async () => {
 const calls=[]; const p=await page({bridge:{loginPlayerCenter:async (...args)=>{calls.push(args);return {ok:true,sessionBootstrapTicket:'ticket'}}}});
 await p.submit(); assert.deepEqual(calls,[['test@example.com','test-password',true]]);
});
test('failed login preserves the password for correction and shows the email error', async () => {
 const p=await page({responses:{'/api/account-auth/login':{status:401,data:{success:false,error:'invalid_credentials'}}}});
 await p.submit(); assert.match(p.elements.get('auth-message').textContent,/邮箱或密码/);assert.equal(p.login.fields.password.value,'test-password');
});
test('desktop account entry exposes authentication without a board selector', () => {
 assert.doesNotMatch(html, /href="\/(?:mc|admin)"|class="board-card/);
 assert.doesNotMatch(html,/name="loginName"|legacy-code-form|change-login-name-form|id="account-settings"/);
});
test('profile supports password changes without a username editor', async () => {
 const p=await page({profilePage:true,signedIn:true});
 await p.submitForm('change-password-form',{currentPassword:'old-password',newPassword:'new-password',confirmPassword:'new-password'});
 assert.equal(p.requests.find(r=>r.url==='/api/player-center/account/password').body.newPassword,'new-password');
 assert.equal(p.elements.has('change-login-name-form'),false);
});
test('expired profile session redirects to the shared email login', async () => {
 const p=await page({profilePage:true});assert.deepEqual(p.redirects,['/login?next=profile']);
});

test('registration submits an explicit age declaration with the verified email and password', async () => {
 const p=await page();const form=p.elements.get('register-form');
 form.fields.age14.checked=true;form.fields.email.value='new@example.com';await p.codeButtons.find(b=>b.dataset.sendCode==='register').handlers.click();
 await p.submitForm('register-form',{email:'new@example.com',age14:'on',code:'123456',password:'new-password',confirmPassword:'new-password'});
 assert.deepEqual(p.requests.find(r=>r.url==='/api/account-auth/register').body,{email:'new@example.com',code:'123456',password:'new-password',confirmPassword:'new-password',age14:true,challengeId:'email-challenge'});
 assert.equal(p.elements.get('board-picker').hidden,false);
});

test('the browser exchanges a game login code for a player session without binding or remembering a device', async () => {
  const p = await page({ pathname: '/login', responses: {
    '/api/account-auth/game-login': { status: 200, data: { success: true, sessionBootstrapTicket: 'game-ticket' } },
    '/api/steam-auth/capabilities': { status: 200, data: { success: true, enabled: true } },
  } });
  await p.submitForm('game-login-form', { code: ' ABCDEF ' });
  assert.deepEqual(p.requests.find(r => r.url === '/api/account-auth/game-login').body, { code: 'ABCDEF' });
  assert.deepEqual(p.requests.find(r => r.url === '/api/player-center/session?view=player').body, { sessionBootstrapTicket: 'game-ticket' });
  assert.equal(p.elements.get('game-login-form').fields.code.value, '');
  assert.equal(p.elements.get('steam-login').hidden, false);
  assert.deepEqual(p.redirects, ['/room']);
  assert.ok(!p.requests.some(r => r.url.includes('account/steam')));
});

test('a rejected login code must never be submitted as a binding code', async () => {
  const p = await page({ pathname: '/login', responses: {
    '/api/account-auth/game-login': { status: 401, data: { error: 'game_code_invalid_or_expired' } },
  } });
  await p.submitForm('game-login-form', { code: 'EXPIRED' });
  assert.match(p.elements.get('auth-message').textContent, /ccbind/);
  assert.ok(!p.requests.some(r => r.url.includes('account/steam') || r.url.includes('/session')));
  assert.deepEqual(p.redirects, []);
});

test('age confirmation keeps the intended room and never redirects to a supplied external address', async () => {
  const entry = await page({ pathname: '/login', signedIn: true, search: '?next=skins', responses: {
    '/api/player-center/me': { status: 200, data: { success: true, profile: { ageConfirmed: false } } },
  } });
  assert.deepEqual(entry.redirects, ['/profile?returnTo=skins#age-confirmation']);
  const profile = await page({ profilePage: true, signedIn: true, search: '?returnTo=skins' });
  assert.deepEqual(profile.redirects, []);
  await profile.elements.get('confirm-age').handlers.click();
  assert.deepEqual(profile.redirects, ['/skins']);
  const invalid = await page({ profilePage: true, signedIn: true, search: '?returnTo=https://elsewhere.example' });
  await invalid.elements.get('confirm-age').handlers.click();
  assert.deepEqual(invalid.redirects, []);
});

for (const ready of [false, true]) test('linked registration retries only login after synchronization: ' + ready, async () => {
  const p = await page({ responses: {
    '/api/account-auth/register': { status: 201, data: { success: true, ready } },
    '/api/public/account-capabilities': { status: 200, data: { success: true, emailRegistrationAvailable: true, accountChangesAvailable: false } },
  } });
  const form = p.elements.get('register-form');
  form.fields.age14.checked = true;
  form.fields.email.value = 'new@example.com';
  await p.codeButtons.find(b => b.dataset.sendCode === 'register').handlers.click();
  await p.submitForm('register-form', {
    email: 'new@example.com', age14: 'on', code: '123456', password: 'new-password', confirmPassword: 'new-password',
  });
  assert.equal(p.requests.filter(r => r.url === '/api/account-auth/register').length, 1);
  assert.equal(p.requests.filter(r => r.url === '/api/account-auth/login').length, ready ? 1 : 0);
  assert.equal(form.fields.password.value, '');
  assert.equal(p.login.fields.email.value, 'new@example.com');
  if (!ready) assert.match(p.elements.get('auth-message').textContent, /同步/);
});

test('one desktop binding covers play and preferences; joining links history without a second prompt', async () => {
  const profile = { desktopPlayEnabled: true, hasSteamBinding: false };
  const p = await page({ profilePage: true, signedIn: true, bridge: {}, responses: {
    '/api/player-center/me': { status: 200, data: { success: true, profile } },
  } });
  const status = p.elements.get('steam-status');
  assert.match(status.textContent, /账户中心.*绑定此账号/);
  assert.ok(p.elements.get('bind-steam-form').hidden);
  for (const verified of [false, true]) {
    Object.assign(profile, { hasSteamBinding: true, hasPendingDesktopBinding: true, hasVerifiedSteamBinding: verified });
    p.events.focus();
    await new Promise(setImmediate);
    assert.match(status.textContent, /头像和键位.*从客户端进服.*自动关联/);
    assert.ok(p.elements.get('bind-steam-form').hidden);
  }
  Object.assign(profile, { hasPendingDesktopBinding: false, hasLinkedSteamProfile: true });
  p.events.focus();
  await new Promise(setImmediate);
  assert.match(status.textContent, /已关联游戏档案/);
  assert.doesNotMatch(status.textContent, /绑定此账号|绑定码|验证/);
  assert.ok(!p.requests.some(r => r.url.includes('account/steam')));
});

test('self-hosted binding stays available, while pending web players are not asked to bind again', async () => {
  for (const desktopPlayEnabled of [false, true]) {
    const profile = { desktopPlayEnabled, hasPendingDesktopBinding: true, hasVerifiedSteamBinding: false };
    const p = await page({ profilePage: true, signedIn: true, bridge: desktopPlayEnabled ? undefined : {}, responses: {
      '/api/player-center/me': { status: 200, data: { success: true, profile } },
    } });
    assert.equal(p.elements.get('bind-steam-form').hidden, desktopPlayEnabled);
    if (desktopPlayEnabled) assert.match(p.elements.get('steam-status').textContent, /已登记.*开放直连.*进入游戏.*从客户端进服/);
  }
});

test('a conflicting web game login directs the player back to the account, not another code', async () => {
  const p = await page({ pathname: '/login', responses: {
    '/api/account-auth/game-login': { status: 409, data: { error: 'steam_identity_in_use' } },
  } });
  await p.submitForm('game-login-form', { code: 'CONFLICT' });
  const text = p.elements.get('auth-message').textContent;
  assert.match(text, /原邮箱登录.*客户端连接/);
  assert.doesNotMatch(text, /ccbind|绑定码/);
});

test('profile read failure offers a retry without resubmitting account changes', async () => {
  const responses = { '/api/player-center/me': { status: 503, data: { success: false } } };
  const p = await page({ profilePage: true, signedIn: true, responses });
  const retry = p.elements.get('retry-profile');
  assert.equal(p.elements.get('board-picker').hidden, true);
  assert.equal(retry?.hidden, false);
  assert.match(p.elements.get('auth-message').textContent, /资料/);
  await retry.handlers.click();
  assert.equal(retry.hidden, false);
  assert.equal(retry.disabled, false);
  delete responses['/api/player-center/me'];
  await retry.handlers.click();
  assert.equal(p.elements.get('board-picker').hidden, false);
  assert.equal(p.elements.get('account-name').textContent, 'Player');
  assert.equal(p.elements.get('login-name-status').textContent, 'test@example.com');
  assert.equal(p.elements.get('auth-message').textContent, '');
  assert.equal(retry.hidden, true);
  assert.equal(p.requests.filter(r => r.url === '/api/player-center/me').length, 3);
  assert.ok(p.requests.every(r => r.method === 'GET'));
});
