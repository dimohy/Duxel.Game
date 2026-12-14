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
    let db;
    const warn = e => {
        const alert = document.querySelector("#storage");
        alert.hidden = false;
        alert.textContent = korean
            ? "브라우저에 저장할 수 없습니다. 이 탭을 닫으면 진행 상황이 사라질 수 있습니다."
            : "Browser storage is unavailable. Progress may be lost when this tab closes.";
        console.warn(alert.textContent, e);
    };
    try {
        db = await new Promise((resolve, reject) => {
            const request = indexedDB.open("Duxel.Game/" + project, 1);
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
    function update(key, data) {
        if (!db) return;
        try {
            const tx = db.transaction("files", "readwrite");
            tx.onabort = () => warn(tx.error);
            const store = tx.objectStore("files");
            if (data) store.put(data, key);
            else store.delete(key);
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
    globalThis.duxelPlayer = {
        ...await saves(project, korean), pad,
        finished() {
            const button = document.createElement("button");
            button.textContent = korean ? "다시 시작" : "Play again";
            button.onclick = () => location.reload();
            status.replaceChildren(button);
            status.hidden = false;
        }
    };
    const host = await start(canvas, status);
    const entry = host.exports.StudioPlayer.Entry;
    document.addEventListener("visibilitychange", () => { if (document.hidden) entry.Flush(); });
    if (new URLSearchParams(location.search).has("inspect"))
        window.duxel.observe = () => JSON.parse(entry.Observe());
}
