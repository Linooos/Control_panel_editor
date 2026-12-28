[CmdletBinding()]
param(
    [string]$PackageDir = '',
    [string]$ExpectedHookSha256 = '',
    [switch]$Quiet
)

# Read-only verifier for a built WinControlDeck v4 release package.
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.
# It never writes to the package directory.

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ScriptDir = $PSScriptRoot
$RepoRoot = [IO.Path]::GetFullPath((Join-Path $ScriptDir '..')).TrimEnd('\')

if (-not $PackageDir) { $PackageDir = '.runtime/release-v4' }
if ([IO.Path]::IsPathRooted($PackageDir)) {
    $PkgRoot = [IO.Path]::GetFullPath($PackageDir).TrimEnd('\')
} else {
    $PkgRoot = [IO.Path]::GetFullPath((Join-Path $RepoRoot $PackageDir)).TrimEnd('\')
}

$script:Checks = 0
$script:PassCount = 0
$script:Failures = New-Object System.Collections.ArrayList

function Pass([string]$Message) {
    $script:Checks++
    $script:PassCount++
    if (-not $Quiet) { Write-Host ('  [PASS] ' + $Message) }
}

function Fail([string]$Message) {
    $script:Checks++
    [void]$script:Failures.Add($Message)
    Write-Host ('  [FAIL] ' + $Message)
}

function Check([bool]$Condition, [string]$Message, [string]$Detail = '') {
    if ($Condition) {
        Pass $Message
    } elseif ($Detail) {
        Fail ($Message + ' :: ' + $Detail)
    } else {
        Fail $Message
    }
}

function Read-JsonFile([string]$PathValue) {
    $text = [IO.File]::ReadAllText($PathValue, [Text.Encoding]::UTF8)
    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }
    return ($text | ConvertFrom-Json)
}

function Has-Prop([object]$Obj, [string]$Name) {
    if ($null -eq $Obj) { return $false }
    return ($null -ne $Obj.PSObject.Properties[$Name])
}

function Get-Prop([object]$Obj, [string]$Name) {
    if ($null -eq $Obj) { return $null }
    $p = $Obj.PSObject.Properties[$Name]
    if ($null -eq $p) { return $null }
    return $p.Value
}

function Get-Sha256([string]$PathValue) {
    return (Get-FileHash -LiteralPath $PathValue -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Test-SafeRelPath([string]$Rel) {
    if ([string]::IsNullOrWhiteSpace($Rel)) { return $false }
    if ($Rel.StartsWith('/') -or $Rel.StartsWith('\') -or $Rel.Contains(':')) { return $false }
    if ($Rel -match '(^|/)\.\.(/|$)' -or $Rel -match '(^|/)\.(/|$)') { return $false }
    return $true
}

function Get-RelPath([string]$FullPath) {
    return $FullPath.Substring($PkgRoot.Length + 1).Replace('\', '/')
}

function Test-PeX64([string]$PathValue) {
    try {
        $fs = [IO.File]::Open($PathValue, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            $br = [IO.BinaryReader]::new($fs)
            if ($br.ReadUInt16() -ne 0x5A4D) { return $false }
            $fs.Position = 0x3C
            $peOff = $br.ReadInt32()
            if ($peOff -le 0 -or $peOff -gt ($fs.Length - 6)) { return $false }
            $fs.Position = $peOff
            if ($br.ReadUInt32() -ne 0x00004550) { return $false }
            $machine = $br.ReadUInt16()
            return ($machine -eq 0x8664)
        } finally {
            $fs.Dispose()
        }
    } catch {
        return $false
    }
}

Write-Host ('=== verify-release: ' + $PkgRoot + ' ===')

if (-not (Test-Path -LiteralPath $PkgRoot -PathType Container)) {
    Write-Host ('FATAL: package directory not found: ' + $PkgRoot)
    exit 2
}

$manifestPath = Join-Path $PkgRoot 'RELEASE-MANIFEST.json'
$sumsPath = Join-Path $PkgRoot 'SHA256SUMS.txt'

if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    Write-Host 'FATAL: RELEASE-MANIFEST.json is missing'
    exit 2
}
if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) {
    Write-Host 'FATAL: SHA256SUMS.txt is missing'
    exit 2
}

try {
    $manifest = Read-JsonFile $manifestPath
} catch {
    Write-Host ('FATAL: cannot parse RELEASE-MANIFEST.json: ' + $_.Exception.Message)
    exit 2
}

# ---------------------------------------------------------------------------
# Enumerate package files, reject reparse points
# ---------------------------------------------------------------------------
Write-Host '-- package tree --'
$allItems = @(Get-ChildItem -LiteralPath $PkgRoot -Recurse -Force)
$reparse = @($allItems | Where-Object { (($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) })
$reparseNames = @($reparse | ForEach-Object { if ($_.FullName.Length -gt $PkgRoot.Length) { Get-RelPath $_.FullName } else { $_.Name } })
Check ($reparse.Count -eq 0) 'no reparse points / symlinks inside package' ($reparseNames -join ', ')

$allFiles = @($allItems | Where-Object { -not $_.PSIsContainer })
$fileMap = @{}
$dupFiles = New-Object System.Collections.ArrayList
foreach ($f in $allFiles) {
    $rel = Get-RelPath $f.FullName
    if ($fileMap.ContainsKey($rel)) {
        [void]$dupFiles.Add($rel)
    } else {
        $fileMap[$rel] = $f
    }
}
Check ($dupFiles.Count -eq 0) 'no duplicate relative paths in package' ($dupFiles -join ', ')

# ---------------------------------------------------------------------------
# Manifest schema / metadata
# ---------------------------------------------------------------------------
Write-Host '-- manifest schema and metadata --'
foreach ($requiredField in @('release', 'releaseVersion', 'builtAtUtc', 'dotnetSdk',
                             'components', 'hook', 'app', 'sdk', 'hub', 'protocols', 'models',
                             'files', 'fileCount', 'totalBytes', 'knownLimitations', 'source')) {
    Check (Has-Prop $manifest $requiredField) ("manifest has field '" + $requiredField + "'")
}
Check ((Get-Prop $manifest 'release') -eq 'wincontrolbar-v4') 'manifest.release == wincontrolbar-v4'
$builtAt = [string](Get-Prop $manifest 'builtAtUtc')
Check ($builtAt -match '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') 'manifest.builtAtUtc is UTC ISO-8601' $builtAt
$dotnetSdkField = [string](Get-Prop $manifest 'dotnetSdk')
Check (-not [string]::IsNullOrWhiteSpace($dotnetSdkField)) 'manifest.dotnetSdk is non-empty' $dotnetSdkField

$expectedNorm = ''
if ($ExpectedHookSha256) {
    $expectedNorm = $ExpectedHookSha256.Trim().ToLowerInvariant()
    Check ($expectedNorm -match '^[0-9a-f]{64}$') 'ExpectedHookSha256 is 64 hex characters' $expectedNorm
}

# ---------------------------------------------------------------------------
# Components
# ---------------------------------------------------------------------------
Write-Host '-- components --'
$components = @(Get-Prop $manifest 'components')
$compMap = @{}
foreach ($comp in $components) {
    $cid = [string](Get-Prop $comp 'id')
    $rel = [string](Get-Prop $comp 'path')
    if (-not $cid -or -not (Test-SafeRelPath $rel)) {
        Fail ("component has invalid id/path: id='" + $cid + "' path='" + $rel + "'")
        continue
    }
    if ($compMap.ContainsKey($cid)) {
        Fail ("duplicate component id: " + $cid)
        continue
    }
    $compMap[$cid] = $comp
    $full = Join-Path $PkgRoot ($rel.Replace('/', '\'))
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        Fail ("component '" + $cid + "' missing on disk: " + $rel)
        continue
    }
    $fi = Get-Item -LiteralPath $full
    $sha = Get-Sha256 $full
    $declaredBytes = [int64](Get-Prop $comp 'bytes')
    $declaredSha = ([string](Get-Prop $comp 'sha256')).ToLowerInvariant()
    Check (($declaredBytes -eq [int64]$fi.Length) -and ($declaredSha -eq $sha)) ("component '" + $cid + "' bytes/SHA-256 match (" + $rel + ")") ("declared=" + $declaredBytes + "/" + $declaredSha + " actual=" + $fi.Length + "/" + $sha)
}
foreach ($needId in @('app-exe', 'app-assembly', 'hook', 'app-deps', 'app-runtimeconfig',
                      'app-catalog-v2', 'resource-catalog-v2', 'hub-main', 'hub-runtime-v4',
                      'sdk-v4', 'example-v4-demo', 'hub-launcher', 'demo-launcher',
                      'release-readme', 'known-limitations')) {
    Check ($compMap.ContainsKey($needId)) ("manifest declares required component '" + $needId + "'")
}

# ---------------------------------------------------------------------------
# Hook / App metadata
# ---------------------------------------------------------------------------
Write-Host '-- hook and app metadata --'
$hookMeta = Get-Prop $manifest 'hook'
Check (Has-Prop $hookMeta 'path') 'manifest.hook.path present'
Check (Has-Prop $hookMeta 'sha256') 'manifest.hook.sha256 present'
$hookRel = [string](Get-Prop $hookMeta 'path')
$hookDeclared = ([string](Get-Prop $hookMeta 'sha256')).ToLowerInvariant()
$hookFile = Join-Path $PkgRoot 'app\WinControlBar.Hook.dll'
$actualHook = ''
if (Test-Path -LiteralPath $hookFile -PathType Leaf) {
    $actualHook = Get-Sha256 $hookFile
    Check ($hookRel -eq 'app/WinControlBar.Hook.dll') 'hook.path is app/WinControlBar.Hook.dll' $hookRel
    Check ($actualHook -eq $hookDeclared) 'hook.sha256 matches app/WinControlBar.Hook.dll' ("declared=" + $hookDeclared + " actual=" + $actualHook)
    if ($expectedNorm) {
        Check ($actualHook -eq $expectedNorm) 'Hook SHA-256 matches ExpectedHookSha256' ("expected=" + $expectedNorm + " actual=" + $actualHook)
    }
    if ($compMap.ContainsKey('hook')) {
        $compHookSha = ([string](Get-Prop $compMap['hook'] 'sha256')).ToLowerInvariant()
        Check ($compHookSha -eq $actualHook) 'components[hook].sha256 matches Hook file'
    }
    Check ([int64](Get-Prop $hookMeta 'bytes') -eq [int64](Get-Item -LiteralPath $hookFile).Length) 'hook.bytes matches Hook file size'
} else {
    Fail 'app/WinControlBar.Hook.dll is missing'
}

$appMeta = Get-Prop $manifest 'app'
Check (-not [string]::IsNullOrWhiteSpace([string](Get-Prop $appMeta 'mcpServerVersion'))) 'manifest.app.mcpServerVersion present'
Check (-not [string]::IsNullOrWhiteSpace([string](Get-Prop $appMeta 'projectVersion'))) 'manifest.app.projectVersion present'
$sdkMeta = Get-Prop $manifest 'sdk'
Check (-not [string]::IsNullOrWhiteSpace([string](Get-Prop $sdkMeta 'version'))) 'manifest.sdk.version present'
$hubMeta = Get-Prop $manifest 'hub'
Check (-not [string]::IsNullOrWhiteSpace([string](Get-Prop $hubMeta 'version'))) 'manifest.hub.version present'
$protocolsMeta = Get-Prop $manifest 'protocols'
Check (Has-Prop (Get-Prop $protocolsMeta 'v4') 'catalogVersion') 'manifest.protocols.v4.catalogVersion present'
Check (Has-Prop (Get-Prop $protocolsMeta 'legacyV2') 'catalogVersion') 'manifest.protocols.legacyV2.catalogVersion present'
$modelsMeta = Get-Prop $manifest 'models'
Check ((Get-Prop (Get-Prop $modelsMeta 'v4') 'schemaVersion') -eq 4) 'manifest.models.v4.schemaVersion == 4'
Check ((Get-Prop (Get-Prop $modelsMeta 'v4') 'primitives') -eq 8) 'manifest.models.v4.primitives == 8'
Check ((Get-Prop (Get-Prop $modelsMeta 'v4') 'templates') -eq 5) 'manifest.models.v4.templates == 5'

# ---------------------------------------------------------------------------
# Full manifest.files inventory
# ---------------------------------------------------------------------------
Write-Host '-- full file inventory --'
$manifestFiles = @(Get-Prop $manifest 'files')
$manifestMap = @{}
foreach ($fe in $manifestFiles) {
    $rel = [string](Get-Prop $fe 'path')
    if (-not (Test-SafeRelPath $rel)) {
        Fail ("manifest.files has unsafe path: '" + $rel + "'")
        continue
    }
    if ($manifestMap.ContainsKey($rel)) {
        Fail ("duplicate manifest.files entry: " + $rel)
        continue
    }
    $manifestMap[$rel] = $fe
}
Check ($manifestMap.Count -eq $manifestFiles.Count) 'manifest.files entries are unique and safe'

$metaFiles = @('RELEASE-MANIFEST.json', 'SHA256SUMS.txt')
$actualPayload = @($fileMap.Keys | Where-Object { $metaFiles -notcontains $_ })
$missingFromManifest = @($actualPayload | Where-Object { -not $manifestMap.ContainsKey($_) })
$extraInManifest = @($manifestMap.Keys | Where-Object { -not $fileMap.ContainsKey($_) })
Check ($manifestMap.Count -eq $actualPayload.Count) 'manifest.files count equals payload file count' ("manifest=" + $manifestMap.Count + " actual=" + $actualPayload.Count)
Check ($missingFromManifest.Count -eq 0) 'no payload file is missing from manifest.files' (($missingFromManifest | Select-Object -First 10) -join ', ')
Check ($extraInManifest.Count -eq 0) 'no manifest.files entry is missing on disk' (($extraInManifest | Select-Object -First 10) -join ', ')

$badFiles = New-Object System.Collections.ArrayList
$payloadTotalBytes = [int64]0
foreach ($rel in ($manifestMap.Keys | Sort-Object)) {
    if (-not $fileMap.ContainsKey($rel)) { continue }
    $fi = $fileMap[$rel]
    $payloadTotalBytes += [int64]$fi.Length
    $fe = $manifestMap[$rel]
    $sha = Get-Sha256 $fi.FullName
    if (([int64](Get-Prop $fe 'bytes') -ne [int64]$fi.Length) -or (([string](Get-Prop $fe 'sha256')).ToLowerInvariant() -ne $sha)) {
        [void]$badFiles.Add($rel)
    }
}
Check ($badFiles.Count -eq 0) 'every manifest.files entry has matching bytes and SHA-256' (($badFiles | Select-Object -First 10) -join ', ')
Check ([int](Get-Prop $manifest 'fileCount') -eq $manifestFiles.Count) 'manifest.fileCount matches manifest.files length'
Check ([int64](Get-Prop $manifest 'totalBytes') -eq $payloadTotalBytes) 'manifest.totalBytes matches actual payload bytes' ("declared=" + [string](Get-Prop $manifest 'totalBytes') + " actual=" + $payloadTotalBytes)

# ---------------------------------------------------------------------------
# SHA256SUMS.txt
# ---------------------------------------------------------------------------
Write-Host '-- SHA256SUMS.txt --'
$sumLines = @([IO.File]::ReadAllLines($sumsPath, [Text.Encoding]::UTF8) | Where-Object { $_.Trim().Length -gt 0 })
$sumMap = @{}
$badSumLines = New-Object System.Collections.ArrayList
foreach ($line in $sumLines) {
    $m = [regex]::Match($line, '^([0-9a-f]{64})  (.+)$')
    if (-not $m.Success) {
        [void]$badSumLines.Add($line)
        continue
    }
    $h = $m.Groups[1].Value.ToLowerInvariant()
    $rel = $m.Groups[2].Value
    if (-not (Test-SafeRelPath $rel)) {
        [void]$badSumLines.Add('unsafe:' + $rel)
        continue
    }
    if ($sumMap.ContainsKey($rel)) {
        [void]$badSumLines.Add('duplicate:' + $rel)
        continue
    }
    $sumMap[$rel] = $h
}
Check ($badSumLines.Count -eq 0) 'SHA256SUMS.txt uses "<64-hex>  <relative-path>" lines' (($badSumLines | Select-Object -First 5) -join '; ')
$expectedSumKeys = @($fileMap.Keys | Where-Object { $_ -ne 'SHA256SUMS.txt' })
$sumMissing = @($expectedSumKeys | Where-Object { -not $sumMap.ContainsKey($_) })
$sumExtra = @($sumMap.Keys | Where-Object { (-not $fileMap.ContainsKey($_)) -or ($_ -eq 'SHA256SUMS.txt') })
Check ($sumMissing.Count -eq 0) 'SHA256SUMS.txt covers every file except itself' (($sumMissing | Select-Object -First 10) -join ', ')
Check ($sumExtra.Count -eq 0) 'SHA256SUMS.txt contains no unknown paths' (($sumExtra | Select-Object -First 10) -join ', ')
$badSums = New-Object System.Collections.ArrayList
foreach ($rel in ($sumMap.Keys | Sort-Object)) {
    if (-not $fileMap.ContainsKey($rel)) { continue }
    if ((Get-Sha256 $fileMap[$rel].FullName) -ne $sumMap[$rel]) { [void]$badSums.Add($rel) }
}
Check ($badSums.Count -eq 0) 'SHA256SUMS.txt hashes match every file' (($badSums | Select-Object -First 10) -join ', ')
Check ($sumMap.ContainsKey('RELEASE-MANIFEST.json')) 'SHA256SUMS.txt includes RELEASE-MANIFEST.json'

# ---------------------------------------------------------------------------
# Layout and required files
# ---------------------------------------------------------------------------
Write-Host '-- package layout and required files --'
$allowedTop = @('app', 'hub', 'sdk-v4', 'examples', 'resources', 'README.md',
                'KNOWN-LIMITATIONS.md', 'run_hub_v4.py', 'run_v4_demo.py',
                'RELEASE-MANIFEST.json', 'SHA256SUMS.txt')
$actualTop = @(Get-ChildItem -LiteralPath $PkgRoot -Force | ForEach-Object { $_.Name })
$extraTop = @($actualTop | Where-Object { $allowedTop -notcontains $_ })
$missingTop = @($allowedTop | Where-Object { $actualTop -notcontains $_ })
Check ($extraTop.Count -eq 0) 'no unexpected top-level entries' ($extraTop -join ', ')
Check ($missingTop.Count -eq 0) 'all required top-level entries exist' ($missingTop -join ', ')

$requiredFiles = @(
    'app/WinControlBar.exe',
    'app/WinControlBar.dll',
    'app/WinControlBar.Hook.dll',
    'app/WinControlBar.deps.json',
    'app/WinControlBar.runtimeconfig.json',
    'app/WinControlBar.ico',
    'app/renderer/catalog.json',
    'app/coreclr.dll',
    'app/hostfxr.dll',
    'app/hostpolicy.dll',
    'app/Microsoft.ui.xaml.dll',
    'app/Microsoft.WindowsAppRuntime.dll',
    'app/Microsoft.WindowsAppRuntime.Bootstrap.dll',
    'app/resources.pri',
    'hub/deckhub2/__init__.py',
    'hub/deckhub2/__main__.py',
    'hub/deckhub2/api.py',
    'hub/deckhub2/bridge.py',
    'hub/deckhub2/catalog.py',
    'hub/deckhub2/constants.py',
    'hub/deckhub2/model.py',
    'hub/deckhub2/state.py',
    'hub/deckhub2/control_v4.py',
    'hub/deckhub2/control_v4_runtime.py',
    'hub/deckhub2/control_v4_adapter.py',
    'hub/deckhub2/control_v4_authority.py',
    'sdk-v4/wcb/__init__.py',
    'sdk-v4/wcb/v4/__init__.py',
    'sdk-v4/wcb/v4/client.py',
    'sdk-v4/wcb/v4/transport.py',
    'sdk-v4/wcb/v4/helpers.py',
    'sdk-v4/wcb/v4/errors.py',
    'sdk-v4/wcb/v4/_json.py',
    'sdk-v4/wcb/v4/README.md',
    'examples/v4_demo/provider.py',
    'resources/renderer/catalog.json',
    'run_hub_v4.py',
    'run_v4_demo.py',
    'README.md',
    'KNOWN-LIMITATIONS.md'
)
$missingRequired = @($requiredFiles | Where-Object { -not $fileMap.ContainsKey($_) })
Check ($missingRequired.Count -eq 0) 'all required component files exist' (($missingRequired | Select-Object -First 10) -join ', ')

$wcbDir = Join-Path $PkgRoot 'sdk-v4\wcb'
if (Test-Path -LiteralPath $wcbDir -PathType Container) {
    $wcbEntries = @(Get-ChildItem -LiteralPath $wcbDir -Force | ForEach-Object { $_.Name } | Where-Object { @('__init__.py', 'v4') -notcontains $_ })
    Check ($wcbEntries.Count -eq 0) 'sdk-v4/wcb contains only __init__.py and v4/' ($wcbEntries -join ', ')
}
$hubDir = Join-Path $PkgRoot 'hub'
if (Test-Path -LiteralPath $hubDir -PathType Container) {
    $hubEntries = @(Get-ChildItem -LiteralPath $hubDir -Force | ForEach-Object { $_.Name } | Where-Object { $_ -ne 'deckhub2' })
    Check ($hubEntries.Count -eq 0) 'hub/ contains only deckhub2/' ($hubEntries -join ', ')
}

# App catalog must match resource catalog
if ($fileMap.ContainsKey('app/renderer/catalog.json') -and $fileMap.ContainsKey('resources/renderer/catalog.json')) {
    $appCatSha = Get-Sha256 $fileMap['app/renderer/catalog.json'].FullName
    $resCatSha = Get-Sha256 $fileMap['resources/renderer/catalog.json'].FullName
    Check ($appCatSha -eq $resCatSha) 'app/renderer/catalog.json matches resources/renderer/catalog.json'
    $legacyMeta = Get-Prop $protocolsMeta 'legacyV2'
    Check (([string](Get-Prop $legacyMeta 'catalogSha256')).ToLowerInvariant() -eq $resCatSha) 'manifest.protocols.legacyV2.catalogSha256 matches catalog'
}

# ---------------------------------------------------------------------------
# PE / self-contained checks
# ---------------------------------------------------------------------------
Write-Host '-- PE and self-contained runtime --'
foreach ($peRel in @('app/WinControlBar.exe', 'app/WinControlBar.dll', 'app/WinControlBar.Hook.dll')) {
    if ($fileMap.ContainsKey($peRel)) {
        Check (Test-PeX64 $fileMap[$peRel].FullName) ($peRel + ' is a valid x64 PE image')
    } else {
        Fail ($peRel + ' missing for PE check')
    }
}
$runtimeConfigRel = 'app/WinControlBar.runtimeconfig.json'
if ($fileMap.ContainsKey($runtimeConfigRel)) {
    try {
        $rc = Read-JsonFile $fileMap[$runtimeConfigRel].FullName
        $ro = Get-Prop $rc 'runtimeOptions'
        $fw = @(Get-Prop $ro 'includedFrameworks')
        $fwNames = @($fw | ForEach-Object { [string](Get-Prop $_ 'name') })
        Check ($fwNames -contains 'Microsoft.NETCore.App') 'runtimeconfig.json declares included Microsoft.NETCore.App' ($fwNames -join ', ')
        $tfm = [string](Get-Prop $ro 'tfm')
        Check ($tfm -eq 'net10.0') 'runtimeconfig.json targets net10.0' $tfm
    } catch {
        Fail ('cannot parse runtimeconfig.json: ' + $_.Exception.Message)
    }
} else {
    Fail 'runtimeconfig.json missing for self-contained check'
}
$depsRel = 'app/WinControlBar.deps.json'
if ($fileMap.ContainsKey($depsRel)) {
    $depsSize = [int64]$fileMap[$depsRel].Length
    $depsHead = [IO.File]::ReadAllText($fileMap[$depsRel].FullName, [Text.Encoding]::UTF8)
    Check (($depsSize -gt 1000) -and ($depsHead -match 'WinControlBar\.dll')) 'WinControlBar.deps.json is present and references WinControlBar.dll'
}
$selfContainedRel = @('app/coreclr.dll', 'app/hostfxr.dll', 'app/hostpolicy.dll',
                      'app/Microsoft.WindowsAppRuntime.dll', 'app/Microsoft.ui.xaml.dll',
                      'app/Microsoft.WindowsAppRuntime.Bootstrap.dll', 'app/resources.pri')
$selfContainedMissing = @($selfContainedRel | Where-Object { -not $fileMap.ContainsKey($_) })
Check ($selfContainedMissing.Count -eq 0) 'self-contained .NET and Windows App SDK runtime files present' ($selfContainedMissing -join ', ')

# ---------------------------------------------------------------------------
# Forbidden legacy / M2 paths
# ---------------------------------------------------------------------------
Write-Host '-- forbidden legacy / M2 paths --'
foreach ($topForbidden in @('controls', 'launcher', 'sdk')) {
    $fp = Join-Path $PkgRoot $topForbidden
    Check (-not (Test-Path -LiteralPath $fp)) ('top-level forbidden path absent: ' + $topForbidden)
}
$forbiddenSegments = @('controls', 'launcher', 'launchers', 'custom-controls', 'authoring')
$forbiddenLeafPatterns = @('^controls-launcher\.py$', '^custom_control', '^controlinstaller',
                           '^customcontrolstore', '^customcontrolruntimeservice', '^managedcontrolruntime',
                           '^runs\.json$', '^approval-store\.json$', '^installed\.json$')
$legacyHits = New-Object System.Collections.ArrayList
foreach ($rel in ($fileMap.Keys | Sort-Object)) {
    $segs = @($rel.Split('/'))
    $lowerSegs = @($segs | ForEach-Object { $_.ToLowerInvariant() })
    $leaf = $lowerSegs[$lowerSegs.Count - 1]
    foreach ($seg in $lowerSegs) {
        if ($forbiddenSegments -contains $seg) { [void]$legacyHits.Add($rel + ' [segment ' + $seg + ']') }
        if (($seg -eq '__pycache__') -or $seg.EndsWith('.pyc') -or $seg.EndsWith('.pyo') -or $seg.EndsWith('.pdb')) {
            [void]$legacyHits.Add($rel + ' [generated artifact]')
        }
    }
    foreach ($pat in $forbiddenLeafPatterns) {
        if ($leaf -match $pat) { [void]$legacyHits.Add($rel + ' [legacy file]') }
    }
    if (($rel -match '(?i)(^|/)wcb/v2(/|$)') -or ($rel -match '(?i)^sdk-v4/wcb/(client|errors|models)\.py$')) {
        [void]$legacyHits.Add($rel + ' [legacy SDK v1/v2]')
    }
}
Check ($legacyHits.Count -eq 0) 'no frozen M2 / legacy controls / launcher / old SDK files' (($legacyHits | Select-Object -First 12) -join '; ')

# ---------------------------------------------------------------------------
# Secret / credential scan
# ---------------------------------------------------------------------------
Write-Host '-- secret / credential scan --'
$secretNameHits = New-Object System.Collections.ArrayList
$forbiddenNames = @('hub.json', 'bridge.json', 'mcp-secret.json', 'config.json', 'config.json.bak',
                    '.env', 'credentials.json', 'id_rsa', 'id_ed25519')
$forbiddenExts = @('.pem', '.key', '.pfx', '.p12', '.sqlite', '.sqlite3', '.db', '.kdbx', '.log')
foreach ($rel in ($fileMap.Keys | Sort-Object)) {
    $segs = @($rel.Split('/'))
    $leaf = $segs[$segs.Count - 1].ToLowerInvariant()
    if ($forbiddenNames -contains $leaf) { [void]$secretNameHits.Add($rel) }
    foreach ($ext in $forbiddenExts) {
        if ($leaf.EndsWith($ext)) { [void]$secretNameHits.Add($rel + ' [' + $ext + ']') }
    }
    if (($leaf -match '^\.env\.') -or ($leaf -match '^id_(rsa|ed25519|ecdsa)')) {
        [void]$secretNameHits.Add($rel)
    }
}
Check ($secretNameHits.Count -eq 0) 'no runtime secret / credential / log filenames in package' (($secretNameHits | Select-Object -First 12) -join '; ')

$textExts = @('.py', '.md', '.txt', '.json', '.yaml', '.yml', '.toml', '.ini', '.cfg', '.xml', '.html', '.js', '.css', '.ps1', '.cmd', '.bat')
$hashFiles = @('RELEASE-MANIFEST.json', 'SHA256SUMS.txt')
$secretPatterns = @(
    @{ name = 'quoted-secret-key'; rx = '(?i)["''](?:token|readToken|read_token|bridgeToken|bridge_token|http_token|mcpToken|mcp_token|secret|password|passwd|apiKey|api_key|client_secret)["'']\s*:\s*["''][0-9A-Za-z_\-]{16,}["'']' },
    @{ name = 'bearer-hex'; rx = '(?i)\bBearer\s+[0-9A-Fa-f]{24,}\b' },
    @{ name = 'assignment-hex'; rx = '(?i)\b(?:token|secret|password|passwd|api[_-]?key)\s*[:=]\s*["'']?[0-9A-Fa-f]{32,}["'']?' },
    @{ name = 'dpapi-blob'; rx = 'AQAAANCMnd8' }
)
$textSecretHits = New-Object System.Collections.ArrayList
foreach ($rel in ($fileMap.Keys | Sort-Object)) {
    $ext = [IO.Path]::GetExtension($rel).ToLowerInvariant()
    if ($textExts -notcontains $ext) { continue }
    $text = [IO.File]::ReadAllText($fileMap[$rel].FullName, [Text.Encoding]::UTF8)
    foreach ($p in $secretPatterns) {
        if ([regex]::IsMatch($text, $p.rx)) { [void]$textSecretHits.Add($rel + ' [' + $p.name + ']') }
    }
    if ($hashFiles -notcontains $rel) {
        $checkHex = $true
        if ($rel.StartsWith('app/') -and ($rel -notmatch '(?i)^app/(renderer/|WinControlBar\.runtimeconfig\.json$)')) { $checkHex = $false }
        if ($checkHex -and [regex]::IsMatch($text, '(?<![0-9a-fA-F])[0-9a-fA-F]{64}(?![0-9a-fA-F])')) {
            [void]$textSecretHits.Add($rel + ' [64-hex literal]')
        }
    }
}
Check ($textSecretHits.Count -eq 0) 'no token / credential patterns in text files' (($textSecretHits | Select-Object -First 15) -join '; ')

# ---------------------------------------------------------------------------
# Summary
# ---------------------------------------------------------------------------
Write-Host ''
if ($script:Failures.Count -eq 0) {
    $hookOut = $actualHook
    if (-not $hookOut) { $hookOut = '(missing)' }
    Write-Host ('RELEASE VERIFY: PASS (' + $script:PassCount + ' checks)')
    Write-Host ('  package   : ' + $PkgRoot)
    Write-Host ('  files     : ' + $fileMap.Count + ' (' + $payloadTotalBytes + ' payload bytes)')
    Write-Host ('  hook sha  : ' + $hookOut)
    exit 0
} else {
    Write-Host ('RELEASE VERIFY: FAIL (' + $script:Failures.Count + ' failed / ' + $script:Checks + ' checks)')
    Write-Host ('  package: ' + $PkgRoot)
    $idx = 0
    foreach ($failure in $script:Failures) {
        $idx++
        Write-Host ('  ' + $idx + '. ' + $failure)
    }
    exit 1
}
