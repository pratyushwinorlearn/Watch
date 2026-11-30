// Run with a project-local Playwright installation and an isolated WATCH data directory.
const fs = require("node:fs/promises");
const http = require("node:http");
const path = require("node:path");
const { spawn } = require("node:child_process");
const { once } = require("node:events");

const [executable, scratch, playwright] = process.argv.slice(2).map(value => path.resolve(value));
const { chromium } = require(playwright);
let context;
let app;
let stopping = false;

async function command(...args) {
  const child = spawn(executable, args, { windowsHide: true, stdio: "ignore" });
  const [exit] = await once(child, "exit");
  if (exit !== 0) throw new Error("WATCH fixture command failed with exit " + exit);
}

async function listen() {
  await fs.mkdir(scratch, { recursive: true });
  const extension = path.join(scratch, "extension");
  await fs.cp(path.join(__dirname, "..", "browser-extension"), extension, { recursive: true });
  const manifestPath = path.join(extension, "manifest.json");
  const manifest = JSON.parse(await fs.readFile(manifestPath, "utf8"));
  // The test grants only its own loopback fixture, leaving real browser profiles untouched.
  manifest.host_permissions = ["http://127.0.0.1/*"];
  await fs.writeFile(manifestPath, JSON.stringify(manifest, null, 2));
  const worker = path.join(extension, "worker.js");
  await fs.writeFile(worker, (await fs.readFile(worker, "utf8")).replace(
    '"com.watch.desktop"', '"com.watch.desktop.test"'));
  const data = path.join(scratch, "watch-profile");
  await command("--data-dir", data, "--register-test-browser");
  app = spawn(executable, ["--data-dir", data, "--register-shortcuts"], { stdio: "ignore" });
  await fs.writeFile(path.join(scratch, "values.json"), JSON.stringify({
    alpha: "Alpha awaiting an update", beta: "Beta awaiting an update", control: "Unwatched control page"
  }));
  const listener = http.createServer(async (request, response) => {
    const url = new URL(request.url, "http://127.0.0.1");
    if (request.method === "POST" && url.pathname === "/ntfy") {
      if (request.headers.authorization !== "Bearer WATCH-local-test-token") {
        response.writeHead(401).end();
        return;
      }
      const chunks = [];
      for await (const chunk of request) chunks.push(chunk);
      const payload = JSON.parse(Buffer.concat(chunks).toString("utf8"));
      await fs.appendFile(path.join(scratch, "phone.jsonl"), JSON.stringify(payload) + "\n");
      response.writeHead(200, { "content-type": "application/json" }).end("{}");
      return;
    }
    if (url.pathname === "/value") {
      const current = JSON.parse(await fs.readFile(path.join(scratch, "values.json"), "utf8"));
      response.writeHead(200, { "cache-control": "no-store", "content-type": "text/plain" });
      response.end(current[url.searchParams.get("tab")] ?? "");
      return;
    }
    if (["/alpha", "/beta", "/control"].includes(url.pathname)) {
      const id = url.pathname.slice(1);
      const title = { alpha: "WATCH QA Alpha", beta: "WATCH QA Beta", control: "WATCH QA Unwatched" }[id];
      response.writeHead(200, { "content-type": "text/html; charset=utf-8" });
      response.end(`<!doctype html><title>${title}</title><main><h1>${title}</h1><p id="result"></p>
      <div aria-hidden="true">HIDDEN-TEST</div><input value="INPUT-TEST" type="password"></main>
      <script>async function refresh(){const response=await fetch('/value?tab=${id}',{cache:'no-store'});
      document.getElementById('result').textContent=await response.text();} refresh();setInterval(refresh,850);</script>`);
      return;
    }
    response.writeHead(404).end();
  });
  listener.listen(0, "127.0.0.1");
  await once(listener, "listening");
  const address = "http://127.0.0.1:" + listener.address().port;
  context = await chromium.launchPersistentContext(path.join(scratch, "browser-profile"), {
    channel: "chromium",
    headless: false,
    args: ["--disable-extensions-except=" + extension, "--load-extension=" + extension],
    env: { ...process.env, WATCH_BROWSER_TEST: "1" }
  });
  const pages = [];
  for (const slug of ["alpha", "beta", "control"]) {
    const page = await context.newPage();
    await page.goto(address + "/" + slug);
    await page.locator("#result").filter({ hasText: /update|control/ }).waitFor();
    pages.push(page);
  }
  await pages[2].bringToFront();
  const extensionWorker = context.serviceWorkers()[0] ?? await context.waitForEvent("serviceworker", { timeout: 10000 });
  const deadline = Date.now() + 36000;
  while (Date.now() < deadline && !await extensionWorker.evaluate(() => connected))
    await new Promise(resolve => setTimeout(resolve, 300));
  if (!await extensionWorker.evaluate(() => connected))
    throw new Error("Chrome for Testing could not connect to the native WATCH host.");
  const ready = { address, watchPid: app.pid, data, show: pages.length };
  await fs.writeFile(path.join(scratch, "ready.json"), JSON.stringify(ready));
  console.log(JSON.stringify(ready));
  // Allow a desktop restart while the browser and its session remain available.
  while (!stopping)
    await new Promise(resolve => setTimeout(resolve, 750)).then(async () => {
      try { await fs.access(path.join(scratch, "finish")); stopping = true; } catch {}
    });
  await context.close();
  listener.close();
  await command("--data-dir", data, "--unregister-test-browser");
}

process.on("SIGINT", () => { stopping = true; });
listen().catch(async error => {
  console.error(error.message);
  try { await context?.close(); } catch {}
  process.exit(1);
});
