<#
.SYNOPSIS
  Builds and runs tests/Logic.cs. No game is started: only its assemblies are referenced. Needs Python.
.EXAMPLE
  .\tests\logic.ps1 -GameDir C:\test\host
#>
param([Parameter(Mandatory)] [string]$GameDir)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot
$managed = Join-Path $GameDir "FamilyTime_Data\Managed"
$out = Join-Path $env:TEMP ("ftmp-logic-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory $out | Out-Null
try {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    $sdks = @($(if ($dotnet) { Split-Path $dotnet.Source })) + @(Get-ChildItem "$env:ProgramFiles\Unity\Hub\Editor\*\Editor\Data\DotNetSdk" -Directory -ErrorAction SilentlyContinue | ForEach-Object FullName)
    $csc = $sdks | Where-Object { $_ } | ForEach-Object { Get-ChildItem (Join-Path $_ "sdk\*\Roslyn\bincore\csc.dll") -ErrorAction SilentlyContinue } | Select-Object -Last 1
    if (-not $csc) { throw "No .NET SDK found." }
    $sdk = $csc.FullName -replace '\\sdk\\[^\\]+\\Roslyn\\bincore\\csc\.dll$', ''
    $framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    $unity = "UnityEngine.CoreModule.dll", "Unity.Mathematics.dll" | ForEach-Object { Join-Path $managed $_ }
    $refs = @("$framework\mscorlib.dll", "$framework\System.dll", "$framework\System.Core.dll", "$framework\netstandard.dll") + $unity
    $sources = "tests\Logic.cs", "src\Net\Bytes.cs", "src\Net\Upnp.cs", "src\Players\MotionBuffer.cs", "src\Core\Log.cs", "src\Sync\StationMath.cs", "src\Sync\CreatureRules.cs", "src\Sync\PupPath.cs", "src\Sync\FamilyBook.cs", "src\Players\UncleWord.cs", "src\Players\MamaPaint.cs" | ForEach-Object { Join-Path $root $_ }
    & "$sdk\dotnet.exe" $csc.FullName /nologo /langversion:7.3 /nostdlib+ /noconfig /nowarn:1701 "/out:$out\Logic.exe" @($refs | ForEach-Object { "/r:$_" }) @sources
    if ($LASTEXITCODE) { throw "The compiler reported errors." }
    Copy-Item $unity $out
    & "$out\Logic.exe" (Get-Command python).Source (Join-Path $PSScriptRoot "fake_igd.py")
    $code = $LASTEXITCODE
}
finally { Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue }
exit $code
