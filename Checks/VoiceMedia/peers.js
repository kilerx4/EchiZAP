// This file runs only inside a disposable Playwright test context.
(() => {
    "use strict";
    const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
    async function until(predicate, error) {
        const deadline = performance.now() + 15000;
        while (!predicate()) {
            if (performance.now() > deadline) throw new Error(error);
            await sleep(50);
        }
    }

    const ctx = new AudioContext({sampleRate: 48000, sinkId: {type: "none"}});
    const silence = ctx.createGain();
    silence.gain.value = 0;
    silence.connect(ctx.destination);
    const audio = [], tones = [650, 2300];
    const canvas = document.createElement("canvas");
    canvas.width = 1920;
    canvas.height = 1080;
    const paint = canvas.getContext("2d", {alpha: false});
    const scan = document.createElement("canvas");
    scan.width = 18;
    scan.height = 1;
    const reader = scan.getContext("2d", {willReadFrequently: true, alpha: false});
    const view = document.createElement("video");
    view.muted = true;
    view.autoplay = true;
    view.playsInline = true;
    document.body.append(view);
    const clocks = [];
    let marker = 0, lastId = -1, phase;
    function reset() {
        const now = performance.now();
        phase = {
            start: now,
            speakers: [0, 1].map(() => ({samples: 0, matches: 0, power: 0, last: now, gap: 0})),
            picture: {seen: 0, changed: 0, fullHD: 0, last: now, gap: 0}
        };
    }
    reset();

    // Two bands of deterministic speech-like modulated noise. No device input.
    function speaker(side) {
        const source = ctx.createBufferSource();
        const buffer = ctx.createBuffer(1, ctx.sampleRate * 4, ctx.sampleRate);
        const data = buffer.getChannelData(0);
        let seed = 41 + side;
        for (let i = 0; i < data.length; i++) {
            seed = (1664525 * seed + 1013904223) >>> 0;
            const envelope = 0.6 + 0.35 * Math.sin(Math.PI * 2 * (3 + side) * i / ctx.sampleRate);
            data[i] = (seed / 2147483648 - 1) * envelope;
        }
        source.buffer = buffer;
        source.loop = true;
        const filter = ctx.createBiquadFilter();
        filter.type = "bandpass";
        filter.frequency.value = tones[side];
        filter.Q.value = 4;
        const dest = ctx.createMediaStreamDestination();
        source.connect(filter).connect(dest);
        source.start();
        return dest.stream;
    }

    function listen(track, sender) {
        const stream = new MediaStream([track]);
        // Chromium requires a remote media element to pull the receiver.
        // Its output stays muted while the Web Audio branch measures PCM.
        const player = document.createElement("audio");
        player.muted = true;
        player.autoplay = true;
        player.srcObject = stream;
        document.body.append(player);
        const source = ctx.createMediaStreamSource(stream);
        const spectrum = ctx.createAnalyser();
        spectrum.fftSize = 1024;
        spectrum.smoothingTimeConstant = 0.1;
        source.connect(spectrum).connect(silence);
        const bins = new Float32Array(spectrum.frequencyBinCount);
        const energy = center => {
            let power = 0;
            for (let i = 0; i < bins.length; i++) {
                const frequency = i * ctx.sampleRate / spectrum.fftSize;
                if (Math.abs(frequency - center) < center * 0.3)
                    power += 10 ** (bins[i] / 10);
            }
            return power;
        };
        const pcm = new Float32Array(spectrum.fftSize);
        audio[sender] = {source, spectrum, player};
        clocks.push(setInterval(() => {
            const row = phase.speakers[sender];
            spectrum.getFloatFrequencyData(bins);
            const good = energy(tones[sender]), other = energy(tones[1 - sender]);
            row.samples++;
            spectrum.getFloatTimeDomainData(pcm);
            row.power += pcm.reduce((sum, sample) => sum + sample * sample, 0) / pcm.length;
            if (good > 1e-8 && good > 3 * other) {
                row.matches++;
                mark(row);
            }
        }, 100));
    }

    function mark(row) {
        const now = performance.now();
        row.gap = Math.max(row.gap, now - row.last);
        row.last = now;
    }

    // Repaint actual 1080p content. The top strip is a 16-bit frame number with
    // black and white calibration cells, read again only at the remote receiver.
    function drawFrame() {
        marker = (marker + 1) & 65535;
        paint.fillStyle = "#13253a";
        paint.fillRect(0, 0, 1920, 1080);
        for (let y = 0; y < 15; y++) {
            for (let x = -1; x < 20; x++) {
                const offset = (marker * (2 + y % 5)) % 96;
                paint.fillStyle = "hsl(" + ((x * 19 + y * 35) % 360) + " 60% 48%)";
                paint.fillRect(x * 96 + offset, 50 + y * 69, 84, 55);
            }
        }
        for (let bit = 0; bit < 18; bit++) {
            const on = bit === 1 || (bit > 1 && (marker & (1 << (bit - 2))));
            paint.fillStyle = on ? "#fff" : "#000";
            paint.fillRect(bit * 32, 0, 32, 32);
        }
    }

    function readFrame() {
        const row = phase.picture;
        row.seen++;
        if (view.videoWidth === 1920 && view.videoHeight === 1080) {
            row.fullHD++;
            reader.drawImage(view, 0, 0, 18 * 32, 32, 0, 0, 18, 1);
            const channel = reader.getImageData(0, 0, 18, 1).data;
            if (channel[0] < 60 && channel[4] > 190) {
                let id = 0;
                for (let i = 0; i < 16; i++) if (channel[4 * (i + 2)] > 128) id |= 1 << i;
                if (id !== lastId) {
                    row.changed++;
                    lastId = id;
                    mark(row);
                }
            }
        }
        view.requestVideoFrameCallback(readFrame);
    }

    const pairs = {};
    async function createPair(kind) {
        const candidates = [null, null];
        const peers = [0, 1].map(side => {
            const pc = new RTCPeerConnection({iceServers: [], bundlePolicy: "max-bundle", rtcpMuxPolicy: "require"});
            pc.onicecandidate = event => {
                const c = event.candidate;
                if (c?.protocol === "udp" && c.address === "127.0.0.1" && c.type === "host")
                    candidates[side] ??= c;
            };
            pc.ontrack = event => {
                if (kind === "audio") listen(event.track, 1 - side);
                else {
                    view.srcObject = new MediaStream([event.track]);
                    view.requestVideoFrameCallback(readFrame);
                }
            };
            return pc;
        });
        const [a, b] = peers;
        let videoSender;
        if (kind === "audio") {
            peers.forEach((pc, side) => {
                const source = speaker(side);
                pc.addTrack(source.getAudioTracks()[0], source);
            });
        } else {
            drawFrame();
            clocks.push(setInterval(drawFrame, 1000 / 30));
            const input = canvas.captureStream(30);
            const track = input.getVideoTracks()[0];
            track.contentHint = "detail";
            const tx = a.addTransceiver(track, {direction: "sendonly", streams: [input]});
            const codecs = RTCRtpSender.getCapabilities("video").codecs
                .filter(c => ["video/vp8", "video/rtx"].includes(c.mimeType.toLowerCase()));
            tx.setCodecPreferences(codecs);
            videoSender = tx.sender;
        }
        // Never exchange pc.localDescription. It can contain gathered host
        // candidates. The original, candidate-free offer/answer are sufficient.
        async function signal(local, remote, description) {
            if (/^a=candidate:/im.test(description.sdp)) throw new Error("Non-empty candidate list");
            await local.setLocalDescription(description);
            await remote.setRemoteDescription(description);
        }
        await signal(a, b, await a.createOffer());
        await signal(b, a, await b.createAnswer());
        if (videoSender) {
            const params = videoSender.getParameters();
            params.encodings[0].maxBitrate = 5500000;
            params.encodings[0].maxFramerate = 30;
            params.degradationPreference = "maintain-resolution";
            await videoSender.setParameters(params);
        }
        await until(() => candidates.every(Boolean), "Loopback UDP candidates missing");
        pairs[kind] = {peers, candidates};
        return candidates.map(c => c.port);
    }

    async function connect(kind, ports) {
        const {peers, candidates} = pairs[kind];
        await Promise.all(peers.map(async (pc, side) => {
            const remote = candidates[1 - side];
            const candidate = "candidate:1 1 UDP 2122260223 127.0.0.1 " + ports[side] + " typ host";
            await pc.addIceCandidate({candidate, sdpMid: remote.sdpMid, usernameFragment: remote.usernameFragment});
            await pc.addIceCandidate(null);
            await until(() => pc.connectionState === "connected", kind + " connection timeout");
        }));
    }

    async function stats(pc, receiver, expectedPort, retry = 0, pair = null) {
        const reports = await pc.getStats();
        const transport = [...reports.values()].find(s => s.type === "transport");
        const selected = reports.get(transport?.selectedCandidatePairId);
        const local = reports.get(selected?.localCandidateId), remote = reports.get(selected?.remoteCandidateId);
        const valid = c => c?.protocol === "udp" && c.address === "127.0.0.1";
        // A nominated pair can briefly be in-progress during a connectivity check.
        // Require the very same pair to succeed before accepting the snapshot.
        const connected = pc.connectionState === "connected" &&
            ["connected", "completed"].includes(pc.iceConnectionState) && transport?.dtlsState === "connected";
        if (pair && pair !== selected?.id) throw new Error("ICE pair changed during snapshot");
        if (connected && selected?.nominated && selected.state === "in-progress" && retry < 10) {
            await new Promise(resolve => setTimeout(resolve, 40));
            return stats(pc, receiver, expectedPort, retry + 1, selected.id);
        }
        if (!selected || selected.state !== "succeeded" || !connected)
            throw new Error("Loopback ICE or DTLS not connected");
        if (!valid(local)) throw new Error("Local endpoint failed loopback check");
        if (!valid(remote)) throw new Error("Remote endpoint failed loopback check");
        if (remote.port !== expectedPort) throw new Error("Remote endpoint does not match local relay");
        if (!receiver) return;
        const rx = [...reports.values()].find(s => s.type === "inbound-rtp");
        if (!rx) throw new Error("No inbound stream");
        const codec = reports.get(rx.codecId)?.mimeType;
        const keys = ["packetsReceived", "packetsLost", "bytesReceived",
            "concealedSamples", "totalSamplesReceived", "framesDecoded", "framesDropped",
            "nackCount", "freezeCount", "totalFreezesDuration", "frameWidth", "frameHeight"];
        return Object.fromEntries([["codec", codec], ...keys.filter(k => rx[k] != null).map(k => [k, rx[k]])]);
    }

    let links;
    async function snapshot() {
        const incoming = {};
        for (const [kind, {peers}] of Object.entries(pairs)) {
            for (const [side, pc] of peers.entries()) {
                const info = await stats(pc, kind === "audio" || side === 1, links[kind][side]);
                if (info) incoming[kind === "video" ? "video" : side === 1 ? "a_to_b" : "b_to_a"] = info;
            }
        }
        const now = performance.now();
        const finish = ({last, gap, ...values}) => ({...values, maxGapMs: Math.round(Math.max(gap, now - last))});
        const data = {seconds: (now - phase.start) / 1000, incoming, picture: finish(phase.picture),
            speakers: phase.speakers.map(({power, ...row}) => ({
                ...finish(row), rms: Number(Math.sqrt(power / Math.max(1, row.samples)).toFixed(6))
            }))};
        reset();
        return data;
    }

    window.mediaTest = {
        async setup() {
            await ctx.resume();
            return {audio: await createPair("audio"), video: await createPair("video")};
        },
        async start(ports) {
            links = ports;
            await Promise.all(Object.keys(pairs).map(kind => connect(kind, links[kind])));
            await until(() => phase.picture.changed >= 5 && phase.speakers.every(s => s.matches >= 2),
                "Missing decoded video markers or remote audio bands");
        },
        snapshot,
        close() {
            clocks.forEach(clearInterval);
            Object.values(pairs).forEach(({peers}) => peers.forEach(pc => pc.close()));
            return ctx.close();
        }
    };
})();
