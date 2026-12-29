'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

test('a late atlas response cannot cross a change of account, Steam profile or linked identities', async () => {
  const a = '76561198000000001';
  const b = '76561198000000002';
  const requests = [];
  let cleared = 0;
  const window = {
    CaorenAtlas: { clearProgress() { cleared++; } },
    caorenDesktop: {
      roomRequest(route, body) {
        return new Promise(resolve => requests.push({ route, body, resolve }));
      },
    },
  };
  const element = { removeAttribute() {}, querySelectorAll: () => [], replaceChildren() {} };
  vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../src/records.js'), 'utf8'), {
    window, document: { getElementById: () => element },
  });
  const records = window.CupRecords;
  records.session('user', a, false, [a, b]);
  const request = records.atlas();
  records.session('user', a, false, [b, a]);
  assert.equal(cleared, 1);
  const first = requests.shift();
  assert.equal(first.route, 'records');
  assert.equal(first.body.action, 'atlas');
  assert.equal(first.body.owner, a);
  first.resolve({ body: { success: true, owner: a } });
  assert.equal((await request).owner, a);
  for (const next of [['user', a, false, [b]], ['user', b, false, [b]], ['other', b, false, [b]], []]) {
    const pending = records.atlas();
    records.session(...next);
    requests.shift().resolve({ body: { success: true, owner: a } });
    await assert.rejects(pending, /stale/);
  }
  assert.equal(cleared, 5);
  assert.equal(records.available(), false);
});
