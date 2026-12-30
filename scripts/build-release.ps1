[CmdletBinding()]
param(
    [string]$HookDll = '',
    [string]$ExpectedHookSha256 = '',
    [string]$OutputDir = '',
    [string]$DotnetExe = '',
    [string]$Configuration = 'Release',
    [string]$ReleaseVersion = '',
    [switch]$CreateZip,
    [string]$LogFile = ''
)

# Build a verifiable WinControlDeck v4 release package (native C# Hub + thin App).
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.
#
# Defaults:
#   -HookDll   artifacts/build/WinControlBar.Hook-v4-p5-1.dll
#   -OutputDir .runtime/release-v4   (ignored by .gitignore; not committed)
#
# Package layout:
#   app/  self-contained x64 App + final Hook + renderer/catalog.json + 5 native Hub files
#         (WinControlBar.Hub.exe/dll/Core.dll/deps.json/runtimeconfig.json share App's .NET runtime)
#   README.md, KNOWN-LIMITATIONS.md, RELEASE-MANIFEST.json, SHA256SUMS.txt
#
# There is no Python Hub, Python SDK, example Provider or launcher in the package.
# The script never commits. It fails with a non-zero exit code on any error.

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ScriptDir = $PSScriptRoot
$RepoRoot = [IO.Path]::GetFullPath((Join-Path $ScriptDir '..')).TrimEnd('\')
$script:LogPath = $null

function Write-Log {
    param([string]$Message = '')
    $ts = (Get-Date).ToString('HH:mm:ss')
    $line = '[' + $ts + '] ' + $Message
    Write-Host $line
    if ($script:LogPath) {
        [IO.File]::AppendAllText($script:LogPath, $line + "`r`n", [Text.UTF8Encoding]::new($false))
    }
}

function Write-Section {
    param([string]$Message)
    Write-Log ''
    Write-Log ('=== ' + $Message + ' ===')
}

function Resolve-RepoPath([string]$PathValue) {
    if ([IO.Path]::IsPathRooted($PathValue)) {
        return [IO.Path]::GetFullPath($PathValue)
    }
    return [IO.Path]::GetFullPath((Join-Path $RepoRoot $PathValue))
}

function Get-RelativeSlashPath([string]$Root, [string]$FullPath) {
    $prefix = $Root.TrimEnd('\') + '\'
    if (-not $FullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Path is outside root: ' + $FullPath)
    }
    return $FullPath.Substring($prefix.Length).Replace('\', '/')
}

function Get-Sha256([string]$PathValue) {
    return (Get-FileHash -LiteralPath $PathValue -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Write-Utf8NoBom([string]$PathValue, [string]$Text) {
    $parent = Split-Path -Parent $PathValue
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    [IO.File]::WriteAllText($PathValue, $Text, [Text.UTF8Encoding]::new($false))
}

function Read-Utf8Text([string]$PathValue) {
    return [IO.File]::ReadAllText($PathValue, [Text.Encoding]::UTF8)
}

function Get-FirstMatch([string]$Text, [string]$Pattern, [string]$Description) {
    $m = [regex]::Match($Text, $Pattern)
    if (-not $m.Success) {
        throw ('Unable to parse ' + $Description + ' (pattern: ' + $Pattern + ')')
    }
    return $m.Groups[1].Value
}

function Invoke-Capture {
    param([string]$FilePath, [string[]]$Arguments, [string]$WorkingDirectory = $RepoRoot)
    # Windows GUI subsystem executables (WinControlBar.Hub.exe) do not block
    # PowerShell's call operator and produce no captured stdout there. Always
    # spawn through Process with redirected pipes and wait for exit so both
    # console tools and the WinExe Hub return their real exit code and output.
    $quoted = @($Arguments | ForEach-Object {
        $arg = [string]$_
        if ($arg -match '[\s"]') { '"' + ($arg -replace '"', '\"') + '"' } else { $arg }
    })
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $FilePath
    $psi.Arguments = ($quoted -join ' ')
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $proc = [System.Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    try {
        [void]$proc.Start()
        $outTask = $proc.StandardOutput.ReadToEndAsync()
        $errTask = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit(30000)) {
            try { $proc.Kill() } catch { }
            throw ('Timed out waiting for ' + $FilePath)
        }
        [void]$proc.WaitForExit()
        $out = $outTask.GetAwaiter().GetResult()
        [void]$errTask.GetAwaiter().GetResult()
        return [pscustomobject]@{ ExitCode = $proc.ExitCode; Text = $out.Trim() }
    } finally {
        $proc.Dispose()
    }
}

function Invoke-NativeLogged {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$WorkingDirectory = $RepoRoot
    )
    Write-Log ('  > ' + $FilePath + ' ' + ($Arguments -join ' '))
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $code = 1
    try {
        Push-Location -LiteralPath $WorkingDirectory
        try {
            & $FilePath @Arguments 2>&1 | ForEach-Object {
                if ($_ -is [System.Management.Automation.ErrorRecord]) {
                    $line = [string]$_.Exception.Message
                } else {
                    $line = [string]$_
                }
                if ($null -eq $line) { $line = '' }
                Write-Log ('  ' + $line)
            }
            $code = $LASTEXITCODE
        } finally {
            Pop-Location
        }
    } finally {
        $ErrorActionPreference = $old
    }
    if ($code -ne 0) {
        throw ('Native command failed with exit code ' + $code + ': ' + $FilePath)
    }
}

function Remove-TreeForce([string]$PathValue) {
    if (Test-Path -LiteralPath $PathValue) {
        Get-ChildItem -LiteralPath $PathValue -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
            try { $_.Attributes = [IO.FileAttributes]::Normal } catch { }
        }
        Remove-Item -LiteralPath $PathValue -Recurse -Force
    }
    if (Test-Path -LiteralPath $PathValue) { throw ('Failed to remove directory: ' + $PathValue) }
}

# Resolve log path first so early errors are recorded when -LogFile is used.
if ($LogFile) {
    $script:LogPath = Resolve-RepoPath $LogFile
    $logParent = Split-Path -Parent $script:LogPath
    if ($logParent -and -not (Test-Path -LiteralPath $logParent)) {
        New-Item -ItemType Directory -Force -Path $logParent | Out-Null
    }
    [IO.File]::WriteAllText($script:LogPath, '', [Text.UTF8Encoding]::new($false))
}

$hubStage = $null
$hubStageRoot = Join-Path $RepoRoot '.runtime'
try {
    # -----------------------------------------------------------------------
    Write-Section 'Step 1/10 - Resolve inputs and prerequisites'
    if (-not $HookDll) { $HookDll = 'artifacts/build/WinControlBar.Hook-v4-p5-1.dll' }
    if (-not $OutputDir) { $OutputDir = '.runtime/release-v4' }
    if ($Configuration -notmatch '^(Release|Debug)$') { throw ('Unsupported Configuration: ' + $Configuration) }

    # Single product-version source: repository-root version.json. An explicit
    # -ReleaseVersion parameter still overrides it for candidate builds, and is
    # passed to dotnet publish so assembly/MSI/manifest versions stay coherent.
    $versionFile = Join-Path $RepoRoot 'version.json'
    if (-not (Test-Path -LiteralPath $versionFile -PathType Leaf)) { throw ('Product version source missing: ' + $versionFile) }
    try {
        $versionDoc = (Read-Utf8Text $versionFile) | ConvertFrom-Json
        $repoVersion = [string]$versionDoc.version
    } catch {
        throw ('Unable to parse version.json: ' + $_.Exception.Message)
    }
    if ($repoVersion -notmatch '^\d+\.\d+\.\d+$') {
        throw ('version.json version must be stable x.y.z SemVer, got: ' + $repoVersion)
    }
    $versionSource = 'version.json'
    if ([string]::IsNullOrWhiteSpace($ReleaseVersion)) {
        $ReleaseVersion = $repoVersion
    } else {
        $versionSource = '-ReleaseVersion override'
    }
    if ($ReleaseVersion -notmatch '^\d+\.\d+\.\d+$') {
        throw ('Invalid ReleaseVersion (expected stable x.y.z SemVer): ' + $ReleaseVersion)
    }

    $hookPath = Resolve-RepoPath $HookDll
    $outputFull = (Resolve-RepoPath $OutputDir).TrimEnd('\')
    if ([string]::IsNullOrWhiteSpace($outputFull)) { throw 'OutputDir resolved to an empty path' }
    if ($outputFull -ieq $RepoRoot) { throw ('Refusing to use repository root as OutputDir: ' + $outputFull) }
    if ($outputFull -match '^[A-Za-z]:\\?$') { throw ('Refusing to use a drive root as OutputDir: ' + $outputFull) }
    if ($RepoRoot.StartsWith($outputFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Refusing OutputDir that contains the repository: ' + $outputFull)
    }
    if ($outputFull.StartsWith($RepoRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
        $relOut = $outputFull.Substring($RepoRoot.Length + 1).Replace('\', '/')
        $outSegs = @($relOut.Split('/'))
        $allowedOut = $false
        if (($outSegs[0] -eq '.runtime') -and ($outSegs.Count -ge 2)) { $allowedOut = $true }
        if (($outSegs[0] -eq 'dist') -and ($outSegs.Count -ge 2)) { $allowedOut = $true }
        if (($outSegs[0] -eq 'artifacts') -and ($outSegs.Count -ge 2) -and (($outSegs[1] -like 'publish-v4*') -or ($outSegs[1] -like 'release-*'))) { $allowedOut = $true }
        if (-not $allowedOut) {
            throw ('OutputDir inside the repository must be under .runtime/, dist/, artifacts/publish-v4*/ or artifacts/release-*/ ; got: ' + $relOut)
        }
    } else {
        Write-Log ('WARNING: OutputDir is outside the repository: ' + $outputFull)
    }

    if ([string]::IsNullOrWhiteSpace($DotnetExe)) {
        $dotnetExe = Join-Path $RepoRoot '.runtime\dotnet\dotnet.exe'
    } else {
        $dotnetExe = Resolve-RepoPath $DotnetExe
    }
    $appCsproj = Join-Path $RepoRoot 'src\app-v3\WinControlBar.App.csproj'
    $hubCsproj = Join-Path $RepoRoot 'src\hub-native\WinControlBar.Hub\WinControlBar.Hub.csproj'
    $hubCoreDir = Join-Path $RepoRoot 'src\hub-native\WinControlBar.Hub.Core'
    $hubOptionsSrc = Join-Path $hubCoreDir 'Models\HubOptions.cs'
    $v4CatalogSrc = Join-Path $hubCoreDir 'Runtime\V4Catalog.cs'
    $v4ValidatorSrc = Join-Path $hubCoreDir 'Validation\ControlV4Validator.cs'
    $legacyConstantsSrc = Join-Path $RepoRoot 'src\deckhub2\constants.py'
    $catalogSrc = Join-Path $RepoRoot 'renderer\catalog\catalog.json'
    $verifyScript = Join-Path $RepoRoot 'scripts\verify-release.ps1'
    $templateDir = Join-Path $RepoRoot 'scripts\templates'

    foreach ($requiredPath in @($dotnetExe, $appCsproj, $hubCsproj, $hubOptionsSrc, $v4CatalogSrc,
                                 $v4ValidatorSrc, $legacyConstantsSrc, $hookPath, $catalogSrc,
                                 $verifyScript)) {
        if (-not (Test-Path -LiteralPath $requiredPath)) { throw ('Required path missing: ' + $requiredPath) }
    }
    foreach ($tplName in @('README-RELEASE.md', 'KNOWN-LIMITATIONS.md')) {
        $tplPath = Join-Path $templateDir $tplName
        if (-not (Test-Path -LiteralPath $tplPath)) { throw ('Required template missing: ' + $tplPath) }
    }
    if (-not (Test-Path -LiteralPath $dotnetExe -PathType Leaf)) { throw ('dotnet.exe is not a file: ' + $dotnetExe) }

    $expectedNorm = ''
    if ($ExpectedHookSha256) {
        $expectedNorm = $ExpectedHookSha256.Trim().ToLowerInvariant()
        if ($expectedNorm -notmatch '^[0-9a-f]{64}$') { throw 'ExpectedHookSha256 must be 64 hex characters' }
    }
    $hookInfo = Get-Item -LiteralPath $hookPath
    if ($hookInfo.Length -le 0) { throw ('HookDll is empty: ' + $hookPath) }
    $hookSourceSha = Get-Sha256 $hookPath

    Write-Log ('Repo root      : ' + $RepoRoot)
    Write-Log ('Repo version   : ' + $repoVersion + ' (version.json)')
    Write-Log ('Release version: ' + $ReleaseVersion + ' (' + $versionSource + ')')
    Write-Log ('Configuration  : ' + $Configuration + ' / win-x64 / self-contained')
    Write-Log ('HookDll        : ' + $hookPath)
    Write-Log ('Hook SHA-256   : ' + $hookSourceSha + ' (' + $hookInfo.Length + ' bytes)')
    Write-Log ('OutputDir      : ' + $outputFull)

    # -----------------------------------------------------------------------
    Write-Section 'Step 2/10 - Configure isolated .NET environment'
    $env:DOTNET_ROOT = Split-Path -Parent $dotnetExe
    $env:DOTNET_CLI_HOME = Join-Path $RepoRoot '.runtime\dotnet-home'
    $env:NUGET_PACKAGES = Join-Path $RepoRoot '.runtime\nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    foreach ($envDir in @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES)) {
        if (-not (Test-Path -LiteralPath $envDir)) { New-Item -ItemType Directory -Force -Path $envDir | Out-Null }
    }
    $dotnetVerRes = Invoke-Capture -FilePath $dotnetExe -Arguments @('--version')
    if ($dotnetVerRes.ExitCode -ne 0 -or -not $dotnetVerRes.Text) { throw 'dotnet --version failed' }
    $dotnetVersion = ($dotnetVerRes.Text -split "`n")[0].Trim()
    Write-Log ('DOTNET_ROOT        = ' + $env:DOTNET_ROOT)
    Write-Log ('DOTNET_CLI_HOME    = ' + $env:DOTNET_CLI_HOME)
    Write-Log ('NUGET_PACKAGES     = ' + $env:NUGET_PACKAGES)
    Write-Log ('DOTNET_CLI_TELEMETRY_OPTOUT = ' + $env:DOTNET_CLI_TELEMETRY_OPTOUT)
    Write-Log ('dotnet SDK         = ' + $dotnetVersion)

    # -----------------------------------------------------------------------
    Write-Section 'Step 3/10 - Clean staging directory and Hub publish stage'
    Remove-TreeForce $outputFull
    New-Item -ItemType Directory -Force -Path $outputFull | Out-Null
    Write-Log ('Staging cleared and recreated: ' + $outputFull)
    $hubStage = Join-Path $hubStageRoot ('hub-publish-stage-' + [Guid]::NewGuid().ToString('N'))
    if ($hubStage.StartsWith($outputFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Hub stage must not be inside the package: ' + $hubStage)
    }
    if (-not (Test-Path -LiteralPath $hubStageRoot)) { New-Item -ItemType Directory -Force -Path $hubStageRoot | Out-Null }

    # -----------------------------------------------------------------------
    Write-Section 'Step 4/10 - Publish self-contained x64 App'
    $appDir = Join-Path $outputFull 'app'
    $publishArgs = @(
        'publish', $appCsproj,
        '-c', $Configuration,
        '-p:Platform=x64',
        "-p:ProductVersion=$ReleaseVersion",
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:WindowsPackageType=None',
        '-p:WindowsAppSDKSelfContained=true',
        '-o', $appDir
    )
    Invoke-NativeLogged -FilePath $dotnetExe -Arguments $publishArgs -WorkingDirectory $RepoRoot
    if (-not (Test-Path -LiteralPath (Join-Path $appDir 'WinControlBar.exe') -PathType Leaf)) {
        throw 'App publish did not produce WinControlBar.exe'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $appDir 'WinControlBar.dll') -PathType Leaf)) {
        throw 'App publish did not produce WinControlBar.dll'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $appDir 'coreclr.dll') -PathType Leaf)) {
        throw 'App publish is not self-contained (coreclr.dll missing)'
    }
    $publishedAppDll = Join-Path $appDir 'WinControlBar.dll'
    $builtAssemblyVersion = [System.Reflection.AssemblyName]::GetAssemblyName($publishedAppDll).Version.ToString()
    $expectedAssemblyVersion = ([Version]::Parse($ReleaseVersion + '.0')).ToString()
    if ($builtAssemblyVersion -ne $expectedAssemblyVersion) {
        throw ('App assembly version mismatch: built ' + $builtAssemblyVersion + ', expected ' + $expectedAssemblyVersion + ' (version.json/ProductVersion)')
    }
    Write-Log ('App assembly version OK: ' + $builtAssemblyVersion)
    $removedPdbs = @(Get-ChildItem -LiteralPath $appDir -Recurse -Force -File -Filter '*.pdb' -ErrorAction SilentlyContinue)
    foreach ($pdb in $removedPdbs) {
        Remove-Item -LiteralPath $pdb.FullName -Force
        Write-Log ('Removed debug symbol from package: ' + (Get-RelativeSlashPath $outputFull $pdb.FullName))
    }

    # -----------------------------------------------------------------------
    Write-Section 'Step 5/10 - Publish native Hub and copy only the five shared-runtime files'
    Remove-TreeForce $hubStage
    New-Item -ItemType Directory -Force -Path $hubStage | Out-Null
    $hubPublishArgs = @(
        'publish', $hubCsproj,
        '-c', $Configuration,
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-o', $hubStage
    )
    Invoke-NativeLogged -FilePath $dotnetExe -Arguments $hubPublishArgs -WorkingDirectory $RepoRoot

    $hubFilesToCopy = @(
        'WinControlBar.Hub.exe',
        'WinControlBar.Hub.dll',
        'WinControlBar.Hub.Core.dll',
        'WinControlBar.Hub.deps.json',
        'WinControlBar.Hub.runtimeconfig.json'
    )
    foreach ($hubFile in $hubFilesToCopy) {
        $hubSource = Join-Path $hubStage $hubFile
        if (-not (Test-Path -LiteralPath $hubSource -PathType Leaf)) {
            throw ('Hub publish did not produce ' + $hubFile)
        }
        Copy-Item -LiteralPath $hubSource -Destination (Join-Path $appDir $hubFile) -Force
    }
    $hubStageRuntimeCount = @(Get-ChildItem -LiteralPath $hubStage -Force -File -Filter 'coreclr.dll').Count
    Write-Log ('Hub stage produced its own runtime (not copied): coreclr.dll count=' + $hubStageRuntimeCount)
    Remove-TreeForce $hubStage
    Write-Log 'Hub publish stage removed; only exe/assembly/core/deps/runtimeconfig copied into app/.'

    $hubAppFiles = @(Get-ChildItem -LiteralPath $appDir -Force -File -Filter 'WinControlBar.Hub*' |
        ForEach-Object { $_.Name } | Sort-Object)
    $expectedHubSet = @($hubFilesToCopy | Sort-Object)
    if (($hubAppFiles -join '|') -ne ($expectedHubSet -join '|')) {
        throw ('Unexpected WinControlBar.Hub* file set in app/: ' + ($hubAppFiles -join ', '))
    }

    # Parse the Hub version from source, then prove the packaged Hub runs with
    # the App's shared runtime while DOTNET_ROOT / dotnet lookup are cleared.
    $hubOptionsText = Read-Utf8Text $hubOptionsSrc
    $hubVersion = Get-FirstMatch $hubOptionsText 'public const string Version\s*=\s*"([^"]+)"' 'HubCommandLine.Version'
    $hubRuntimeName = Get-FirstMatch $hubOptionsText 'public const string RuntimeName\s*=\s*"([^"]+)"' 'HubCommandLine.RuntimeName'

    $savedEnv = @{}
    foreach ($envName in @('DOTNET_ROOT', 'DOTNET_ROOT_X64', 'DOTNET_ROOT(x86)')) {
        $savedEnv[$envName] = [Environment]::GetEnvironmentVariable($envName, 'Process')
    }
    try {
        foreach ($envName in @('DOTNET_ROOT', 'DOTNET_ROOT_X64', 'DOTNET_ROOT(x86)')) {
            [Environment]::SetEnvironmentVariable($envName, $null, 'Process')
        }
        $hubExeInApp = Join-Path $appDir 'WinControlBar.Hub.exe'
        $hubVersionRes = Invoke-Capture -FilePath $hubExeInApp -Arguments @('--version') -WorkingDirectory $appDir
        if ($hubVersionRes.ExitCode -ne 0) {
            throw ('Packaged native Hub --version failed with exit code ' + $hubVersionRes.ExitCode)
        }
        $expectedVersionLine = 'WinControlBar.Hub ' + $hubVersion
        if ($hubVersionRes.Text -ne $expectedVersionLine) {
            throw ('Packaged native Hub --version mismatch: got "' + $hubVersionRes.Text + '", expected "' + $expectedVersionLine + '"')
        }
    } finally {
        foreach ($envName in $savedEnv.Keys) {
            [Environment]::SetEnvironmentVariable($envName, $savedEnv[$envName], 'Process')
        }
    }
    Write-Log ('Packaged native Hub --version OK without DOTNET_ROOT: ' + $expectedVersionLine)
    Write-Log ('Hub runtime name  : ' + $hubRuntimeName)
    Write-Log ('Hub files in app/ : ' + ($hubAppFiles -join ', '))

    # -----------------------------------------------------------------------
    Write-Section 'Step 6/10 - Force overwrite final v4 Hook and validate SHA-256'
    $publishedHook = Join-Path $appDir 'WinControlBar.Hook.dll'
    if (Test-Path -LiteralPath $publishedHook -PathType Leaf) {
        $preHookSha = Get-Sha256 $publishedHook
    } else {
        $preHookSha = '(none)'
    }
    Write-Log ('Published (pre-override) Hook SHA-256: ' + $preHookSha)
    Copy-Item -LiteralPath $hookPath -Destination $publishedHook -Force
    $publishedHookSha = Get-Sha256 $publishedHook
    $publishedHookBytes = (Get-Item -LiteralPath $publishedHook).Length
    Write-Log ('Final Hook SHA-256: ' + $publishedHookSha + ' (' + $publishedHookBytes + ' bytes)')
    if ($publishedHookSha -ne $hookSourceSha) {
        throw ('Hook copy hash mismatch: ' + $publishedHookSha + ' != ' + $hookSourceSha)
    }
    if ($expectedNorm -and ($publishedHookSha -ne $expectedNorm)) {
        throw ('Hook SHA-256 mismatch: expected ' + $expectedNorm + ', got ' + $publishedHookSha)
    }
    $otherHooks = @(Get-ChildItem -LiteralPath $outputFull -Recurse -Force -File -Filter 'WinControlBar.Hook*.dll' | Where-Object { $_.FullName -ine $publishedHook })
    if ($otherHooks.Count -gt 0) {
        throw ('Unexpected extra Hook DLL(s) in package: ' + (($otherHooks | ForEach-Object { $_.FullName }) -join '; '))
    }

    # -----------------------------------------------------------------------
    Write-Section 'Step 7/10 - Validate catalog, copy docs and reject Python payload'
    $appCatalog = Join-Path $appDir 'renderer\catalog.json'
    if (-not (Test-Path -LiteralPath $appCatalog -PathType Leaf)) { throw 'Published App is missing renderer/catalog.json' }
    $catalogSha = Get-Sha256 $catalogSrc
    if ((Get-Sha256 $appCatalog) -ne $catalogSha) { throw 'Published App renderer/catalog.json differs from source catalog' }
    Write-Log ('Catalog SHA-256    : ' + $catalogSha + ' (app/renderer/catalog.json)')

    Copy-Item -LiteralPath (Join-Path $templateDir 'README-RELEASE.md') -Destination (Join-Path $outputFull 'README.md') -Force
    Copy-Item -LiteralPath (Join-Path $templateDir 'KNOWN-LIMITATIONS.md') -Destination (Join-Path $outputFull 'KNOWN-LIMITATIONS.md') -Force

    $pythonPayload = @(Get-ChildItem -LiteralPath $outputFull -Recurse -Force -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension.ToLowerInvariant() -in @('.py', '.pyc', '.pyo', '.pyw') })
    if ($pythonPayload.Count -gt 0) {
        throw ('Python files leaked into package: ' + (($pythonPayload | ForEach-Object { Get-RelativeSlashPath $outputFull $_.FullName }) -join ', '))
    }
    $pdbPayload = @(Get-ChildItem -LiteralPath $outputFull -Recurse -Force -File -Filter '*.pdb' -ErrorAction SilentlyContinue)
    if ($pdbPayload.Count -gt 0) {
        throw ('Debug symbols leaked into package: ' + (($pdbPayload | ForEach-Object { Get-RelativeSlashPath $outputFull $_.FullName }) -join ', '))
    }
    Write-Log 'Docs copied; no Python files and no PDBs in package.'

    # -----------------------------------------------------------------------
    Write-Section 'Step 8/10 - Generate RELEASE-MANIFEST.json and SHA256SUMS.txt'
    # The App project derives Version/AssemblyVersion/FileVersion/
    # InformationalVersion from repository version.json (overridable through
    # -ReleaseVersion, which was passed to publish as ProductVersion).
    $projectVersion = $ReleaseVersion
    $informationalVersion = $ReleaseVersion

    $v4CatalogText = Read-Utf8Text $v4CatalogSrc
    $v4CatalogVersion = Get-FirstMatch $v4CatalogText 'DefaultCatalogVersion\s*=\s*"([^"]+)"' 'V4Catalog.DefaultCatalogVersion'
    $v4ValidatorText = Read-Utf8Text $v4ValidatorSrc
    $v4SchemaVersion = [int](Get-FirstMatch $v4ValidatorText 'public const int SchemaVersion\s*=\s*(\d+)' 'ControlV4Validator.SchemaVersion')
    $v4MaxItems = [int](Get-FirstMatch $v4ValidatorText 'public const int MaxItemsPerGroup\s*=\s*(\d+)' 'ControlV4Validator.MaxItemsPerGroup')
    $v4MaxSlots = [int](Get-FirstMatch $v4ValidatorText 'public const int MaxSlotsPerTemplate\s*=\s*(\d+)' 'ControlV4Validator.MaxSlotsPerTemplate')
    $v4PrimitiveCount = [regex]::Matches($v4CatalogText, 'WritePrimitive\(writer,\s*"v4\.[^"]+"\s*,').Count
    $v4TemplateCount = [regex]::Matches($v4CatalogText, 'WriteTemplate\(writer,\s*"v4\.[^"]+"\s*,').Count
    if ($v4PrimitiveCount -le 0 -or $v4TemplateCount -le 0) { throw 'Unable to count compiled v4 catalog primitives/templates' }

    $constText = Read-Utf8Text $legacyConstantsSrc
    $v2Proto = [int](Get-FirstMatch $constText '(?m)^PROTO\s*=\s*(\d+)' 'v2 PROTO')
    $v2SchemaVersion = [int](Get-FirstMatch $constText '(?m)^SCHEMA_VERSION\s*=\s*(\d+)' 'v2 SCHEMA_VERSION')
    $v2Contract = [int](Get-FirstMatch $constText '(?m)^CONTRACT\s*=\s*(\d+)' 'v2 CONTRACT')
    $v2Catalog = (Read-Utf8Text $catalogSrc) | ConvertFrom-Json
    $v2CatalogVersion = [string]$v2Catalog.catalogVersion
    $v2CatalogSchema = [int]$v2Catalog.schemaVersion

    $mcpProtoText = Read-Utf8Text (Join-Path $RepoRoot 'src\app-v3\Mcp\McpProtocol.cs')
    $mcpRevision = Get-FirstMatch $mcpProtoText 'SupportedRevision\s*=\s*"([^"]+)"' 'MCP SupportedRevision'
    $mcpServerName = Get-FirstMatch $mcpProtoText '\["name"\]\s*=\s*"([^"]+)"' 'MCP server name'
    # MCP reports the same single-sourced product version as the App assembly.
    $mcpServerVersion = $projectVersion

    $gitCommit = 'unknown'
    $gitDirty = $false
    $dirtyPaths = @()
    $gitCmd = Get-Command git -ErrorAction SilentlyContinue
    if ($null -ne $gitCmd) {
        $revRes = Invoke-Capture -FilePath $gitCmd.Source -Arguments @('-C', $RepoRoot, 'rev-parse', 'HEAD')
        if ($revRes.ExitCode -eq 0 -and $revRes.Text) { $gitCommit = ($revRes.Text -split "`n")[0].Trim() }
        $statusRes = Invoke-Capture -FilePath $gitCmd.Source -Arguments @('-C', $RepoRoot, 'status', '--porcelain')
        if ($statusRes.ExitCode -eq 0 -and $statusRes.Text) {
            $gitDirty = $true
            $dirtyPaths = @($statusRes.Text -split "`n" | ForEach-Object { $_.TrimEnd() } | Where-Object { $_ })
        }
    }
    if ($gitDirty) { Write-Log ('WARNING: building from a dirty worktree (' + $dirtyPaths.Count + ' changed/untracked paths; see manifest.source)') }

    function New-FileEntry([string]$FullPath) {
        $fi = Get-Item -LiteralPath $FullPath
        return [ordered]@{
            path = (Get-RelativeSlashPath $outputFull $FullPath)
            bytes = [int64]$fi.Length
            sha256 = (Get-Sha256 $FullPath)
        }
    }

    function New-ComponentEntry([string]$Id, [string]$Name, [string]$Version, [string]$RelPath) {
        $fp = Join-Path $outputFull ($RelPath.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $fp -PathType Leaf)) { throw ('Component file missing: ' + $RelPath) }
        $fi = Get-Item -LiteralPath $fp
        return [ordered]@{
            id = $Id
            name = $Name
            version = $Version
            path = $RelPath
            bytes = [int64]$fi.Length
            sha256 = (Get-Sha256 $fp)
        }
    }

    $components = @(
        (New-ComponentEntry 'app-exe' 'WinControlBar.exe' $projectVersion 'app/WinControlBar.exe'),
        (New-ComponentEntry 'app-assembly' 'WinControlBar.dll' $mcpServerVersion 'app/WinControlBar.dll'),
        (New-ComponentEntry 'hook' 'WinControlBar.Hook.dll' ([IO.Path]::GetFileNameWithoutExtension($hookPath)) 'app/WinControlBar.Hook.dll'),
        (New-ComponentEntry 'app-deps' 'WinControlBar.deps.json' $projectVersion 'app/WinControlBar.deps.json'),
        (New-ComponentEntry 'app-runtimeconfig' 'WinControlBar.runtimeconfig.json' $projectVersion 'app/WinControlBar.runtimeconfig.json'),
(New-ComponentEntry 'app-catalog-v2' 'renderer/catalog.json (App)' $v2CatalogVersion 'app/renderer/catalog.json'),
(New-ComponentEntry 'license' 'LICENSE.txt (GPLv3)' 'GPL-3.0-only' 'app/LICENSE.txt'),
(New-ComponentEntry 'native-hub-exe' 'WinControlBar.Hub.exe' $hubVersion 'app/WinControlBar.Hub.exe'),
        (New-ComponentEntry 'native-hub-assembly' 'WinControlBar.Hub.dll' $hubVersion 'app/WinControlBar.Hub.dll'),
        (New-ComponentEntry 'native-hub-core' 'WinControlBar.Hub.Core.dll' $hubVersion 'app/WinControlBar.Hub.Core.dll'),
        (New-ComponentEntry 'native-hub-deps' 'WinControlBar.Hub.deps.json' $hubVersion 'app/WinControlBar.Hub.deps.json'),
        (New-ComponentEntry 'native-hub-runtimeconfig' 'WinControlBar.Hub.runtimeconfig.json' $hubVersion 'app/WinControlBar.Hub.runtimeconfig.json'),
        (New-ComponentEntry 'release-readme' 'README.md' $ReleaseVersion 'README.md'),
        (New-ComponentEntry 'known-limitations' 'KNOWN-LIMITATIONS.md' $ReleaseVersion 'KNOWN-LIMITATIONS.md')
    )

    $fileList = @(Get-ChildItem -LiteralPath $outputFull -Recurse -Force -File | Sort-Object FullName | ForEach-Object { New-FileEntry $_.FullName })
    if ($fileList.Count -eq 0) { throw 'No files collected for manifest' }
    $totalBytes = [int64]0
    foreach ($fe in $fileList) { $totalBytes += [int64]$fe.bytes }

    if ($hookPath.StartsWith($RepoRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
        $hookSourceArtifact = $hookPath.Substring($RepoRoot.Length + 1).Replace('\', '/')
    } else {
        $hookSourceArtifact = Split-Path -Leaf $hookPath
    }

    $builtAtUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    $builtAtLocal = (Get-Date).ToString('yyyy-MM-ddTHH:mm:sszzz')
    $dirtySample = @($dirtyPaths | Select-Object -First 30)

    $manifest = [ordered]@{
        manifestSchemaVersion = 2
        release = 'wincontrolbar-v4'
        releaseVersion = $ReleaseVersion
        builtAtUtc = $builtAtUtc
        builtAtLocal = $builtAtLocal
        buildHost = [ordered]@{
            os = [Environment]::OSVersion.VersionString
            powershell = $PSVersionTable.PSVersion.ToString()
            configuration = $Configuration
            runtimeIdentifier = 'win-x64'
            selfContained = $true
        }
        dotnetSdk = $dotnetVersion
        runtime = [ordered]@{
            hub = 'csharp'
            hubVersion = $hubVersion
            hubRuntimeName = $hubRuntimeName
            deployment = 'app-only'
            hubDeployment = 'app-shared-dotnet-runtime'
            pythonRequired = $false
            dotnetInstallRequired = $false
        }
        components = $components
        source = [ordered]@{
            commit = $gitCommit
            dirty = $gitDirty
            dirtyCount = $dirtyPaths.Count
            dirtyPaths = $dirtySample
        }
        app = [ordered]@{
            assemblyName = 'WinControlBar'
            projectVersion = $projectVersion
            informationalVersionCsproj = $informationalVersion
            mcpServerName = $mcpServerName
            mcpServerVersion = $mcpServerVersion
            mcpProtocolRevision = $mcpRevision
            exe = 'app/WinControlBar.exe'
            assemblyDll = 'app/WinControlBar.dll'
            hookDll = 'app/WinControlBar.Hook.dll'
            depsJson = 'app/WinControlBar.deps.json'
            runtimeConfigJson = 'app/WinControlBar.runtimeconfig.json'
        }
        hook = [ordered]@{
            path = 'app/WinControlBar.Hook.dll'
            artifact = [IO.Path]::GetFileName($hookPath)
            sourceArtifact = $hookSourceArtifact
            bytes = [int64]$publishedHookBytes
            sha256 = $publishedHookSha
            expectedSha256 = $(if ($expectedNorm) { $expectedNorm } else { $publishedHookSha })
            architecture = 'x64'
            role = 'v4 renderer: reads readToken + bridgeToken only; never manageToken or provider write token'
        }
        hub = [ordered]@{
            name = 'WinControlBar.Hub'
            runtime = 'csharp'
            runtimeName = $hubRuntimeName
            version = $hubVersion
            deployment = 'app-only'
            runtimeSharing = 'app-self-contained-dotnet'
            pythonRequired = $false
            executable = 'app/WinControlBar.Hub.exe'
            assembly = 'app/WinControlBar.Hub.dll'
            coreAssembly = 'app/WinControlBar.Hub.Core.dll'
            depsJson = 'app/WinControlBar.Hub.deps.json'
            runtimeConfigJson = 'app/WinControlBar.Hub.runtimeconfig.json'
            legacyV2RoutesRetained = $true
            legacyProviderPublishDefault = $false
            providerPublish = 'permanently-forbidden'
            deploymentAuthority = 'app-only-manage-token'
        }
        protocols = [ordered]@{
            legacyV2 = [ordered]@{
                api = 2
                proto = $v2Proto
                contract = $v2Contract
                schemaVersion = $v2SchemaVersion
                catalogSchemaVersion = $v2CatalogSchema
                catalogVersion = $v2CatalogVersion
                catalogPath = 'app/renderer/catalog.json'
                catalogSha256 = $catalogSha
            }
            v4 = [ordered]@{
                controlSchemaVersion = $v4SchemaVersion
                catalogSchemaVersion = $v4SchemaVersion
                catalogVersion = $v4CatalogVersion
                catalogSource = 'compiled_default_catalog'
                runtime = 'csharp'
                runtimeVersion = $hubVersion
                deploymentMode = 'app-only'
                providerPublish = 'permanently-forbidden'
                mcpProtocolRevision = $mcpRevision
            }
        }
        models = [ordered]@{
            v4 = [ordered]@{
                schemaVersion = $v4SchemaVersion
                primitives = $v4PrimitiveCount
                templates = $v4TemplateCount
                maxItemsPerGroup = $v4MaxItems
                maxSlotsPerTemplate = $v4MaxSlots
            }
        }
        knownLimitations = [ordered]@{
            package = 'KNOWN-LIMITATIONS.md'
            releaseNotes = 'docs/RELEASE-v4.md'
            checklist = 'docs/RELEASE-CHECKLIST-v4.md'
            testReport = 'docs/TEST-REPORT-v4.md'
            liveReview = 'docs/reviews/v4-p4-live.md'
            nativeHubReview = 'docs/reviews/v4-release-native-hub.md'
        }
        fileCount = $fileList.Count
        totalBytes = $totalBytes
        files = $fileList
    }

    $manifestPath = Join-Path $outputFull 'RELEASE-MANIFEST.json'
    $manifestJson = $manifest | ConvertTo-Json -Depth 12
    Write-Utf8NoBom $manifestPath ($manifestJson + "`n")
    $manifestSha = Get-Sha256 $manifestPath

    $sumEntries = New-Object System.Collections.ArrayList
    foreach ($fe in $fileList) {
        [void]$sumEntries.Add([pscustomobject]@{ path = [string]$fe.path; sha = [string]$fe.sha256 })
    }
    [void]$sumEntries.Add([pscustomobject]@{ path = 'RELEASE-MANIFEST.json'; sha = $manifestSha })
    $sumLines = @($sumEntries | Sort-Object path | ForEach-Object { $_.sha + '  ' + $_.path })
    $sumText = ($sumLines -join "`n") + "`n"
    Write-Utf8NoBom (Join-Path $outputFull 'SHA256SUMS.txt') $sumText

    Write-Log ('Manifest written   : ' + $manifestPath)
    Write-Log ('Manifest SHA-256   : ' + $manifestSha)
    Write-Log ('Payload files/bytes: ' + $fileList.Count + ' / ' + $totalBytes)
    Write-Log ('Versions           : app=' + $projectVersion + ' / mcp=' + $mcpServerVersion + ' / hook=' + [IO.Path]::GetFileName($hookPath))
    Write-Log ('                      nativeHub=' + $hubVersion + ' (' + $hubRuntimeName + ') / v4catalog=' + $v4CatalogVersion + ' / legacyV2catalog=' + $v2CatalogVersion)
    Write-Log ('                      v4 primitives=' + $v4PrimitiveCount + ' templates=' + $v4TemplateCount + ' maxItems=' + $v4MaxItems + ' maxSlots=' + $v4MaxSlots)
    Write-Log ('Source commit      : ' + $gitCommit + ' dirty=' + $gitDirty)

    # -----------------------------------------------------------------------
    Write-Section 'Step 9/10 - Run independent read-only verification'
    $winPs = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $winPs -PathType Leaf)) { $winPs = 'powershell.exe' }
    $verifyArgs = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $verifyScript,
        '-PackageDir', $outputFull,
        '-ExpectedHookSha256', $hookSourceSha
    )
    Invoke-NativeLogged -FilePath $winPs -Arguments $verifyArgs -WorkingDirectory $RepoRoot
    Write-Log 'Independent verification passed.'

    # -----------------------------------------------------------------------
    Write-Section 'Step 10/10 - Optional archive and final summary'
    $zipPath = ''
    $zipSha = ''
    $zipBytes = [int64]0
    if ($CreateZip) {
        $zipPath = $outputFull + '.zip'
        if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($outputFull, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        $zipSha = Get-Sha256 $zipPath
        $zipBytes = [int64](Get-Item -LiteralPath $zipPath).Length
        Write-Log ('Zip archive        : ' + $zipPath + ' (' + $zipBytes + ' bytes, sha256 ' + $zipSha + ')')
    } else {
        Write-Log 'Zip archive not requested (-CreateZip not set).'
    }

    Write-Section 'Release build complete'
    Write-Log ('Package directory : ' + $outputFull)
    Write-Log ('Manifest          : ' + $manifestPath)
    Write-Log ('Manifest SHA-256  : ' + $manifestSha)
    Write-Log ('Hook SHA-256      : ' + $publishedHookSha)
    Write-Log ('App exe SHA-256   : ' + (Get-Sha256 (Join-Path $appDir 'WinControlBar.exe')))
    Write-Log ('App DLL SHA-256   : ' + (Get-Sha256 (Join-Path $appDir 'WinControlBar.dll')))
    Write-Log ('Hub exe SHA-256   : ' + (Get-Sha256 (Join-Path $appDir 'WinControlBar.Hub.exe')))
    Write-Log ('Hub DLL SHA-256   : ' + (Get-Sha256 (Join-Path $appDir 'WinControlBar.Hub.dll')))
    Write-Log ('Hub Core SHA-256  : ' + (Get-Sha256 (Join-Path $appDir 'WinControlBar.Hub.Core.dll')))
    Write-Log ('Catalog SHA-256   : ' + $catalogSha)
    Write-Log ('Files / bytes     : ' + $fileList.Count + ' / ' + $totalBytes)
    if ($zipPath) { Write-Log ('Zip SHA-256       : ' + $zipSha) }
    exit 0
} catch {
    Write-Log ''
    Write-Log ('BUILD FAILED: ' + $_.Exception.Message)
    if ($_.ScriptStackTrace) { Write-Log ('Stack: ' + $_.ScriptStackTrace) }
    exit 1
} finally {
    if ($hubStage -and (Test-Path -LiteralPath $hubStage)) {
        try { Remove-TreeForce $hubStage } catch { }
    }
}
