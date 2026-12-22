# Builds the Hangul (HWP/HWPX) editor that the app shows in a WebView2: rhwp-studio (MIT, github.com/edwardkim/rhwp),
# bundled the way rhwp's Chrome extension bundles it, plus the @rhwp/editor bridge. rhwp publishes no ready-made studio
# for this version, so the sources come from the pinned commit and the engine (wasm) from npm. The commit, the npm
# packages and rhwp's own package-lock.json pin every file; a download that does not match is refused. Needs git and Node.js.
# Keep $version equal to RhwpTool.Version, so the editor and the page view break pages alike.
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$version = '0.9.2'
$repository = 'https://github.com/edwardkim/rhwp.git'
$commit = 'c5208776a4d6c53eb228ad240a5253f79934eb19'
$packages = @(
    @{ Name = 'core'; Sha256 = '607faece75f24926e4264573a1507969e49991759a8a644801cdf211e221712b' },
    @{ Name = 'editor'; Sha256 = '1f3a7fc71c0e4aaa078377cf45468274dcab6e79239bff762d95e1fd9245032a' }
)
$sources = @('/rhwp-studio/', '!/rhwp-studio/e2e/', '!/rhwp-studio/tests/', '!/rhwp-studio/public/samples/', '/rhwp-chrome/', '/rhwp-shared/',
    '/npm/editor/', '/npm/hwpctrl-ocx/', '/vendor/npm/', '/src/renderer/*.sksl', '/assets/fonts/', '/THIRD_PARTY_LICENSES.md', '/LICENSE')

function Invoke-Native([string]$What, [scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("hangul-editor-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach ($p in $packages) {
        $file = Join-Path $work "$($p.Name).tgz"
        $url = "https://registry.npmjs.org/@rhwp/$($p.Name)/-/$($p.Name)-$version.tgz"
        Invoke-WebRequest $url -OutFile $file -UseBasicParsing -Headers @{ 'User-Agent' = 'roboa-editor-build' }
        $hash = (Get-FileHash $file -Algorithm SHA256).Hash
        if ($hash -ne $p.Sha256) { throw "${url}: SHA-256 $hash does not match the pinned $($p.Sha256)" }
        $folder = Join-Path $work $p.Name
        New-Item -ItemType Directory -Path $folder | Out-Null
        # Windows' own tar; a tar from another toolchain on PATH may not understand drive letters.
        Invoke-Native "extracting $($p.Name)" { & (Join-Path $env:SystemRoot 'System32\tar.exe') -xzf $file -C $folder }
    }

    # Only the folders the bundle needs; the whole repository is several gigabytes.
    $src = Join-Path $work 'src'
    Invoke-Native 'git init' { git init -q $src }
    Invoke-Native 'git config' { git -C $src config core.longpaths true }
    Invoke-Native 'git config' { git -C $src config core.autocrlf false }
    Invoke-Native 'git remote' { git -C $src remote add origin $repository }
    Invoke-Native 'git sparse-checkout' { git -C $src sparse-checkout set --no-cone @sources }
    Invoke-Native 'git fetch' { git -C $src fetch -q --depth 1 --filter=blob:none origin $commit }
    Invoke-Native 'git checkout' { git -C $src -c advice.detachedHead=false checkout -q FETCH_HEAD }
    Move-Item (Join-Path $work 'core\package') (Join-Path $src 'pkg')

    $studio = Join-Path $src 'rhwp-studio'
    $chrome = Join-Path $src 'rhwp-chrome'
    foreach ($project in @($studio, $chrome)) {
        Push-Location $project
        try { Invoke-Native "npm ci in $project" { npm.cmd ci --ignore-scripts --no-audit --no-fund --loglevel=error } }
        finally { Pop-Location }
    }
    Push-Location $studio
    try { Invoke-Native 'studio build' { node node_modules\vite\bin\vite.js build --config ..\rhwp-chrome\vite.config.ts --logLevel warn } }
    finally { Pop-Location }

    # What rhwp-chrome\build.mjs adds to the bundle, without the parts that only make sense inside a browser extension.
    $out = Join-Path $chrome 'dist'
    $public = Join-Path $studio 'public'
    Move-Item (Join-Path $out 'index.html') (Join-Path $out 'viewer.html')
    foreach ($name in @('theme-init.js', 'locale-init.js', 'print.html', 'favicon.ico')) { Copy-Item (Join-Path $public $name) $out }
    foreach ($name in @('images', 'icons', 'fonts', 'roboa-editor-bridge')) { New-Item -ItemType Directory -Path (Join-Path $out $name) | Out-Null }
    Copy-Item (Join-Path $public 'images\icon_small_ko*.svg') (Join-Path $out 'images')
    Copy-Item (Join-Path $chrome 'icons\*.png') (Join-Path $out 'icons')
    Copy-Item (Join-Path $public 'icons\icon-256.png') (Join-Path $out 'icons')
    $fonts = Join-Path $src 'assets\fonts'
    Copy-Item (Join-Path $fonts '*.woff2'), (Join-Path $fonts '*-OFL.txt') (Join-Path $out 'fonts')
    Copy-Item (Join-Path $fonts 'licenses') (Join-Path $out 'fonts') -Recurse
    Copy-Item (Join-Path $src 'THIRD_PARTY_LICENSES.md') $out
    Copy-Item (Join-Path $src 'LICENSE') (Join-Path $out 'LICENSE-rhwp.txt')
    Copy-Item (Join-Path $work 'editor\package\*.js'), (Join-Path $work 'editor\package\LICENSE') (Join-Path $out 'roboa-editor-bridge')
    Set-Content (Join-Path $out 'VERSION.txt') -Encoding ascii -Value "rhwp-studio $version ($commit), @rhwp/core $version, @rhwp/editor $version"

    foreach ($name in @('viewer.html', 'print.html', 'theme-init.js', 'locale-init.js', 'fonts\licenses', 'roboa-editor-bridge\index.js')) {
        if (-not (Test-Path (Join-Path $out $name))) { throw "$name is missing from the built editor" }
    }
    Remove-Item $Destination -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Split-Path $Destination -Parent) | Out-Null
    Move-Item $out $Destination
    Write-Host "hangul editor -> $Destination"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
