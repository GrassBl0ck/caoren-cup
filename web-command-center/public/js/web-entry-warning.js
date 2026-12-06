'use strict';

const webEntry = document.getElementById('web-entry');
const warningDialog = document.getElementById('web-entry-warning');
const confirmWebEntry = document.getElementById('web-entry-confirm');
let confirmAt = 0;
let countdown;

function updateWebEntryCountdown() {
  const remaining = Math.max(0, Math.ceil((confirmAt - performance.now()) / 1000));
  confirmWebEntry.disabled = remaining > 0;
  confirmWebEntry.textContent = remaining ? '确认进入（' + remaining + '）' : '确认进入';
  if (!remaining) clearInterval(countdown);
}

webEntry.addEventListener('click', () => {
  if (warningDialog.open) return;
  clearInterval(countdown);
  confirmAt = performance.now() + 15_000;
  updateWebEntryCountdown();
  warningDialog.showModal();
  countdown = setInterval(updateWebEntryCountdown, 200);
});

confirmWebEntry.addEventListener('click', () => {
  if (warningDialog.open && performance.now() >= confirmAt) window.location.assign('/room');
});

warningDialog.addEventListener('close', () => {
  if (!warningDialog.open) clearInterval(countdown);
});
