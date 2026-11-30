(() => {
    "use strict";

    const form = document.querySelector("#voice-form");
    const accessCode = document.querySelector("#access-code");
    const start = document.querySelector("#start");
    const stop = document.querySelector("#stop");
    const status = document.querySelector("#voice-status");
    let active;

    function setStatus(message) {
        status.textContent = message;
    }

    async function endSession(message) {
        const session = active;
        active = undefined;
        start.disabled = false;
        stop.disabled = true;
        accessCode.disabled = false;
        if (session) {
            session.capture?.disconnect();
            session.source?.disconnect();
            session.stream?.getTracks().forEach(track => track.stop());
            for (const source of session.playing) {
                try { source.stop(); } catch (error) {
                    if (error.name !== "InvalidStateError") throw error;
                }
            }
            if (session.socket && session.socket.readyState < WebSocket.CLOSING) {
                session.socket.close();
            }
            if (session.audio && session.audio.state !== "closed") {
                await session.audio.close();
            }
        }
        setStatus(message);
    }

    function playAudio(session, encoded) {
        const binary = atob(encoded);
        if (!binary.length || binary.length % 2 !== 0) throw new Error("Invalid audio received.");
        const data = new DataView(new ArrayBuffer(binary.length));
        for (let i = 0; i < binary.length; i++) data.setUint8(i, binary.charCodeAt(i));
        const buffer = session.audio.createBuffer(1, binary.length / 2, 24000);
        const channel = buffer.getChannelData(0);
        for (let i = 0; i < channel.length; i++) channel[i] = data.getInt16(i * 2, true) / 32768;
        const when = Math.max(session.audio.currentTime, session.nextAudioTime);
        if (when + buffer.duration - session.audio.currentTime > 30)
            throw new Error("Audio playback is too far behind.");
        const source = session.audio.createBufferSource();
        source.buffer = buffer;
        source.connect(session.audio.destination);
        session.nextAudioTime = when + buffer.duration;
        session.playing.add(source);
        source.onended = () => session.playing.delete(source);
        source.start(when);
    }

    function stopPlayback(session) {
        for (const source of session.playing) source.stop();
        session.playing.clear();
        session.nextAudioTime = session.audio.currentTime;
    }

    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (active) return;
        const code = accessCode.value;
        accessCode.value = "";
        start.disabled = true;
        stop.disabled = false;
        accessCode.disabled = true;
        const session = { playing: new Set(), nextAudioTime: 0 };
        active = session;
        try {
            if (!navigator.mediaDevices?.getUserMedia || !window.AudioWorkletNode)
                throw new Error("This browser does not support microphone audio on this connection.");
            session.audio = new AudioContext({ sampleRate: 24000 });
            await session.audio.resume();
            if (active !== session) return;
            if (session.audio.sampleRate !== 24000)
                throw new Error("This browser cannot use the required 24 kHz audio format.");
            await session.audio.audioWorklet.addModule("/voice-worklet.js");
            if (active !== session) return;
            session.stream = await navigator.mediaDevices.getUserMedia({
                audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true },
                video: false
            });
            if (active !== session) {
                session.stream.getTracks().forEach(track => track.stop());
                return;
            }
            session.source = session.audio.createMediaStreamSource(session.stream);
            session.capture = new AudioWorkletNode(session.audio, "voice-capture");
            const muted = session.audio.createGain();
            muted.gain.value = 0;
            session.source.connect(session.capture).connect(muted).connect(session.audio.destination);
            const url = new URL("/api/browser-voice", window.location.href);
            url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
            session.socket = new WebSocket(url);
            session.socket.onopen = () => {
                session.socket.send(code);
                session.socket.onopen = null;
            };
            session.socket.onmessage = event => {
                if (active !== session) return;
                try {
                    const message = JSON.parse(event.data);
                    if (message.kind === "Ready") {
                        session.socket.send(JSON.stringify({
                            kind: "AudioMetadata",
                            audioMetadata: { encoding: "PCM", sampleRate: 24000, channels: 1, length: 960 }
                        }));
                        session.ready = true;
                        setStatus("Connected. Speak naturally; you can interrupt the assistant.");
                    } else if (message.kind === "AudioData") {
                        playAudio(session, message.audioData.data);
                    } else if (message.kind === "StopAudio") {
                        stopPlayback(session);
                    } else {
                        throw new Error("Unexpected voice message.");
                    }
                } catch (error) {
                    void endSession(`Voice session ended: ${error.message}`);
                }
            };
            session.socket.onclose = event => {
                if (active !== session) return;
                const message = event.code === 1008 ? "Access denied. Check the access code." :
                    event.code === 1000 ? "Voice session ended." :
                    "Voice connection closed. Check the access code and try again.";
                void endSession(message);
            };
            session.socket.onerror = () => {
                if (active === session) setStatus("Voice connection failed.");
            };
            session.capture.port.onmessage = event => {
                if (active !== session || !session.ready || session.socket.readyState !== WebSocket.OPEN) return;
                if (session.socket.bufferedAmount > 262144) {
                    void endSession("Voice connection is too slow. Please try again.");
                    return;
                }
                const bytes = new Uint8Array(event.data.samples);
                let binary = "";
                for (const byte of bytes) binary += String.fromCharCode(byte);
                session.socket.send(JSON.stringify({
                    kind: "AudioData",
                    audioData: { data: btoa(binary), silent: event.data.silent }
                }));
            };
            setStatus("Connecting to the voice assistant...");
        } catch (error) {
            if (active === session) {
                await endSession(`Unable to start: ${error.message}`);
            }
        }
    });

    stop.addEventListener("click", () => void endSession("Voice session ended."));
    window.addEventListener("pagehide", () => {
        if (active) void endSession("Voice session ended.");
    });
})();
