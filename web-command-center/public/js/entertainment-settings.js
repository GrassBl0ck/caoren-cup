// Used by both authenticated room views. Only send the section the host changed.
(() => {
  'use strict';
  const economy = [
    ['css_random_income', '每回合基础强化券', 4, 1, 20],
    ['css_random_cap', '表现奖励上限', 4, 0, 10],
    ['css_random_buys', '每回合购买次数', 2, 1, 5],
    ['css_random_free', '每回合免费刷新', 1, 0, 5],
    ['css_random_exchanges', '每回合兑换次数', 3, 0, 10],
    ['css_random_upgrade', '定向升级间隔（回合，0 关闭）', 4, 0, 12],
    ['css_random_freeze', '普通冻结（秒）', 25, 15, 60],
    ['css_random_extra', '定向升级额外时间（秒）', 10, 0, 30],
  ];
  const presets = {
    random: { 标准乱斗: [4, 4, 2, 1, 3, 4], 富豪乱斗: [8, 4, 3, 2, 5, 2], 穷鬼乱斗: [3, 2, 2, 1, 1, 6] },
    chaos: { 原汁原味: [100, 0, 0, 0, 0], 标准轮盘: [15, 25, 35, 20, 5],
      疯狂轮盘: [0, 10, 30, 40, 20], 彻底疯狂: [0, 0, 0, 0, 100] },
  };
  const types = {
    random: [['css_random_cards', '卡池管理', 'cards']],
    chaos: [['css_chaos_games', '完整玩法', 'games'], ['css_chaos_mods', '随机小修改', 'modifiers']],
  };
  const tiers = ['原味', '轻变', '混搭', '狂欢', '暴走'];
  const quality = { B: '蓝色', A: '紫色', S: '金色' };
  const victory = { bomb: '爆破', points: '团队积分', kills: '团队击杀', freeze: '特殊目标' };
  const id = item => item.key || item.id;
  const category = item => victory[item.win] || item.category;
  const describe = item => [
    item.description || item.hint,
    ...(item.levels || []).map((level, i) => '等级 ' + (i + 1) + '：' + (level.detailed || level.standard || level.simple)),
  ].filter(Boolean).join('\n');
  const presetValues = (mode, label) => {
    const values = presets[mode][label];
    if (mode === 'chaos') return { css_chaos_weights: values.join('.') };
    return Object.fromEntries(values.map((value, index) => [economy[index][0], String(value)]));
  };

  function numericValue(raw, fallback, min, max) {
    return /^\d+$/.test(raw) && Number(raw) >= min && Number(raw) <= max ? String(Number(raw)) : String(fallback);
  }

  function read(mode, raw = {}) {
    const values = {};
    if (mode === 'random') {
      for (const [key, , fallback, min, max] of economy) values[key] = numericValue(raw[key], fallback, min, max);
    } else {
      values.css_chaos_interval = numericValue(raw.css_chaos_interval, 1, 1, 5);
      values.css_chaos_recent = ['0', 'false'].includes(raw.css_chaos_recent) ? '0' : '1';
      const weights = String(raw.css_chaos_weights).split('.');
      values.css_chaos_weights = weights.length === 5 && weights.every(w => /^\d+$/.test(w))
        && weights.reduce((sum, w) => sum + Number(w), 0) === 100 ? weights.join('.') : '15.25.35.20.5';
    }
    for (const [key] of types[mode]) values[key] = raw[key] || 'all';
    return values;
  }

  function presetName(mode, values) {
    return Object.keys(presets[mode]).find(label =>
      Object.entries(presetValues(mode, label)).every(([k, value]) => values[k] === value)) || '自定义';
  }

  function selectedIds(items, value) {
    if (value === 'all') return new Set(items.map(id));
    return new Set(value === 'none' ? [] : value.split('.'));
  }

  function poolMessage(key, items, selected) {
    if (key === 'css_chaos_games') return !selected.size ? '请至少启用一套完整玩法。' : '';
    if (key === 'css_chaos_mods') return selected.size === 0 ? '只抽完整玩法，不叠加随机小修改。' : '';
    if (selected.size < 3) return '开局至少需要 3 张不同的卡牌。';
    if (selected.size === items.length) return '';
    const missing = Object.keys(quality).filter(q => !items.some(item => item.quality === q && selected.has(id(item))));
    return (missing.length ? '已禁用' + missing.map(q => quality[q]).join('、') + '，抽取概率将重新分配。' : '')
      + (missing.includes('B') ? '取消首蓝保底。' : '保留首蓝保底。') + '无法满足的保底将跳过。';
  }

  function node(tag, text, className) {
    const element = document.createElement(tag);
    if (text) element.textContent = text;
    if (className) element.className = className;
    return element;
  }

  function button(text, onClick, className) {
    const control = node('button', text, className);
    control.type = 'button';
    control.onclick = onClick;
    return control;
  }

  function select(labels, title) {
    const control = node('select');
    control.setAttribute('aria-label', title);
    for (const label of labels) control.append(node('option', label));
    return control;
  }

  function editPool(body, items, key, values, apply, status) {
    const chosen = selectedIds(items, values[key]);
    const search = node('input');
    search.type = 'search';
    search.placeholder = '搜索名称或效果';
    search.setAttribute('aria-label', search.placeholder);
    const all = '全部分类';
    const group = select([all, ...new Set(items.map(category))], '分类');
    const tools = node('div', '', 'es-tools');
    const list = node('div', '', 'es-catalog');
    const count = node('strong');
    const empty = node('p', '没有符合条件的项目。');
    const rows = items.map(item => {
      const label = node('label');
      const box = node('input');
      box.type = 'checkbox';
      box.onchange = () => toggle([item], box.checked);
      const text = node('span', item.name);
      text.append(node('small', [quality[item.quality], category(item), item.scope].filter(Boolean).join(' · ')));
      label.append(box, text);
      const row = node('div', '', 'es-entry');
      const details = node('details');
      const description = describe(item);
      details.append(node('summary', '详情'), node('p', description));
      row.append(label, details);
      list.append(row);
      return { item, box, row, searchText: (item.name + description).toLowerCase() };
    });
    function filter() {
      const query = search.value.trim().toLowerCase();
      for (const row of rows) {
        row.row.hidden = (group.value !== all && category(row.item) !== group.value) || !row.searchText.includes(query);
      }
      empty.hidden = rows.some(row => !row.row.hidden);
    }
    const batch = node('div', '', 'es-tools');
    const groups = key === 'css_random_cards' ? Object.keys(quality) : [...new Set(items.map(category))];
    const toggles = groups.map(groupName => {
      const subset = items.filter(item => key === 'css_random_cards' ? item.quality === groupName : category(item) === groupName);
      const label = node('label');
      const box = node('input');
      box.type = 'checkbox';
      box.onchange = () => toggle(subset, box.checked);
      const text = node('span');
      label.append(box, text);
      batch.append(label);
      return () => {
        const selected = subset.filter(item => chosen.has(id(item))).length;
        box.checked = selected === subset.length;
        box.indeterminate = selected > 0 && !box.checked;
        text.textContent = (quality[groupName] || groupName) + ' ' + selected + '/' + subset.length;
      };
    });
    function toggle(subset, enabled) {
      for (const item of subset) {
        if (enabled) chosen.add(id(item));
        else chosen.delete(id(item));
      }
      for (const { item, box } of rows) box.checked = chosen.has(id(item));
      for (const refresh of toggles) refresh();
      count.textContent = '已启用 ' + chosen.size + ' / ' + items.length;
      status.textContent = poolMessage(key, items, chosen);
      apply.disabled = key === 'css_random_cards' ? chosen.size < 3 : key === 'css_chaos_games' && !chosen.size;
    }
    const visible = () => rows.filter(row => !row.row.hidden).map(row => row.item);
    const enableAll = () => toggle(items, true);
    tools.append(search, group, button('启用筛选结果', () => toggle(visible(), true)),
      button('禁用筛选结果', () => toggle(visible(), false)));
    const actions = node('div', '', 'es-tools');
    actions.append(count, button('全部启用', enableAll), button('全部取消', () => toggle(items, false)),
      button('恢复默认', () => { search.value = ''; group.value = all; filter(); enableAll(); }));
    body.append(actions, tools, batch, empty, list);
    search.oninput = group.onchange = filter;
    filter();
    toggle([], false);
    return () => {
      const ids = items.map(id).filter(itemId => chosen.has(itemId));
      return { [key]: ids.length === items.length ? 'all' : ids.join('.') || 'none' };
    };
  }

  function advanced(body, mode, values, apply, status) {
    const fields = node('div', '', 'es-fields');
    const numbers = [];
    const number = (label, value, min, max) => {
      const input = node('input');
      Object.assign(input, { type: 'number', value, min, max, step: '1', required: true });
      const wrap = node('label', label);
      wrap.append(input);
      fields.append(wrap);
      numbers.push(input);
      return input;
    };
    body.append(fields);
    let weights = [];
    let result;
    if (mode === 'random') {
      const entries = economy.map(([key, label, , min, max]) => [key, number(label, values[key], min, max)]);
      body.append(node('p', '关闭定向升级后，仍可通过购买重复卡牌升级。'));
      result = () => Object.fromEntries(entries.map(([key, input]) => [key, String(input.valueAsNumber)]));
    } else {
      const interval = number('玩法轮换间隔（回合）', values.css_chaos_interval, 1, 5);
      const recent = node('input');
      recent.type = 'checkbox';
      recent.checked = values.css_chaos_recent === '1';
      const wrap = node('label');
      wrap.append(recent, node('span', '防止近期重复'));
      fields.append(wrap);
      weights = values.css_chaos_weights.split('.').map((value, i) => number(tiers[i] + '（%）', value, 0, 100));
      body.append(node('p', '没有兼容组合时将降档抽取。“注意脚底”会完成两回合身份互换后再轮换。'));
      result = () => ({
        css_chaos_interval: String(interval.valueAsNumber), css_chaos_recent: recent.checked ? '1' : '0',
        css_chaos_weights: weights.map(input => input.valueAsNumber).join('.'),
      });
    }
    function validate() {
      const invalid = numbers.find(input => !input.validity.valid);
      const total = weights.reduce((sum, input) => sum + input.valueAsNumber, 0);
      apply.disabled = !!invalid || (weights.length > 0 && total !== 100);
      status.textContent = invalid ? '请输入 ' + invalid.min + '–' + invalid.max + ' 之间的整数。'
        : weights.length ? '五档合计 ' + total + '%（须为 100%）' : '';
    }
    fields.oninput = validate;
    validate();
    return result;
  }

  function sync(root, mode, raw, save, sessionId, sharedVersion, recovery = false) {
    if (!root) return;
    const enabled = mode === 'random' || mode === 'chaos';
    const values = enabled && read(mode, raw);
    const signature = JSON.stringify([sessionId, mode, values, sharedVersion, recovery]);
    root.hidden = !enabled;
    if (root.dataset.signature === signature) return;
    root.dataset.signature = signature;
    root.querySelector('dialog[open]')?.close();
    root.replaceChildren();
    if (!enabled) return;
    if (recovery) {
      root.append(node('p', '本服已保存的设置损坏或包含失效项目，恢复前无法开赛。', 'es-note'));
      addReset();
      return;
    }
    const catalog = window.CaorenCatalog;
    if (!catalog || types[mode].some(([, , key]) => !catalog[key]?.length)) {
      root.textContent = '未载入玩法图鉴，请刷新后再设置。';
      return;
    }
    const label = mode === 'random' ? '玩法预设' : '疯狂程度';
    const choice = select([...Object.keys(presets[mode]), '自定义'], label);
    const current = presetName(mode, values);
    choice.value = current;
    const quick = node('label', label);
    quick.append(choice);
    root.append(quick);
    function edit(title, key, items) {
      const dialog = node('dialog', '', 'es-dialog');
      dialog.setAttribute('aria-label', title);
      const body = node('div', '', 'es-body');
      const actions = node('div', '', 'es-tools');
      const status = node('span');
      status.setAttribute('role', 'status');
      const apply = button('应用设置', () => {
        const changes = collect();
        dialog.close();
        save(changes);
      }, 'primary primary-btn');
      actions.append(status, button('取消', () => dialog.close()), apply);
      dialog.append(node('h2', title), body, actions);
      const collect = key ? editPool(body, items, key, values, apply, status)
        : advanced(body, mode, values, apply, status);
      root.append(dialog);
      dialog.onclose = () => dialog.remove();
      dialog.showModal();
    }
    choice.onchange = () => {
      const next = choice.value;
      choice.value = current;
      if (next === '自定义') edit('高级设置');
      else save(presetValues(mode, next));
    };
    for (const [key, title, data] of types[mode]) {
      const items = catalog[data];
      const selected = selectedIds(items, values[key]);
      root.append(button(title + '　' + selected.size + ' / ' + items.length + ' 已启用　›',
        () => edit(title, key, items)));
      const note = poolMessage(key, items, selected);
      if (note) root.append(node('p', note, 'es-note'));
    }
    root.append(button('高级设置　›', () => edit('高级设置')));
    if (sharedVersion) addReset();
    function addReset() {
      const name = mode === 'random' ? '随机乱斗' : '规则轮盘';
      root.append(node('p', '本服所有管理员共用，修改后跨局保留。', 'es-note'));
      root.append(button('恢复服主配置', () => {
        if (root.querySelector('dialog[open]')) return;
        const dialog = node('dialog', '', 'es-dialog');
        dialog.setAttribute('aria-label', '恢复服主配置');
        const body = node('div', '', 'es-body');
        const action = recovery ? '保留损坏文件的备份，再将' : '将';
        body.append(node('p', action + '本服「' + name + '」恢复到服主原配置，未配置的项目使用插件默认值。不会删除我的预设。'));
        const actions = node('div', '', 'es-tools');
        actions.append(button('取消', () => dialog.close()), button('确认恢复', () => {
          if (!dialog.open || root.dataset.signature !== signature) return;
          dialog.close();
          save(undefined, true);
        }, 'primary primary-btn'));
        dialog.append(node('h2', '恢复服主配置'), body, actions);
        dialog.onclose = () => dialog.remove();
        root.append(dialog);
        dialog.showModal();
      }));
    }
  }

  window.CaorenSettings = {
    sync, read, presetName, presetValues, poolMessage,
    economy, tiers, types, presets, id, node, button,
  };
})();
