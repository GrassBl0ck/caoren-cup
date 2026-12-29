'use strict';

(() => {
  const guideModes = new Map([
    ['competitive', '竞技'], ['undercover', '卧底'], ['ability', '异能'], ['rush', 'RUSH'],
    ['duel', '单挑'], ['unbalanced', '非对称竞技'], ['chaos', '规则轮盘'], ['random', '随机乱斗'],
    ['deathmatch', '自由死斗'], ['warmup', '无限热身'],
  ]);

  function guidePath(mode) {
    return guideModes.has(mode) ? '/rules.html#guide-' + mode : '/rules.html';
  }

  function serverActivityGuide(status, selectedMode) {
    const activity = status?.online === true ? status.serverActivity : null;
    if (!activity || activity.modeId === selectedMode || !guideModes.has(activity.modeId)) return null;
    const waiting = activity.modeId === 'deathmatch' || activity.modeId === 'warmup';
    if (waiting ? activity.phase !== 'waiting' : !['warmup', 'live', 'stopping'].includes(activity.phase)) return null;
    return { modeId: activity.modeId, title: '服内：' + guideModes.get(activity.modeId) + ' · 指引' };
  }

  const prompts = {
    roll: ['轮到你掷点', '点「掷点」，决定哪队先选人。'],
    draft: ['轮到你选人', '从待选名单中点一位队友。'],
    map: ['轮到你选地图', '点一张不想玩的地图，投票排除它。'],
    side: ['轮到你选边', '投票决定你们先当进攻方还是防守方。'],
    'ability-ban': ['轮到你禁用职业', '选出你不想在本局遇到的职业。'],
    'ability-draft': ['轮到你选职业', '选择本局使用的职业并确认。'],
  };

  function matchStep(state) {
    if (!state.account) return {
      title: '登录后参赛', description: state.quickAccess?.available
        ? '想打比赛？点「登录 / 注册」。只想玩，直接点「进入游戏」。'
        : '点「登录 / 注册」，登录后进入房间参加比赛。', target: 'enter-room',
    };
    if (state.profilePending) return {
      title: '已登记 Steam 账号', description: !state.quickAccess?.available
        ? '等管理员开放直连后，从首页进服一次，自动关联原资料。'
        : state.inRoom ? '回到首页点「进入游戏」，进服后自动关联原资料。' : '点「进入游戏」，进服后自动关联原资料。',
      target: state.inRoom ? 'onboarding-action' : state.quickAccess?.available ? 'quick-play' : null,
    };
    if (!state.inRoom) {
      if (state.agePending) return {
        title: '确认年龄', description: '点「确认年龄」，完成后再进房。', target: 'enter-room',
      };
      return {
        title: '进入房间', description: state.canHost ? '自己也要上场？选「玩家身份」，仍可管理比赛。' : '进房后先核对用来比赛的 Steam 账号。', target: 'enter-room',
      };
    }
    if (state.loading) return { title: '正在进房', description: '正在读取房间和 Steam 账号。', target: null };
    if (state.bindingFlow) return { title: '确认授权', description: '在 Steam 官方页面确认后，回到这里。', target: null };
    if (state.needsSteam || state.switched) return {
      title: '核对 Steam', description: state.switched ? '切回本场使用的 Steam 账号，再点「重新检测」。' : '先登录 Steam，再点「重新检测」。',
      target: 'onboarding-action',
    };
    if (!state.steamBound) return {
      title: '绑定 Steam', description: '确认下面是你要用的账号，再点「绑定此账号」。', target: 'onboarding-action',
    };
    if (state.isHost && !state.isPlayer && state.phase !== 'Lobby') {
      return state.canOpenServer
        ? { title: '可以开服了', description: '点「开服候场」，等地图加载完成。', target: 'open-server' }
        : { title: '管理本场', description: '打开「管理比赛」，查看当前阶段和下一步。', target: 'phase-page' };
    }
    if (state.phase === 'Lobby' && state.directWarmup && state.isHost) {
      return state.canStart
        ? { title: '开始热身', description: '这个模式不需要分队，热身结束后自动开赛。', target: 'start' }
        : { title: '等待模式就绪', description: '请检查游戏服是否已加载所选模式。', target: 'mode-choice' };
    }
    if (state.canJoin) return {
      title: '报名参赛', description: '点「加入比赛」，你的名字就会出现在阵容里。', target: 'join-player',
    };
    if (state.canReady) return {
      title: '准备参赛', description: '有空打完这局，就点「准备」。开赛前还能取消。', target: 'ready',
    };
    if (state.phase === 'Lobby' && state.directWarmup) {
      return { title: '等待热身', description: '无需点准备，等管理员开始热身即可。', target: null };
    }
    if (state.phase === 'Lobby') {
      if (state.canStart) return { title: '全员已准备', description: '点「开始分队」，进入赛前流程。', target: 'start' };
      if (state.isReady) return { title: '已准备', description: state.waitingFor
        ? '还有 ' + state.waitingFor + ' 人没准备。轮到你时会有提醒。' : '等房主开始分队，先不用操作。', target: null };
      return { title: '等玩家加入', description: '等参赛者都点好「准备」就能开始分队。', target: null };
    }
    if (state.canOpenServer) return { title: '可以开服了', description: '点「开服候场」，等地图加载完成。', target: 'open-server' };
    if (state.pendingJoin && !state.connected) return {
      title: '正在连接', description: '等游戏载入。进入服务器后，回到这里确认。', target: null,
    };
    if (state.phase === 'Scoreboard') return {
      title: '比赛结束', description: '查看本场结果。录像整理好后，在「更多」里下载。', target: 'phase-page',
    };
    if (state.needsSide) return {
      title: '请换边', description: '回到游戏，加入' + (state.expectedSide || '本场分配给你的阵营') + '。', target: null,
    };
    if (state.connected && state.canConfirmGameReady) return {
      title: '确认进服', description: '点「进服确认」，让房主知道你已经到场。', target: 'game-ready',
    };
    if (state.phase === 'PostGameAccusation') return {
      title: '赛后指认', description: '打开比赛页面，选出你认为的卧底。', target: 'phase-page',
    };
    if (state.connected) return {
      title: '已进服', description: state.phase === 'PreGameSetup' ? '已确认，回到游戏等开赛即可。' : '回到游戏。想看本局怎么玩，在聊天框输入 /ccmenu。', target: null,
    };
    if (state.canConnect) return {
      title: '服务器已就绪', description: '点「进入 CS2」。进服后回到这里，看是否需要确认。', target: 'connect',
    };
    if (state.phase === 'LiveGame' || state.phase === 'MidGameQA') return {
      title: '比赛进行中', description: '掉线后回到这里，点「重新连接」回到比赛。', target: null,
    };
    if (state.phase === 'PreGameSetup') return {
      title: '等待开服', description: state.hasTasks ? '先打开比赛页面，确认你的卧底任务。' : '等「进入 CS2」出现。想自动进服，可以勾选「开服后自动加入」。',
      target: state.hasTasks ? 'phase-page' : null,
    };
    if (state.canContinue) {
      const prompt = prompts[state.reminder?.split(':')[0]];
      if (prompt) return { title: prompt[0], description: '打开比赛页面，' + prompt[1], target: 'phase-page' };
      if (state.phase === 'CaptainSelection') return {
        title: '选择队长', description: '打开比赛页面，查看队长人选。', target: 'phase-page',
      };
      return { title: '查看本场进度', description: '可以打开比赛页面看进度。轮到你时会有提醒。', target: 'phase-page' };
    }
    return { title: '等下一场开放', description: '本场暂时不能加入。可以先去设置游戏键位。', target: null };
  }

  function homeHint(state) {
    const access = state.quickAccess;
    if (state.profilePending) return matchStep(state).description;
    if (access === null) return '暂时无法确认直连状态，正在重试…';
    if (!access) return '正在确认是否开放直连…';
    if (!access.open) {
      if (state.canHost) return '首页直连已关闭。需要时，打开右上角的「开放直连」。';
      return state.account ? '直连未开放，请进入房间参赛。' : '直连未开放，请先登录，再进入房间。';
    }
    if (access.online === undefined) return '直连已开放，正在确认服务器状态…';
    if (!access.online) return '直连已开放，正在等待服务器上线。';
    if (!access.available) return '普通服暂不可用，参赛请从房间进入。';
    return state.account ? '直接玩，或进房间参加比赛。' : '直接玩不用登录，参加比赛再登录。';
  }

  if (typeof module !== 'undefined' && module.exports) {
    module.exports = { guidePath, matchStep, homeHint, serverActivityGuide };
    return;
  }

  globalThis.caorenRoomTutorial = { serverActivityGuide };
  const byId = id => document.getElementById(id);
  const panel = byId('desktop-tutorial');
  if (!panel) return;
  const title = byId('tutorial-step-title');
  const description = byId('tutorial-step-text');
  const action = byId('tutorial-action');
  const chapters = [...panel.querySelectorAll('[data-tutorial-topic]')];
  const extras = {
    keys: {
      title: '设置自己的游戏键位',
      description: '点技能旁的按键，再按新键。看清原用途后保存。',
      target: 'keybinds-open', launcher: 'account-toggle', label: '打开游戏键位',
    },
    skins: {
      title: '换肤', description: '先选武器，再挑外观。保存后按页面提示进游戏。',
      target: 'skins', launcher: 'account-toggle', label: '打开换肤中心', login: true,
    },
    history: {
      title: '战绩中心', description: '在顶栏查看比赛、回合和个人数据，也可以下载录像或定位已下载文件。',
      target: 'records-open', label: '打开战绩中心', login: true,
    },
    modes: {
      title: '这局怎么玩？', description: '进房后打开指引，会直接跳到本场玩法。',
      target: 'rules', label: '打开玩法手册',
    },
  };
  let state = {};
  let topic = 'match';
  let highlighted;

  function unhighlight() {
    highlighted?.classList.remove('tutorial-focus');
    highlighted = null;
  }
  const isVisible = node => !!node && !node.closest('[hidden]') && node.getClientRects().length > 0;

  function render() {
    const previous = highlighted;
    unhighlight();
    const current = matchStep(state);
    const hint = byId('next-step');
    let nextText = '';
    if (panel.hidden && !state.inRoom) {
      nextText = homeHint(state);
    } else if (panel.hidden && !state.loading && state.steamBound) {
      nextText = current.description;
    }
    if (hint.textContent !== nextText) hint.textContent = nextText;
    if (panel.hidden) return;
    let step = topic === 'match' ? current : extras[topic];
    if (step.login && !state.account) step = {
      title: step.title,
      description: '先登录，再回到这里继续。',
      target: 'enter-room',
    };
    if (title.textContent !== step.title) title.textContent = step.title;
    if (description.textContent !== step.description) description.textContent = step.description;
    for (const chapter of chapters)
      chapter.setAttribute('aria-pressed', String(chapter.dataset.tutorialTopic === topic));
    const target = step.target ? byId(step.target) : null;
    const available = !!target && !target.closest('[hidden]');
    // A closed popover has no layout boxes. Highlight its launcher but use the same real action.
    const focus = isVisible(target) ? target : available && step.launcher ? byId(step.launcher) : null;
    const canPoint = isVisible(focus);
    if (canPoint) {
      highlighted = focus;
      focus.classList.add('tutorial-focus');
      if (previous !== focus && state.inRoom && focus.getBoundingClientRect && !document.querySelector('dialog[open]')) {
        const rect = focus.getBoundingClientRect();
        if (rect.bottom > innerHeight - 12 || rect.top < 0) focus.scrollIntoView({ block: 'nearest' });
      }
    }
    action.hidden = !step.label || !canPoint;
    action.disabled = !canPoint || target.disabled;
    action.textContent = step.label || '';
    action.onclick = action.hidden || action.disabled ? null : () => target.click();
  }

  document.addEventListener('caoren-tutorial-state', event => {
    state = event.detail;
    render();
  });
  // Keep the live room hints, but leave the walkthrough dormant until redesigned.
  if (byId('tutorial-start').hidden) return;
  byId('tutorial-start').addEventListener('click', () => {
    topic = 'match';
    panel.hidden = false;
    render();
    title.focus({ preventScroll: true });
    if (!highlighted || !state.inRoom) panel.scrollIntoView({ block: 'nearest' });
  });
  byId('tutorial-close').addEventListener('click', () => {
    panel.hidden = true;
    render();
    if (!byId('tutorial-start').hidden) byId('tutorial-start').focus();
  });
  for (const chapter of chapters) chapter.addEventListener('click', () => {
    topic = chapter.dataset.tutorialTopic;
    render();
  });
})();
