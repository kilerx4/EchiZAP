# EchiZAP

**[What’s new](CHANGELOG.md) · [English guide](#windows) · [Русская инструкция](README.ru.md) · [Test results](TESTS.md)**

Maintained by **avgrain** · English and Russian UI

EchiZAP checks Discord, YouTube and Telegram Desktop independently and picks a connection method for each service. It runs locally. No VPN subscription is required. Public Telegram proxies are optional and off by default.

| Platform | Download | What it handles |
| --- | --- | --- |
| Windows 10 or 11 x64 | [EchiZAP.exe](https://github.com/kilerx4/EchiZAP/releases/download/v2.2.1/EchiZAP.exe) | Zapret2, Discord voice profiles, YouTube, local Telegram relay |
| macOS 13+ on Apple Silicon | [Mac preview · arm64](https://github.com/kilerx4/EchiZAP/releases/tag/mac-v2.2.0) | Local HTTPS relay for launched apps and Telegram Desktop |
| macOS 13+ on Intel | [Mac preview · x64](https://github.com/kilerx4/EchiZAP/releases/tag/mac-v2.2.0) | Same features as the Apple Silicon build |

## Windows

1. Download the single executable from [Releases](https://github.com/kilerx4/EchiZAP/releases). Keep the filename **EchiZAP.exe** because the rules match the test process by name. Check the SHA-256 digest in the release notes. The executable is unsigned.
2. Close other winws2 instances first. Run EchiZAP as administrator for the WinDivert driver. The .NET runtime and engine are included. No system proxy changes are needed.
3. Select **EN** at the top and leave each service on **Auto**. Wait for the first checks. Reopen an existing page or rejoin a voice channel if needed. Changing language keeps the current routes.
4. Follow [Telegram setup](#telegram-desktop). The tray icon keeps the relay running when you close the window. Double-click to reopen or choose **Stop and exit** to quit.
5. Use **Settings** for optional launch at Windows sign-in, tray startup, notifications, reduced background traffic and Telegram timing tests. Startup uses a scheduled task for the current Windows user with administrator privileges and a protected copy in Program Files. Starting a new release manually updates this copy.

### Which traffic is handled?

Starting with Windows 2.2.1 the driver first checks the active services’ network ranges and ports. The process and host rules still apply inside the engine. Discord voice discovery and STUN use separate UDP rules. Other networks skip the driver’s interception path. This avoids delays on unrelated sites such as Avito.

Shared CDN addresses can serve unrelated hosts too. A new endpoint outside the bundled address ranges goes directly to the network. A service enable or disable action rebuilds the capture filter. Automatic strategy changes within the same selection keep the engine running.

### How to read the results

**Rankings and history** shows the last 24 hours. The engine can test 32 HTTPS profiles per service and track nine Discord UDP profiles during actual calls. Checks use separate sockets. Unconfirmed probes stay out of scoring. Auto weighs recent latency, failures, variability and sample count. Manual HTTPS choices remain fixed.

The displayed time is the slower of two fresh connections, including TLS and the service response. Discord checks the API and WebSocket gateway. YouTube checks a 204 endpoint and a Googlevideo TLS endpoint. These checks cannot prove voice playback or sustained video throughput. Voice feedback depends on available Discord statistics. The VPN indicator samples five Windows IPv4 routes and may miss per-app proxies. Service probes use a physical IPv4 adapter with system DNS.

Switches apply to new connections. Working connections keep their previous route. Network outages, a process restart or a broken stream can still require reconnection.

## macOS

1. Choose **osx-arm64** for Apple Silicon or **osx-x64** for Intel. Verify the SHA-256 digest, open the disk image and drag EchiZAP to **Applications**. Launch the copy in Applications. The app is ad-hoc signed and has no Apple notarization. Review [Apple’s guidance](https://support.apple.com/102445) if macOS blocks it.
2. Quit Discord completely with Command-Q. Click **Open** on the Discord card to launch it with a local proxy configuration. Use **Open** on YouTube to launch a separate profile in Chrome, Brave, Edge or Chromium. Install one of those browsers first. Safari and apps that ignore launch arguments are outside this flow.
3. Leave **Auto** enabled. A loopback proxy on port 17843 accepts HTTPS CONNECT for listed Discord and YouTube hosts. The client handles TLS. The proxy uses ten transmission patterns and tests alternatives separately. Other hosts use the normal connection. Discord voice UDP stays direct. This preview does not run WinDivert. Network filtering varies by provider. A successful probe alone cannot verify app traffic.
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

## Updates and removal

Quit the old app and replace it with the new release. Keep your data directory private. Windows uses %LOCALAPPDATA%\EchiZAP with DPAPI for relay credentials and %ProgramFiles%\EchiZAP\engine-210 for engine files. Mac stores data in ~/Library/Application Support/EchiZAP with owner-only permissions for key files. The browser profile there may contain browsing data.

Before uninstalling, disable startup and the local Telegram proxy. Close apps launched through EchiZAP, quit EchiZAP and remove its files. Back up any browser profile data you need.

## Build and test

Use the .NET 8 SDK. On Windows run `dotnet publish EchiZAP.csproj -c Release -r win-x64 --self-contained true`. On macOS run `bash Mac/package.sh osx-arm64` or `bash Mac/package.sh osx-x64` from the repository root.

[Verification and limitations](TESTS.md) · [Third-party notices](Notices/) · [Zapret2](https://github.com/bol-van/zapret2) · [Flowseal](https://github.com/Flowseal/zapret-discord-youtube) · [WTelegramClient](https://github.com/wiz0u/WTelegramClient) · [MTProto transports](https://core.telegram.org/mtproto/mtproto-transports) · [Avalonia](https://github.com/AvaloniaUI/Avalonia)
