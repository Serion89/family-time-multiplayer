<#
.SYNOPSIS
  Opens every page of the interface in a test copy of the game and saves screenshots.
#>
param([Parameter(Mandatory)] [string]$GameDir, [Parameter(Mandatory)] [string]$OutDir, [int]$Width = 1600, [int]$Height = 900)
$ErrorActionPreference = "Stop"
Add-Type -ReferencedAssemblies System.Drawing @"
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class WindowPicture {
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Area area);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] struct Area { public int Left, Top, Right, Bottom; }
    public static void Save(IntPtr window, string path) {
        Area area; GetClientRect(window, out area);
        using (Bitmap picture = new Bitmap(area.Right, area.Bottom)) {
            using (Graphics graphics = Graphics.FromImage(picture)) {
                IntPtr target = graphics.GetHdc(); PrintWindow(window, target, 3); graphics.ReleaseHdc(target);
            }
            picture.Save(path);
        }
    }
}
"@
[WindowPicture]::SetProcessDPIAware() | Out-Null
New-Item -ItemType Directory -Force $OutDir | Out-Null
$sync = Join-Path $env:TEMP ("ftmp-ui-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory $sync | Out-Null
$env:FTMP_ROLE = "ui"; $env:FTMP_SYNC = $sync
$game = Start-Process (Join-Path $GameDir "FamilyTime.exe") -PassThru -ArgumentList "-screen-fullscreen 0 -screen-width $Width -screen-height $Height -logFile `"$GameDir\player.log`""
Remove-Item Env:FTMP_ROLE, Env:FTMP_SYNC
try {
    $deadline = (Get-Date).AddSeconds(90)
    $taken = @{}
    while ((Get-Date) -lt $deadline -and -not $game.HasExited) {
        foreach ($signal in Get-ChildItem $sync -Filter "shot_*.sig") {
            if ($taken[$signal.Name]) { continue }
            $taken[$signal.Name] = $true
            $game.Refresh()
            [WindowPicture]::Save($game.MainWindowHandle, (Join-Path $OutDir ($signal.BaseName.Substring(5) + ".png")))
        }
        Start-Sleep -Milliseconds 100
    }
}
finally { if (-not $game.HasExited) { $game.Kill() } }
Get-Content (Join-Path $sync "ui.txt")
Remove-Item $sync -Recurse -Force
