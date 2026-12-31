(function () {
  function byId(id) { return document.getElementById(id); }
  function escapeHtml(value) {
    return String(value == null ? '' : value).replace(/[&<>"']/g, function (character) {
      return ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[character];
    });
  }
  function socket() {
    try {
      if (typeof ws !== 'undefined' && ws && ws.emit) return ws;
    } catch (_error) {}
    return window.__caotaiCupLobbySocket || window.__caotaiCupSocket || window.socket || null;
  }

  var latestServerStatus = null;
  var statusRequest = 0;
  var homeBusy = false;
  var quickPlay;

  function homeNotice() {
    var status = latestServerStatus;
    if (!status) return '暂时无法读取服务器状态，正在重试。';
    if (status.quickPlayOpen === false) return '首页直连未开放，参赛请从房间进入。';
    if (!(status.online ?? status.pluginReady)) return '服务器暂未就绪，请稍候。';
    if (!status.joinAllowed || status.casualJoinAllowed === false) return '普通服暂不可用，参赛请从房间进入。';
    return '';
  }

  function connectMessage(text) {
    if (byId('server-connect-message')) byId('server-connect-message').textContent = text;
  }

  function connectCommand() {
    if (quickPlay && homeNotice()) return '';
    var url = latestServerStatus?.connectUrl || '';
    var match = /^steam:\/\/connect\/([a-zA-Z0-9.:\[\]_-]+)\/?$/.exec(url);
    return match ? 'connect ' + match[1] : '';
  }

  function renderServerStatus() {
    var command = connectCommand();
    var buttons = [byId('v1333-connect-server-btn'), byId('v1333-lobby-connect-server-btn')];
    buttons.forEach(function (button) {
      if (button) button.disabled = homeBusy || !latestServerStatus?.joinAllowed || !command;
    });
    if (byId('copy-server-command')) byId('copy-server-command').disabled = homeBusy || !command;
    if (byId('server-connect-command')) byId('server-connect-command').textContent =
      command || (quickPlay ? '' : '暂无可用服务器地址');
    if (quickPlay) {
      var hint = homeNotice() || (command ? '只想玩一局？无需注册，直接进服。' : '服务器地址暂不可用。');
      var caption = quickPlay.querySelector('p');
      if (caption.textContent !== hint) caption.textContent = hint;
      if (!command) connectMessage('');
    }
  }

  async function refreshServerStatus(recheck = false) {
    if (homeBusy && !recheck) return;
    var request = ++statusRequest;
    var status = byId('v1333-server-status');
    var dot = byId('v1333-server-dot');
    try {
      var response = await fetch('/api/public/server-status', {
        credentials: 'same-origin', cache: 'no-store', signal: window.AbortSignal?.timeout?.(8000),
      });
      var result = await response.json();
      if (request !== statusRequest) return;
      if (!response.ok || !result?.success) throw new Error('status_unavailable');
      if (quickPlay && latestServerStatus?.connectUrl !== result.connectUrl) connectMessage('');
      latestServerStatus = result;
      if (status) status.textContent = result.pluginReady ? '服务器在线' : '服务器暂未就绪';
      if (dot) dot.classList.toggle('is-online', result.pluginReady === true);
    } catch (_error) {
      if (request !== statusRequest) return;
      latestServerStatus = null;
      if (status) status.textContent = '服务器状态读取失败';
      if (dot) dot.classList.remove('is-online');
    }
    renderServerStatus();
  }

  async function withCurrentServer(action) {
    // Only the public home page follows the casual-play switch. Match entries use their own gate.
    if (!quickPlay) return action();
    if (homeBusy || !connectCommand()) return;
    var address = latestServerStatus.connectUrl;
    homeBusy = true;
    renderServerStatus();
    connectMessage('正在确认直连状态…');
    try {
      await refreshServerStatus(true);
      if (!connectCommand()) return;
      if (latestServerStatus.connectUrl !== address) return connectMessage('服务器地址已变化，请核对后重试。');
      await action();
    } finally {
      homeBusy = false;
      renderServerStatus();
    }
  }

  async function connectServer() {
    if (!latestServerStatus?.joinAllowed || !/^steam:\/\/connect\/[a-zA-Z0-9.:\[\]_-]+\/?$/.test(latestServerStatus.connectUrl || '')) return connectMessage('连接地址暂不可用，请联系服主。');
    try {
      if (window.caorenDesktop?.connectGameServer) {
        connectMessage('正在准备进服。菜单资源需要更新时，会交给 Steam 自动下载。');
        var result = await window.caorenDesktop.connectGameServer(latestServerStatus.connectUrl);
        if (!result?.ok && result?.message) return connectMessage(result.message);
        if (!result?.ok) throw new Error('steam_launch_failed');
        connectMessage('已交给 Steam 启动。如没有进入游戏，请使用控制台连接命令。');
      } else {
        window.location.href = latestServerStatus.connectUrl;
        connectMessage('已请求打开 Steam；浏览器无法确认启动结果。如没有响应，请使用控制台连接命令。');
      }
    } catch (_) { connectMessage('Steam 启动失败，请确认已安装并启动 Steam，或在 CS2 控制台输入下方连接命令。'); }
  }

  function renderIdentityStatus(data) {
    var container = byId('identity-admin-list');
    if (!container) return;
    var memberships = Array.isArray(data.memberships) ? data.memberships : [];
    if (!memberships.length) {
      container.textContent = '当前没有玩家加入比赛。';
      return;
    }
    container.innerHTML = '<div class="identity-admin-table-wrap"><table class="identity-admin-table"><thead><tr>' +
      '<th>玩家</th><th>确认状态</th></tr></thead><tbody>' +
      memberships.map(function (member) {
        return '<tr><td>' + escapeHtml(member.nickname) + '</td><td>' +
          escapeHtml(member.confirmationState || 'unknown') + '</td></tr>';
      }).join('') + '</tbody></table></div>';
  }

  function refreshIdentityAdmin() { socket()?.emit('IDENTITY_ADMIN_ACTION', { action: 'GET_STATUS' }); }

  Object.assign(window, { refreshIdentityAdmin });

  async function copyServerCommand() {
    var command = connectCommand();
    if (!command) return connectMessage('暂无可复制的服务器地址。');
    try { await navigator.clipboard.writeText(command); connectMessage('连接命令已复制，请粘贴到 CS2 控制台。'); }
    catch (_) { connectMessage('请手动复制：' + command); }
  }

  function boot() {
    quickPlay = document.querySelector?.('.quick-play');
    byId('copy-server-command')?.addEventListener('click', () => withCurrentServer(copyServerCommand));
    [byId('v1333-connect-server-btn'), byId('v1333-lobby-connect-server-btn')].forEach(function (button) {
      button?.addEventListener('click', () => withCurrentServer(connectServer));
    });
    var loginSocket = socket();
    if (loginSocket?.on) {
      loginSocket.on('IDENTITY_ADMIN_ACTION', function (data) {
        if (data?.success && data.action === 'GET_STATUS') renderIdentityStatus(data);
      });
    }
    refreshServerStatus();
    setInterval(refreshServerStatus, 10_000);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();
