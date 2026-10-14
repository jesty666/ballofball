$ErrorActionPreference='Stop'
$taskServerRoot=$PSScriptRoot
$taskStatePath=Join-Path $taskServerRoot 'data/local-processes.json'
if(!(Test-Path -LiteralPath $taskStatePath)){Write-Output 'No recorded local services';return}
$taskState=Get-Content -LiteralPath $taskStatePath -Raw|ConvertFrom-Json
foreach($taskPid in @($taskState.roomPid,$taskState.businessPid)){
    $taskProcess=Get-CimInstance Win32_Process -Filter "ProcessId=$taskPid"
    if(!$taskProcess){continue}
    if(!$taskProcess.CommandLine.Replace('\','/').Contains($taskServerRoot.Replace('\','/'))){throw "Recorded PID is now a different process: $taskPid"}
    Stop-Process -Id $taskPid
}
Write-Output 'Local ball services stopped'
