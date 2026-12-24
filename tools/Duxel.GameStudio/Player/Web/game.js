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

// A browser can open the sound device inside the AudioContext constructor and block the page for a fifth of
// a second and more. Where the page may choose an output, start without one and connect it in the background.
function openAudio() {
    const options = { latencyHint: "interactive" };
    if ("setSinkId" in AudioContext.prototype && document.featurePolicy?.allowsFeature("speaker-selection"))
        options.sinkId = { type: "none" };
    const context = new AudioContext(options);
    connectAudio(context);
    return context;
}
// Repeat this on input. The first attempt fails while no device is plugged in.
function connectAudio(context) {
    if (context.sinkId?.type === "none") context.setSinkId("").catch(() => {});
}

// Prepared PCM buffers stay in Web Audio. Only gain, pan and playback commands cross per frame.
function effectDevices() {
    const devices = new Map();
    let serial = 0, next = 0, context, events;
    function activate() {
        if (!context || document.hidden) return;
        connectAudio(context);
        if (context.state !== "running")
            context.resume().catch(e => console.warn("Game audio resume:", e));
    }
    function open(capacity) {
        if (!globalThis.AudioContext) return 0;
        if (!context) {
            try { context = openAudio(); }
            catch (e) { console.warn("Game audio output:", e); return 0; }
            events = new AbortController();
            for (const type of ["pointerdown", "keydown", "touchend"])
                window.addEventListener(type, activate, { capture: true, passive: true, signal: events.signal });
            document.addEventListener("visibilitychange", () => {
                if (document.hidden) context.suspend().catch(e => console.warn("Game audio suspend:", e));
                else activate();
            }, { signal: events.signal });
            if (navigator.userActivation?.hasBeenActive) activate();
        }
        devices.set(++serial, { capacity, buffers: new Map(), voices: new Map() });
        return serial;
    }
    function buffer(device, key, rate, channels, bytes) {
        const pcm = new Float32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength / 4);
        const clip = context.createBuffer(channels, pcm.length / channels, rate);
        for (let channel = 0; channel < channels; ++channel) {
            const samples = clip.getChannelData(channel);
            for (let i = 0; i < samples.length; ++i) samples[i] = pcm[i * channels + channel];
        }
        devices.get(device).buffers.set(key, clip);
    }
    async function decode(device, key, bytes) {
        const owner = devices.get(device);
        if (!owner) return;
        // The decoder takes ownership of its input. Keep WebAssembly memory attached.
        const clip = await context.decodeAudioData(new Uint8Array(bytes).buffer);
        if (devices.has(device)) owner.buffers.set(key, clip);
    }
    function remove(device, key) {
        devices.get(device)?.buffers.delete(key);
    }
    function start(device, key, gain, pan, pitch, loop) {
        const { buffers, voices, capacity } = devices.get(device);
        const clip = buffers.get(key);
        if (!clip || voices.size >= capacity || (!loop && (context.state !== "running" || document.hidden))) return 0;
        const source = context.createBufferSource(), left = context.createGain(), right = context.createGain();
        source.buffer = clip;
        source.playbackRate.value = pitch;
        source.loop = loop;
        left.gain.value = gain * (1 - Math.max(0, pan));
        right.gain.value = gain * (1 + Math.min(0, pan));
        const merge = context.createChannelMerger(2);
        if (clip.numberOfChannels === 1) {
            source.connect(left);
            source.connect(right);
        } else {
            const split = context.createChannelSplitter(2);
            source.connect(split);
            split.connect(left, 0);
            split.connect(right, 1);
        }
        left.connect(merge, 0, 0);
        right.connect(merge, 0, 1);
        merge.connect(context.destination);
        const handle = ++next;
        voices.set(handle, { source, left, right, merge });
        source.onended = () => { merge.disconnect(); voices.delete(handle); };
        source.start();
        return handle;
    }
    function mix(device, handle, gain, pan) {
        const voice = devices.get(device).voices.get(handle);
        if (!voice) return false;
        const now = context.currentTime;
        voice.left.gain.setTargetAtTime(gain * (1 - Math.max(0, pan)), now, .006);
        voice.right.gain.setTargetAtTime(gain * (1 + Math.min(0, pan)), now, .006);
        return true;
    }
    function halt(device, handle) {
        const voices = devices.get(device).voices;
        const voice = voices.get(handle);
        if (!voice) return false;
        voice.source.stop();
        voice.merge.disconnect();
        return voices.delete(handle);
    }
    function close(device) {
        for (const key of devices.get(device).voices.keys()) halt(device, key);
        devices.delete(device);
        if (!devices.size) {
            events.abort();
            context.close().catch(e => console.warn("Game audio close:", e));
            context = undefined;
        }
    }
    return { open, buffer, decode, remove, start, mix, halt, close };
}

/*__VOICE__*/
export async function play(project, canvas, status, korean) {
    const displayChanged = () => entry.DisplayChanged(document.fullscreenElement === document.documentElement);
    globalThis.duxelPlayer = {
        ...await saves(project, korean), pad, effects: effectDevices(),
        /*__VOICE_DEVICE__*/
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
    /*__VERIFY__*/
}
