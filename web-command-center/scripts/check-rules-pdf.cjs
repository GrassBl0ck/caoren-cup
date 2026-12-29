const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const pdfPath = path.resolve(__dirname, '..', 'public', 'downloads', 'caoren-cup-full-rules.pdf');
assert.ok(fs.existsSync(pdfPath), '完整规则 PDF 不存在');
const pdf = fs.readFileSync(pdfPath);
assert.ok(pdf.length > 50_000, '完整规则 PDF 体积异常');
assert.equal(pdf.subarray(0, 5).toString('ascii'), '%PDF-', '下载资产不是 PDF');

const sourcePath = path.resolve(__dirname, '..', '..', 'docs', 'rules', 'caoren-cup-full-rules.md');
const source = fs.readFileSync(sourcePath, 'utf8').replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n');
const fingerprint = createHash('sha256').update(source).digest('hex');
assert.ok(pdf.includes('/Keywords (caotai-rules-' + fingerprint + ')'),
  'PDF 与规则原稿版本不同，请用 scripts/build-rules-pdf.py 重新生成后复查下载。');

const generatorPath = path.resolve(__dirname, '..', '..', 'scripts', 'build-rules-pdf.py');
const generator = fs.readFileSync(generatorPath, 'utf8');
assert.ok(generator.includes("r'^(#{1,4})\\s+(.+)$'"), 'PDF 生成器必须支持四级标题');
assert.ok(generator.includes('escaped_angle_url'), 'PDF 生成器必须清理尖括号网址标记');
console.log('rules PDF contract checks passed');
