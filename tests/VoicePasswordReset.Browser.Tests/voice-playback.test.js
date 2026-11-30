const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

async function createSession() {
    const handlers = {};
    const elements = {};
    for (const id of ["voice-form", "access-code", "start", "stop", "voice-status"]) {
        elements[id] = {
            value: "test-access-code",
            addEventListener(type, handler) { handlers[`${id}:${type}`] = handler; }
        };
    }

    class FakeAudioContext {
        constructor() {
            this.sampleRate = 24000;
            this.currentTime = 0;
            this.state = "running";
            this.destination = {};
            this.audioWorklet = { addModule: async () => {} };
            this.starts = [];
        }
        async resume() {}
        async close() { this.state = "closed"; }
        createMediaStreamSource() { return { connect: node => node, disconnect() {} }; }
        createGain() { return { gain: {} }; }
        createBuffer(_, length) {
            return { duration: length / 24000, getChannelData: () => new Float32Array(length) };
        }
        createBufferSource() {
            return { connect() {}, start: time => this.starts.push(time), stop() {} };
        }
    }
    class FakeWebSocket {
        static OPEN = 1;
        static CLOSING = 2;
        constructor() { this.readyState = 1; FakeWebSocket.instance = this; }
        send() {}
        close() { this.readyState = 3; }
    }
    const context = {
        document: { querySelector: selector => elements[selector.slice(1)] },
        window: { AudioWorkletNode: true, location: { href: "https://example.test/voice.html" }, addEventListener() {} },
        navigator: { mediaDevices: { getUserMedia: async () => ({ getTracks: () => [] }) } },
        AudioContext: FakeAudioContext,
        AudioWorkletNode: class { constructor() { this.port = {}; } connect() { return { connect() {} }; } disconnect() {} },
        WebSocket: FakeWebSocket,
        URL, atob, btoa, DataView, ArrayBuffer, Uint8Array
    };
    const source = fs.readFileSync(path.join(__dirname, "../../src/VoicePasswordReset.Host/wwwroot/voice.js"), "utf8");
    vm.runInNewContext(source, context);
    await handlers["voice-form:submit"]({ preventDefault() {} });
    const socket = FakeWebSocket.instance;
    socket.onopen();
    socket.onmessage({ data: JSON.stringify({ kind: "Ready" }) });
    return { socket, elements };
}

test("plays an eight-second burst without closing the voice session", async () => {
    const { socket, elements } = await createSession();
    const encoded = Buffer.alloc(48000).toString("base64");
    for (let i = 0; i < 8; i++)
        socket.onmessage({ data: JSON.stringify({ kind: "AudioData", audioData: { data: encoded } }) });

    assert.equal(socket.readyState, 1);
    assert.match(elements["voice-status"].textContent, /Connected/);
});

test("closes on excessive queued audio and reports the error", async () => {
    const { socket, elements } = await createSession();
    const encoded = Buffer.alloc(48000).toString("base64");
    for (let i = 0; i < 31; i++)
        socket.onmessage({ data: JSON.stringify({ kind: "AudioData", audioData: { data: encoded } }) });
    await new Promise(resolve => setImmediate(resolve));

    assert.equal(socket.readyState, 3);
    assert.match(elements["voice-status"].textContent, /Audio playback is too far behind/);
});
