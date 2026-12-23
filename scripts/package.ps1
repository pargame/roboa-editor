# Builds the release: two files that together install the app on any 64-bit Windows 10/11 PC without the .NET SDK or runtime.
#   dist\RoboaEditor.exe  what people download: a small setup that shows up at once, fetches the zip, installs it and starts the app
#   dist\RoboaEditor.zip  the app with its runtime, plugins and editors; installed apps update themselves from it
# The setup carries the address and the checksum of the zip of the same release, so both must be uploaded together.
# The names carry no version, which gives a stable releases/latest/download link.
# The version comes from Directory.Build.props unless -Version is given.
# -Channel alpha builds the pre-release app that scripts\alpha.ps1 installs. Its setup takes the zip from dist, and its version
# ends with the build time because the same version is built many times.
param([string]$Version, [string]$Channel)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\RoboaEditor.App\RoboaEditor.App.csproj'
$setup = Join-Path $root 'src\RoboaEditor.Setup\RoboaEditor.Setup.csproj'
$common = (dotnet msbuild $setup -p:Channel=$Channel -getProperty:Version -getProperty:AppName -getProperty:UpdateRepository | Out-String | ConvertFrom-Json).Properties
if (-not $Version) { $Version = $common.Version }
$appName = $common.AppName
$dist = Join-Path $root 'dist'
$folder = Join-Path $dist $appName
$zip = Join-Path $dist "$appName.zip"
$exe = Join-Path $dist "$appName.exe"
$built = Get-Date
if ($Channel -eq 'alpha') {
    $packageVersion = "$Version.$($built.ToString('MMddHHmm'))"
    $url = ([uri]$zip).AbsoluteUri
}
else {
    $packageVersion = $Version
    $url = "https://github.com/$($common.UpdateRepository)/releases/download/v$Version/$appName.zip"
}
foreach ($old in $folder, $zip, $exe) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force } }

dotnet publish $project -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o $folder --nologo -v q `
    -p:Channel=$Channel "-p:BuildStamp=$($built.ToString('MM-dd HH:mm'))" -p:ReadyToRunPlugins=true
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
# Windows PowerShell writes backslashes into zip entry names unless told otherwise.
[AppContext]::SetSwitch('Switch.System.IO.Compression.ZipFile.UseBackslash', $false)
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip)
Remove-Item -LiteralPath $folder -Recurse -Force

# The output goes to its own folder first: dotnet would leave other files next to the exe.
dotnet build $setup -c Release -o $folder --nologo -v q -p:Version=$Version -p:Channel=$Channel `
    -p:PackageVersion=$packageVersion "-p:PackageUrl=$url" "-p:PackageSha256=$((Get-FileHash -LiteralPath $zip).Hash)"
if ($LASTEXITCODE -ne 0) { throw 'dotnet build (setup) failed' }
Move-Item -LiteralPath (Join-Path $folder "$appName.exe") -Destination $exe
Remove-Item -LiteralPath $folder -Recurse -Force
Write-Host "Packaged $exe ($([math]::Round((Get-Item $exe).Length / 1KB)) KB) and $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"
