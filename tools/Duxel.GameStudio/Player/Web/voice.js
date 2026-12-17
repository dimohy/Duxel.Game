function voiceDevice() {
    // These values match MicrophoneState. A playback gesture never asks for input.
    const off = 0, requesting = 1, on = 2, denied = 3, unavailable = 4, interrupted = 5;
    let context, module, stream, source, processor, generation = 0, state = off;
    const frames = [], clocks = new Map(), empty = new Uint8Array(0);
    function activate() {
        if (document.hidden || !globalThis.AudioContext) return;
        context ??= new AudioContext({ latencyHint: "interactive" });
        if (context.state !== "running") context.resume().catch(() => {});
    }
    for (const type of ["pointerdown", "touchend", "keydown"])
        window.addEventListener(type, activate, { capture: true, passive: true });

    function release(next) {
        ++generation;
        state = next;
        frames.length = 0;
        if (stream) for (const track of stream.getTracks()) {
            track.onended = null;
            track.stop();
        }
        if (processor) {
            processor.port.onmessage = null;
            processor.port.close();
            processor.disconnect();
        }
        source?.disconnect();
        stream = source = processor = undefined;
    }
    function suspend() {
        if (state === on || state === requesting) release(interrupted);
        clocks.clear();
    }
    document.addEventListener("visibilitychange", () => { if (document.hidden) suspend(); });
    window.addEventListener("pagehide", suspend);
    async function loadProcessor(audio) {
        const path = "duxel/voice-worklet.js";
        const url = globalThis.duxelPreview ? (await globalThis.duxelPreview)(path) : new URL(path, import.meta.url);
        await audio.audioWorklet.addModule(url);
    }
    async function inputs() {
        const media = navigator.mediaDevices;
        if (!media?.enumerateDevices || !media?.getUserMedia || document.hidden)
            return JSON.stringify({ error: unavailable });
        const id = generation;
        let probe;
        try {
            let items = (await media.enumerateDevices()).filter(d => d.kind === "audioinput");
            if (generation !== id || document.hidden) return JSON.stringify({ error: interrupted });
            // On the first explicit selection, some browsers hide all names
            // until permission is granted. The probe never enters the graph.
            if (!stream && !items.some(d => d.deviceId && d.label)) {
                probe = await media.getUserMedia({ audio: true, video: false });
                if (generation !== id || document.hidden) return JSON.stringify({ error: interrupted });
                items = (await media.enumerateDevices()).filter(d => d.kind === "audioinput");
            }
            if (generation !== id || document.hidden) return JSON.stringify({ error: interrupted });
            if (!items.length) return JSON.stringify({ error: unavailable });
            const devices = items.filter(d => d.deviceId && d.deviceId !== "default")
                .map(d => ({ id: d.deviceId, label: d.label }));
            return JSON.stringify({ devices });
        } catch (error) {
            return JSON.stringify({ error: error.name === "NotAllowedError" ||
                error.name === "SecurityError" ? denied : unavailable });
        } finally {
            probe?.getTracks().forEach(t => t.stop());
        }
    }

    async function enable(enabled, deviceId = "") {
        if (!enabled) { release(off); return; }
        if (state === requesting || state === on) return;
        if (!navigator.mediaDevices?.getUserMedia || document.hidden) { release(unavailable); return; }
        const id = ++generation;
        state = requesting;
        try {
            activate();
            if (!context?.audioWorklet) { release(unavailable); return; }
            const input = await navigator.mediaDevices.getUserMedia({ audio: {
                ...(deviceId ? { deviceId: { exact: deviceId } } : {}),
                channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true
            }, video: false });
            // Permission can resolve after a second tap, leaving the game or hiding the page.
            if (generation !== id || document.hidden) {
                input.getTracks().forEach(track => track.stop());
                if (generation === id) release(interrupted);
                return;
            }
            stream = input;
            const track = input.getAudioTracks()[0];
            track.onended = () => { if (generation === id) release(interrupted); };
            module ??= loadProcessor(context);
            await module;
            if (generation !== id) return;
            if (track.readyState !== "live" || document.hidden) { release(interrupted); return; }
            source = context.createMediaStreamSource(stream);
            processor = new AudioWorkletNode(context, "duxel-microphone", {
                channelCountMode: "explicit", channelCount: 1, numberOfInputs: 1, numberOfOutputs: 1
            });
            processor.onprocessorerror = () => { if (generation === id) release(unavailable); };
            processor.port.onmessage = ({ data }) => {
                if (generation !== id || state !== on || context.currentTime - data.at > .2) return;
                if (frames.length === 4) frames.shift();
                frames.push(data);
            };
            // The worklet returns silence to the output graph, never the local microphone.
            source.connect(processor);
            processor.connect(context.destination);
            state = on;
        } catch (error) {
            if (generation !== id) return;
            module = undefined;
            release(error.name === "NotAllowedError" || error.name === "SecurityError" ? denied : unavailable);
        }
    }
    function output(speaker, pcm) {
        if (!context || document.hidden || context.state !== "running" || pcm.length !== 1280) return;
        const now = context.currentTime;
        const next = clocks.get(speaker) ?? 0;
        if (next - now > .16) return;
        const buffer = context.createBuffer(1, 640, 16000);
        const data = buffer.getChannelData(0);
        const raw = new DataView(pcm.buffer, pcm.byteOffset, pcm.byteLength);
        for (let i = 0; i < data.length; i++) data[i] = raw.getInt16(2 * i, true) / 32768;
        const node = context.createBufferSource();
        node.buffer = buffer;
        node.connect(context.destination);
        const start = next < now ? now + .055 : next;
        const end = start + buffer.duration;
        clocks.set(speaker, end);
        node.onended = () => {
            node.disconnect();
            if (clocks.get(speaker) === end) clocks.delete(speaker);
        };
        node.start(start);
    }
    function capture() {
        while (frames.length) {
            const item = frames.shift();
            if (context.currentTime - item.at <= .2) return item.bytes;
        }
        return empty;
    }
    function close() {
        release(off);
        clocks.clear();
        context?.close().catch(() => {});
        context = module = undefined;
    }
    return { status: () => state, inputs, enable, capture, output, close };
}
