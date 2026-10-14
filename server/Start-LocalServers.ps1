param(
    [int]$BusinessPort=7080,
    [int]$RoomPort=7081,
    [int]$UdpPort=7082,
    [string]$PublicHost='127.0.0.1',
    [string]$BindHost='127.0.0.1'
)
$ErrorActionPreference='Stop'
$taskServerRoot=$PSScriptRoot
$taskProjectRoot=Split-Path $taskServerRoot -Parent
foreach($portNumber in @($BusinessPort,$RoomPort)){
    if(Get-NetTCPConnection -State Listen -LocalPort $portNumber -ErrorAction SilentlyContinue){throw "Port is occupied: $portNumber"}
}
if($UdpPort -lt 1 -or $UdpPort -gt 65535){throw 'Invalid UDP port'}
if(Get-NetUDPEndpoint -LocalPort $UdpPort -ErrorAction SilentlyContinue){throw "UDP port is occupied: $UdpPort"}
$taskDataRoot=Join-Path $taskServerRoot 'data'
[IO.Directory]::CreateDirectory($taskDataRoot)|Out-Null
$taskConfigPath=Join-Path $taskDataRoot 'local-config.json'
if(Test-Path -LiteralPath $taskConfigPath){$taskConfig=Get-Content -LiteralPath $taskConfigPath -Raw|ConvertFrom-Json}
else{
    $taskKeyBytes=[byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($taskKeyBytes)
    $taskInternalKey=[Convert]::ToBase64String($taskKeyBytes)
    [Security.Cryptography.RandomNumberGenerator]::Fill($taskKeyBytes)
    $taskConfig=[ordered]@{internalKey=$taskInternalKey;ticketKey=[Convert]::ToBase64String($taskKeyBytes)}
    [IO.File]::WriteAllText($taskConfigPath,($taskConfig|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
}
$env:BALL_INTERNAL_KEY=$taskConfig.internalKey
$env:BALL_TICKET_KEY=$taskConfig.ticketKey
$env:BALL_ROOM_HOST_URL="http://127.0.0.1:$RoomPort"
$env:BALL_PUBLIC_ROOM_URL="ws://$PublicHost`:$RoomPort"
$env:BALL_UDP_PORT="$UdpPort"
$env:BALL_PUBLIC_UDP_URL="udp://$PublicHost`:$UdpPort"
$env:BALL_DATABASE_DIR=Join-Path $taskDataRoot 'business'
$env:BALL_CHECKPOINT_DIR=Join-Path $taskDataRoot 'room-checkpoints'
$env:PORT="$BusinessPort"
$env:BALL_BIND_HOST=$BindHost
$taskDotnet=Join-Path $taskProjectRoot 'tools/dotnet/dotnet.exe'
& $taskDotnet build (Join-Path $taskServerRoot 'room/Ball.RoomServer.csproj') -c Release --nologo
if($LASTEXITCODE -ne 0){throw 'Room build failed'}
Push-Location (Join-Path $taskServerRoot 'business')
try { & D:/nodejs/npm.cmd run build; if($LASTEXITCODE -ne 0){throw 'Business build failed'} } finally { Pop-Location }
$taskRoom=Start-Process -FilePath $taskDotnet -ArgumentList @((Join-Path $taskServerRoot 'room/bin/Release/net10.0/Ball.RoomServer.dll'),'--urls',"http://$BindHost`:$RoomPort") -WorkingDirectory $taskServerRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskDataRoot 'room.stdout.log') -RedirectStandardError (Join-Path $taskDataRoot 'room.stderr.log')
$taskBusiness=Start-Process -FilePath 'D:/nodejs/node.exe' -ArgumentList @((Join-Path $taskServerRoot 'business/dist/main.js')) -WorkingDirectory (Join-Path $taskServerRoot 'business') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $taskDataRoot 'business.stdout.log') -RedirectStandardError (Join-Path $taskDataRoot 'business.stderr.log')
try {
    $taskReady=$false
    for($taskAttempt=0;$taskAttempt -lt 100;$taskAttempt++) {
        $taskRoom.Refresh();$taskBusiness.Refresh()
        if($taskRoom.HasExited -or $taskBusiness.HasExited){throw 'A local service exited; inspect server/data logs'}
        try {
            $taskHealth=Invoke-RestMethod -Uri "http://127.0.0.1:$BusinessPort/health" -TimeoutSec 2
            $taskRoomHealth=Invoke-RestMethod -Uri "http://127.0.0.1:$RoomPort/health" -TimeoutSec 2
            if($taskHealth.roomHostReady -and $taskRoomHealth.udpPort -eq $UdpPort -and
                (Get-NetUDPEndpoint -LocalPort $UdpPort -ErrorAction SilentlyContinue | Where-Object OwningProcess -eq $taskRoom.Id)){$taskReady=$true;break}
        } catch { }
        Start-Sleep -Milliseconds 100
    }
    if(!$taskReady){throw 'Local services failed readiness check'}
} catch {
    foreach($taskProcess in @($taskRoom,$taskBusiness)){$taskProcess.Refresh();if(!$taskProcess.HasExited){$taskProcess.Kill()}}
    throw
}
$taskServices=[ordered]@{roomPid=$taskRoom.Id;businessPid=$taskBusiness.Id;businessUrl="http://$PublicHost`:$BusinessPort";roomUrl="http://$PublicHost`:$RoomPort";udpPort=$UdpPort;udpUrl="udp://$PublicHost`:$UdpPort";bindHost=$BindHost;publicHost=$PublicHost}
[IO.File]::WriteAllText((Join-Path $taskDataRoot 'local-processes.json'),($taskServices|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
$taskServices
