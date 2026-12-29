#requires -Version 7.3
[CmdletBinding()]
param(
    [ValidateSet('Start','Status','Stop','Open','List')]
    [string]$Action = 'Start',
    [ValidatePattern('^[A-Za-z][A-Za-z0-9]*$')]
    [string]$Point = 'None',
    [ValidateRange(1,2147483647)][int]$Day = 1,
    [ValidateSet('InsideBunker','BoothReady','ShiftRunning')]
    [string]$Mode = 'InsideBunker',
    [ipaddress]$Address
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$namespace = 'GoodCopBadCop.PhonePlay'
$custom = $PSBoundParameters.ContainsKey('Day')
if ($custom -and $Point -notin 'None','CustomDay') { throw 'Choose a named preset or a custom day.' }
if ($custom) { $Point = 'CustomDay' }
if (!$custom -and ($Point -eq 'CustomDay' -or $PSBoundParameters.ContainsKey('Mode'))) { throw 'Specify -Day with a custom starting mode.' }

function Invoke-PhoneEditor([string]$Code) {
    $reply = & unity command script eval --project-path $root --timeout 120 --format json -- --code $Code
    if ($LASTEXITCODE -ne 0) { throw "Unity could not evaluate the Phone Play command. $reply" }
    ($reply -join "`n") | ConvertFrom-Json
}

function Get-PhoneState {
    Invoke-PhoneEditor @"
if (UnityEditor.EditorApplication.isCompiling) return "Compiling";
if (!UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return "Idle";
if (!$namespace.PhonePlayStream.IsActive) return "Other";
var s = UnityEngine.Object.FindAnyObjectByType<$namespace.PhonePlayStream>();
if (s == null || s.Status.StartsWith("Starting")) return "Starting";
return s.Address + "|" + s.Status + "|" + $namespace.PhonePlayStream.StartPoint + "|" + $namespace.PhonePlayStream.StartDay + "|" + $namespace.PhonePlayStream.StartMode;
"@
}

function Get-PhoneAddress {
    if ($Address -and $Address.IPAddressToString -eq '127.0.0.1') { return '127.0.0.1' }
    $choices = @(Get-NetIPConfiguration | Where-Object {
        $_.NetProfile.NetworkCategory -eq 'Private' -and ($_.IPv4DefaultGateway -or $Address)
    } | ForEach-Object { $_.IPv4Address.IPAddress } | Where-Object {
        $_ -match '^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)'
    } | Sort-Object -Unique)
    if ($Address -and $Address.IPAddressToString -in $choices) { return $Address.IPAddressToString }
    if (!$Address -and $choices.Count -eq 1) { return $choices[0] }
    throw "Choose -Address from the PC's private network addresses. Candidates [$($choices -join ', ')]."
}

function Show-PhoneSession([string]$State) {
    $ip,$message,$preset,$number,$landing = $State.Split('|')
    if ($message -notmatch '^PIN ([0-9]{6})') { throw "Phone Play did not start. $State" }
    $pin = $Matches[1]
    $url = "https://${ip}:8443/"
    # Only check the public pairing page. Pairing a probe would take control from the phone.
    $page = Invoke-WebRequest $url -NoProxy -SkipCertificateCheck -MaximumRedirection 0 -TimeoutSec 5
    if ($page.Content -notmatch 'Connect to game') { throw 'The pairing page did not respond as expected.' }
    if ($preset -eq 'CustomDay') { $preset = "Day $number $landing" }
    if ($preset -eq 'None') { $preset = 'Main menu' }
    [pscustomobject]@{URL=$url; PIN=$pin; StartPoint=$preset; Connected=($message -match 'Connected')}
}

Push-Location $root
try {
    if ($Action -eq 'List') {
        $source = Get-Content 'Assets/_GoodCopBadCop/_Scripts/DebugConsole/DebugStartPoint.cs' -Raw
        $body = [regex]::Match($source,'(?s)public enum DebugStartPoint\s*\{([^}]+)\}').Groups[1].Value
        [regex]::Matches($body,'(?m)^\s*(\w+),') | ForEach-Object { $_.Groups[1].Value }
        return
    }
    $inventory = (& unity status --format json | ConvertFrom-Json).data
    $editor = $inventory.instances | Where-Object { $_.projectPath -eq $root -and $_.role -eq 'main' }
    if (!$editor -and !(Test-Path 'Temp/UnityLockfile')) {
        if ($Action -in 'Stop','Status') { 'Phone Play is off. Editor closed.'; return }
        if (Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" | Where-Object { $_.CommandLine -like "*$root*" }) {
            throw 'Unity is opening this project. Wait for Pipeline and retry.'
        }
        & unity open $root
        if ($LASTEXITCODE -ne 0) { throw 'Unity could not open this checkout.' }
    }
    if ($editor.state -ne 'ready') {
        & unity status --project-path $root --until-ready --timeout 180 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Unity is not ready. Check the import or Window > Pipeline > Start Server.' }
    }
    if ($Action -eq 'Open') {
        Invoke-PhoneEditor 'return UnityEditor.EditorApplication.ExecuteMenuItem("Good Cop Bad Cop/Phone Play");'
        return
    }
    $state = Get-PhoneState
    if ($state -eq 'Other') { 'Another Play Mode session is running. Left it alone.'; return }
    if ($state -eq 'Compiling') { throw 'Unity is compiling. Retry after the reload.' }
    if ($Action -eq 'Stop') {
        if ($state -eq 'Idle') { 'Phone Play is already off.'; return }
        Invoke-PhoneEditor "if (UnityEditor.EditorApplication.isPlaying && $namespace.PhonePlayStream.IsActive) UnityEditor.EditorApplication.ExitPlaymode();"
        for ($i=0; $i -lt 20; $i++) {
            Start-Sleep -Milliseconds 500
            if ((Get-PhoneState) -eq 'Idle') { 'Phone Play stopped. Unity is in Edit Mode.'; return }
        }
        throw 'Could not confirm return to Edit Mode.'
    }
    if ($state -eq 'Idle') {
        if ($Action -eq 'Status') { 'Phone Play is off. Unity is in Edit Mode.'; return }
        # A background Editor may not have imported fixes made during the last session.
        # Refresh only on a new launch, never while a player is connected.
        $null = Invoke-PhoneEditor 'UnityEditor.AssetDatabase.Refresh(); return true;'
        & unity status --project-path $root --until-ready --timeout 180 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Unity did not finish importing before Phone Play.' }
        $ready = Invoke-PhoneEditor 'return !UnityEditor.EditorUtility.scriptCompilationFailed && !UnityEditor.EditorApplication.isCompiling && !UnityEditor.EditorApplication.isUpdating && !UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode;'
        if (!$ready) { throw 'Unity is not ready to start a new game. Check compilation and Play Mode.' }
        $null = Get-Command node.exe
        $ip = Get-PhoneAddress
        $result = Invoke-PhoneEditor @"
if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return "Play Mode changed. Check status.";
if (!System.Enum.TryParse<DebugStartPoint>("$Point",true,out var point) || !System.Enum.IsDefined(typeof(DebugStartPoint),point)) return "Unknown preset. Use List.";
var mode = (DebugDayStartMode)System.Enum.Parse(typeof(DebugDayStartMode),"$Mode",true);
if (point == DebugStartPoint.CustomDay && $Day != Day_Test.TestDayNumber && !System.Linq.Enumerable.Any(UnityEditor.TypeCache.GetTypesDerivedFrom<DayBase>(), t => !t.IsAbstract && t.Name == "Day_" + ($Day).ToString("D2"))) return "Day unavailable. Open the picker for available days.";
UnityEditor.EditorApplication.ExecuteMenuItem("Good Cop Bad Cop/Phone Play");
$namespace.PhonePlayWindow.Play("$ip",point,$Day,mode);
return "Starting";
"@
        if ($result -ne 'Starting') { throw $result }
        $state = 'Starting'
    }
    for ($i=0; $state -in 'Starting','Compiling' -and $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 750
        $state = Get-PhoneState
    }
    if ($Action -eq 'Start' -and $state -like '*|PIN *') {
        Invoke-PhoneEditor 'UnityEditor.EditorWindow.GetWindow(System.Type.GetType("UnityEditor.GameView,UnityEditor")).Focus();'
    }
    Show-PhoneSession $state
} finally {
    Pop-Location
}
