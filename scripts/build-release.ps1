[CmdletBinding()]
param(
    [string]$HookDll = '',
    [string]$ExpectedHookSha256 = '',
    [string]$OutputDir = '',
    [string]$Configuration = 'Release',
    [string]$ReleaseVersion = '4.0.0',
    [switch]$CreateZip,
    [string]$LogFile = ''
)

# Build a verifiable WinControlDeck v4 release package.
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.
#
# Defaults:
#   -HookDll   artifacts/build/WinControlBar.Hook-v4-p3-spacer.dll
#   -OutputDir .runtime/release-v4   (ignored by .gitignore; not committed)
#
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
    param([string]$FilePath, [string[]]$Arguments)
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = @(& $FilePath @Arguments 2>$null)
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $old
    }
    $text = (($out | ForEach-Object { [string]$_ }) -join "`n").Trim()
    return [pscustomobject]@{ ExitCode = $code; Text = $text }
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

function Copy-FilteredTree {
    param(
        [string]$Source,
        [string]$Destination,
        [string[]]$ExcludeDirs = @('__pycache__'),
        [string[]]$ExcludeExts = @('.pyc', '.pyo')
    )
    if (-not (Test-Path -LiteralPath $Destination)) {
        New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    }
    Get-ChildItem -LiteralPath $Source -Force | ForEach-Object {
        if ($_.PSIsContainer) {
            if ($ExcludeDirs -contains $_.Name) { return }
            Copy-FilteredTree -Source $_.FullName -Destination (Join-Path $Destination $_.Name) -ExcludeDirs $ExcludeDirs -ExcludeExts $ExcludeExts
        } else {
            $ext = $_.Extension.ToLowerInvariant()
            if ($ExcludeExts -contains $ext) { return }
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $Destination $_.Name) -Force
        }
    }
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

try {
    # -----------------------------------------------------------------------
    Write-Section 'Step 1/9 - Resolve inputs and prerequisites'
    if (-not $HookDll) { $HookDll = 'artifacts/build/WinControlBar.Hook-v4-p3-spacer.dll' }
    if (-not $OutputDir) { $OutputDir = '.runtime/release-v4' }
    if ($Configuration -notmatch '^(Release|Debug)$') { throw ('Unsupported Configuration: ' + $Configuration) }
    if ($ReleaseVersion -notmatch '^[0-9A-Za-z._-]+$') { throw ('Invalid ReleaseVersion: ' + $ReleaseVersion) }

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

    $dotnetExe = Join-Path $RepoRoot '.runtime\dotnet\dotnet.exe'
    $csproj = Join-Path $RepoRoot 'src\app-v3\WinControlBar.App.csproj'
    $hubSrc = Join-Path $RepoRoot 'src\deckhub2'
    $sdkSrc = Join-Path $RepoRoot 'src\sdk\wcb\v4'
    $demoSrc = Join-Path $RepoRoot 'examples\v4_demo\provider.py'
    $catalogSrc = Join-Path $RepoRoot 'renderer\catalog\catalog.json'
    $verifyScript = Join-Path $RepoRoot 'scripts\verify-release.ps1'
    $templateDir = Join-Path $RepoRoot 'scripts\templates'

    foreach ($requiredPath in @($dotnetExe, $csproj, $hookPath, $hubSrc, $sdkSrc, $demoSrc, $catalogSrc, $verifyScript)) {
        if (-not (Test-Path -LiteralPath $requiredPath)) { throw ('Required path missing: ' + $requiredPath) }
    }
    foreach ($tplName in @('run_hub_v4.py', 'run_v4_demo.py', 'sdk_wcb_init.py', 'README-RELEASE.md', 'KNOWN-LIMITATIONS.md')) {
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
    Write-Log ('Release version: ' + $ReleaseVersion)
    Write-Log ('Configuration  : ' + $Configuration + ' / win-x64 / self-contained')
    Write-Log ('HookDll        : ' + $hookPath)
    Write-Log ('Hook SHA-256   : ' + $hookSourceSha + ' (' + $hookInfo.Length + ' bytes)')
    Write-Log ('OutputDir      : ' + $outputFull)

    # -----------------------------------------------------------------------
    Write-Section 'Step 2/9 - Configure isolated .NET environment'
    $env:DOTNET_ROOT = Join-Path $RepoRoot '.runtime\dotnet'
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
    Write-Section 'Step 3/9 - Clean staging directory'
    if (Test-Path -LiteralPath $outputFull) {
        Get-ChildItem -LiteralPath $outputFull -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
            try { $_.Attributes = [IO.FileAttributes]::Normal } catch { }
        }
        Remove-Item -LiteralPath $outputFull -Recurse -Force
    }
    if (Test-Path -LiteralPath $outputFull) { throw ('Failed to remove old staging directory: ' + $outputFull) }
    New-Item -ItemType Directory -Force -Path $outputFull | Out-Null
    Write-Log ('Staging cleared and recreated: ' + $outputFull)

    # -----------------------------------------------------------------------
    Write-Section 'Step 4/9 - Publish self-contained x64 App'
    $appDir = Join-Path $outputFull 'app'
    $publishArgs = @(
        'publish', $csproj,
        '-c', $Configuration,
        '-p:Platform=x64',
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
    $removedPdbs = @(Get-ChildItem -LiteralPath $appDir -Recurse -Force -File -Filter '*.pdb' -ErrorAction SilentlyContinue)
    foreach ($pdb in $removedPdbs) {
        Remove-Item -LiteralPath $pdb.FullName -Force
        Write-Log ('Removed debug symbol from package: ' + (Get-RelativeSlashPath $outputFull $pdb.FullName))
    }

    # -----------------------------------------------------------------------
    Write-Section 'Step 5/9 - Force overwrite final v4 Hook and validate SHA-256'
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
    Write-Section 'Step 6/9 - Assemble Hub, v4 SDK, example, catalog and docs'
    Copy-FilteredTree -Source $hubSrc -Destination (Join-Path $outputFull 'hub\deckhub2')
    Copy-FilteredTree -Source $sdkSrc -Destination (Join-Path $outputFull 'sdk-v4\wcb\v4')
    Copy-Item -LiteralPath (Join-Path $templateDir 'sdk_wcb_init.py') -Destination (Join-Path $outputFull 'sdk-v4\wcb\__init__.py') -Force
    $exampleDir = Join-Path $outputFull 'examples\v4_demo'
    New-Item -ItemType Directory -Force -Path $exampleDir | Out-Null
    Copy-Item -LiteralPath $demoSrc -Destination (Join-Path $exampleDir 'provider.py') -Force
    $resCatalogDir = Join-Path $outputFull 'resources\renderer'
    New-Item -ItemType Directory -Force -Path $resCatalogDir | Out-Null
    Copy-Item -LiteralPath $catalogSrc -Destination (Join-Path $resCatalogDir 'catalog.json') -Force
    Copy-Item -LiteralPath (Join-Path $templateDir 'run_hub_v4.py') -Destination (Join-Path $outputFull 'run_hub_v4.py') -Force
    Copy-Item -LiteralPath (Join-Path $templateDir 'run_v4_demo.py') -Destination (Join-Path $outputFull 'run_v4_demo.py') -Force
    Copy-Item -LiteralPath (Join-Path $templateDir 'README-RELEASE.md') -Destination (Join-Path $outputFull 'README.md') -Force
    Copy-Item -LiteralPath (Join-Path $templateDir 'KNOWN-LIMITATIONS.md') -Destination (Join-Path $outputFull 'KNOWN-LIMITATIONS.md') -Force

    $appCatalog = Join-Path $appDir 'renderer\catalog.json'
    if (-not (Test-Path -LiteralPath $appCatalog -PathType Leaf)) { throw 'Published App is missing renderer/catalog.json' }
    $catalogSha = Get-Sha256 $catalogSrc
    if ((Get-Sha256 $appCatalog) -ne $catalogSha) { throw 'Published App renderer/catalog.json differs from source catalog' }
    Write-Log ('Hub modules copied : hub/deckhub2')
    Write-Log ('SDK v4 copied      : sdk-v4/wcb/v4 (+ generated wcb/__init__.py)')
    Write-Log ('Catalog SHA-256    : ' + $catalogSha)

    # -----------------------------------------------------------------------
    Write-Section 'Step 7/9 - Generate RELEASE-MANIFEST.json and SHA256SUMS.txt'
    $csprojXml = [xml](Read-Utf8Text $csproj)
    $projectVersion = [string]$csprojXml.Project.PropertyGroup.Version
    $informationalVersion = [string]$csprojXml.Project.PropertyGroup.InformationalVersion
    if (-not $projectVersion) { $projectVersion = 'unknown' }
    if (-not $informationalVersion) { $informationalVersion = 'unknown' }

    $hubInitText = Read-Utf8Text (Join-Path $hubSrc '__init__.py')
    $hubVersion = Get-FirstMatch $hubInitText '(?m)^__version__\s*=\s*"([^"]+)"' 'deckhub2 __version__'
    $sdkInitText = Read-Utf8Text (Join-Path $sdkSrc '__init__.py')
    $sdkVersion = Get-FirstMatch $sdkInitText '(?m)^__version__\s*=\s*"([^"]+)"' 'wcb.v4 __version__'
    $v4RuntimeText = Read-Utf8Text (Join-Path $hubSrc 'control_v4_runtime.py')
    $v4CatalogVersion = Get-FirstMatch $v4RuntimeText '(?m)^DEFAULT_CATALOG_VERSION\s*=\s*"([^"]+)"' 'v4 catalog version'
    $v4Text = Read-Utf8Text (Join-Path $hubSrc 'control_v4.py')
    $v4SchemaVersion = [int](Get-FirstMatch $v4Text '(?m)^SCHEMA_VERSION\s*=\s*(\d+)' 'v4 SCHEMA_VERSION')
    $v4MaxItems = [int](Get-FirstMatch $v4Text '(?m)^MAX_ITEMS_PER_GROUP\s*=\s*(\d+)' 'v4 MAX_ITEMS_PER_GROUP')
    $v4MaxSlots = [int](Get-FirstMatch $v4Text '(?m)^MAX_SLOTS_PER_TEMPLATE\s*=\s*(\d+)' 'v4 MAX_SLOTS_PER_TEMPLATE')
    $primBlockMatch = [regex]::Match($v4Text, '(?s)PRIMITIVES\s*=\s*\{(.*?)\n\}')
    $tplBlockMatch = [regex]::Match($v4Text, '(?s)TEMPLATES\s*=\s*\{(.*?)\n\}')
    if (-not $primBlockMatch.Success -or -not $tplBlockMatch.Success) { throw 'Unable to parse v4 PRIMITIVES/TEMPLATES tables' }
    $v4PrimitiveCount = [regex]::Matches($primBlockMatch.Groups[1].Value, '"v4\.[^"]+"\s*:').Count
    $v4TemplateCount = [regex]::Matches($tplBlockMatch.Groups[1].Value, '(?m)^    "v4\.[^"]+"\s*:\s*\{').Count

    $constText = Read-Utf8Text (Join-Path $hubSrc 'constants.py')
    $v2Proto = [int](Get-FirstMatch $constText '(?m)^PROTO\s*=\s*(\d+)' 'v2 PROTO')
    $v2SchemaVersion = [int](Get-FirstMatch $constText '(?m)^SCHEMA_VERSION\s*=\s*(\d+)' 'v2 SCHEMA_VERSION')
    $v2Contract = [int](Get-FirstMatch $constText '(?m)^CONTRACT\s*=\s*(\d+)' 'v2 CONTRACT')
    $v2Catalog = (Read-Utf8Text $catalogSrc) | ConvertFrom-Json
    $v2CatalogVersion = [string]$v2Catalog.catalogVersion
    $v2CatalogSchema = [int]$v2Catalog.schemaVersion

    $mcpProtoText = Read-Utf8Text (Join-Path $RepoRoot 'src\app-v3\Mcp\McpProtocol.cs')
    $mcpRevision = Get-FirstMatch $mcpProtoText 'SupportedRevision\s*=\s*"([^"]+)"' 'MCP SupportedRevision'
    $mcpServerName = Get-FirstMatch $mcpProtoText '\["name"\]\s*=\s*"([^"]+)"' 'MCP server name'
    $mcpBackendText = Read-Utf8Text (Join-Path $RepoRoot 'src\app-v3\Mcp\V2McpBackend.cs')
    $mcpServerVersion = Get-FirstMatch $mcpBackendText 'AppVersion\s*=>\s*"([^"]+)"' 'MCP AppVersion'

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
        (New-ComponentEntry 'resource-catalog-v2' 'renderer/catalog.json (Hub resource)' $v2CatalogVersion 'resources/renderer/catalog.json'),
        (New-ComponentEntry 'hub-main' 'deckhub2.__main__' $hubVersion 'hub/deckhub2/__main__.py'),
        (New-ComponentEntry 'hub-runtime-v4' 'deckhub2.control_v4_runtime' $v4CatalogVersion 'hub/deckhub2/control_v4_runtime.py'),
        (New-ComponentEntry 'sdk-v4' 'wcb.v4' $sdkVersion 'sdk-v4/wcb/v4/__init__.py'),
        (New-ComponentEntry 'example-v4-demo' 'examples/v4_demo/provider.py' $sdkVersion 'examples/v4_demo/provider.py'),
        (New-ComponentEntry 'hub-launcher' 'run_hub_v4.py' $hubVersion 'run_hub_v4.py'),
        (New-ComponentEntry 'demo-launcher' 'run_v4_demo.py' $sdkVersion 'run_v4_demo.py'),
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
        manifestSchemaVersion = 1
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
            role = 'v4 renderer: reads readToken + bridgeToken only; never provider write token'
        }
        sdk = [ordered]@{
            name = 'wcb.v4'
            version = $sdkVersion
            python = '>=3.10'
            path = 'sdk-v4/wcb/v4'
            legacyV1V2Bundled = $false
        }
        hub = [ordered]@{
            name = 'deckhub2'
            version = $hubVersion
            python = '>=3.10'
            path = 'hub/deckhub2'
            launcher = 'run_hub_v4.py'
            legacyV1Included = $false
            legacyV2RoutesRetained = $true
        }
        protocols = [ordered]@{
            legacyV2 = [ordered]@{
                api = 2
                proto = $v2Proto
                contract = $v2Contract
                schemaVersion = $v2SchemaVersion
                catalogSchemaVersion = $v2CatalogSchema
                catalogVersion = $v2CatalogVersion
                catalogPath = 'resources/renderer/catalog.json'
                catalogSha256 = $catalogSha
            }
            v4 = [ordered]@{
                controlSchemaVersion = $v4SchemaVersion
                catalogSchemaVersion = $v4SchemaVersion
                catalogVersion = $v4CatalogVersion
                catalogSource = 'compiled_default_catalog'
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
    Write-Log ('                      hub=' + $hubVersion + ' / sdk=' + $sdkVersion + ' / v4catalog=' + $v4CatalogVersion + ' / legacyV2catalog=' + $v2CatalogVersion)
    Write-Log ('                      v4 primitives=' + $v4PrimitiveCount + ' templates=' + $v4TemplateCount + ' maxItems=' + $v4MaxItems)
    Write-Log ('Source commit      : ' + $gitCommit + ' dirty=' + $gitDirty)

    # -----------------------------------------------------------------------
    Write-Section 'Step 8/9 - Run independent read-only verification'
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
    Write-Section 'Step 9/9 - Optional archive and final summary'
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
    Write-Log ('Catalog SHA-256   : ' + $catalogSha)
    Write-Log ('Files / bytes     : ' + $fileList.Count + ' / ' + $totalBytes)
    if ($zipPath) { Write-Log ('Zip SHA-256       : ' + $zipSha) }
    exit 0
} catch {
    Write-Log ''
    Write-Log ('BUILD FAILED: ' + $_.Exception.Message)
    if ($_.ScriptStackTrace) { Write-Log ('Stack: ' + $_.ScriptStackTrace) }
    exit 1
}
