# Local WebRTC media check for Windows

This developer check exercises **decoded** WebRTC media. It opens two independent loopback connections in a disposable Playwright Chromium Headless Shell. One carries bidirectional Opus audio and the other carries one-way VP8 video from a synthetic 1920 × 1080 canvas at up to 30 fps. A Python relay forwards the encrypted UDP datagrams in each direction and injects repeatable loss.

The test does **not** run Discord or EchiZAP, use a VPN route, test an ISP, contact a voice server, or establish that a specific call, channel or stream works. It cannot verify the Discord client, its codecs, permissions, DAVE, a UDP strategy, NAT traversal or error 2007. Passing this check establishes only that the local media pipeline survived the stated conditions.

## Run

Use Windows x64, Python 3.12 and an existing Playwright Python installation with its matching Windows Chromium Headless Shell. The tested versions are Playwright 1.58.0 and shell 145.0.7632.6. The test does not download dependencies or run an installed desktop browser. Run from the repository root.

~~~powershell
py -3.12 -B Checks/VoiceMedia/voice_media.py --video-cut
~~~

The default run measures 10 s of baseline, 30 s of packet loss and 12 s of recovery. The optional `--video-cut` adds a 3 s video-only interruption and an 8 s recovery check. `--short` reduces the first three phases to 3, 7 and 4 s for smoke tests. Exit code 0 means the configured checks passed. The JSON report on stdout contains aggregate counters only.

The tool uses two peers per connection within one temporary test page. No page content comes from a website. Playwright fulfills the loopback origin in memory and rejects other web requests. Chromium exposes the loopback ICE candidate to the synthetic origin through a permission for a virtual input in the test context. Fake media devices are enforced, capture APIs are disabled on the page and audio output is muted. No physical input or display is captured. ICE servers are empty. SDP is exchanged before gathering and the only remote candidates supplied are loopback UDP relay ports. The check verifies the selected candidate, relay port and active DTLS transport on both ends at every phase boundary. No raw datagrams, candidates, session IDs, media samples or frames are saved.

## Interpret the results

| Phase | One-way relay delay | Injected RTP loss |
| --- | --- | --- |
| baseline, recovery and resume | 18 ms | None |
| loss | 34–50 ms, seeded variation every 100 ms | Every 50th audio packet each way and every 100th video packet |
| video_cut | 18 ms | All video packets, audio continues |

ICE, DTLS and RTCP are forwarded without injected loss. The relay delay is a configured target. The test does not measure internet RTT. The OS scheduler, encoder, buffer and CPU can affect the measurements. The relay reports the actual injected drops. A signed `netLossDelta` may be negative after late arrivals or retransmissions.

- Each remote audio track must decode Opus with at least 40,000 received samples per second, at most 12% concealed samples, nonzero RMS above 0.0001 and at least 85% correct spectral checks. The two signals are band-limited modulated noise centered at 650 Hz and 2300 Hz. Checks run about every 100 ms and reject a signal gap of 800 ms or longer. This tests separation and continuity. Human intelligibility remains unmeasured.
- The receiver reads a changing 16-bit marker from displayed 1080p frames. The report separates decoded frames from fresh observed markers. It requires at least 16 decoded frames per second, 15 fresh markers per second in clean phases and 8 during loss or after the optional cut. A gap of 1 s fails ordinary phases. Recovery after the deliberate interruption must take less than 2 s. The report includes actual freeze counters even for a passing run.
- During the optional interruption the picture must stall for more than 1.8 s with fewer than 6 fresh frames per second. Both audio directions must still pass every audio criterion. An undetected stall fails the check. The recovery phase must then pass as well.
