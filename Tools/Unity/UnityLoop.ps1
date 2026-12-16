#requires -Version 7.3
[CmdletBinding()]
param(
  [ValidateSet('Info','Status','Compile','Test','Smoke','Frames','Author')] [string]$Action='Info',
  [string]$Project = $(if(Test-Path "$PSScriptRoot/../../ProjectSettings/ProjectVersion.txt"){Join-Path $PSScriptRoot '../..'}else{"$HOME\GoodCopBadCopUnity"}),
  [string]$Filter,
  [string]$Command,
  [hashtable]$Parameters=@{},
  [switch]$CompileFirst
)
$ErrorActionPreference='Stop'
$Project=(Resolve-Path -LiteralPath $Project).Path
$pipeline=(Get-Content -LiteralPath "$Project/Packages/manifest.json" -Raw | ConvertFrom-Json).dependencies.'com.unity.pipeline'
$clock=[Diagnostics.Stopwatch]::StartNew()
function Invoke-PipelineAction([string]$Name,[hashtable]$Parameters=@{}) {
  # Refresh connection details after reloads. Never print or persist the session token.
  $file=Join-Path $Project 'Library/Pipeline/.unity-pipeline-port'
  if(!(Test-Path -LiteralPath $file)){throw 'Open this project in Unity and check Window > Pipeline > Start Server.'}
  $d=Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
  $port=[int]$d.port
  if($port -lt 7800 -or $port -gt 7849 -or !$d.evalToken -or [IO.Path]::GetFullPath($d.projectPath) -ne $Project){throw 'Unexpected Pipeline endpoint or project.'}
  $body=@{command=$Name;parameters=$Parameters} | ConvertTo-Json -Depth 8 -Compress
  $reply=Invoke-RestMethod -Uri "http://127.0.0.1:$port/api/exec" -NoProxy -MaximumRedirection 0 -Headers @{Authorization="Bearer $($d.evalToken)"} -Method Post -ContentType application/json -Body $body -TimeoutSec 95
  if($reply.success -ne $true){throw "$Name failed $($reply.errorCode) $($reply.error)"}
  $reply.result
}
function Wait-UnityValue($Member,$Op,$Value) {
  $condition=@{member=$Member;op=$Op}
  if($null -ne $Value){$condition.value=$Value}
  $seconds=if($Member -like "*OrWillChange*"){8}else{25}
  $r=Invoke-PipelineAction wait_for @{condition=$condition;timeout_s=$seconds}
  if(!$r.met){throw "Condition failed for $Member $($r.state) $($r.error)"}
  if($Op -eq 'changed'){Write-Host "Frames $($r.initialValue) -> $($r.value)"}
}
function Invoke-CompileCheck {
  $timer=[Diagnostics.Stopwatch]::StartNew()
  $r=$null
  $null=Invoke-PipelineAction recompile
  do {
    Start-Sleep -Milliseconds 400
    if($timer.Elapsed.TotalSeconds -gt 120){throw 'Compile check timed out. Check the Editor.'}
    try{$r=Invoke-PipelineAction recompile_status}
    catch{if($_.Exception.Message -match 'Start Server|connection|refused|503|401|reset|aborted'){continue};throw}
    if($r.failed -or $r.compilationFailed){throw "Compile failed $($r.errors | ConvertTo-Json -Depth 5)"}
  } until($r.status -in 'completed','up_to_date')
  Write-Host "Compile check $($r.status) in $($timer.Elapsed.TotalSeconds.ToString('F1')) s"
}
if($Action -eq 'Info'){
  [pscustomobject]@{Project=$Project;Editor=(Get-Content "$Project/ProjectSettings/ProjectVersion.txt")[0];Pipeline=$pipeline}
  return
}
if($pipeline -notmatch '^0\.8\.'){throw "Expected Pipeline 0.8.x, found '$pipeline'. Check the installed command names first."}
if($Action -eq 'Test' -and [string]::IsNullOrWhiteSpace($Filter)){throw 'Specify -Filter with a test fixture or method.'}
$baseline=Invoke-PipelineAction console_status
$state=Invoke-PipelineAction editor_status
if([IO.Path]::GetFullPath($state.projectPath) -ne $Project){throw 'Wrong Editor.'}
if($Action -eq 'Status'){$state;$baseline.groundTruth;return}
if($Action -eq 'Frames'){
  if($state.playMode -ne 'playing'){throw 'Frames requires an already running, unpaused game.'}
  Wait-UnityValue UnityEngine.Time.frameCount changed
  (Invoke-PipelineAction console_status).groundTruth
  return
}
if($state.status -ne 'ready' -or $state.playMode -ne 'stopped' -or $state.compiling -or $state.domainReloadInProgress){throw 'Expected an idle Editor in Edit Mode. Leaving the current session alone.'}
Wait-UnityValue UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode equals $false
$started=$false
try {
  if($CompileFirst -or $Action -eq 'Compile'){Invoke-CompileCheck}
  elseif($baseline.groundTruth.compilationFailed){throw 'Resolve compiler errors first.'}
  if($Action -eq 'Author'){
    if($Command -cnotmatch '^(AnimGen[A-Za-z]+|SuspectSetup)$'){throw 'Expected an AnimGen command or SuspectSetup.'}
    Invoke-PipelineAction "gcbc_$Command" $Parameters
  }
  if($Action -eq 'Test'){
    $tests=Invoke-PipelineAction run_tests @{mode='editor';filter=$Filter;timeout=75}
    $tests.summary | Format-List | Out-Host
    if($tests.summary.failed -gt 0 -or $tests.summary.passed -lt 1 -or $tests.summary.inconclusive -gt 0){
      $tests.results | Where-Object {$_.status -ne 'Passed'} | Select-Object -First 6 | ConvertTo-Json -Depth 5 | Write-Host
      throw 'Failed, empty or inconclusive test run.'
    }
  }
  if($Action -eq 'Smoke'){
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $null=Invoke-PipelineAction editor_play
    $started=$true
    Wait-UnityValue UnityEditor.EditorApplication.isPlaying equals $true
    Wait-UnityValue UnityEngine.Time.frameCount changed
    Write-Host "Play request through advancing frames took $($timer.Elapsed.TotalSeconds.ToString('F1')) s"
  }
} finally {
  try {
    if($started){
      $null=Invoke-PipelineAction editor_stop
      Wait-UnityValue UnityEditor.EditorApplication.isPlaying equals $false
    }
  } finally {
    $log=Invoke-PipelineAction console @{since=$baseline.cursor;since_session=$baseline.session;level='warn';tail=100}
    if($log.reset -or $log.dropped){Write-Warning 'Console history changed or was truncated. Review the Editor console.'}
    $errors=Invoke-PipelineAction console @{since=$baseline.cursor;since_session=$baseline.session;level='error';tail=500}
    $errors.entries | Group-Object {
      $lines=$_.stackTrace -split "`n"
      $source=$lines | Where-Object {$_ -match 'at Assets/'} | Select-Object -First 1
      if(!$source){$source=$lines[0]}
      ($_.message -split "`n")[0]+' '+$source
    } | Sort-Object Count -Descending | Select-Object -First 8 Count,Name | Format-Table -Wrap | Out-Host
    $log.entries | Where-Object level -eq 'warn' | Select-Object -First 3 level,message | Format-Table -Wrap | Out-Host
    $end=(Invoke-PipelineAction console_status).groundTruth
    Write-Host "Console totals $($end.consoleErrors) errors, $($end.consoleWarnings) warnings. Total $($clock.Elapsed.TotalSeconds.ToString('F1')) s"
    if($errors.returned -gt 0 -or $end.compilationFailed -or $end.consoleErrors -gt $baseline.groundTruth.consoleErrors -or ($log.entries | Where-Object {$_.level -match 'error|exception|assert'})){throw 'Compiler or console errors detected.'}
  }
}

