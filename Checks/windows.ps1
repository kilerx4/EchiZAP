$ErrorActionPreference = 'Stop'
$root = Join-Path ([System.IO.Path]::GetTempPath()) ("EchiZAP-check-"+[guid]::NewGuid().ToString('N'))
foreach ($version in '2.2.1','2.3.0') {
  dotnet publish "$PSScriptRoot/UpdateKit.csproj" -c Release -r win-x64 "-p:Version=$version" -o "$root/$version" -v:q
  if ($LASTEXITCODE) { throw 'Fixture build failed' }
}
$dir = "$root/2.2.1"
Copy-Item -LiteralPath "$root/2.3.0/EchiZAP.exe" -Destination "$dir/next.bin"
$process = Start-Process -FilePath "$dir/EchiZAP.exe" -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(55000) -or $process.ExitCode) {
  if (Test-Path "$dir/failure.txt") { Get-Content "$dir/failure.txt" }
  throw "Update fixture failed at $dir"
}
for ($i=0; $i -lt 50; $i++) {
  if ((Test-Path "$dir/resumed") -and !(Get-ChildItem -LiteralPath $dir -Force -Filter '*.previous')) { break }
  Start-Sleep -Milliseconds 200
}
if (!(Test-Path "$dir/rollback-ok") -or (Get-Content "$dir/resumed" -Raw) -ne '2.3.0' -or
   (Get-ChildItem -LiteralPath $dir -Force | Where-Object { $_.Extension -in '.part','.previous' })) {
  throw "Incomplete handoff at $dir"
}
"OK Windows update, hash and version mismatch, downgrade, rollback, relaunch, pause and cleanup"
# No persistent fixture. Only files of the explicitly created, private test tree.
$full = [System.IO.Path]::GetFullPath($root)
$parent = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd('\')
if ((Split-Path $full -Parent) -eq $parent -and (Split-Path $full -Leaf) -match '^EchiZAP-check-[a-f0-9]{32}$') {
  for ($i=0; $i -lt 10; $i++) {
    try { Remove-Item -LiteralPath $full -Force -Recurse -ErrorAction Stop; break }
    catch { Start-Sleep -Milliseconds 300 }
  }
}
