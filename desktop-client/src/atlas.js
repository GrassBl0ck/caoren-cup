'use strict';

(() => {
  const library = window.CaorenCatalog;
  const images = window.AtlasImages;
  const el = name => document.getElementById('atlas-' + name);
  const dialog = document.getElementById('atlas');
  const items = el('items');
  const entry = el('entry');
  const query = el('search');
  const grade = el('grade');
  const category = el('type');
  const experience = el('experience');
  const sections = ['cards', 'games', 'modifiers'];
  const lookup = new Map(sections.flatMap(section => library[section].map(row => [row.id, { section, row }])));
  const grades = { S: '金色', A: '紫色', B: '蓝色' };
  const trail = [];
  let section = 'cards';
  let selected;
  let personal;
  let request = 0;

  const itemKey = row => section === 'cards' ? row.key : row.id;
  const record = row => personal?.progress[section][itemKey(row)];
  const missing = () => personal?.gaps.includes(section);

  function status(row) {
    const played = record(row);
    if (!played) return missing() ? '待确认' : '未体验';
    if (played.maxed) return '曾满级';
    return played.level && row.maxLevel > 1 ? '最高 ' + played.level + ' 级' : '已体验';
  }

  function progress() {
    if (!personal) return;
    const all = library[section];
    const seen = all.filter(record).length;
    const maxed = all.filter(row => record(row)?.maxed).length;
    experience.hidden = false;
    experience.options[2].textContent = missing() ? '待确认' : '未体验';
    experience.options[3].hidden = section !== 'cards';
    el('summary').textContent = (missing() ? '已确认 ' : '已体验 ') + seen + ' / ' + all.length;
    const source = missing() ? '旧档缺项，未确认的条目单独标记' : '仅统计本人的有效战绩';
    el('source').textContent = (section === 'cards' ? '曾满级 ' + maxed + ' 张 · ' : '') + source;
  }

  function resetProgress() {
    request++;
    personal = undefined;
    experience.hidden = true;
    el('summary').textContent = el('source').textContent = '';
  }

  async function openAtlas(id) {
    resetProgress();
    const current = request;
    const records = window.CupRecords;
    const available = records?.available();
    el('summary').textContent = available ? '正在读取个人进度…' : '登录并关联 Steam 后可查看进度';
    list(id);
    if (!dialog.open) dialog.showModal();
    query.focus();
    if (!available) return;
    try {
      const data = await records.atlas();
      if (current !== request || !dialog.open) return;
      if (!data.progress || !Array.isArray(data.gaps)) throw Error('unavailable');
      personal = data;
      const scroll = entry.scrollTop;
      const prior = selected?.id;
      list(prior);
      if (prior === selected?.id) entry.scrollTop = scroll;
    } catch {
      if (current !== request || !dialog.open) return;
      resetProgress();
      el('summary').textContent = '个人进度暂不可用';
      el('source').textContent = '请确认 Steam 已关联，或稍后重新打开图鉴。';
    }
  }

  function node(tag, text, className) {
    const element = document.createElement(tag);
    if (text) element.textContent = text;
    if (className) element.className = className;
    return element;
  }

  function icon(row) {
    const image = node('img');
    image.alt = '';
    image.src = images[row.id];
    return image;
  }

  function describe(row) {
    if (row.quality) return [grades[row.quality], row.category, row.scope,
      row.active ? '主动' : '被动', row.cost + ' 券'].join(' · ');
    return row.impact ? row.category + ' · 影响力 ' + row.impact : row.category;
  }

  function categories() {
    const available = new Set(library[section].flatMap(row => [row.category, row.secondaryCategory]).filter(Boolean));
    if (section === 'cards') ['主动', '被动', '团队'].forEach(value => available.add(value));
    category.replaceChildren(new Option('全部类型', ''), ...[...available].map(name => new Option(name, name)));
    grade.hidden = section !== 'cards';
    for (const tab of dialog.querySelectorAll('[data-atlas]')) {
      tab.setAttribute('aria-pressed', String(tab.dataset.atlas === section));
    }
  }

  function matches(row) {
    const type = category.value;
    if (personal && experience.value) {
      const played = record(row);
      if (experience.value === 'new' && played) return false;
      if (experience.value === 'played' && !played) return false;
      if (experience.value === 'maxed' && !played?.maxed) return false;
    }
    if (grade.value && grade.value !== row.quality) return false;
    if (type && ![row.category, row.secondaryCategory, row.scope, row.active ? '主动' : '被动'].includes(type)) return false;
    const needle = query.value.trim().toLowerCase();
    return !needle || [row.name, row.id, row.description, row.hint, ...(row.notes || []),
      ...(row.levels || []).map(level => level.detailed)]
      .some(value => value?.toLowerCase().includes(needle));
  }

  function follow(id) {
    const next = lookup.get(id);
    if (!next) return;
    if (trail.length >= 32) trail.shift();
    trail.push({ section, id: selected?.id, search: query.value, grade: grade.value,
      type: category.value, experience: experience.value, list: items.scrollTop, body: entry.scrollTop });
    switchSection(next.section, id);
    entry.focus({ preventScroll: true });
  }

  function back() {
    const prior = trail.pop();
    if (!prior) return;
    section = prior.section;
    categories();
    query.value = prior.search;
    grade.value = prior.grade;
    category.value = prior.type;
    experience.value = prior.experience;
    list(prior.id);
    items.scrollTop = prior.list;
    entry.scrollTop = prior.body;
    entry.focus({ preventScroll: true });
  }

  function show(row) {
    selected = row;
    for (const button of items.children) button.setAttribute('aria-current', String(button.dataset.id === row?.id));
    entry.replaceChildren();
    entry.scrollTop = 0;
    if (trail.length) {
      const action = node('button', '← 返回上一条', 'atlas-back');
      action.onclick = back;
      entry.append(action);
    }
    if (!row) {
      entry.append(node('h3', '没有匹配的条目'), node('p', '请更换关键词或筛选条件。'));
      return;
    }
    const head = node('header', '', 'atlas-intro');
    head.dataset.grade = row.quality || '';
    const title = node('div');
    title.append(node('h3', row.name), node('p', describe(row)));
    head.append(icon(row), title);
    entry.append(head);
    const info = node('div', '', 'atlas-personal');
    if (personal) {
      const played = record(row);
      if (played) {
        const summary = status(row) + ' · ' + played.matches + ' 场 · ' + played.rounds + ' 回合';
        const history = node('button', '查看相关战绩');
        history.onclick = () => { dialog.close(); window.CupRecords.experience(section, row); };
        info.append(node('strong', summary), history);
      } else info.append(node('span', status(row)));
    }
    if (section === 'cards' && window.CupRecords?.available()) {
      const usage = node('button', '使用记录与收藏');
      usage.onclick = () => { dialog.close(); window.CupRecords.card(row); };
      info.append(usage);
    }
    if (info.childElementCount) entry.append(info);
    if (row.levels) {
      const levels = node('div', '', 'atlas-levels');
      row.levels.forEach((level, index) => {
        const panel = node('section');
        panel.append(node('h4', '等级 ' + (index + 1)), node('p', level.detailed));
        levels.append(panel);
      });
      entry.append(levels);
    } else entry.append(node('p', row.description, 'atlas-rule'));
    for (const note of row.notes) entry.append(node('p', note, 'atlas-note'));
    if (row.links.length) {
      const related = node('div', '', 'atlas-links');
      entry.append(node('h4', section === 'games' ? '允许搭配' : '联动与限制'), related);
      for (const id of row.links) {
        const target = lookup.get(id).row;
        const link = node('button', target.name);
        link.onclick = () => follow(id);
        related.append(link);
      }
    }
  }

  function list(id) {
    progress();
    const rows = library[section].filter(matches);
    el('count').textContent = rows.length + ' 项';
    const fragment = document.createDocumentFragment();
    for (const row of rows) {
      const button = node('button');
      button.dataset.id = row.id;
      button.dataset.grade = row.quality || '';
      button.append(icon(row), node('span', row.name));
      if (personal) button.append(node('small', status(row), record(row) ? 'atlas-seen' : ''));
      button.onclick = () => show(row);
      fragment.append(button);
    }
    items.replaceChildren(fragment);
    show(rows.find(row => row.id === id) || rows[0]);
    items.scrollTop = 0;
    if (id) items.querySelector('[aria-current=true]')?.scrollIntoView({ block: 'nearest' });
  }

  function switchSection(name, id) {
    section = name;
    categories();
    grade.value = query.value = experience.value = '';
    list(id);
  }

  for (const tab of dialog.querySelectorAll('[data-atlas]')) tab.onclick = () => {
    trail.length = 0;
    switchSection(tab.dataset.atlas);
  };
  query.oninput = grade.onchange = category.onchange = experience.onchange = () => list();
  categories();
  el('open').onclick = () => {
    openAtlas(selected?.id);
  };
  el('close').onclick = () => dialog.close();

  // A missing Steam snapshot is not evidence of an unbound key.
  const checked = new Set();
  let active;
  document.addEventListener('caoren-keys-loaded', event => {
    if (event.detail.steamId === active) el('bind-tip').hidden = true;
  });
  async function checkBindings(mode, steam) {
    if (active !== steam) el('bind-tip').hidden = true;
    active = mode === 'random' ? steam : null;
    if (!active) { el('bind-tip').hidden = true; return; }
    if (checked.has(steam) || !window.caorenDesktop?.keybinds) return;
    checked.add(steam);
    try {
      const model = await window.caorenDesktop.keybinds('list');
      if (active !== steam || model.error || model.readError || model.steamId !== steam) return;
      const slots = model.actions.filter(item => /^rb-[123]$/.test(item.id));
      if (slots.length === 3 && slots.every(item => item.key == null || item.key === '')) el('bind-tip').hidden = false;
    } catch { /* Do not block joining when Steam is unavailable. */ }
  }
  el('dismiss').onclick = () => { el('bind-tip').hidden = true; };
  el('bind').onclick = () => {
    el('bind-tip').hidden = true;
    document.getElementById('keybinds-open').click();
  };
  window.CaorenAtlas = {
    checkBindings,
    clearProgress() {
      resetProgress();
      trail.length = 0;
      experience.value = '';
      if (dialog.open) dialog.close();
      items.replaceChildren();
      entry.replaceChildren();
    },
    resume() { openAtlas(selected?.id); },
    showCard(key) {
      const row = library.cards.find(item => item.key === key);
      if (!row) return;
      trail.length = 0;
      section = 'cards';
      categories();
      grade.value = query.value = experience.value = '';
      openAtlas(row.id);
    },
  };
})();
