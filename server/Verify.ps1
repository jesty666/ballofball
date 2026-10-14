$ErrorActionPreference='Stop'
$taskServerRoot=$PSScriptRoot
$taskDotnet=Join-Path (Split-Path $taskServerRoot -Parent) 'tools/dotnet/dotnet.exe'
& $taskDotnet build (Join-Path $taskServerRoot 'room/Ball.RoomServer.csproj') -c Release --nologo
if($LASTEXITCODE -ne 0){throw 'Room build failed'}
& $taskDotnet build (Join-Path $taskServerRoot 'client-smoke/Ball.ClientSmoke.csproj') -c Release --nologo
if($LASTEXITCODE -ne 0){throw 'Client build failed'}
& $taskDotnet run --project (Join-Path $taskServerRoot 'tests/Ball.DomainChecks.csproj') -c Release
if($LASTEXITCODE -ne 0){throw 'Domain/client checks failed'}
Push-Location (Join-Path $taskServerRoot 'business')
try {
    & D:/nodejs/npm.cmd run build
    if($LASTEXITCODE -ne 0){throw 'Business build failed'}
    & D:/nodejs/npm.cmd test
    if($LASTEXITCODE -ne 0){throw 'Business/room integration tests failed'}
} finally { Pop-Location }
Write-Output 'BALL_NETWORK_SERVER_VERIFY PASS'
