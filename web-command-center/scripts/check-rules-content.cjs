const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..', '..');
const sourcePath = path.join(root, 'docs', 'rules', 'caotai-cup-full-rules.md');
assert.ok(fs.existsSync(sourcePath), '完整规则 Markdown 不存在');
const source = fs.readFileSync(sourcePath, 'utf8');

for (const text of [
  '# 草台杯完整规则',
  '邮箱注册与登录',
  '绑定 CS 游戏身份',
  'SteamID64',
  '本场确认',
  '从本场房间复制连接命令',
  'QQ：3465434029',
  '不平衡竞技',
  '卧底模式',
  'Demo 查看方式',
  '娱乐玩法修改汇总',
  '规则轮盘',
  '`/chaosinfo`',
  '我的预设',
  '应用到本服',
  '恢复服主配置',
  '`/random reset`',
  '`/chaos reset`',
  '`/helpall`',
  '`/cchp`（`.hp`）',
  '`/mod`',
  '`/gm duel`',
  '`/preset list scoped`',
]) {
  assert.ok(source.includes(text), `缺少规则内容：${text}`);
}

for (const obsolete of [
  '网页会显示绑定码',
  '玩家进入网页大厅，输入昵称加入房间',
  '!ccbind 绑定码 完成绑定',
  '使用邀请码加入',
  '!cccode',
  '/cclogin',
  '老账号保留原有身份与数据',
]) {
  assert.ok(!source.includes(obsolete), `仍包含旧默认绑定说明：${obsolete}`);
}

const { roles } = require('../src/ability-catalog-contract.json');
for (const role of roles) {
  const row = '| ' + [role.name, role.passiveDescription, role.activeDescription].join(' | ') + ' |';
  assert.ok(source.includes(row), '职业目录和规则表不一致：' + role.name);
}
assert.match(source, /已登记[^\n]*开放直连[^\n]*进入游戏/);
assert.match(source, /选人[^\n]*倒计时[^\n]*剩余名额/);

assert.match(source, /客户端点「进入游戏」/);
assert.match(source, /「绑定此账号」[^\n]*头像和键位/);
assert.doesNotMatch(source, /\/ccbind|网页|游戏码登录|用 Steam 连接|一键绑定只用于参赛/);
assert.match(source, /HTTP[\s\S]{0,160}(独立密码|不要.*共用)/);
console.log('rules content contract checks passed');
