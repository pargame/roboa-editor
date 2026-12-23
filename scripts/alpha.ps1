# Builds the alpha app and installs it the way a person would install a release, so the setup is tried every time.
# Nobody else gets it: it checks no releases and registers no file types, and it keeps its own settings and single instance.
# When the alpha is good, release the same commit with scripts\package.ps1.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'package.ps1') -Channel alpha
$setup = Join-Path $root 'dist\RoboaEditorAlpha.exe'
# As an MCP server the setup installs without a window and starts the whole app on a desktop nobody sees, which closes by itself
# a minute later. That also gets every part of the app scanned now instead of when it is first opened.
$start = New-Object Diagnostics.ProcessStartInfo $setup, '--mcp'
$start.UseShellExecute = $false; $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.CreateNoWindow = $true
$clock = [Diagnostics.Stopwatch]::StartNew()
$process = [Diagnostics.Process]::Start($start)
$process.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"alpha","version":"1"}}}')
if (-not $process.StandardOutput.ReadLine()) { throw 'the setup could not install the app' }
$process.StandardInput.WriteLine('{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_state","arguments":{}}}')
$null = $process.StandardOutput.ReadLine()
$process.StandardInput.Close(); $process.WaitForExit()
Write-Host "Installed the alpha (install and first start took $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s)"
