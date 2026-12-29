const { lookup } = require('node:dns/promises');
const { isIP } = require('node:net');

function parseDestination(url) {
  if (typeof url !== 'string') return null;
  const parts = /^steam:\/\/connect\/([a-z0-9][a-z0-9._-]*|\[[a-f0-9:]+\])(?::(\d{1,5}))?\/?$/i.exec(url.trim());
  if (!parts) return null;
  const [, host, port] = parts;
  if (port && (Number(port) === 0 || Number(port) > 65535)) return null;
  if (host.startsWith('[') && isIP(host.slice(1, -1)) !== 6) return null;
  const suffix = port ? ':' + port : '';
  return { host, suffix, address: host + suffix };
}

// Steam can accept a domain link without ever contacting CS2. Resolve on each
// attempt, keeping the original host for workshop policy and server comparisons.
async function steamAddress(target, resolve = lookup) {
  if (isIP(target.host) || target.host.startsWith('[')) return target.address;
  let timer;
  try {
    const timeout = new Promise((_, reject) => {
      timer = setTimeout(() => reject(new Error('lookup timeout')), 6000);
    });
    const addresses = await Promise.race([resolve(target.host, { all: true }), timeout]);
    const ipv4 = addresses.find(item => isIP(item.address) === 4);
    if (ipv4) return ipv4.address + target.suffix;
    const ipv6 = addresses.find(item => isIP(item.address) === 6);
    if (ipv6) return '[' + ipv6.address + ']' + target.suffix;
    return null;
  } catch {
    return null;
  } finally {
    clearTimeout(timer);
  }
}

async function casualTarget(readStatus) {
  let status;
  try {
    status = await readStatus();
  } catch {
    return { ok: false, reason: 'server_status_unavailable' };
  }
  if (status?.success !== true) return { ok: false, reason: 'server_status_unavailable' };
  if (status.quickPlayOpen === false) return { ok: false, reason: 'quick_play_closed' };
  if (status.quickPlayOpen !== undefined && status.quickPlayOpen !== true)
    return { ok: false, reason: 'server_status_unavailable' };
  if (status.online !== true) return { ok: false, reason: 'server_offline' };
  if (!parseDestination(status.connectUrl)) return { ok: false, reason: 'game_connect_url_invalid' };
  // Older self-hosted sites only publish joinAllowed.
  if (status.joinAllowed !== true || (status.casualJoinAllowed !== undefined && status.casualJoinAllowed !== true)) {
    return { ok: false, reason: 'casual_unavailable' };
  }
  return { ok: true, url: status.connectUrl, revision: status.quickPlayRevision };
}

async function recheckCasualTarget(readStatus, target) {
  const latest = await casualTarget(readStatus);
  if (!latest.ok) return latest;
  if (latest.url !== target.url || latest.revision !== target.revision) return { ok: false, reason: 'server_changed' };
  return latest;
}

async function copyCasualCommand(clipboard, readStatus, lookup) {
  const target = await casualTarget(readStatus);
  if (!target.ok) return target;
  const parsed = parseDestination(target.url);
  const address = await steamAddress(parsed, lookup);
  const latest = await recheckCasualTarget(readStatus, target);
  if (!latest.ok) return latest;
  clipboard.writeText('connect ' + (address || parsed.address));
  return { ok: true };
}

async function connectCasualGame(shell, readStatus, steam, signal) {
  const target = await casualTarget(readStatus);
  if (!target.ok) return target;
  // Workshop downloads and a cold start can outlast a change to the server's role.
  return connectGameServer(shell, target.url, steam, undefined, signal, () => recheckCasualTarget(readStatus, target));
}

// Report whether Windows accepted the Steam launch request; this cannot confirm a game connection.
async function connectGameServer(shell, rawUrl, steam, expectedSteamId, signal, recheck) {
  const target = parseDestination(rawUrl);
  if (!target) return { ok: false, reason: 'game_connect_url_invalid' };
  let keyNotice, initialSteamId;
  try {
    signal?.throwIfAborted();
    if (steam) {
      let state = await steam.inspect();
      if (!state.ok) return { ok: false, reason: state.reason };
      initialSteamId = state.steamId;
      if (expectedSteamId && state.steamId !== expectedSteamId) return { ok: false, reason: 'match_steam_locked' };
      if (state.running && state.perfectWorld) return { ok: false, reason: 'cs2_perfect_world_running' };
      const workshop = await steam.prepareWorkshop?.(state, target.address, signal);
      signal?.throwIfAborted();
      if (workshop) {
        if (!workshop.ok) return workshop;
        const latest = await steam.inspect();
        if (!latest.ok) return { ok: false, reason: latest.reason };
        if (latest.steamId !== state.steamId || latest.steamExe !== state.steamExe) return { ok: false, reason: 'match_steam_locked' };
        if (latest.running && latest.perfectWorld) return { ok: false, reason: 'cs2_perfect_world_running' };
        if (!state.running && latest.running) return { ok: false, reason: 'cs2_launch_changed' };
        state = latest;
      }
      signal?.throwIfAborted();
      if (!state.running) {
        let file;
        if (steam.prepareKeys) {
          try { ({ file, notice: keyNotice } = await steam.prepareKeys(state)); }
          catch { keyNotice = '无法确认或写入游戏键位，本次未加载草台杯绑定。'; }
        }
        if (file) {
          const latest = await steam.inspect();
          if (!latest.ok) return { ok: false, reason: latest.reason };
          if (latest.steamId !== state.steamId) return { ok: false, reason: 'match_steam_locked' };
          if (latest.running) return { ok: false, reason: 'cs2_launch_changed' };
        }
        if (recheck) {
          const permission = await recheck();
          if (!permission.ok) return permission;
        }
        signal?.throwIfAborted();
        await steam.launchWorldwide(state.steamExe, file);
        signal?.throwIfAborted();
        const ready = await steam.waitForGame(signal);
        signal?.throwIfAborted();
        if (!ready) return { ok: false, reason: 'cs2_start_timeout' };
        const started = await steam.inspect();
        if (!started.ok) return { ok: false, reason: started.reason };
        if (!started.running) return { ok: false, reason: 'cs2_start_timeout' };
        if (started.perfectWorld) return { ok: false, reason: 'cs2_perfect_world_running' };
        if (started.steamId !== state.steamId) return { ok: false, reason: 'match_steam_locked' };
      }
    }
    signal?.throwIfAborted();
    const address = await steamAddress(target, steam?.lookup);
    signal?.throwIfAborted();
    if (!address) return { ok: false, reason: 'game_dns_failed' };
    if (steam?.preparePlay) {
      // The Steam account can change while downloading maps or resolving the server.
      const current = await steam.inspect();
      signal?.throwIfAborted();
      if (!current.ok) return { ok: false, reason: current.reason };
      if (current.running && current.perfectWorld) return { ok: false, reason: 'cs2_perfect_world_running' };
      if (current.steamId !== initialSteamId) return { ok: false, reason: 'match_steam_locked' };
      try {
        await steam.preparePlay(current.steamId);
      } catch {
        // Linking is optional. A slow or older website must not prevent joining.
      }
      signal?.throwIfAborted();
    }
    // Resolution, Steam startup and profile preparation may take many seconds.
    // Do not rely on the last UI poll or on permission from before those steps.
    if (recheck) {
      const permission = await recheck();
      if (!permission.ok) return permission;
      signal?.throwIfAborted();
    }
    await shell.openExternal('steam://connect/' + address);
    return keyNotice ? { ok: true, keyNotice } : { ok: true };
  } catch (_error) {
    if (signal?.aborted) return { ok: false, reason: 'game_connect_cancelled' };
    return { ok: false, reason: 'steam_launch_failed' };
  }
}

module.exports = { connectGameServer, connectCasualGame, copyCasualCommand, casualTarget, parseDestination, steamAddress };
