# Windows, PowerShell 7. Offline unless -Live is specified.
[CmdletBinding()]
param([switch]$Live)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$WarningPreference='SilentlyContinue'

function Read-StunU16([byte[]]$Data,[int]$Offset) {
    return 256*[int]$Data[$Offset]+$Data[$Offset+1]
}
function Test-StunFingerprint([byte[]]$Data,[int]$End) {
    # RFC 8489 FINGERPRINT, including the final length in the message header.
    [uint32]$crc=[uint32]::MaxValue
    for($i=0;$i -lt $End;$i++){
        $crc=$crc -bxor $Data[$i]
        for($bit=0;$bit -lt 8;$bit++){
            if($crc -band 1){ $crc=($crc -shr 1) -bxor [uint32]3988292384 }
            else{ $crc=$crc -shr 1 }
        }
    }
    $crc=$crc -bxor [uint32]::MaxValue -bxor 0x5354554e
    for($i=0;$i -lt 4;$i++){
        if((($crc -shr (24-8*$i)) -band 255) -ne $Data[$End+4+$i]){return $false}
    }
    return $true
}
function Test-BindingReply([byte[]]$Request,[byte[]]$Data,[int]$Count) {
    if($Count -lt 32 -or $Count -gt $Data.Length -or $Count%4 -or
       (Read-StunU16 $Data 0) -ne 0x101 -or (Read-StunU16 $Data 2) -ne $Count-20){return $false}
    for($i=4;$i -lt 20;$i++){if($Request[$i] -ne $Data[$i]){return $false}}
    $mapped=$false
    for($offset=20;$offset -lt $Count;){
        $kind=Read-StunU16 $Data $offset
        $length=Read-StunU16 $Data ($offset+2)
        $next=$offset+4+(($length+3) -band -4)
        if($next -gt $Count){return $false}
        if($kind -eq 0x20){
            # Exactly one IPv4 XOR-MAPPED-ADDRESS with a nonzero port.
            if($mapped -or $length -ne 8 -or (Read-StunU16 $Data ($offset+4)) -ne 1 -or
               (Read-StunU16 $Data ($offset+6)) -eq 0x2112){return $false}
            $mapped=$true
        }elseif($kind -eq 0x8028){
            if($length -ne 4 -or $next -ne $Count -or !(Test-StunFingerprint $Data $offset)){return $false}
        }elseif($kind -lt 0x8000){
            if($kind -ne 1 -or $length -ne 8 -or (Read-StunU16 $Data ($offset+4)) -ne 1){return $false}
        }
        $offset=$next
    }
    return $mapped
}
function Set-BindingRequest([byte[]]$Packet,$Rng) {
    $Rng.GetBytes($Packet)
    ([byte[]](0,1,0,0,0x21,0x12,0xa4,0x42)).CopyTo($Packet,0)
}
function Test-Offline {
    [byte[]]$request=@(0,1,0,0,0x21,0x12,0xa4,0x42)+[byte[]]::new(12)
    $generated=[byte[]]::new(20)
    $rng=[Security.Cryptography.RandomNumberGenerator]::Create()
    try {Set-BindingRequest $generated $rng}finally{$rng.Dispose()}
    for($i=0;$i -lt 8;$i++){if($request[$i] -ne $generated[$i]){throw 'request'}}
    [byte[]]$reply=$request+@(0,32,0,8,0,1,0x13,0x24,0x20,0x13,0xa5,0x43)
    $reply[0]=1; $reply[3]=12
    if(!(Test-BindingReply $request $reply 32)){throw 'positive'}
    foreach($index in 0,1,3,4,8,19,21,23,25){
        $bad=$reply.Clone();$bad[$index]=$bad[$index] -bxor 1
        if(Test-BindingReply $request $bad 32){throw 'negative'}
    }
    [byte[]]$duplicate=$reply+$reply[20..31]; $duplicate[3]=24
    if(Test-BindingReply $request $duplicate 44){throw 'duplicate'}
    [byte[]]$fingerprint=$reply+@(128,40,0,4,0xa4,0xab,0xa7,0xf1); $fingerprint[3]=20
    if(!(Test-BindingReply $request $fingerprint 40)){throw 'fingerprint'}
    $fingerprint[39]=0
    if(Test-BindingReply $request $fingerprint 40){throw 'checksum'}
}

function Get-UdpRoute([string]$Destination,[int]$Adapter=0) {
    $query=@{RemoteIPAddress=$Destination}
    if($Adapter){$query.InterfaceIndex=$Adapter}
    $rows=Find-NetRoute @query
    $source=@($rows | Where-Object {$_.CimClass.CimClassName -eq 'MSFT_NetIPAddress'})
    $route=@($rows | Where-Object {$_.CimClass.CimClassName -eq 'MSFT_NetRoute'})
    if($source.Count -ne 1 -or $route.Count -ne 1 -or $source[0].InterfaceIndex -ne $route[0].InterfaceIndex -or
       ($Adapter -and $Adapter -ne $route[0].InterfaceIndex)){throw 'route'}
    return @{Index=[int]$route[0].InterfaceIndex; Source=[ipaddress]$source[0].IPAddress}
}
function Invoke-BindingTest($Route,$Physical,[ipaddress]$Target,[bool]$Pin) {
    $label=if($Pin){'physical'}else{'windows'}
    $socket=[Net.Sockets.Socket]::new('InterNetwork','Dgram','Udp')
    $rng=[Security.Cryptography.RandomNumberGenerator]::Create()
    $sent=0;$ok=0;$invalid=0;$timeouts=0;$errors=0
    try {
        if($Pin){
            $socket.SetSocketOption([Net.Sockets.SocketOptionLevel]::IP,[Net.Sockets.SocketOptionName]31,
                [ipaddress]::HostToNetworkOrder([int]$Physical.Index))
            $socket.Bind([Net.IPEndPoint]::new($Physical.Source,0))
        }
        # A connected datagram socket accepts only replies from this IP:port.
        $socket.Connect($Target,3478)
        $local=$socket.LocalEndPoint.Address
        $owners=@(Get-NetIPAddress -AddressFamily IPv4 -IPAddress $local.ToString() |
            Select-Object -ExpandProperty InterfaceIndex -Unique)
        $matches=($local.Equals($Route.Source) -and $owners.Count -eq 1 -and $owners[0] -eq $Route.Index)
        $physicalSource=($owners.Count -eq 1 -and $owners[0] -eq $Physical.Index)
        "path=$label sourceMatchesRoute=$matches sourceIsChosenPhysical=$physicalSource"
        if(!$matches -or ($Pin -and !$physicalSource)){throw 'source'}
        [byte[]]$buffer=[byte[]]::new(2048)
        [byte[]]$request=[byte[]]::new(20)
        for($trial=0;$trial -lt 3;$trial++){
            if($trial){Start-Sleep -Milliseconds 320}
            Set-BindingRequest $request $rng
            try {
                if($socket.Send($request) -ne 20){throw 'send'}
                $sent++
                $socket.ReceiveTimeout=2000
                $count=$socket.Receive($buffer)
                if(Test-BindingReply $request $buffer $count){$ok++}else{$invalid++}
            }catch{
                $fault=$_.Exception.GetBaseException()
                if($fault -isnot [Net.Sockets.SocketException]){throw}
                if($fault.SocketErrorCode -eq 'TimedOut'){$timeouts++}else{$errors++}
            }
        }
        "path=$label sent=$sent replies=$ok/3 timeouts=$timeouts invalid=$invalid errors=$errors"
    }finally{$socket.Dispose();$rng.Dispose()}
}

$stage='offline'
try {
    Test-Offline
    'offline=PASS'
    if(!$Live){return}
    if([Environment]::OSVersion.Platform -ne 'Win32NT'){throw 'Windows required'}
    $stage='interfaces'
    $physicalIds=@(Get-NetAdapter -Physical | Where-Object Status -eq Up | Select-Object -ExpandProperty InterfaceIndex)
    $link=Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' |
        Where-Object {$_.InterfaceIndex -in $physicalIds} |
        Sort-Object -Property @{Expression={[int]$_.RouteMetric+[int]$_.InterfaceMetric}},InterfaceIndex |
        Select-Object -First 1
    if(!$link){throw 'no physical default'}
    $stage='dns'
    $ip=Resolve-DnsName -Name 'stun.cloudflare.com.' -Type A -DnsOnly -NoHostsFile |
        Where-Object Type -eq A | Select-Object -ExpandProperty IPAddress -First 1
    if(!$ip -or $ip -match '^(0|10|127|169\.254|172\.(1[6-9]|2\d|3[01])|192\.(0|168)|198\.(18|19|51\.100)|203\.0\.113|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])|22[4-9]|2[3-5]\d)\.'){throw 'invalid target'}
    $stage='routes'
    $defaultRoute=Get-UdpRoute $ip
    $boundRoute=Get-UdpRoute $ip $link.InterfaceIndex
    $choice=if($defaultRoute.Index -in $physicalIds){'physical'}else{'non-physical'}
    "windowsRoute=$choice sameAsChosenPhysical=$($defaultRoute.Index -eq $boundRoute.Index)"
    $stage='physical'
    Invoke-BindingTest $boundRoute $boundRoute $ip $true
    $stage='windows'
    Invoke-BindingTest $defaultRoute $boundRoute $ip $false
    $stage='recheck'
    $after=Get-UdpRoute $ip
    "windowsRouteStable=$($after.Index -eq $defaultRoute.Index -and $after.Source.Equals($defaultRoute.Source))"
    'scope=STUN-IPv4-only'
}catch{
    "failedStage=$stage"
    exit 1
}
