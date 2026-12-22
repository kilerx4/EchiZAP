# EchiZAP 2.1.0 · Windows x64

[Download the Windows executable](https://github.com/kilerx4/EchiZAP/releases/latest/download/EchiZAP.exe) · [Русский](README.md)

EchiZAP runs local Zapret2 rules for Discord and YouTube and a loopback MTProto proxy for Telegram Desktop. The Windows 10/11 x64 release includes .NET Desktop and the networking engine.

1. Keep the filename EchiZAP.exe so the test process matches its filter. Close other winws2 instances first. Run the file as administrator for WinDivert. The executable is unsigned. Only download it from a trusted source.
2. Select EN in the header and leave each service on Auto. The language switch keeps current connections open. Closing the window minimizes the app to the tray. Choose Stop and exit to shut it down.
3. Click Connect Telegram, verify the displayed address on 127.0.0.1 and accept it in Telegram Desktop. Each Windows user has a separate local secret. Never share that link. Disable this proxy in Telegram when EchiZAP is stopped. Use Settings to enable optional startup at sign-in. This creates a scheduled task for the current Windows user with administrator privileges and a protected copy of the app in Program Files. Disable startup in Settings before uninstalling. Settings also control tray startup, notifications, lower probe frequency and Telegram diagnostics.
4. Open Rankings and history to inspect a rolling 24-hour history. The user interface shows fresh connection times, including TLS. Service checks use a physical IPv4 adapter with system DNS. The VPN indicator samples five Windows IPv4 routes. VPN detection is heuristic and cannot see all app-specific proxies.

The 32 HTTPS profiles include a direct control. A profile change applies to new connections. The 9 voice profiles depend on actual Discord activity and local WebRTC logs. A stalled voice session may require rejoining. No audio is recorded. YouTube tests check a service endpoint and a CDN TLS response. Traffic counters do not measure video quality.

Telegram routing covers DC2 and DC4, including media addresses. Calls and other data centers may behave differently. Standby WebSockets expire after 14 seconds. A slow connection can trigger staggered attempts. Only the selected transport carries client data.

Settings and logs are under %LOCALAPPDATA%\EchiZAP. The local secret is protected with Windows DPAPI. The engine and third-party notices are unpacked under %ProgramFiles%\EchiZAP\engine-210. No Windows service or global proxy is installed. Do not share the settings directory.

Build on Windows with .NET 8 SDK using "dotnet publish -c Release -r win-x64 --self-contained true". Run "EchiZAP.exe --offline" for local tests. The --latency, --diagnose and --check-bridge switches contact Telegram servers without signing into an account. The --test, --bench, --recheck and --verify-ui switches are for development with the normal instance closed. See [component notices](Notices/) and the [main documentation](README.md).
