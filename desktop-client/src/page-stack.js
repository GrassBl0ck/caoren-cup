'use strict';

const { WebContentsView } = require('electron');
const { EventEmitter } = require('node:events');
const path = require('node:path');

const barHeight = 46;
const stacks = new WeakMap();

// The local room stays alive underneath. Each web page owns a separate sandbox
// and preload. Only this local header can pop a page off the stack.
class PageStack {
  constructor(parent) {
    this.parent = parent;
    this.pages = [];
    this.bar = new WebContentsView({
      webPreferences: {
        nodeIntegration: false, contextIsolation: true, sandbox: true,
        preload: path.join(__dirname, 'page-bar.js'),
      },
    });
    this.bar.setBackgroundColor('#111212');
    const contents = this.bar.webContents;
    contents.setWindowOpenHandler(() => ({ action: 'deny' }));
    contents.on('will-navigate', event => event.preventDefault());
    contents.ipc.on('caoren:bar:back', event => {
      if (event.senderFrame === contents.mainFrame) this.current?.close();
    });
    contents.on('did-finish-load', () => {
      this.barReady = true;
      this.layout();
    });
    void contents.loadFile(path.join(__dirname, 'page-bar.html')).catch(() => {
      if (!parent.isDestroyed()) this.current?.close();
    });
    parent.on('resize', () => this.layout());
    parent.on('close', event => {
      // Respect the skin editor's existing unsaved-changes prompt on window close too.
      this.current?.emit('close', event);
    });
    parent.once('closed', () => {
      for (const page of [...this.pages]) page.close(true);
      if (!contents.isDestroyed()) contents.close();
      stacks.delete(parent);
    });
  }

  get current() { return this.pages.at(-1); }

  layout() {
    const page = this.current;
    if (!page || this.parent.isDestroyed()) return;
    const [width, height] = this.parent.getContentSize();
    const top = Math.min(height, barHeight);
    page.view.setBounds({ x: 0, y: top, width, height: height - top });
    this.bar.setBounds({ x: 0, y: 0, width, height: page.ready ? top : height });
    if (this.barReady && !this.bar.webContents.isDestroyed()) {
      this.bar.webContents.send('caoren:bar:title', page.title, !page.ready);
    }
  }

  push(page) {
    this.current?.view.setVisible(false);
    this.pages.push(page);
    this.parent.contentView.addChildView(page.view);
    this.parent.contentView.addChildView(this.bar);
    this.layout();
  }

  remove(page) {
    const active = page === this.current;
    this.pages = this.pages.filter(item => item !== page);
    if (this.parent.isDestroyed()) return;
    this.parent.contentView.removeChildView(page.view);
    if (!active) return;
    if (this.current) {
      this.current.view.setVisible(true);
      this.layout();
      this.current.focus();
    } else {
      this.parent.contentView.removeChildView(this.bar);
      this.parent.webContents.focus();
    }
  }
}

class EmbeddedPage extends EventEmitter {
  constructor(parent, options) {
    super();
    if (!stacks.has(parent)) stacks.set(parent, new PageStack(parent));
    this.stack = stacks.get(parent);
    this.ready = false;
    this.title = options.title;
    this.view = new WebContentsView({ webPreferences: options.webPreferences });
    this.view.setBackgroundColor(options.backgroundColor);
    this.webContents = this.view.webContents;
    this.webContents.on('did-start-navigation', (_event, _url, inPlace, isMainFrame) => {
      if (!isMainFrame || inPlace) return;
      this.ready = false;
      if (this.stack.current === this) this.stack.layout();
    });
    this.webContents.once('destroyed', () => this.close(true));
    this.webContents.on('render-process-gone', () => this.close(true));
    this.webContents.on('before-input-event', (event, input) => {
      if (input.type === 'keyDown' && input.alt && input.key === 'ArrowLeft' && !input.isAutoRepeat) {
        event.preventDefault();
        this.close();
      }
    });
    this.stack.push(this);
  }

  isDestroyed() { return !!this.closed || this.webContents.isDestroyed(); }
  isVisible() { return this.ready && this.stack.current === this; }
  setTitle(title) {
    this.title = title;
    if (this.stack.current === this) this.stack.layout();
  }

  loadURL(url) { return this.webContents.loadURL(url); }

  focus() {
    if (this.isVisible() && !this.isDestroyed()) this.webContents.focus();
  }

  show() {
    this.ready = true;
    if (this.stack.current === this) {
      this.stack.layout();
      this.focus();
    }
  }

  close(force = false) {
    if (this.closed) return;
    if (!force) {
      const event = { preventDefault() { this.defaultPrevented = true; } };
      this.emit('close', event);
      if (event.defaultPrevented) return;
    }
    this.closed = true;
    this.stack.remove(this);
    if (!this.webContents.isDestroyed()) this.webContents.close();
    this.emit('closed');
  }
}

module.exports = { EmbeddedPage };
