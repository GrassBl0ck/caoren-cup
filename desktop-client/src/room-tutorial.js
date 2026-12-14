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

  function matchStep(state) {
    if (!state.account) return {
      title: '登录草台杯账号', description: '点「登录 / 注册」打开账号窗口，完成后回到客户端。', target: 'enter-room',
    };
    if (!state.inRoom) return {
      title: '打开比赛房间', description: '点「进入房间」；有管理权限时请选择玩家身份。', target: 'enter-room',
    };
    if (!state.steamBound) return {
      title: '核对并绑定 Steam', description: '打开 Steam 登录想参赛的账号。客户端会显示检测结果；绑定时请到 Steam 页面确认授权。', target: 'onboarding-action',
    };
    if (state.canJoin) return {
      title: '加入本场比赛', description: '点「加入比赛」，看到自己出现在参赛阵容后再继续。', target: 'join-player',
    };
    if (state.canReady) return {
      title: '准备参赛', description: '确认阵容和本场模式，点「准备」。选队长、选图或选边时按房间实际提示操作。', target: 'ready',
    };
    if (state.connected && state.canConfirmGameReady) return {
      title: '完成进服确认', description: '回到房间点「进服确认」，等服务器收到后再继续。', target: 'game-ready',
    };
    if (state.connected) return {
      title: '已进服', description: '首次参赛教程已完成。游戏内输入 /cm 打开「本局与常用」；首回合开打前会出现本局玩法指引。', target: null,
    };
    if (state.canConnect) return {
      title: '进入 CS2', description: '服务器已可连接。点「进入 CS2」，游戏连接后回到房间，按实际提示做进服确认。', target: 'connect',
    };
    if (state.canContinue) return {
      title: '完成当前赛前步骤', description: '点「继续当前阶段」，按本场的分队、选图或选边提示完成操作。开服后客户端会显示进入 CS2。', target: 'phase-page',
    };
    return {
      title: '等管理员开放本场', description: '当前没有下一步可执行。房间开放或服务器可连接后，教程会提醒你下一步；你也可以先去设置键位。', target: null,
    };
  }

  if (typeof module !== 'undefined' && module.exports) {
    module.exports = { guidePath, matchStep, serverActivityGuide };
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
      description: '打开游戏键位，选择动作，按键或点击键鼠图。先看原用途和冲突提示，再确认保存。按键没反应时，请换一个键试试。',
      target: 'keybinds-open', launcher: 'account-toggle', label: '打开游戏键位',
    },
    skins: {
      title: '换肤', description: '打开换肤中心，选武器和外观后保存。回到游戏时，可按本局的换肤规则使用。',
      target: 'skins', launcher: 'account-toggle', label: '打开换肤中心', login: true,
    },
    history: {
      title: '战绩与 Demo', description: '打开战绩与 Demo，选一场比赛看比分和个人数据；在该场详情选择录像文件，下载后可打开文件位置。',
      target: 'history', launcher: 'more', label: '打开战绩与 Demo', login: true,
    },
    modes: {
      title: '查模式完整玩法', description: '打开指引查当前模式。手册按模式介绍整局流程、身份目标、按键、命令和注意事项。',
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
    unhighlight();
    if (panel.hidden) return;
    let step = topic === 'match' ? matchStep(state) : extras[topic];
    if (step.login && !state.account) step = {
      title: step.title,
      description: '这一功能需要登录。请点「登录 / 注册」登录，然后回到本章节继续。',
      target: 'enter-room',
    };
    title.textContent = step.title;
    description.textContent = step.description;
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
  byId('tutorial-start').addEventListener('click', () => {
    topic = 'match';
    panel.hidden = false;
    render();
    title.focus();
    panel.scrollIntoView({ block: 'nearest' });
  });
  byId('tutorial-close').addEventListener('click', () => {
    panel.hidden = true;
    unhighlight();
    if (!byId('tutorial-start').hidden) byId('tutorial-start').focus();
  });
  for (const chapter of chapters) chapter.addEventListener('click', () => {
    topic = chapter.dataset.tutorialTopic;
    render();
  });
})();
