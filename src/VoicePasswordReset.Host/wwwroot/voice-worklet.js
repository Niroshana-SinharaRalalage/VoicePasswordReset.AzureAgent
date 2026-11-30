class VoiceCapture extends AudioWorkletProcessor {
    constructor() {
        super();
        this.samples = new Int16Array(480);
        this.offset = 0;
        this.energy = 0;
    }

    process(inputs) {
        const input = inputs[0] && inputs[0][0];
        if (!input) return true;

        for (const value of input) {
            const sample = Math.max(-1, Math.min(1, value));
            this.energy += sample * sample;
            this.samples[this.offset++] = sample < 0 ? sample * 32768 : sample * 32767;
            if (this.offset === this.samples.length) {
                this.port.postMessage({
                    samples: this.samples.buffer,
                    silent: Math.sqrt(this.energy / this.samples.length) < 0.008
                }, [this.samples.buffer]);
                this.samples = new Int16Array(480);
                this.offset = 0;
                this.energy = 0;
            }
        }
        return true;
    }
}

registerProcessor("voice-capture", VoiceCapture);
