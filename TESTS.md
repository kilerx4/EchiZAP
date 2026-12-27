# EchiZAP verification

[English setup](README.md) · [Инструкция на русском](README.ru.md) · [CI runs](https://github.com/kilerx4/EchiZAP/actions)

## 2.8.4 · Windows

**Результат.** С включённым Happ четыре ролика прошли пять проверок в 1080p. После двух передач по три крупных пакета программа проверила текущий профиль и два других. На том же видеосервере был подтверждён переход с профиля 14 на 6. Последующие 80 секунд прошли без пауз плеера. В Discord проверены API, загрузка клиента, шлюз, локальный обмен UDP и воспроизведение последовательностей RTC. Для оценки слышимости и просмотра стрима нужен живой канал.

### YouTube playback on Ethernet with Happ connected

The signed-out player ran in separate, disposable WebView2 profiles. Test sockets were bound to Ethernet. The test forwarder passed TLS through without decrypting the stream. It restricted the engine to the test process and reserved local ports. Four runs simulated the TCP path of an ordinary browser tab using the current discovery, scope, profile and counter code. The fifth used the optional relay path. The player was muted. No account data, signed links or existing Yandex tabs were used. HTTP/3 was disabled only in the fixture.

Each run required measured 1080p frame callbacks, advancing video time and a confirmed pause and resume. A fault was injected only after playback resumed. The last column measures continuous playback **after the injected fault** or after resume for the pause-only case.

| Run | Test | First 1080p frame | 1080p callbacks | HTTP 403 responses | Continuous after event |
| --- | --- | ---: | ---: | ---: | ---: |
| A | Main media endpoint unavailable for 17 s | 8.19 s | 2,699 | 0 | 75.16 s |
| B | Two interrupted media handshakes | 17.97 s | 2,707 | 6 | 72.23 s |
| C | Normal pause and resume | 6.91 s | 3,263 | 6 | 94.03 s |
| B, repeated | Two short TCP samples with 3 large packets each | 6.15 s | 2,905 | 0 | 80.02 s |
| D | Relay stream closed after 12 KiB | 6.48 s | 2,595 | 0 | 70.39 s |

* All five runs had zero unexpected player waits, seeks or frame gaps above the test threshold after qualification. Individual dropped frames still occurred. Some media requests returned HTTP 403 even in runs that played successfully.
* In A, 4,626,515 bytes arrived from other endpoints during the outage. In the repeated B run, both short samples and the temporary profile's 32-packet burst were matched to the same test endpoint. The original profile also returned HTTP 204. That response alone would have stopped the old comparison. The browser could use other addresses or buffered data as well.
* Simultaneous counters saw 12 large bursts on the direct interface and zero tunnel hits in 102 completed sample pairs. The browser simulation cannot establish native Yandex QUIC behavior, playback in an already open tab or success for every video.

### Address checks

All 96 probe connections in a separate three-address sweep received an engine acknowledgement. Profiles 14, 28, 6, 31 and 5 reached one server. The other two failed before HTTP on every profile. This is the reason for rotating alternatives instead of repeating a single fixed pair. Auto tries at most two alternatives per comparison. The 32-profile sweep is a separate manual diagnostic.

The wider Ethernet audit examined 176 unique media IPv4 addresses. Profile 14 completed 61 HTTPS checks. Profile 28 completed one of the remaining 115. Profile 6 completed none of the last 114. The diagnostic deliberately returned exit code 2 for incomplete reachability. All 176 initial TCP connections succeeded and received engine acknowledgements. Three unresolved endpoints with current DNS answers still failed the remaining profile tests and an extended repeat of the primary. An unreachable media address can still delay a player until it retries elsewhere. The scope was never expanded to entire networks.

Both live DNS inventory runs matched 0/74 control addresses including Avito and 0/24 DNS and release addresses. The initial filter matched 14/96 shared addresses on the first run and 8/88 on the final candidate. A matching web process and domain are still required before applying a web profile.

### Discord

* All three direct startup checks completed the full script download, API and gateway checks. Six STUN control messages returned valid replies, three per path. The default Windows route was distinct from the physical route.
* On Windows, the loopback engine returned all 108 original discovery datagrams in 18 cases across nine UDP profiles and two port encodings. Offline fixtures replayed interrupted joins lasting 4.473 and 4.112 seconds, a 57 ms connection, a 6.023 second route failure and a 791 ms exit, using synthetic engine acknowledgements. All 300 offsets of the polling interval were tested against a 514 ms gap between attempts. Operating system delays can still cause late observations.
* The separate [local WebRTC test](Checks/VoiceMedia/README.md) passed bidirectional Opus and 1920 × 1080 VP8 under injected packet loss and a three-second video outage. Both directions detected the expected test tone in all 300 samples during the loss phase. Video decoded 235 frames in the eight-second recovery period.
* These tests cannot confirm a real Discord join, audible speech or screen sharing on a particular voice server. No user account was used to join a channel.

### Regression and update checks

The single Windows EXE passed 470 offline assertions and 24 driver test groups. The update fixture verified rollback, version and hash mismatch, pause preservation, relaunch and cleanup. The shared Mac .NET checks ran on Windows, with 68 passes. No new Mac package is published with this Windows release.

The same synthetic hour of 1,302 events retained 1,015 events under the previous 128 KiB cap and all 1,302 under the new 1 MiB cap. The logger suite ran 25 times against each compiled assembly on Windows. It also checked a 9,306-event overload, priority retention, torn writes, invalid fields, persistent eviction counts and the 24-hour boundary. No user log archive is included.

### How to check a real session

1. Use Auto and check the VPN pause indicator. When paused, the normal app does not exercise the direct policies used by the isolated test.
2. In an ordinary Yandex tab with detection enabled, play a 1080p video. Pause and resume, then switch to another video. Note the time and any visible buffering.
3. Join the desired Discord channels and verify incoming audio and the stream independently. A public gateway check alone cannot determine either result.
4. Save the support ZIP. In `events.csv`, match `MediaRecovery`, `MediaProbe`, `BrowserMedia` and `BrowserPackets` by nonzero field E within a single session. Read `VoiceAttempt` separately from discovery counters. Check the coverage and loss counters in `summary.txt` before drawing conclusions.

## 2.8.3 · Windows preview

**Итог.** В шести запусках четырёх роликов плеер показывал 1080p непрерывными отрезками от 138 до 163 секунд. При пяти отключениях основного узла кадры продолжали меняться. В четырёх случаях видео загружалось с других узлов, в одном мог помочь буфер. На опубликованном EXE через Ethernet ответили 73 из 187 видеоадресов. На 114 остался таймаут TLS. В Discord проверены запуск, шлюз и UDP Discovery. Обычная вкладка Яндекса без VPN, живой голосовой канал и просмотр трансляции остаются непроверенными.

### Candidate checks

The single EXE passed 409 offline assertions and all 24 native driver test groups. The update fixture covered replacement, downgrade rejection, hash and version mismatches, failed launch, rollback, relaunch and paused state. The settings view rendered in Russian and English at 465 and 550 pixels. The Yandex option defaulted to off and reflected the saved opt-in. The shared .NET checks ran on Windows. This release has no macOS build.

The packet fixture covered 640 exact YouTube IPs, 24 additional Discord addresses, disabled services, adjacent addresses and the wrong adapter. The live DNS inventory matched 0/74 control addresses, including Avito, and 0/24 DNS and release addresses. It matched 8/96 addresses for sites on shared networks. A driver match includes initial packets. Web profiles also require a matching process and hostname. Changes to a single worker, an invalid YouTube rule and a pause during reload were exercised with five real workers and filters that match no network traffic. The voice worker survived the partial failure. The pause left zero workers behind.

### Why adding an IP does not guarantee playback

The [Zapret 1](https://github.com/bol-van/zapret/blob/master/ipset/get_user.sh) and [Zapret 2](https://github.com/bol-van/zapret2/blob/master/ipset/get_user.sh) address scripts can resolve user host lists. The [Flowseal service list](https://github.com/Flowseal/zapret-discord-youtube/blob/main/.service/ipset-service.txt) is a broad input to [its own profiles](https://github.com/Flowseal/zapret-discord-youtube/blob/main/general.bat). The snapshot examined here included 33,336 entries covering 443,408,509 distinct IPv4 addresses plus IPv6 networks. It included unrelated infrastructure. EchiZAP imports no global list or proxy endpoints from it.

On the test connection the old selection found 16 distinct Google IPs. Resolving all 137 eligible media names found 131. Resolving additional names in matching server groups brought this to 171. The application also confirmed 16 provider-hosted cache IPs. These are transient observations on one network. The browser check stores no observed hostnames on disk.

| Windows diagnostic | Result on the same connection |
| --- | --- |
| Profile 14, all 187 media addresses | 187 TCP connections, 187 engine acknowledgements, 72 completed TLS with HTTP 204, 115 timed out before HTTP |
| Profiles 28 and 1, just those 115 | Each confirmed all 115 attempts in the engine. Neither completed TLS |
| Three unresolved addresses, 32 distinct profiles | Every TCP connection succeeded. No TLS session completed, even on a five-second repeat of profile 14 |
| Separate control on 24 verified names and IPs, no EchiZAP strategy | 0/24 returned HTTP 204 on the direct path. 20/24 did through the active VPN. The other four also stopped at TLS |

This localizes those failures to the connection path and handshake. It does not identify a particular intermediary. HTTP 403 would require a successful TLS session. Changing the initial TCP window before domain verification is outside the active rules. A similar symptom is described in [Flowseal issue 15989](https://github.com/Flowseal/zapret-discord-youtube/issues/15989).

### Real playback

Signed-out, muted WebView2 players used isolated test profiles. Only the test sockets went through Ethernet. The VPN stayed connected. A test relay forwarded TLS without terminating it. QUIC was disabled in the fixture only. The test read player time, resolution and decoded frame callbacks. It did not control any existing browser tab.

| Run | First 1080p frame, s | Longest advancing 1080p interval, s | Frame callbacks | Observation |
| --- | ---: | ---: | ---: | --- |
| 1 | 20.8 | 145.4 | 3,650 | 17-second primary outage, 12.1 MB on a second server |
| 2 | 8.0 | 155.4 | 3,914 | 17-second primary outage, 9.7 MB across two other servers |
| 3 | 12.0 | 163.3 | 4,926 | Startup reset during the quality change. Playback continued through the outage, with most bytes from the original server |
| 4 | 18.2 | 145.0 | 3,663 | No forced outage. One early buffering event before the sustained interval |

The first four runs were integration checks during development. Runs 1 and 2 show substantial media bytes on other servers. Run 3 may have relied on buffering.

The final regression repeated two clips with a 17-second primary outage. Frames advanced in 1080p for 138.9 and 138.1 seconds with 3,497 and 3,492 decoded frame callbacks. Secondary servers delivered 10.9 MB and 12.1 MB over those runs. All 85 one-second samples inside the five simulated outages showed playing at 1080p. Some runs had startup buffering. These results do not establish uninterrupted playback in a signed-in Yandex tab with its normal HTTP/3 and DNS caches.

### Discord, Telegram and Antigravity

* Discord startup and gateway probes passed three of three rounds. The localhost test delivered 108/108 original packets on 18 fresh sockets. The native engine acknowledged 90 applications across nine profiles and both port-field variants. On each fresh socket the first packet went through without a profile acknowledgement. See the [Discord discovery format](https://docs.discord.com/developers/topics/voice-connections#ip-discovery) and the [upstream detection code](https://github.com/bol-van/zapret2/blob/master/nfq2/protocol.c).
* Two self-controlled peers on Ethernet and the active VPN exchanged 19/20 synthetic discovery replies. In 24 seconds they received 1,440/1,440 packets in one direction and 1,382/1,440 in the other. The [local WebRTC test](Checks/VoiceMedia/README.md) passed bidirectional synthetic audio, video, loss, outage and resume checks. On the two real network paths 1080p video sometimes froze and a reduced bitrate also failed a decoded audio threshold. No microphone, Discord account, actual channel or stream was used. Error 2007 is still open.
* Telegram passed 4/4 initial loopback replies, 16/16 repeated replies and 4/4 through a separately tested public reserve. Some individual routes failed. The test does not measure large-file throughput under a signed-in account.
* Antigravity completed four certificate-verified TLS connections. The API roots returned HTTP 404 to HEAD. No login, regional eligibility or Gemini response was verified.

### Проверка опубликованного EXE · published asset

Список Flowseal охватил 171 из 171 проверенного адреса в диапазонах Google. Ни один из 16 проверенных видеоадресов вне этих диапазонов в него не вошёл. В первом проходе профиль 14 получил ответ HTTP 204 от 14 из 16 таких адресов. Поэтому в EchiZAP отдельный адрес видеокэша может попасть в правила после подтверждения имени и IP через защищённый DNS.

The [Windows release job](https://github.com/kilerx4/EchiZAP/actions/runs/52000441559) published one EXE. The downloaded 2.8.3.0 file matched the SHA-256 in the [release notes and GitHub asset metadata](https://github.com/kilerx4/EchiZAP/releases/tag/v2.8.3). It passed 409 offline assertions and 24 driver test groups. Both [macOS CI jobs](https://github.com/kilerx4/EchiZAP/actions/runs/52000441418) also passed. No macOS release was published.

| IPv4 group on this connection | Verified IPs | Covered by the Flowseal service list | HTTP 204 with profile 14 |
| --- | ---: | ---: | ---: |
| In the application's Google prefixes | 171 | 171 | 58 |
| Verified media caches outside those prefixes | 16 | 0 | 14 |

The columns come from separate checks with the same inventory counts. The list snapshot had SHA-256 `3CC04A2921AB490134C68B6609612F49CA7F69524AD3DDD4C144AFC6C3E6CA59`. This comparison measures coverage of that file alone. Other rules in the upstream project can match by hostname. The only output of the membership check was aggregate counts.

On the downloaded file, all 187 TCP connections succeeded on profile 14. It returned 72 HTTP 204 responses. One of the 115 addresses retried with profile 28 returned HTTP 204. Profile 1 returned no additional HTTP responses. Across those three passes, 73/187 got an HTTP response and 114 did not complete TLS. The engine acknowledged each profile application in these passes on both builds. Adding an IP alone did not guarantee a completed handshake.

Discord startup and gateway again passed 3/3 rounds. The published file delivered all 108 original UDP packets locally, with 107 profile acknowledgements. The acknowledgement count varied across runs. Local delivery alone cannot confirm a successful voice session. The repeated driver checks found the same 0/74, 0/24 and 8/96 control results.

### Repeating the Windows diagnostics

Quit the running app from the tray first. Run one command at a time in the directory containing the EXE. The commands create local logs under `%LOCALAPPDATA%\EchiZAP`. No logs are sent automatically.

| Command | What it checks | Log |
| --- | --- | --- |
| `.\EchiZAP.exe --offline` | Offline tests and local fixtures | `offline.log` |
| `.\EchiZAP.exe --check-scope` | Compiled driver filters on synthetic packets | `scope-test.log` |
| `.\EchiZAP.exe --check-voice-local` | Local-only UDP Discovery with the Windows engine | `voice-local.log` |
| `.\EchiZAP.exe --check-links` | Discord startup, gateway, YouTube page and sampled media endpoints | `link-test.log` |
| `.\EchiZAP.exe --check-coverage` | On-demand HTTPS checks of currently verified media endpoints and a small cross-profile sample. Requires encrypted DNS and recent media entries. Can take several minutes | `coverage-test.log` |

Coverage checks are manual. They use up to four concurrent requests, stop on HTTP 429 and report aggregate counts only. Exit code 2 means incomplete coverage or rate limiting. A 204 response confirms an endpoint. Only an advancing player and decoded frames can confirm playback.

## 2.8.2 · Windows · test build

**What ran on Windows.** The single-file build passed 330 offline checks. The shared macOS code passed 59 checks on .NET for Windows. No native macOS build or launch is claimed. The off-screen Windows settings view exposed the Antigravity launch control in both languages at 465 and 550 pixels. SmartDNS was off in each view.

| Area | Verified | Still open |
| --- | --- | --- |
| Routing | Nine comparisons with two interfaces on the same HTTPS endpoint. Five large physical transfers and two large default-route transfers registered on their own path. Neither small 204 response crossed the data threshold. | Client-specific routing on another VPN or a different provider |
| YouTube | Signed-out Chromium playback on a test socket bound to Ethernet while the VPN remained up. The profile only ran after the process and TLS hostname matched. The test recorded media time, video height, frames and buffering. | Native QUIC, existing Yandex tabs and signed-in playback |
| Discord | Full startup and gateway checks, replay of completed RTC attempts, and local discovery traffic. The loopback harness delivered all 108 original datagrams. The engine reported 90 profile applications. The first datagram on each of 18 new sockets passed without a matching report. | Real channel joins, receiving audio, watching a stream and error 2007 |
| Telegram | The loopback relay returned 16 of 16 valid replies across chat and media DCs. The separate public MTProxy test returned 4 of 4. Some individual fallback routes timed out. | Throughput of large files in a signed-in client |
| Antigravity | Four TLS sessions via SmartDNS passed certificate checks. Each root path returned HTTP 404 to HEAD. | Google account eligibility, region and an actual Gemini response |

The initial media list missed two ISP endpoints. On both clips the player stayed at zero for 54 seconds. With additional DNS-confirmed peers in the same Googlevideo groups, both started. Automatic quality varied. Short HTTPS probes and incoming byte counts cannot establish a full playback pass. The diagnostic player uses a temporary WebView2 profile, disables QUIC in that profile only and forwards the unmodified TLS handshake via an isolated TCP test relay. It does not import cookies, modify Windows routing or interact with the user's browser.

The first sustained playback test used three nature clips. In Auto two sustained 1080p for 100 seconds and the third stayed at 480p. With 1080p selected in the disposable test player, all three ran for at least 120 continuous seconds at that height. One player reset its position while switching from 360p. After the switch there were no observed buffering events during the three HD intervals. The video counters reported 21 dropped frames out of 9,750 in total. The address filter changed five times across 85 refreshes. The app itself does not control YouTube quality.

A fourth clip exposed a gap at a later CDN change. One run stalled at 133.5 seconds and stayed there until the test ended. In a repeat, the player waited about 18 seconds at 149 seconds and resumed. A request to an address missing from the DNS and browser cache data coincided with the stall. Keeping the last verified probe target helped diagnostics, but did not eliminate this interruption. The river clip passed a second 120-second 1080p run. The fourth clip later played continuously at 1080p for 180 seconds without the problematic handoff. A separate simulation added a late Googlevideo hostname to an in-memory copy of the input. After about four seconds the next refresh accepted its DNS-confirmed address. This does not establish that the real browser writes the entry in time.

After a slow Discord script transfer was observed, the video refresh was moved into the wait for service checks. With a simulated 11.55 s check pending, an actual filter update installed the newly confirmed address after 4.16 s. All 32 strategies were then exercised individually on that endpoint. Only profile 14 completed a 204 request in that run. It had also timed out in a previous run. A follow-up on that address returned two replies out of four on profile 14 and three out of four on profile 28. A 204 response is insufficient to certify streaming.

On one network, the first 32-profile matrix found five working TCP profiles on each of two ISP media hosts and none on a Google media host. After the foreground priority fix, the second matrix kept the Google addresses visible in diagnostics. Five TCP profiles succeeded on the sampled ISP host. Neither of the other two hosts returned a verified HTTP 204. A failed check is retained even when a different node can serve the video. The regular browser path still needs a live check.

**Локальная проверка.** Сборка прошла 330 автономных проверок. Общий код macOS проверен на Windows, запуск на Mac не проводился. В тестовом плеере при включённом VPN соединения привязывались к физической сети. Два ролика раньше не показывали ни кадра за 54 секунды. После проверки соседних узлов провайдера оба запустились. Автоматическое качество менялось. Обычные вкладки Яндекса, звук и стрим Discord, вход в Antigravity и ответ Gemini требуют отдельной проверки.

При автоматическом качестве два ролика непрерывно воспроизводились по 100 секунд в 1080p. Третий оставался в 480p. После выбора 1080p в отдельном тестовом плеере все три выдержали по две минуты Full HD без буферизации на этих отрезках. При переходе с 360p у одного ролика сбросилась позиция. Пропущен 21 кадр из 9750 на отрезках Full HD. В двух сериях по 32 профиля нашлось пять работающих вариантов для узлов провайдера. У проверенных в этих сериях узлов Google ни один не дал подтверждённого ответа. Качество в обычных вкладках выбирают YouTube и пользователь.

На четвёртом ролике при смене видеосервера плеер остановился на отметке 133,5 с и до конца проверки не продолжил воспроизведение. При повторе примерно на отметке 2 мин 29 с видео остановилось на 18 секунд и возобновилось. В это время плеер запрашивал адрес, которого не было среди подтверждённых узлов. Повторный запуск «Реки» снова прошёл две минуты в 1080p. При третьем запуске «Озеро» прошло три минуты в 1080p без проблемного переключения. В отдельной имитации программа за четыре секунды подтвердила новый адрес по DNS после появления имени в памяти тестового стенда. Скорость появления записи в Яндексе неизвестна.

Пока имитация проверки Discord выполнялась 11,55 с, движок применил обновлённый список серверов YouTube за 4,16 с. Из 32 профилей только №14 в этом прогоне получил короткий ответ 204 от проблемного узла. Ранее тот же профиль получал таймауты. При чередовании двух профилей №14 ответил дважды из четырёх, №28 трижды из четырёх. Проверка не гарантирует показ видео.

The [UDP comparison](Checks/UdpPath/README.en.md) is optional. Its [Russian guide](Checks/UdpPath/README.md) includes the same commands and privacy limits.

## 2.8.1 · Windows

The Windows build passed 186 offline checks and packet filter tests. In a separate signed-out Yandex player, three videos each advanced for 100 seconds at a reported 1080p. Regular-tab playback and live Discord stream recovery without a VPN still need confirmation.

Пройдено 186 автономных проверок и тесты сетевых фильтров. В отдельном плеере Яндекса без входа три ролика прошли по 100 секунд с качеством 1080p по данным плеера. Обычные вкладки и восстановление трансляции Discord без VPN ещё требуют проверки.

## 2.8.0 · Windows · YouTube playback and portrait

- Reproduced a loaded page with the player stuck at zero when the provider-hosted video server was excluded. Checked all 32 TCP profiles against three media servers. No single profile worked on every address. Profile 6 repeatedly reached the local cache.
- Tested the public videos *Me at the zoo* and *Big Buck Bunny* in a separate, signed-out Yandex Browser 26.11.3.960 session. A temporary loopback CONNECT test harness bound test sockets to a physical Ethernet adapter and applied the engine’s profile 6 to those sockets. The VPN remained connected for the desktop. With an initially empty media list, both runs received HTTP 200 on `/videoplayback` after discovery. The first reached the end and the second advanced past 14 seconds. Neither needed a page reload in these two runs. Earlier runs with a low connection cap on the test harness were inconclusive.
- The harness exercises TCP, the media address filter and profile logic. It does not certify native browser QUIC, an existing signed-in session, every network or sustained HD playback. Some alternate CDN requests returned errors. The in-app check only expects HTTPS 204 from a media server and does not request the video.
- Offline checks cover invalid names, private IPs, missing or conflicting DNS, media target selection, ranking migration and photo persistence. Synthetic packets exercise the exact provider address, its neighbor, the wrong port and inbound traffic. Rendered both languages at minimum width with the default portrait and a pre-existing 384 × 384 PNG. File bytes and crop stayed unchanged.

## 2.7.0 · Windows · Discord auto selection

- The local single-file build passed 147 offline checks and 2,892 packet decisions. Tests cover a late truncated body, changed script bytes under the same name, unexpected MIME and API hosts, missing Hello or ACK, cancellation, rate limits, ranking migration, stale backups, latency variation and cooldowns.
- On one physical IPv4 connection, the new probe passed 25 of 25 checks across profiles 3, 10, 20, 23 and 25 on five endpoint pairs. These isolated checks used reserved sockets and the app's network filter restricted to those sockets. Profiles 16 and 18 failed the download despite a successful gateway ACK. No account data was sent. These results depend on the network.
- The Russian and English UI fixture detected the active VPN. A light success after a failed download kept the card unhealthy until a full pass. The Discord launcher found both addresses in the network fixture. The running desktop client was left open, so this test does not confirm sign-in, window rendering or voice.
- The macOS project built and its offline relay test passed on .NET. No new macOS package was produced for this Windows change.

## 2.6.1 · Windows · Discord startup and VPN pause

- Local single-file build passed 120 offline checks and 2,892 packet decisions. Cases include incomplete HTML, unexpected script URLs, address scope, delayed client startup, VPN reconnects and the resume delay.
- On one physical IPv4 connection, isolated probes to five Discord endpoints saw WebSocket upgrades on all five with profile 18. Two repeatedly cut off the page after HTTP 200 and also interrupted the script download. Profile 23 returned complete HTML, a 192,000-byte script sample and a gateway upgrade on all five. With the two failing addresses listed first, the picker found working addresses on both profiles. Results depend on network and time.
- A hidden Windows UI fixture detected an active Happ route and disabled the Discord launcher in both languages. Existing Discord and VPN sessions were left running. No end-to-end sign-in, client flag acceptance, audio playback or VPN reconnection was tested.

## 2.6.0 · Windows + macOS · Avatar

Both offline suites cover the default state, landscape JPEG and portrait PNG decoding, crop boundaries, zoom, square output, local reload, invalid inputs, replacement, corrupt saved files and restoring the original. The Mac UI smoke test also opens the editor in both languages. These checks use a temporary directory and bundled or generated fixtures.

## 2.5.0 · Windows · Antigravity

- `--offline` checks exact CONNECT targets, installed paths, Windows TCP owner matching, rejection of foreign processes and domains, a mismatched TLS name, a bidirectional TLS exchange with a local fixture, counters and shutdown.
- The local fixture has no Google credentials or external endpoints. Passing this test does not establish access to a model. A separate local Windows launcher test checked that a non-admin child received the proxy while its parent remained unchanged.
- Manual acceptance still requires an eligible account, an actual model reply, then closing Antigravity and verifying a normal launch. Do not share sign-in links or tokens in bug reports.

## 2.4.0 · macOS · Alternate addresses

- The offline suite includes a stalled first address, duplicate removal, cancellation of the losing connection, mixed public/private responses and all ten TLS plans. Native jobs check each bundle, UI and disk image.

## 2.4.1 · Windows · Numbered downloads

- The offline suite checks exact process selection for a numbered download, rejects extra process names and option injection, verifies the profile count with 32 unconfirmed attempts and checks the exported stage counters.
- **--check-scope** also asks the bundled engine to validate rules for EchiZAP.exe, EchiZAP (1).exe, EchiZAP (2).exe and a versioned copy.
- In an isolated local test a process called **EchiZAP (1).exe** connected to an IPv4 loopback listener. A read-only native rule restricted to that socket did not acknowledge the TLS ClientHello with the old process name. The matching numbered rule acknowledged it. Both connections delivered the ClientHello to the listener.
- This verifies process matching locally. It cannot establish network reachability on another PC. No additional application or destination is added to the service rules.

## 2.4.0 · Windows · App-only DNS over HTTPS

The offline suite includes 19 DNS checks for compressed names, CNAMEs, TTL, A and AAAA, malformed or unrelated records, private addresses, ranking, coalescing, caching, cancellation, cooldown, failover and failure with every provider offline.

- **--check-dns** measures three HTTPS providers and resolves five fixed service names. The local run returned IPv4 results for all five. Server choice varies by network and time.
- **--check-sites** on one snapshot found 0/74 matching control addresses and 0/24 for DNS and release servers. Eight shared addresses for www.googleapis.com also served youtubei.googleapis.com. Application and domain gates remain necessary.
- **--check-pool** found 40 candidates, tested eight and confirmed five. DC2 and DC4 both passed a fresh confirmation through the loopback relay. This command uses temporary storage. **--refresh-pool** writes the local pool only if public fallback is enabled. Saved nodes require fresh validation at startup.

The physical interface remained active alongside Happ. These checks do not establish end-to-end playback, actual chat delivery or behavior with the tunnel removed. Some individual YouTube profiles timed out. The live profile switch retained the same TCP connection and received HTTP 204 before and after the switch.

## 2.3.1 · Windows · Google and YouTube

68 offline checks and 2,892 synthetic driver decisions passed. The extra 309 cases cover 96 explicit IPv4/IPv6 addresses, adjacent addresses and DNS failure. The empty YouTube filter started successfully and a repeat lookup returned the same rule. A separate Windows provider test returned all eight current redirector addresses. The optional **--check-sites** command uses only fixed public DNS names and does not include dynamic cache entries.

One DNS snapshot had 0/63 candidate address results for 32 control names, 0/14 for DNS and release hosts, 82/82 for the target services and 9/42 for other Google names. The latter comprised eight www.googleapis.com addresses shared with youtubei.googleapis.com and one Analytics address. Counts can vary by resolver and time.

A 90-connection run used physical Ethernet-bound sockets, with the Happ tunnel left up for other apps. Each control host had six connections per state. Medians include TCP and authenticated TLS, excluding DNS, in milliseconds.

| Host | Engine off | 2.3.1 on |
| --- | ---: | ---: |
| www.google.com | 65 | 64 |
| accounts.google.com | 99 | 100 |
| www.gstatic.com | 82 | 90 |
| www.googleapis.com | 96 | 94 |
| www.avito.ru | 14 | 15 |
| www.avito.st | 102 | 100 |

All 18 YouTube, API and Googlevideo handshakes selected the YouTube profile. None of the 72 control handshakes selected a profile. One shared-IP control took 1,106 ms. Nine of the 18 YouTube connections exceeded one second. A separate Chromium HTTPS test used a test-only loopback transport to bind the upstream sockets to Ethernet. All eight sites returned HTTP responses. The web profile was selected for the three YouTube endpoints only. These tests do not establish zero overhead, sustained playback or full VPN-off operation.

**По-русски.** В тесте без расширения браузера поиск, аккаунты Google и статика прошли мимо фильтра. Общие адреса API по-прежнему могут попасть на первый этап проверки. На одном из шести подключений к стороннему API с включённым фильтром задержка превысила секунду. Туннель Happ оставался включён для других программ.

## 2.3.0 · Update checks and isolation

### Reproducible checks

| Test | What it covers |
| --- | --- |
| Windows **--offline** and Mac **--offline** | Stable release filtering, numeric versions, platform and CPU, GitHub origin and redirect limits, digest, body limits, cancellation, disabled automatic checks, six-hour schedule, double-click prevention and a release replaced after detection |
| **--check-update** | Live GitHub metadata only, no install. Windows writes update-check.log in its data folder. Mac prints the result. |
| **Checks/windows.ps1** | Builds two disposable, unprivileged WinExe fixtures. Rejects corrupt bytes, mismatched versions and downgrade. Simulates launch failure, verifies the restored EXE, then relaunches into the newer version, preserving pause, checking the portable copy and cleaning the backup. |
| **Mac/package.sh** on the matching architecture | Builds and checks the signed bundle and image. Mounts the DMG read-only, verifies the bundle, simulates a failed swap into a disposable location, then checks the real GUI startup handshake. The fixture never activates live services. |
| Windows **--check-scope** | 2,583 WinDivert decisions using the actual generated filters. Includes seven combinations of enabled services, inbound and outbound traffic, IPv4/IPv6, DNS, DNS over TLS, QUIC, discovery, generic STUN, segmented TLS and a second interface. The synthetic packets stay local. |
| Windows **--check-sites** | Opt-in resolution through the selected resolver for 65 fixed public hostnames and local evaluation of the resulting addresses. No URLs, DNS cache or browser history from the user are read. Only the diagnostic report is written locally. |
| Windows **--test**, **--verify-ui**, **--check-bridge** | Process and application filters, actual HTTP 204 before and after a profile change on a single TCP socket, both languages, offline update banner fixture, Telegram DC2/DC4 and media. These tests are separate from routine app checks. |
| Mac **--offline** | Both PAC files, domain boundaries, an out-of-scope CONNECT and a mismatched TLS name refused before dialing, plus ten local HTTPS transmission patterns. |

### Windows observations on one network

The in-app update check found the correct Windows and Mac releases. A separate download-only test of the official 2.2.1 asset verified 74,099,034 bytes against GitHub SHA-256. The packaged 2.3.0 EXE constructed its window and cancelled when the parent closed the pipe. The update fixtures use two local builds. The first public version with this updater still needs a manual installation.

The DNS test found zero candidate matches across 63 address results for 32 control names, including Avito, Ozon, Wildberries, Yandex, VK and Mail. DNS providers and GitHub had 0/14. For 16 service names, 82/82 were candidates. The 37/37 matches for nine other Google names illustrate why IP ranges cannot prove service identity. Counts include addresses shared by multiple names and can change by network.

Separate TLS connections to **youtubei.googleapis.com** and **www.googleapis.com** used the same IPv4 address. Only the former triggered the YouTube profile. Some strategies failed the API check even when the front page and CDN worked. A separate Chromium test using an empty profile caught a regression where a long ClientHello stalled. After handling continuation segments, Google, Google APIs, Avito, YouTube, YouTube API and Googlevideo all returned HTTP responses. The strategy marker appeared only for the last three. The browser test used HTTPS over TCP. QUIC coverage is synthetic.

Across 84 control connections to 14 names (three each with the engine off and on), the test process matched the browser rule. No web strategy was selected. TCP plus TLS medians in milliseconds, excluding DNS and page loading, were as follows.

| Host | Off | On |
| --- | ---: | ---: |
| www.avito.ru | 13 | 13 |
| www.avito.st | 13 | 13 |
| 00.img.avito.st | 12 | 13 |
| www.ozon.ru | 32 | 31 |
| www.wildberries.ru | 17 | 12 |
| ya.ru | 18 | 18 |
| vk.com | 36 | 36 |
| mail.ru | 13 | 13 |

In a separate 120-connection comparison on the physical adapter with Happ running, Avito medians were 13 ms off and 14 ms on. Other Google sites still showed variable TCP setup time, including retransmission-sized delays. Even when no profile is applied, the driver can encounter connection setup and headerless outgoing fragments at shared addresses. This test does not establish zero overhead. The adapter-specific rule subsequently prevented profile selection for all three YouTube checks via Happ and retained it for all three via the physical interface.

These are connectivity tests. They do not measure a full Avito page, sustained video throughput, voice audibility, or performance on another provider. The four live Telegram bootstrap checks succeeded. Individual fallback transports can still be unreachable. No user messages were sent.

### По-русски

Проверены откат и запуск новой версии на временных копиях, 2 583 решения сетевого фильтра, 65 имён через системный DNS и границы доменов на одном IP. Для Авито время TCP и TLS в первом сравнении составило 13 мс в обоих режимах. На общих адресах Google возможна задержка при установке соединения даже без применения профиля. Пакеты на отдельном интерфейсе Happ отфильтрованы. Реальная слышимость в голосовом канале и длительное воспроизведение видео требуют отдельной проверки.

## Windows 2.2.1 · Connection scope

- **--check-scope** generates the complete WinDivert filter with the bundled winws2 dry run and evaluates it on synthetic packets. All 798 decisions passed across seven enabled-service combinations, including inbound and outbound traffic, IPv4, IPv6, HTTPS, QUIC, Discord voice setup and disabled services. No synthetic packet is transmitted.
- **--offline** covers the eight combinations including all services disabled. **--test** includes the real filter checks, a profile switch with an existing HTTP connection, and independent probes. The same TCP socket returned HTTP 204 before and after the switch. **--verify-ui** kept the engine process and profile selection during language changes.
- **--check-bridge** returned 4/4 replies through the local Telegram relay for ordinary and media routes to DC2 and DC4.

### Live comparison

The test held the destination address and the physical IPv4 adapter fixed for each host. It used fresh authenticated TLS connections with no page requests, cookies or account data. Four connections per state per host, 60 in total. The order was off, 2.2.0, 2.2.1, 2.2.1, 2.2.0, off. Results are medians in milliseconds, including TCP and TLS, excluding DNS and page loading.

| Host | Off | 2.2.0 | 2.2.1 |
| --- | ---: | ---: | ---: |
| www.avito.ru | 12 | 526 | 11.5 |
| www.avito.st | 101.5 | 621.5 | 99 |
| www.ozon.ru | 29.5 | 1039.5 | 28 |
| ya.ru | 15 | 1026 | 14 |
| www.wildberries.ru | 12.5 | 1022 | 10.5 |

These figures describe one network. A separate automated request to the Avito homepage received HTTP 429 even with the engine stopped, so this test does not establish full page load time. Some YouTube profiles timed out. A live voice call was outside this test.

**По-русски.** На одной сети сравнили 60 соединений, по четыре на каждый сайт в каждом режиме. В таблице приведена медиана установки TCP и TLS в миллисекундах. С исправлением время вернулось к уровню с выключенным движком. Это проверка соединения, полная загрузка страницы не измерялась. Отдельная автоматическая проверка главной Авито получила HTTP 429 даже при выключенном движке.

## 2.2.0 verification

Results below are a snapshot of one Windows network. Happ was detected during the UI check. Probes use a physical IPv4 interface. This is not a controlled test with every VPN disabled. No personal Telegram login, Discord voice conversation or YouTube playback was used.

### Windows x64

| Check | Result |
| --- | --- |
| --offline | 29 assertions passed, including upgrade defaults, unchanged portrait bytes, pool validation, retention, ZIP schema, route races and a byte-for-byte 32 MiB loopback transfer |
| --test | 28 assertions passed. The same TCP socket returned HTTP 204 before and after the switch. A new connection selected profile 15 instead of 4. |
| --check-startup | 2 checks passed. Temporary disabled task validated and removed, original state preserved. |
| --verify-ui | RU and EN rendered, same engine process and profile selection after language change |
| --bench | 32 profiles per service, 23 successful Discord pairs, 12 successful YouTube pairs, same engine PID throughout |
| --recheck | 8 profiles tested again for both services |
| --check-bridge | 4/4 local relay requests and 6/14 individual route checks passed. WebSocket via the shared address worked, DNS WebSocket and direct TCP failed on this network. |
| --check-pool | 39 parsed nodes, 8 tested, 4 accepted. Restart required revalidation. Both DC2 and DC4 answered via the temporary local bridge forced through a public proxy. |
| --diagnose | 20/20 direct WebSocket replies, median 698 ms, maximum 3180 ms. The slowest sample included 2263 ms for TLS. |

Profiles are alternatives. Availability varies by host, network and time. The nine UDP profiles have logic tests for stalls, packet loss, silence and switching. Live voice reception still needs a call.

The retention test advances a synthetic clock beyond ten days. The export test checks corrupt input, bounded parallel writes and a 24-hour cutoff. Only the summary and event CSV are included. Development logs are separate and may contain local details. Share the ZIP from **Save logs** only.

Run the switches separately. Close the ordinary instance and competing winws2 processes before engine tests. The benchmark changes local rankings and contacts the services. Avoid running it during a call. The pool test contacts third-party proxies even if the ordinary fallback setting is off.

## macOS preview

The portable test suite covers local Telegram, log export, allowed hosts, PAC delivery, rejected CONNECT requests, route changes and a complete HTTPS exchange through each plan using a loopback test server. The packaging workflow runs the tests and renders both languages inside the application bundle on Apple Silicon and Intel before release. See the [macOS jobs](https://github.com/kilerx4/EchiZAP/actions/workflows/mac.yml) for actual run status.

The [native macOS 26 workflow](https://github.com/kilerx4/EchiZAP/actions/runs/51116277833) passed on Apple Silicon and Intel for the same source revision as the Mac release. Both runners opened the UI, ran the offline suite and reported responses from Discord, YouTube and Telegram. The service checks used the runners’ own networks. They do not measure performance in Russia.

On the Windows test network, the portable Mac relay timed out against Discord and YouTube with all ten patterns, including after replacing four that had compatibility issues with the Windows TLS server. The Windows Zapret2 engine uses a different approach and its results are listed above. Voice UDP on Mac stays direct. The macOS version is a preview.

### How to check your own connection

1. Note the service, local time, whether a VPN is active and the profile shown.
2. On Discord, check the incoming audio of a speaking participant separately from the stream and your microphone. On YouTube, play a video and seek forward. On Telegram, open a chat and download media.
3. If an issue occurs, use **Save logs** and send the resulting desktop ZIP to avgrain privately. Keep account information, proxy links and diagnostic files out of public issues.

## Итоги

В Windows выполнены 59 проверок, отдельно проверены окно, два языка, 32 профиля для каждого HTTPS-сервиса и маршруты Telegram. Проверка через публичный резерв прошла для DC2 и DC4. Реальный звонок Discord без VPN, длительный просмотр видео и работа у другого провайдера требуют отдельных проверок. Версия macOS предварительная. На двух машинах GitHub с macOS 26 сервисы ответили. В этой сети при отдельной проверке сетевого модуля Mac под Windows все десять вариантов для Discord и YouTube завершились по тайм-ауту. Голосовой UDP на Mac идёт напрямую.
