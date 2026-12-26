"""Measure real decoded WebRTC frames and both Opus directions over localhost."""
import argparse
import contextlib
import json
import os
import sys
import tempfile
import time
from pathlib import Path

from playwright.sync_api import sync_playwright

from relay import LINKS, Relay


FLAGS = [
    "--allow-loopback-in-peer-connection", "--use-fake-device-for-media-stream",
    "--disable-features=WebRtcHideLocalIpsWithMdns,MediaRouter,OptimizationHints,AutofillServerCommunication",
    "--disable-background-networking", "--disable-component-update", "--disable-sync",
    "--disable-domain-reliability", "--no-pings", "--no-first-run", "--no-default-browser-check",
    "--host-resolver-rules=MAP * ~NOTFOUND", "--proxy-server=http://127.0.0.1:9",
    "--mute-audio", "--autoplay-policy=no-user-gesture-required",
    "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-gpu",
]


def shell_path(pw):
    # Playwright's own, version-matched Windows test shell only. Never open
    # the installed user browser or use its profile if the shell is missing.
    stock = Path(pw.chromium.executable_path)
    revision = stock.parents[1].name.replace("chromium-", "chromium_headless_shell-")
    shell = stock.parents[2] / revision / "chrome-headless-shell-win64" / "chrome-headless-shell.exe"
    if not shell.is_file():
        raise FileNotFoundError("Playwright test shell missing")
    return str(shell)


def local_page(browser):
    context = browser.new_context(service_workers="block")
    context.route("**/*", lambda route: route.abort())
    # Chromium exposes loopback ICE candidates to a permitted origin. Only
    # virtual devices exist here. Block the actual capture APIs as well.
    context.grant_permissions(["microphone"], origin="http://127.0.0.1")
    page = context.new_page()
    page.route("http://127.0.0.1/", lambda r: r.fulfill(
        status=200, content_type="text/html", body="<!doctype html><body></body>"
    ))
    page.goto("http://127.0.0.1/")
    page.evaluate("""() => {
        for (const method of ["getUserMedia", "getDisplayMedia", "enumerateDevices"]) {
            Object.defineProperty(navigator.mediaDevices, method, {
                value: () => { throw new Error("Device access forbidden"); }
            });
        }
    }""")
    page.evaluate(Path(__file__).with_name("peers.js").read_text(encoding="utf-8-sig"))
    return page


def measurements(previous, current, relays, phase):
    seconds = current["seconds"]
    data = {"phase": phase, "seconds": round(seconds, 3)}
    data["relay"] = {kind: relay.report() for kind, relay in relays.items()}
    for key, row in current["incoming"].items():
        old = previous["incoming"][key]
        data[key] = {field: value if field in ("codec", "frameWidth", "frameHeight")
                     else round(value - old.get(field, 0), 5) for field, value in row.items()}
        # Late or retransmitted packets may reduce this signed RTCP estimate.
        data[key]["netLossDelta"] = data[key].pop("packetsLost")
        data[key]["kbps"] = round(data[key]["bytesReceived"] * 8 / 1000 / seconds, 1)
    for link, bands in zip(LINKS, current["speakers"]):
        data[link]["signal"] = bands
    data["video"]["markers"] = current["picture"]
    data["video"]["freshFps"] = round(current["picture"]["changed"] / seconds, 2)
    return data


def validate(data):
    failures = []
    phase = data["phase"]
    seconds = data["seconds"]
    loss = phase == "loss"
    cut = phase == "video_cut"
    resume = phase == "resume"

    def check(passed, reason):
        if not passed:
            failures.append(phase + " / " + reason)

    for name, relay in data["relay"].items():
        check(relay["healthy"] and not relay["rejected"], name + " relay")
        for direction in LINKS if name == "audio" else LINKS[:1]:
            row = relay["directions"][direction]
            count = row["packets"]
            expected = count // (50 if name == "audio" else 100) if loss else 0
            if cut and name == "video":
                expected = count
            check(count > 0 and expected == row["dropped"] and (not loss or expected > 0),
                  name + " " + direction + " packet schedule")

    for link in LINKS:
        rx = data[link]
        signal = rx["signal"]
        check(rx["codec"] == "audio/opus" and rx["totalSamplesReceived"] >= 40000 * seconds,
              link + " Opus reception")
        check(rx["concealedSamples"] <= 0.12 * rx["totalSamplesReceived"], link + " audio concealment")
        check(signal["samples"] >= 8 * seconds and signal["matches"] >= 0.85 * signal["samples"]
              and signal["rms"] > 0.0001 and signal["maxGapMs"] < 800, link + " decoded signal")

    video = data["video"]
    frames = video["markers"]
    if cut:
        check(frames["maxGapMs"] > 1800 and video["freshFps"] < 6, "missed video outage")
    else:
        check(video["codec"] == "video/VP8" and video.get("frameWidth") == 1920
              and video.get("frameHeight") == 1080 and frames["fullHD"] == frames["seen"],
              "VP8 receiver resolution")
        check(video["framesDecoded"] >= 16 * seconds and video["freshFps"] >= (8 if loss or resume else 15)
              and frames["maxGapMs"] < (2000 if resume else 1000), "decoded moving picture")
    return failures


def run(browser, short, video_cut):
    page = local_page(browser)
    ports = page.evaluate("mediaTest.setup()")
    results = []
    with contextlib.ExitStack() as stack:
        relays = {kind: stack.enter_context(Relay(kind, pair)) for kind, pair in ports.items()}
        page.evaluate("links => mediaTest.start(links)", {k: v.ports for k, v in relays.items()})
        time.sleep(2.5)
        previous = page.evaluate("mediaTest.snapshot()")
        stages = list(zip(["baseline", "loss", "recovery"], [3, 7, 4] if short else [10, 30, 12]))
        if video_cut:
            stages.extend([("video_cut", 3), ("resume", 8)])
        for phase, duration in stages:
            for relay in relays.values():
                relay.set_phase(phase)
            time.sleep(duration)
            current = page.evaluate("mediaTest.snapshot()")
            results.append(measurements(previous, current, relays, phase))
            previous = current
    page.evaluate("mediaTest.close()")
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--short", action="store_true", help="Short smoke run only")
    parser.add_argument("--video-cut", action="store_true", help="Check isolated video outage detection and resumption")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="voice-media-") as work:
        previous_env = {key: os.getenv(key) for key in ("TEMP", "TMP", "TMPDIR")}
        try:
            os.environ.update(dict.fromkeys(previous_env, work))
            with sync_playwright() as pw:
                browser = pw.chromium.launch(
                    executable_path=shell_path(pw), headless=True, chromium_sandbox=True, args=FLAGS
                )
                try:
                    output = {"shell": browser.version, "short": args.short, "phases": run(browser, args.short, args.video_cut)}
                finally:
                    browser.close()
        finally:
            for name, value in previous_env.items():
                if value is None:
                    os.environ.pop(name, None)
                else:
                    os.environ[name] = value
    output["failures"] = [failure for phase in output["phases"] for failure in validate(phase)]
    output["passed"] = not output["failures"]
    print(json.dumps(output, indent=2))
    return 0 if output["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
