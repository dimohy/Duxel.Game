import { start } from "./duxel/duxel.js";

// Standard Gamepad API layout. Use one interop call for buttons and two signed axes.
function pad() {
    const gamepad = navigator.getGamepads?.()[0];
    if (!gamepad?.connected || gamepad.mapping !== "standard") return -1;
    const pressed = i => !!gamepad.buttons[i]?.pressed;
    const axis = i => Math.round((gamepad.axes[i] || 0) * 127) & 255;
    return Number(pressed(0)) | pressed(1) << 1 | pressed(9) << 2 | pressed(8) << 3 |
        pressed(14) << 4 | pressed(15) << 5 | pressed(12) << 6 | pressed(13) << 7 |
        pressed(4) << 10 | pressed(5) << 11 | axis(0) << 16 | axis(1) << 24;
}

async function saves(project, korean) {
    const files = new Map();
    const database = "Duxel.Game/" + project;
    const pending = database + "/pending/";
    const alert = document.querySelector("#storage");
    let db, storage, outstanding = 0, failed = false;
    const warn = e => {
        failed = true;
        alert.hidden = false;
        alert.textContent = korean
            ? "브라우저에 저장할 수 없습니다. 이 탭을 닫으면 진행 상황이 사라질 수 있습니다."
            : "Browser storage is unavailable. Progress may be lost when this tab closes.";
        console.warn(alert.textContent, e);
    };
    try {
        db = await new Promise((resolve, reject) => {
            const request = indexedDB.open(database, 1);
            request.onupgradeneeded = () => request.result.createObjectStore("files");
            request.onsuccess = () => resolve(request.result);
            request.onerror = () => reject(request.error);
        });
        await new Promise((resolve, reject) => {
            const tx = db.transaction("files");
            tx.oncomplete = resolve;
            tx.onabort = () => reject(tx.error);
            const request = tx.objectStore("files").openCursor();
            request.onsuccess = () => {
                const cursor = request.result;
                if (!cursor) return;
                files.set(cursor.key, cursor.value);
                cursor.continue();
            };
        });
    } catch (e) {
        db?.close();
        db = null;
        files.clear();
        warn(e);
    }
    // Closing the tab can abort IndexedDB before the write reaches disk. Keep only
    // small changes in synchronous storage until their transactions commit.
    const maxPending = 256 * 1024;
    if (db && Uint8Array.prototype.toBase64 && Uint8Array.fromBase64) {
        try {
            storage = window.localStorage;
            for (const name of Object.keys(storage)) {
                if (!name.startsWith(pending)) continue;
                const key = name.slice(pending.length);
                const marker = storage.getItem(name);
                if (marker === null) continue;
                let data;
                try { data = marker === "-" ? null : Uint8Array.fromBase64(marker); }
                catch (e) {
                    if (!(e instanceof SyntaxError)) throw e;
                    console.warn("Invalid pending save. Keeping the committed copy.", e);
                    continue;
                }
                if (data) files.set(key, data);
                else files.delete(key);
                update(key, data);
            }
        } catch (e) {
            storage = null;
            console.warn("Cannot recover pending saves. Using IndexedDB.", e);
        }
    }

    function stage(name, data) {
        if (!storage) return null;
        if (data && data.byteLength > maxPending) {
            storage.removeItem(name);
            return null;
        }
        const marker = data ? data.toBase64() : "-";
        try {
            storage.setItem(name, marker);
            return marker;
        } catch (e) {
            if (e.name === "QuotaExceededError") storage.removeItem(name);
            else {
                storage = null;
                console.warn("Cannot stage this save. Using IndexedDB.", e);
            }
            return null;
        }
    }

    function update(key, data) {
        if (!db) return;
        try {
            const name = pending + key;
            const marker = stage(name, data);
            if (marker === null) outstanding++;
            if (marker === null && !failed) {
                alert.textContent = korean ? "저장 중입니다. 탭을 닫지 마세요." : "Saving… Keep this tab open.";
                alert.hidden = false;
            }
            const tx = db.transaction("files", "readwrite");
            tx.onabort = () => warn(tx.error);
            tx.oncomplete = () => {
                if (marker === null) {
                    if (--outstanding === 0 && !failed) alert.hidden = true;
                } else if (storage?.getItem(name) === marker) {
                    // A newer write to the same file may still be pending.
                    storage.removeItem(name);
                }
            };
            const store = tx.objectStore("files");
            if (data) store.put(data, key);
            else store.delete(key);
            tx.commit?.();
        } catch (e) { warn(e); }
    }

    return {
        names: () => Array.from(files.keys()).join("\0"),
        read(key) {
            const bytes = files.get(key);
            files.delete(key);
            return bytes;
        },
        write: (key, bytes) => update(key, bytes),
        remove: key => update(key, null)
    };
}

export async function play(project, canvas, status, korean) {
    const displayChanged = () => entry.DisplayChanged(document.fullscreenElement === document.documentElement);
    globalThis.duxelPlayer = {
        ...await saves(project, korean), pad,
        touchDevice: () => matchMedia("(pointer: coarse)").matches,
        async fullscreen(enabled) {
            try {
                if (enabled) await document.documentElement.requestFullscreen();
                else if (document.fullscreenElement) await document.exitFullscreen();
            } catch (e) {
                console.warn("Browser fullscreen unavailable", e.message);
            } finally {
                displayChanged();
            }
        },
        finished() {
            const button = document.createElement("button");
            button.textContent = korean ? "다시 시작" : "Play again";
            button.onclick = () => location.reload();
            status.replaceChildren(button);
            status.hidden = false;
        }
    };
    let entry;
    const host = await start(canvas, status, {
        contact: (...args) => entry?.Contact(...args),
        cancel: () => entry?.CancelContacts()
    });
    entry = host.exports.Game;
    document.addEventListener("fullscreenchange", displayChanged);
    document.addEventListener("visibilitychange", () => { if (document.hidden) entry.Flush(); });
    if (new URLSearchParams(location.search).has("inspect"))
        window.duxel.observe = () => JSON.parse(entry.Observe());
}
