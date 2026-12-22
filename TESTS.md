# EchiZAP 2.2.0 verification

[English setup](README.md) · [Инструкция на русском](README.ru.md) · [CI runs](https://github.com/kilerx4/EchiZAP/actions)

Results below are a snapshot of one Windows network. Happ was detected during the UI check. Probes use a physical IPv4 interface. This is not a controlled test with every VPN disabled. No personal Telegram login, Discord voice conversation or YouTube playback was used.

## Windows x64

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
