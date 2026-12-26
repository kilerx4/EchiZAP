"""Local UDP links. The browser handles all ICE, DTLS and SRTP itself."""

import heapq
import random
import select
import socket
import threading
import time

HOST = "127.0.0.1"
LINKS = ("a_to_b", "b_to_a")


class Relay:
    """One loopback-only UDP pair for a single WebRTC transport."""

    def __init__(self, kind, ports):
        if kind not in ("audio", "video") or len(ports) != 2 or not all(
            isinstance(p, int) and 1024 <= p <= 65535 for p in ports
        ):
            raise ValueError("Invalid local candidate")
        self.peers = [(HOST, p) for p in ports]
        self.kind = kind
        self.sockets = []
        self.pending = []
        self.rng = random.Random(282 if kind == "audio" else 283)
        self.lock = threading.Lock()
        self.stopped = threading.Event()
        self.error = False
        self.thread = threading.Thread(target=self._run, daemon=True)
        self.set_phase("warmup")

    def __enter__(self):
        try:
            for _ in self.peers:
                sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                self.sockets.append(sock)
                sock.bind((HOST, 0))
                sock.setblocking(False)
            self.thread.start()
            return self
        except BaseException:
            for sock in self.sockets:
                sock.close()
            raise

    def __exit__(self, *exc):
        self.stopped.set()
        self.thread.join(timeout=2)
        for sock in self.sockets:
            sock.close()
        if self.thread.is_alive() or self.error:
            raise RuntimeError("Local relay failed")

    @property
    def ports(self):
        return [s.getsockname()[1] for s in self.sockets]

    def set_phase(self, phase):
        with self.lock:
            self.impaired = phase == "loss"
            self.cut = self.kind == "video" and phase == "video_cut"
            self.counts = [dict(packets=0, dropped=0, bytes=0) for _ in LINKS]
            self.unexpected = 0
            self.delay = [0.042, 0.042]
            self.next_update = [0.0, 0.0]

    def report(self):
        with self.lock:
            return dict(
                directions={link: dict(c) for link, c in zip(LINKS, self.counts)},
                rejected=self.unexpected, healthy=not self.error and self.thread.is_alive(),
            )

    def _enqueue(self, side, packet, source):
        now = time.monotonic()
        with self.lock:
            if source != self.peers[side]:
                self.unexpected += 1
                return
            # RTP v2 excluding the multiplexed RTCP payload types. No payload access.
            rtp = len(packet) >= 12 and packet[0] >> 6 == 2 and not 192 <= packet[1] <= 223
            if rtp:
                row = self.counts[side]
                row["packets"] += 1
                row["bytes"] += len(packet)
                period = 50 if self.kind == "audio" else 100
                if self.cut or (self.impaired and row["packets"] % period == 0):
                    row["dropped"] += 1
                    return
            # A burst of packets from one frame shares the current link delay.
            # Independent per-packet delays would reorder nearly every frame.
            if self.impaired and self.next_update[side] <= now:
                self.delay[side] = self.rng.uniform(0.034, 0.050)
                self.next_update[side] = now + 0.1
            delay = self.delay[side] if self.impaired else 0.018
        if len(self.pending) >= 2048:
            raise BufferError("Local queue capacity exceeded")
        heapq.heappush(self.pending, (now + delay, 1 - side, packet))

    def _deliver(self, side, packet):
        self.sockets[side].sendto(packet, self.peers[side])

    def _run(self):
        try:
            while not self.stopped.is_set():
                now = time.monotonic()
                while self.pending and self.pending[0][0] <= now:
                    _, side, packet = heapq.heappop(self.pending)
                    self._deliver(side, packet)
                wait = 0.02
                if self.pending:
                    wait = max(0, min(wait, self.pending[0][0] - time.monotonic()))
                readable, _, _ = select.select(self.sockets, [], [], wait)
                for sock in readable:
                    for _ in range(32):
                        try:
                            packet, source = sock.recvfrom(65535)
                        except BlockingIOError:
                            break
                        self._enqueue(self.sockets.index(sock), packet, source)
        except Exception:
            self.error = True
