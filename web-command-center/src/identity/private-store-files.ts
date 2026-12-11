import { randomUUID } from 'node:crypto';
import type fs from 'node:fs';
import path from 'node:path';

const renameWait = new Int32Array(new SharedArrayBuffer(4));

export function protectPrivateFile(fileSystem: typeof fs, file: string): boolean {
    const stat = fileSystem.lstatSync(file, { throwIfNoEntry: false });
    if (!stat) return false;
    if (!stat.isFile() || stat.nlink !== 1) throw new Error('Invalid private data file');
    if (process.platform !== 'win32') fileSystem.chmodSync(file, 0o600);
    return true;
}

export function writePrivateFile(fileSystem: typeof fs, file: string, contents: string | Buffer): void {
    const directory = path.dirname(file);
    fileSystem.mkdirSync(directory, { recursive: true, mode: 0o700 });
    const temporary = file + '.tmp-' + randomUUID();
    try {
        fileSystem.writeFileSync(temporary, contents, { encoding: 'utf8', mode: 0o600, flag: 'wx' });
        // A Windows sharing violation can briefly block an otherwise valid atomic rename.
        // Keep the old file in place while retrying, and fail normally if it stays locked.
        const retryDelays = [0, 10, 25, 50];
        for (const [attempt, delay] of retryDelays.entries()) {
            if (delay) Atomics.wait(renameWait, 0, 0, delay);
            try {
                fileSystem.renameSync(temporary, file);
                break;
            } catch (error) {
                const code = (error as NodeJS.ErrnoException).code;
                if ((code !== 'EPERM' && code !== 'EBUSY') || attempt === retryDelays.length - 1) throw error;
            }
        }
    } finally {
        fileSystem.rmSync(temporary, { force: true });
    }
}
