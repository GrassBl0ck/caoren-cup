'use strict';

const fs = require('node:fs/promises');
const { crc32 } = require('node:zlib');
const path = require('node:path');
const { spawn } = require('node:child_process');
const { setTimeout: delay } = require('node:timers/promises');
const { findCs2Install, readVdf } = require('./cs2-key-config');
const { inspectWindowsSteam } = require('./windows-steam');

// Steam's item sizes provide an offline fallback when the Workshop API is unreachable.
const catalog = [
  { id: '3636075272', name: 'Train Minecraft', title: '列车停放站', bytes: 539468742 },
  { id: '3783280189', name: 'Cache Minecraft', title: '死城之谜', bytes: 564115308 },
  { id: '3335925044', name: 'Inferno Minecraft', title: '炼狱小镇', bytes: 607185669 },
  { id: '3305322546', name: 'Nuke Minecraft', title: '核子危机', bytes: 484166186 },
  { id: '3282096878', name: 'Mirage Minecraft (port)', title: '荒漠迷城', bytes: 149743499 },
  { id: '3298173545', name: 'Dust 2 Minecraft (new)', title: '炙热沙城 II', bytes: 299426518 },
  { id: '3316080007', name: 'Anubis Minecraft', title: '阿努比斯', bytes: 713202484 },
  { id: '3372778412', name: 'OPC Rats', title: '微缩卧室', bytes: 625999426 },
  { id: '3219506727', name: 'Lake', title: '湖畔住宅', bytes: 1027600465 },
  { id: '3071818846', name: 'de_rats_kitchoon', title: '微缩厨房', bytes: 42314589 },
  { id: '3565920324', name: 'de_rats_room', title: '微缩宿舍', bytes: 143648020 },
  { id: '3644811896', name: 'Prophunt Office', title: '办公室躲猫猫', bytes: 82491857 },
];
const metadataUrl = 'https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/';
const slowNetwork = 'Steam 下载失败或等待超时，请检查 Steam 下载队列后重试，或启用支持 Steam 下载的加速器。';
const officialGameAddress = /^(?:play\.caorencup\.icu|123\.206\.213\.166)(?::27015)?$/i;
const menuResourceId = '3810054981';

async function getWorkshopMetadata(request, ids, signal) {
  const form = new URLSearchParams({ itemcount: String(ids.length) });
  ids.forEach((id, i) => form.set('publishedfileids[' + i + ']', id));
  const timeout = AbortSignal.timeout(4500);
  const response = await request(metadataUrl, {
    method: 'POST', body: form, redirect: 'error', signal: signal ? AbortSignal.any([timeout, signal]) : timeout,
  });
  if (!response.ok) throw Error('Workshop metadata unavailable');
  const payload = await response.json();
  return (payload.response?.publishedfiledetails || []).flatMap(item => {
    const bytes = Number(item.file_size);
    if (item.result !== 1 || Number(item.consumer_app_id) !== 730 || !Number.isSafeInteger(bytes) || bytes <= 0) return [];
    // Preserve Steam's 64-bit content identifier without rounding it as a JavaScript number.
    const manifest = typeof item.hcontent_file === 'string' && /^[1-9]\d*$/.test(item.hcontent_file) ? item.hcontent_file : undefined;
    return [{ id: item.publishedfileid, bytes, manifest }];
  });
}

async function readManifest(apps) {
  try {
    const file = path.join(apps, 'workshop', 'appworkshop_730.acf');
    if ((await fs.stat(file)).size > 32 * 1024 * 1024) throw Error('工坊清单过大');
    return readVdf(await fs.readFile(file, 'utf8')).appworkshop || {};
  } catch (error) {
    if (error.code === 'ENOENT') return {};
    throw error;
  }
}

async function installed(apps, manifest, map) {
  const entry = manifest.workshopitemsinstalled?.[map.id];
  const expected = Number(entry?.size);
  if (!entry?.manifest || !Number.isSafeInteger(expected) || expected <= 0) return false;
  const detail = manifest.workshopitemdetails?.[map.id];
  if (detail?.latest_manifest && entry.manifest !== detail.latest_manifest) return false;
  if (map.manifest && entry.manifest !== map.manifest) return false;
  const directory = path.join(apps, 'workshop', 'content', '730', map.id);
  try {
    const files = await fs.readdir(directory, { withFileTypes: true });
    const vpk = files.find(file => file.isFile() && file.name.toLowerCase().endsWith('.vpk'));
    if (!vpk || !(await fs.stat(path.join(directory, vpk.name))).size) return false;
    // Workshop maps normally have a VPK and publish_data.txt. Catch partial local copies.
    let size = 0;
    const pending = [{ directory, files }];
    while (pending.length) {
      const current = pending.pop();
      const entries = current.files ?? await fs.readdir(current.directory, { withFileTypes: true });
      for (const file of entries) {
        const target = path.join(current.directory, file.name);
        if (file.isDirectory()) pending.push({ directory: target });
        if (file.isFile()) size += (await fs.stat(target)).size;
        if (size >= expected) return true;
      }
    }
    return false;
  } catch (error) {
    if (error.code === 'ENOENT') return false;
    throw error;
  }
}

// Steam can report a current manifest while a previous directory or an
// incomplete archive is still on disk. Check the resources CS2 will read.
const menuLayouts = [
  'ability_hud', 'admin_menu', 'atlas', 'binding_hud', 'carnival', 'chaos_hud', 'chaos_reveal',
  'combat_hud', 'first_round_guide', 'hud_effects', 'infection_hud', 'match_menu', 'player_menu', 'results', 'vote',
];
const menuStyles = [...menuLayouts, 'buff_icons', 'compact_menus', 'hud_positions', 'roulette_icons'];
const menuResources = new Set([
  ...menuLayouts.map(name => 'panorama/layout/custom_game/caoren_' + name + '.vxml_c'),
  ...menuStyles.map(name => 'panorama/styles/custom_game/caoren_' + name + '.vcss_c'),
  'models/caoren/chaos/barricade_full.vmdl_c',
  'models/caoren/chaos/barricade_half.vmdl_c',
]);

async function checkMenuResources(directory, index, names) {
  const required = new Set(menuResources);
  const file = path.join(directory, index);
  if ((await fs.stat(file)).size > 16 * 1024 * 1024) return false;
  const data = await fs.readFile(file);
  if (data.length < 28 || data.readUInt32LE(0) !== 0x55aa1234 || data.readUInt32LE(4) !== 2) return false;
  const end = 28 + data.readUInt32LE(8);
  const embeddedSize = data.readUInt32LE(12);
  if (end + embeddedSize > data.length) return false;
  let pos = 28;
  function next() {
    const zero = data.indexOf(0, pos);
    if (zero < pos || zero >= end) throw Error('工坊目录不完整');
    const value = data.toString('utf8', pos, zero);
    pos = zero + 1;
    return value;
  }
  for (let ext = next(); ext; ext = next()) {
    for (let folder = next(); folder; folder = next()) {
      for (let stem = next(); stem; stem = next()) {
        if (pos + 18 > end || data.readUInt16LE(pos + 16) !== 0xffff) return false;
        const crc = data.readUInt32LE(pos);
        const preload = data.readUInt16LE(pos + 4);
        const archive = data.readUInt16LE(pos + 6);
        const offset = data.readUInt32LE(pos + 8);
        const size = data.readUInt32LE(pos + 12);
        pos += 18 + preload;
        if (pos > end) return false;
        const volume = menuResourceId + '_' + String(archive).padStart(3, '0') + '.vpk';
        if (archive !== 0x7fff && !names.has(volume)) return false;
        const resource = folder + '/' + stem + '.' + ext;
        if (!menuResources.has(resource)) continue;
        if (!required.delete(resource)) return false;
        if (archive === 0x7fff && offset + size > embeddedSize) return false;
        if (size + preload === 0 || size + preload > 16 * 1024 * 1024) return false;
        const bytes = Buffer.alloc(size + preload);
        data.copy(bytes, 0, pos - preload, pos);
        const handle = await fs.open(path.join(directory, archive === 0x7fff ? index : volume), 'r');
        try {
          const at = archive === 0x7fff ? end + offset : offset;
          if ((await handle.read(bytes, preload, size, at)).bytesRead !== size || crc32(bytes) !== crc) return false;
        } finally { await handle.close(); }
      }
    }
  }
  return pos === end && required.size === 0;
}

async function menuPackageOnDisk(apps, expected) {
  const manifest = await readManifest(apps);
  const record = manifest.workshopitemsinstalled?.[menuResourceId];
  if (record?.manifest !== expected.manifest || Number(record.size) !== expected.bytes) return;
  const directory = path.join(apps, 'workshop', 'content', '730', menuResourceId);
  const entries = await fs.readdir(directory, { withFileTypes: true });
  const names = new Set(entries.map(file => file.name));
  const index = menuResourceId + '_dir.vpk';
  if (!names.has(index) || !names.has(menuResourceId + '_000.vpk') || entries.some(file => !file.isFile())) return;
  const files = await Promise.all(entries.map(entry => fs.stat(path.join(directory, entry.name))));
  if (files.some(file => file.size <= 0) || files.reduce((sum, file) => sum + file.size, 0) !== expected.bytes) return;
  if (!await checkMenuResources(directory, index, names)) return;
  const recheck = await readManifest(apps);
  const latest = recheck.workshopitemdetails?.[menuResourceId]?.latest_manifest;
  if (recheck.workshopitemsinstalled?.[menuResourceId]?.manifest !== expected.manifest ||
      (latest && latest !== expected.manifest)) return;
  return { changedAt: Math.max(...files.map(file => Math.max(file.mtimeMs, file.ctimeMs, file.birthtimeMs))) };
}

function workshopFailure(reason, message) {
  return { ok: false, reason: 'workshop_' + reason, message };
}

function requestSteamDownload(exe, id) {
  return new Promise((resolve, reject) => {
    const child = spawn(exe, ['+workshop_download_item', '730', id], { windowsHide: true, stdio: 'ignore' });
    child.once('spawn', () => { child.unref(); resolve(); });
    child.once('error', reject);
  });
}

async function checkSteamResult(job, id) {
  if (job.failed || job.logOffset === undefined) return;
  let handle;
  try {
    handle = await fs.open(job.logPath, 'r');
    const { size } = await handle.stat();
    const start = Math.max(size < job.logOffset ? 0 : job.logOffset, size - 128 * 1024);
    if (size === start) return;
    const buffer = Buffer.alloc(size - start);
    const { bytesRead } = await handle.read(buffer, 0, buffer.length, start);
    const lastLine = buffer.lastIndexOf(10, bytesRead - 1);
    if (lastLine < 0) return;
    job.logOffset = start + lastLine + 1;
    const marker = '[AppID 730] Download item ' + id + ' result : ';
    for (const line of buffer.toString('utf8', 0, lastLine).split('\n')) {
      const at = line.indexOf(marker);
      if (at >= 0) job.failed = line.slice(at + marker.length).trim() !== 'OK';
    }
  } catch { /* The Steam install manifest remains the source of readiness. */ }
  finally { if (handle) await handle.close(); }
}

function sameTarget(job, context, manifest) {
  return job.exe === context.exe && job.apps === context.apps && job.steamId === context.steamId &&
    (!job.manifest || !manifest || job.manifest === manifest);
}

class WorkshopMaps {
  constructor({ managed = false, inspect = inspectWindowsSteam, locate = findCs2Install, request = requestSteamDownload, fetchMetadata = fetch, now = Date.now, wait = delay } = {}) {
    this.managed = managed;
    this.inspect = inspect;
    this.locate = locate;
    this.request = request;
    this.fetchMetadata = fetchMetadata;
    this.now = now;
    this.wait = wait;
    this.maps = catalog.map(map => ({ ...map }));
    this.jobs = new Map();
    this.metadataAt = -Infinity;
    this.contextUntil = 0;
  }

  async refreshMetadata() {
    if (this.now() - this.metadataAt < 15 * 60_000) return;
    this.metadataAt = this.now();
    try {
      for (const item of await getWorkshopMetadata(this.fetchMetadata, this.maps.map(map => map.id))) {
        const map = this.maps.find(row => row.id === item.id);
        if (!map) continue;
        map.bytes = item.bytes;
        if (item.manifest) map.manifest = item.manifest;
      }
    } catch { /* The shipped catalog and Steam's own update manifest are still usable offline. */ }
  }

  async context() {
    if (!this.steamContext || this.now() >= this.contextUntil) {
      this.contextUntil = this.now() + 8000;
      this.steamContext = this.inspect().then(async steam => {
        if (!steam.ok) return { error: '请打开 Steam 并登录，在 Steam 库中安装 CS2 后重试。' };
        const { apps } = await this.locate(path.dirname(steam.steamExe));
        return { apps, exe: steam.steamExe, steamId: steam.steamId };
      }).catch(() => ({ error: '找不到 CS2 的 Steam 游戏库，请检查安装位置后重试。' }));
    }
    return this.steamContext;
  }

  async list() {
    void this.refreshMetadata();
    const context = await this.context();
    let manifest = {};
    let error = context.error || '';
    if (!error) {
      try { manifest = await readManifest(context.apps); }
      catch { error = '暂时读不到 Steam 的工坊清单，请稍后重试。'; }
    }
    const rows = await Promise.all(this.maps.map(async map => {
      let state = 'available';
      const job = this.jobs.get(map.id);
      const current = job && sameTarget(job, context, map.manifest);
      const ready = !error && await installed(context.apps, manifest, map).catch(() => false);
      if (ready) {
        if (current && this.jobs.get(map.id) === job) this.jobs.delete(map.id);
        state = 'ready';
      } else if (current) {
        await checkSteamResult(job, map.id);
        state = job.failed || this.now() - job.started >= 10 * 60_000 ? 'retry' : 'pending';
      }
      return { id: map.id, name: map.name, title: map.title, bytes: map.bytes, state };
    }));
    return { rows, error, hint: rows.some(row => row.state === 'retry') ? slowNetwork : '' };
  }

  async download(id) {
    const map = this.maps.find(row => row.id === id);
    if (!map) return { error: '这张地图不在本期清单中。' };
    const context = await this.context();
    if (context.error) return { error: context.error };
    try {
      await this.requestDownload(context, map, 10 * 60_000);
      return { ok: true };
    } catch {
      return { error: '无法把地图交给 Steam，请确认 Steam 已打开后重试。' };
    }
  }

  async requestDownload(context, { id, manifest }, maxAge, signal) {
    const { exe } = context;
    const logPath = path.join(path.dirname(exe), 'logs', 'workshop_log.txt');
    let job = this.jobs.get(id);
    if (!job || job.failed || !sameTarget(job, context, manifest) || this.now() - job.started >= maxAge) {
      job = { ...context, manifest, started: this.now(), logPath };
      const current = job;
      current.requested = (async () => {
        current.logOffset = await fs.stat(logPath).then(stat => stat.size, () => 0);
        signal?.throwIfAborted();
        await this.request(exe, id);
      })();
      this.jobs.set(id, current);
    }
    try {
      await job.requested;
      return job;
    } catch (error) {
      if (this.jobs.get(id) === job) this.jobs.delete(id);
      throw error;
    }
  }

  async prepareOfficialResources(address, steam, signal) {
    // Managed installations always use our resource pack, including custom match ports.
    if (!this.managed && !officialGameAddress.test(address)) return;
    let expected;
    try {
      expected = (await getWorkshopMetadata(this.fetchMetadata, [menuResourceId], signal)).find(item => item.id === menuResourceId);
    } catch { /* The official server must not accept an old cache on a failed version lookup. */ }
    signal?.throwIfAborted();
    if (!expected?.manifest) return workshopFailure('version_unavailable', '暂时无法从 Steam 确认菜单资源版本，请稍后再试。');
    let apps;
    try { ({ apps } = await this.locate(path.dirname(steam.steamExe))); }
    catch { return workshopFailure('library_unavailable', '找不到 CS2 的 Steam 游戏库。请确认已安装 CS2，再点进服。'); }
    signal?.throwIfAborted();
    const context = { apps, exe: steam.steamExe, steamId: steam.steamId };
    const previous = this.jobs.get(menuResourceId);
    const reuse = previous && sameTarget(previous, context, expected.manifest);
    const local = await menuPackageOnDisk(apps, expected).catch(() => undefined);
    signal?.throwIfAborted();
    if (local) {
      if (reuse && this.jobs.get(menuResourceId) === previous) this.jobs.delete(menuResourceId);
      if (!steam.running || (steam.gameStartedAt && local.changedAt <= steam.gameStartedAt)) return { ok: true };
      return workshopFailure('close_cs2', '无法确认当前游戏已加载新版菜单。请退出 CS2，保持 Steam 打开，再点一次进服。');
    }
    if (steam.running) {
      return workshopFailure('close_cs2', '菜单资源需要更新。请退出 CS2，保持 Steam 打开，再点一次进服。');
    }

    const timeout = 120_000;
    // Leaving the room cancels our wait, not Steam's download. Reuse only a still-pending request.
    if (reuse) await checkSteamResult(previous, menuResourceId);
    signal?.throwIfAborted();
    let job;
    try { job = await this.requestDownload(context, expected, timeout, signal); }
    catch {
      signal?.throwIfAborted();
      return workshopFailure('update_failed', '没能请求 Steam 更新菜单资源。请确认 Steam 已打开，再点进服。');
    }
    do {
      signal?.throwIfAborted();
      const updated = await menuPackageOnDisk(apps, expected).catch(() => undefined);
      signal?.throwIfAborted();
      if (updated) {
        if (this.jobs.get(menuResourceId) === job) this.jobs.delete(menuResourceId);
        return { ok: true };
      }
      await checkSteamResult(job, menuResourceId);
      if (job.failed) break;
      await this.wait(1000, undefined, { signal });
    } while (this.now() - job.started < timeout);
    if (this.jobs.get(menuResourceId) === job) this.jobs.delete(menuResourceId);
    return workshopFailure('update_failed', 'Steam 还没装好新版菜单资源。请检查 Steam 下载队列，完成后再点进服。');
  }
}

module.exports = { WorkshopMaps };
