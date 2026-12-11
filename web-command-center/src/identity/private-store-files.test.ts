import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { writePrivateFile } from './private-store-files';

function fixture(t: { after: (cleanup: () => void) => void }) {
    const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'caoren-private-rename-'));
    const file = path.join(directory, 'sessions.json');
    fs.writeFileSync(file, 'previous');
    t.after(() => {
        fs.unlinkSync(file);
        fs.rmdirSync(directory);
    });
    return { directory, file };
}

test('a temporary sharing violation still atomically writes and cleans up', (t) => {
    const { directory, file } = fixture(t);
    let attempts = 0;
    const fileSystem = {
        ...fs,
        renameSync(from: fs.PathLike, to: fs.PathLike) {
            if (++attempts <= 2) {
                assert.equal(fs.readFileSync(file, 'utf8'), 'previous');
                throw Object.assign(new Error('temporarily unavailable'), { code: attempts === 1 ? 'EPERM' : 'EBUSY' });
            }
            fs.renameSync(from, to);
        },
    };
    writePrivateFile(fileSystem, file, 'replacement');
    assert.equal(attempts, 3);
    assert.equal(fs.readFileSync(file, 'utf8'), 'replacement');
    assert.deepEqual(fs.readdirSync(directory), ['sessions.json']);
});

test('a permanent rename error does not replace the prior file or leave a temporary file', (t) => {
    const { directory, file } = fixture(t);
    let attempts = 0;
    const fileSystem = {
        ...fs,
        renameSync() {
            attempts++;
            throw Object.assign(new Error('invalid path'), { code: 'EINVAL' });
        },
    };
    assert.throws(() => writePrivateFile(fileSystem, file, 'replacement'), /invalid path/);
    assert.equal(attempts, 1);
    assert.equal(fs.readFileSync(file, 'utf8'), 'previous');
    assert.deepEqual(fs.readdirSync(directory), ['sessions.json']);
});
