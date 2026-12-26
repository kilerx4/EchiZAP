# Compare two UDP paths on Windows

[Русская инструкция](README.md)

Run these commands from the repository root in PowerShell 7. The script runs separately from EchiZAP. The default check verifies the STUN message parser offline.

~~~powershell
pwsh -NoProfile -File .\Checks\UdpPath\Test-UdpPath.ps1
~~~

For a live comparison, add `-Live`.

~~~powershell
pwsh -NoProfile -File .\Checks\UdpPath\Test-UdpPath.ps1 -Live
~~~

The script resolves `stun.cloudflare.com` once through Windows DNS. It sends three STUN Binding requests to the same IPv4 address on UDP port 3478 through each path, waiting up to two seconds per reply. One socket uses the physical adapter with the lowest combined default route and interface metrics. Windows chooses the other path. The physical request can leave the VPN and expose the connection's public IP to Cloudflare.

* Check `windowsRouteStable` and both `sourceMatchesRoute` values before interpreting the results. A change of route or source during the test makes the comparison unreliable.
* When `sameAsChosenPhysical` is true the two sockets use the same interface. A `non-physical` route by itself does not identify a particular VPN.
* `replies` counts responses from the connected endpoint with valid headers, address attributes, transaction ID and, when present, FINGERPRINT.

The results describe a single STUN server. Discord voice and streaming use different servers and protocols. Even six replies cannot confirm that a call works. The script keeps Windows settings intact and does not start Discord, EchiZAP or a driver. Its text output omits addresses, adapter names and transaction IDs.
