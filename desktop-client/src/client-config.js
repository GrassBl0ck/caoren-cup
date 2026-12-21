const fs = require('node:fs');
const path = require('node:path');
const { isDesktopAuthUrlAllowed } = require('./desktop-auth-client');

function readServerOrigin(directory, override) {
  try {
    const address = override ?? JSON.parse(fs.readFileSync(path.join(directory, 'server.json'), 'utf8').replace(/^\uFEFF/, '')).website;
    if (typeof address !== 'string' || !isDesktopAuthUrlAllowed(address)) return null;
    const url = new URL(address.trim());
    if (url.username || url.password || url.pathname !== '/' || url.search || url.hash) return null;
    return url.origin;
  } catch {
    return null;
  }
}

// Distribution settings are supplied at build time, never by the server or the user-editable server.json.
function distributionSettings({ origin, aliases = [], profile, publicKey }) {
  if (!Array.isArray(aliases)) throw new Error('Invalid distribution aliases');
  const origins = [origin, ...aliases];
  if (!origins.every(url => typeof url === 'string' && url.startsWith('https://') && new URL(url).origin === url) ||
      !Array.isArray(profile) || !profile.length || profile.some(part => typeof part !== 'string' || !/^[a-z0-9_-]+$/i.test(part)) ||
      typeof publicKey !== 'string' || !publicKey.startsWith('-----BEGIN PUBLIC KEY-----')) {
    throw new Error('Invalid distribution settings');
  }
  const key = require('node:crypto').createPublicKey(publicKey);
  if (key.asymmetricKeyType !== 'ed25519') throw new Error('Expected an Ed25519 update key');
  return { origin, aliases, profile, publicKey: key.export({ format: 'pem', type: 'spki' }) };
}

function resolveServer(directory, override, distribution) {
  const configured = readServerOrigin(directory, override);
  if (distribution) {
    const settings = distributionSettings(distribution);
    const unconfigured = override == null && !fs.existsSync(path.join(directory, 'server.json'));
    if (unconfigured || configured === settings.origin || settings.aliases.includes(configured)) {
      return { ...settings, managed: true };
    }
  }
  return { origin: configured, managed: false };
}

module.exports = { readServerOrigin, resolveServer, distributionSettings };
