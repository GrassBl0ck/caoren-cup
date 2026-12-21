import fs from 'node:fs';
import { protectPrivateFile, writePrivateFile } from './identity/private-store-files';

// One service owns this setting. Changing maps, resetting a room or restarting
// the game must not silently change what an administrator chose.
export class QuickPlayAccess {
    private state = { quickPlayOpen: false, quickPlayRevision: 0 };

    constructor(private readonly file: string) {
        try {
            if (!protectPrivateFile(fs, file)) return;
            const saved = JSON.parse(fs.readFileSync(file, 'utf8'));
            if (typeof saved.quickPlayOpen !== 'boolean' || !Number.isSafeInteger(saved.quickPlayRevision)
                || saved.quickPlayRevision < 0) throw new Error('invalid quick play state');
            this.state = { quickPlayOpen: saved.quickPlayOpen, quickPlayRevision: saved.quickPlayRevision };
        } catch {
            console.warn('[草台杯] 直连设置读取失败，已关闭首页直连。');
        }
    }

    snapshot() {
        return { ...this.state };
    }

    update(open: boolean, expectedRevision: number) {
        if (this.state.quickPlayRevision !== expectedRevision) return false;
        if (this.state.quickPlayOpen === open) return true;
        const next = { quickPlayOpen: open, quickPlayRevision: expectedRevision + 1 };
        // Publish only after the atomic write, so a failed save cannot be reported as success.
        writePrivateFile(fs, this.file, JSON.stringify(next));
        this.state = next;
        return true;
    }
}
