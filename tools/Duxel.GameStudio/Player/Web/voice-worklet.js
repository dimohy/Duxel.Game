// Downmix and integrate over exactly one output sample, including fractional
// boundaries at 44.1 kHz. Transfer a complete 40 ms frame without copying it.
class DuxelMicrophone extends AudioWorkletProcessor {
    constructor() {
        super();
        this.frame = new Int16Array(640);
        this.index = this.sum = this.filled = 0;
    }
    process(inputs) {
        const mono = inputs[0]?.[0];
        if (!mono) return true;
        for (const sample of mono) {
            let remaining = 16000;
            while (remaining > 0) {
                const amount = Math.min(sampleRate - this.filled, remaining);
                this.sum += amount * sample;
                remaining -= amount;
                this.filled += amount;
                if (this.filled < sampleRate) continue;
                this.frame[this.index++] = Math.round(Math.max(-1, Math.min(1, this.sum / sampleRate)) * 32767);
                this.sum = this.filled = 0;
                if (this.index === this.frame.length) {
                    this.port.postMessage({ bytes: new Uint8Array(this.frame.buffer), at: currentTime }, [this.frame.buffer]);
                    this.frame = new Int16Array(640);
                    this.index = 0;
                }
            }
        }
        return true;
    }
}
registerProcessor("duxel-microphone", DuxelMicrophone);
