<#
  Installs or removes Family Time Multiplayer. Only adds its own two entries to the game's assembly lists and
  only removes those again, so other mods stay installed in any order.
#>
param([string]$GameDir, [switch]$Uninstall, [switch]$Quiet)
$ErrorActionPreference = "Stop"
$name = "FamilyTimeMP"
$utf8 = New-Object System.Text.UTF8Encoding $false

function Finish([string]$Text, [int]$Code) {
    Write-Host ""
    Write-Host $Text -ForegroundColor $(if ($Code) { "Red" } else { "Green" })
    if (-not $Quiet) { Read-Host "Press Enter to close" | Out-Null }
    exit $Code
}
function Test-Game([string]$Path) { $Path -and (Test-Path -LiteralPath (Join-Path $Path "FamilyTime_Data\Managed\Assembly-CSharp.dll")) }
function Save-Json([string]$Path, $Value) {
    # Write next to the original first, so a full disk or a crash cannot leave a broken game behind.
    $temp = "$Path.new"
    [IO.File]::WriteAllText($temp, ($Value | ConvertTo-Json -Compress -Depth 8), $utf8)
    Get-Content -LiteralPath $temp -Raw | ConvertFrom-Json | Out-Null
    Move-Item -LiteralPath $temp $Path -Force
}

try {
    if (-not (Test-Game $GameDir)) {
        $GameDir = $null
        foreach ($candidate in @($PSScriptRoot, (Split-Path $PSScriptRoot))) { if (Test-Game $candidate) { $GameDir = $candidate; break } }
    }
    if (-not $GameDir -and -not $Quiet) {
        Add-Type -AssemblyName System.Windows.Forms
        $dialog = New-Object System.Windows.Forms.OpenFileDialog
        $dialog.Title = "Select FamilyTime.exe"
        $dialog.Filter = "Family Time|FamilyTime.exe"
        if ($dialog.ShowDialog() -eq "OK") { $GameDir = Split-Path $dialog.FileName }
    }
    if (-not (Test-Game $GameDir)) { Finish "Family Time was not found." 1 }
    $GameDir = (Resolve-Path -LiteralPath $GameDir).ProviderPath
    $data = Join-Path $GameDir "FamilyTime_Data"
    $target = Join-Path $data "Managed\$name.dll"
    $assembliesPath = Join-Path $data "ScriptingAssemblies.json"
    $startupPath = Join-Path $data "RuntimeInitializeOnLoads.json"
    $exe = Join-Path $GameDir "FamilyTime.exe"
    if (Get-Process FamilyTime -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) { Finish "Close Family Time first." 1 }

    $assemblies = Get-Content -LiteralPath $assembliesPath -Raw | ConvertFrom-Json
    $startup = Get-Content -LiteralPath $startupPath -Raw | ConvertFrom-Json
    if ($assemblies.names.Count -ne $assemblies.types.Count) { Finish "ScriptingAssemblies.json is damaged. Restore the original game files first." 1 }

    # Take our entries out in both cases. Installing adds fresh ones.
    $names = New-Object System.Collections.ArrayList
    $types = New-Object System.Collections.ArrayList
    for ($i = 0; $i -lt $assemblies.names.Count; $i++) {
        if ($assemblies.names[$i] -ne "$name.dll") { [void]$names.Add($assemblies.names[$i]); [void]$types.Add($assemblies.types[$i]) }
    }
    $entries = New-Object System.Collections.ArrayList
    foreach ($entry in $startup.root) { if ($entry.assemblyName -ne $name) { [void]$entries.Add($entry) } }

    if (-not $Uninstall) {
        $source = Join-Path $PSScriptRoot "$name.dll"
        if (-not (Test-Path -LiteralPath $source)) { Finish "$name.dll is missing. Extract the whole zip first." 1 }
        Copy-Item -LiteralPath $source $target -Force
        Unblock-File -LiteralPath $target
        [void]$names.Add("$name.dll")
        [void]$types.Add(16)
        [void]$entries.Add([pscustomobject][ordered]@{
            assemblyName = $name; nameSpace = $name; className = "Plugin"; methodName = "Initialize"; loadTypes = 0; isUnityClass = $false
        })
    }
    $assemblies.names = $names.ToArray()
    $assemblies.types = $types.ToArray()
    $startup.root = $entries.ToArray()
    Save-Json $assembliesPath $assemblies
    Save-Json $startupPath $startup

    if ($Uninstall) {
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
        Finish "Removed. Your worlds are kept, and so are the settings in FamilyTime_Data\Multiplayer." 0
    }
    Finish "Installed. Start the game and choose Multiplayer in the Table of Contents." 0
}
catch { Finish "Failed: $($_.Exception.Message)" 1 }
