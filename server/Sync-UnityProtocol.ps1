$ErrorActionPreference='Stop'
$serverRoot=$PSScriptRoot
$projectRoot=Split-Path $serverRoot -Parent
& (Join-Path $projectRoot 'tools/dotnet/dotnet.exe') build (Join-Path $serverRoot 'protocol/Ball.Protocol.csproj') -c Release --nologo
if($LASTEXITCODE -ne 0){throw 'Protocol build failed'}
$target=Join-Path $projectRoot 'unity_ball/Assets/Ball/Network/Plugins'
[IO.Directory]::CreateDirectory($target)|Out-Null
Copy-Item -LiteralPath (Join-Path $serverRoot 'protocol/bin/Release/netstandard2.1/Ball.Protocol.dll') -Destination $target -Force
$protobuf=Join-Path $env:USERPROFILE '.nuget/packages/google.protobuf/3.33.5/lib/netstandard2.0/Google.Protobuf.dll'
Copy-Item -LiteralPath $protobuf -Destination $target -Force
$unsafe=Join-Path $env:USERPROFILE '.nuget/packages/system.runtime.compilerservices.unsafe/4.5.2/lib/netstandard2.0/System.Runtime.CompilerServices.Unsafe.dll'
Copy-Item -LiteralPath $unsafe -Destination $target -Force
Get-ChildItem -LiteralPath $target -Filter '*.dll'|Get-FileHash -Algorithm SHA256
