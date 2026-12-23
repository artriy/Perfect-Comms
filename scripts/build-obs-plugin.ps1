param(
    [string]$ObsRoot,
    [string]$ObsSource,
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$BuildDirectory,
    [switch]$SkipTests,
    [switch]$TestRuntimes
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sdk = Join-Path $root 'artifacts\obs-plugin-sdk'
if (-not $BuildDirectory) { $BuildDirectory = Join-Path $root 'artifacts\obs-plugin-build' }
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
if ($TestRuntimes -and $SkipTests) { throw 'Choose either -TestRuntimes or -SkipTests.' }

function Get-VerifiedArchive([string]$Version, [string]$Name, [string]$Hash) {
    New-Item -ItemType Directory -Force -Path $sdk | Out-Null
    $path = Join-Path $sdk $Name
    if (-not (Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -Uri "https://github.com/obsproject/obs-studio/releases/download/$version/$Name" -OutFile $path -MaximumRetryCount 2
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Hash) {
        throw "OBS SDK archive checksum mismatch: $path. Remove the invalid download and retry."
    }
    return $path
}

function Get-ObsRuntime([string]$Version, [string]$Hash, [string]$Folder) {
    $archive = Get-VerifiedArchive $Version "OBS-Studio-$Version-Windows-x64.zip" $Hash
    $runtime = Join-Path $sdk $Folder
    if (-not (Test-Path -LiteralPath (Join-Path $runtime 'bin\64bit\obs.dll'))) {
        Expand-Archive -LiteralPath $archive -DestinationPath $runtime
    }
    return $runtime
}

function Get-ObsSource([string]$Version, [string]$Hash) {
    $archive = Get-VerifiedArchive $Version "OBS-Studio-$Version-Sources.tar.gz" $Hash
    $sourceRoot = Join-Path $sdk 'source'
    $source = Join-Path $sourceRoot "obs-studio-$Version-sources"
    if (-not (Test-Path -LiteralPath (Join-Path $source 'libobs\obs-module.h'))) {
        New-Item -ItemType Directory -Force -Path $sourceRoot | Out-Null
        & tar -xf $archive -C $sourceRoot
        if ($LASTEXITCODE -ne 0) { throw 'Could not extract official OBS source archive.' }
    }
    return $source
}

if (-not $ObsRoot) {
    $ObsRoot = Get-ObsRuntime '32.2.2' '4d6e40e3ab155f56b30de517380566a206d74b63cdf5ad49aa596924768f97e1' 'runtime'
}
if (-not $ObsSource) {
    $ObsSource = Get-ObsSource '32.2.2' 'ec81fb66b03e75ddb3076b576f62679c39262e0e9960cef3e17a40dc5d68e6b4'
}
$ObsRoot = [IO.Path]::GetFullPath($ObsRoot)
$ObsSource = [IO.Path]::GetFullPath($ObsSource)
foreach ($file in @('obs.dll', 'obs-frontend-api.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $ObsRoot "bin\64bit\$file"))) {
        throw "Missing official OBS runtime dependency: $file"
    }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio C++ build tools and a Windows SDK.' }
$vs = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath)
if (-not $vs) { throw 'Visual Studio x64 C++ compiler is unavailable.' }
$toolVersion = (Get-Content -LiteralPath (Join-Path $vs 'VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt') -Raw).Trim()
$tools = Join-Path $vs "VC\Tools\MSVC\$toolVersion\bin\Hostx64\x64"
$imports = Join-Path $BuildDirectory 'imports'
New-Item -ItemType Directory -Force -Path $imports | Out-Null
function New-ObsImportLibrary([string]$Runtime, [string]$Name, [string]$Output) {
    $inventory = @(& (Join-Path $tools 'dumpbin.exe') /nologo /exports (Join-Path $Runtime "bin\64bit\$Name.dll"))
    if ($LASTEXITCODE -ne 0) { throw "Cannot inspect official OBS exports: $name" }
    $exports = @($inventory | ForEach-Object {
        if ($_ -match '^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]+\s+(\S+)') { $Matches[1] }
    })
    if ($exports.Count -eq 0) { throw "Official OBS binary exposes no importable symbols: $name" }
    $definition = Join-Path $imports "$Output.def"
    Set-Content -LiteralPath $definition -Encoding ascii -Value (@("LIBRARY $Name", 'EXPORTS') + $exports)
    & (Join-Path $tools 'lib.exe') /nologo /machine:x64 "/def:$definition" "/out:$(Join-Path $imports "$Output.lib")"
    if ($LASTEXITCODE -ne 0) { throw "Cannot generate official OBS import library: $Name" }
}

New-ObsImportLibrary $ObsRoot 'obs' 'obs'
New-ObsImportLibrary $ObsRoot 'obs-frontend-api' 'obs-frontend-api'
$source33 = ''
if ($TestRuntimes) {
    $runtime33 = Get-ObsRuntime '33.0.3' '18a68c325adbda6f6082d5281021a8d1e35a6432842800618e8690b71925c107' 'runtime-33.0.3'
    $source33 = Get-ObsSource '33.0.3' '784879e4ce0c5cc69a34bb6ae0ed7f0a7c5fad59950ba04c3b43614f1df41a0c'
    New-ObsImportLibrary $runtime33 'obs' 'obs33'
}

$buildTesting = if ($SkipTests) { 'OFF' } else { 'ON' }
& cmake -S (Join-Path $root 'native\obs-plugin') -B $BuildDirectory -A x64 `
    "-DOBS_SOURCE_DIR=$ObsSource" "-DOBS_LIBRARY=$(Join-Path $imports 'obs.lib')" `
    "-DOBS_33_SOURCE_DIR=$source33" "-DOBS_33_LIBRARY=$(Join-Path $imports 'obs33.lib')" `
    "-DOBS_FRONTEND_LIBRARY=$(Join-Path $imports 'obs-frontend-api.lib')" "-DBUILD_TESTING=$buildTesting"
if ($LASTEXITCODE -ne 0) { throw 'OBS plugin CMake configuration failed.' }
& cmake --build $BuildDirectory --config $Configuration --parallel
if ($LASTEXITCODE -ne 0) { throw 'OBS plugin compilation failed.' }
if (-not $SkipTests) {
    & ctest --test-dir $BuildDirectory -C $Configuration --output-on-failure --no-tests=error
    if ($LASTEXITCODE -ne 0) { throw 'OBS recording behavior tests failed.' }
}

function Test-ObsRuntime([string]$Runtime, [int]$Major, [string]$Install) {
    if (Get-Process | Where-Object ProcessName -In 'obs64','PerfectCommsAudio') {
        throw 'Close OBS Studio and Perfect Comms before running the named pipe tests.'
    }
    $bin = Join-Path $Install 'bin\64bit'
    New-Item -ItemType Directory -Force -Path $bin | Out-Null
    $runtimeBin = Join-Path $Runtime 'bin\64bit'
    $runner = "perfect-comms-obs-test-$Major.exe"
    Copy-Item -LiteralPath (Join-Path $BuildDirectory "$Configuration\$runner") -Destination $bin
    Copy-Item -LiteralPath (Join-Path $runtimeBin 'obs-frontend-api.dll') -Destination $bin -Force
    $priorPath = $env:PATH
    Push-Location -LiteralPath $bin
    try {
        $env:PATH = "$runtimeBin;$priorPath"
        & (Join-Path $bin $runner) ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
        if ($LASTEXITCODE -ne 0) { throw "OBS $Major packaged plugin test failed: $LASTEXITCODE" }
    }
    finally {
        $env:PATH = $priorPath
        Pop-Location
    }
}

$work = Join-Path $BuildDirectory ("package-" + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'stage'
$archive = Join-Path $root 'artifacts\PerfectComms-OBS-win-x64.zip'
try {
    & cmake --install $BuildDirectory --config $Configuration --prefix $stage
    if ($LASTEXITCODE -ne 0) { throw 'OBS plugin staging failed.' }
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $stage 'LGPL-2.1.txt')
    Copy-Item -LiteralPath (Join-Path $ObsSource 'COPYING') -Destination (Join-Path $stage 'GPL-2.0.txt')
    Copy-Item -LiteralPath (Join-Path $root 'native\obs-plugin\LICENSE-NOTICE.txt') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $root 'native\obs-plugin\README.md') -Destination $stage
    $package = Join-Path $work 'plugin.zip'
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $package
    $install = Join-Path $work 'install'
    Expand-Archive -LiteralPath $package -DestinationPath $install
    $plugin = 'plugins\perfect-comms-obs\perfect-comms-obs.dll'
    $expected = @($plugin, 'README.md', 'GPL-2.0.txt', 'LGPL-2.1.txt', 'LICENSE-NOTICE.txt')
    $files = Get-ChildItem -LiteralPath $install -Recurse -File | ForEach-Object {
        if (-not $_.Length) { throw "Empty plugin package file: $($_.Name)" }
        [IO.Path]::GetRelativePath($install, $_.FullName)
    }
    if (Compare-Object $expected $files -CaseSensitive) { throw 'Unexpected OBS package layout.' }
    if ($TestRuntimes) {
        $older = Join-Path $install 'obs-plugins\64bit'
        New-Item -ItemType Directory -Path $older -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $install $plugin) -Destination $older
        Test-ObsRuntime $runtime33 33 $install
        Test-ObsRuntime $ObsRoot 32 $install
    }
    Move-Item -LiteralPath $package -Destination $archive -Force
}
finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
Write-Host "OBS plugin package: $archive"
Write-Host 'OBS 33+: copy plugins into %ProgramData%\obs-studio (portable: OBS root). OBS 32: copy only the DLL into obs-plugins\64bit.'
