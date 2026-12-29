'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const origin = 'https://example.test';
const source = fs.readFileSync(path.join(__dirname, '../src/local-images.js'), 'utf8');

function fixture(images) {
  const archive = Buffer.from('ABCDEF');
  const api = {
    existsSync: () => true,
    readFileSync: () => JSON.stringify({ images, size: archive.length }),
    statSync: () => ({ size: archive.length }),
    openSync: () => 1,
    read(file, buffer, start, length, offset, done) {
      done(null, archive.copy(buffer, start, offset, offset + Math.min(2, length)));
    },
  };
  const module = {};
  vm.runInNewContext(source, {
    module, require: name => name === 'node:fs' ? api : require(name), URL, Response, Buffer,
  });
  let handler;
  let intercept;
  module.exports.installLocalImages({
    protocol: { handle(name, callback) { assert.equal(name, 'caoren-image'); handler = callback; } },
    webRequest: { onBeforeRequest(filter, callback) { intercept = callback; } },
  }, 'bundle', origin);
  function redirect(url, resourceType = 'image') {
    let result;
    intercept({ url, resourceType }, reply => { result = reply; });
    return result.redirectURL;
  }
  return { api, redirect, request: url => handler({ url }) };
}

test('invalid image entries stay on the website without disabling other local images', async () => {
  const images = { '/assets/good': [1, 3, 'image/png'] };
  const invalid = [
    {}, [0], [-1, 1, 'image/png'], [1.5, 1, 'image/png'], [0, 0, 'image/png'],
    [5, 2, 'image/png'], [0, '3', 'image/png'], [0, 3, null], [0, 3, 'text/plain'],
  ];
  invalid.forEach((item, index) => { images['/assets/' + index] = item; });
  const { redirect, request } = fixture(images);
  for (const index of invalid.keys()) {
    const route = '/assets/' + index;
    assert.equal(redirect(origin + route), undefined, route);
    assert.equal((await request('caoren-image://bundle' + route)).status, 404);
  }
  assert.equal(await (await request(redirect(origin + '/assets/good'))).text(), 'BCD');
});

test('local image filters, encoded names, partial reads and retry after a read failure', async () => {
  const { api, redirect, request } = fixture({ '/weaponpaints/图 1': [2, 4, 'image/webp'] });
  const route = '/weaponpaints/' + encodeURIComponent('图 1');
  assert.equal(redirect(origin + route, 'script'), undefined);
  assert.equal(redirect('https://other.test' + route), undefined);
  assert.equal(redirect(origin + '/assets/%ZZ'), undefined);
  assert.equal(redirect(origin + '/assets/missing'), undefined);
  assert.equal((await request('caoren-image://other' + route)).status, 404);
  const url = redirect(origin + route + '?version=3');
  assert.equal(url, 'caoren-image://bundle' + route);
  const read = api.read;
  api.read = (...args) => args.at(-1)(null, 0);
  await assert.rejects(request(url), /读取不完整/);
  api.read = (...args) => args.at(-1)(new Error('busy'));
  await assert.rejects(request(url), /busy/);
  api.read = read;
  for (let i = 0; i < 2; i++) {
    const response = await request(redirect(origin + route));
    assert.equal(response.headers.get('Content-Type'), 'image/webp');
    assert.match(response.headers.get('Cache-Control'), /immutable/);
    assert.equal(await response.text(), 'CDEF');
  }
});
