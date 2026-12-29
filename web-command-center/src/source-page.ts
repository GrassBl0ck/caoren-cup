import type { Express } from 'express';
import path from 'node:path';
import { readFileSync, lstatSync } from 'node:fs';

const repo = 'https://github.com/GrassBl0ck/caoren-cup';
const areas = ['cs', 'mc', 'web'] as const;
type Area = typeof areas[number];

// Only an explicitly selected snapshot may be served. Do not infer running code
// from package.json, a mutable branch, a release tag or a working directory.
function snapshot(dir: string | undefined, area: Area) {
    if (!dir || !path.isAbsolute(dir)) return;
    try {
        const record = JSON.parse(readFileSync(path.join(dir, area + '.json'), 'utf8'));
        const { commit, version, mode } = record;
        if (typeof commit !== 'string' || !/^[a-f0-9]{40}$/.test(commit) ||
            typeof version !== 'string' || !/^[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.-]{1,40})?$/.test(version)) return;
        const label = 'v' + version + ' · ' + commit.slice(0, 12);
        if (mode === 'github') return { label, href: repo + '/archive/' + commit + '.zip', file: undefined };
        if (mode !== 'archive') return;
        const name = area + '-' + commit + '.zip';
        const file = path.join(dir, name);
        const stat = lstatSync(file);
        if (stat.isFile() && stat.size > 0 && stat.size === record.bytes)
            return { label, href: '/source/' + name, file };
    } catch {
        // A missing or invalid record must never send users to another build.
    }
}

export function registerSourcePage(app: Express, dir = process.env.CC_SOURCE_DIR) {
    const template = readFileSync(path.resolve(__dirname, '../pages/source.html'), 'utf8');
    app.get('/source', (_req, res) => {
        let html = template;
        for (const area of areas) {
            const item = snapshot(dir, area);
            const output = item
                ? '<span>' + item.label + '</span><a class="download" href="' + item.href + '">下载对应源码 ↓</a>'
                : '<span class="pending">暂未提供此服务的对应版本源码</span>';
            html = html.replace('<!-- ' + area + ' -->', output);
        }
        res.set('Cache-Control', 'no-store').type('html').send(html);
    });
    app.get('/source/style.css', (_req, res) => {
        res.sendFile(path.resolve(__dirname, '../public/css/source.css'));
    });
    app.get(/^\/source\/(cs|mc|web)-[0-9a-f]{40}\.zip$/, (req, res) => {
        const item = snapshot(dir, req.params[0] as Area);
        if (!item?.file || req.path !== item.href) return res.sendStatus(404);
        res.set('Cache-Control', 'no-store').download(item.file);
    });
}
