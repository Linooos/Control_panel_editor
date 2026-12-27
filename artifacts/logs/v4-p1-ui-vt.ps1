# Host-side helper for v4-p1 UI matrix evidence collection.
# Wraps the repo-bundled vmtools CLI and saves raw MCP results under artifacts/logs.
param(
    [Parameter(Mandatory=$true)][string]$Tool,
    [string]$ArgsJson = '{}',
    [string]$SaveJson = '',
    [string]$SavePng = ''
)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$vt = Join-Path $root 'vmtools\scripts\vmtools.ps1'
$cfg = Join-Path $root '.runtime\vmtools\client.json'
if ($ArgsJson.Trim().Length -gt 1 -and -not (Test-Path -LiteralPath $ArgsJson)) {
    $argsFile = Join-Path $env:TEMP ("wcb-vt-args-" + [guid]::NewGuid().ToString('N') + '.json')
    [System.IO.File]::WriteAllText($argsFile, $ArgsJson, (New-Object System.Text.UTF8Encoding($false)))
    $errFile = Join-Path $env:TEMP ("wcb-vt-err-" + [guid]::NewGuid().ToString('N') + '.log')
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $vt call $Tool --args-file $argsFile --config $cfg 2>$errFile
    Remove-Item -LiteralPath $argsFile -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $errFile -Force -ErrorAction SilentlyContinue
} else {
    $errFile = Join-Path $env:TEMP ("wcb-vt-err-" + [guid]::NewGuid().ToString('N') + '.log')
    $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $vt call $Tool $ArgsJson --config $cfg 2>$errFile
    Remove-Item -LiteralPath $errFile -Force -ErrorAction SilentlyContinue
}
$text = ($out -join "`n")
if ($SaveJson) { [System.IO.File]::WriteAllText($SaveJson, $text, (New-Object System.Text.UTF8Encoding($false))) }
$parsed = $null
try { $parsed = $text | ConvertFrom-Json } catch {}
if (-not $parsed) { Write-Output $text; exit 1 }
if ($parsed.isError) { Write-Output ("isError=true: " + ($parsed.content | ConvertTo-Json -Depth 6 -Compress)); exit 2 }
if ($SavePng) {
    $img = $parsed.content | Where-Object { $_.type -eq 'image' } | Select-Object -First 1
    if ($img) {
        [System.IO.File]::WriteAllBytes($SavePng, [Convert]::FromBase64String($img.data))
        $sc = $parsed.structuredContent
        Write-Output ("saved " + $SavePng + " bytes=" + (Get-Item -LiteralPath $SavePng).Length + " meta=" + ($sc | Select-Object -Property * -ExcludeProperty *base64* | ConvertTo-Json -Depth 4 -Compress))
    } else { Write-Output 'no image content in result' ; exit 3 }
} elseif ($Tool -eq 'vm_powershell') {
    $sc = $parsed.structuredContent
    if ($sc) {
        Write-Output ("exit_code=" + $sc.exit_code + " timed_out=" + $sc.timed_out + " truncated=" + $sc.truncated + " duration_ms=" + $sc.duration_ms)
        if ($sc.stdout) { Write-Output "--- stdout ---"; Write-Output $sc.stdout }
        if ($sc.stderr) { Write-Output "--- stderr ---"; Write-Output $sc.stderr }
    } else { Write-Output $text }
} else {
    $sc = $parsed.structuredContent
    if ($sc) { Write-Output ($sc | ConvertTo-Json -Depth 8) } else { Write-Output $text }
}
