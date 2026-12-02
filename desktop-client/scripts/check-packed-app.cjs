const { existsSync } = require('node:fs');
const { join, posix } = require('node:path');
const { listPackage } = require('@electron/asar');
const config = require('../package.json');

module.exports = async function checkPackedApp(context) {
  const archive = join(context.appOutDir, 'resources', 'app.asar');
  const required = config.build.files;
  const allowed = new Set(required);
  for (const file of required) {
    for (let directory = posix.dirname(file); directory !== '.'; directory = posix.dirname(directory)) {
      allowed.add(directory);
    }
  }
  const entries = new Set(listPackage(archive).map(entry => entry.replace(/\\/g, '/').replace(/^\//, '')));
  if ([...entries].some(entry => !allowed.has(entry)) ||
      required.some(file => !entries.has(file)) ||
      existsSync(archive + '.unpacked')) {
    throw new Error('The application archive contains unapproved or missing files.');
  }
};
