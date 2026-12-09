const { app, BrowserWindow, ipcMain, Menu, Tray, nativeImage, nativeTheme, screen, shell } = require('electron');
const path = require('node:path');
const fs = require('node:fs');
const { CodexUsageClient, normalizeUsage, readLocalSnapshot } = require('./codex-client.cjs');

let window;
let tray;
let refreshTimer;
let latestUsageResult;
const client = new CodexUsageClient();

const FULL_SIZE = { width: 390, height: 600 };
const MINI_SIZE = { width: 390, height: 46 }; // roughly the height of a Chrome tab strip
let miniMode = false;
let windowFrameless = false;
let windowHidden = false;
let pendingModeNotify = false;

function loadMode() {
  try {
    const file = path.join(app.getPath('userData'), 'widget-mode.json');
    miniMode = fs.readFileSync(file, 'utf8').trim() === 'mini';
  } catch { /* first run or unreadable: stay in full mode */ }
}

function saveMode() {
  try { fs.writeFileSync(path.join(app.getPath('userData'), 'widget-mode.json'), miniMode ? 'mini' : 'full'); }
  catch { /* settings are best-effort */ }
}

const themeSources = ['system', 'light', 'dark'];
let themeSource = 'system';

function loadTheme() {
  try {
    const saved = JSON.parse(fs.readFileSync(path.join(app.getPath('userData'), 'widget-theme.json'), 'utf8'));
    if (themeSources.includes(saved.theme)) themeSource = saved.theme;
  } catch {}
  return themeSource;
}

function saveTheme() {
  try {
    fs.mkdirSync(app.getPath('userData'), { recursive: true });
    fs.writeFileSync(path.join(app.getPath('userData'), 'widget-theme.json'), JSON.stringify({ theme: themeSource }));
  } catch {}
}

function backgroundForTheme() {
  return nativeTheme.shouldUseDarkColors ? '#10120f' : '#f5f7f0';
}

function applyTheme() {
  nativeTheme.themeSource = themeSource;
  window?.setBackgroundColor(backgroundForTheme());
}

function createWindow() {
  const size = miniMode ? MINI_SIZE : FULL_SIZE;
  window = new BrowserWindow({
    width: size.width,
    height: size.height,
    useContentSize: true,
    minWidth: miniMode ? 320 : 350,
    minHeight: miniMode ? 46 : 540,
    // Electron cannot change the native frame after creation, so mini mode
    // recreates the window frameless and lets the strip act as a drag handle.
    frame: !miniMode,
    resizable: !miniMode,
    maximizable: !miniMode,
    fullscreenable: !miniMode,
    skipTaskbar: miniMode,
    show: false,
    title: 'Codex Usage',
    backgroundColor: backgroundForTheme(),
    titleBarStyle: process.platform === 'darwin' ? 'hiddenInset' : 'default',
    autoHideMenuBar: true,
    webPreferences: {
      preload: path.join(__dirname, 'preload.cjs'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true
    }
  });
  window.loadFile(path.join(__dirname, 'renderer', 'index.html'));
  windowFrameless = miniMode;
  window.on('hide', () => { windowHidden = true; });
  window.on('show', () => { windowHidden = false; });
  window.once('ready-to-show', () => {
    if (!windowHidden) window.show();
    if (pendingModeNotify) { pendingModeNotify = false; window.webContents.send('mode:update', miniMode); }
  });
  window.on('close', (event) => {
    if (!app.isQuitting && tray) { event.preventDefault(); window.hide(); }
  });
}

// Electron has no runtime frame toggle, so switching modes rebuilds the window.
function applyMode() {
  if (!window) return;
  if (windowFrameless !== miniMode) {
    const wasVisible = window.isVisible();
    const wasOnTop = window.isAlwaysOnTop();
    window.removeAllListeners('close');
    window.destroy();
    createWindow();
    if (wasOnTop) window.setAlwaysOnTop(true, 'floating');
    if (!wasVisible) window.hide();
    pendingModeNotify = true; // send once the new renderer has loaded
  } else {
    const size = miniMode ? MINI_SIZE : FULL_SIZE;
    window.setContentSize(size.width, size.height);
    window?.webContents.send('mode:update', miniMode);
  }
}

function updateTraySettings() {
  tray?.setContextMenu(trayMenu());
  window?.webContents.send('settings:update', {
    alwaysOnTop: window?.isAlwaysOnTop() ?? false,
    theme: themeSource
  });
}

function setAlwaysOnTop(value) {
  window.setAlwaysOnTop(Boolean(value), 'floating');
  updateTraySettings();
  return window.isAlwaysOnTop();
}

function setTheme(value) {
  themeSource = themeSources.includes(value) ? value : 'system';
  saveTheme();
  applyTheme();
  updateTraySettings();
  return themeSource;
}

function setMiniMode(value) {
  miniMode = Boolean(value);
  saveMode();
  applyMode();
  updateTraySettings();
  return miniMode;
}

function trayMenu() {
  const usageItems = usageToolTip(latestUsageResult).split('\n').slice(1)
    .map((label) => ({ label, enabled: false }));
  return Menu.buildFromTemplate([
    { label: 'Always on top', type: 'checkbox', checked: window?.isAlwaysOnTop() ?? false,
      click: (item) => setAlwaysOnTop(item.checked) },
    { label: 'Light theme', type: 'checkbox', checked: !nativeTheme.shouldUseDarkColors,
      click: (item) => setTheme(item.checked ? 'light' : 'dark') },
    { label: 'Compact mode', type: 'checkbox', checked: miniMode,
      click: (item) => setMiniMode(item.checked) },
    { label: 'Open Codex Settings', click: () => shell.openExternal('https://chatgpt.com/#settings/Usage') },
    { type: 'separator' },
    ...usageItems,
    { type: 'separator' },
    { label: 'Quit', click: () => { app.isQuitting = true; app.quit(); } }
  ]);
}

// The tray icon's background colour reports how much of the 5-hour window is
// left; the other windows only feed the tooltip. Plans without a 5-hour limit
// (weekly-only or free-plan monthly) fall back to whichever window they
// report. Bands are half-open, so exactly 20% left is already orange and
// exactly 60% left is green.
function usageTint(usage) {
  const used = usage?.primary?.usedPercent ?? usage?.secondary?.usedPercent ?? usage?.monthly?.usedPercent;
  if (!Number.isFinite(used)) return 'neutral';
  const remaining = 100 - Math.max(0, Math.min(100, used));
  if (remaining < 20) return 'red';
  if (remaining < 40) return 'orange';
  if (remaining < 60) return 'yellow';
  return 'green';
}

const trayIconFiles = { neutral: 'tray.png', red: 'tray-red.png', orange: 'tray-orange.png', yellow: 'tray-yellow.png', green: 'tray-green.png' };
const trayIcons = new Map();

function loadTrayIcons() {
  for (const [name, file] of Object.entries(trayIconFiles)) {
    const image = nativeImage.createFromPath(path.join(__dirname, 'assets', file));
    if (image.isEmpty()) {
      // A missing tint falls back to the neutral lime icon; a missing neutral
      // icon is the pre-existing "run generate:icon" case and still shows.
      if (name !== 'neutral') continue;
      console.warn('Tray icon missing: run npm run generate:icon');
    }
    trayIcons.set(name, image);
  }
}

function trayIconFor(usage) {
  return trayIcons.get(usageTint(usage)) ?? trayIcons.get('neutral');
}

function createTray() {
  // nativeImage cannot decode SVG data URLs, which left an empty (invisible)
  // tray icon that still occupied a slot. Use real PNGs from src/assets.
  loadTrayIcons();
  tray = new Tray(trayIconFor());
  tray.setToolTip(usageToolTip());
  tray.setContextMenu(trayMenu());
  tray.on('click', () => { window.show(); window.focus(); });
}

function usageToolTip(result) {
  const lines = ['Codex Usage Widget'];
  if (!result?.ok || !result.usage) {
    return [...lines, 'Usage unavailable'].join('\n');
  }
  if (result.usage.source === 'local-cache') {
    lines.push('Offline snapshot — may be stale');
  }
  for (const [key, label] of [['primary', '5-hour'], ['secondary', 'Weekly'], ['monthly', 'Monthly']]) {
    const window = result.usage[key];
    // Only list the windows the plan actually reports, so free-plan accounts
    // show a single monthly line instead of empty rows.
    if (!window) continue;
    const remaining = `${100 - Math.round(Math.max(0, Math.min(100, window.usedPercent)))}% left`;
    lines.push(`${label}: ${remaining}`);
  }
  if (!result.usage.primary && !result.usage.secondary && !result.usage.monthly) {
    lines.push('Usage unavailable');
  }
  return lines.join('\n');
}

async function refresh() {
  let result;
  try {
    const usage = normalizeUsage(await client.readRateLimits());
    result = { ok: true, usage };
  } catch (error) {
    try { result = { ok: true, usage: readLocalSnapshot(), warning: error.message }; }
    catch { result = { ok: false, error: error.message }; }
  }
  latestUsageResult = result;
  tray?.setImage(trayIconFor(result.usage));
  tray?.setToolTip(usageToolTip(result));
  // Linux hosts require the context menu to be set again to show updates.
  tray?.setContextMenu(trayMenu());
  window?.webContents.send('usage:update', result);
  return result;
}

ipcMain.handle('usage:refresh', refresh);
ipcMain.handle('window:fitContent', (_event, height) => {
  if (!window || miniMode || !Number.isFinite(height) || height <= 0) return;
  const [width, currentHeight] = window.getContentSize();
  const frameHeight = window.getSize()[1] - currentHeight;
  const availableHeight = screen.getDisplayMatching(window.getBounds()).workAreaSize.height - frameHeight;
  const fittedHeight = Math.min(Math.ceil(height), availableHeight);
  // Grow to fit content without undoing a user's larger window size.
  if (fittedHeight > currentHeight) window.setContentSize(width, fittedHeight);
});
ipcMain.handle('window:setMiniMode', (_event, value) => setMiniMode(value));
ipcMain.handle('window:setAlwaysOnTop', (_event, value) => setAlwaysOnTop(value));
ipcMain.handle('app:setLoginItem', (_event, value) => {
  app.setLoginItemSettings({ openAtLogin: Boolean(value) });
  return app.getLoginItemSettings().openAtLogin;
});
ipcMain.handle('app:setTheme', (_event, value) => setTheme(value));
ipcMain.handle('app:getSettings', () => ({
  alwaysOnTop: window?.isAlwaysOnTop() ?? false,
  openAtLogin: app.getLoginItemSettings().openAtLogin,
  mini: miniMode,
  theme: themeSource
}));
ipcMain.handle('app:openUsage', () => shell.openExternal('https://chatgpt.com/#settings/Usage'));

app.whenReady().then(() => {
  loadMode();
  loadTheme();
  applyTheme();
  nativeTheme.on('updated', () => {
    window?.setBackgroundColor(backgroundForTheme());
    updateTraySettings();
  });
  createWindow();
  createTray();
  refresh();
  refreshTimer = setInterval(refresh, 60_000);
  app.on('activate', () => window?.show());
});
app.on('before-quit', () => { app.isQuitting = true; clearInterval(refreshTimer); client.close(); });
app.on('window-all-closed', () => { if (process.platform !== 'darwin' && !tray) app.quit(); });
