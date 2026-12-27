# EchiZAP

**[What’s new](CHANGELOG.md) · [Update](#in-app-updates) · [English guide](#windows) · [Русская инструкция](README.ru.md) · [Test results](TESTS.md)**

Maintained by **avgrain** · English and Russian UI

EchiZAP checks Discord, YouTube and Telegram Desktop independently and picks a connection method for each service. It runs locally. No VPN subscription is required. Public Telegram proxies are optional and off by default.

| Platform | Download | What it handles |
| --- | --- | --- |
| Windows 10 or 11 x64 | [EchiZAP.exe](https://github.com/kilerx4/EchiZAP/releases/download/v2.8.4/EchiZAP.exe) | Zapret2, Discord voice profiles, YouTube, local Telegram relay, experimental Antigravity launcher |
| macOS 13+ on Apple Silicon | [Mac preview · arm64](https://github.com/kilerx4/EchiZAP/releases/tag/mac-v2.6.0) | Local HTTPS relay for launched apps and Telegram Desktop |
| macOS 13+ on Intel | [Mac preview · x64](https://github.com/kilerx4/EchiZAP/releases/tag/mac-v2.6.0) | Same features as the Apple Silicon build |

## Windows 2.8.4

[Download the Windows x64 EXE](https://github.com/kilerx4/EchiZAP/releases/download/v2.8.4/EchiZAP.exe) · [Release notes](releases/v2.8.4.md) · [Test results](TESTS.md)

This release is available through the Windows updater. Use the update button at the bottom of the window and confirm installation. Your preferences and photo are stored separately.

* **YouTube** compares alternatives after two separate TCP connections to the same media server each receive only 0–3 large packets. Pausing an existing video alone does nothing. New progress cancels the comparison. A trial lasts 25 seconds and applies only to new connections to the same name and IP. A data burst confirms the route.
* **Discord** checks repeated UDP discovery requests during channel changes. If a join ends after three distinct requests and the engine confirms different retries with no observed response, Auto can prepare a different profile for the next join. Cancelling leaves the score unchanged. A quick exit or a stream failure alone cannot trigger the switch.
* **Diagnostics** show join attempts, route failures, individual media probes and transfers on temporary profiles. The summary distinguishes evicted, damaged and unwritten records.

### If video stops when YouTube changes servers

1. Open Settings, enable **Find YouTube video servers in Yandex Browser** and save. This option is off by default.
2. Select **Auto** for YouTube. If a VPN is active, EchiZAP pauses. Allow it to resume once you have disconnected the VPN as usual.
3. Play a video in a regular tab. If the player has already stopped retrying, reload the page once. You can keep using normal links.

Yandex Browser sometimes picks a media server missing from both caches. EchiZAP can read the server name (SNI) at the start of a new TLS connection over IPv4 TCP. It checks the Yandex executable path, process, physical interface, addresses and ports. Other Google service names may be visible during this check. EchiZAP discards them. It keeps a short list of YouTube media names and addresses in memory for up to 90 seconds after the last observation. Names stay out of settings and diagnostics. The option requires no extension or changes to your browser profile, system proxy or DNS.

The first connection can time out. After validating the name, EchiZAP prepares a rule for the next attempt. Auto can run small HTTPS checks against that same server. Reducing background traffic disables warm-ups and limits recovery to one check every two minutes. Encrypted names, QUIC-only traffic and existing sessions can escape detection. **Data received** reports a burst of packets. Only the player can confirm that frames advanced.

### Other changes

* **YouTube** selects page and video profiles separately. Each server name and address has its own video profile. A late timeout cannot overwrite a confirmed transfer on a newer attempt.
* **Discord** distinguishes calls from streams during rapid channel changes. Each discovery retry can try a new method on its own flow. A failed stream no longer changes the voice profile for the next call. Manual UDP choices stay fixed. [Compare UDP paths](Checks/UdpPath/README.en.md) with a VPN running.
* **Telegram** starts alternative media connections sooner and checks the first response. A slow media data center no longer changes the preference for unrelated chat connections.
* **Antigravity** offers experimental SmartDNS for one Windows launch. It is off by default. Account and regional restrictions still apply. [Launch instructions](#antigravity-for-windows)

## Changes in Windows 2.8.1

In **Auto**, EchiZAP handles YouTube media servers separately from page requests in regular tabs. The initial media profile is 28. Reopen the video after starting EchiZAP. If playback stays at 0:00, try **Play link** in a separate Yandex Browser window. Some videos disallow embedding.

EchiZAP looks for Googlevideo hostnames in the default Yandex profile’s network cache. It does not need history or cookies. Connection diagnostics record the profile and transport without the video URL.

If Discord voice works but a stream reports no route, Auto can switch UDP profiles for the next attempt after the engine confirms it processed the discovery request. Manual choices are preserved.

The Windows build passed 186 offline checks and packet filter tests. In a separate signed-out Yandex player, three videos each advanced for 100 seconds at a reported 1080p. Regular-tab playback and live Discord stream recovery without a VPN still need confirmation.

## YouTube stuck at 0:00 on Windows

Use **Auto** and leave **Secure DNS for EchiZAP only** enabled. Start EchiZAP before opening the video. The page ranking starts with profile 6. The video profile is selected separately. If the page loads but the player stays at 0:00, click **Check** and look at the YouTube row. **Site only** means the video server has not been detected. After **Video server reachable** appears, retry the video. Existing connections may still be stalled. If the problem persists, use **Save logs**. EchiZAP does not read video URLs or change browser or Windows settings.

## Discord auto selection on Windows

Leave Discord on **Auto**. Click **Check** for a full check of the current profile. Open **Rankings and history → Discord · HTTPS** to see results. After updating, the Discord ranking starts over with profile 23. Manual choices, voice profiles and other service rankings are preserved.

EchiZAP downloads the app page and the entire main script from one address, checks the API response and waits for a gateway acknowledgement. Lightweight probes monitor reachability between full checks. They cannot raise a ranking or clear an interrupted download.

Auto compares success rates over the past day before considering latency and variation. A routine switch requires two consecutive full passes and at least 80% success across up to 12 recent confirmed checks. After repeated failures, one recent full pass can qualify a backup. Only new connections use the new profile.

A full check uses several megabytes. On a stable connection, active checks run about every 15 minutes or 45 minutes in quiet mode. Backup checks run separately. Failures trigger earlier checks. The script is never executed or saved to disk. These checks do not sign in or verify call audio.

## If Discord gets stuck on Starting on Windows

1. Quit Discord from the system tray. EchiZAP never closes it for you.
2. When using a direct connection, wait for EchiZAP to resume and finish its first check. Leave Discord on **Auto**.
3. Click **Launch Discord** below the service cards. EchiZAP tests the app page, the entire main JavaScript file, the API and the gateway. If no address passes, check Events.

This button supports the standard Discord Desktop installation. Only the new Discord process receives the selected addresses for that launch. The regular shortcut does not use them. Windows DNS, hosts and proxy settings stay unchanged. These tests cannot confirm sign-in or call audio.

When EchiZAP detects a VPN route, including a split tunnel, it pauses Zapret2 and the local Telegram relay. It resumes after at least eight seconds of stable direct routing. If Telegram uses the EchiZAP proxy, disable it in Telegram while using your VPN.

## Change your photo

Windows 2.8.0 shows the entire default portrait vertically in the circle. An existing photo keeps the original crop and zoom. Updating does not rewrite the saved picture.

Click the round portrait in the main window, then **Choose photo…**. Select a JPG or PNG up to 25 MB, 40 megapixels and 16,384 pixels per side. Drag to position, use the slider or scroll to zoom, then click **Save**. **Cancel** discards your edits. Choose **Restore Echidna → Save** to return to the original.

EchiZAP keeps a cropped 384 × 384 PNG locally. It does not keep the original file path, upload the photo or add it to diagnostic archives. The portrait persists across restarts and updates. You can move or delete the original after saving.

## Antigravity for Windows · Experimental

Off by default. Exit Antigravity completely. In EchiZAP, open **Settings → Launch Antigravity**. This starts one session of the standard per-user installation (`%LocalAppData%\Programs\Antigravity`). Keep EchiZAP running. When finished, quit Antigravity or click **Stop proxy** and restart Antigravity normally. Pausing, updating or exiting EchiZAP also ends the relay.

For the optional route, select **SmartDNS for Antigravity and Gemini APIs** and click **Launch Antigravity** in the same dialog. The selection applies to this session only. The app checks a [short list of exact API names](AntigravityRoutes.cs) using Pereval and MagicDNS from the [upstream network configuration](https://github.com/vezlin1/antigravity-bypass-russia/blob/1da2cbc8ecaaa18e2fabc49f15ed1e0081270c31/src/net/config.rs). These third parties can see your IP and API hostnames. The relay verifies the server certificate before handing off an encrypted connection. Google sign-in uses the normal direct relay path. The app leaves Windows DNS, NRPT, hosts and the editor installation intact.

Only the launched app receives the proxy settings. The local relay accepts HTTPS CONNECT from the installed app and its language server for [listed names](Antigravity.cs). Other destinations requested through the relay may fail. Connections through it use Ethernet or Wi-Fi directly, **outside your VPN**. Google can see your ISP address. A separate sign-in browser or components that ignore proxy settings may use a different route. System settings stay unchanged.

**TLS replies** count server handshakes. They do not prove sign-in, regional eligibility or a Gemini reply. The prototype reached Google but the account was refused by region. This feature does not change your account country. EchiZAP will cancel the launch if a limited user context is unavailable.

## In-app updates

**Upgrading from 2.2.x or earlier?** Download the current version once using the links above. Quit the old app and replace the EXE or the app bundle. Keep the existing data folder. Later versions can be installed from the app.

EchiZAP checks the [GitHub releases](https://github.com/kilerx4/EchiZAP/releases) shortly after launch and every six hours while open, including while paused. Disable automatic checks in Settings on Windows or in the Mac window. You can still **Check for updates** manually. On Windows this command is also in the tray menu.

**Update to …** downloads the selected version and restarts the app. Finish any calls first. You can cancel the download. The updater checks the platform, release tag, asset name, file size and GitHub SHA-256. It checks the Windows file version or the Mac bundle identity, version and ad-hoc signature. It asks the new process to construct its window before the old one releases its connections. A failed launch check triggers rollback. Settings and the paused state carry over.

The downloader trusts GitHub over HTTPS and the maintainers of this repository. A digest from GitHub checks the file against the release. It does not establish an independent publisher identity. Automatic checks send requests to GitHub without your logs, credentials or profile history. The app needs write access to its folder. On Mac, install in Applications or ~/Applications before updating. If a folder is read-only or launch is blocked, quit and use the download links above.

## Windows

1. Download the single executable from [Releases](https://github.com/kilerx4/EchiZAP/releases). The recommended name is **EchiZAP.exe**. Windows 2.4.1 also recognizes numbered browser downloads such as **EchiZAP (1).exe**. If an older build shows 0 checks passed, exit it from the tray, rename the file to EchiZAP.exe in a separate folder and reopen it. Check the SHA-256 digest in the release notes. The executable is unsigned.
2. Close other winws2 instances first. Run EchiZAP as administrator for the WinDivert driver. The .NET runtime and engine are included. No system proxy changes are needed.
3. Select **EN** at the top and leave each service on **Auto**. Wait for the first checks. Reopen an existing page or rejoin a voice channel if needed. Changing language keeps the current routes.
4. Follow [Telegram setup](#telegram-desktop). The tray icon keeps the relay running when you close the window. Double-click to reopen or choose **Stop and exit** to quit.
5. Use **Settings** for optional launch at Windows sign-in, tray startup, notifications, reduced background traffic and Telegram timing tests. Startup uses a scheduled task for the current Windows user with administrator privileges and a protected copy in Program Files. Starting a new release manually updates this copy.

### Secure DNS on Windows

Starting with 2.4.0, **Settings → Secure DNS for EchiZAP only** is on by default. It covers app probes, YouTube address discovery, Telegram proxy names, the public feed and GitHub update requests. The browser and Telegram Desktop keep their own DNS settings.

EchiZAP sends three example.com queries per provider over HTTPS through the physical adapter. The Windows version compares [Cloudflare](https://developers.cloudflare.com/1.1.1.1/encryption/dns-over-https/make-api-requests/) and [Quad9](https://docs.quad9.net/services/). It starts as soon as one answers, updates latency estimates on live requests and repeats the comparison on demand after five minutes. Settings show the current choice. The selected provider receives the queried name. Answers stay in memory for up to their TTL or two minutes, whichever is shorter.

When Secure DNS is enabled, EchiZAP reads only Googlevideo server names from the default Yandex Browser network cache if that file was updated in the last two hours. It does not use history, cookies or watch URLs. The driver may see the initial handshake on a shared IP. The YouTube strategy requires a matching domain.

Failed requests retry with other encrypted resolvers. If none are available, new lookups fail until recovery. Turn the option off and save to use Windows DNS. Run **EchiZAP.exe --check-dns** with secure DNS enabled to write timings and fixed service checks to %LOCALAPPDATA%\EchiZAP\dns-test.log.

### Which traffic is handled?

Windows keeps up to **640 exact YouTube IPs**. It checks 17 site names about once a minute and reads current YouTube DNS entries about every four seconds. With encrypted DNS on, it works through up to 512 media names in the Yandex cache in batches. Two distinct names and addresses in a group can trigger lookups of additional names from the same group. Every candidate needs its own DNS answer. An ISP cache outside Google needs agreement between Cloudflare and Quad9 for a browser hint, or between Windows and EchiZAP DNS for a current Windows cache entry. Disabling Secure DNS disables the ISP exception.

You may see several winws2 processes. EchiZAP uses groups of up to 160 IPs to stay within the driver’s filter size limit. Addresses learned through the optional Yandex check use a separate TCP rule with a process and connection check. A YouTube refresh leaves an unchanged Discord and Telegram worker running. No ISP subnets or general-purpose IP lists are imported. If no addresses are available, YouTube processing waits for discovery.

For Discord, EchiZAP checks the two encrypted DNS providers for up to 24 extra HTTPS addresses for Discord media and uploads. The voice server is assigned during the call. The UDP filter checks the Discovery packet format and port, then the engine checks the Discord process. The port field in a request can be zero or nonzero. EchiZAP never changes the audio or screen-sharing payload.

The Windows driver first checks the selected Ethernet or Wi-Fi interface, enabled services’ networks, direction, ports and packet types. Other interfaces, including a separate Happ tunnel, are excluded. If the physical adapter disappears, filtering stops. The active filter excludes incoming downloads, ordinary ACKs, DNS ports, standard encrypted TLS record headers and generic STUN. Discord voice setup uses a separate discovery signature. Switching a service off removes its network and engine rules. Changing a strategy keeps the engine running.

On Windows a separate read-only counter can watch a confirmed browser connection for up to 5.2 seconds. It matches the physical adapter, local and remote addresses, ports and transport, then counts up to 32 incoming packets with at least 1 KiB of payload. The counter reads one byte of the IP header. Reports contain counts and profile numbers. They omit hostnames, addresses, video links and packet contents.

Rechecks require distinct ports and the same profile within 20 seconds. A burst protects the route for 10 seconds. After a short pair, EchiZAP waits another 1.3 seconds for progress before testing the current profile and up to two alternatives. Repeated problems advance to the next pair. Auto allows one comparison per destination and up to four total per 45 seconds. A small HTTPS 204 response alone cannot establish playback.

The Windows browser uses its normal profile. There is no system PAC, DNS override, hosts edit or global proxy. A shared IP can serve both YouTube and other Google sites. The driver may see connection setup and outgoing segments without their own TLS header. The engine requires an allowed process and a matching domain before it applies a web strategy. A missing or unrelated name passes unchanged. The lists are [Discord](Engine/hosts.txt), [YouTube](Engine/youtube.txt) and [Telegram web](Engine/tgweb.txt). The native Telegram rule also requires Telegram.exe, a [Telegram address](Engine/telegram.txt) and a matching transport. The local Telegram relay handles Telegram traffic only.

To inspect the boundary, run **EchiZAP.exe --check-sites** on Windows. The command resolves a fixed list of public names with the selected resolver, then evaluates sample packets locally using the bundled WinDivert filter. See %LOCALAPPDATA%\EchiZAP\sites-test.log. A candidate address alone does not mean a profile was applied. This diagnostic is opt-in. The app does not read your browsing history.

### How to read the results

**Rankings and history** shows the last 24 hours. The engine can test 32 HTTPS profiles per service and track nine Discord UDP profiles during actual calls. Checks use separate sockets. Unconfirmed probes stay out of scoring. Auto weighs recent latency, failures, variability and sample count. Manual HTTPS choices remain fixed.

The displayed time uses the slowest new connection, including TLS and the service response. For a full Discord check, Download includes the page, main script and API. ACK includes the WebSocket handshake and the heartbeat exchange. YouTube checks its 204 endpoint, API host and Googlevideo. The card shows the slower of the first two alongside the CDN result. Until a media address is known, the app checks the redirector and shows Site only. Only measurements including a media node contribute to the persistent YouTube ranking. These checks cannot prove voice playback or sustained video throughput. Voice feedback depends on available Discord statistics. The VPN indicator samples seven Windows IPv4 routes and may miss per-app proxies. Service probes use a physical IPv4 adapter and the selected app resolver.

Switches apply to new connections. Working connections keep their previous route. Network outages, a process restart or a broken stream can still require reconnection.

## macOS

1. Choose **osx-arm64** for Apple Silicon or **osx-x64** for Intel. Verify the SHA-256 digest, open the disk image and drag EchiZAP to **Applications**. Launch the copy in Applications. The app is ad-hoc signed and has no Apple notarization. Review [Apple’s guidance](https://support.apple.com/102445) if macOS blocks it.
2. Quit Discord completely with Command-Q. Click **Open** on the Discord card to launch it with a local proxy configuration. Use **Open** on YouTube to launch a separate profile in Chrome, Brave, Edge or Chromium. Install one of those browsers first. Safari and apps that ignore launch arguments are outside this flow.
3. Leave **Auto** enabled. A loopback proxy on port 17843 accepts HTTPS CONNECT for listed Discord and YouTube hosts. The client handles TLS. The proxy uses ten transmission patterns and tests alternatives separately. Separate PAC rules are used for each launched app. CONNECT and the TLS name must agree before the relay opens an upstream connection. Other hosts use the normal connection. Discord voice UDP stays direct. This preview does not run WinDivert. Network filtering varies by provider. A successful probe alone cannot verify app traffic.
4. Follow the Telegram instructions below. Minimize the window to keep the app running. For automatic startup, add EchiZAP to Login Items in macOS System Settings.

## Telegram Desktop

Click **Connect Telegram** on Windows or **Connect** on Mac. Confirm the local address **127.0.0.1** in Telegram Desktop. If nothing opens, check the installed client and its tg:// link handler. Never share the proxy link. Open a chat and download media to verify real traffic. A reachable data center cannot confirm delivery of a particular message. Calls and all media servers are outside the coverage of the checks.

When EchiZAP stops, disable its local proxy in Telegram under Settings → Advanced → Connection type. The exact menu name varies by version.

### Optional public fallback

Enable **@ProxyMTProto** in Settings on Windows with Telegram on Auto, or on the Mac dashboard. Third-party operators can see your IP and connection times, including during tests. They are independent of this project. Leave the option off to avoid contacting them.

EchiZAP reads the [public feed](https://t.me/s/ProxyMTProto) about once an hour. It checks a rotating batch about every 15 minutes with at most two nodes in parallel. Each node needs an actual Telegram bootstrap reply for DC2 or DC4. No account login is used. A direct connection gets a head start. Only the winning transport receives client data.

Failed nodes leave rotation. A success resets the failure counter. Removal requires more than ten days of observed failures. Offline periods and gaps over six hours do not advance the count. Up to 64 previously verified entries are cached. They must pass a new check after restart. Disabling the option stops new selections. Restart the local relay to end existing sessions immediately.

## Send a diagnostic report

1. Reproduce the issue while EchiZAP is running.
2. Click **Save logs**. Windows also has this command in the tray menu.
3. Send **avgrain** the **EchiZAP-logs-…zip** file on your desktop and describe the time, the service and what went wrong.

The ZIP contains a summary and a CSV of up to 24 hours of UTC events. The export accepts predefined event codes, timestamps and numeric measurements. It excludes message content, audio, IP addresses, account names, proxy links and secrets. Nothing is uploaded automatically. Background logging is enabled by default. Turning it off stops new events. Older records can remain until rotation. Share only the exported ZIP.

Windows 2.8.4 keeps up to 1 MiB per UTC hour. A rolling day can span 25 hourly files including the two partial hours. Frequent background samples are evicted first under pressure. Records lost in earlier versions cannot be recovered.

## Storage and removal

Keep your data directory private. Windows uses %LOCALAPPDATA%\EchiZAP with DPAPI for relay credentials and %ProgramFiles%\EchiZAP\engine-231 for engine files. Mac stores data in ~/Library/Application Support/EchiZAP with owner-only permissions for key files. The browser profile there may contain browsing data.

Before uninstalling, disable startup and the local Telegram proxy. Close apps launched through EchiZAP, quit EchiZAP and remove its files. Back up any browser profile data you need.

## Build and test

Use the .NET 8 SDK. On Windows run `dotnet publish EchiZAP.csproj -c Release -r win-x64 --self-contained true`. On macOS run `bash Mac/package.sh osx-arm64` or `bash Mac/package.sh osx-x64` from the repository root.

[Verification and limitations](TESTS.md) · [Third-party notices](Notices/) · [Zapret2](https://github.com/bol-van/zapret2) · [Flowseal](https://github.com/Flowseal/zapret-discord-youtube) · [WTelegramClient](https://github.com/wiz0u/WTelegramClient) · [MTProto transports](https://core.telegram.org/mtproto/mtproto-transports) · [Avalonia](https://github.com/AvaloniaUI/Avalonia)
