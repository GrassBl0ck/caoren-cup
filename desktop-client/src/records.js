'use strict';
(() => {
  const el = (id) => document.getElementById('records' + (id ? '-' + id : ''));
  const dialog = el(),
    page = el('page'),
    tabs = el('tabs'),
    toast = el('toast');
  const modes = {
    competitive: '正式竞技',
    rush: 'RUSH',
    duel: '单挑',
    random: '随机乱斗',
    chaos: '规则轮盘',
    undercover: '卧底',
    unbalanced: '非对称竞技',
    infection: '生化',
    ability: '异能',
    legacy: '旧版本',
  };
  const titles = {
    competitive: '经济与武器',
    rush: '攻防表现',
    duel: '对手交锋',
    random: '构筑详情',
    chaos: '玩法回顾',
    ability: '职业与装备',
    undercover: '身份揭晓',
    unbalanced: '技能点记录',
    infection: '感染与生存',
  };
  const roles = { Detective: '侦探', Soldier: '士兵', Undercover: '卧底' };
  const labels = {
    mvp: 'MVP',
    cashSpent: '购买金额',
    matches: '场次',
    wins: '胜',
    losses: '负',
    draws: '平',
    rate: '胜率',
    kd: 'K/D',
    adr: 'ADR',
    hs: '爆头率',
    kills: '击杀',
    deaths: '死亡',
    assists: '助攻',
    damage: '伤害',
    roundKills: '单回合击杀',
    streak: '连胜',
    roundRun: '回合连胜',
    avgKills: '场均击杀',
    avgDamage: '场均伤害',
    rating: 'Rating',
    roundsPlayed: '参赛回合',
    headShotKills: '爆头',
    entryWins: '首杀',
    firstDeaths: '首死',
    flashAssists: '闪助',
    utilityDamage: '道具伤害',
    multi: '多杀回合',
    plants: '安包',
    defuses: '拆包',
    stars: '回合之星',
    abilityUses: '主动技能释放',
    abilityPurchases: '购买充能',
    coupons: '强化券收入',
    avgCoupons: '场均收入',
    spent: '消费',
    reroll: '刷新',
    blueBuy: '蓝卡购买',
    purpleBuy: '紫卡购买',
    goldBuy: '金卡购买',
    healTeam: '治疗',
    survivalSeconds: '守卫生存秒数',
    guardSeconds: '守卫参赛秒数',
    infectedSeconds: '感染者参赛秒数',
    points: '技能点消耗',
    buys: '购点次数',
    cost: '购点金额',
    together: '同队',
    against: '对阵',
    sharedWins: '共同获胜',
    togetherRun: '共同连胜',
    received: '收到助攻',
    taken: '受到伤害',
    headsTaken: '被爆头',
    infections: '感染',
    revives: '复活',
    reduced: '缩减秒数',
  };
  const catalog = (key) => window.CaorenCatalog.cards.find((c) => c.key === key);
  const chaosLabels = {
    chaosThrows: '道具投掷',
    chaosGrenadeKills: '投掷物击杀',
    chaosSpeedShots: '加速开火',
    chaosFirstKillMs: '最快首次击杀',
    chaosBlindKills: '黑屏击杀',
    chaosRamImpacts: '冲击触发',
    chaosRamKills: '冲撞击杀',
    chaosStreak: '最高连杀',
    chaosRewinds: '成功回溯',
    chaosTraps: '脚印弹敌',
    chaosTrapped: '踩中敌印',
    chaosBoosts: '脚印借力',
    chaosCloakMs: '隐身',
    chaosCloakCost: '隐身租金',
  };
  function chaosDetails(values) {
    const facts = [];
    for (const [key, label] of Object.entries(chaosLabels)) {
      const value = values?.[key];
      if (!Number.isFinite(value)) continue;
      const amount = key.endsWith('Ms') ? value / 1000 + ' 秒' : value;
      facts.push(label + ' ' + amount);
    }
    if (values?.measuredRounds && values.measuredRounds < values.rounds)
      facts.push('有记录 ' + values.measuredRounds + '/' + values.rounds + ' 回合');
    return facts.join(' · ') || '—';
  }
  function abilityDetails(line) {
    const uses = line.metrics?.abilityUses;
    const purchases = line.metrics?.abilityPurchases;
    return [
      line.detail || '—',
      uses === 1 ? '已释放' : uses === 0 ? '未释放' : '—',
      purchases === 1 ? '已购买' : purchases === 0 ? '未购买' : '—',
    ];
  }
  const date = (t) => new Date(t).toLocaleDateString('zh-CN');
  const clock = (t) => new Date(t).toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' });
  const time = (t) =>
    Number.isFinite(t) ? Math.floor(t / 60) + ':' + String(Math.floor(t % 60)).padStart(2, '0') : '—';
  const pct = (x, y) => (y > 0 ? ((100 * x) / y).toFixed(1) + '%' : '—');
  const number = (x) => (Number.isFinite(x) ? Math.round(x * 100) / 100 : '—');
  const node = (tag, text, cls) => {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text != null) n.textContent = text;
    return n;
  };
  function group(...children) {
    const n = node('div', null, 'rc-row');
    n.append(...children);
    return n;
  }
  function button(text, fn, active = false) {
    const b = node('button', text, active ? 'rc-on' : '');
    b.type = 'button';
    b.onclick = () => run(fn);
    return b;
  }
  function select(options, value, fn) {
    const s = node('select');
    for (const [key, label] of options) s.add(new Option(label, key));
    s.value = value ?? '';
    s.onchange = () => run(() => fn(s.value));
    return s;
  }
  function dateRange(days, onChange) {
    const range = select(
      [[0, '全部时间'], [7, '近 7 天'], [30, '近 30 天'], [90, '近 90 天']],
      days || 0,
      value => onChange(Number(value)),
    );
    range.setAttribute('aria-label', '时间范围');
    return range;
  }
  function grid(headers, rows) {
    const wrap = node('div', null, 'rc-scroll'),
      table = node('table');
    for (const [i, row] of [headers, ...rows].entries()) {
      const tr = node('tr');
      for (const cell of row) {
        const td = node(i ? 'td' : 'th');
        td.append(cell ?? '—');
        tr.append(td);
      }
      table.append(tr);
    }
    wrap.append(table);
    return wrap;
  }
  function metrics(values, keys = Object.keys(labels)) {
    const panel = node('div', null, 'rc-metrics');
    for (const k of keys) {
      if (values[k] == null) continue;
      const cell = node('div');
      const val = ['rate', 'hs'].includes(k) ? pct(values[k], 1) : number(values[k]);
      cell.append(node('small', labels[k] || k), node('strong', val));
      panel.append(cell);
    }
    return panel;
  }
  let identity,
    owner,
    profileScope,
    sessionEpoch = 0,
    epoch = 0,
    lastPoll = 0,
    home,
    last,
    selection,
    config = {},
    busy = false;
  let filters = {},
    index;
  const name = (id) => index?.people.find(([key]) => key === id)?.[1] || id || '—';
  // The lobby and atlas keep polling independently of the records dialog.
  async function sessionApi(action, params = {}) {
    const token = sessionEpoch;
    const { body } = await window.caorenDesktop.roomRequest('records', { ...params, action, owner });
    if (token !== sessionEpoch) throw Error('stale');
    if (!body.success) throw Error(body.error);
    return body;
  }
  async function api(action, params) {
    const token = epoch;
    const body = await sessionApi(action, params);
    if (token !== epoch) throw Error('stale');
    return body;
  }
  function setBusy(value) {
    busy = value;
    tabs.inert = page.inert = value;
    if (value) dialog.setAttribute('aria-busy', 'true');
    else dialog.removeAttribute('aria-busy');
  }
  function cancelView() {
    epoch++;
    setBusy(false);
  }
  async function run(fn) {
    if (busy) return;
    const token = epoch;
    setBusy(true);
    el('status').textContent = '';
    try {
      await fn();
    } catch (e) {
      if (token !== epoch) return;
      const text = {
        no_shared_match: '还没有共同参加过的比赛。',
        limit: '收藏已满 100 套。',
        name: '请输入 1～30 字的名称。',
        records_disabled: '战绩中心尚未开放，可使用「战绩与录像」。',
      };
      el('status').textContent = text[e.message] || '暂时无法读取，或你没有查看权限。';
      if (!tabs.childElementCount) tabs.append(button('重试读取战绩', () => list()));
    } finally {
      if (token === epoch) setBusy(false);
    }
  }
  function clear() {
    sessionEpoch++;
    cancelView();
    window.CaorenAtlas?.clearProgress();
    index = last = selection = undefined;
    filters = {};
    config = {};
    lastPoll = 0;
    for (const child of dialog.querySelectorAll('.rc-edit')) child.remove();
    if (dialog.open) dialog.close();
    page.replaceChildren();
    tabs.replaceChildren();
    toast.replaceChildren();
    toast.hidden = true;
  }
  function open() {
    if (!dialog.open) dialog.showModal();
    page.replaceChildren();
    page.scrollTop = 0;
  }
  async function refresh(query = filters) {
    index = await api('list', query);
    owner = index.owner || owner;
  }
  function navigation(current) {
    tabs.replaceChildren(
      ...['历史比赛', '个人统计', '构筑收藏'].map((label, i) =>
        button(label, [() => list(), () => stats(), () => shelf()][i], current === i),
      ),
    );
    if (index?.ids.length > 1)
      tabs.append(
        select(
          index.ids.map((id) => [id, name(id)]),
          owner,
          async (id) => {
            clear();
            owner = id;
            await run(() => list());
          },
        ),
      );
    if (selection)
      tabs.append(
        button('取消对比 · ' + selection.name, () => {
          selection = null;
          navigation(current);
        }),
      );
  }
  function videoControls(id,recording,detail=false){
    const labels={recording:'录制中',processing:'生成中',ready:'可下载',expired:'已过期',none:'未录制',failed:'录像失败',unavailable:'不可用'};
    const controls=group();
    controls.classList.add('rc-video');
    const local=recording?.local||[];
    if(!local.length||detail||recording.files?.some(file=>!local.some(entry=>entry.file===file)))controls.append(node('small','录像 · '+(labels[recording?.state]||'状态未知')));
    for (const saved of local) {
      const reveal = button(local.length > 1 ? '定位 ' + saved.filename : '已下载 · 打开文件位置', async () => {
        if (await window.caorenDesktop.revealDemo(saved.id)) return;
        if (!reveal.isConnected) return;
        const index = recording.files?.indexOf(saved.file) ?? -1;
        if (index >= 0) {
          reveal.replaceWith(demoRow(id, saved.file, index, true));
        } else {
          const status = labels[recording.state] || '暂不可用';
          reveal.replaceWith(node('small', '找不到本地录像，服务器录像' + status + '。'));
        }
      });
      reveal.title = saved.filename;
      controls.append(reveal);
    }
    for(const [i,file] of (recording?.files||[]).entries()){
      if(!local.some(s=>s.file===file))controls.append(demoRow(id,file,i));
    }
    return controls;
  }

  function pointEffect(e){
    if(e.description)return e.description;
    const side=e.side===2?'T ':e.side===3?'CT ':'';
    if(e.balanceAfter==null)return side+e.kind+' '+(e.value??'—');
    const balance=side+'点数 '+e.balanceBefore+' → '+e.balanceAfter;
    if(e.kind==='购点')return '购点 · $'+e.moneyBefore+' → $'+e.moneyAfter+' · '+balance;
    return e.kind+' '+e.value+' · '+balance+(e.pauseRequested?' · 已请求暂停':'')+' · 人工效果未记录';
  }

  function rulesBlock(rules,version,ids){
    const block=node('details',null,'rc-rules');
    block.append(node('summary','比赛规则'+(version?' · '+version.split(' / ')[0]:'')));
    if(version)block.append(node('p','规则版本：'+version));
    if(ids?.length)block.append(node('p','附加修改：'+ids.join('、')));
    for(const [key,value] of Object.entries(rules||{}))block.append(node('p',key+'：'+(value||'无')));
    return block;
  }

  async function list(scroll = 0) {
    open();
    await refresh();
    navigation(0);
    const filter = (key, options, label) =>
      select([['', label], ...options], filters[key], (v) => {
        filters = { ...filters, [key]: v, page: 0 };
        return list();
      });
    const bar = group(
      filter(
        'mode',
        index.modeOptions.map((id) => [id, modes[id]]),
        '全部模式',
      ),
      filter(
        'map',
        index.mapOptions.map((m) => [m, m]),
        '全部地图',
      ),
      filter('player', index.people, '全部玩家'),
      dateRange(filters.days, days => {
        filters = { ...filters, days, page: 0 };
        return list();
      }),
      button('重置', () => {
        filters = {};
        return list();
      }),
      button('旧版战绩与录像', () => document.getElementById('history').click()),
    );
    if (index.admin && filters.admin)
      bar.append(
        button('补录正式比赛', () =>
          inputBox('输入正式比赛 UUID', '', (id) =>
            inputBox('补录原因', '', async (reason) => {
              await api('moderate', { id, status: 'retry', reason });
              await list();
            }),
          ),
        ),
      );
    if (index.admin)
      bar.append(
        button(
          '管理全部',
          () => {
            filters = filters.admin ? {} : { admin: true, tests: true };
            return list();
          },
          filters.admin,
        ),
      );
    page.append(bar);
    let day;
    if (!index.items.length) page.append(node('p', '没有匹配的比赛。'));
    for (const m of index.items) {
      if (date(m.end) !== day) {
        day = date(m.end);
        page.append(node('h3', day));
      }
      const score = m.a == null ? '—' : (m.team === 3 ? [m.b, m.a] : [m.a, m.b]).join(' : ');
      const status =
        m.admin === 'test'
          ? '测试局'
          : m.admin === 'excluded'
            ? '已排除'
            : m.state === 'playing'
              ? '同步中'
              : m.state === 'aborted'
                ? '中止'
                : { win: '胜利', loss: '失败', draw: '平局' }[m.result] || '完赛';
      const b = button('', () => {
        const y = page.scrollTop;
        return detail(m.id, () => list(y));
      });
      b.className = 'rc-match ' + (m.result || '');
      const s = m.stats || {};
      b.append(
        node('strong', status + '  ' + score),
        node('span', modes[m.mode] + ' · ' + m.map),
        node('span', [s.kills, s.deaths, s.assists].map(number).join(' / ') + ' · ' + number(s.damage) + ' 伤害'),
        node(
          'small',
          [
            m.joinedLate ? '中途加入' : '',
            m.leftEarly ? '提前离场' : '',
            m.mixed ? '含 BOT' : '',
            m.legacy ? '旧版' : '',
            m.partial ? '部分缺失' : '',
            m.peerTeam ? (m.peerTeam === m.team ? '队友' : '对手') : '',
            time(m.duration),
            clock(m.end),
          ]
            .filter(Boolean)
            .join(' · '),
        ),
      );
      const card=node('div',null,'rc-record');
      card.append(b,videoControls(m.id,m.video));
      page.append(card);
    }
    const pager = group(),
      offset = filters.page || 0;
    if (offset)
      pager.append(
        button('上一页', () => {
          filters.page = offset - 1;
          return list();
        }),
      );
    pager.append(node('small', '共 ' + index.count + ' 场'));
    if ((offset + 1) * 20 < index.count)
      pager.append(
        button('下一页', () => {
          filters.page = offset + 1;
          return list();
        }),
      );
    page.append(pager);
    page.scrollTop = scroll;
  }

  function inputBox(title, value, done) {
    const modal = node('dialog', null, 'rc-edit'),
      input = node('input');
    input.value = value;
    modal.append(
      node('h3', title),
      input,
      group(
        button('取消', () => modal.close()),
        button('确认', () => {
          if (!input.value.trim()) return;
          modal.close();
          return done(input.value.trim());
        }),
      ),
    );
    dialog.append(modal);
    modal.onclose = () => modal.remove();
    modal.showModal();
    input.select();
  }

  async function detail(id, back = () => list(), initial = 0, roundNumber) {
    open();
    if (!index) await refresh();
    const { match: m, me, audit, awards, video: recording } = await api('detail', { id });
    const who = (x) => m.players.find((p) => p.id === x)?.name || x || '—';
    let selected = me || m.players[0]?.id,
      round = roundNumber == null ? m.rounds.at(-1) : m.rounds.find((r) => r.number === roundNumber),
      sort = 'kills';
    const video = videoControls(id, recording, true);
    const participants = () =>
      select(
        m.players.map((p) => [p.id, p.name]),
        selected,
        (v) => {
          selected = v;
          show(active);
        },
      );
    let active = initial;
    function show(tab) {
      active = tab;
      page.replaceChildren(
        group(
          button('← 返回', back),
          node('h2', modes[m.mode] + ' · ' + m.map + '   ' + (m.a ?? '—') + ' : ' + (m.b ?? '—')),
          video,
        ),
        node(
          'small',
          date(m.end) +
            ' ' +
            clock(m.end) +
            ' · ' +
            time(m.duration) +
            ' · ' +
            m.version +
            (m.partial ? ' · 部分记录缺失' : '') +
            (m.state === 'aborted' ? ' · 异常中止' : '') +
            (m.mixed ? ' · 含 BOT' : '') +
            (m.admin ? ' · ' + { test: '测试局', excluded: '不计统计', restored: '已恢复' }[m.admin] : ''),
        ),
        group(
          ...['比赛总览', '回合回顾', titles[m.mode] || '比赛数据'].map((s, i) =>
            button(s, () => show(i), i === tab),
          ),
        ),
      );
      if (tab === 0) {
        if(m.rules && Object.keys(m.rules).length)page.append(rulesBlock(m.rules));
        board(m.players.map((p) => ({ ...p, ...p.stats })));
        const adjustments=m.rounds.flatMap(r=>r.events.filter(e=>e.kind==='adjustment').map(e=>[r.number,time(e.at),e.description]));
        if(adjustments.length)page.append(node('h3','局内管理调整'),grid(['回合','时间','已执行调整'],adjustments));
        if (m.honors?.length)
          page.append(
            node('h3', '本场荣誉'),
            node('p', m.honors.map((s) => s.split(' · ').map(who).join(' · ')).join('　')),
          );
        if (awards?.length) page.append(node('h3', '我的荣誉'), node('p', awards.join(' · ')));
        if (m.players.length) page.append(participants(), playerPanel(m, selected));
        if (index.admin) {
          page.append(
            group(
              ...Object.entries({
                test: '标为测试',
                excluded: '取消资格',
                restored: '恢复资格',
                rebuild: '重新计算',
                retry: '重试归档',
              }).map(([key, title]) =>
                button(title, () =>
                  inputBox(title + ' · 操作原因', '', async (reason) => {
                    await api('moderate', { id, status: key, reason });
                    await detail(id, back);
                  }),
                ),
              ),
            ),
          );
          const states={default:'默认',test:'测试局',excluded:'不计统计',restored:'恢复资格'};
          const actions={...states,rebuild:'重新计算',retry:'重试归档'};
          for (const a of audit || [])
            page.append(node('p',date(a.at)+' '+clock(a.at)+' · '+a.by+' · '+(actions[a.action]||a.action)+
              (a.before?' · '+states[a.before]+' → '+states[a.after]:'')+' · '+a.reason));
        }
        return;
      }
      if (!round && !(tab === 2 && m.mode === 'undercover')) {
        page.append(node('p', '未记录逐回合数据。'));
        return;
      }
      if (tab === 1) {
        const strip = group(
          ...m.rounds.map((r) => {
            const pick = button(
              String(r.number),
              () => {
                round = r;
                show(1);
              },
              r === round,
            );
            pick.dataset.winner = String(r.winner);
            pick.title = r.winner === 2 ? 'A 队胜' : r.winner === 3 ? 'B 队胜' : '平局';
            return pick;
          }),
        );
        page.append(
          strip,
          node(
            'h3',
            '第 ' +
              round.number +
              ' 回合 · ' +
              (round.objective || { 2: 'A 队获胜', 3: 'B 队获胜', 0: '平局' }[round.winner]) +
              ' · ' +
              time(round.seconds),
          ),
        );
        const outcomes = {
          BombDefused: '炸弹已拆除',
          TargetBombed: '炸弹爆炸',
          TargetSaved: '成功守点',
          CTsWin: 'CT 获胜',
          TerroristsWin: 'T 获胜',
          RoundDraw: '平局',
        };
        if (round.reason) page.append(node('small', outcomes[round.reason] || round.reason));
        if (round.star) page.append(node('p', '回合之星：' + who(round.star) + ' ' + (round.starReason || '')));
        if (round.featured) page.append(node('p', round.featured));
        if (round.title) page.append(node('p', round.title + ' ' + (round.modifiers || '')));
        if(round.rules || round.ruleVersion)page.append(rulesBlock(round.rules,round.ruleVersion,round.modifierIds));
        board(round.players);
        if (m.mode === 'ability') {
          const line = round.players.find((p) => p.id === selected);
          if (line) {
            const [role, used, bought] = abilityDetails(line);
            page.append(node('p', line.name + ' · 职业：' + role + ' · 主动技能：' + used + ' · 充能：' + bought));
          }
        }
        if (m.mode === 'chaos') {
          const line = round.players.find((p) => p.id === selected);
          if (line) {
            const facts = chaosDetails(line.metrics);
            if (facts !== '—' || line.detail)
              page.append(node('p', line.name + ' · ' + (facts === '—' ? line.detail : '专属统计：' + facts)));
          }
        }
        if (m.mode === 'random') page.append(participants(), build(m, round, selected));
        const events = { adjustment:'管理调整',kill: '击杀', carnivalKill: '狂欢击杀（不计分）', plant: '安包', defuse: '拆包', explode: '爆炸', respawn: '复活' };
        page.append(
          node('h3', '关键事件'),
          grid(
            ['时间', '玩家', '事件', '目标', '详情'],
            round.events
              .filter((e) => e.kind !== 'damage')
              .map((e) => [
                time(e.at),
                who(e.actor),
                events[e.kind] || e.kind,
                who(e.target),
                e.description || (e.balanceAfter!=null?pointEffect(e):[
                  e.weapon,
                  e.value,
                  e.head ? '爆头' : '',
                  e.wall ? '穿墙' : '',
                  e.assist ? '助攻 ' + who(e.assist) : '',
                ]
                  .filter(Boolean)
                  .join(' · ')),
              ]),
          ),
        );
        return;
      }
      page.append(participants());
      specific(m, selected, (r) => {
        round = r;
        show(1);
      });
    }
    function board(rows) {
      for (const side of [2, 3]) {
        const sorted = rows.filter((p) => p.team === side).sort((a, b) => (b[sort] ?? -1) - (a[sort] ?? -1));
        if (!sorted.length) continue;
        const fields = ['kills', 'deaths', 'assists', 'damage', 'headShotKills', 'rating'].filter((k) =>
          sorted.some((p) => p[k] != null),
        );
        page.append(
          node('h3', side === 2 ? 'A 队' : 'B 队'),
          grid(
            [
              '玩家',
              ...fields.map((k) =>
                button(
                  labels[k],
                  () => {
                    sort = k;
                    show(active);
                  },
                  k === sort,
                ),
              ),
            ],
            sorted.map((p) => [
              button(
                (p.bot ? 'BOT · ' : '') + p.name + (p.id === me ? ' · 我' : ''),
                () => {
                  selected = p.id;
                  show(active);
                },
                p.id === selected,
              ),
              ...fields.map((k) => number(p[k])),
            ]),
          ),
        );
      }
    }
    show(initial);
  }

  function playerPanel(m, id) {
    const p = m.players.find((x) => x.id === id),
      box = node('article');
    const shots = m.rounds.flatMap((r) => r.events).filter((e) => e.enemy && e.kind === 'kill');
    const names = new Set(shots.map((e) => e.weapon));
    const hits = m.rounds.flatMap((r) => r.events).filter((e) => e.kind === 'damage' && e.actor === id);
    for (const e of hits) names.add(e.weapon);
    const foes = m.players
      .filter((x) => x.id !== id)
      .map((x) => {
        const a = shots.filter((e) => e.actor === id && e.target === x.id).length,
          b = shots.filter((e) => e.target === id && e.actor === x.id).length;
        return [x.name, a, b, a - b];
      })
      .filter((r) => r[1] || r[2]);
    box.append(node('h3', p.name + (p.switched ? ' · 中途跨队' : '')), metrics(p.stats));
    if (names.size)
      box.append(
        grid(
          ['武器', '击杀', '被击杀', '伤害', '爆头率'],
          [...names].map((n) => {
            const k = shots.filter((e) => e.actor === id && e.weapon === n);
            return [
              n,
              k.length,
              shots.filter((e) => e.target === id && e.weapon === n).length,
              hits.filter((e) => e.weapon === n).reduce((s, e) => s + e.value, 0),
              pct(k.filter((e) => e.head).length, k.length),
            ];
          }),
        ),
      );
    if (foes.length) box.append(grid(['本场交锋', '击杀', '被击杀', '差值'], foes));
    return box;
  }

  function specific(m, id, jump) {
    const lines = m.rounds.map((r) => [r, r.players.find((p) => p.id === id)]).filter((pair) => pair[1]);
    const link = (r) => button('第 ' + r.number + ' 回合', () => jump(r));
    if (m.mode === 'random') {
      if (lines.length) page.append(build(m, lines.at(-1)[0], id));
      page.append(
        node('h3', '强化券与成长历程'),
        grid(
          ['回合', '期初', '收入', '返还', '调整', '消费', '结余', '交易'],
          lines.map(([r, l]) => {
            const s = l.metrics || {};
            return [
              link(r),
              s.opening,
              s.coupons,
              s.refund,
              s.adminCoupons ?? 0,
              s.spent,
              s.closing,
              l.trades?.join(' · '),
            ];
          }),
        ),
      );
    } else if (m.mode === 'chaos') {
      const groups = new Map();
      for (const [r, l] of lines) {
        const key = r.group || r.number;
        if (!groups.has(key)) groups.set(key, []);
        groups.get(key).push([r, l]);
      }
      for (const rounds of groups.values()) {
        const first = rounds[0][0];
        const panel = node('details', null, 'rc-card');
        panel.open = true;
        panel.append(
          node(
            'summary',
            '第 ' +
              first.number +
              (rounds.length > 1 ? '–' + rounds.at(-1)[0].number : '') +
              ' 回合 · ' +
              first.title,
          ),
          node('p', first.modifiers),
          grid(
            ['回合', '目标及结果', '回合之星', '个人贡献', '播报'],
            rounds.map(([r, l]) => [link(r), r.objective, name(r.star), l.detail || chaosDetails(l.metrics), r.featured]),
          ),
        );
        page.append(panel);
      }
    } else if (m.mode === 'undercover') {
      page.append(
        grid(
          ['玩家', '身份', '任务', '指认', '分数', '明细'],
          m.players.map((p) => [
            p.name,
            roles[p.role] || p.role,
            p.tasks
              ?.join(' · ')
              .replace(
                /Incomplete|Complete|Abandoned|Partial/g,
                (k) => ({ Incomplete: '未完成', Complete: '完成', Abandoned: '放弃', Partial: '部分完成' })[k],
              ),
            p.vote,
            p.score,
            Object.entries(p.breakdown || {})
              .map(([k, v]) => k + ' ' + v)
              .join(' · '),
          ]),
        ),
      );
      if (m.players[0]?.question) page.append(node('p', m.players[0].question));
    } else if (m.mode === 'unbalanced') {
      const rows=[];
      for(const r of m.rounds){
        const sizes=[2,3].map(team=>r.players.filter(p=>p.team===team).length).join(' : ');
        for(const e of r.events.filter(event=>['购点','随机消耗','定额消耗','阵营余额','adjustment'].includes(event.kind))){
          rows.push([link(r),time(e.at),sizes,e.actor?name(e.actor):'管理调整',pointEffect(e),r.winner===2?'A 胜':r.winner===3?'B 胜':'平局']);
        }
      }
      page.append(rows.length?grid(['回合','时间','人数 A : B','玩家','实际变化','结果'],rows):node('p','未记录购点或消耗。'));
    } else if (m.mode === 'duel') {
      let a = 0,
        b = 0;
      page.append(
        playerPanel(m, id),
        node('h3', '比分走势'),
        group(
          ...m.rounds.map((r) => {
            a += Number(r.winner === 2);
            b += Number(r.winner === 3);
            return button(a + ' : ' + b, () => jump(r));
          }),
        ),
      );
    } else if (m.mode === 'infection') {
      const rows=[];
      for(const [r,l] of lines){
        if(l.segments?.length){
          for(const s of l.segments)rows.push([link(r),s.side===2?'感染者':'守卫',time(s.from)+' – '+time(s.to),
            number(s.to-s.from)+' 秒',s.kills,s.deaths,s.damage,s.infections,s.revives,s.effectiveKills*0.5]);
        }else rows.push([link(r),'旧记录 · 未分段','—',time(l.seconds),l.kills,l.deaths,l.damage,l.metrics?.infections,l.metrics?.revives,
          l.metrics?.effectiveKills==null?'—':l.metrics.effectiveKills*0.5]);
      }
      page.append(grid(['回合','身份','起止','时长','击杀','死亡','伤害','感染','复活','减时（秒）'],rows));
    } else {
      if (m.mode === 'ability')
        page.append(grid(
          ['回合', '职业', labels.abilityUses, labels.abilityPurchases],
          lines.map(([r, l]) => [link(r), ...abilityDetails(l)]),
        ));
      page.append(
        grid(
          ['阵营', '胜 / 负', '击杀', '死亡', 'ADR', '多杀回合'],
          [2, 3].map((s) => {
            const games = lines.filter(([, l]) => l.side === s);
            const total = (k) => games.reduce((v, [, l]) => v + l[k], 0);
            return [
              s === 2 ? '进攻' : '防守',
              games.filter(([r, l]) => r.winner === l.team).length +
                ' / ' +
                games.filter(([r, l]) => r.winner && r.winner !== l.team).length,
              total('kills'),
              total('deaths'),
              number(total('damage') / games.length),
              games.filter(([, l]) => l.kills >= 2).length,
            ];
          }),
        ),
        grid(
          ['回合', 'A 装备', 'B 装备', '购买记录', '结果'],
          lines.map(([r, l]) => [
            link(r),
            ...[2, 3].map((t) =>
              r.players.filter((x) => x.team === t).reduce((s, x) => s + (x.equipment || 0), 0),
            ),
            l.purchases?.join(' · '),
            r.winner === l.team ? '胜' : r.winner ? '负' : '平',
          ]),
        ),
      );
      const s = m.players.find((p) => p.id === id).stats;
      if (s.v1Count != null)
        page.append(
          grid(
            ['残局', '胜 / 尝试'],
            [1, 2, 3, 4, 5].map((i) => ['1v' + i, s['v' + i + 'Wins'] + ' / ' + s['v' + i + 'Count']]),
          ),
        );
    }
  }

  function loadout(l) {
    return (
      Object.entries(l.levels || {})
        .map(([k, v]) => k + ' Lv.' + v)
        .join(' · ') +
      '　' +
      (l.slots || []).map((k, i) => i + 1 + '. ' + (catalog(k)?.name || k || '空')).join('  ')
    );
  }
  function build(m, r, id) {
    const l = r.players.find((p) => p.id === id),
      box = node('article');
    if (!l?.cards) return node('p', '该回合未记录此玩家的构筑。');
    if (l.openingBuild) {
      const start = node('details');
      start.append(
        node('summary', '解冻时的构筑'),
        node('p', loadout({ ...l, slots: l.openingSlots })),
        node(
          'p',
          Object.entries(l.openingBuild)
            .map(
              ([key, [level, growth]]) =>
                (l.cards.find((c) => c.key === key)?.name || catalog(key)?.name || key) +
                ' Lv.' +
                level +
                (growth ? ' · ' + growth + ' 层' : ''),
            )
            .join(' / '),
        ),
      );
      box.append(start);
    }
    if (m.state === 'playing') box.append(node('p', '比赛结束后可收藏和对比。'));
    const ref = { id: m.id, player: id, round: r.number, pinned: m.pinned, name: l.name + ' · 第' + r.number + '回合' };
    box.append(
      group(
        node('h3', ref.name),
        ...(m.state === 'playing'
          ? []
          : [
              button('收藏构筑', () =>
                inputBox('收藏构筑', ref.name, async (value) => {
                  await api('save', { ...ref, name: value });
                  el('status').textContent = '已收藏';
                }),
              ),
              button(selection ? '与选中构筑对比' : '选择对比', () => choose(ref)),
            ]),
      ),
      node('p', loadout(l)),
      node('p', l.economy?.split('\n')[0]),
      node('p', l.trades?.join(' · ')),
    );
    const cards = node('div', null, 'rc-cards');
    for (const c of [...l.cards].sort((a, b) => Number(!!b.core) - Number(!!a.core))) {
      const current = catalog(c.key),
        card = node('details', null, 'rc-card');
      card.dataset.grade = c.quality;
      card.append(
        node(
          'summary',
          (c.core ? '★ ' : '') +
            c.name +
            ' Lv.' +
            c.level +
            ' · ' +
            c.state +
            (c.growth ? ' · ' + c.growth + ' 层' : ''),
        ),
        node('p', c.description),
        node('p', c.contribution),
      );
      const icon = window.AtlasImages?.[current?.id || current?.displayId];
      if (icon) {
        const img = node('img');
        img.src = icon;
        img.alt = '';
        img.className = 'rc-icon';
        card.querySelector('summary').prepend(img);
      }
      if (!current) card.append(node('small', '当前版本不可获得'));
      else {
        const now = current.levels?.[c.level - 1]?.detailed;
        if (now && now !== c.description) card.append(node('p', '当前版本：' + now));
        card.append(button('查看图鉴', () => window.CaorenAtlas.showCard(c.key)));
      }
      cards.append(card);
    }
    box.append(cards);
    return box;
  }
  async function choose(ref) {
    if (!selection) {
      selection = ref;
      await shelf();
      return;
    }
    const picks = [selection, ref];
    const matches = await Promise.all(picks.map(async (p) => {
      const { match } = p.pinned
        ? await api('saved-build', { id: p.id, player: p.player, round: p.round })
        : await api('detail', { id: p.id });
      return { ...match, pinned: p.pinned };
    }));
    selection = null;
    navigation(2);
    let only = false,
      at = 0;
    function draw() {
      page.replaceChildren(
        group(
          button('← 收藏', () => shelf()),
          button(
            '仅看差异',
            () => {
              only = !only;
              draw();
            },
            only,
          ),
        ),
      );
      const pair = picks.map((p, i) =>
        matches[i].rounds.find((r) => r.number === (at || p.round))?.players.find((l) => l.id === p.player),
      );
      const common = matches[0].rounds.filter((r) =>
        picks.every(
          (p, i) =>
            r.number <= p.round &&
            matches[i].rounds.some(
              (x) => x.number === r.number && x.players.some((l) => l.id === p.player && l.cards),
            ),
        ),
      );
      page.append(
        select(
          [['0', '各自所选快照'], ...common.map((r) => [r.number, '同步到第 ' + r.number + ' 回合'])],
          at,
          (v) => {
            at = Number(v);
            draw();
          },
        ),
      );
      const rows = [
        ['来源', ...picks.map((p, i) => p.name + ' · ' + matches[i].version)],
        ['属性与技能', ...pair.map(loadout)],
        ['本轮收支', ...pair.map((l) => l.economy)],
        [
          '累计消费',
          ...picks.map((p, i) =>
            matches[i].rounds
              .filter((r) => r.number <= (at || p.round))
              .reduce((s, r) => s + (r.players.find((l) => l.id === p.player)?.metrics?.spent || 0), 0),
          ),
        ],
      ];
      for (const key of new Set(pair.flatMap((l) => l.cards.map((c) => c.key)))) {
        const cs = pair.map((l) => l.cards.find((x) => x.key === key));
        const holds=picks.map((p,i)=>matches[i].rounds.filter(
          r=>r.number<=(at||p.round)&&r.players.find(l=>l.id===p.player)?.cards?.some(x=>
            x.key===key&&['主动','被动','团队'].includes(x.state))).length);
        const evidence=c=>Object.entries(c.evidence||{}).sort(([a],[b])=>a.localeCompare(b));
        if (
          only &&
          cs.every(
            (c) =>
              c &&
              c.level === cs[0].level &&
              c.growth === cs[0].growth &&
              c.state === cs[0].state &&
              c.description === cs[0].description &&
              c.core === cs[0].core && c.quality === cs[0].quality &&
              c.contribution === cs[0].contribution && holds[0]===holds[1] &&
              JSON.stringify(evidence(c))===JSON.stringify(evidence(cs[0])),
          )
        )
          continue;
        rows.push([
          cs.find(Boolean).name,
          ...cs.map((c, i) => {
            if (!c) return '—';
            const cell=node('div');
            cell.append(node('p',[c.core?'★ 核心':'',c.quality,'Lv.'+c.level,c.state,c.growth?'成长 '+c.growth+' 层':'',holds[i]+' 回合',c.contribution].filter(Boolean).join(' · ')));
            if(c.description!==cs[1-i]?.description)cell.append(node('p',c.description));
            if(cs.every(Boolean)){
              const other=cs[1-i];
              const differences=[...new Set([...Object.keys(c.evidence||{}),...Object.keys(other.evidence||{})])]
                .filter(k=>c.evidence?.[k]!==other.evidence?.[k]);
              if(differences.length)cell.append(node('small',differences.map(k=>
                (metricLabels[k]||k)+' '+(c.evidence?.[k]??'—')).join(' · ')));
            }
            return cell;
          }),
        ]);
      }
      page.append(grid(['构筑对比', '左侧', '右侧'], only ? rows.filter((r,i)=>!i || r[1]!==r[2]) : rows));
      if (only) {
        if(rows.length===4 && rows.slice(1).every(r=>r[1]===r[2]))page.append(node('p','两份构筑没有差异。'));
        return;
      }
      for (const [i, p] of picks.entries())
        page.append(
          build(
            matches[i],
            matches[i].rounds.find((r) => r.number === (at || p.round)),
            p.player,
          ),
        );
    }
    draw();
  }
  async function shelf(search = '') {
    open();
    await refresh();
    navigation(2);
    const { shelf: items } = await api('shelf');
    const input = node('input');
    input.placeholder = '搜索构筑、玩家、卡牌';
    input.value = search;
    page.append(
      group(
        input,
        node('small', items.length + ' / 100'),
        button('从比赛中选择', () => {
          filters = { mode: 'random' };
          return list();
        }),
      ),
    );
    const shown = new Map();
    const filter = () => {
      for (const [n, s] of shown) n.hidden = !s.toLowerCase().includes(input.value.trim().toLowerCase());
    };
    input.oninput = filter;
    for (const { line: l, end, version, ...b } of items) {
      const m = { id: b.id, end, version, pinned: b.pinned },
        r = { number: b.round, players: [l] };
      const box = node('article');
      const names = l?.cards?.map((c) => c.name).join(' · ') || '快照不可用';
      box.append(
        node('h3', b.name),
        node('small', name(b.player) + ' · ' + date(m.end) + ' · 第' + b.round + '回合'),
        node('p', names),
        group(
          button(b.revised ? '原始比赛（已修订）' : '原始比赛', () => detail(b.id, () => shelf(input.value))),
          button('对比', () => choose(b)),
          button('改名', () =>
            inputBox('修改名称', b.name, async (value) => {
              await api('rename', { ...b, name: value });
              await shelf();
            }),
          ),
          button('取消收藏', async () => {
            if (window.confirm('取消收藏「' + b.name + '」？原始战绩将保留。')) {
              await api('remove', b);
              await shelf();
            }
          }),
        ),
      );
      const d = node('details');
      d.append(node('summary', '查看详情'));
      d.ontoggle = () => {
        if (d.open && d.childElementCount === 1) d.append(build(m, r, b.player));
      };
      box.append(d);
      page.append(box);
      shown.set(box, b.name + ' ' + name(b.player) + ' ' + names);
    }
    filter();
  }

  async function stats(player, peer) {
    open();
    await refresh({ days: config.days });
    navigation(1);
    const options = { ...config, player, peer };
    const update = (k, v) => {
      config[k] = v;
      return stats(player, peer);
    };
    page.append(
      group(
        select([['', '全部模式'], ...index.modeOptions.map((k) => [k, modes[k]])], config.mode, (v) =>
          update('mode', v),
        ),
        dateRange(config.days, days => update('days', days)),
        select([['', '好友交锋'], ...index.people.filter(([id]) => id !== owner)], peer, (v) => stats(null, v)),
      ),
    );
    if (!config.mode && !peer && !player) {
      page.append(
        node('h3', '游玩概况 · ' + (index.seconds / 3600).toFixed(1) + ' 小时'),
        grid(
          ['模式', '有效场次'],
          index.modes.map(([k, v]) => [button(modes[k], () => update('mode', k)), v]),
        ),
        grid(
          ['常玩地图', '场次'],
          index.maps.sort((a, b) => b[1] - a[1]),
        ),
      );
    }
    const { data } = await api('stats', options);
    if (peer || player)
      page.append(
        group(
          node('h3', peer ? '我与 ' + name(peer) : name(player)),
          button('共同比赛', () => {
            filters = { mode: config.mode, player: peer || player, days: config.days };
            return list();
          }),
        ),
      );
    if (peer) {
      page.append(
        node('p', data.first ? date(data.first) + ' — ' + date(data.last) : '没有有效共同比赛'),
        metrics(data.total, config.mode ? undefined : ['matches', 'together', 'against']),
        node('p', '共同参赛时长 ' + time(data.total.seconds)),
      );
      if (config.mode) page.append(node('p', '同队胜率 ' + pct(data.total.sharedWins, data.total.sharedRated)));
      return;
    }
    if (!config.mode && !player && data.mates.length)
      page.append(
        grid(
          ['共同玩家', '场次', '队友', '对手'],
          data.mates
            .sort((a, b) => b.matches - a.matches)
            .map((x) => [button(name(x.name), () => stats(null, x.name)), x.matches, x.together, x.against]),
        ),
      );
    if (!config.mode) {
      if (player) page.append(node('p', '选择模式查看该玩家的数据。'));
      return;
    }
    if (!data.total.matches) {
      page.append(node('p', '此时间段没有有效比赛。'));
      return;
    }
    page.append(node('h3', modes[config.mode] + ' · ' + data.total.matches + ' 场比赛'), metrics(data.total));
    const best = Object.entries(data.best);
    if (best.length)
      page.append(
        node('h3', '个人最佳'),
        grid(
          ['纪录', '成绩', '比赛'],
          best.map(([k, b]) => [
            labels[k],
            number(b.value),
            b.id ? button(date(b.date) + ' · ' + b.map, () => detail(b.id, () => stats(player))) : date(b.date),
          ]),
        ),
      );
    for (const [title, rows, fields] of [
      ['地图', data.maps, ['matches', 'wins', 'kills', 'deaths']],
      ['武器', data.weapons, ['kills', 'deaths', 'damage', 'heads']],
      [config.mode==='infection'?'身份':'阵营', data.sides, config.mode==='infection'
        ? ['seconds','kills','deaths','damage','infections','revives','reduced']
        : ['rounds', 'wins', 'kills', 'deaths', 'damage']],
      ['玩法', data.games, ['rounds', 'wins', 'stars', 'kills', 'damage']],
    ]) {
      if (rows.length)
        page.append(
          grid(
            [
              title,
              ...fields.map((f) => labels[f] || { rounds: '回合', heads: '爆头', seconds:'参赛秒数' }[f]),
              ...(title==='身份'?[]:[title === '武器' ? '爆头率' : '胜率']),
              ...(title === '玩法' ? ['专属统计'] : []),
            ],
            rows.map((r) => [
              r.name,
              ...fields.map((k) => r[k]),
              ...(title==='身份'?[]:[title === '武器' ? pct(r.heads, r.kills) : pct(r.wins, r.rated ?? r.rounds)]),
              ...(title === '玩法' ? [node('span', chaosDetails(r), 'rc-chaos-stats')] : []),
            ]),
          ),
        );
    }
    if (data.roles.length)
      page.append(
        grid(
          ['身份', '场次', '任务完成率', '指认正确率'],
          data.roles.map((r) => [
            roles[r.name] || r.name,
            r.matches,
            pct(r.done, r.tasks),
            pct(r.correct, r.votes),
          ]),
        ),
      );
    if (data.total.v1Count != null)
      page.append(
        grid(
          ['残局', '获胜', '尝试', '胜率'],
          [1, 2, 3, 4, 5].map((i) => {
            const w = data.total['v' + i + 'Wins'],
              n = data.total['v' + i + 'Count'];
            return ['1v' + i, w, n, pct(w, n)];
          }),
        ),
      );
    if (data.cards.length)
      page.append(
        grid(
          ['强化', '用过', '胜率', '保留', '升满', '出售', '常见搭配'],
          data.cards.map((r) => [
            player ? r.name : button(r.name, () => usage(r.name)),
            r.matches,
            pct(r.wins, r.rated),
            r.held,
            r.max,
            r.sold,
            r.combos.map((c) => c.name + ' ×' + c.matches).join(' · '),
          ]),
        ),
      );
  }
  async function experience(section, item) {
    open();
    await refresh();
    navigation(1);
    const key = section === 'cards' ? item.key : item.id;
    const { history, progress } = await api('atlas', { section, key });
    page.append(
      group(
        button('← 返回图鉴', () => {
          dialog.close();
          window.CaorenAtlas.resume();
        }),
        node('h2', item.name),
      ),
    );
    const count = progress[section][key];
    if (!count) {
      page.append(node('p', '当前没有可计入统计的体验记录。'));
      return;
    }
    page.append(node('p', '个人有效战绩 · ' + count.matches + ' 场 · ' + count.rounds + ' 回合'));
    for (const match of history) {
      const back = () => experience(section, item);
      page.append(
        group(
          node('strong', date(match.end) + ' ' + clock(match.end) + ' · ' + match.map),
          ...match.rounds.map((n) => button('第 ' + n + ' 回合', () => detail(match.id, back, 1, n))),
        ),
      );
    }
  }
  async function usage(title, key) {
    open();
    filters = { mode: 'random' };
    await refresh();
    navigation(1);
    page.append(
      group(
        node('h3', title),
        button('查看相关收藏', () => shelf(title)),
      ),
    );
    const { usage: entries, evidence, matches, wins, rated } = await api('usage', { title, key });
    const row = matches == null
      ? (await api('stats', { mode: 'random' })).data.cards.find((c) => c.name === title)
      : { matches, wins, rated };
    page.append(
      node('p', row?.matches ? '用过 ' + row.matches + ' 场 · 胜率 ' + pct(row.wins, row.rated) : '还没有使用记录'),
    );
    const names = metricLabels;
    const totals = Object.fromEntries(
      Object.entries(evidence)
        .filter(([k]) => names[k])
        .map(([k, v]) => [names[k], v]),
    );
    page.append(metrics(totals, Object.keys(totals)));
    for (const x of entries)
      page.append(group(button(date(x.end)+' · '+x.map,()=>detail(x.id,()=>usage(title, key),2)),node('small',x.contribution)));
  }
  const metricLabels = {
      cardDamage: '直接伤害',
      bonusDamage: '额外伤害',
      cardKills: '击杀',
      assistedKills: '关联击杀',
      blocked: '吸收',
      resisted: '减免',
      healing: '治疗',
      teammateHeal: '队友治疗',
      saves: '免死',
      survived: '触发后存活',
      won: '触发后获胜',
      controls: '控制',
      scans: '发现',
      supplied: '补给',
      bullets: '补弹',
      returns: '返还',
      shots: '射击',
      lost: '溢出',
      summons: '召唤',
      blasts: '引爆',
      destroyed: '被摧毁',
      hits: '命中',
      healedShield: '回盾',
      broken: '破盾',
      layer: '最高层数',
      height: '最高上升',
      travel: '位移',
      peakSpeed: '最高移速',
      duration: '生效毫秒',
      standing: '存活毫秒',
      topDamage: '峰值伤害',
      casts: '发动',
      triggers: '触发',
      rounds: '持有回合',
      relatedShots: '关联射击',
      relatedHits: '关联命中',
      redirects: '反弹改向（次）',
      expandedOpenings: '开战已下发扩容（轮）',
      hasteEntries: '持牌进烟（次）',
      smallOpenings: '缩身开战（轮）',
      healthHalvings: '生命上限减半（次）',
      refillBullets: '空匣补弹（发）',
      soundEchoes: '生成声音残影（次）',
      duelRestored: '对决实际回血（点）',
      returnFlashes: '生成返闪（颗）',
      knifeBoosts: '空挥加速生效（次）',
    };
  function session(account, steamId, inLobby, linkedProfiles = []) {
    const key = account ? account + ':' + (steamId || '') : '';
    // The same desktop account can lose a linked profile without a Steam switch.
    const scope = [...linkedProfiles].sort().join(',');
    if (identity !== key || profileScope !== scope) {
      clear();
      identity = key;
      profileScope = scope;
      owner = steamId;
    }
    el('open').hidden = !account;
    home = inLobby;
    if (!account || !home || Date.now() - lastPoll < 15000) return;
    const poll = Date.now();
    lastPoll = poll;
    sessionApi('list')
      .then((rows) => {
        if (poll !== lastPoll) return;
        const item = rows.items[0];
        if (!item || !home || Date.now() - item.end > 300000) return;
        const seen = 'last-record:' + key;
        if (localStorage.getItem(seen) === item.id) return;
        const pending = item.state === 'playing';
        if (!pending) localStorage.setItem(seen, item.id);
        if (pending && last === item.id) return;
        last = item.id;
        toast.replaceChildren(
          node(
            'strong',
            pending ? '战绩整理中…' : modes[item.mode] + ' · ' + item.map + ' ' + item.a + ' : ' + item.b,
          ),
          button('查看战绩', () => {
            toast.hidden = true;
            return detail(item.id);
          }),
          button('关闭', () => {
            toast.hidden = true;
            localStorage.setItem(seen, item.id);
          }),
        );
        toast.hidden = false;
      })
      .catch(() => {});
  }
  el('open').onclick = () => run(() => list());
  dialog.oncancel = cancelView;
  el('close').onclick = () => {
    cancelView();
    dialog.close();
  };
  window.CupRecords = {
    session,
    available: () => !!identity,
    profile: (seatId) =>
      run(async () => {
        open();
        await refresh();
        const data = await api('seat', { seatId });
        await stats(data.player);
      }),
    atlas: () => sessionApi('atlas'),
    experience: (section, item) => run(() => experience(section, item)),
    card: (r) => run(() => usage(r.name, r.key)),
  };
})();
