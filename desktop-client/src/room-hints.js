'use strict';

// Small, optional explanations follow the real controls. No click is intercepted.
(() => {
  const hints = {
    home: '回到首页。你在本场的位置不会被取消。',
    'resources-open': '提前下载工坊地图，进游戏时少等一会儿。',
    rules: '查看本场玩法、常用指令和完整规则。',
    'review-rules': '重读语音、参赛和暂停约定，不再计时。',
    'account-toggle': '查看 Steam 账号，改头像、键位或外观。',
    more: '查看战绩、录像、公告，或切换比赛视角。',
    account: '登录后可管理邮箱和密码。',
    'account-bind': '绑定当前 Steam 账号，即可参赛、同步头像和技能键。',
    profile: '设置大家在房间里看到的名字和头像。',
    'keybinds-open': '为随机乱斗的三个主动技能选按键。',
    skins: '挑选武器外观，保存后按提示进游戏。',
    history: '看分数和个人表现，也能下载比赛录像。',
    updates: '查看最近增加的玩法和修复。',
    'player-view': '以玩家身份操作自己的参赛席位。',
    'host-view': '打开管理面板，安排队伍并控制开赛。',
    about: '查看客户端版本，检查是否需要更新。',
    'quick-play': '管理员开放直连时，用当前 Steam 账号进入普通服，不用报名。',
    'quick-switch': '允许所有人从首页直接进服。关闭后，参赛玩家仍可从房间进服。',
    'quick-copy': '没自动进服？复制后粘贴到 CS2 控制台，按回车连接。',
    'enter-room': '参加比赛从这里开始。进房后还要报名和准备。',
    'enter-host': '只管理比赛，不占参赛名额。',
    'tutorial-start': '跟着提示操作，每次只看下一步。',
    'tutorial-close': '收起教程。已完成的操作不会撤销。',
    'join-player': '用当前 Steam 账号报名，开赛前可以退出。',
    'join-host': '管理比赛，不会替你报名参赛。',
    'leave-player': '放弃本场名额，不退出账号。',
    start: '竞技和异能先分队，娱乐模式直接热身。',
    force: '查看未准备名单，确认后替他们标为已准备。',
    'mode-choice': '决定这局怎么玩。离开大厅后不能再改。',
    'phase-page': '打开当前比赛步骤，查看队友和待办。',
    'open-server': '启动本场服务器，等地图加载好再进游戏。',
    connect: '用 Steam 打开游戏并连接本场服务器。',
    'copy-connect': '自动连接没反应时，把指令粘贴到 CS2 控制台。',
    'auto-join': '只对本场生效。开服后自动启动游戏并连接。',
    'game-ready': '告诉房主你已经进服，可以开赛。',
    'key-sync-profile': '绑定当前 Steam 账号，同步技能键。',
    'keybinds-save': '保存到当前 Steam 账号，下次从这里启动游戏生效。',
    'keybinds-cancel': '放弃本次选键，保留原来的设置。',
    'profile-verify': '绑定当前 Steam 账号，直接读取头像。',
    'profile-steam': '读取当前 Steam 头像，保存后使用。',
    'profile-logo': '改用草台杯队标，保存后替换原头像。',
    'profile-image': '选择一张图片，预览裁剪后的效果再保存。',
    'about-check': '对比本机和当前站点的客户端版本。',
    'about-download': '下载完整安装包。正常升级只需按启动提示更新。',
    'leave-confirm': '退出本场，不会退出登录。',
    'force-confirm': '按刚才的名单代为确认准备。',
  };
  for (const [id, description] of Object.entries(hints)) {
    const control = document.getElementById(id);
    if (!control) continue;
    control.setAttribute('aria-description', description);
    control.title = description;
  }
  const hint = document.getElementById('button-hint');
  let timer;
  let active;
  function clear() {
    clearTimeout(timer);
    if (hint.matches(':popover-open')) hint.hidePopover();
    active = undefined;
  }
  function show(event) {
    const control = event.target.closest('button, select, label, [aria-description]');
    if (!control || !Object.hasOwn(hints, control.id) || control === active) return;
    clear();
    active = control;
    timer = setTimeout(() => {
      if (!control.isConnected || !control.getClientRects().length || !document.hasFocus()) return clear();
      const rect = control.getBoundingClientRect();
      hint.textContent = hints[control.id];
      hint.showPopover();
      const x = rect.left + (rect.width - hint.offsetWidth) / 2;
      const y = rect.bottom + 8 + hint.offsetHeight < innerHeight ? rect.bottom + 8 : rect.top - hint.offsetHeight - 8;
      hint.style.left = Math.max(8, Math.min(innerWidth - hint.offsetWidth - 8, x)) + 'px';
      hint.style.top = Math.max(8, y) + 'px';
    }, event.type === 'focusin' ? 150 : 480);
  }
  // Use native titles when manual popovers are unavailable.
  if (!hint.showPopover) return;
  for (const id of Object.keys(hints)) document.getElementById(id)?.removeAttribute('title');
  document.addEventListener('pointerover', show);
  document.addEventListener('focusin', event => {
    if (event.target.matches(':focus-visible')) show(event);
  });
  for (const type of ['pointerout', 'focusout']) document.addEventListener(type, event => {
    if (active?.contains(event.target) && !active.contains(event.relatedTarget)) clear();
  });
  document.addEventListener('pointerdown', clear, true);
  document.addEventListener('keydown', clear, true);
  document.addEventListener('scroll', clear, true);
  window.addEventListener('resize', clear);
  window.addEventListener('blur', clear);
})();
