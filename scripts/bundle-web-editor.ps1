# Bundles one of our own web pages (web\<Name>) that the app shows in a WebView2 into Destination:
#   word-editor    the Word (DOCX) editor, docx-editor.dev (Apache-2.0) with React
#   model-viewer   the 3D model (STEP, 3MF) viewer, occt-import-js (LGPL-2.1) with three.js (MIT)
# npm ci installs the exact versions in package-lock.json, whose integrity hashes npm checks. Needs Node.js.
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$project = Join-Path (Split-Path $PSScriptRoot -Parent) "web\$Name"
Push-Location $project
try {
    # Install only when the lock file changed since the last install; a rebuild after a source edit just bundles again.
    $installed = Join-Path $project 'node_modules\.package-lock.json'
    if (-not (Test-Path $installed) -or (Get-Item 'package-lock.json').LastWriteTimeUtc -gt (Get-Item $installed).LastWriteTimeUtc) {
        npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
    }
    npm.cmd run build -- $Destination
    if ($LASTEXITCODE -ne 0) { throw "$Name build failed" }
}
finally {
    Pop-Location
}
