// Usage: node tests/Test-StudioBrowser.cjs path/to/Duxel.GameStudio.dll new-output-directory
const assert = require("node:assert/strict");
const { once } = require("node:events");
const { pathToFileURL } = require("node:url");
const fs = require("node:fs");
const http = require("node:http");
const path = require("node:path");
const { spawn, execFileSync } = require("node:child_process");
const { createInterface } = require("node:readline");
const { chromium, firefox, webkit } = require("playwright-core");

const studio = path.resolve(process.argv[2]);
const root = path.resolve(process.argv[3]);
const workspace = path.join(root, "Studio workspace");
const invoke = (...args) => execFileSync("dotnet", [studio, ...args],
    { encoding: "utf8", windowsHide: true, timeout: 960000 }).trim();
const options = { timeout: 30000 };
const backend = process.env.DUXEL_RENDERER;
assert(!backend || ["webgpu", "webgl2"].includes(backend), "Unknown renderer");
// Exercise automatic WebGPU selection. Only the compatibility pass overrides it.
const query = "?inspect=1" + (backend === "webgl2" ? "&renderer=webgl2" : "");

async function verifyRenderer(page) {
    const name = await page.evaluate(() => duxel.stats.renderer.backend);
    assert(["webgpu", "webgl2"].includes(name), "Unknown runtime renderer");
    if (backend) assert.equal(name, backend);
    assert.equal(await page.locator("#duxel").getAttribute("data-renderer"), name);
    if (name === "webgl2")
        assert.equal(await page.evaluate(() => document.querySelector("#duxel").getContext("webgl2").getError()), 0);
    console.log("PASS renderer", name);
}

async function standalone({ browser, output }, project, build) {
    const file = path.join(output, project + " 한글.html");
    assert.equal(build.previewHtml, path.join(build.directoryPath, "preview.html"));
    fs.copyFileSync(build.previewHtml, file);
    const page = await browser.newPage({ viewport: { width: 1280, height: 720 }, locale: "ko-KR", offline: true });
    const errors = [];
    page.on("pageerror", e => errors.push(e.stack || e.message));
    page.on("console", e => { if (e.type() === "error") errors.push(e.text()); });
    page.on("request", req => {
        if (!req.isNavigationRequest() && !/^(blob|data):/.test(req.url())) errors.push(req.url());
    });
    try {
        await page.goto(pathToFileURL(file).href + query, { waitUntil: "domcontentloaded" });
        await page.waitForFunction(() => window.duxel?.stats?.frames >= 3 ||
            !document.querySelector("#status")?.children.length, null, options);
        assert.equal(await page.locator("#status").isVisible(), false, await page.locator("#status").textContent());
        assert.equal(await page.evaluate(() => duxel.observe().revision), build.revision);
        await verifyRenderer(page);
        if (project === "NewGame") {
            await page.waitForFunction(() => duxel.observe().state.ticks > 10, null, options);
        } else {
            await page.mouse.click(640, 420);
            await page.waitForFunction(() => {
                const { turns, supplies, edits } = duxel.observe().state;
                return (turns ?? supplies ?? edits) === 1;
            }, null, options);
        }
        assert.equal(errors.length, 0, errors.slice(0, 4).join("\n"));
        console.log("PASS offline", project, fs.statSync(file).size, "bytes");
    } catch (error) {
        await page.screenshot({ path: path.join(output, project + "-offline-failed.png") });
        console.error(errors.slice(0, 4));
        throw error;
    } finally { await page.close(); }
}

async function preview(suite, project, starter, play) {
    const { browser, output, reuse } = suite;
    const folder = path.join(workspace, project);
    if (!reuse) invoke("--new", folder, "--starter", starter);
    const build = JSON.parse(invoke("--project", folder, "--publish-web"));
    assert.equal(build.target, "web");
    assert.equal(build.rid, "browser-wasm");
    assert.equal(build.cached, reuse);
    const root = build.directoryPath;
    assert.equal(build.indexHtml, path.join(root, "index.html"));
    const files = fs.readdirSync(root, { recursive: true });
    for (const file of ["index.html", "game.js", "duxel/duxel.js", "_framework/dotnet.js",
        "ThirdParty/Duxel.LICENSE.txt", "ThirdParty/Duxel.NOTICE.txt",
        "ThirdParty/DotNet-LICENSE.txt", "ThirdParty/DotNet-NOTICES.txt", "Duxel.Game.NOTICE.txt"])
        assert(fs.existsSync(path.join(root, file)), "Missing " + file);
    assert(files.some(f => f.endsWith(".wasm")));
    assert(!files.some(f => /\.(cs|csproj|yaml|pfx|exe|dll|pdb)(\.gz|\.br)?$/i.test(f)), "Desktop or source files in public output");

    await standalone(suite, project, build);
    // Subscribe to stdout synchronously after spawn. A cached preview can start before a browser opens a tab.
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, locale: "ko-KR" });
    let page = await context.newPage();
    const child = spawn("dotnet", [studio, "--project", folder, "--play-web"], { windowsHide: true });
    const closed = once(child, "close");
    child.stderr.on("data", data => process.stderr.write(data));
    const reader = createInterface({ input: child.stdout });
    const errors = [];
    let resources = 0;
    function watch(tab) {
        tab.on("pageerror", e => errors.push(String(e.stack || e)));
        tab.on("console", e => {
            if (e.type() === "error" || e.text().includes("WebGL: INVALID_")) errors.push(e.text());
        });
        tab.on("response", response => {
            if (!response.ok()) errors.push(response.status() + " " + response.url());
            if (response.url().endsWith(".wasm")) {
                resources++;
                if (response.headers()["content-type"] !== "application/wasm") errors.push("Bad wasm type " + response.url());
            }
        });
    }
    watch(page);
    const snap = name => page.screenshot({ path: path.join(output, project + "-" + name + ".png") });
    async function ready() {
        await page.waitForFunction(() => window.duxel?.stats?.frames >= 3 ||
            !document.querySelector("#status")?.children.length, null, options);
        assert.equal(await page.locator("#status").isVisible(), false, await page.locator("#status").textContent());
        assert.equal(await page.evaluate(() => duxel.observe().revision), build.revision);
        assert.equal(await page.locator("#storage").isVisible(), false);
    }
    try {
        const line = await Promise.race([
            once(reader, "line", { signal: AbortSignal.timeout(30000) }).then(([line]) => line),
            closed.then(([code]) => { throw Error("Preview stopped, exit " + code); })
        ]);
        const preview = JSON.parse(line);
        assert(preview.build.cached && preview.build.sha256 === build.sha256);
        assert.equal(new URL(preview.url).hostname, "127.0.0.1");
        // Closing a tab before a large response ends must leave both the preview and shutdown usable.
        const pending = http.get(preview.url + "preview.html", { agent: false });
        const [partial] = await once(pending, "response");
        assert.equal(partial.statusCode, 200);
        partial.destroy();
        const head = await page.request.head(preview.url + "preview.html");
        assert.equal(head.status(), 200);
        assert.equal(Number(head.headers()["content-length"]), fs.statSync(build.previewHtml).size);
        for (const privateFile of ["Game.csproj", "Scripts/Game.cs", "scene.yaml", ".built"])
            assert.equal((await page.request.get(preview.url + privateFile)).status(), 404);
        await page.goto(preview.url + query, { waitUntil: "domcontentloaded" });
        await ready();
        assert(resources > 0, "No WebAssembly loaded");
        const observe = () => page.evaluate(() => duxel.observe().state);
        const wait = (key, value) => page.waitForFunction(([key, value]) =>
            duxel.observe().state[key] === value, [key, value], options);
        const press = async (key, name, value) => {
            await page.keyboard.press(key);
            await wait(name, value);
        };
        await snap("start");
        async function reopen() {
            const url = page.url();
            await page.close();
            page = await context.newPage();
            watch(page);
            await page.goto(url, { waitUntil: "domcontentloaded" });
            await ready();
            return page;
        }
        await play({ page, observe, wait, press, ready, snap, reopen });
        assert.equal(await page.evaluate(() => duxel.stats.renderer.missing), 0);
        await verifyRenderer(page);
        assert.equal(errors.length, 0, errors.slice(0, 5).join("\n"));
        console.log("PASS", project, build.revision, resources, "wasm responses", JSON.stringify(await observe()));
    } catch (error) {
        await snap("failed");
        if (errors.length) console.error(errors.slice(0, 5).join("\n"));
        throw error;
    } finally {
        await context.close();
        reader.close();
        child.stdin.end("\n");
        const timer = setTimeout(() => child.kill(), 8000);
        const [exit] = await closed;
        clearTimeout(timer);
        assert.equal(exit, 0, "Preview should stop cleanly");
    }
}

async function run() {
    const channels = (process.env.DUXEL_BROWSER || "chrome").split(",");
    assert(channels.every(name => ["chrome", "msedge", "firefox", "webkit"].includes(name)), "Unknown browser");
    assert(!fs.existsSync(workspace), "Choose a fresh output directory");
    // Export only once and require each subsequent engine to use the cached project output.
    for (const [index, name] of channels.entries())
        await exercise(name, channels.length === 1 ? root : path.join(root, name), index > 0);
}

async function exercise(channel, output, reuse) {
    fs.mkdirSync(output, { recursive: true });
    const engine = channel === "firefox" ? firefox : channel === "webkit" ? webkit : chromium;
    const browser = await engine.launch(engine === chromium ? {
        channel,
        args: process.env.DUXEL_WEBGL === "software" ? ["--enable-unsafe-swiftshader", "--use-angle=swiftshader"] : []
    } : {});
    const suite = { browser, output, reuse };
    console.log(channel, browser.version());
    try {
        await preview(suite, "SignalGarden", "relay", async ({ page, observe, wait, press, snap }) => {
            await wait("selected", 6);
            await press("ArrowUp", "selected", 1);
            for (let turn = 1; turn <= 3; turn++) await press("Space", "turns", turn);
            await press("ArrowRight", "selected", 2);
            await press("ArrowRight", "selected", 3);
            await press("ArrowDown", "selected", 8);
            await press("Space", "turns", 4);
            await press("ArrowRight", "selected", 9);
            await press("Space", "turns", 5);
            const solved = await observe();
            assert.equal(solved.won, 1);
            assert.equal(solved.powered, 7);
            await snap("solved");
            await press("r", "turns", 0);
            await page.mouse.click(640, 360);
            await wait("turns", 1);
            await page.setViewportSize({ width: 900, height: 600 });
            await page.waitForFunction(() => duxel.stats.size[0] === 900, null, options);
            await snap("resized");
        });
        await preview(suite, "Tidekeep", "voxel", async ({ page, observe, wait, press, snap, ready, reopen }) => {
            await wait("blocks", 12426);
            assert.equal((await observe()).chunks, 36);
            const graphics = await page.evaluate(() => duxel.stats.renderer);
            for (const name of ["meshes", "shadowDraws", "postPasses"])
                assert(graphics[name] > 0, "No " + name);
            await page.mouse.move(640, 420);
            await page.waitForFunction(() => duxel.observe().state.hit > 0, null, options);
            await page.mouse.click(640, 420);
            await wait("blocks", 12425);
            await press("F5", "saves", 1);
            // A save action must queue the IndexedDB write before the game reports that frame.
            // A read transaction on the same store waits for that write to commit.
            const saved = await page.evaluate(() => new Promise((resolve, reject) => {
                const open = indexedDB.open("Duxel.Game/Tidekeep");
                open.onerror = () => reject(open.error);
                open.onsuccess = () => {
                    const db = open.result;
                    const read = db.transaction("files").objectStore("files").get("Harbor.dxv");
                    read.onerror = () => reject(read.error);
                    read.onsuccess = () => resolve(read.result?.byteLength ?? 0);
                    db.close();
                };
            }));
            assert(saved > 0, "No committed world after the save action");
            await press("z", "blocks", 12426);
            await press("y", "blocks", 12425);
            await page.reload({ waitUntil: "domcontentloaded" });
            await ready();
            await wait("blocks", 12426);
            await press("F9", "loads", 1);
            await wait("blocks", 12425);
            await page.mouse.move(640, 420);
            await page.mouse.click(640, 420, { button: "right" });
            await wait("blocks", 12426);
            await press("x", "walking", 1);
            await wait("grounded", 1);
            await page.keyboard.down("w");
            try {
                await page.waitForFunction(() => duxel.observe().state.playerZ < 9, null, options);
            } finally { await page.keyboard.up("w"); }
            await press("Space", "grounded", 0);
            await wait("grounded", 1);
            await snap("walk");
            // Replace the previous save and close without waiting for an IndexedDB transaction.
            await press("F5", "saves", 1);
            page = await reopen();
            await press("F9", "loads", 1);
            await wait("blocks", 12426);
            await page.waitForFunction(() =>
                localStorage.getItem("Duxel.Game/Tidekeep/pending/Harbor.dxv") === null, null, options);
        });
        await preview(suite, "NewGame", "blank", async ({ page }) => {
            await page.waitForFunction(() => duxel.observe().state.ticks >= 60, null, options);
            assert.equal(await page.evaluate(() => duxel.observe().tick === duxel.observe().state.ticks), true);
        });
        await preview(suite, "Emberwatch", "survival", async ({ page, wait, press, snap }) => {
            for (let i = 0; i < 6; i++) {
                await page.mouse.click(550 + i * 40, 420);
                await wait("supplies", i + 1);
            }
            for (let i = 0; i < 3; i++) {
                await page.mouse.click(620 + i * 25, 440, { button: "right" });
                await wait("wall", i + 1);
            }
            await wait("supplies", 3);
            await press("F5", "saves", 1);
            await page.mouse.click(710, 420);
            await wait("supplies", 4);
            await press("F9", "loads", 1);
            await wait("supplies", 3);
            await wait("wall", 3);
            await snap("repaired");
        });
    } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
