'use strict';

const byId = id => document.getElementById(id);
const roomApi = '/api/player-center/room';
const bindApi = '/api/player-center/steam-binding';
const historyApi = '/api/player-center/match/archive';
const phases = {
  Lobby: '候场房间', CaptainSelection: '选择队长', Roll: '队长掷点', PlayerDraft: '队长选人',
  MapBan: '选择地图', SidePick: '选择阵营', AbilityBan: '禁用异能', AbilityDraft: '选择异能',
  PreGameSetup: '赛前准备', LiveGame: '比赛进行中', MidGameQA: '中场',
  PostGameAccusation: '赛后指认', Scoreboard: '比赛结束',
};
const reasons = {
  steam_profile_in_room: '请先退出网页上的这场比赛，再重新验证 Steam。',
  match_server_unavailable: '比赛服暂未就绪，请稍后重试。', undercover_task_unread: '请先在比赛阶段查看并确认个人任务。',
  display_name_invalid: '请输入 1–32 个字符的有效昵称。', avatar_invalid: '头像未通过验证，请重新选择图片。',
  game_binding_required: '请先验证本场使用的 Steam 账号。', steam_identity_in_use: '这个 Steam 账号已绑定到其他草台杯账号。',
  match_steam_locked: '本场已经锁定 Steam 账号，请切回参赛账号。', blocked_for_session: '你已被移出本场，请联系主持人。',
  nickname_in_use: '房间内已有同名玩家，请调整昵称后重试。', room_changed: '房间已更新，请核对本场信息后重试。',
  room_phase_locked: '比赛已进入下一阶段，请查看最新状态。', match_not_waiting: '本场已开始，请等待下一场。',
  steam_binding_expired: '本次 Steam 验证已过期，请重新验证。', steam_binding_unavailable: 'Steam 验证暂不可用，请稍后重试。',
};
let room, server, bindings, busy = false, refreshing, requested = false, archiveRequest = 0;

// The web room only lists verified accounts. A desktop player may already have bound one.
let pendingFor;
async function desktopBindingPending(next, accounts) {
  if (accounts.steamIds.length || next.playerId) {
    pendingFor = undefined;
    return false;
  }
  if (pendingFor && pendingFor.identityId === next.identityId) return pendingFor.pending;
  const { profile } = await request('/api/player-center/me').catch(() => ({}));
  if (!profile) return false;
  const pending = profile.desktopPlayEnabled === true && profile.hasPendingDesktopBinding === true
    ? (profile.hasSteamBinding ? 'bound' : 'registered') : false;
  pendingFor = { identityId: next.identityId, pending };
  return pending;
}

function element(tag, label) {
  const node = document.createElement(tag);
  node.textContent = label;
  return node;
}
async function request(url, body) {
  const response = await fetch(url, { credentials: 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(10000),
    ...(body !== undefined && { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }) });
  if (response.status === 401) { location.replace('/login?next=room'); throw new Error('登录已失效。'); }
  const data = await response.json();
  if (response.status === 403 && data.error === 'age_confirmation_required') {
    location.replace('/profile?returnTo=room#age-confirmation');
    throw new Error('请先在个人资料页确认年龄。');
  }
  if (!response.ok || !data.success) throw new Error(reasons[data.error] || (data.pending ? '尚未完成 Steam 验证，可重新发起。' : '操作未完成，请稍后重试。'));
  return data;
}
function report(error) { byId('feedback').textContent = error.message || '连接失败，请重试。'; }

function renderAccountMark(profile, self) {
  const avatar = byId('room-account-avatar');
  const mark = byId('room-account-mark');
  const jpeg = profile.avatarJpeg || (profile.steamAvatarEnabled && self?.avatarJpeg);
  const src = profile.avatarLogo ? '/assets/brand-icon.png' : jpeg ? 'data:image/jpeg;base64,' + jpeg : '';
  if (src === (avatar.getAttribute('src') || '')) return;
  avatar.hidden = true;
  mark.hidden = false;
  if (!src) { avatar.removeAttribute('src'); return; }
  avatar.onload = () => {
    if (avatar.getAttribute('src') === src) { avatar.hidden = false; mark.hidden = true; }
  };
  avatar.onerror = () => { avatar.hidden = true; mark.hidden = false; };
  avatar.src = src;
}

let accountVersion = 0;
let historyRequest = 0;
function clearAccountView() {
  accountVersion++;
  historyRequest++;
  archiveRequest++;
  byId('history').open = false;
  byId('matches').replaceChildren();
  byId('archive').replaceChildren();
  byId('history-status').textContent = '';
  byId('profile-editor').open = false;
  byId('edit-profile').reset();
  byId('edit-profile').querySelector('button').disabled = false;
  byId('avatar-file').hidden = true;
  byId('profile-result').textContent = '';
  byId('steam').value = '';
}
function render() {
  if (!room) return;
  if (!byId('profile-editor').open) byId('nickname').value = room.profile.name;
  const state = room.state;
  const self = state.players[room.playerId];
  renderAccountMark(room.profile, self);
  const lobby = state.phase === 'Lobby';
  const mode = room.modes.find(item => item.id === (state.matchOptions.gameModeId || 'competitive'));
  const warmup = mode?.formal === false;
  const ids = bindings.steamIds;
  const select = byId('steam');
  const placeholder = ids.length ? '请选择本场账号' : bindings.pendingDesktop === 'registered'
    ? '已登记，待关联' : bindings.pendingDesktop ? '已在客户端绑定' : '尚未绑定 Steam 账号';
  const choice = room.selectedSteamId || (ids.includes(select.value) && select.value) || (ids.length === 1 ? ids[0] : '');
  if ([...select.options].map(o => o.value).join(',') !== ['', ...ids].join(',') || select.options[0]?.text !== placeholder) {
    select.replaceChildren(new Option(placeholder, ''), ...ids.map(id => new Option(id, id)));
  }
  select.value = choice;
  select.disabled = busy || !!self || !ids.length;
  byId('bind').hidden = !!self || !bindings.available;
  byId('bind').textContent = bindings.pendingDesktop ? '验证其他 Steam 账号' : '通过 Steam 验证新账号';
  byId('join').hidden = !!self || !lobby;
  byId('join').disabled = busy || !choice;
  byId('ready').hidden = !self || !lobby || warmup;
  byId('ready').disabled = busy;
  byId('leave').hidden = !self || !lobby;
  byId('leave').disabled = busy;
  if (byId('leave').hidden && byId('leave-confirmation').open) byId('leave-confirmation').close();
  byId('ready').setAttribute('aria-pressed', String(!!self?.lobbyReady));
  byId('ready').textContent = self?.lobbyReady ? '取消准备' : '准备';
  byId('ready').dataset.roomIcon = self?.lobbyReady ? 'waiting' : 'ready';
  byId('phase-link').hidden = !self || lobby;
  const roomHint = byId('room-next');
  let hint = '';
  if (state.phase === 'Scoreboard') hint = '本场已结束，请等待下一场。已归档的比赛可在下方「我的战绩和录像」查看。';
  else if (!self && !lobby) hint = '本场已经开始，请等待下一场。';
  else if (bindings.pendingDesktop === 'registered') hint = '已登记。等管理员开放直连，用同一 Steam 账号在客户端首页点「进入游戏」，进服一次后再参赛。';
  else if (bindings.pendingDesktop) hint = '已可在客户端参赛。要用网页参赛，请先从客户端进服一次。';
  else if (!ids.length) hint = bindings.available ? '请通过 Steam 官方验证选择参赛账号。' : '请到账户资料绑定参赛账号。';
  else if (self && lobby && warmup) hint = '等待管理员开始热身。';
  else if (!self) hint = choice ? '核对当前 Steam 账号，点「加入比赛」报名。' : '请选择本场使用的 Steam 账号。';
  else if (lobby) hint = self.lobbyReady ? '已准备，等房主开始分队。' : '你已加入，点「准备」告诉房主。';
  if (roomHint.textContent !== hint) roomHint.textContent = hint;
  roomHint.hidden = !hint;
  byId('stage').textContent = phases[state.phase] || '本场比赛';
  byId('mode').textContent = ({ competitive: '竞技', ability: '异能' })[mode?.id] || mode?.name || '本场比赛';
  const players = Object.values(state.players).filter(p => p.role === 'Player');
  byId('count').textContent = '· ' + players.length + ' 人';
  byId('roster').replaceChildren(...players.map(p => {
    const item = element('li', '');
    const avatar = document.createElement('img');
    avatar.width = avatar.height = 32;
    avatar.alt = '';
    avatar.src = p.avatarJpeg && !p.avatarLogo ? 'data:image/jpeg;base64,' + p.avatarJpeg : '/assets/brand-icon.png';
    item.append(avatar, element('strong', p.name + (p.playerId === room.playerId ? '（我）' : '')));
    const seatState = p.isOnline === false ? 'offline' : p.lobbyReady === 'forced' ? 'forced' : p.lobbyReady ? 'ready' : 'waiting';
    const label = { ready: '已准备', waiting: '未准备', offline: '已掉线', forced: '管理员已确认' };
    if (lobby && !warmup && seatState === 'ready') item.classList.add('is-ready');
    const status = element('span', warmup ? (p.isOnline === false ? '已掉线' : '已加入') : lobby ? label[seatState] : (p.rosterTeam ? p.rosterTeam + ' 队' : '待分队'));
    if (lobby && !warmup && (seatState === 'ready' || seatState === 'waiting')) status.dataset.roomIcon = seatState;
    item.append(status);
    return item;
  }));
  if (!players.length) byId('roster').append(element('li', '等待玩家加入'));
  const seat = state.matchRuntime?.readySeats?.find(s => s.seatId === room.playerId);
  const earlyConnection = state.formalServerEarlyConnection === true;
  const inGamePhase = (earlyConnection && ids.includes(room.selectedSteamId))
    || ['PreGameSetup', 'LiveGame', 'MidGameQA'].includes(state.phase);
  byId('connection').hidden = !self || !inGamePhase;
  const address = /^steam:\/\/connect\/([a-z\d.:[\]_-]+)\/?$/i.exec(server?.connectUrl || '')?.[1];
  const connect = byId('connect');
  const serverReady = !!server?.online && !!server.joinAllowed
    && (!earlyConnection || (server.matchId === state.matchId && state.formalServer?.matchId === state.matchId
      && state.formalServer.stage === 'ready'));
  connect.hidden = !inGamePhase || !address || !serverReady || !!seat?.connected;
  if (connect.hidden) connect.removeAttribute('href'); else connect.href = 'steam://connect/' + address;
  const canCopy = inGamePhase && !!address && (!earlyConnection || serverReady) && !seat?.connected;
  byId('copy').hidden = !canCopy;
  byId('command').hidden = !canCopy;
  byId('command').textContent = canCopy ? 'connect ' + address : '';
  byId('connected').textContent = seat?.connected ? '比赛服已确认：已进服。' : requested ? '等待比赛服确认。请核对 Steam 账号，或复制连接指令重试。' : !serverReady ? '等待比赛服就绪。' : '等待进服';
  byId('game-ready').hidden = state.phase !== 'PreGameSetup' || !seat?.connected || !seat.onExpectedSide || seat.confirmed;
  if (state.phase === 'PreGameSetup' && seat?.connected && !seat.onExpectedSide) byId('connected').textContent = '请回到游戏，加入分配给你的队伍。';
  if (byId('game-ready').hidden && byId('feedback').dataset.pending === 'ready') {
    byId('feedback').textContent = '';
    delete byId('feedback').dataset.pending;
  }
  for (const id of ['bind', 'game-ready']) byId(id).disabled = busy;
}
function refresh() {
  if (refreshing) return refreshing;
  refreshing = Promise.all([request(roomApi), request(bindApi), request('/api/public/server-status').catch(() => null)])
    .then(async ([next, accounts, status]) => {
      accounts.pendingDesktop = await desktopBindingPending(next, accounts);
      const changedAccount = room && room.identityId !== next.identityId;
      const sameSession = room && !changedAccount && room.state.sessionId === next.state.sessionId;
      const sameMatch = sameSession && room.state.matchId === next.state.matchId;
      if (changedAccount) clearAccountView();
      if (room && (!sameMatch || room.playerId !== next.playerId)) {
        requested = false;
        leavingSeat = undefined;
        if (leaveDialog.open) leaveDialog.close();
        if (!sameMatch || next.playerId || byId('feedback').dataset.pending !== 'left') {
          byId('feedback').textContent = '';
          delete byId('feedback').dataset.pending;
        }
      }
      const leavingLobby = sameSession && room.state.phase === 'Lobby' && next.state.phase !== 'Lobby';
      room = next; bindings = accounts; server = status;
      if (leavingLobby && room.playerId && !document.hidden) location.assign('/phase');
      byId('sync').textContent = '';
      render();
    }).catch(() => { byId('sync').textContent = '房间状态读取失败，正在重新连接。'; })
    .finally(() => { refreshing = undefined; });
  return refreshing;
}
async function act(fn) {
  if (busy) return;
  busy = true; render();
  byId('feedback').textContent = '';
  delete byId('feedback').dataset.pending;
  try { await fn(); }
  catch (error) { report(error); }
  finally {
    if (refreshing) await refreshing;
    await refresh(); busy = false; render();
  }
}
function roomAction(action, values = {}) {
  return request(roomApi + '/action', { sessionId: room.state.sessionId, phase: room.state.phase, steamId: room.selectedSteamId, action, ...values });
}
let leavingSeat;
const leaveDialog = byId('leave-confirmation');
byId('leave').onclick = () => {
  if (busy || !room?.playerId || room.state.phase !== 'Lobby') return;
  leavingSeat = { sessionId: room.state.sessionId, matchId: room.state.matchId, playerId: room.playerId };
  leaveDialog.showModal();
};
byId('stay').onclick = () => leaveDialog.close();
byId('confirm-leave').onclick = () => {
  const seat = leavingSeat;
  leavingSeat = undefined;
  leaveDialog.close();
  if (seat) void act(async () => {
    await request(roomApi + '/leave', seat);
    if (seat.sessionId !== room.state.sessionId || seat.matchId !== room.state.matchId || seat.playerId !== room.playerId) return;
    byId('feedback').dataset.pending = 'left';
    byId('feedback').textContent = '已退出本场。';
  });
};
byId('steam').onchange = render;
byId('join').onclick = () => act(() => request(roomApi + '/join', { as: 'player', sessionId: room.state.sessionId, steamId: byId('steam').value }));
byId('ready').onclick = () => act(() => roomAction('ready', { ready: !room.state.players[room.playerId].lobbyReady }));
byId('game-ready').onclick = () => act(async () => {
  await roomAction('game-ready');
  byId('feedback').dataset.pending = 'ready';
  byId('feedback').textContent = '已提交，等待比赛服确认。';
});
byId('connect').onclick = () => { requested = true; render(); };
byId('copy').onclick = async () => {
  try { await navigator.clipboard.writeText(byId('command').textContent); byId('feedback').textContent = '连接指令已复制。'; }
  catch { byId('command').hidden = false; byId('feedback').textContent = '请手动复制上方连接指令。'; }
};
byId('bind').onclick = () => act(async () => {
  const result = await request(bindApi + '/start', { mode: 'browser' });
  sessionStorage.setItem('cup-room-steam-flow', result.flowId);
  location.assign(result.authUrl);
});

byId('avatar-mode').onchange = () => { byId('avatar-file').hidden = byId('avatar-mode').value !== 'custom'; };
byId('edit-profile').onsubmit = async event => {
  event.preventDefault();
  const button = event.currentTarget.querySelector('button');
  if (button.disabled || !room) return;
  button.disabled = true;
  const version = accountVersion;
  try {
    const data = { name: byId('nickname').value };
    const mode = byId('avatar-mode').value;
    if (mode) data.avatarMode = mode;
    if (mode === 'custom') {
      const file = byId('avatar-file').files[0];
      if (!file || !['image/jpeg', 'image/png', 'image/webp'].includes(file.type) || file.size > 8 * 1024 * 1024)
        throw new Error('请选择 8 MB 以内的 JPG、PNG 或 WebP 图片。');
      const bitmap = await createImageBitmap(file);
      try {
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = 128;
        const side = Math.min(bitmap.width, bitmap.height);
        const ctx = canvas.getContext('2d');
        ctx.fillStyle = '#262626'; ctx.fillRect(0, 0, 128, 128);
        ctx.drawImage(bitmap, (bitmap.width - side) / 2, (bitmap.height - side) / 2, side, side, 0, 0, 128, 128);
        data.avatarJpeg = canvas.toDataURL('image/jpeg', .74).split(',')[1];
      } finally { bitmap.close(); }
    }
    if (version !== accountVersion) return;
    const saved = await request(roomApi + '/profile', data);
    if (version !== accountVersion) return;
    const sync = saved.gameProfileSync;
    byId('profile-result').textContent = '资料已保存。'
      + (sync?.nickname ? '昵称在候场更新，正式对局中等本局结束。' : '')
      + (sync?.avatarSyncPending ? '服内头像暂未同步。' : sync?.avatar ? '头像在下次进服时生效。' : '');
    byId('avatar-mode').value = ''; byId('avatar-file').value = ''; byId('avatar-file').hidden = true;
    await refresh();
  } catch (error) {
    if (version === accountVersion) byId('profile-result').textContent = error.message;
  } finally {
    if (version === accountVersion) button.disabled = false;
  }
};
function score(match) { return (match.mapName || '未记录地图') + ' · ' + (match.scoreA ?? '—') + ' 比 ' + (match.scoreB ?? '—'); }
async function showArchive(match) {
  const sequence = ++archiveRequest;
  const box = byId('archive');
  box.replaceChildren();
  try {
    const url = historyApi + '/' + encodeURIComponent(match.matchId);
    const data = await request(url);
    if (sequence !== archiveRequest) return;
    box.append(element('h3', score(data)));
    for (const p of data.players) box.append(element('p', p.team + ' 队 · ' + p.name + ' · 击杀 / 死亡 / 助攻 ' +
      [p.stats?.kills, p.stats?.deaths, p.stats?.assists].map(v => v ?? '—').join(' / ')));
    data.demos.forEach((file, i) => {
      const link = element('a', '下载录像 ' + (i + 1)); link.className = 'action';
      link.href = url + '/demo/' + encodeURIComponent(file); link.download = file; box.append(link);
    });
  } catch (error) { if (sequence === archiveRequest) box.textContent = error.message; }
}
byId('history').ontoggle = async () => {
  const sequence = ++historyRequest;
  if (!byId('history').open) return;
  try {
    const data = await request(historyApi);
    if (sequence !== historyRequest) return;
    byId('history-status').textContent = data.matches.length ? '' : '暂无比赛记录';
    byId('matches').replaceChildren(...data.matches.map(match => {
      const item = document.createElement('li');
      const button = element('button', new Date(match.archivedAt).toLocaleDateString('zh-CN') + ' · ' + score(match));
      button.onclick = () => showArchive(match); item.append(button); return item;
    }));
  } catch (error) {
    if (sequence === historyRequest) byId('history-status').textContent = error.message;
  }
};
async function start() {
  const flowId = sessionStorage.getItem('cup-room-steam-flow');
  if (flowId) {
    try { await request(bindApi + '/complete', { flowId }); byId('feedback').textContent = 'Steam 账号已绑定。'; }
    catch (error) { report(error); }
    sessionStorage.removeItem('cup-room-steam-flow');
  }
  await refresh();
  if (location.hash === '#connection' && !byId('connection').hidden) byId('connection').scrollIntoView();
  window.addEventListener('focus', () => { pendingFor = undefined; void refresh(); });
  setInterval(() => { if (!document.hidden && !busy) void refresh(); }, 3500);
}
void start();
