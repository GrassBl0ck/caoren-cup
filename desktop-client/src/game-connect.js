async function casualTarget(readStatus) {
  let status;
  try {
    status = await readStatus();
  } catch {
    return { ok: false, reason: 'server_status_unavailable' };
  }
  if (status?.success !== true) return { ok: false, reason: 'server_status_unavailable' };
  if (status.online !== true) return { ok: false, reason: 'server_offline' };
  if (!status.connectUrl) return { ok: false, reason: 'game_connect_url_invalid' };
  // Older self-hosted sites only publish joinAllowed.
  if (status.joinAllowed !== true || (status.casualJoinAllowed !== undefined && status.casualJoinAllowed !== true)) {
    return { ok: false, reason: 'casual_unavailable' };
  }
  return { ok: true, url: status.connectUrl };
}

async function connectCasualGame(shell, readStatus, steam, signal) {
  const target = await casualTarget(readStatus);
  if (!target.ok) return target;
  // Workshop downloads and a cold start can outlast a change to the server's role.
  return connectGameServer(shell, target.url, steam, undefined, signal, async () => {
    const latest = await casualTarget(readStatus);
    if (!latest.ok) return latest;
    if (latest.url !== target.url) return { ok: false, reason: 'server_changed' };
    return latest;
  });
}

// Report whether Windows accepted the Steam launch request; this cannot confirm a game connection.
async function connectGameServer(shell, rawUrl, steam, expectedSteamId, signal, recheck) {
  const connectUrl = typeof rawUrl === 'string' ? rawUrl.trim() : '';
  const address = /^steam:\/\/connect\/([A-Za-z0-9\[][A-Za-z0-9.\[\]:_-]*)\/?$/.exec(connectUrl)?.[1];
  if (!address) {
    return { ok: false, reason: 'game_connect_url_invalid' };
  }
  let keyNotice;
  try {
    signal?.throwIfAborted();
    if (steam) {
      let state = await steam.inspect();
      if (!state.ok) return { ok: false, reason: state.reason };
      if (expectedSteamId && state.steamId !== expectedSteamId) return { ok: false, reason: 'match_steam_locked' };
      if (state.running && state.perfectWorld) return { ok: false, reason: 'cs2_perfect_world_running' };
      const workshop = await steam.prepareWorkshop?.(state, address, signal);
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
        signal?.throwIfAborted();
        await steam.launchWorldwide(state.steamExe, file);
        if (!await steam.waitForGame()) return { ok: false, reason: 'cs2_start_timeout' };
        const started = await steam.inspect();
        if (!started.ok) return { ok: false, reason: started.reason };
        if (!started.running) return { ok: false, reason: 'cs2_start_timeout' };
        if (started.perfectWorld) return { ok: false, reason: 'cs2_perfect_world_running' };
        if (started.steamId !== state.steamId) return { ok: false, reason: 'match_steam_locked' };
      }
    }
    signal?.throwIfAborted();
    if (recheck) {
      const latest = await recheck();
      if (!latest.ok) return latest;
      signal?.throwIfAborted();
    }
    await shell.openExternal(connectUrl);
    return keyNotice ? { ok: true, keyNotice } : { ok: true };
  } catch (_error) {
    if (signal?.aborted) return { ok: false, reason: 'game_connect_cancelled' };
    return { ok: false, reason: 'steam_launch_failed' };
  }
}

module.exports = { connectGameServer, connectCasualGame };
