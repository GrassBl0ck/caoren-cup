const { readFileSync } = require('fs');
const { join } = require('path');

const packageJson = JSON.parse(readFileSync(join(__dirname, '..', 'package.json'), 'utf8'));

if (!packageJson.scripts?.dev || !packageJson.scripts?.['package:win']) {
  throw new Error('desktop-client package.json must expose dev and package:win scripts.');
}

if (!packageJson.devDependencies?.electron || !packageJson.devDependencies?.['electron-builder']) {
  throw new Error('desktop-client must declare electron and electron-builder dev dependencies.');
}

if (packageJson.build?.win?.target?.[0] !== 'portable') {
  throw new Error('desktop-client Windows build target must be portable.');
}

if (packageJson.build?.win?.signAndEditExecutable !== false) {
  throw new Error('desktop-client disables executable signing/editing to avoid Windows symlink permission failures.');
}

const { readServerOrigin } = require('../src/client-config');
if (Object.hasOwn(packageJson, 'managedDistribution') || packageJson.build.extraMetadata?.managedDistribution ||
    readServerOrigin(join(__dirname, '..', 'src'), undefined) !== null) {
  throw new Error('the public build must start without a default server.');
}
const lock = JSON.parse(readFileSync(join(__dirname, '..', 'package-lock.json'), 'utf8'));
if (lock.version !== packageJson.version || lock.packages[''].version !== packageJson.version) {
  throw new Error('client package and lockfile versions must match.');
}
const installer = readFileSync(join(__dirname, 'build-installer.js'), 'utf8');
if (!packageJson.scripts['package:installer'] || !installer.includes("createTarget(['msi'], Arch.x64)")) {
  throw new Error('the Windows release must provide the x64 MSI installer.');
}

const mainJs = readFileSync(join(__dirname, '..', 'src', 'main.js'), 'utf8');
if (!mainJs.includes('nodeIntegration: false') || !mainJs.includes('contextIsolation: true') || !mainJs.includes('sandbox: true')) {
  throw new Error('desktop-client BrowserWindow must keep nodeIntegration disabled, contextIsolation enabled and sandbox enabled.');
}

if (!mainJs.includes("preload: path.join(__dirname, 'preload.js')") || !mainJs.includes('isTrustedIpcEvent')) {
  throw new Error('desktop-client must use the fixed preload and validate IPC sender origin.');
}

if (!mainJs.includes('steam|steamlink')) {
  throw new Error('desktop-client must handle Steam external protocols.');
}

if (!/'CaorenCupDesktopClient\/'\s*\+\s*app\.getVersion\(\)/.test(mainJs) ||
    !mainJs.includes('${DESKTOP_CLIENT_USER_AGENT_TOKEN}')) {
  throw new Error('desktop-client must mark its user agent with the actual application version.');
}

const releaseFiles = packageJson.build.files;
if (!Array.isArray(releaseFiles) || releaseFiles.some(file =>
  typeof file !== 'string' || !/^(?:package\.json|src\/[a-z0-9-]+\.(?:js|css|html|png|jpg|txt)|src\/icons\/[a-z0-9-]+\.svg)$/.test(file))) {
  throw new Error('desktop-client release files must be individual application assets.');
}
console.log('desktop-client config check passed.');
