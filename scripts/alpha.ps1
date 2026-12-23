# Builds the alpha app and puts a shortcut to it on the desktop, next to the released one. Nobody else gets it:
# it checks no releases and registers no file types, and it keeps its own settings and single instance.
# When the alpha is good, release the same commit with scripts\package.ps1.
param([string]$Destination = [Environment]::GetFolderPath('Desktop'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'package.ps1') -Channel alpha
$built = Join-Path $root 'dist\RoboaEditorAlpha.exe'
# The desktop only gets a shortcut, made once and never touched again: Explorer moves the icon of a replaced exe to the next free slot.
$name = '로보아 에디터 알파'
# Not in the app's data folder: when that is missing, the first start copies the settings of the released app.
$folder = Join-Path $env:LOCALAPPDATA "Programs\$name"
$target = Join-Path $folder "$name.exe"
$null = New-Item -ItemType Directory -Force -Path $folder
if (Test-Path -LiteralPath $target) {
    # A running exe cannot be overwritten but can be moved aside. The app deletes it from there the next time it starts.
    try { Remove-Item -LiteralPath $target -Force }
    catch {
        $aside = Join-Path $env:LOCALAPPDATA 'RoboaEditorAlpha\Replaced'
        $null = New-Item -ItemType Directory -Force -Path $aside
        [IO.Directory]::Move($target, (Join-Path $aside "$([guid]::NewGuid().ToString('N')).old"))
    }
}
Copy-Item -LiteralPath $built -Destination $target
$link = Join-Path $Destination "$name.lnk"
if (-not (Test-Path -LiteralPath $link)) {
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
    $shortcut.TargetPath = $target
    $shortcut.WorkingDirectory = $folder
    $shortcut.Save()
}
# The first start unpacks the exe and has every part of it scanned, which takes a while. Do that now through the MCP server,
# which starts the whole app on a desktop nobody sees. That app closes by itself a minute later.
$start = New-Object Diagnostics.ProcessStartInfo $target, '--mcp'
$start.UseShellExecute = $false; $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.CreateNoWindow = $true
$clock = [Diagnostics.Stopwatch]::StartNew()
$process = [Diagnostics.Process]::Start($start)
$process.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"alpha","version":"1"}}}')
$null = $process.StandardOutput.ReadLine()
$process.StandardInput.WriteLine('{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_state","arguments":{}}}')
$null = $process.StandardOutput.ReadLine()
$process.StandardInput.Close(); $process.WaitForExit()
Write-Host "Placed $target (first start took $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s)"
