const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const publicDir = path.resolve(__dirname, '..', 'public');
const rulesPath = path.join(publicDir, 'rules.html');
assert.ok(fs.existsSync(rulesPath), '公开赛前指引页面不存在');
const html = fs.readFileSync(rulesPath, 'utf8');

for (const id of ['rules-join', 'rules-modes', 'rules-cs2', 'rules-conduct', 'rules-help']) {
  assert.ok(html.includes(`id="${id}"`), `缺少规则章节：${id}`);
}
for (const text of [
  '邮箱注册与登录',
  '打开客户端点「进入游戏」',
  '「绑定此账号」',
  '从客户端进服',
  '在客户端点「登录或注册」',
  '不平衡竞技',
  '卧底模式',
  '<code>/sp r</code>',
  '<code>/helpall</code>',
  '<code>/cchp</code>、<code>.hp</code>',
  '<code>/mod</code>',
  '<code>/chaosinfo</code>',
  '从 42 套玩法中抽一套，搭配 0～3 条小修改',
  '完整玩法和 56 条小修改',
  '揭晓后可用 <code>/chaosinfo</code> 回查',
  '<code>/atlas</code>',
  '首次参与每种模式最多阅读 30 秒',
  '<code>/cchelp reset</code>',
  '我的预设',
  '应用到本服',
  '恢复服主配置',
  '<code>/random reset</code>',
  '<code>/chaos reset</code>',
  '<code>/gm duel</code>',
  '<code>/randombuffs</code>',
  'snd_toolvolume',
  '独立密码',
]) {
  assert.ok(html.includes(text), `缺少赛前指引文案：${text}`);
}
assert.ok(!html.includes('<h3>固定成员</h3>'), '玩家指引不应继续使用固定成员分类标题');
assert.ok(!html.includes('<h3>临时参赛者</h3>'), '玩家指引不应继续使用临时参赛者分类标题');
for (const obsolete of ['邀请码', '!cccode', '!ccbind 绑定码', '/cclogin', '账号密码登录', '原有账号和游戏数据保留', '输入 SteamID64 与密码']) {
  assert.ok(!html.includes(obsolete), `赛前指引仍包含旧登录文案：${obsolete}`);
}

assert.doesNotMatch(html, /\/ccbind|游戏码登录|网页参赛|网页版|用 Steam 连接|只用于参赛|请先验证当前 Steam/);
assert.match(html, /href="\/downloads\/caotai-cup-full-rules\.pdf"/);
for (const mode of ['competitive', 'undercover', 'ability', 'rush', 'duel', 'unbalanced', 'chaos', 'random', 'deathmatch', 'warmup']) {
  assert.ok(html.includes(`id="guide-${mode}"`), `缺少桌面客户端直达的模式指引：${mode}`);
}
assert.ok(html.includes('id="rules-client-use"'), '缺少游戏键位、换肤和录像操作');
assert.ok(!html.includes('/socket.io/socket.io.js'), '公开规则页不应连接 Socket');
assert.ok(!html.includes('管理员工作区'), '快速指引不应展示管理员内容');

const indexPath = path.join(publicDir, '..', 'pages', 'cs.html');
const indexHtml = fs.readFileSync(indexPath, 'utf8');
const guideLink = indexHtml.match(/<a\b[^>]*id="rules-guide-link"[^>]*href="([^"]+)"[^>]*>/);
assert.ok(guideLink, '登录页持久顶栏缺少赛前指引入口');
assert.equal(guideLink[1], '/rules.html', '赛前指引入口地址不正确');
assert.ok(
  indexHtml.indexOf('id="rules-guide-link"') < indexHtml.indexOf('id="login-area"'),
  '赛前指引入口应位于登录区之前的持久顶栏'
);
const download = fs.readFileSync(path.join(publicDir, 'index.html'), 'utf8');
assert.ok(download.includes('下载后运行 MSI'), '客户端下载页缺少安装步骤');
assert.ok(download.includes('href="/rules.html#rules-join"'), '客户端下载页应直达赛前指引');
const downloadOnly = fs.readFileSync(path.join(publicDir, '..', 'pages', 'download-only.html'), 'utf8');
for (const token of [
  'href="/downloads/caotai-cup-setup.msi" download',
  '下载 Windows 客户端（推荐）', '{{installerVersion}}', ' · {{installerSize}}',
  '<!-- incremental-update-link -->', 'href="/rules.html#rules-join"', 'href="/privacy.html"',
]) assert.equal(downloadOnly.split(token).length, 2, '下载页缺少或重复替换标记：' + token);
assert.deepEqual([...downloadOnly.matchAll(/<script\b[^>]*src="([^"]+)"/g)].map(m => m[1]), ['/js/client-theme.js']);
for (const page of [downloadOnly, html, ...['desktop-update.html', 'privacy.html'].map(file => fs.readFileSync(path.join(publicDir, file), 'utf8'))]) {
  assert.doesNotMatch(page, /(?:href|src)="\/(?:login|room|phase|skins|profile|cs|api\/steam-auth)\b|\/ccbind|steam:\/\/connect|游戏码登录|使用网页端|复制连接指令/);
}
for (const name of ['login', 'profile']) {
  const template = fs.readFileSync(path.join(publicDir, '..', 'pages', name + '.html'), 'utf8');
  const desktop = template.replace(/<!-- web-players:start -->[\s\S]*?<!-- web-players:end -->/g, '');
  assert.doesNotMatch(desktop, /游戏码登录|id="steam-login"|href="\/room"|id="game-login-form"/);
  assert.ok(desktop.includes(name === 'login' ? 'id="register-form"' : 'id="account-settings"'));
}
console.log('rules guide contract checks passed');
