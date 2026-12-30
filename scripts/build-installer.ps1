[CmdletBinding()]
param(
    [string]$DotnetExe = '',
    [string]$HookDll = 'dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll',
    [string]$ReleaseVersion = '',
    [string]$Configuration = 'Release',
    [switch]$SkipHookBuild,
    [switch]$IncludeZip
)

# One-command, repo-relative build: native Hook -> release app/ -> MSI.
# Final artifact: dist\WinControlBar-Setup-x64.msi (+ .sha256).
# Requirements: VS 2022 Build Tools (MSVC + Windows SDK, or WCB_VSDEV),
# .NET SDK 10.0.x (default .runtime\dotnet\dotnet.exe, or on PATH / -DotnetExe),
# first restore of WiX packages needs NuGet access (cached in .runtime\nuget).

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ScriptDir = $PSScriptRoot
$RepoRoot = [IO.Path]::GetFullPath((Join-Path $ScriptDir '..')).TrimEnd('\')

function Resolve-RepoPath([string]$Value) {
    if ([IO.Path]::IsPathRooted($Value)) { return [IO.Path]::GetFullPath($Value) }
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot $Value))
}

function Resolve-DotnetExe {
    if (-not [string]::IsNullOrWhiteSpace($DotnetExe)) {
        $explicit = Resolve-RepoPath $DotnetExe
        if (-not (Test-Path -LiteralPath $explicit -PathType Leaf)) { throw "DotnetExe not found: $explicit" }
        return $explicit
    }
    $local = Join-Path $RepoRoot '.runtime\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $local -PathType Leaf) { return $local }
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { return $cmd.Source }
    throw '.NET SDK 10.0.x not found. Put it at .runtime\dotnet or pass -DotnetExe.'
}

function Get-RepoProductVersion {
    $versionFile = Join-Path $RepoRoot 'version.json'
    if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) {
        throw ('Product version source not found: ' + $versionFile)
    }
    try {
        $doc = [IO.File]::ReadAllText($versionFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
        $value = [string]$doc.version
    } catch {
        throw ('Unable to parse version.json: ' + $_.Exception.Message)
    }
    if ($value -notmatch '^\d+\.\d+\.\d+$') {
        throw ('version.json version must be stable x.y.z SemVer, got: ' + $value)
    }
    return $value
}

$explicitReleaseVersion = -not [string]::IsNullOrWhiteSpace($ReleaseVersion)
$versionSource = 'version.json'
if (-not $explicitReleaseVersion) {
    $ReleaseVersion = Get-RepoProductVersion
} else {
    $versionSource = '-ReleaseVersion override'
    if ($ReleaseVersion -notmatch '^\d+\.\d+\.\d+$') {
        throw ('ReleaseVersion must be stable x.y.z SemVer, got: ' + $ReleaseVersion)
    }
}

$dotnet = Resolve-DotnetExe
Write-Host ('repo   : ' + $RepoRoot)
Write-Host ('dotnet : ' + $dotnet)
Write-Host ('version: ' + $ReleaseVersion + ' (' + $versionSource + ')')

# 1) Native Hook (optional reuse with -SkipHookBuild)
if (-not $SkipHookBuild) {
    $hookDir = Join-Path $RepoRoot 'src\renderer-v2\Hook'
    Write-Host '=== 1/3 Building native Hook (x64) ==='
    Push-Location $hookDir
    try {
        & cmd.exe /c 'build_hook.bat x64'
        if ($LASTEXITCODE -ne 0) { throw ('Hook build failed, exit=' + $LASTEXITCODE) }
    } finally { Pop-Location }
} else {
    Write-Host '=== 1/3 Hook build skipped (-SkipHookBuild) ==='
}

$hookPath = Resolve-RepoPath $HookDll
if (-not (Test-Path -LiteralPath $hookPath -PathType Leaf)) { throw ('HookDll not found: ' + $hookPath) }

# 2) Publish self-contained App + native Hub + catalog into .runtime\release-v4\app
Write-Host '=== 2/3 Building release app payload ==='
$releaseDir = Join-Path $RepoRoot '.runtime\release-v4'
$relArgs = @(
    '-NoProfile', '-ExecutionPolicy', 'Bypass',
    '-File', (Join-Path $RepoRoot 'scripts\build-release.ps1'),
    '-HookDll', $hookPath,
    '-OutputDir', $releaseDir,
    '-DotnetExe', $dotnet,
    '-Configuration', $Configuration
)
if ($explicitReleaseVersion) { $relArgs += @('-ReleaseVersion', $ReleaseVersion) }
if ($IncludeZip) { $relArgs += '-CreateZip' }
& powershell.exe @relArgs
if ($LASTEXITCODE -ne 0) { throw ('build-release.ps1 failed, exit=' + $LASTEXITCODE) }

$appDir = Join-Path $releaseDir 'app'
if (-not (Test-Path -LiteralPath $appDir -PathType Container)) { throw ('Release app dir missing: ' + $appDir) }

# 3) WiX Toolset v5 MSI (per-machine x64 installer)
Write-Host '=== 3/3 Building MSI ==='
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_HOME = Join-Path $RepoRoot '.runtime\dotnet-home'
$env:NUGET_PACKAGES = Join-Path $RepoRoot '.runtime\nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
New-Item -ItemType Directory -Force -Path (Join-Path $RepoRoot 'dist') | Out-Null
$msi = Join-Path $RepoRoot 'dist\WinControlBar-Setup-x64.msi'
if (Test-Path -LiteralPath $msi) { Remove-Item -LiteralPath $msi -Force }
$wixproj = Join-Path $RepoRoot 'installer\WinControlBar.Installer.wixproj'
& $dotnet build $wixproj -c $Configuration --no-incremental --nologo "-p:ProductVersion=$ReleaseVersion" "-p:ReleaseDir=$appDir"
if ($LASTEXITCODE -ne 0) { throw ('WiX MSI build failed, exit=' + $LASTEXITCODE) }
if (-not (Test-Path -LiteralPath $msi -PathType Leaf)) { throw ('MSI not produced: ' + $msi) }

$hash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $msi).Length
[IO.File]::WriteAllText(($msi + '.sha256'), ($hash + '  WinControlBar-Setup-x64.msi' + "`n"), [Text.UTF8Encoding]::new($false))
Write-Host ''
Write-Host '=== BUILD COMPLETE ==='
Write-Host ('MSI    : ' + $msi)
Write-Host ('Size   : ' + $size + ' bytes')
Write-Host ('SHA256 : ' + $hash)
Write-Host ('AppDir : ' + $appDir)
