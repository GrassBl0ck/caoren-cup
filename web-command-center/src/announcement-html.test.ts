import assert from 'node:assert/strict';
import test from 'node:test';
import fs from 'node:fs';
import { registerLobbyAnnouncementRoutes, readLobbyAnnouncement } from './routes/lobby-announcement-routes';
import { sanitizeAnnouncementHtml } from './announcement-html';

test('announcement HTML keeps safe formatting and removes executable content', () => {
    const result = sanitizeAnnouncementHtml(
        '<script>alert(1)</script><p onclick="bad()"><strong>安全内容</strong></p>',
    );
    assert.equal(result, '<p><strong>安全内容</strong></p>');
});

test('announcement links allow safe protocols and reject javascript URLs', () => {
    assert.equal(
        sanitizeAnnouncementHtml('<a href="https://example.com">规则</a>'),
        '<a href="https://example.com" target="_blank" rel="noopener noreferrer">规则</a>',
    );
    assert.equal(sanitizeAnnouncementHtml('<a href="javascript:alert(1)">危险</a>'), '<a>危险</a>');
});

test('announcement link sanitization is idempotent for URL query entities', () => {
    const deeplyEncodedAmpersand = `&${'amp;'.repeat(12)}`;
    const inputs = [
        '<a href="https://example.com/rules?a=1&b=2&c=3">HTTPS</a>',
        '<a href="/rules?a=1&amp;b=2">相对地址</a>',
        '<a href="mailto:test@example.com?subject=草人杯&amp;body=欢迎">邮件</a>',
        '<a href="https://example.com/rules?a=1&amp;b=2">已有实体</a>',
        `<a href="https://example.com/rules?a=1${deeplyEncodedAmpersand}b=2">深层实体</a>`,
    ];

    for (const input of inputs) {
        const once = sanitizeAnnouncementHtml(input);
        assert.equal(sanitizeAnnouncementHtml(once), once, input);
        assert.equal(once.includes('&amp;amp;'), false, input);
    }
});

test('announcement links reject entity-obfuscated dangerous protocols', () => {
    const dangerous = [
        'jav&#x61;script:alert(1)',
        'javascript&#58;alert(1)',
        'java&amp;#x73;cript:alert(1)',
        '&#106;&#97;&#118;&#97;&#115;&#99;&#114;&#105;&#112;&#116;&#58;alert(1)',
    ];
    for (const href of dangerous) {
        assert.equal(sanitizeAnnouncementHtml(`<a href="${href}">危险</a>`), '<a>危险</a>', href);
    }
});

test('announcement HTML applies the requested length limit before sanitizing', () => {
    assert.equal(sanitizeAnnouncementHtml('<p>abcdef</p>', 5), '<p>ab');
});

test('大厅公告写入中断不覆盖旧公告，不广播假成功；同一管理员重试可保存', t => {
    const original = JSON.stringify({ title: '旧公告', html: '保留', enabled: true, updatedAt: 1 });
    const contents = new Map<string, string>();
    let interrupt = true;
    t.mock.method(fs, 'mkdirSync', () => {});
    t.mock.method(fs, 'existsSync', () => true);
    t.mock.method(fs, 'readFileSync', (file: string) => contents.get(file) ?? original);
    t.mock.method(fs, 'writeFileSync', (file: string, body: string) => {
        contents.set(file, interrupt ? body.slice(0, 3) : body);
        if (interrupt) throw Error('interrupted');
    });
    t.mock.method(fs, 'renameSync', (from: string, to: string) => {
        contents.set(to, contents.get(from)!);
        contents.delete(from);
    });
    t.mock.method(fs, 'rmSync', (file: string) => { contents.delete(file); });
    let save: Function;
    const notified: string[] = [];
    const publicTitles: string[] = [];
    registerLobbyAnnouncementRoutes({
        get() {},
        post(_name: string, callback: Function) { save = callback; },
    } as any, {
        isMatchAdmin: () => true,
        notify: message => notified.push(message),
        broadcastAnnouncement: value => publicTitles.push(value.title),
    });
    const request = () => {
        const res = {
            code: 200, body: null as any,
            status(n: number) { this.code = n; return this; },
            json(value: unknown) { this.body = value; },
        };
        save({ body: { announcement: { enabled: true, title: '新公告', html: '正文' } } }, res);
        return res;
    };
    const failed = request();
    assert.equal(failed.code, 503);
    assert.match(failed.body.error, /重试/);
    assert.equal(readLobbyAnnouncement().title, '旧公告');
    assert.equal(notified.length + publicTitles.length, 0);
    assert.equal(contents.size, 0);
    interrupt = false;
    assert.equal(request().body.success, true);
    assert.equal(readLobbyAnnouncement().title, '新公告');
    assert.deepEqual(publicTitles, ['新公告']);
    assert.equal(notified.length, 1);
});
