# Official MCP Python SDK interoperability run against the real App MCP runtime.
# Starts `McpTests --serve` twice (read-only, then Draft) on ephemeral loopback
# ports, runs tests/app-v3-mcp/interop_mcp_sdk.py against each, and never prints
# the bearer token.
param(
    [string]$PythonExe = "",
    [string]$Exe = ""
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $PythonExe) { $PythonExe = Join-Path $repo '.runtime\mcp-interop-venv\Scripts\python.exe' }
if (-not (Test-Path $PythonExe)) {
    Write-Output "INTEROP_FAIL python interpreter not found: $PythonExe"
    exit 2
}
if (-not $Exe) {
    $candidate = Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\McpTests.exe'
    if (Test-Path $candidate) { $Exe = $candidate }
    else {
        $found = Get-ChildItem (Join-Path $PSScriptRoot 'bin\Release') -Recurse -Filter 'McpTests.exe' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($found) { $Exe = $found.FullName }
    }
}
if (-not $Exe -or -not (Test-Path $Exe)) {
    Write-Output "INTEROP_FAIL host executable not found; build tests/app-v3-mcp first"
    exit 2
}

$probe = Join-Path $repo 'tests\app-v3-mcp\interop_mcp_sdk.py'
$failures = 0

foreach ($mode in @('readonly', 'draft')) {
    $work = Join-Path $env:TEMP ("wcb-mcp-sdk-" + $mode + "-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    $handoff = Join-Path $work 'handoff.json'
    $stop = Join-Path $work 'stop.flag'
    $hostOut = Join-Path $work 'host.out'
    $hostErr = Join-Path $work 'host.err'
    $hostArgs = @('--serve', '--work', $work, '--handoff', $handoff, '--stop', $stop, '--max-ms', '90000')
    if ($mode -eq 'draft') { $hostArgs += '--draft' }
    $quoted = ($hostArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $hostProc = $null
    $token = ''
    try {
        $hostProc = Start-Process -FilePath $Exe -ArgumentList $quoted -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput $hostOut -RedirectStandardError $hostErr
        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        while (-not (Test-Path $handoff) -and [DateTime]::UtcNow -lt $deadline) {
            if ($hostProc.HasExited) { break }
            Start-Sleep -Milliseconds 100
        }
        if (-not (Test-Path $handoff)) {
            Write-Output "INTEROP_FAIL mode=$mode host did not produce handoff (exited=$($hostProc.HasExited))"
            if (Test-Path $hostErr) {
                $safeErr = (Get-Content $hostErr -Raw) -replace '(?i)bearer\s+[0-9a-f]{64}', 'Bearer <redacted>'
                Write-Output ("host.err: " + $safeErr.Trim())
            }
            $failures++
            continue
        }
        $handoffObj = Get-Content $handoff -Raw | ConvertFrom-Json
        $token = [string]$handoffObj.token
        if ($token.Length -ne 64) {
            Write-Output "INTEROP_FAIL mode=$mode handoff token shape unexpected"
            $failures++
            continue
        }

        $probeOut = & $PythonExe $probe $handoff $mode 2>&1 | ForEach-Object { $_.ToString() }
        $probeExit = $LASTEXITCODE
        $rawProbe = ($probeOut -join "`n")
        $probeLeaked = $rawProbe.Contains($token)
        foreach ($line in $probeOut) {
            Write-Output ($line.Replace($token, '<redacted>'))
        }
        Write-Output "INFO interop mode=$mode probe_exit=$probeExit token_leak_in_probe_output=$probeLeaked"
        if ($probeExit -ne 0 -or $probeLeaked) { $failures++ }
    }
    finally {
        if ($hostProc -and -not $hostProc.HasExited) {
            try { Set-Content -Path $stop -Value 'stop' -Encoding ASCII } catch { }
            if (-not $hostProc.WaitForExit(15000)) {
                try { $hostProc.Kill() } catch { }
                try { $hostProc.WaitForExit(5000) } catch { }
            }
        }
        if ($hostProc) {
            try {
                if (Test-Path $hostOut) {
                    foreach ($line in (Get-Content $hostOut)) { Write-Output ("HOST[" + $mode + "] " + $line.Replace($token, '<redacted>')) }
                }
            } catch { }
            try { $hostProc.Dispose() } catch { }
        }
        try { Remove-Item -Path $work -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}

if ($failures -gt 0) {
    Write-Output "INTEROP_RESULT: FAIL ($failures mode(s) failed)"
    exit 1
}
Write-Output "INTEROP_RESULT: PASS (official MCP Python SDK readonly + draft)"
exit 0
