const host = "com.watch.desktop";
const browser = /\bEdg\//.test(navigator.userAgent) ? "Edge" : "Chrome";
const pendingSites = new Map();
let port = null;
let connected = false;
let start = null;

async function sessionId() {
  const state = await chrome.storage.session.get("watchSession");
  if (state.watchSession) return state.watchSession;
  const watchSession = crypto.randomUUID();
  await chrome.storage.session.set({ watchSession });
  return watchSession;
}

function ensureConnection() {
  if (port || start) return start;
  start = connect().finally(() => { start = null; });
  return start;
}

async function connect() {
  const session = await sessionId();
  const native = chrome.runtime.connectNative(host);
  port = native;
  native.onMessage.addListener(message => {
    if (native !== port) return;
    if (message.type === "ready") { connected = true; return; }
    if (!connected || message.session !== session || typeof message.request !== "string" ||
        !/^[a-f0-9]{32}$/i.test(message.request)) return;
    void respond(native, message);
  });
  native.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (native === port) {
      port = null;
      connected = false;
      pendingSites.clear();
    }
  });
  native.postMessage({ type: "hello", version: 1, browser, session });
}

function webUrl(value) {
  try {
    const url = new URL(value);
    if (!["http:", "https:"].includes(url.protocol) || url.username || url.password) return null;
    if (url.hostname === "chromewebstore.google.com" || url.hostname === "microsoftedge.microsoft.com") return null;
    return url;
  } catch { return null; }
}

function safeUrl(url) {
  return url.origin + url.pathname;
}

function permissionPattern(url) {
  return url.protocol + "//" + url.hostname + "/*";
}

async function listedTabs() {
  const [tabs, windows, permissions, lastWindow] = await Promise.all([
    chrome.tabs.query({}), chrome.windows.getAll({ windowTypes: ["normal"] }), chrome.permissions.getAll(),
    chrome.windows.getLastFocused({ windowTypes: ["normal"] }).catch(() => null)
  ]);
  const focused = new Set(windows.filter(window => window.focused).map(window => window.id));
  const normal = new Set(windows.map(window => window.id));
  const granted = new Set(permissions.origins ?? []);
  return tabs.filter(tab => !tab.incognito && tab.id >= 0 && normal.has(tab.windowId)).map(tab => {
    const url = webUrl(tab.url);
    if (!url) return null;
    return { id: tab.id, window: tab.windowId, title: (tab.title || url.hostname).slice(0, 100),
      url: safeUrl(url).slice(0, 1200), current: Boolean(tab.active), focused: focused.has(tab.windowId) || lastWindow?.id === tab.windowId,
      discarded: Boolean(tab.discarded || tab.frozen), permitted: granted.has(permissionPattern(url)) };
  }).filter(Boolean).slice(0, 250);
}

async function respond(native, message) {
  let response;
  try {
    if (message.type === "list") response = { tabs: await listedTabs() };
    else if (message.type === "open" || message.type === "read") response = await readTab(message);
    else return;
  } catch { response = { status: "unavailable" }; }
  if (port === native) {
    try { native.postMessage({ type: "result", request: message.request, ...response }); }
    catch { /* The desktop connection closed while the request was running. */ }
  }
}

async function readTab(message) {
  if (!Number.isInteger(message.tab) || message.tab < 0 || typeof message.origin !== "string")
    return { status: "unavailable" };
  let tab;
  try { tab = await chrome.tabs.get(message.tab); }
  catch { return { status: "closed" }; }
  if (tab.incognito) return { status: "unavailable" };
  const url = webUrl(tab.url);
  if (!url || url.origin !== message.origin) return { status: "navigated" };
  if (message.type === "open") {
    await chrome.tabs.update(tab.id, { active: true });
    await chrome.windows.update(tab.windowId, { focused: true });
    return { status: "ok" };
  }
  if (tab.discarded || tab.frozen) return { status: "suspended" };
  if (tab.status === "loading") return { status: "loading" };
  const pattern = permissionPattern(url);
  if (!await chrome.permissions.contains({ origins: [pattern] })) {
    pendingSites.set(pattern, { pattern, label: url.host, expires: Date.now() + 60000 });
    if (pendingSites.size > 80) pendingSites.delete(pendingSites.keys().next().value);
    return { status: "permission" };
  }
  pendingSites.delete(pattern);
  const result = await chrome.scripting.executeScript({
    target: { tabId: tab.id, frameIds: [0] }, func: sample, args: [url.origin]
  });
  const observed = result[0]?.result;
  if (observed?.status !== "ok") return { status: observed?.status || "unavailable" };
  return { status: "ok", text: observed.text, url: safeUrl(url) };
}

function sample(expectedOrigin) {
  if (location.origin !== expectedOrigin) return { status: "navigated" };
  const root = document.querySelector("main,[role=main]") || document.body;
  if (!root) return { status: "loading" };
  const excluded = "script,style,noscript,template,svg,canvas,input,textarea,select,[contenteditable]:not([contenteditable='false']),[hidden],[inert],[aria-hidden='true'],[role=timer],time,nav,footer";
  const block = new Set(["DIV", "H1", "H2", "H3", "H4", "P", "LI", "TR", "ARTICLE", "SECTION", "BR", "PRE"]);
  const pieces = [];
  let size = 0;
  let visited = 0;
  const stack = [root];
  while (stack.length && visited++ < 6000 && size < 9000) {
    const node = stack.pop();
    if (node.nextSibling && node !== root) stack.push(node.nextSibling);
    if (node.nodeType === Node.TEXT_NODE) {
      const value = node.data.replace(/\s+/g, " ").trim();
      if (value) {
        const clipped = value.slice(0, 1000);
        pieces.push(clipped);
        size += clipped.length + 1;
      }
      continue;
    }
    if (node.nodeType !== Node.ELEMENT_NODE || node.matches(excluded)) continue;
    if (node !== root && (node.classList.length || node.hasAttribute("style"))) {
      const style = getComputedStyle(node);
      if (style.display === "none" || style.visibility === "hidden") continue;
    }
    if (block.has(node.tagName)) pieces.push("\n");
    if (node.firstChild) stack.push(node.firstChild);
  }
  const text = pieces.join(" ").split(/\n/).map(line => line.trim()).filter(Boolean).slice(0, 35).join("\n");
  return { status: "ok", text };
}

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (sender.id !== chrome.runtime.id || sender.tab || !sender.url?.startsWith(chrome.runtime.getURL("popup.html"))) return false;
  if (message.type !== "state" && message.type !== "connect") return false;
  void (async () => {
    if (message.type === "connect" || !connected) await ensureConnection();
    const now = Date.now();
    for (const [pattern, site] of pendingSites) if (site.expires < now) pendingSites.delete(pattern);
    reply({ connected, sites: [...pendingSites.values()] });
  })().catch(() => reply({ connected: false, sites: [] }));
  return true;
});

chrome.runtime.onInstalled.addListener(() => void schedule());
chrome.runtime.onStartup.addListener(() => void schedule());
chrome.alarms.onAlarm.addListener(alarm => { if (alarm.name === "watch-reconnect") void ensureConnection(); });

async function schedule() {
  await chrome.alarms.create("watch-reconnect", { periodInMinutes: 0.5 });
  await ensureConnection();
}

void schedule();
