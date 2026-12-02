const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const web = path.resolve(__dirname, '..');
const source = path.join(web, '../desktop-client/src/icons');
const icons = path.join(web, 'public/assets/room-icons');
const css = fs.readFileSync(path.join(web, 'public/css/room-icons.css'), 'utf8');

test('网页使用与桌面房间相同的图标文件和名称', () => {
  const list = fs.readdirSync(source).filter(f => f.endsWith('.svg')).sort();
  assert.deepEqual(fs.readdirSync(icons).sort(), list);
  for (const name of list) {
    assert.deepEqual(fs.readFileSync(path.join(icons, name)), fs.readFileSync(path.join(source, name)), name);
    assert.ok(css.includes('/assets/room-icons/' + name), name);
  }
});
test('带对应入口的页面均载入同一图标样式，不替换文字链接', () => {
  for (const file of ['pages/room.html','pages/cs.html','public/rules.html','public/index.html']) {
    assert.equal((fs.readFileSync(path.join(web, file), 'utf8').match(/href="\/css\/room-icons\.css[^"]*"/g) || []).length, 1, file);
  }
  const room = fs.readFileSync(path.join(web,'pages/room.html'),'utf8');
  assert.match(room, /id="copy"[^>]*data-room-icon="copy"[^>]*hidden>复制连接指令</);
  assert.match(room, /href="\/rules"[^>]*>赛前指引</);
});
