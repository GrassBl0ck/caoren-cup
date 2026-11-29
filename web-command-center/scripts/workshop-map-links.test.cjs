const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const { WorkshopMaps } = require('../../desktop-client/src/workshop-maps');

test('browser room lists the desktop workshop maps with their reference sizes and official subscription links', async () => {
    const html = readFileSync(path.join(__dirname, '../pages/room.html'), 'utf8');
    const panel = /<details id="workshop-maps">([\s\S]*?)<\/details>/.exec(html)?.[1];
    assert.ok(panel, 'The room needs a Workshop map section');
    const rows = [...panel.matchAll(/<li\b[^>]*>([\s\S]*?)<\/li>/g)].map(match => match[1]);
    const workshop = new WorkshopMaps({
        inspect: async () => ({ ok: false }),
        fetchMetadata: async () => ({ ok: false }),
    });
    const { rows: catalog } = await workshop.list();
    assert.equal(rows.length, catalog.length);
    for (const [index, map] of catalog.entries()) {
        const row = rows[index];
        const size = map.bytes >= 1e9 ? (map.bytes / 1e9).toFixed(2) + ' GB' : (map.bytes / 1e6).toFixed(1) + ' MB';
        assert.ok(row.includes('<strong>' + map.title + '</strong>'), map.title);
        assert.ok(row.includes('<small>' + map.name + '</small>'), map.name);
        assert.ok(row.includes('>' + size + '</span>'), size);
        assert.ok(row.includes('href="https://steamcommunity.com/sharedfiles/filedetails/?id=' + map.id + '"'), map.id);
        assert.match(row, /target="_blank"\s+rel="noopener noreferrer"/);
    }
});
