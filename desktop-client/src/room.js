'use strict';

const desktop = window.caorenDesktop;
const byId = id => document.getElementById(id);
const labels = {
  Lobby: '等待参赛者准备', CaptainSelection: '选择队长', Roll: '决定先选顺序',
  PlayerDraft: '队长选人', MapBan: '选择地图', SidePick: '选边',
  AbilityBan: '禁用异能', AbilityDraft: '选择异能', PreGameSetup: '等待进服与确认',
  LiveGame: '比赛进行中', MidGameQA: '比赛进行中', PostGameAccusation: '赛后指认', Scoreboard: '比赛结束',
};
const errors = {
  server_status_unavailable: '暂时查不到服务器状态，请稍后重试。',
  quick_play_closed: '管理员尚未开放直接进入游戏的权限。',
  quick_play_changed: '另一位管理员已更改设置，已刷新当前状态。',
  quick_play_save_failed: '直连设置未保存，请重试。',
  server_offline: '服务器还没开，请稍后再试。',
  server_changed: '服务器地址或直连设置变了，请再点一次「进入游戏」。',
  casual_unavailable: '普通服暂未开放。要参加比赛，请从房间进入。',
  game_connect_url_invalid: '服务器地址不可用，请联系服主。',
  game_dns_failed: '没能解析服务器地址，请检查网络后重试。',
  steam_not_installed: '请先安装 Steam。',
  steam_not_signed_in: '请打开 Steam 并登录想使用的账号。',
  steam_detection_failed: '暂时无法读取当前 Steam 登录状态。',
  steam_binding_unavailable: 'Steam 绑定暂不可用，请稍后重试。',
  steam_binding_expired: '这次授权已超时，请重新绑定。',
  steam_identity_in_use: '这个 Steam 账号已绑定其他草台杯账号，请用原账号登录。',
  nickname_in_use: '房间里有人使用相同昵称，请刷新后重试。',
  blocked_for_session: '你已被移出本场，暂时无法重新加入。',
  account_unavailable: '账号状态已变化，请重新登录。',
  age_confirmation_required: '请先到「账户资料」确认年龄。',
  player_seat_required: '还没确认你已进服，请用参赛账号加入指定队伍。',
  steam_id_invalid: '无法识别这个账号，请重新登录 Steam。',
  desktop_required: '请用桌面客户端重新登录。',
  match_started: '本场已经开始，请等待下一场。',
  game_binding_required: '请先绑定当前 Steam 账号。',
  match_steam_locked: '请切回加入本场时使用的 Steam 账号。',
  cs2_perfect_world_running: '当前开着国服 CS2，请退出游戏后再点连接。',
  cs2_launch_changed: '准备期间 CS2 已启动，请再点一次进服。',
  cs2_start_timeout: 'CS2 启动还没完成。游戏打开后可以重试。',
  steam_launch_failed: '无法打开 CS2。请重试，或复制连接指令。',
  room_not_ready: '当前不能开始。请检查参赛者准备状态和模式要求。',
  force_ready_preview_changed: '房间名单或准备状态变了，请重新确认。',
  match_not_waiting: '本场已开始，管理员可以处理补位。',
  room_changed: '本场房间已更新，请重试。',
  room_phase_locked: '当前阶段暂不能执行此操作。',
  match_leave_unavailable: '暂时无法退出本场，请稍后重试。',
  admin_required: '请先以管理员身份进入房间。',
  server_response_unavailable: '服务器暂时没有返回房间信息。',
  match_server_unavailable: '比赛服暂不可用，请检查开服状态后重试。',
  match_mode_unavailable: '模式已切换或暂不可用，请重新选择。',
  mode_busy: '上一条操作正在等待游戏服确认。',
  undercover_task_unread: '请先在当前阶段确认你的卧底任务。',
};

let room;
let account;
let inRoom = false;
let viewEpoch = 0;
let roomEpoch = 0;
let resumeSeats = false;
let entryRole = 'room';
let server;
let quickAccess;
let quickRevision = -1;
let switchingAccess = false;
let steam;
let steamCheck = 0;
let bindings;
let legacyRoomSnapshot = false;
let bindingFlow;
let bindingInProgress = false;
let keySteamId;
let profileSteamId, homeProfileNotice;
let menuSteam;
let accountSteamCheck = 0;
let scope = 'room';
let forceToken;
let leaveSeat;
let autoJoinMatch;
let pendingJoin = false;
let receivedGameConnection = false;
let requestedConnectionAt;
let updating = false;
let busy = false;
let modeListSignature;
let uploadAvatar;
let avatarMode;
let avatarEdited = false;
let previewRevision = 0;
let uploadRevision = 0;
let steamSyncBusy = false;
let steamSyncPending = false;
let lastSteamUpload;
let retrySteamUploadAt = 0;

function feedback(value, source = '') {
  const notice = byId('feedback');
  notice.textContent = value;
  notice.dataset.source = source;
  publishPlayerAction();
}
function playerAction() {
  if (!inRoom || byId('match-action').hidden || !room?.playerId) return null;
  const button = !byId('game-ready').hidden ? byId('game-ready') : byId('match-action').querySelector('.primary:not([hidden])');
  return { id: button?.id, label: button?.textContent, disabled: !!button?.disabled || busy,
    matchId: room.state.matchId, playerId: room.playerId, message: byId('feedback').textContent };
}
function publishPlayerAction() { desktop.showPlayerAction(playerAction()); }
desktop.onPlayerAction(request => {
  const current = playerAction();
  if (request && current?.id && !current.disabled && request.id === current.id &&
      request.label === current.label && request.matchId === current.matchId && request.playerId === current.playerId) {
    byId(current.id).click();
  } else publishPlayerAction();
});
function directWarmup(mode) {
  return mode?.formal === false && mode.id !== 'duel';
}

function modeLabel(mode) {
  if (mode?.id === 'competitive' && mode.name === 'Competitive') return '竞技';
  return mode?.name;
}
function setVisible(id, value) { byId(id).hidden = !value; }
function textElement(tag, text, className) {
  const node = document.createElement(tag);
  node.textContent = text;
  if (className) node.className = className;
  return node;
}

// Rebuild the bulletin using display-only markup in the privileged local room.
function bulletinContent(html, origin) {
  const template = document.createElement('template');
  template.innerHTML = html;
  const allowed = new Set('a b blockquote br code div em h2 h3 hr i li ol p pre s span strong u ul'.split(' '));
  for (const element of Array.from(template.content.querySelectorAll('*'))) {
    if (element.namespaceURI !== 'http://www.w3.org/1999/xhtml' || !allowed.has(element.localName)) {
      element.remove();
      continue;
    }
    const href = element.getAttribute('href');
    for (const attr of Array.from(element.attributes)) element.removeAttribute(attr.name);
    if (element.localName !== 'a' || !href) continue;
    try {
      const url = new URL(href, origin);
      if (['http:', 'https:'].includes(url.protocol)) {
        element.href = url.href;
        element.target = '_blank';
        element.rel = 'noopener noreferrer';
      }
    } catch { /* A malformed link still displays its text. */ }
  }
  return template.content;
}

let bulletinRevision;
let readingBulletin = false;
async function refreshBulletin() {
  if (readingBulletin) return;
  readingBulletin = true;
  try {
    const { body, origin } = await desktop.roomRequest('announcement');
    if (!body?.success || !body.announcement) return;
    const { enabled, title, html } = body.announcement;
    const revision = JSON.stringify([enabled, title, html]);
    if (revision === bulletinRevision) return;
    bulletinRevision = revision;
    const visible = enabled === true && typeof html === 'string' && html.trim().length > 0;
    byId('announcement-title').textContent = title || '大厅公告';
    byId('announcement-body').replaceChildren(...(visible ? [bulletinContent(html, origin)] : []));
    setVisible('room-announcement', visible);
  } catch { /* Keep the last published bulletin during a temporary connection failure. */ }
  finally { readingBulletin = false; }
}
const cupLogo = 'brand-icon.png';
const jpegSource = jpeg => 'data:image/jpeg;base64,' + jpeg;
function avatarSource(profile, steamSource) {
  if (profile?.avatarLogo) return cupLogo;
  if (profile?.avatarJpeg) return jpegSource(profile.avatarJpeg);
  return profile?.steamAvatarEnabled && steamSource || cupLogo;
}
function playerAvatar(source) {
  const avatar = document.createElement('img');
  avatar.className = 'avatar';
  avatar.alt = '';
  avatar.onerror = () => { avatar.onerror = null; avatar.src = cupLogo; };
  avatar.src = source;
  return avatar;
}

let displayedAvatarKey;
function renderAccountAvatar(profile) {
  const source = profile && avatarSource(profile, steam?.avatarSrc);
  if (displayedAvatarKey === source) return;
  displayedAvatarKey = source;
  const holder = byId('account-avatar');
  holder.replaceChildren(...(source ? [playerAvatar(source)] : []));
  holder.hidden = !profile;
  setVisible('guest-icon', !profile);
}

function seatCard(player, self, warmup) {
  const seat = document.createElement('article');
  const name = String(player.name || '玩家');
  seat.className = 'seat';
  seat.classList.toggle('seat-self', self);
  const currentSeat = self && steam?.ok && room.selectedSteamId === steam.steamId;
  const portrait = playerAvatar(currentSeat ? avatarSource(room.profile, steam.avatarSrc) : avatarSource(player));
  if (player.playerId && account) {
    portrait.tabIndex = 0;
    portrait.title = '查看个人统计';
    portrait.onclick = () => window.CupRecords?.profile(player.playerId);
    portrait.onkeydown = e => { if (e.key === 'Enter') portrait.click(); };
  }
  seat.append(portrait);
  const identity = textElement('div', '', 'seat-name');
  const displayName = textElement('strong', name);
  displayName.title = name;
  identity.append(displayName);
  if (self) identity.append(textElement('small', '你', 'seat-indicator'));
  seat.append(identity);
  const seatState = room?.state?.matchRuntime?.readySeats?.find(item => item.seatId === player.playerId);
  let status = player.lobbyReady === 'forced' ? 'forced' : player.lobbyReady ? 'ready' : 'waiting';
  if (room?.state?.phase !== 'Lobby' || warmup) status = 'joined';
  if (player.isOnline === false) status = 'offline';
  if (seatState?.connected) {
    status = seatState.confirmed ? 'confirmed' : 'arrived';
    if (!seatState.onExpectedSide) status = 'switchTeam';
  }
  const statusText = { joined: '已加入', confirmed: '已确认', arrived: '已进服', switchTeam: '请换边', offline: '已掉线', forced: '管理员已确认', ready: '已准备', waiting: '未准备' };
  seat.dataset.state = status;
  const statusLabel = textElement('small', statusText[status], 'seat-status icon-text');
  if (status === 'ready' || status === 'waiting') statusLabel.dataset.roomIcon = status;
  identity.append(statusLabel);
  return seat;
}

function displayRosters(state, players, localPlayer, warmup) {
  const root = byId('rosters');
  root.replaceChildren();
  const hasTeams = state?.phase !== 'Lobby' && players.some(player => player.rosterTeam);
  root.classList.toggle('teams', hasTeams);
  if (!players.length) {
    root.append(textElement('p', '还没有参赛玩家。', 'empty'));
    return;
  }
  const groups = hasTeams
    ? [['A 队', players.filter(player => player.rosterTeam === 'A')],
      ['B 队', players.filter(player => player.rosterTeam === 'B')],
      ['待选', players.filter(player => !player.rosterTeam)]]
    : [['', players]];
  for (const [label, list] of groups) {
    if (!list.length) continue;
    const group = textElement('div', '', label === '待选' ? 'team team-waiting' : 'team');
    if (label) group.append(textElement('h3', label, 'group-title'));
    const roster = textElement('div', '', 'group');
    roster.append(...list.map(player => seatCard(player, player === localPlayer, warmup)));
    group.append(roster);
    root.append(group);
  }
}

function render() {
  const state = room?.state;
  const players = Object.values(state?.players ?? {});
  const me = room?.playerId ? state?.players?.[room.playerId] : undefined;
  const participants = players.filter(player => player.role === 'Player');
  const activeSteamBound = steam?.ok && isBound(steam.steamId);
  const profilePending = isPending(steam?.steamId);
  renderBindingMenu();
  if (byId('keybinds-dialog').open && keySteamId) showKeySync(keySteamId);
  const waiting = state?.phase === 'Lobby';
  const canMatch = !!me && me.role === 'Player' && room.selectedSteamId === steam?.steamId;
  const forHost = scope !== 'player' && room?.hosting === true;
  const selectedModeId = state?.matchOptions?.gameModeId;
  window.CaorenAtlas?.checkBindings(inRoom && canMatch ? selectedModeId : null, steam?.steamId);
  const currentMode = room?.modes?.find(mode => mode.id === selectedModeId);
  const warmup = directWarmup(currentMode);
  document.body.classList.toggle('at-home', !inRoom);
  setVisible('phase', inRoom);
  setVisible('quick-play', !inRoom);
  renderQuickAccess();
  setVisible('enter-room', !inRoom);
  setVisible('enter-host', !inRoom && account?.ageConfirmed !== false && account?.canHost === true);
  byId('tutorial-start').textContent = inRoom ? '下一步怎么做？' : '开始教程';
  byId('rules').textContent = inRoom ? '赛前指引' : '使用指引';
  byId('entry-label').textContent = account?.ageConfirmed === false ? '确认年龄' : account?.canHost ? '玩家身份' : account ? '进入房间' : '登录 / 注册';
  renderAccountAvatar(room?.profile ?? account);
  setVisible('room-floor', inRoom);
  byId('rules').classList.toggle('is-new', !!account?.guidePending);
  byId('phase').textContent = waiting ? (modeLabel(currentMode) || '比赛') + '候场'
    : labels[state?.phase] || state?.phase || '比赛房间';
  const activity = inRoom ? globalThis.caorenRoomTutorial?.serverActivityGuide(server, selectedModeId) : null;
  const activityGuide = byId('server-activity-guide');
  activityGuide.textContent = activity?.title ?? '';
  activityGuide.dataset.modeId = activity?.modeId ?? '';
  setVisible('server-activity-guide', !!activity);
  setVisible('roster', !!state);
  const changeMode = forHost && waiting && !!room?.modes?.length;
  setVisible('mode-edit', changeMode);
  if (changeMode) {
    const select = byId('mode-choice');
    const signature = JSON.stringify(room.modes);
    if (signature !== modeListSignature) {
      select.replaceChildren(...room.modes.map(mode => {
        const option = textElement('option', modeLabel(mode));
        option.value = mode.id;
        option.disabled = !mode.available;
        return option;
      }));
      modeListSignature = signature;
    }
    if (!busy) select.value = selectedModeId || '';
    select.disabled = busy;
  }
  const settings = byId('entertainment-settings');
  const canOpenPresets = changeMode && currentMode?.available && !state?.matchOptions?.entertainmentRecovery &&
    ['random', 'chaos'].includes(selectedModeId);
  setVisible('room-presets', !!canOpenPresets);
  byId('room-presets').disabled = busy;
  byId('room-presets').onclick = () => {
    if (canOpenPresets && !busy && room?.hosting && scope !== 'player' && room.state.sessionId === state.sessionId &&
        room.state.phase === 'Lobby' && room.state.matchOptions.gameModeId === selectedModeId) {
      void desktop.openRoomPage('host', 'presets');
    }
  };
  settings.inert = busy;
  window.CaorenSettings?.sync(settings, changeMode && currentMode?.available ? selectedModeId : null,
    state?.matchOptions?.gameModeCvarOverrides, async (cvarOverrides, reset = false) => {
      if (busy || !room?.hosting || room.state.sessionId !== state.sessionId ||
          room.state.matchOptions.entertainmentVersion !== state.matchOptions.entertainmentVersion ||
          room.state.phase !== 'Lobby' || room.state.matchOptions.gameModeId !== selectedModeId) return;
      settings.inert = true;
      byId('mode-choice').disabled = true;
      byId('start').disabled = true;
      const saved = await act('action', {
        action: reset ? 'reset-mode-settings' : 'configure-mode', modeId: selectedModeId,
        cvarOverrides, settingsVersion: state.matchOptions.entertainmentVersion,
      });
      if (saved && room?.state.sessionId === state.sessionId && room.state.matchOptions.gameModeId === selectedModeId)
        feedback(reset ? '已恢复本模式的服主配置。' : '玩法设置已保存。');
      render();
    }, [state?.sessionId, room?.identityId], state?.matchOptions?.entertainmentVersion, state?.matchOptions?.entertainmentRecovery);
  const sides = { CT: '防守方（CT）', T: '进攻方（T）' };
  const firstSide = state?.selectedSide;
  const otherSide = firstSide === 'CT' ? 'T' : 'CT';
  const expectedSide = state?.phase === 'PreGameSetup' && sides[firstSide] && ['A', 'B'].includes(me?.rosterTeam)
    ? sides[me.rosterTeam === 'A' ? firstSide : otherSide] : null;
  const matchDetails = state && !waiting ? [
    modeLabel(currentMode), state.selectedMap || server?.mapName,
    expectedSide ? '你是' + expectedSide : (state.phase === 'PreGameSetup' && sides[firstSide] && 'A 队 ' + firstSide + ' · B 队 ' + otherSide),
  ].filter(Boolean).join('　·　') : '';
  byId('match-details').textContent = matchDetails;
  setVisible('match-details', !!matchDetails);
  const readyCount = participants.filter(player => player.lobbyReady).length;
  byId('ready-count').textContent = String(readyCount);
  byId('roster-total').textContent = `/ ${participants.length} 人`;
  const readinessMeter = byId('lobby-readiness-meter');
  readinessMeter.setAttribute('aria-valuemax', String(Math.max(1, participants.length)));
  readinessMeter.setAttribute('aria-valuenow', String(readyCount));
  if (readinessMeter.childElementCount !== participants.length) {
    readinessMeter.replaceChildren(...participants.map(() => document.createElement('span')));
  }
  Array.from(readinessMeter.children).forEach((segment, index) => segment.classList.toggle('filled', index < readyCount));
  setVisible('lobby-readiness', waiting && !warmup && participants.length > 0);
  displayRosters(state, participants, me, warmup);

  let title = '';
  let description = '';
  let action = '';
  if (!room && inRoom && account) {
    title = '正在进入房间…';
  } else if (!room) {
    title = '登录草台杯账号';
    action = '登录或注册';
  } else if (bindingFlow) {
    title = '请在 Steam 网页确认授权';
    description = '授权完成后回到客户端，绑定成功就能进房。';
  } else if (!steam) {
    title = '正在检测 Steam 账户…';
  } else if (!steam.ok) {
    title = '请登录 Steam';
    description = errors[steam?.reason] || '在 Steam 登录想使用的账号后，重新检测。';
    action = '重新检测';
  } else if (profilePending) {
    title = 'Steam 账号已登记';
    description = '等管理员开放直连，用当前 Steam 账号在首页点「进入游戏」。进服一次，关联原资料后再参赛。';
    action = '返回首页';
  } else if (!activeSteamBound) {
    title = '绑定当前 Steam 账号';
    description = '要用别的账号，请先在 Steam 里切换。';
    action = '绑定此账号';
  } else if (me && !canMatch && me.role === 'Player') {
    title = '请切回本场已登记的 Steam';
    description = '切回该账号后可以继续准备或重新连接。';
    action = '重新检测';
  }
  setVisible('onboarding', !!title);
  byId('onboarding-title').textContent = title;
  const showSteamAccount = !!room && !bindingFlow && steam?.ok && !activeSteamBound;
  setVisible('steam-account', showSteamAccount);
  byId('steam-name').textContent = showSteamAccount ? steam.personaName || steam.steamId : '';
  const avatar = byId('steam-avatar');
  const src = showSteamAccount && steam.avatarSrc;
  if (src && avatar.getAttribute('src') !== src) {
    setVisible('steam-avatar', true);
    setVisible('steam-avatar-placeholder', false);
    avatar.src = src;
  } else if (!src) {
    avatar.removeAttribute('src');
    setVisible('steam-avatar', false);
    setVisible('steam-avatar-placeholder', true);
  }
  byId('onboarding-text').textContent = description;
  byId('onboarding-action').textContent = action;
  byId('onboarding-action').disabled = bindingInProgress;
  setVisible('onboarding-action', !!action);
  setVisible('controls', !!room && activeSteamBound);
  const canLeave = inRoom && waiting && me?.role === 'Player';
  setVisible('match-action', inRoom && !!room && (activeSteamBound || canLeave));
  setVisible('profile', !!account);
  setVisible('skins', !!account);
  byId('account').textContent = account ? '账户资料' : '登录或注册';
  setVisible('history', !!account);
  window.CupRecords?.session(account?.identityId, steam?.steamId, waiting || !inRoom, bindings?.profileSteamIds);
  setVisible('join-player', entryRole !== 'host' && !!waiting && !me && activeSteamBound);
  setVisible('join-host', room?.canHost && !room?.hosting && activeSteamBound);
  setVisible('host-view', room?.canHost);
  setVisible('updates', !!account);
  setVisible('player-view', !!me);
  byId('player-view').disabled = !me;
  setVisible('ready', waiting && !warmup && canMatch && activeSteamBound);
  setVisible('leave-player', canLeave);
  byId('leave-player').disabled = busy;
  const readyButton = byId('ready');
  readyButton.title = me?.lobbyReady ? '暂时离开时可以取消准备，仍保留名额。' : '确认你可以参加这场比赛。';
  readyButton.textContent = me?.lobbyReady ? '取消准备' : '准备';
  readyButton.setAttribute('aria-pressed', String(!!me?.lobbyReady));
  setVisible('force', waiting && !warmup && forHost && readyCount < participants.length);
  setVisible('start', waiting && forHost);
  byId('start').textContent = warmup ? '开始热身' : '开始分队';
  byId('start').disabled = busy || !currentMode?.available || !!state?.matchOptions?.entertainmentRecovery ||
    (!warmup && (!participants.length || readyCount < participants.length));
  setVisible('phase-page', !!state && !waiting && (forHost || !!me));
  const nextLabel = { roll: '去掷点', draft: '去选人', map: '去选地图', side: '去选边',
    'ability-ban': '去禁用职业', 'ability-draft': '去选职业' };
  byId('phase-page').textContent = forHost ? '管理比赛'
    : nextLabel[room?.actionReminder?.split(':')[0]] || (state?.phase === 'Scoreboard' ? '查看结果' : '打开比赛页面');
  const canOpenServer = state?.formalServerCanOpen ?? (state?.phase === 'PreGameSetup' && !!state.formalServerAvailable &&
    (!state.formalServer || state.formalServer.stage === 'error'));
  setVisible('open-server', forHost && canOpenServer);
  const earlyConnection = state?.formalServerEarlyConnection === true;
  const mayJoin = canMatch && (earlyConnection ? activeSteamBound : ['PreGameSetup', 'LiveGame', 'MidGameQA'].includes(state?.phase));
  const seat = state?.matchRuntime?.readySeats?.find(value => value.seatId === me?.playerId);
  setVisible('game-ready', canMatch && state?.phase === 'PreGameSetup' && !!seat?.connected && !!seat.onExpectedSide && !seat.confirmed);
  if (byId('feedback').dataset.source === 'confirm' && (state?.phase !== 'PreGameSetup' || seat?.confirmed || !seat?.connected)) feedback('');
  if (seat?.connected) {
    if (byId('feedback').dataset.source === 'connect') feedback('');
    receivedGameConnection = true;
    pendingJoin = false;
  }
  const serverReady = !!server?.online && !!server?.joinAllowed
    && (!earlyConnection || (server.matchId === state.matchId && state.formalServer?.matchId === state.matchId
      && state.formalServer.stage === 'ready'));
  setVisible('connect', mayJoin && serverReady && !seat?.connected);
  byId('connect').disabled = pendingJoin;
  byId('connect').textContent = receivedGameConnection || requestedConnectionAt ? '重新连接' : '进入 CS2';
  setVisible('copy-connect', mayJoin && (!earlyConnection || serverReady) && !!server?.connectUrl && !seat?.connected);
  setVisible('auto-join-label', canMatch && !!state && state.phase !== 'Scoreboard' && !serverReady);
  byId('auto-join').checked = !!state?.matchId && autoJoinMatch === state.matchId;

  if (inRoom && me?.role === 'Player') {
    if (room.actionReminder) desktop.remindMatchAction(state.matchId, room.actionReminder);
    if (mayJoin && serverReady && !seat?.connected && !receivedGameConnection &&
        !pendingJoin && autoJoinMatch !== state.matchId) desktop.remindMatchAction(state.matchId, 'join-server');
  }

  const items = me?.gameRole === 'Undercover' ? Object.values(me.taskGrid ?? {}) : [];
  setVisible('tasks', items.length > 0);
  byId('task-list').replaceChildren(...items.map(item => textElement('li', item.description || item.title || '未命名任务')));
  document.dispatchEvent(new CustomEvent('caoren-tutorial-state', { detail: {
    account: !!account,
    quickAccess,
    inRoom,
    steamBound: activeSteamBound && (!me || canMatch || me.role !== 'Player'),
    canJoin: !byId('join-player').hidden,
    canReady: !byId('ready').hidden && !me?.lobbyReady,
    canContinue: inRoom && !byId('phase-page').hidden,
    canConnect: !byId('connect').hidden,
    canConfirmGameReady: !byId('game-ready').hidden,
    connected: seat ? !!seat.connected : receivedGameConnection,
    loading: inRoom && (!room || !steam),
    agePending: account?.ageConfirmed === false,
    phase: state?.phase,
    isHost: forHost,
    isPlayer: canMatch,
    isReady: !!me?.lobbyReady,
    waitingFor: participants.length - readyCount,
    directWarmup: warmup,
    canStart: !byId('start').hidden && !byId('start').disabled,
    canOpenServer: !byId('open-server').hidden,
    needsSide: state?.phase === 'PreGameSetup' && seat?.connected && !seat.onExpectedSide,
    expectedSide,
    bindingFlow: !!bindingFlow,
    profilePending,
    needsSteam: !!steam && !steam.ok,
    switched: !!me && me.role === 'Player' && !canMatch && activeSteamBound,
    pendingJoin,
    canHost: !!account?.canHost,
    reminder: room?.actionReminder,
    hasTasks: items.length > 0,
  } }));
  publishPlayerAction();
}

let lastKeySync;
let syncIssue;

// Older sites may expose only steamIds. Desktop binding is not proof of ownership.
function bindingSnapshot(data) {
  const steamIds = data.boundSteamIds ?? data.steamIds ?? [];
  const verified = data.verifiedSteamIds ?? steamIds;
  return {
    steamIds,
    profileSteamIds: data.profileSteamIds ?? verified,
    linkedSteamIds: data.linkedSteamIds ?? verified,
    pendingProfileSteamId: data.pendingProfileSteamId,
  };
}

function isPending(id) {
  return !!id && bindings?.pendingProfileSteamId === id;
}

function isBound(id) {
  return !isPending(id) && !!bindings?.steamIds.includes(id);
}

function canSync(id) {
  return !!account && !!id && !!bindings?.profileSteamIds.includes(id);
}

const pendingText = '已登记。等管理员开放直连，点首页「进入游戏」，进服一次后再参赛。';
function showKeySync(steamId) {
  const switched = steam?.ok && steam.steamId !== steamId;
  let note = '绑定上方的 Steam 账号，游戏里也能显示技能键。';
  if (!account) note = '登录并绑定 Steam 后，游戏里也能显示技能键。';
  else if (switched) note = 'Steam 账号已切换，请重新打开游戏键位。';
  else if (canSync(steamId)) {
    note = syncIssue?.steamId === steamId ? syncIssue.message
      : '下次从客户端启动 CS2 时生效。游戏中输入 /rbkeys 查看。';
  } else if (isPending(steamId)) note = pendingText;
  else if (isBound(steamId)) note = '当前服务器暂不支持同步技能键。';
  byId('key-sync-note').textContent = note;
  setVisible('key-sync-profile', !!account && !switched && !isBound(steamId) && !isPending(steamId));
}
byId('key-sync-profile').onclick = () => bindCurrent(keySteamId, text => { byId('key-sync-note').textContent = text; });
document.addEventListener?.('caoren-keys-loaded', event => {
  keySteamId = event.detail.steamId;
  showKeySync(keySteamId);
});
byId('keybinds-dialog').addEventListener('close', () => {
  keySteamId = undefined;
  byId('key-sync-note').textContent = '';
  setVisible('key-sync-profile', false);
});

async function syncSkillKeys(active) {
  if (!active?.ok || !canSync(active.steamId)) return;
  const payload = { steamId: active.steamId, keys: active.skillKeys ?? null };
  const signature = JSON.stringify(payload);
  if (payload.keys === null && lastKeySync?.steamId !== active.steamId) return;
  if (lastKeySync?.signature === signature && Date.now() - lastKeySync.at < 20000) return;
  try {
    const result = await desktop.roomRequest('skillKeys', payload);
    if (steam !== active) return;
    if (result.body.success) {
      syncIssue = undefined;
      lastKeySync = payload.keys === null ? undefined : { signature, steamId: active.steamId, at: Date.now() };
    } else {
      syncIssue = { steamId: active.steamId, message: '技能键尚未同步，稍后会自动重试。' };
    }
  } catch {
    if (steam === active) syncIssue = { steamId: active.steamId, message: '连接中断，稍后会自动重试。' };
  }
  if (byId('keybinds-dialog').open && steam === active && keySteamId) showKeySync(keySteamId);
}

async function updateSteam() {
  const request = ++steamCheck;
  const epoch = viewEpoch;
  let result;
  const preview = byId('profile-dialog').open && avatarMode === 'steam';
  const wantsAvatar = preview || (room?.profile ?? account)?.steamAvatarEnabled;
  try { result = await desktop.inspectSteam(wantsAvatar ? bindings?.profileSteamIds : undefined); }
  catch { result = { ok: false, reason: 'steam_detection_failed' }; }
  if (epoch !== viewEpoch || request !== steamCheck) return;
  if (wantsAvatar && result.ok && steam?.steamId === result.steamId && canSync(result.steamId)
      && !result.avatarSrc && steam.avatarSrc) result = { ...result, avatarSrc: steam.avatarSrc };
  const avatarChanged = steam?.avatarSrc !== result.avatarSrc;
  if (steam?.steamId !== result.steamId) {
    lastKeySync = syncIssue = lastSteamUpload = undefined;
    retrySteamUploadAt = 0;
  }
  steam = result;
  menuSteam = steam;
  void syncSkillKeys(result);
  render();
  if ((avatarChanged || preview) && avatarMode === 'steam' && byId('profile-dialog').open) {
    void drawProfileAvatar();
    profileSteamId = result.steamId;
    const needsBinding = result.ok && !canSync(result.steamId);
    setVisible('profile-verify', needsBinding && !isBound(profileSteamId) && !isPending(profileSteamId));
    if (avatarEdited) {
      byId('profile-save').disabled = !result.ok || needsBinding || !result.avatarSrc;
      if (!result.ok) profileMessage(errors[result.reason] || errors.steam_detection_failed);
      else if (needsBinding) profileMessage(isPending(profileSteamId) ? pendingText
        : isBound(profileSteamId) ? '当前服务器暂不支持同步头像。'
        : '绑定 ' + (result.personaName || profileSteamId) + ' 后就能使用这个头像。');
      else profileMessage(result.avatarSrc ? '' : '暂时没读到头像。稍后点「使用 Steam 头像」重试。');
    }
  }
  void syncSteamAvatar();
  return result;
}
byId('steam-avatar').onerror = () => {
  setVisible('steam-avatar', false);
  setVisible('steam-avatar-placeholder', true);
};

function resetIdentity() {
  steamCheck++;
  accountSteamCheck++;
  account = bindings = bindingFlow = menuSteam = steam = undefined;
  syncIssue = lastKeySync = lastSteamUpload = undefined;
  retrySteamUploadAt = 0;
  clearHistoryView();
  if (homeProfileNotice && byId('entry-message').textContent === homeProfileNotice) byId('entry-message').textContent = '';
  homeProfileNotice = undefined;
  if (byId('profile-dialog').open) byId('profile-dialog').close();
  if (byId('keybinds-dialog').open) byId('keybinds-dialog').close();
}

let retryAccount = false;
const accountRetryMessage = '暂时无法读取账号状态，正在重试。';
function setAccountRetry(retry) {
  retryAccount = retry;
  const message = byId('entry-message');
  if (retry && !message.textContent) message.textContent = accountRetryMessage;
  if (!retry && message.textContent === accountRetryMessage) message.textContent = '';
}

let refreshQueued = false;
async function refresh() {
  if (updating) { refreshQueued = true; return; }
  updating = true;
  const epoch = viewEpoch;
  try {
    if (!inRoom) {
      const result = await desktop.roomRequest('account').catch(() => null);
      if (epoch !== viewEpoch) return;
      if (!result?.body?.success && result?.status !== 401) {
        setAccountRetry(true);
        return;
      }
      setAccountRetry(false);
      if (result.body.success) {
        const changed = account?.identityId !== result.body.identityId;
        if (changed) resetIdentity();
        const couldSync = canSync(steam?.steamId);
        account = result.body;
        if (Array.isArray(account.boundSteamIds)) {
          bindings = bindingSnapshot(account);
        } else if (changed || !bindings) {
          bindings = undefined;
          const reply = await desktop.roomRequest('bindings');
          if (epoch !== viewEpoch || account?.identityId !== result.body.identityId) return;
          bindings = reply.body.success ? bindingSnapshot(reply.body) : undefined;
        }
        if (changed || !steam || couldSync !== canSync(steam?.steamId) ||
            (account.steamAvatarEnabled && !steam.avatarSrc && canSync(steam.steamId))) void updateSteam();
        void syncSteamAvatar();
        if (bindingFlow && !bindingInProgress) await finishBinding();
      } else if (result.status === 401 && account) {
        resetIdentity();
      }
      render();
      return;
    }
    const requests = ['room', 'server', ...(legacyRoomSnapshot ? ['bindings', 'membership'] : [])];
    const [roomReply, serverReply, ...previousServerReads] = await Promise.all(
      requests.map(route => desktop.roomRequest(route)));
    if (epoch !== viewEpoch) return;
    if (roomReply.status === 401 || (roomReply.body.identityId && roomReply.body.identityId !== account?.identityId)) {
      resetIdentity();
      leaveRoomView();
      return;
    }
    if (!roomReply.body.success && roomReply.status !== 401) {
      feedback('暂时无法读取房间，正在重试。', 'refresh');
      return;
    }
    const boundSteamIds = roomReply.body.boundSteamIds;
    legacyRoomSnapshot = !Array.isArray(boundSteamIds);
    let joined, nextBindings;
    if (legacyRoomSnapshot) {
      const [bindingReply, membership] = previousServerReads.length ? previousServerReads :
        await Promise.all(['bindings', 'membership'].map(route => desktop.roomRequest(route)));
      if (epoch !== viewEpoch) return;
      joined = membership.body.success ? membership.body.joined : undefined;
      nextBindings = bindingReply.body.success ? bindingSnapshot(bindingReply.body) : undefined;
    } else {
      nextBindings = bindingSnapshot(roomReply.body);
    }
    if (byId('feedback').dataset.source === 'refresh') feedback('');
    const changedRoom = room?.state.sessionId !== roomReply.body.state?.sessionId ||
      room?.state.matchId !== roomReply.body.state?.matchId;
    if (changedRoom) {
      roomEpoch++;
      if (pendingJoin && requestedConnectionAt === undefined) desktop.cancelGameConnection();
      pendingJoin = false;
      receivedGameConnection = false;
      requestedConnectionAt = undefined;
      autoJoinMatch = undefined;
    }
    const previousRoom = room;
    room = roomReply.body;
    if (changedRoom || previousRoom?.state?.phase !== room.state?.phase) {
      closeRoomConfirmations();
      feedback('');
    }
    // A restored roster entry can outlive the account's actual match membership.
    if (room && joined === false) room.playerId = undefined;
    if (previousRoom?.playerId !== room.playerId || previousRoom?.selectedSteamId !== room.selectedSteamId) {
      autoJoinMatch = undefined;
      if (room.playerId) feedback('');
    }
    if (previousRoom?.playerId && !room.playerId) void desktop.openRoomPage('close-player');
    if (previousRoom?.hosting && !room.hosting) void desktop.openRoomPage('close-host');
    const couldSync = canSync(steam?.steamId);
    bindings = nextBindings;
    if (couldSync !== canSync(steam?.steamId)) void updateSteam();
    else void syncSteamAvatar();
    server = serverReply.body.success ? serverReply.body : undefined;
    if (bindingFlow && room && !busy) await finishBinding();
    if (pendingJoin && Date.now() - requestedConnectionAt > 25_000) {
      pendingJoin = false;
      feedback('暂未检测到入服，可以重试或复制连接指令。');
    }
    render();
    await openEntryViews();
    if (autoJoinMatch && autoJoinMatch === room?.state.matchId && !byId('connect').hidden && !pendingJoin) {
      autoJoinMatch = undefined;
      void connect();
    }
  } catch {
    if (epoch === viewEpoch) feedback('连接草台杯失败，正在重试。', 'refresh');
  } finally {
    updating = false;
    if (refreshQueued) {
      refreshQueued = false;
      void refresh();
    }
  }
}

// Self-hosted sites without direct binding may still require the Steam authorization flow.
async function finishBinding() {
  const flow = bindingFlow;
  if (Date.now() > flow.expiresAt) {
    bindingFlow = undefined;
    return feedback(errors.steam_binding_expired);
  }
  const result = await desktop.roomRequest('bindComplete', { flowId: flow.flowId });
  if (bindingFlow !== flow || result.status === 202) return;
  bindingFlow = undefined;
  if (!result.body.success) return feedback(errors[result.body.error] || 'Steam 绑定失败，请重试。');
  bindings = undefined;
  refreshQueued = true;
}

async function act(operation, body) {
  if (busy || !room || !steam?.ok) return;
  const epoch = roomEpoch;
  let result;
  busy = true;
  try {
    const reply = await desktop.roomRequest(operation, {
      steamId: steam.steamId, sessionId: room.state.sessionId, ...body,
    });
    if (epoch !== roomEpoch) return;
    if (!reply.body.success) {
      const fallback = operation === 'join' ? '暂时没能加入，请核对 Steam 账号后重试。'
        : '房间没有确认这次操作，请查看最新状态后重试。';
      feedback(reply.body.error === 'mode_failed' ? reply.body.message || fallback : errors[reply.body.error] || fallback);
      return;
    }
    result = reply.body;
  } catch {
    if (epoch === roomEpoch) feedback('请求失败，请稍后重试。');
  } finally {
    busy = false;
    await refresh();
  }
  // Refresh itself can move us to another room before a follow-up action.
  if (epoch === roomEpoch) return result;
}

async function connect() {
  if (pendingJoin || !server?.connectUrl || byId('connect').hidden) return;
  const epoch = roomEpoch;
  const sameRoom = () => epoch === roomEpoch;
  pendingJoin = true;
  requestedConnectionAt = undefined;
  feedback('正在准备进服。菜单资源需要更新时，会交给 Steam 下载。', 'connect');
  render();
  try {
    const result = await desktop.connectGameServer(server.connectUrl, room.selectedSteamId, account?.identityId);
    if (!sameRoom()) return;
    if (result.ok) {
      requestedConnectionAt = Date.now();
      void updateSteam();
      if (pendingJoin || result.keyNotice) feedback(result.keyNotice || '', result.keyNotice ? 'keys' : 'connect');
      return;
    }
    pendingJoin = false;
    if (result.reason !== 'game_connect_cancelled') feedback(result.message || errors[result.reason] || '连接请求失败，请重试。');
  } catch {
    if (!sameRoom()) return;
    pendingJoin = false;
    feedback('无法连接，试试复制控制台指令。');
  }
  render();
}

function selectView(view) {
  scope = view;
  const ids = { room: 'home', host: 'host-view', player: 'player-view' };
  for (const id of Object.values(ids)) byId(id).removeAttribute('aria-current');
  byId(ids[view]).setAttribute('aria-current', 'page');
  render();
}

function closeRoomConfirmations() {
  forceToken = leaveSeat = undefined;
  for (const id of ['force-dialog', 'leave-dialog']) {
    const dialog = byId(id);
    if (dialog.open) dialog.close();
  }
}

function leaveRoomView(closeWindows = true) {
  roomEpoch++;
  closeRoomConfirmations();
  resetQuickHelp();
  if (pendingJoin && requestedConnectionAt === undefined) desktop.cancelGameConnection();
  if (byId('profile-dialog').open) byId('profile-dialog').close();
  viewEpoch++;
  inRoom = false;
  byId('entry-message').textContent = '';
  room = undefined;
  server = undefined;
  resumeSeats = false;
  entryRole = 'room';
  bindingFlow = undefined;
  autoJoinMatch = undefined;
  pendingJoin = false;
  receivedGameConnection = false;
  requestedConnectionAt = undefined;
  if (closeWindows) void desktop.openRoomPage('close-roles');
  selectView('room');
}
async function openBothViews() {
  const epoch = roomEpoch;
  await desktop.openRoomPage('phase');
  if (epoch !== roomEpoch) return;
  await desktop.openRoomPage('host', 'overview');
}
async function openEntryViews() {
  if (!resumeSeats || !room || busy) return;
  if (entryRole === 'room') {
    resumeSeats = false;
    if (room.canHost && room.hosting && room.playerId) await openBothViews();
    return;
  }
  if (!room.canHost) {
    if (account) account.canHost = false;
    leaveRoomView();
    byId('entry-message').textContent = '管理员权限已变更，请重新选择身份。';
    return;
  }
  if (!steam?.ok || !isBound(steam.steamId)) return;
  const epoch = viewEpoch;
  resumeSeats = false;
  // Even a restored admin seat must match the currently bound Steam account.
  if (!await act('join', { as: 'admin' }) || epoch !== viewEpoch) return;
  if (entryRole === 'host') {
    leaveRoomView(false);
    await desktop.openRoomPage('host-only', 'overview');
  } else if (room.playerId) {
    await openBothViews();
  } else {
    await desktop.openRoomPage('host-with-room', 'overview');
  }
}
byId('home').onclick = () => {
  if (inRoom) leaveRoomView();
  void refresh();
};
function lockEntry(locked) {
  for (const id of ['quick-play', 'enter-room', 'enter-host']) byId(id).disabled = locked;
}

let quickHelpTimer;
let quickAttempt = 0;
function renderQuickAccess() {
  const admin = !inRoom && account?.canHost === true && account.ageConfirmed !== false;
  const toggle = byId('quick-switch');
  toggle.hidden = !admin;
  toggle.disabled = switchingAccess || !Number.isSafeInteger(quickAccess?.revision);
  toggle.setAttribute('aria-checked', String(quickAccess?.open === true));
  byId('quick-play').setAttribute('aria-disabled', String(!quickAccess?.available));
  if (!admin) {
    byId('quick-admin-message').hidden = true;
    byId('quick-admin-message').textContent = '';
  }
}

function receiveQuickAccess(next) {
  if (Number.isSafeInteger(next?.revision)) {
    if (next.revision < quickRevision) return;
    if (next.revision !== quickRevision && !switchingAccess) byId('quick-admin-message').hidden = true;
    quickRevision = next.revision;
  }
  if (quickAccess?.open === next?.open && quickAccess?.revision === next?.revision &&
      quickAccess?.available === next?.available && quickAccess?.online === next?.online && quickAccess !== undefined) return;
  quickAccess = next;
  if (inRoom) return;
  if (!next?.available) {
    const copying = !byId('quick-copy').hidden;
    setVisible('quick-copy', false);
    if (copying) {
      resetQuickHelp();
      byId('entry-message').textContent = '';
    }
  } else if ([errors.quick_play_closed, errors.server_offline, errors.casual_unavailable, errors.server_status_unavailable]
    .includes(byId('entry-message').textContent)) {
    byId('entry-message').textContent = '';
  }
  render();
}

byId('quick-switch').onclick = async () => {
  if (switchingAccess || inRoom || !account?.canHost || !Number.isSafeInteger(quickAccess?.revision)) return;
  const identityId = account.identityId;
  const open = !quickAccess.open;
  const notice = byId('quick-admin-message');
  notice.hidden = false;
  notice.textContent = '正在保存…';
  switchingAccess = true;
  renderQuickAccess();
  try {
    const { body, status } = await desktop.roomRequest('setQuickPlay', { identityId, open, revision: quickAccess.revision });
    if (identityId !== account?.identityId || inRoom) return;
    if ((body.success || status === 409) && Number.isSafeInteger(body.quickPlayRevision)) {
      if (body.quickPlayRevision > quickRevision) {
        receiveQuickAccess({ open: body.quickPlayOpen, revision: body.quickPlayRevision });
      }
      notice.textContent = body.success && quickRevision === body.quickPlayRevision
        ? (open ? '已开放首页直连。' : '已关闭首页直连。') : errors.quick_play_changed;
    } else {
      notice.textContent = errors[body.error] || errors.quick_play_save_failed;
      if (status === 401 || status === 403) void refresh();
    }
  } catch {
    notice.textContent = '未收到保存结果，请检查开关状态后重试。';
  } finally {
    switchingAccess = false;
    renderQuickAccess();
  }
};

function resetQuickHelp() {
  clearTimeout(quickHelpTimer);
  quickAttempt++;
  setVisible('quick-copy', false);
}

async function checkQuickPlay(copy) {
  const attempt = quickAttempt;
  const message = byId('entry-message');
  try {
    const target = await (copy ? desktop.copyCasualCommand() : desktop.casualTarget());
    if (attempt !== quickAttempt || inRoom) return;
    if (!target.ok) {
      setVisible('quick-copy', false);
      message.textContent = errors[target.reason] || errors.server_status_unavailable;
    } else if (copy) {
      message.textContent = '已复制。在 CS2 控制台粘贴，按回车连接。';
    } else {
      // Anonymous players have no match seat. An online server does not prove this player joined.
      message.textContent = '还在主菜单？自动连接可能失败了。请复制指令，在 CS2 控制台粘贴后按回车。';
    }
  } catch {
    if (attempt === quickAttempt) message.textContent = copy ? '复制失败，请重试。' : errors.server_status_unavailable;
  }
}

byId('quick-copy').onclick = async () => {
  const button = byId('quick-copy');
  if (inRoom || button.hidden || button.disabled) return;
  clearTimeout(quickHelpTimer);
  quickAttempt++;
  button.disabled = true;
  try { await checkQuickPlay(true); }
  finally { button.disabled = false; }
};

byId('quick-play').onclick = async () => {
  const button = byId('quick-play');
  if (inRoom || button.disabled) return;
  resetQuickHelp();
  const attempt = quickAttempt;
  const message = byId('entry-message');
  lockEntry(true);
  button.textContent = quickAccess?.available ? '正在连接…' : '正在确认…';
  message.textContent = quickAccess?.available
    ? '正在检查服务器和工坊资源，请保持 Steam 开启。' : '正在确认是否开放直连…';
  try {
    const result = await desktop.connectCasualGame(account?.identityId);
    if (attempt !== quickAttempt || inRoom) return;
    if (result.ok) {
      message.textContent = result.keyNotice || '已请求 Steam 连接。没进服？可复制指令手动连接。';
      setVisible('quick-copy', true);
      quickHelpTimer = setTimeout(() => checkQuickPlay(false), 25_000);
    } else if (result.reason === 'match_steam_locked') {
      message.textContent = 'Steam 账号变了，请确认后再点「进入游戏」。';
    } else if (result.reason === 'steam_launch_failed') {
      message.textContent = '连接失败，请确认 Steam 正在运行，也可以复制指令手动连接。';
      setVisible('quick-copy', true);
    } else {
      message.textContent = result.message || errors[result.reason] || '连接失败，请重试。';
      setVisible('quick-copy', result.reason === 'cs2_start_timeout');
    }
  } catch {
    if (attempt === quickAttempt) message.textContent = '连接失败，请重试。';
  } finally {
    button.textContent = '进入游戏';
    lockEntry(false);
  }
};

async function enterRoom(role) {
  if (byId('enter-room').disabled || inRoom) return;
  resetQuickHelp();
  byId('entry-message').textContent = '';
  if (!account) return desktop.openRoomPage('login');
  if (account.ageConfirmed === false) return desktop.openRoomPage('account');
  lockEntry(true);
  try {
    const visit = await desktop.roomRequest('visit', {});
    if (!visit.body.success) {
      if (visit.status === 401) { resetIdentity(); render(); return desktop.openRoomPage('login'); }
      throw new Error('visit failed');
    }
    account.guidePending = visit.body.guidePending;
    viewEpoch++;
    inRoom = true;
    entryRole = role;
    scope = role;
    resumeSeats = true;
    render();
    await Promise.all([updateSteam(), refresh()]);
  } catch { byId('entry-message').textContent = '暂时无法进入房间，请重试。'; }
  finally { lockEntry(false); }
}
byId('enter-room').onclick = () => enterRoom(account?.canHost ? 'player' : 'room');
byId('enter-host').onclick = () => enterRoom('host');
desktop.onRoomHome(() => {
  void refresh();
});
byId('room-menu').addEventListener('click', event => {
  if (event.target.closest('button')) byId('room-menu').hidePopover();
});
function renderBindingMenu() {
  const id = menuSteam?.steamId;
  const name = byId('account-steam-name');
  const number = byId('account-steam-id');
  name.textContent = !menuSteam ? '正在检测…' : menuSteam.ok
    ? menuSteam.personaName || id : errors[menuSteam.reason] || errors.steam_detection_failed;
  number.textContent = id || '';
  number.hidden = !id || !menuSteam.personaName;
  const status = byId('account-bind-status');
  status.hidden = !account;
  status.textContent = '';
  if (bindingFlow) status.textContent = '请在 Steam 网页确认授权。';
  else if (bindingInProgress) status.textContent = '正在绑定…';
  else if (isPending(id)) status.textContent = pendingText;
  else if (isBound(id)) {
    status.textContent = bindings.linkedSteamIds.includes(id)
      ? '已绑定 · 已关联游戏资料' : '已绑定，进服后自动关联原资料。';
  }
  const action = byId('account-bind');
  action.hidden = !account || !menuSteam || !!bindingFlow || isPending(id) || isBound(id);
  action.disabled = bindingInProgress;
  action.textContent = id ? '绑定此账号' : '重新检测';
}

byId('account-menu').addEventListener('toggle', async event => {
  if (event.newState !== 'open') return;
  menuSteam = undefined;
  renderBindingMenu();
  const check = ++accountSteamCheck;
  if (account) {
    await refresh();
    if (check === accountSteamCheck && account) await updateSteam();
    return;
  }
  let current;
  try { current = await desktop.inspectSteam(); }
  catch { current = { ok: false, reason: 'steam_detection_failed' }; }
  if (check !== accountSteamCheck) return;
  menuSteam = current;
  renderBindingMenu();
});
byId('account-bind').onclick = () => menuSteam?.ok
  ? bindCurrent(menuSteam.steamId, text => { byId('account-bind-status').textContent = text; })
  : updateSteam();
byId('account-menu').addEventListener('click', event => {
  const button = event.target.closest('button');
  if (button && button.id !== 'account-bind') byId('account-menu').hidePopover();
});
byId('host-view').onclick = () => {
  if (entryRole === 'player' && room?.hosting) return desktop.openRoomPage('host-with-room', 'overview');
  selectView('host');
  if (room?.hosting) desktop.openRoomPage('host', 'overview');
  else if (!byId('join-host').hidden) byId('join-host').focus();
};
byId('updates').onclick = () => desktop.openRoomPage('updates');
const versionMessage = value => { byId('version-status').textContent = value; };
async function checkClientVersion() {
  const check = byId('about-check');
  const download = byId('about-download');
  if (check.disabled) return;
  check.disabled = true;
  download.hidden = true;
  byId('site-version').textContent = '—';
  versionMessage('正在读取本站安装包信息…');
  try {
    const current = await desktop.appVersion();
    byId('current-version').textContent = current;
    const { status, body } = await desktop.roomRequest('installer');
    if (status !== 200) return versionMessage('本站暂未提供客户端版本信息。');
    if (body.downloadAvailable !== true) return versionMessage('本站暂未提供安装包。');
    download.hidden = false;
    download.textContent = '下载本站安装包';
    const validVersion = /^\d{1,5}\.\d{1,5}\.\d{1,5}$/;
    if (typeof body.version !== 'string' || !validVersion.test(body.version)) return versionMessage('本站未标注安装包版本。');
    byId('site-version').textContent = body.version;
    if (!validVersion.test(current)) return versionMessage('');
    const installed = current.split('.').map(Number);
    const differences = body.version.split('.').map((part, i) => Number(part) - installed[i]);
    const comparison = differences.find(value => value !== 0) ?? 0;
    if (comparison > 0) download.textContent = '下载新版';
    versionMessage(comparison > 0 ? '本站有新版可下载。' : comparison === 0 ? '当前已经是本站推荐版本。' : '当前版本比本站推荐版本更新。');
  } catch { versionMessage('暂时无法检查更新，请重试。'); }
  finally { check.disabled = false; }
}
byId('source-info').onclick = () => byId('source-dialog').showModal();
byId('source-close').onclick = () => byId('source-dialog').close();
byId('about').onclick = () => {
  byId('about-dialog').showModal();
  void checkClientVersion();
};
byId('about-close').onclick = () => byId('about-dialog').close();
byId('about-check').onclick = checkClientVersion;
byId('about-download').onclick = async () => {
  try { await desktop.openInstaller(); }
  catch { versionMessage('无法打开下载链接，请通过本站网页下载。'); }
};
byId('player-view').onclick = () => desktop.openRoomPage('phase');
byId('account').onclick = () => desktop.openRoomPage(account ? 'account' : 'login');
async function openGuide() {
  const mode = inRoom ? room?.state?.matchOptions?.gameModeId : undefined;
  if (!await desktop.openRoomPage('rules', mode) || !account?.guidePending) return;
  const currentAccount = account;
  const visit = await desktop.roomRequest('visit', { readGuide: true }).catch(() => null);
  if (visit?.body.success && account?.identityId === currentAccount.identityId) {
    account.guidePending = visit.body.guidePending;
    render();
  }
}
byId('rules').onclick = openGuide;
byId('server-activity-guide').onclick = event => {
  if (event.currentTarget.dataset.modeId) void desktop.openRoomPage('rules', event.currentTarget.dataset.modeId);
};
desktop.onRoomGuide(openGuide);
byId('skins').onclick = () => desktop.openRoomPage('skins');
const historyMatches = byId('history-matches');
const historyResult = byId('history-result');
const historyMessage = value => { byId('history-status').textContent = value; };
const demoTransfers = new Map();
let historyRequest = 0;
byId('history-close').onclick = () => byId('history-dialog').close();
function clearHistoryView() {
  window.CupRecords?.session();
  historyRequest++;
  demoTransfers.clear();
  historyMatches.replaceChildren();
  historyResult.replaceChildren();
  byId('history-dialog').close();
}
function scoreLabel(match) {
  return `${match.mapName || '地图未记录'} · ${match.scoreA ?? '—'} 比 ${match.scoreB ?? '—'}`;
}
function demoRow(matchId, file, index, missing = false) {
  const key = matchId + '/' + file;
  const row = textElement('div', '', 'demo-download');
  const label = '下载录像 ' + (index + 1);
  const button = textElement('button', label, 'icon-text');
  button.type = 'button';
  button.dataset.roomIcon = 'download';
  const message = textElement('p', '', 'demo-status');
  message.setAttribute('role', 'status');
  let completedId;
  function offerRetry() {
    completedId = undefined;
    demoTransfers.delete(key);
    message.textContent = '找不到已下载的文件，可重新下载。';
    button.textContent = '重试：' + label;
    button.dataset.roomIcon = 'download';
  }
  async function showTransfer(transfer) {
    button.disabled = true;
    message.textContent = '等待保存或下载完成…';
    const result = await transfer;
    if (result.status === 'completed') {
      completedId = result.id;
      message.textContent = '已下载：' + result.filename;
      button.textContent = '打开文件位置';
      delete button.dataset.roomIcon;
    } else if (result.status === 'cancelled') {
      message.textContent = '已取消下载。';
      button.textContent = label;
    } else {
      message.textContent = '下载失败，请重试。';
      button.textContent = '重试：' + label;
    }
    button.disabled = false;
  }
  button.onclick = async () => {
    if (completedId) {
      button.disabled = true;
      try { if (await desktop.revealDemo(completedId)) return; }
      catch { /* The saved file may no longer be accessible. */ }
      finally { button.disabled = false; }
      offerRetry();
      return;
    }
    const transfer = desktop.downloadDemo(matchId, file).catch(() => ({ status: 'failed' }));
    demoTransfers.set(key, transfer);
    void transfer.then(result => {
      if (result.status !== 'completed' && demoTransfers.get(key) === transfer) demoTransfers.delete(key);
    });
    await showTransfer(transfer);
  };
  if (missing) offerRetry();
  const previous = demoTransfers.get(key);
  if (previous) void showTransfer(previous);
  row.append(button, message);
  return row;
}
async function showArchive(match) {
  const request = ++historyRequest;
  historyResult.replaceChildren();
  setVisible('history-result', false);
  historyMessage('正在读取比赛详情…');
  try {
    const { body } = await desktop.roomRequest('archive', { matchId: match.matchId });
    if (request !== historyRequest) return;
    if (!body.success) return historyMessage('暂时无法读取这场比赛。');
    historyMessage('');
    const stats = textElement('ul', '');
    for (const player of body.players) {
      const seat = `${player.team} 队 · ${player.name}`;
      if (body.personalStatsEnabled === false) {
        stats.append(textElement('li', seat));
        continue;
      }
      const values = [player.stats?.kills, player.stats?.deaths, player.stats?.assists]
        .map(value => typeof value === 'number' ? value : '—');
      stats.append(textElement('li', `${seat} · 击杀／死亡／助攻 ${values.join(' / ')}`));
    }
    const winner = body.winnerTeam === 'A' || body.winnerTeam === 'B' ? ' · ' + body.winnerTeam + ' 队胜' : '';
    historyResult.append(textElement('h3', scoreLabel(body) + winner), stats);
    if (body.serverExpiresAt) historyResult.append(textElement('p', '服务器下载截止时间 ' + new Date(body.serverExpiresAt).toLocaleString('zh-CN')));
    body.demos.forEach((file, index) => historyResult.append(demoRow(body.matchId, file, index)));
    setVisible('history-result', true);
  } catch { if (request === historyRequest) historyMessage('战绩读取失败，请重试。'); }
}
desktop.onRoomArchive(matchId => {
  historyMatches.replaceChildren();
  if (!byId('history-dialog').open) byId('history-dialog').showModal();
  void showArchive({ matchId });
});
byId('history').onclick = async () => {
  const request = ++historyRequest;
  historyMatches.replaceChildren();
  setVisible('history-result', false);
  historyMessage('正在读取已归档的比赛…');
  byId('history-dialog').showModal();
  try {
    const { body } = await desktop.roomRequest('history');
    if (request !== historyRequest) return;
    if (!body.success) return historyMessage('暂时无法读取战绩。');
    historyMessage(body.matches.length ? '' : '还没有已归档的比赛。');
    for (const match of body.matches) {
      const item = textElement('li', '');
      const button = textElement('button', new Date(match.archivedAt).toLocaleDateString('zh-CN') + ' · ' + scoreLabel(match));
      button.type = 'button';
      button.onclick = () => { void showArchive(match); };
      item.append(button);
      historyMatches.append(item);
    }
  } catch { if (request === historyRequest) historyMessage('战绩读取失败，请重试。'); }
};
const profileMessage = value => { byId('profile-message').textContent = value; };
byId('profile-cancel').onclick = () => byId('profile-dialog').close();
function drawSquare(canvas, image) {
  const ctx = canvas.getContext('2d');
  const side = Math.min(image.width, image.height);
  ctx.fillStyle = '#262626';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(image, (image.width - side) / 2, (image.height - side) / 2, side, side, 0, 0, canvas.width, canvas.height);
}
async function loadImage(source) {
  const image = new Image();
  image.src = source;
  await image.decode();
  return image;
}
async function syncSteamAvatar() {
  const identityId = account?.identityId;
  const active = steam;
  if (!(room?.profile ?? account)?.steamAvatarEnabled) { lastSteamUpload = undefined; return; }
  if (!identityId || !active?.ok || !canSync(active.steamId)) return;
  const source = active.avatarSrc;
  if (!source) return;
  if (steamSyncBusy) { steamSyncPending = true; return; }
  if (Date.now() < retrySteamUploadAt ||
      (lastSteamUpload?.id === identityId && lastSteamUpload.steamId === active.steamId && lastSteamUpload.source === source)) return;
  steamSyncBusy = true;
  try {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 128;
    drawSquare(canvas, await loadImage(source));
    const jpeg = canvas.toDataURL('image/jpeg', .74).split(',')[1];
    if (!(room?.profile ?? account)?.steamAvatarEnabled || !canSync(active.steamId) ||
        account?.identityId !== identityId || steam?.steamId !== active.steamId || steam.avatarSrc !== source) return;
    const result = await desktop.roomRequest('steamAvatar', { steamId: active.steamId, jpeg });
    if (account?.identityId !== identityId || steam?.steamId !== active.steamId) return;
    if (result.body.success) lastSteamUpload = { id: identityId, steamId: active.steamId, source };
    else retrySteamUploadAt = Date.now() + 30_000;
  } catch {
    if (account?.identityId === identityId && steam?.steamId === active.steamId) retrySteamUploadAt = Date.now() + 30_000;
  } finally {
    steamSyncBusy = false;
    if (steamSyncPending) {
      steamSyncPending = false;
      void syncSteamAvatar();
    }
  }
}
async function drawProfileAvatar() {
  const revision = ++previewRevision;
  const saved = room?.profile ?? account;
  const source = avatarMode === 'custom' ? jpegSource(uploadAvatar || saved?.avatarJpeg)
    : avatarMode === 'steam' && steam?.avatarSrc ? steam.avatarSrc : cupLogo;
  byId('profile-steam').setAttribute('aria-pressed', String(avatarMode === 'steam'));
  byId('profile-logo').setAttribute('aria-pressed', String(avatarMode === 'logo'));
  byId('profile-image').parentElement.classList.toggle('selected', avatarMode === 'custom');
  const image = await loadImage(source).catch(() => loadImage(cupLogo));
  if (revision === previewRevision) drawSquare(byId('profile-preview'), image);
}
byId('profile').onclick = () => {
  const profile = room?.profile ?? account;
  byId('profile-name').value = profile?.name || '';
  byId('profile-image').value = '';
  profileMessage('');
  uploadRevision++;
  uploadAvatar = undefined;
  avatarEdited = false;
  avatarMode = profile?.avatarJpeg ? 'custom' : profile?.steamAvatarEnabled ? 'steam' : 'logo';
  setVisible('profile-verify', false);
  byId('profile-dialog').showModal();
  if (avatarMode === 'steam') void updateSteam();
  void drawProfileAvatar();
};
function choosePreset(mode) {
  uploadRevision++;
  avatarMode = mode;
  avatarEdited = true;
  uploadAvatar = undefined;
  byId('profile-image').value = '';
  byId('profile-save').disabled = mode === 'steam';
  setVisible('profile-verify', false);
  profileMessage(mode === 'steam' ? '正在读取 Steam 头像…' : '');
  if (mode === 'steam') void updateSteam();
  void drawProfileAvatar();
}
byId('profile-verify').onclick = () => bindCurrent(profileSteamId, profileMessage);
byId('profile-steam').onclick = () => choosePreset('steam');
byId('profile-logo').onclick = () => choosePreset('logo');
byId('profile-dialog').addEventListener('close', () => {
  uploadRevision++;
  previewRevision++;
  byId('profile-save').disabled = false;
});
byId('profile-image').onchange = async event => {
  const file = event.target.files?.[0];
  if (!file) return;
  setVisible('profile-verify', false);
  const revision = ++uploadRevision;
  if (file.size > 12 * 1024 * 1024) { byId('profile-save').disabled = false; return profileMessage('请选一张 12 MB 以内的图片。'); }
  byId('profile-save').disabled = true;
  let bitmap;
  try {
    bitmap = await createImageBitmap(file);
    if (revision !== uploadRevision) return;
    const canvas = byId('profile-preview');
    previewRevision++;
    drawSquare(canvas, bitmap);
    uploadAvatar = canvas.toDataURL('image/jpeg', .74).split(',')[1];
    avatarMode = 'custom';
    avatarEdited = true;
    await drawProfileAvatar();
    if (revision === uploadRevision) profileMessage('已裁成正方形，保存后使用这张图片。');
  } catch { if (revision === uploadRevision) profileMessage('无法读取这张图片。'); }
  finally { bitmap?.close(); if (revision === uploadRevision) byId('profile-save').disabled = false; }
};
byId('profile-save').onclick = async () => {
  if (busy) return;
  if (avatarEdited && avatarMode === 'steam' && (!steam?.avatarSrc || !canSync(steam.steamId))) {
    profileMessage('当前头像还不能使用，请重新读取，或选择别的头像。');
    return;
  }
  const identity = account?.identityId;
  const revision = uploadRevision;
  const current = () => identity === account?.identityId && revision === uploadRevision && byId('profile-dialog').open;
  busy = true;
  try {
    const result = await desktop.roomRequest('profile', { name: byId('profile-name').value, avatarJpeg: uploadAvatar, avatarMode: avatarEdited ? avatarMode : undefined });
    if (!current()) return;
    if (!result.body.success) {
      if (result.body.error === 'nickname_in_use') return profileMessage('本场已有同名玩家，换个昵称再试。');
      profileMessage(result.body.error === 'display_name_invalid'
        ? '昵称须为 1–32 个字符，可用文字、数字、空格和常用标点，不支持 Emoji 或装饰符号。'
        : '保存失败，请重试。');
      return;
    }
    byId('profile-dialog').close();
    if (avatarEdited) lastSteamUpload = undefined;
    const sync = result.body.gameProfileSync;
    const timings = [
      sync?.nickname ? '昵称在候场更新，正式对局中等本局结束。' : '',
      sync?.avatarSyncPending ? '服内头像暂未同步。' : sync?.avatar ? '头像在下次进服时生效。' : '',
    ];
    const message = '资料已保存。' + timings.join('');
    if (inRoom) feedback(message);
    else {
      homeProfileNotice = message;
      byId('entry-message').textContent = message;
    }
  } catch { if (current()) profileMessage('保存失败，请重试。'); }
  finally { busy = false; await refresh(); }
};
byId('phase-page').onclick = () => desktop.openRoomPage(room?.hosting && scope !== 'player' ? 'host' : 'phase');
byId('join-player').onclick = async () => {
  if (!await act('join', { as: 'player' })) return;
  if (room?.canHost) {
    if (!room.hosting && !await act('join', { as: 'admin' })) return;
    await openBothViews();
  }
};
byId('join-host').onclick = async () => {
  if (entryRole !== 'room') { resumeSeats = true; await openEntryViews(); return; }
  if (await act('join', { as: 'admin' }) && room?.playerId) await openBothViews();
};
byId('ready').onclick = () => act('action', { action: 'ready', ready: !room.state.players[room.playerId]?.lobbyReady });
const leaveDialog = byId('leave-dialog');
byId('leave-player').onclick = () => {
  if (busy || !room?.playerId || room.state.phase !== 'Lobby') return;
  leaveSeat = { sessionId: room.state.sessionId, matchId: room.state.matchId, playerId: room.playerId };
  leaveDialog.showModal();
};
byId('leave-cancel').onclick = () => leaveDialog.close();
leaveDialog.addEventListener('close', () => { if (!leaveDialog.open) leaveSeat = undefined; });
byId('leave-confirm').onclick = async () => {
  const seat = leaveSeat;
  leaveDialog.close();
  if (busy || !seat) return;
  const epoch = roomEpoch;
  busy = true;
  render();
  try {
    const { status, body } = await desktop.roomRequest('leave', seat);
    if (epoch !== roomEpoch) return;
    if (status === 404) return feedback('本站暂不支持在这里退出，请到参赛视图取消参赛。');
    if (!body.success) return feedback(errors[body.error] || '退出失败，请重试。');
    if (room?.state.matchId === seat.matchId && room.playerId === seat.playerId) {
      autoJoinMatch = undefined;
      void desktop.openRoomPage('close-player');
      feedback('已退出本场，账号仍保持登录。');
    }
  } catch { if (epoch === roomEpoch) feedback('退出失败，请重试。'); }
  finally { busy = false; await refresh(); render(); }
};
byId('start').onclick = () => {
  const modeId = room.state.matchOptions.gameModeId;
  const mode = room.modes.find(item => item.id === modeId);
  if (!mode?.available || byId('mode-choice').value !== modeId) return;
  return act('action', { action: directWarmup(mode) ? 'warmup' : 'start', modeId });
};
byId('mode-choice').onchange = async event => {
  const select = event.target;
  select.disabled = true;
  byId('start').disabled = true;
  await act('action', { action: 'change-mode', modeId: select.value });
  render();
};
byId('open-server').onclick = () => act('action', { action: 'open-server' });
byId('game-ready').onclick = async () => {
  if (!await act('action', { action: 'game-ready' })) return;
  if (!byId('game-ready').hidden) feedback('已提交，正在等待游戏确认。', 'confirm');
};
byId('auto-join').onchange = event => { autoJoinMatch = event.target.checked ? room?.state.matchId : undefined; };
byId('connect').onclick = connect;
byId('copy-connect').onclick = async () => {
  if (await desktop.copyConnectCommand(server?.connectUrl)) feedback('连接指令已复制。');
};
byId('force').onclick = async () => {
  const response = await act('action', { action: 'force-ready-preview' });
  if (!response || room?.state.phase !== 'Lobby' || byId('force').hidden) return;
  forceToken = response.token;
  byId('force-players').replaceChildren(...response.players.map(player => textElement('li', player.name)));
  byId('force-dialog').showModal();
};
byId('force-confirm').onclick = async () => {
  const token = forceToken;
  forceToken = undefined;
  byId('force-dialog').close();
  if (token) await act('action', { action: 'force-ready-confirm', token });
};
byId('force-cancel').onclick = () => {
  forceToken = undefined;
  byId('force-dialog').close();
};
byId('force-dialog').oncancel = () => { forceToken = undefined; };
async function bindCurrent(displayedId, notify) {
  if (bindingInProgress || bindingFlow || !displayedId || !account?.identityId ||
      isBound(displayedId) || isPending(displayedId)) return;
  const identity = account.identityId;
  const epoch = viewEpoch;
  const sameView = () => account?.identityId === identity && viewEpoch === epoch;
  bindingInProgress = true;
  renderBindingMenu();
  let message;
  try {
    const active = await updateSteam();
    if (!sameView()) return;
    if (!active?.ok || active.steamId !== displayedId) {
      message = 'Steam 账号已切换，请核对后再绑定。';
      return;
    }
    const result = await desktop.roomRequest('bindStart', { steamId: displayedId, identityId: identity });
    if (!sameView()) return;
    if (!result.body.success) {
      message = errors[result.body.error] || '暂时无法绑定，请稍后再试。';
      return;
    }
    if (result.body.pendingProfile) {
      bindings = bindingSnapshot({ ...bindings, pendingProfileSteamId: displayedId });
      if (byId('profile-dialog').open) void updateSteam();
    } else if (!result.body.alreadyBound && result.body.authUrl) {
      await desktop.openSteamAuthorization(result.body.authUrl);
      if (sameView()) bindingFlow = result.body;
    } else if (!inRoom && !Array.isArray(account.boundSteamIds)) {
      bindings = undefined; // Legacy accounts fetch the binding list separately.
    }
    await refresh();
  } catch {
    message = '暂时无法绑定，请稍后再试。';
  } finally {
    bindingInProgress = false;
    render();
    if (message && sameView()) notify(message);
  }
}
byId('onboarding-action').onclick = () => {
  if (!room) return desktop.openRoomPage('login');
  if (isPending(steam?.steamId)) {
    leaveRoomView();
    return refresh();
  }
  if (!steam?.ok || isBound(steam.steamId)) return updateSteam();
  return bindCurrent(steam.steamId, feedback);
};
window.addEventListener('focus', async () => {
  void refreshBulletin();
  const identity = account?.identityId;
  await refresh();
  if (identity && identity === account?.identityId) void updateSteam();
});
desktop.onQuickPlayState?.(receiveQuickAccess);
void refreshBulletin();
setInterval(refreshBulletin, 30_000);
setInterval(() => { if (account && (!document.hidden || inRoom || steam?.cs2Running)) void updateSteam(); }, 30_000);
void refresh();
setInterval(() => { if (inRoom) void refresh(); }, 2500);
setInterval(() => {
  if (inRoom) return;
  if (retryAccount) return void refresh();
  if (!account) return;
  const id = steam?.steamId;
  if (bindingFlow || isPending(id) || (isBound(id) && !bindings.linkedSteamIds.includes(id))) void refresh();
}, 10_000);
