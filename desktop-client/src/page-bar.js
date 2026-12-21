'use strict';

const { ipcRenderer } = require('electron');

window.addEventListener('DOMContentLoaded', () => {
  document.querySelector('button').onclick = () => ipcRenderer.send('caoren:bar:back');
  ipcRenderer.on('caoren:bar:title', (_event, title, loading) => {
    document.querySelector('strong').textContent = title;
    document.querySelector('p').hidden = !loading;
  });
});
