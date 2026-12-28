<#
.SYNOPSIS
  Runs the automatic test with two separate, unmodified copies of the game. Never use the copy you play with.
.EXAMPLE
  .\tests\run.ps1 -HostDir C:\test\host -GuestDir C:\test\guest
.EXAMPLE
  .\tests\run.ps1 -HostDir C:\test\host -GuestDir C:\test\guest -Save C:\saves\big.family
  Measures joining and frame costs with a copy of an existing save.
.EXAMPLE
  .\tests\run.ps1 -HostDir C:\test\host -GuestDir C:\test\guest -ThirdDir C:\test\third
  Runs the scenario for three players instead.
#>
param([Parameter(Mandatory)] [string]$HostDir, [Parameter(Mandatory)] [string]$GuestDir, [string]$ThirdDir, [string]$Save, [int]$TimeoutSeconds = 300, [switch]$Windowed)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot
& (Join-Path $root "tools\build.ps1") -GameDir $HostDir -PilotMod | Out-Null
$sync = Join-Path $env:TEMP ("ftmp-test-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory $sync | Out-Null
$setup = Join-Path $sync "setup"
Expand-Archive (Get-ChildItem (Join-Path $root "dist\FamilyTimeMP-*.zip") | Select-Object -Last 1).FullName $setup
$games = @()
$sides = if ($Save) { @("load-host", $HostDir), @("load-guest", $GuestDir) } elseif ($ThirdDir) { @("relay-host", $HostDir), @("relay-a", $GuestDir), @("relay-b", $ThirdDir) } else { @("host", $HostDir), @("guest", $GuestDir) }
try {
    if ($Save) {
        New-Item -ItemType Directory -Force "$HostDir\FamilyTime_Data\Sessions" | Out-Null
        Copy-Item $Save "$HostDir\FamilyTime_Data\Sessions\PilotSave.family" -Force
    }
    if (-not $ThirdDir -and -not $Save) {
        # A pretend router for the UPnP code, so that the real one is never touched.
        $env:FTMP_IGD = "18911"
        $igd = Start-Process python -ArgumentList "`"$(Join-Path $PSScriptRoot 'fake_igd.py')`" 18911 `"$sync\router.log`"" -PassThru -WindowStyle Hidden
    }
    foreach ($side in $sides) {
        $dir = (Resolve-Path $side[1]).Path
        powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $setup "setup.ps1") -GameDir $dir -Quiet | Out-Null
        if ($LASTEXITCODE) { throw "Installing into $dir failed." }
        # Player positions of the last run
        $worlds = Join-Path $dir "FamilyTime_Data\Multiplayer\Worlds\Pilot"
        if (Test-Path $worlds) { Remove-Item $worlds -Recurse -Force }
        $mods = Join-Path $dir "FamilyTime_Data\Multiplayer\Mods"
        New-Item -ItemType Directory -Force $mods | Out-Null
        Copy-Item (Join-Path $root "dist\PilotMod.dll"), (Join-Path $root "dist\HelloMod.dll") $mods -Force
        $env:FTMP_ROLE = $side[0]
        $env:FTMP_SYNC = $sync
        $mode = if ($Windowed) { "-screen-fullscreen 0 -screen-width 1280 -screen-height 720" } else { "-batchmode -screen-fullscreen 0 -screen-width 480 -screen-height 270" }
        $games += Start-Process (Join-Path $dir "FamilyTime.exe") -ArgumentList "$mode -logFile `"$dir\player.log`"" -PassThru
    }
    if (-not $ThirdDir -and -not $Save) { $fuzz = Start-Process python -ArgumentList "`"$(Join-Path $PSScriptRoot 'fuzz.py')`" 17777 `"$sync`"" -PassThru -WindowStyle Hidden }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline -and ($games | Where-Object { -not $_.HasExited })) { Start-Sleep -Milliseconds 300 }
}
finally {
    foreach ($process in $games + $fuzz + $igd) { if ($process -and -not $process.HasExited) { $process.Kill() } }
    Remove-Item Env:FTMP_ROLE, Env:FTMP_SYNC, Env:FTMP_IGD -ErrorAction SilentlyContinue
}
$failed = $false
foreach ($side in $sides | ForEach-Object { $_[0] }) {
    Write-Host "--- $side"
    $file = Join-Path $sync "$side.txt"
    $lines = if (Test-Path $file) { Get-Content $file -Encoding UTF8 } else { @("FAIL  no result") }
    $lines | ForEach-Object { Write-Host $_ }
    if (($lines -cmatch "FAIL|ERROR") -or -not ($lines -cmatch "DONE")) { $failed = $true }
}
Remove-Item $sync -Recurse -Force
if ($failed) { Write-Host "TEST FAILED"; exit 1 }
Write-Host "TEST PASSED"
