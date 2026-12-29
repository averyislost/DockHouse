# Makes everything a DockHouse release needs, in dist\<version>. Uploads nothing. Started by make-release.cmd.
# -Test makes the "DockHouse Installer Test" installer instead, in dist\test, and skips the git checks.
# -TestVersion 0.7.1 (with -Test) gives it another version, to try updating.
# -Replace makes a version again that is already on GitHub (only to replace a release almost nobody has downloaded yet).
param([switch]$Test, [string]$TestVersion, [switch]$Replace)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $root

function Stop-Release([string]$why) { Write-Host ''; Write-Host " Stopped: $why" -ForegroundColor Red; exit 1 }
function Test-Step([string]$what) { if ($LASTEXITCODE -ne 0) { Stop-Release "$what didn't work. Send the lines above to Claude." } }

$version = ([xml](Get-Content 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
if ($Test -and $TestVersion) { $version = $TestVersion }
if ($version -notmatch '^\d+\.\d+\.\d+$') { Stop-Release "the version in Directory.Build.props isn't three numbers: $version" }
Write-Host " DockHouse $version"

# --- 1. Is everything here? ---
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { Stop-Release 'Inno Setup 6 is not installed (https://jrsoftware.org/isdl.php).' }
$dotnet = (Get-Command dotnet).Source
if (-not (& $dotnet --list-sdks | Where-Object { $_ -match '^[1-9][0-9]\.' })) { Stop-Release 'the .NET 10 SDK is not installed.' }
$needed = 'tools\ffmpeg\ffmpeg.exe', 'tools\ffmpeg\LICENSE', 'tools\ffmpeg\README.txt', 'tools\ffmpeg\build-ffmpeg.sh',
    'tools\ffmpeg\source\ffmpeg-9.1.tar.xz', 'tools\ffmpeg\source\lame-3.100.tar.gz', 'tools\release\source\taglib-sharp-2.3.0.zip',
    'tools\release\licences\NAudio-LICENSE.txt', 'tools\release\licences\TagLibSharp-LICENSE.txt'
foreach ($file in $needed) { if (-not (Test-Path $file)) { Stop-Release "$file is missing." } }
if (-not $Test) {
    if (& git status --porcelain) { Stop-Release 'there are changes that are not committed yet. Commit them first, so the source matches the program.' }
    $tags = & git ls-remote --tags origin "v$version"
    Test-Step 'Asking GitHub for the released versions'
    if (-not $Replace -and ($tags -or (& git tag -l "v$version"))) { Stop-Release "version $version has been released already. Raise <Version> in Directory.Build.props." }
}

# --- 2. The app ---
$out = Join-Path $root $(if ($Test) { 'dist\test' } else { "dist\$version" })
$app = Join-Path $root 'dist\app'
foreach ($folder in $out, $app) { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } ; New-Item -ItemType Directory $folder | Out-Null }
Write-Host ' Building the app...'
& $dotnet publish 'src\DockHouse.App\DockHouse.App.csproj' -c Release -r win-x64 --self-contained true "-p:Version=$version" -o $app --nologo -v quiet
Test-Step 'Building the app'
Remove-Item (Join-Path $app '*.pdb')   # for debugging only, and they hold this PC's folder names
Copy-Item 'tools\ffmpeg\ffmpeg.exe' $app
Copy-Item 'tools\ffmpeg\LICENSE' (Join-Path $app 'ffmpeg-LICENSE.txt')
Copy-Item 'tools\ffmpeg\README.txt' (Join-Path $app 'ffmpeg-README.txt')
Copy-Item 'LICENSE' (Join-Path $app 'LICENSE.txt')
Copy-Item 'NOTICE.md' $app
Copy-Item 'tools\release\licences\*.txt' $app
$dotnetFolder = Split-Path $dotnet
Copy-Item (Join-Path $dotnetFolder 'LICENSE.txt') (Join-Path $app 'dotnet-LICENSE.txt')
Copy-Item (Join-Path $dotnetFolder 'ThirdPartyNotices.txt') (Join-Path $app 'dotnet-ThirdPartyNotices.txt')

# Nothing personal goes out: the program must not hold this PC's folder names, so not the user name either.
$latin = [Text.Encoding]::GetEncoding(28591)
foreach ($file in Get-ChildItem $app -File | Where-Object { $_.Name -like 'DockHouse*' -or $_.Name -like 'ffmpeg*' }) {
    if ($latin.GetString([IO.File]::ReadAllBytes($file.FullName)).IndexOf($env:USERNAME, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Stop-Release "$($file.Name) has this PC's user name in it (see PathMap in Directory.Build.props)."
    }
}

# --- 3. The installer ---
Write-Host ' Making the installer...'
$options = @("/DAppVersion=$version", "/DSource=$app", "/DOutput=$out", '/Qp')
if ($Test) { $options += '/DTestBuild' }
& $iscc @options 'tools\release\dockhouse.iss'
Test-Step 'Making the installer'
if ($Test) { Write-Host " Done: $out" -ForegroundColor Green; exit 0 }

# --- 4. The sources (GPL and LGPL) and the checksums ---
Write-Host ' Gathering the source code...'
& git archive --format=zip "--prefix=DockHouse-$version/" -o (Join-Path $out "DockHouse-$version-source.zip") HEAD
Test-Step 'Packing the source code'
Compress-Archive -Path 'tools\ffmpeg\source\ffmpeg-9.1.tar.xz', 'tools\ffmpeg\source\lame-3.100.tar.gz', 'tools\ffmpeg\build-ffmpeg.sh', 'tools\ffmpeg\README.txt', 'tools\release\source\taglib-sharp-2.3.0.zip' `
    -DestinationPath (Join-Path $out 'third-party-source.zip') -CompressionLevel NoCompression
$sums = Get-ChildItem $out -File | Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
[IO.File]::WriteAllText((Join-Path $out 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"))
Remove-Item $app -Recurse -Force

Write-Host ''
Write-Host " Done. Nothing was uploaded. The files for the GitHub release v$version are in:" -ForegroundColor Green
Write-Host "   $out"
Get-ChildItem $out | ForEach-Object { '   {0,-42} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
