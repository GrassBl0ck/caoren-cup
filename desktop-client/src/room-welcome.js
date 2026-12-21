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
  let required = true;
  dialog.addEventListener('cancel', event => {
    if (required) event.preventDefault();
  });
  dialog.addEventListener('keydown', event => {
    if (required && event.key === 'Escape') event.preventDefault();
  });
  dialog.showModal();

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
    const profile = steam?.ok && steam.steamId ? steam.steamId : 'guest';
    const key = 'caoren:welcome:1:' + profile;
    let saved;
    try { saved = localStorage.getItem(key); } catch { /* Read for this session only. */ }
    function save(value) {
      try { localStorage.setItem(key, String(value)); } catch { /* Storage unavailable. */ }
    }
    next.onclick = () => {
      if (next.disabled) return;
      if (required && tour.hidden) return showTour(true);
      const firstVisit = required;
      required = false;
      dialog.close();
      if (firstVisit) {
        save('done');
        document.getElementById('tutorial-start').click();
      }
    };
    if (saved === 'done') {
      required = false;
      next.disabled = false;
      dialog.close();
      return;
    }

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
        : '读完后，继续看操作指引。';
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
