// Local to the host window. Only the validated mode values go to the room.
(() => {
  'use strict';
  const { economy, tiers, types, presets, id, read, node, button } = window.CaorenSettings;
  const modes = { random: '随机乱斗', chaos: '规则轮盘' };
  const prefix = 'CTP1.';
  const fail = message => { throw new Error(message); };
  const record = value => value && typeof value === 'object' && !Array.isArray(value);
  const exactKeys = (value, keys) => record(value) && Object.keys(value).length === keys.length &&
    keys.every(key => Object.hasOwn(value, key));

  function presetName(raw, mode) {
    const name = typeof raw === 'string' && raw.trim().normalize();
    if (!name || name.length > 40 || /[\u0000-\u001f\u007f]/.test(name)) fail('请输入 1–40 个字符的预设名称。');
    if (Object.hasOwn(presets[mode], name) || name === '自定义') fail('这是内置预设名称，请换一个名称。');
    return name;
  }

  // read() deliberately repairs missing legacy room values. Saved/imported snapshots
  // must instead be complete and valid before any defaults are applied.
  function validate(mode, values) {
    if (!Object.hasOwn(modes, mode) || !exactKeys(values, Object.keys(read(mode)))) {
      fail('预设项目缺失或包含不支持的设置，请按当前版本重新保存。');
    }
    const number = (value, min, max) => typeof value === 'string' && /^(0|[1-9]\d*)$/.test(value)
      && Number(value) >= min && Number(value) <= max;
    if (mode === 'random') {
      for (const [key, label, , min, max] of economy) {
        if (!number(values[key], min, max)) fail(label + '须为 ' + min + '–' + max + ' 的整数。');
      }
    } else {
      if (!number(values.css_chaos_interval, 1, 5)) fail('轮换间隔须为 1–5 回合。');
      if (!['1', '0', 'true', 'false'].includes(values.css_chaos_recent)) fail('近期避重设置无效。');
      const weights = typeof values.css_chaos_weights === 'string' && values.css_chaos_weights.split('.');
      if (weights.length !== 5 || !weights.every(value => number(value, 0, 100)) ||
          weights.reduce((sum, value) => sum + Number(value), 0) !== 100) fail('五档概率须为整数，合计 100%。');
    }
    for (const [key, label, group] of types[mode]) {
      const pool = values[key];
      if (pool === 'all' || (group === 'modifiers' && pool === 'none')) continue;
      if (typeof pool !== 'string' || !pool || pool.length > 2048) fail(label + '列表无效。');
      const ids = pool.split('.');
      const allowed = new Set(window.CaorenCatalog[group].map(id));
      const missing = ids.filter(item => !allowed.has(item));
      if (missing.length) fail(label + '中有已失效的项目：' + missing.join('、').slice(0, 120));
      if (new Set(ids).size !== ids.length) fail(label + '含有重复项目。');
      if (group === 'cards' && ids.length < 3) fail('卡池至少保留 3 张不同的卡牌。');
    }
    return read(mode, values);
  }

  function snapshot(mode, raw) {
    return validate(mode, { ...read(mode), ...raw });
  }

  function parse(entry, mode) {
    if (!exactKeys(entry, ['version', 'mode', 'name', 'values']) || entry.version !== 1) {
      fail('预设格式或版本不受支持，请更新客户端或重新分享。');
    }
    if (entry.mode !== mode) fail('该预设不属于' + modes[mode] + '，请先切换到对应模式。');
    return { version: 1, mode, name: presetName(entry.name, mode), values: validate(mode, entry.values) };
  }

  function encode(entry) {
    const bytes = new TextEncoder().encode(JSON.stringify(parse(entry, entry.mode)));
    return prefix + btoa(String.fromCharCode(...bytes)).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '');
  }

  function decode(code, mode) {
    const text = code.trim();
    if (text.length > 8192 || !text.startsWith(prefix) || !/^[\w-]+$/.test(text.slice(prefix.length))) {
      fail('分享码格式或版本不受支持，请完整复制。');
    }
    let entry;
    try {
      const binary = atob(text.slice(prefix.length).replaceAll('-', '+').replaceAll('_', '/'));
      const bytes = Uint8Array.from(binary, char => char.charCodeAt(0));
      entry = JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
    } catch { fail('无法读取分享码，请检查是否复制完整。'); }
    return parse(entry, mode);
  }

  function library(storage, origin, identity, mode) {
    if (!origin || !identity || !Object.hasOwn(modes, mode)) fail('无法确认管理员身份。');
    const key = 'caoren.presets:' + JSON.stringify([origin, identity, mode]);
    let previous = storage.getItem(key);
    let entries;
    try {
      entries = previous === null ? [] : JSON.parse(previous);
      if (!Array.isArray(entries)) throw new Error();
    } catch { fail('本机预设库无法读取，已保留原数据。'); }

    function commit(next) {
      if (previous !== storage.getItem(key)) fail('本机列表已变化，请重新打开我的预设。');
      const serialized = JSON.stringify(next);
      try { storage.setItem(key, serialized); }
      catch { fail('无法写入本机存储，请检查可用空间。'); }
      previous = serialized;
      entries = next;
    }
    return {
      list: () => entries.slice(),
      save(entry, replace = false) {
        const safe = parse(entry, mode);
        const index = entries.findIndex(item => item?.name === safe.name);
        if (index >= 0 && !replace) return false;
        const next = entries.slice();
        if (index < 0) next.push(safe);
        else next[index] = safe;
        commit(next);
        return true;
      },
      remove(entry) {
        const index = entries.indexOf(entry);
        if (index < 0) fail('未找到该预设。');
        commit(entries.filter((_, i) => i !== index));
      },
    };
  }

  function preview(mode, values) {
    const fields = node('dl', '', 'es-summary');
    const field = (label, text) => fields.append(node('dt', label), node('dd', text));
    if (mode === 'random') {
      for (const [key, label] of economy) field(label, values[key]);
    } else {
      const weights = values.css_chaos_weights.split('.');
      field('五档概率', tiers.map((name, i) => name + ' ' + weights[i] + '%').join('、'));
      field('玩法轮换', '每 ' + values.css_chaos_interval + ' 回合');
      field('近期避重', values.css_chaos_recent === '1' ? '开启' : '关闭');
    }
    for (const [key, label, group] of types[mode]) {
      const pool = values[key];
      const items = window.CaorenCatalog[group];
      const selected = new Set(pool.split('.'));
      const names = items.filter(item => selected.has(id(item))).map(item => item.name);
      field(label, pool === 'all' ? '全部启用（' + items.length + '）' :
        pool === 'none' ? '全部关闭' : names.length + ' / ' + items.length + '：' + names.join('、'));
    }
    return fields;
  }

  function showLibrary(dialog, mode, current, store, run, apply, shared) {
    const body = node('div', '', 'es-body');
    const actions = node('div', '', 'es-tools');
    const status = node('span');
    status.setAttribute('role', 'status');
    const close = button('关闭', () => dialog.close());
    dialog.append(node('h2', '我的预设 · ' + modes[mode]), body, actions);

    function page(...buttons) {
      body.replaceChildren();
      status.textContent = '';
      actions.replaceChildren(status, ...buttons);
      body.scrollTop = 0;
    }
    const back = () => button('返回列表', () => list());
    const primary = (label, click) => button(label, click, 'primary-btn');
    function list(message = '') {
      page(close);
      const tools = node('div', '', 'es-tools');
      tools.append(primary('保存当前设置', () => saveAs(current)), button('导入分享码', importCode));
      body.append(tools, node('p', '仅保存在本机当前站点的管理员账号下。换设备时可用分享码导入。', 'es-note'));
      const entries = store.list();
      if (!entries.length) body.append(node('p', '还没有预设。调整好玩法后，点击「保存当前设置」。'));
      for (const entry of entries) {
        const row = node('div', '', 'es-preset-row');
        const name = typeof entry?.name === 'string' ? entry.name : '无法读取的预设';
        row.append(node('strong', name));
        try {
          const safe = parse(entry, mode);
          row.append(button('复制分享码', () => share(safe)), primary('预览', () => review(safe)));
        } catch (error) { row.append(node('span', error.message, 'es-note')); }
        row.append(button('删除', () => {
          page(back(), button('确认删除', () => run(() => {
            store.remove(entry);
            list('已从本机删除。');
          })));
          body.append(node('p', '删除本机预设「' + name + '」？当前房间设置会保留。'));
        }));
        body.append(row);
      }
      status.textContent = message;
    }

    function saveAs(values, suggested = '') {
      const input = node('input');
      input.placeholder = '预设名称';
      input.setAttribute('aria-label', input.placeholder);
      input.maxLength = 40;
      input.value = suggested;
      const save = primary(suggested ? '另存到本机' : '保存到本机', () => run(() => {
        const entry = { version: 1, name: presetName(input.value, mode), mode, values };
        if (store.save(entry)) return list('已保存到本机。');
        page(button('返回修改', () => saveAs(values, entry.name)), primary('确认覆盖', () => run(() => {
          store.save(entry, true);
          list('已覆盖本机预设。');
        })));
        body.append(node('p', '已有同名预设「' + entry.name + '」，要用以下设置覆盖吗？'), preview(mode, values));
      }));
      page(back(), save);
      body.append(input, node('p', '保存面板上的整套数值，未填写的项目也固定为面板默认值。', 'es-note'), preview(mode, values));
      input.focus();
      input.select();
    }

    function importCode() {
      const input = node('textarea');
      input.placeholder = '粘贴完整分享码';
      input.setAttribute('aria-label', input.placeholder);
      input.spellcheck = false;
      page(back(), primary('预览分享码', () => {
        try {
          const entry = decode(input.value, mode);
          saveAs(entry.values, entry.name);
        } catch (error) { status.textContent = error.message; }
      }));
      body.append(input);
      input.focus();
    }

    async function share(entry) {
      const code = encode(entry);
      try {
        await navigator.clipboard.writeText(code);
        status.textContent = '分享码已复制。';
      } catch {
        const input = node('textarea');
        input.readOnly = true;
        input.value = code;
        input.setAttribute('aria-label', '分享码');
        page(back());
        body.append(node('p', '请按 Ctrl+C 复制分享码。'), input);
        input.focus();
        input.select();
      }
    }

    function review(entry) {
      page(back(), primary(shared ? '应用到本服' : '应用到本局', () => run(() => apply(validate(mode, entry.values)))));
      const effect = shared ? '替换本服当前模式的整套设置，所有管理员共用，跨局保留。' : '应用后将替换本模式的整套设置，不会自动开赛。';
      body.append(node('strong', entry.name), node('p', effect, 'es-note'),
        preview(mode, entry.values));
    }
    list();
  }

  function attach(root, mode, raw, context) {
    if (!Object.hasOwn(modes, mode) || !window.CaorenCatalog || root.querySelector('#open-entertainment-presets')) return;
    const notice = node('p', '', 'es-note');
    notice.setAttribute('role', 'status');
    const open = button('我的预设　›', start);
    open.id = 'open-entertainment-presets';
    root.append(open, notice);

    async function start() {
      if (root.querySelector('dialog[open]') || open.disabled) return;
      const dialog = node('dialog', '', 'es-dialog es-presets');
      dialog.setAttribute('aria-label', '我的预设');
      const active = () => dialog.open && open.isConnected;
      let identity;
      let pending = false;
      let current;
      async function verify() {
        context.check();
        let room;
        try {
          const response = await fetch('/api/player-center/desktop-room', {
            credentials: 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(8000),
          });
          if (response.ok) room = await response.json();
        } catch { fail('暂时无法核对房间状态，请稍后重试。'); }
        context.check();
        const state = room?.state;
        if (!room?.success || !room.canHost || !room.hosting ||
            typeof room.identityId !== 'string' || !room.identityId || (identity && room.identityId !== identity) ||
            state?.sessionId !== context.sessionId || state.matchId !== context.matchId ||
            state.players?.[context.playerId]?.role !== 'Admin' || state.phase !== 'Lobby' ||
            state.matchOptions?.gameModeId !== mode || !room.modes?.some(item => item.id === mode && item.available)) {
          fail('管理员身份或房间已变化，请重新进入。');
        }
        if (JSON.stringify(snapshot(mode, state.matchOptions.gameModeCvarOverrides)) !== JSON.stringify(current)) {
          fail('房间设置已变化，请刷新后重新预览。');
        }
        identity = room.identityId;
      }
      function dismiss(error) {
        if (!active()) return;
        dialog.close();
        notice.textContent = error.message || '无法读取预设，请重试。';
      }
      async function run(action) {
        if (pending || !active()) return;
        pending = true;
        dialog.inert = true;
        dialog.querySelector('[role=status]').textContent = '正在核对房间…';
        try {
          try { await verify(); }
          catch (error) { return dismiss(error); }
          if (active()) await action();
        } catch (error) {
          if (active()) dialog.querySelector('[role=status]').textContent = error.message;
        } finally {
          pending = false;
          dialog.inert = false;
        }
      }
      async function apply(values) {
        dialog.querySelector('[role=status]').textContent = '等待房间确认…';
        await context.apply(values, active);
        if (active()) {
          notice.textContent = context.shared ? '已应用到本服。' : '已应用到本局。';
          dialog.close();
        }
      }
      const recheck = () => {
        if (active() && !pending) void verify().catch(dismiss);
      };
      const logout = event => { if (!event.detail?.active) dialog.close(); };
      dialog.onclose = () => {
        window.removeEventListener('focus', recheck);
        window.removeEventListener('caoren:player-center-session', logout);
        dialog.remove();
      };
      dialog.oncancel = event => { if (pending) event.preventDefault(); };
      open.disabled = true;
      notice.textContent = '正在读取预设…';
      try {
        current = snapshot(mode, raw);
        await verify();
        notice.textContent = '';
        if (!open.isConnected || root.querySelector('dialog[open]')) return;
        const store = library(localStorage, location.origin, identity, mode);
        showLibrary(dialog, mode, current, store, run, apply, context.shared);
        root.append(dialog);
        dialog.showModal();
        window.addEventListener('focus', recheck);
        window.addEventListener('caoren:player-center-session', logout);
      } catch (error) {
        if (open.isConnected) notice.textContent = error.message || '无法读取预设，请重试。';
      } finally { open.disabled = false; }
    }
  }

  window.CaorenPresets = { attach, snapshot, validate, encode, decode, library };
})();
