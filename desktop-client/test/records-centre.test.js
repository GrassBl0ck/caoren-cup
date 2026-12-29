'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const { EventEmitter } = require('node:events');
const { DemoDownloads } = require('../src/demo-downloads');

test('a completed demo can be located after restart, scoped by site and match, never via a supplied path', async t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'demo-restart-'));
  t.after(() => fs.rmSync(dir, { recursive:true, force:true }));
  const saved = path.join(dir, 'renamed.dem');
  fs.writeFileSync(saved, 'demo');
  const reveal = [];
  const create = () => new DemoDownloads({
    library:path.join(dir, 'library.json'), reveal:f=>reveal.push(f), isFile:fs.existsSync
  });
  const id = '12345678-1234-1234-1234-123456789abc';
  const base = 'https://site.example';
  const file = 'cup_'+id+'_1.dem';
  const url = base+'/api/player-center/match/archive/'+id+'/demo/'+file;
  const item = Object.assign(new EventEmitter(),{
    getURLChain:()=>[url],getContentDisposition:()=>'attachment',getFilename:()=>file,
    getSavePath:()=>saved,getReceivedBytes:()=>4
  });
  const session = new EventEmitter();
  const contents = Object.assign(new EventEmitter(), {
    session,
    downloadURL() {
      session.emit('will-download', {}, item, contents);
      item.emit('done', {}, 'completed');
    },
  });
  const first = await create().download(contents,url,file);
  const next = create();
  assert.deepEqual(next.localFiles('https://else.example',id),[]);
  assert.deepEqual(next.localFiles(base,'different'),[]);
  const [entry] = next.localFiles(base,id);
  assert.equal(entry.filename,'renamed.dem');
  assert.equal(entry.file,file);
  assert.ok(!JSON.stringify(entry).includes(dir));
  assert.equal(next.showInFolder(first.id),false);
  assert.equal(next.showInFolder(entry.id),true);
  assert.deepEqual(reveal,[saved]);
  fs.unlinkSync(saved);
  assert.deepEqual(next.localFiles(base,id),[]);
  assert.equal(next.showInFolder(entry.id),false);
});
