(function () {
  'use strict';
  if (window.caorenDesktop) document.getElementById('browser-room-link')?.remove();
  var webLogin = /^\/login\/?$/i.test(window.location.pathname || '');
  var challenges = Object.create(null);
  var mailAvailable = false;
  var accountChangesAvailable = true;
  var activeTab = 'login';
  var busy = new WeakSet();
  var lastSessionFailureStatus;
  var byId = function (id) { return document.getElementById(id); };
  var messages = {
    invalid_credentials: '邮箱或密码不正确，请检查后重试。', account_disabled: '该账号当前不可用。',
    email_invalid: '请填写有效的邮箱地址。', email_code_invalid: '验证码不正确或已失效，请重新获取。',
    email_rate_limited: '发送或验证过于频繁，请稍后重试。', email_service_unavailable: '邮箱服务暂未启用，请联系管理员。',
    email_service_busy: '邮箱服务繁忙，请稍后重试。', email_delivery_failed: '邮件发送失败，请稍后重新获取。',
    registration_unavailable: '无法使用这些信息注册。如果已有账号，请登录或找回密码。',
    password_invalid: '密码需要 8–128 位。', password_confirmation_mismatch: '两次输入的密码不一致。',
    current_password_incorrect: '当前账号密码不正确。', email_already_bound: '该账号已经绑定邮箱。', email_unavailable: '无法绑定这个邮箱。',
    steam_identity_in_use: '这个 CS 游戏身份已经属于另一个草台杯账号，请登录原账号，不会自动合并账号。',
    steam_already_bound: '当前账号已绑定其他 CS 游戏身份。', game_code_invalid: '游戏码不正确或已过期，请在 CS2 重新输入 /ccbind。',
    game_code_invalid_or_expired: '游戏码不正确或已过期，请在 CS2 重新输入 /ccbind。',
    age_confirmation_required: '草台杯仅向已满 14 周岁的玩家开放。',
    account_registration_on_web: '这个游戏身份尚无老账号，请先使用邮箱注册，再绑定 CS 游戏身份。',
    use_email_recovery: '这个账号已绑定邮箱，请使用邮箱验证码找回密码。',
    registration_result_unknown: '暂时无法确认注册结果。请稍后用刚才的邮箱登录，不用重复注册。',
    primary_account_required: '这里暂时无法修改账号资料。',
    steam_profile_in_room: '请先在网页退出本场，再重新验证 Steam。',
    blocked_for_session: '你已被移出本场比赛。',
    game_login_unavailable: '登录暂时不可用，请稍后重新获取登录码。',
    rate_limited: '操作过于频繁，请稍后重试。', origin_not_allowed: '请在草台杯客户端中重试。',
    safe_storage_unavailable: 'Windows 安全凭据存储不可用，请取消“记住此设备”后登录。',
    player_center_session_invalid: '登录已失效，请重新登录。', DEVICE_AUTH_TRANSPORT_NOT_ALLOWED: '请重新打开客户端并登录。'
  };
  function message(id, text, error) {
    var target = byId(id);
    if (target) { target.textContent = text ? '[草台杯] ' + text : ''; target.dataset.error = String(!!error); }
  }
  async function request(url, body, method) {
    if (webLogin && (url === '/api/account-auth/register' || url === '/api/player-center/session')) url += '?view=player';
    var response = await fetch(url, {
      method: method || (body === undefined ? 'GET' : 'POST'), credentials: 'same-origin', cache: 'no-store',
      headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body)
    });
    var data;
    try { data = await response.json(); } catch (_) { throw new Error('服务暂时不可用，请稍后重试。'); }
    if (!response.ok || !data.success) {
      var error = new Error(messages[data.error] || '操作未能完成，请检查信息后重试。');
      error.status = response.status;
      if (url === '/api/account-auth/game-login' && data.error === 'steam_identity_in_use')
        error.message = '请用原邮箱登录。如果已在客户端绑定，请从客户端连接一次游戏服。';
      if (url === '/api/player-center/account/steam' && ['game_code_invalid', 'game_code_invalid_or_expired'].includes(data.error))
        error.message = '绑定码不正确或已过期，请重新获取。';
      throw error;
    }
    return data;
  }
  function values(form) { var result = {}; new FormData(form).forEach(function (value, key) { result[key] = value; }); return result; }
  function updateMailHint() {
    const note = byId('mail-availability');
    if (!note) return;
    note.hidden = mailAvailable || !['register', 'reset-password'].includes(activeTab);
  }
  function switchTab(tab) {
    activeTab = tab;
    updateMailHint();
    document.querySelectorAll('[data-auth-panel]').forEach(function (panel) { panel.hidden = panel.dataset.authPanel !== tab; });
    document.querySelectorAll('[data-auth-tab]').forEach(function (button) { button.setAttribute('aria-pressed', String(button.dataset.authTab === tab)); });
    message('auth-message', '');
  }
  function showSteamStatus(profile) {
    const pending = profile.hasPendingDesktopBinding === true;
    const desktop = profile.desktopPlayEnabled === true && !!window.caorenDesktop;
    const verified = profile.hasVerifiedSteamBinding ?? profile.hasSteamBinding;
    const linked = profile.hasLinkedSteamProfile === true;
    const bound = profile.hasSteamBinding || verified || pending || linked;
    const status = byId('steam-status');
    const awaitingEntry = pending && profile.desktopPlayEnabled === true;
    const legacyForm = byId('bind-steam-form');
    if (legacyForm) legacyForm.hidden = desktop || awaitingEntry || (!!verified && !pending);
    if (desktop && !bound) {
      status.textContent = '回到客户端首页，打开右上角「账户中心」，核对 Steam 账号后点「绑定此账号」。';
    } else if (awaitingEntry) {
      status.textContent = profile.hasSteamBinding
        ? '已绑定，可设置头像和键位。从客户端进服后自动关联旧战绩、录像和换肤。'
        : '已登记。等管理员开放直连，用同一 Steam 账号在首页点「进入游戏」。从客户端进服一次，关联原资料后即可参赛。';
    } else if (linked) {
      status.textContent = '已关联游戏档案。可在「战绩与录像」和「换肤中心」查看。';
    } else if (bound) {
      status.textContent = '已绑定' + (profile.steamNickname ? '：' + profile.steamNickname : ' Steam 账号。');
    } else {
      status.textContent = window.caorenDesktop || !byId('browser-room-link')
        ? '请在客户端中按本站提示验证 Steam 账号。'
        : '可以在网页版参赛房间通过 Steam 官方验证，或使用下方绑定码。';
    }
    if (pending || (desktop && !bound)) byId('game-identity').open = true;
  }
  function setSignedIn(data) {
    document.body.classList.add('signed-in');
    if (byId('age-confirmation')) byId('age-confirmation').hidden = data.profile?.ageConfirmed !== false;
    if (byId('account-auth')) byId('account-auth').hidden = true;
    if (byId('board-picker')) byId('board-picker').hidden = false;
    if (byId('logout')) byId('logout').hidden = false;
    if (byId('profile-link')) byId('profile-link').hidden = false;
    var profile = data.profile || {};
    if (byId('account-name')) byId('account-name').textContent = profile.steamNickname || profile.displayName || profile.email || '玩家';
    var gameOnly = profile.hasBackupPassword === false && !profile.emailVerified;
    if (byId('login-name-status')) byId('login-name-status').textContent = profile.email || (gameOnly ? '当前使用游戏身份登录。' : '尚未绑定邮箱。');
    if (byId('device-settings')) byId('device-settings').hidden = gameOnly;
    for (const id of ['password-settings', 'email-settings', 'erase-account-form']) {
      if (byId(id)) byId(id).hidden = gameOnly || !accountChangesAvailable;
    }
    if (byId('email-status')) byId('email-status').textContent = profile.emailVerified ? '已验证：' + profile.email : '尚未绑定邮箱。';
    if (byId('bind-email-form')) byId('bind-email-form').hidden = !!profile.emailVerified;
    if (byId('steam-status')) showSteamStatus(profile);
    var next = new URLSearchParams(window.location.search).get('next');
    if (window.caorenDesktop && (next === 'cs-skins' || next === 'cs-updates')) {
      window.location.replace('/cs?desktopView=' + next.slice(3));
      return;
    }
    if (webLogin && !['room', 'phase', 'skins', 'profile'].includes(next)) next = 'room';
    if (webLogin && profile.ageConfirmed === false) {
      window.location.replace('/profile?returnTo=' + next + '#age-confirmation');
      return;
    }
    if (['cs', 'profile', 'room', 'phase', 'skins'].includes(next)) window.location.replace('/' + next);
  }
  const retryProfile = byId('retry-profile');
  retryProfile?.addEventListener('click', async () => {
    if (retryProfile.disabled) return;
    retryProfile.disabled = true;
    try { await refresh(); }
    finally { retryProfile.disabled = false; }
  });
  async function refresh() {
    try {
      setSignedIn(await request('/api/player-center/me'));
      if (retryProfile && !retryProfile.hidden) {
        retryProfile.hidden = true;
        message('auth-message', '');
      }
      lastSessionFailureStatus = undefined;
      return true;
    } catch (error) {
      lastSessionFailureStatus = error.status;
      if (error.status !== 401) {
        if (retryProfile) retryProfile.hidden = false;
        message('auth-message', retryProfile ? '暂时无法读取个人资料，请检查网络后重试。' : error.message, true);
      }
      document.body.classList.remove('signed-in');
      if (byId('account-auth')) byId('account-auth').hidden = false;
      if (byId('profile-link')) byId('profile-link').hidden = true;
      if (document.body.dataset.page === 'profile' && error.status === 401) window.location.replace(window.caorenDesktop ? '/?next=profile' : '/login?next=profile');
      byId('board-picker').hidden = true;
      byId('logout').hidden = true;
      return false;
    }
  }
  async function acceptBootstrap(result, fromDevice) {
    if (result.sessionBootstrapTicket) {
      try { await request('/api/player-center/session', { sessionBootstrapTicket: result.sessionBootstrapTicket }); }
      catch (error) {
        if (fromDevice && error.status === 401) {
          // Multiple windows may exchange the same one-time ticket and share the resulting cookie.
          for (var attempt = 0; attempt < 3; attempt++) {
            if (attempt) await new Promise(function (resolve) { setTimeout(resolve, 100); });
            if (await refresh()) return;
            if (lastSessionFailureStatus !== 401) throw error;
          }
          await window.caorenDesktop.clearRejectedDeviceCredential?.();
        }
        throw error;
      }
    }
    await refresh();
  }
  async function authenticate(input) {
    var bridge = window.caorenDesktop;
    var result;
    if (input.rememberDevice === 'on' && bridge && typeof bridge.loginPlayerCenter === 'function') {
      result = await bridge.loginPlayerCenter(input.email, input.password, true);
      if (!result || !result.ok) throw new Error(messages[result && (result.reason || result.error)] || '登录失败，请重试。');
    } else result = await request('/api/account-auth/login', input);
    await acceptBootstrap(result, input.rememberDevice === 'on');
  }
  function handleForm(id, action, target) {
    var form = byId(id);
    if (!form) return;
    form.addEventListener('submit', async function (event) {
      event.preventDefault();
      if (busy.has(form)) return;
      busy.add(form);
      var button = form.querySelector('[type=submit]');
      if (button) button.disabled = true;
      message(target, '');
      try { await action(values(form), form); }
      catch (error) {
        message(target, error.message || '连接失败，请稍后重试。', true);
        if (error.status === 401 && target === 'account-message') {
          if (!await refresh() && lastSessionFailureStatus === 401) message('auth-message', messages.player_center_session_invalid, true);
        }
      } finally {
        if (document.body.classList.contains('signed-in')) form.querySelectorAll('input[type=password]').forEach(function (input) { input.value = ''; });
        if (button) button.disabled = false;
        busy.delete(form);
      }
    });
  }
  function emailProof(purpose, input) {
    var current = challenges[purpose];
    if (!current || current.email !== String(input.email || '').trim().toLowerCase()) throw new Error('请先为这个邮箱获取验证码。');
    return Object.assign({}, input, { challengeId: current.challengeId });
  }
  document.querySelectorAll('[data-auth-tab]').forEach(function (button) { button.addEventListener('click', function () { switchTab(button.dataset.authTab); }); });
  document.querySelectorAll('[data-send-code]').forEach(function (button) {
    button.addEventListener('click', async function () {
      var form = button.closest('form');
      var emailInput = form.elements.namedItem('email');
      if (!emailInput.reportValidity()) return;
      var purpose = button.dataset.sendCode;
      var target = purpose === 'bind-email' ? 'account-message' : 'auth-message';
      button.disabled = true;
      try {
        if (!mailAvailable) throw new Error('邮箱服务暂未启用，请联系管理员。');
        var email = emailInput.value.trim().toLowerCase();
        if (purpose === 'register' && !form.elements.namedItem('age14').reportValidity()) return;
        var data = await request('/api/account-email/code', { email: email, purpose: purpose, age14: form.elements.namedItem('age14')?.checked === true });
        challenges[purpose] = { email: email, challengeId: data.challengeId };
        message(target, '如该邮箱可用于本次操作，验证码邮件将送达。请检查收件箱和垃圾邮件。');
        var until = Date.now() + data.resendAfterSeconds * 1000;
        var timer = setInterval(function () {
          var left = Math.max(0, Math.ceil((until - Date.now()) / 1000));
          button.textContent = left ? left + ' 秒后重发' : '发送验证码';
          if (!left) { clearInterval(timer); button.disabled = false; }
        }, 1000);
      } catch (error) { message(target, error.message || '邮件发送失败，请重试。', true); button.disabled = false; }
    });
  });
  byId('confirm-age')?.addEventListener('click', async function () {
    this.disabled = true;
    try {
      await request('/api/player-center/account/age', { age14: true });
      const returnTo = new URLSearchParams(window.location.search).get('returnTo');
      if (!window.caorenDesktop && ['room', 'phase', 'skins', 'profile'].includes(returnTo)) {
        window.location.replace('/' + returnTo);
        return;
      }
      await refresh();
      message('account-message', '已确认，可以返回房间。');
    } catch (error) { this.disabled = false; message('account-message', error.message, true); }
  });
  async function refreshDevices() {
    var list = byId('device-list');
    if (!list) return;
    var result = await request('/api/player-center/devices');
    list.replaceChildren();
    if (!result.devices.length) list.textContent = '尚无记住的设备。';
    result.devices.forEach(function (device) {
      var row = document.createElement('p'), button = document.createElement('button');
      row.textContent = (device.current ? '本机' : '设备 ' + device.id.slice(-6)) + ' · 最近使用 ' +
        new Date(device.lastUsedAt).toLocaleString('zh-CN') + ' ';
      button.type = 'button'; button.textContent = '撤销此设备';
      button.addEventListener('click', async function () {
        button.disabled = true;
        try {
          var reply = await request('/api/player-center/devices/forget', { id: device.id });
          if (reply.signedOut) window.location.replace('/');
          else await refreshDevices();
        } catch (error) { message('account-message', error.message, true); button.disabled = false; }
      });
      row.append(button); list.append(row);
    });
  }
  byId('device-settings')?.addEventListener('toggle', function () {
    if (this.open) refreshDevices().catch(error => message('account-message', error.message, true));
  });
  handleForm('erase-account-form', async function (input) {
    await request('/api/player-center/account/erase', { password: input.password, confirm: input.confirm === 'on' });
    await window.caorenDesktop?.logoutDevice?.();
    window.location.replace('/');
  }, 'account-message');
  if (webLogin && !window.caorenDesktop && byId('game-login-tab')) {
    byId('game-login-tab').hidden = false;
    switchTab('game');
    const steamError = new URLSearchParams(window.location.search).get('steam_error');
    if (steamError) message('auth-message', steamError === 'account_disabled'
      ? messages.account_disabled : 'Steam 验证未完成，请重试或改用游戏码。', true);
    request('/api/steam-auth/capabilities').then(function (data) {
      byId('steam-login').hidden = !data.enabled;
    }).catch(function () { /* 游戏码登录仍可用。 */ });
    handleForm('game-login-form', async function (input, form) {
      var code = input.code.trim();
      if (!code) throw new Error('请输入游戏里收到的登录码。');
      var result = await request('/api/account-auth/game-login', { code: code });
      form.reset();
      await acceptBootstrap(result, false);
    }, 'auth-message');
  }
  handleForm('login-form', async function (input) { await authenticate(input); }, 'auth-message');
  handleForm('register-form', async function (input) {
    var result = await request('/api/account-auth/register', emailProof('register', Object.assign({}, input, { age14: input.age14 === 'on' })));
    delete challenges.register;
    if (typeof result.ready !== 'boolean') return refresh();

    // Registration was handled by the primary site. Never transfer its session.
    byId('register-form').reset();
    switchTab('login');
    byId('login-form').elements.namedItem('email').value = input.email;
    if (result.ready) {
      try { return await authenticate({ email: input.email, password: input.password }); }
      catch (_) { /* Retry login, not registration, after the account sync. */ }
    }
    message('auth-message', '注册成功。账号正在同步，请稍后用刚才的密码登录。');
  }, 'auth-message');
  handleForm('reset-form', async function (input, form) {
    var result = await request('/api/account-recovery/email', emailProof('reset-password', input));
    delete challenges['reset-password']; form.reset(); switchTab('login');
    byId('login-form').elements.namedItem('email').value = input.email || '';
    message('auth-message', '密码已重设，请使用邮箱和新密码登录。');
  }, 'auth-message');
  handleForm('change-password-form', async function (input, form) {
    if (input.newPassword !== input.confirmPassword) throw new Error(messages.password_confirmation_mismatch);
    var result = await request('/api/player-center/account/password', input);
    form.reset(); setSignedIn(result);
    message('account-message', '密码已修改，其他设备需要重新登录。');
  }, 'account-message');
  handleForm('bind-email-form', async function (input, form) {
    await request('/api/player-center/account/email', emailProof('bind-email', input));
    delete challenges['bind-email']; form.reset(); await refresh();
    message('account-message', '邮箱已验证并绑定。账号和原有游戏数据保持关联。');
  }, 'account-message');
  handleForm('bind-steam-form', async function (input, form) {
    await request('/api/player-center/account/steam', input); form.reset(); await refresh();
    message('account-message', 'CS 游戏身份已绑定，可以进入 CS 大厅参加比赛。');
  }, 'account-message');
  byId('logout').addEventListener('click', async function () {
    try {
      await request('/api/player-center/logout', {});
      if (window.caorenDesktop && typeof window.caorenDesktop.logoutDevice === 'function') {
        var result = await window.caorenDesktop.logoutDevice();
        if (!result || !result.ok) throw new Error('本机设备登录尚未清除，请重试退出。');
      }
      window.location.replace('/');
    } catch (error) { message(byId('portal-message') ? 'portal-message' : 'account-message', error.message, true); }
  });
  if (window.caorenDesktop && typeof window.caorenDesktop.loginPlayerCenter === 'function' && byId('remember-device-label')) byId('remember-device-label').hidden = false;
  request('/api/public/account-capabilities').then(function (data) {
    mailAvailable = data.emailRegistrationAvailable === true;
    accountChangesAvailable = data.accountChangesAvailable !== false;
    if (!accountChangesAvailable) {
      const recovery = document.querySelector('[data-auth-tab="reset-password"]');
      if (recovery) recovery.hidden = true;
      if (activeTab === 'reset-password') switchTab('login');
      for (const id of ['password-settings', 'email-settings', 'erase-account-form']) {
        if (byId(id)) byId(id).hidden = true;
      }
    }
    if (!mailAvailable) {
      if (!byId('mail-availability')) return;
      byId('mail-availability').textContent = '邮件服务暂不可用，已有账号仍可登录。';
      updateMailHint();
    }
  }).catch(function () { message('auth-message', '暂时无法读取服务状态，请稍后重试。', true); });
  if (document.body.dataset.page === 'profile' && window.caorenDesktop) {
    window.addEventListener('focus', () => {
      if (document.body.classList.contains('signed-in')) void refresh();
    });
  }
  refresh().then(async function (signedIn) {
    var bridge = window.caorenDesktop;
    if (signedIn || !bridge || typeof bridge.authenticatePlayerCenter !== 'function') return;
    try {
      var result = await bridge.authenticatePlayerCenter();
      if (result && result.ok && result.sessionBootstrapTicket) await acceptBootstrap(result, true);
    } catch (_) { /* The normal account login remains available. */ }
  });
})();
