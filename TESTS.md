# EchiZAP verification

[English setup](README.md) · [Инструкция на русском](README.ru.md) · [CI runs](https://github.com/kilerx4/EchiZAP/actions)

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
