import assert from 'node:assert/strict';
import test from 'node:test';
import { groupImportStatements, sameSkinGroup, scopedLoadoutSql, SKIN_GROUP_SCHEMA, validateSkinGroupName } from './skin-groups';

test('a switch away and back invalidates old edits even when the group ID is the same', () => {
    assert.equal(sameSkinGroup({ id: 'one', version: 3 }, { id: 'one', version: 1 }), false);
    assert.equal(sameSkinGroup({ id: 'one', version: 3 }, { id: 'one', version: 3 }), true);
    assert.equal(sameSkinGroup(null, { id: 'one', version: 1 }), false);
    assert.equal(sameSkinGroup(null, null), true);
});

test('create and copy only add new rows; old Steam tables are only used as import sources', () => {
    assert.equal(SKIN_GROUP_SCHEMA.length, 5);
    assert.ok(SKIN_GROUP_SCHEMA.every(statement => statement.startsWith('CREATE TABLE IF NOT EXISTS skin_group')));
    for (const fromGroup of [false, true]) {
        const statements = groupImportStatements(fromGroup);
        assert.equal(statements.length, 3);
        for (const sql of statements) {
            assert.ok(sql.startsWith('INSERT INTO skin_group_'));
            assert.equal(sql.includes('FROM skin_group_'), fromGroup);
            assert.ok(sql.endsWith('WHERE steamid = ?'));
        }
    }
    const sql = 'UPDATE `weapon_loadouts` SET paint_id=? WHERE steamid=?';
    assert.equal(scopedLoadoutSql(sql, false), sql);
    assert.equal(scopedLoadoutSql(sql, true), sql.replace('weapon_loadouts', 'skin_group_weapon_loadouts'));
});

test('group names are normalized and control characters and overlong names rejected', () => {
    assert.equal(validateSkinGroupName('  酷炫  '), '酷炫');
    for (const invalid of ['', '  ', 'a\nb', 'x\u202Efoo', '长'.repeat(33), null]) {
        assert.throws(() => validateSkinGroupName(invalid));
    }
});
