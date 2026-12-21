'use strict';

(() => {
  const elem = id => document.getElementById('keybinds-' + id);
  const dialog = elem('dialog'), list = elem('list'), status = elem('status');
  const save = elem('save'), cancel = elem('cancel');
  const ipc = window.caorenDesktop?.keybinds;
  const devices = elem('devices'), detail = elem('detail'), suggestions = elem('suggestions');
  const instructions = elem('instructions'), actionTitle = elem('action');
  const defaultInstructions = instructions.textContent;
  const keycaps = new Map();
  let model, selected, pending, revision = 0, writing = false;
  const named = {
    Enter: 'ENTER', Backspace: 'BACKSPACE', Tab: 'TAB', Space: 'SPACE', Insert: 'INS',
    Home: 'HOME', PageUp: 'PGUP', Delete: 'DEL', End: 'END', PageDown: 'PGDN',
    ArrowRight: 'RIGHTARROW', ArrowLeft: 'LEFTARROW', ArrowDown: 'DOWNARROW', ArrowUp: 'UPARROW',
    ControlLeft: 'CTRL', ShiftLeft: 'SHIFT', AltLeft: 'ALT',
    ControlRight: 'RCTRL', ShiftRight: 'RSHIFT', AltRight: 'RALT', CapsLock: 'CAPSLOCK',
    Minus: '-', Equal: '=', BracketLeft: '[', BracketRight: ']', Semicolon: 'SEMICOLON',
    Quote: "'", Comma: ',', Period: '.', Slash: '/', Backslash: '\\', Backquote: '`',
    NumpadDivide: 'KP_DIVIDE', NumpadMultiply: 'KP_MULTIPLY', NumpadSubtract: 'KP_MINUS',
    NumpadAdd: 'KP_PLUS', NumpadDecimal: 'KP_DEL', NumpadEnter: 'KP_ENTER',
  };
  const keyNames = {
    MOUSE1: '鼠标左键', MOUSE2: '鼠标右键', MOUSE3: '鼠标中键', MOUSE4: '鼠标侧键 4', MOUSE5: '鼠标侧键 5',
    MWHEELUP: '滚轮上滚', MWHEELDOWN: '滚轮下滚', SPACE: '空格', ESCAPE: 'Esc', BACKSPACE: '退格',
    LEFTARROW: '←', RIGHTARROW: '→', DOWNARROW: '↓', UPARROW: '↑', SEMICOLON: ';',
    SHIFT: 'Shift', CTRL: 'Ctrl', ALT: 'Alt', ENTER: 'Enter', CAPSLOCK: 'Caps', TAB: 'Tab',
    HOME: 'Home', PGUP: 'Pg↑', PGDN: 'Pg↓', INS: 'Ins', DEL: 'Del', END: 'End', Pause: 'Pau',
    RSHIFT: '右 Shift', RCTRL: '右 Ctrl', RALT: '右 Alt', KP_DIVIDE: '/', KP_MULTIPLY: '*',
    KP_MINUS: '−', KP_PLUS: '+', KP_ENTER: '↵', KP_DEL: '.',
  };
  const keyTop = key => keyNames[key] || key.replace(/^KP_/, '');
  const showKey = key => (key.startsWith('KP_') ? '小键盘 ' : '') + keyTop(key);
  const modeLabels = { ability: '异能', random: '随机乱斗', chaos: '规则轮盘', duel: '单挑', deathmatch: '自由死斗', unbalanced: '非对称竞技' };
  const display = (cmd, label) => !cmd ? '未绑定' : label && label !== cmd ? label + '（' + cmd + '）' : cmd;
  const actionName = action => (action.mode ? modeLabels[action.mode] + ' · ' : '') + action.name;

  function keyInfo(key) {
    const info = model.layout[key] || { kind: 'locked', label: '系统键' };
    return showKey(key) + ' · ' + info.label + (info.kind === 'locked' ? '（仅查看）' : '');
  }

  function highlight(key) {
    devices.querySelector('.picked')?.classList.remove('picked');
    keycaps.get(key)?.classList.add('picked');
    detail.textContent = key ? keyInfo(key) : '指向按键查看原用途';
  }

  function keycap(parent, key, text = keyTop(key)) {
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = text;
    button.dataset.key = key;
    const info = model.layout[key];
    button.dataset.kind = info?.kind || 'locked';
    if (info?.split) button.dataset.split = info.split;
    button.title = keyInfo(key);
    button.setAttribute('aria-label', button.title);
    button.onmouseenter = button.onfocus = () => { detail.textContent = button.title; };
    button.onclick = () => selectKey(key);
    parent.append(button);
    keycaps.set(key, button);
    return button;
  }

  function drawDevices() {
    devices.replaceChildren();
    keycaps.clear();
    function section(name) {
      const box = document.createElement('div');
      box.className = name;
      devices.append(box);
      return box;
    }
    const keyboard = section('key-main');
    // Each row spans 15 standard key widths; null entries are the gaps between F-key groups.
    const rows = [
      ['ESCAPE', [null, 1], 'F1', 'F2', 'F3', 'F4', [null, .5], 'F5', 'F6', 'F7', 'F8', [null, .5], 'F9', 'F10', 'F11', 'F12'],
      ['`', ...'1234567890-=', ['BACKSPACE', 2]],
      [['TAB', 1.5], ...'QWERTYUIOP[]', ['\\', 1.5]],
      [['CAPSLOCK', 1.75], ...'ASDFGHJKL', 'SEMICOLON', "'", ['ENTER', 2.25]],
      [['SHIFT', 2.25], ...'ZXCVBNM,./', ['RSHIFT', 2.75]],
      [['CTRL', 1.25], ['Win', 1.25], ['ALT', 1.25], ['SPACE', 6.25], ['RALT', 1.25], ['WinR', 1.25], ['Menu', 1.25], ['RCTRL', 1.25]],
    ];
    for (const row of rows) {
      const line = document.createElement('div');
      keyboard.append(line);
      for (const entry of row) {
        const [key, width] = Array.isArray(entry) ? entry : [entry, 1];
        const cell = document.createElement('div');
        cell.style.flexGrow = width;
        line.append(cell);
        if (key) keycap(cell, key, key === 'WinR' ? 'Win' : keyTop(key));
      }
    }
    const nav = section('key-nav');
    for (const key of ['Prt', 'Scr', 'Pause', 'INS', 'HOME', 'PGUP', 'DEL', 'END', 'PGDN',
      'UPARROW', 'LEFTARROW', 'DOWNARROW', 'RIGHTARROW']) keycap(nav, key);
    const pad = section('key-pad');
    for (const key of ['Num', 'KP_DIVIDE', 'KP_MULTIPLY', 'KP_MINUS', 'KP_7', 'KP_8', 'KP_9',
      'KP_PLUS', 'KP_4', 'KP_5', 'KP_6', 'KP_1', 'KP_2', 'KP_3', 'KP_ENTER', 'KP_0', 'KP_DEL']) keycap(pad, key);
    const mouse = section('key-mouse');
    keycap(mouse, 'MOUSE1', '左');
    keycap(mouse, 'MOUSE2', '右');
    keycap(mouse, 'MWHEELUP', '↑');
    keycap(mouse, 'MOUSE3', '中');
    keycap(mouse, 'MWHEELDOWN', '↓');
    keycap(mouse, 'MOUSE5', '侧键 5');
    keycap(mouse, 'MOUSE4', '侧键 4');
    elem('map').hidden = false;
    highlight(null);
  }

  function suggestKeys() {
    const candidates = ['V', 'C', 'X', 'Z', 'F', 'G', 'B', 'N', 'J', 'K', 'L', 'P', 'O', 'I', 'H',
      'F1', 'F2', 'F8', 'F9', 'F11', 'F12', 'INS', 'HOME', 'END'];
    if (!elem('keyboard-only').checked) candidates.unshift('MOUSE5', 'MOUSE4');
    const free = candidates.filter(key => model.layout[key]?.kind === 'free').slice(0, 3);
    suggestions.replaceChildren(free.length ? '推荐空闲键' : '没有合适的推荐键，请先查看原用途。');
    suggestions.hidden = false;
    for (const key of free) {
      const button = document.createElement('button');
      button.type = 'button';
      button.textContent = showKey(key);
      button.onclick = () => selectKey(key);
      suggestions.append(button);
    }
  }

  function selectKey(key) {
    if (!model || writing || pending || (!selected && !cancel.hidden)) return;
    highlight(key);
    if (!selected) return;
    const info = model.layout[key];
    if (!info || info.kind === 'locked') {
      status.textContent = '这个按键仅供查看，请换一个键。';
      return;
    }
    if (info.kind === 'unknown') {
      status.textContent = '无法确认这个键的原用途，请换一个键。';
      return;
    }
    if (selected.hold && key.startsWith('MWHEEL')) {
      status.textContent = '此操作需要按住，请换一个键。';
      return;
    }
    void review(selected, key);
  }

  function reset(message = '') {
    revision++;
    selected = pending = null;
    save.hidden = cancel.hidden = true;
    suggestions.hidden = true;
    elem('recommendation-options').hidden = true;
    instructions.textContent = defaultInstructions;
    actionTitle.textContent = '选择要绑定的动作';
    elem('help').hidden = false;
    actionTitle.parentElement.scrollTop = 0;
    status.classList.remove('warning');
    highlight(null);
    const listening = list.querySelector('.listening');
    if (listening) {
      listening.classList.remove('listening');
      listening.textContent = listening.dataset.saved;
    }
    status.textContent = message;
  }
  function render() {
    list.replaceChildren();
    const heading = document.createElement('h3');
    heading.textContent = '随机乱斗 · 主动技能';
    list.append(heading);
    for (const action of model.actions.filter(item => /^rb-[123]$/.test(item.id))) {
      const row = document.createElement('div');
      row.className = 'keybind-row';
      const name = document.createElement('span');
      name.textContent = action.name;
      const command = document.createElement('small');
      command.textContent = '/rbcast ' + action.id.slice(3);
      command.title = '也可以在游戏聊天框输入这条指令';
      name.append(command);
      if (model.live && action.id.startsWith('rb-')) {
        const active = model.live[Number(action.id.slice(3)) - 1];
        if (active !== (action.key || '')) {
          const note = document.createElement('small');
          note.textContent = '本局：' + (active === null ? '未确认' : active ? showKey(active) : '未绑定');
          name.append(note);
        }
      }
      const choose = document.createElement('button');
      choose.type = 'button';
      choose.textContent = action.key ? showKey(action.key) : '未绑定';
      choose.dataset.saved = choose.textContent;
      choose.setAttribute('aria-label', action.name + '，' + choose.textContent + '，点此选键');
      choose.onclick = () => {
        if (writing) return;
        reset();
        selected = action;
        actionTitle.textContent = actionName(action);
        instructions.textContent = '请按键或点击上方键鼠图，按 Esc 取消。要绑定滚轮，请在图上滚动。';
        highlight(action.key);
        suggestKeys();
        elem('recommendation-options').hidden = false;
        cancel.hidden = false;
        choose.classList.add('listening');
        choose.textContent = '等待按键…';
      };
      row.append(name, choose);
      if (action.key && !action.detectedOnly) {
        const clear = document.createElement('button');
        clear.type = 'button'; clear.textContent = '清除';
        clear.setAttribute('aria-label', '清除' + action.name + '的绑定');
        clear.onclick = () => { if (!writing) { reset(); void review(action, null); } };
        row.append(clear);
      }
      list.append(row);
    }
  }
  async function reload(message = '') {
    reset('正在读取 Steam 账号…');
    const ticket = revision;
    try {
      const result = await ipc('list');
      if (ticket !== revision || !dialog.open) return;
      if (result.error) throw Error(result.error);
      model = result;
      document.dispatchEvent(new CustomEvent('caoren-keys-loaded', { detail: { steamId: model.steamId } }));
      elem('account').textContent = 'Steam 账号 · ' + (model.persona ? model.persona + ' · ' : '') + model.steamId;
      drawDevices();
      render();
      status.textContent = [message, model.readError].filter(Boolean).join('\n');
      if (!status.textContent && !Object.values(model.layout).some(info => !['locked', 'unknown'].includes(info.kind))) {
        status.textContent = '暂时无法确认 CS2 的原键位。请确认 Steam 已登录，稍后重新打开游戏键位。';
      }
    } catch (err) {
      if (ticket === revision) { model = null; elem('map').hidden = true; list.replaceChildren(); status.textContent = err.message; }
    }
  }
  async function review(action, key) {
    reset('正在检查原绑定…');
    actionTitle.textContent = actionName(action);
    elem('help').hidden = true;
    instructions.textContent = key ? '确认原用途后再保存。' : '确认清除这个动作的键位。';
    highlight(key || action.key);
    cancel.hidden = false;
    const ticket = revision;
    const request = { id: action.id, key, steamId: model.steamId };
    try {
      const result = await ipc('review', request);
      if (ticket !== revision || !dialog.open) return;
      if (result.error) throw Error(result.error);
      if (result.unchanged) {
        reset('这个动作已经使用该键位。');
        highlight(key);
        return;
      }
      const lines = [];
      if (key) {
        lines.push(showKey(key) + ' 上次保存为：' + display(result.current, result.label));
        if (result.important) {
          status.classList.add('warning');
          lines.push(result.current.toLowerCase() === '+use'
            ? '替换后将无法用此键开门、拾取或拆包，建议换键。'
            : '这是重要操作，替换后将失去原用途，建议换键。');
        }
        if (result.occupiedBy && result.occupiedBy !== action.name) lines.push('此键已分配给「' + result.occupiedBy + '」，替换后会解除该分配。');
        if (result.sharedWith) lines.push('会与「' + result.sharedWith + '」共用，按键只执行当前模式的动作。');
        lines.push('将绑定到「' + action.name + '」。');
      }
      if (result.oldKey && result.oldKey !== key) {
        lines.push(result.retained
          ? showKey(result.oldKey) + ' 继续保留「' + result.retained + '」。'
          : showKey(result.oldKey) + ' 将恢复为：' + display(result.restore, result.restoreLabel) + '（若已另行改键，则保留新设置）。');
      }
      status.textContent = lines.join('\n');
      pending = { ...request, stamp: result.stamp };
      save.textContent = !key ? '确认清除' : result.current || result.occupiedBy ? '确认替换' : '保存';
      save.hidden = false;
      cancel.focus();
    } catch (e) { if (ticket === revision) reset(e.message); }
  }

  elem('keyboard-only').onchange = () => { if (selected) suggestKeys(); };
  elem('open').addEventListener('click', () => {
    if (!ipc || writing || dialog.open) return;
    model = null;
    elem('map').hidden = true;
    list.replaceChildren(); elem('account').textContent = '';
    dialog.showModal();
    void reload();
  });
  elem('close').onclick = () => { if (!writing) dialog.close(); };
  cancel.onclick = () => { if (!writing) reset('已取消选择。'); };
  dialog.addEventListener('close', () => reset());
  dialog.addEventListener('cancel', e => { if (writing || selected || pending) { e.preventDefault(); if (!writing) reset(); } });
  save.onclick = async () => {
    if (!pending || writing) return;
    writing = save.disabled = true;
    try {
      const result = await ipc('save', pending);
      if (result.error) throw Error(result.error);
      await reload('已保存，下次从草台杯客户端启动 CS2 时生效。');
    } catch (e) { await reload(e.message); }
    finally { writing = save.disabled = false; }
  };
  window.addEventListener('keydown', e => {
    if (!dialog.open || !selected) return;
    e.preventDefault(); e.stopImmediatePropagation();
    if (e.repeat) return;
    if (e.code === 'Escape') { reset('已取消选择。'); return; }
    let key = named[e.code];
    if (/^Key[A-Z]$|^Digit[0-9]$/.test(e.code)) key = e.code.slice(-1);
    if (/^Numpad[0-9]$/.test(e.code)) key = 'KP_' + e.code.slice(-1);
    if (/^F([1-9]|1[0-2])$/.test(e.code)) key = e.code;
    if (key) selectKey(key);
    else status.textContent = '暂不支持这个按键，请换一个键或点上方键鼠图。';
  }, true);
  window.addEventListener('mousedown', e => {
    if (!dialog.open || !selected || e.button === 0) return;
    e.preventDefault(); e.stopImmediatePropagation();
    const key = ({ 1: 'MOUSE3', 2: 'MOUSE2', 3: 'MOUSE4', 4: 'MOUSE5' })[e.button];
    if (key) selectKey(key);
    else status.textContent = '暂不支持这个鼠标按键，请换一个键。';
  }, true);
  dialog.addEventListener('contextmenu', e => { if (selected) e.preventDefault(); });
  devices.addEventListener('wheel', e => {
    if (!selected || !e.deltaY) return;
    e.preventDefault();
    selectKey(e.deltaY < 0 ? 'MWHEELUP' : 'MWHEELDOWN');
  }, { passive: false });
  for (const type of ['mouseup', 'auxclick']) window.addEventListener(type, e => {
    if (dialog.open && [1, 3, 4].includes(e.button)) e.preventDefault();
  }, true);
})();
