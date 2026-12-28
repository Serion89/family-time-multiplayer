<#
.SYNOPSIS
  Compiles FamilyTimeMP.dll and the example mod against your copy of the game, then packs the release zip.
.EXAMPLE
  .\tools\build.ps1 -GameDir "D:\Games\Family Time"
#>
param(
    [Parameter(Mandatory)] [string]$GameDir,
    [string]$OutDir,
    [string]$Compiler,
    [switch]$PilotMod
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root "dist" }
$managed = Join-Path $GameDir "FamilyTime_Data\Managed"
if (-not (Test-Path (Join-Path $managed "Assembly-CSharp.dll"))) { throw "Family Time was not found in '$GameDir'." }

# Any .NET SDK works: an installed one, or the one inside a Unity editor.
$sdks = @()
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) { $sdks += Split-Path $dotnet.Source }
$sdks += @(Get-ChildItem "$env:ProgramFiles\Unity\Hub\Editor\*\Editor\Data\DotNetSdk" -Directory -ErrorAction SilentlyContinue | ForEach-Object FullName)
$host_ = $null
foreach ($sdk in $sdks) {
    $found = if ($Compiler) { $Compiler } else {
        Get-ChildItem (Join-Path $sdk "sdk\*\Roslyn\bincore\csc.dll") -ErrorAction SilentlyContinue | Select-Object -Last 1 -ExpandProperty FullName
    }
    if ($found) { $host_ = Join-Path $sdk "dotnet.exe"; $Compiler = $found; break }
}
if (-not $host_) { throw "No .NET SDK found. Install one from https://dotnet.microsoft.com/download" }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
function Invoke-Compiler([string]$Output, [string[]]$Sources, [string[]]$Extra) {
    # The game's own, stripped assemblies are the only references, so a missing API fails here and not in the game.
    $refs = Get-ChildItem $managed -Filter *.dll | Where-Object {
        $_.Name -match '^(mscorlib|System|System\.Core|Assembly-CSharp|UnityEngine(\..+)?|Unity\.(TextMeshPro|InputSystem|Mathematics|Collections))\.dll$'
    } | ForEach-Object { "/r:$($_.FullName)" }
    $refs += "/r:engine=$managed\UnityEngine.CoreModule.dll", "/r:engine=$managed\UnityEngine.AnimationModule.dll" # see src\Core\Background.cs
    & $host_ $Compiler /nologo /target:library /optimize+ /deterministic+ /langversion:7.3 /nostdlib+ /noconfig /warnaserror+ /nowarn:0436 "/pathmap:$root=." "/out:$Output" @refs @Extra @Sources
    if ($LASTEXITCODE -ne 0) { throw "The compiler reported errors." }
}

$dll = Join-Path $OutDir "FamilyTimeMP.dll"
Invoke-Compiler $dll (Get-ChildItem (Join-Path $root "src") -Recurse -Filter *.cs | ForEach-Object FullName) @()
Invoke-Compiler (Join-Path $OutDir "HelloMod.dll") @((Join-Path $root "examples\HelloMod\HelloMod.cs")) @("/r:$dll")
if ($PilotMod) { Invoke-Compiler (Join-Path $OutDir "PilotMod.dll") @((Join-Path $root "tests\PilotMod.cs"), (Join-Path $root "tests\FriendBot.cs")) @("/r:$dll") }

$version = [regex]::Match((Get-Content (Join-Path $root "src\Api\MultiplayerApi.cs") -Raw), 'ModVersion = "([^"]+)"').Groups[1].Value
$stage = Join-Path $OutDir "FamilyTimeMP-$version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
Copy-Item $dll $stage
Copy-Item (Join-Path $root "installer\*") $stage
Copy-Item (Join-Path $root "LICENSE") $stage
$zip = "$stage.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$stage\*" -DestinationPath $zip
Remove-Item $stage -Recurse -Force
Write-Host "Built $dll"
Write-Host "Packed $zip"
