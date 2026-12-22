'use strict';

(() => {
  const duration = 120_000;
  const dialog = document.getElementById('welcome');
  const body = dialog.querySelector('.welcome-body');
  const title = document.getElementById('welcome-title');
  const rules = document.getElementById('welcome-rules');
  const tour = document.getElementById('welcome-tour');
  const progress = document.getElementById('reading-progress');
  const timer = document.getElementById('reading-time');
  const next = document.getElementById('welcome-next');
  const tutorial = document.getElementById('tutorial-start');
  let required = true;
  dialog.addEventListener('cancel', event => {
    if (required) event.preventDefault();
  });
  dialog.addEventListener('keydown', event => {
    if (required && event.key === 'Escape') event.preventDefault();
  });

  function showTour(show) {
    rules.hidden = show;
    tour.hidden = !show;
    title.textContent = show ? '从哪里开始？' : '玩家公约';
    document.getElementById('reading-status').hidden = show || !required;
    next.textContent = !required ? '关闭' : show ? '开始教程' : '我已读完';
    body.scrollTop = 0;
    body.focus();
  }

  document.getElementById('review-rules').addEventListener('click', () => {
    if (required) return;
    document.getElementById('room-menu').hidePopover();
    dialog.setAttribute('closedby', 'closerequest');
    dialog.showModal();
    showTour(false);
  });

  async function start() {
    // This is a local reading preference, never proof of identity. The key
    // stays stable across app upgrades and applies even before signing in.
    let steam;
    try {
      steam = await Promise.race([
        window.caorenDesktop.inspectSteam(),
        new Promise(resolve => setTimeout(resolve, 3000)),
      ]);
    } catch { /* Steam may not be running on first launch. */ }
    const steamId = steam?.ok && steam.steamId;
    const prefix = 'caoren:welcome:1:';
    const guestKey = prefix + 'guest';
    const key = steamId ? prefix + steamId : guestKey;
    let saved;
    try {
      saved = localStorage.getItem(key);
      // If Steam is offline, a previous reading on this device is enough.
      // Only the first identified account may inherit a guest's reading.
      if (!steamId || localStorage.getItem(guestKey) === 'done') {
        const hasReader = Object.keys(localStorage).some(name =>
          name.startsWith(prefix) && name !== guestKey && localStorage.getItem(name) === 'done');
        if (!steamId && hasReader) saved = 'done';
        if (steamId && !hasReader) {
          localStorage.setItem(key, 'done');
          saved = 'done';
        }
      }
    } catch { /* Read for this session only. */ }
    function save(value) {
      try {
        localStorage.setItem(key, String(value));
      } catch { /* Storage unavailable. */ }
    }
    next.onclick = () => {
      if (next.disabled) return;
      if (required && tour.hidden) {
        save('done');
        if (!tutorial.hidden) return showTour(true);
      }
      const startTutorial = required && !tutorial.hidden;
      required = false;
      dialog.close();
      if (startTutorial) tutorial.click();
    };
    document.body.inert = false;
    if (saved === 'done') {
      required = false;
      next.disabled = false;
      return;
    }

    dialog.showModal();
    let elapsed = Math.max(0, Math.min(duration, Number(saved) || 0));
    let checkpoint = elapsed;
    let previous = performance.now();
    let visible = !document.hidden;
    function tick() {
      const now = performance.now();
      // A background window or a sleeping computer must not finish the timer.
      if (visible) elapsed = Math.min(duration, elapsed + Math.min(now - previous, 1000));
      previous = now;
      visible = !document.hidden;
      const left = Math.ceil((duration - elapsed) / 1000);
      progress.value = elapsed / 1000;
      timer.textContent = left
        ? '请先读完公约，还剩 ' + Math.floor(left / 60) + ':' + String(left % 60).padStart(2, '0')
        : '阅读时间已满，请确认已读。';
      if (!left || !visible || elapsed - checkpoint >= 5000) {
        checkpoint = Math.floor(elapsed);
        save(checkpoint);
      }
      if (!left) {
        clearInterval(interval);
        document.removeEventListener('visibilitychange', tick);
        next.disabled = false;
      }
    }
    const interval = setInterval(tick, 250);
    document.addEventListener('visibilitychange', tick);
    tick();
  }
  void start();
})();
