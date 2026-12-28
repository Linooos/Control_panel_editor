$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path 'src/hub-native/WinControlBar.Hub/bin/Release/net10.0-windows/WinControlBar.Hub.exe').Path
$artifacts = (Resolve-Path 'artifacts/build').Path
$state = Join-Path $env:TEMP ('wcb-hub-fix-bg-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $state | Out-Null
$stdout = Join-Path $artifacts 'hub-fix-bg-stdout.txt'
$stderr = Join-Path $artifacts 'hub-fix-bg-stderr.txt'
$p = Start-Process -FilePath $exe -ArgumentList @('--background', '--state-dir', $state, '--no-hook', '--no-bridge', '--no-log-file') -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
$hubJson = Join-Path $state 'hub.json'
$sw = [Diagnostics.Stopwatch]::StartNew()
while (-not (Test-Path $hubJson) -and $sw.ElapsedMilliseconds -lt 10000 -and -not $p.HasExited) { Start-Sleep -Milliseconds 100 }
$p.Refresh()
Write-Output "bg_started=$([bool](Test-Path $hubJson)) exited=$($p.HasExited) wait_ms=$($sw.ElapsedMilliseconds) main_window_handle=$($p.MainWindowHandle) main_window_title=[$($p.MainWindowTitle)]"
if (Test-Path $hubJson) {
    $h = Get-Content $hubJson -Raw | ConvertFrom-Json
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$($h.port)/v2/health" -UseBasicParsing -TimeoutSec 5
    Write-Output "bg_health=$([int]$r.StatusCode) body_len=$($r.RawContentLength)"
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name)
    Write-Output "bg_child_processes=[$($children -join ',')]"
}
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }
Start-Sleep -Milliseconds 250
Write-Output "bg_stdout_bytes=$((Get-Item $stdout).Length) bg_stderr_bytes=$((Get-Item $stderr).Length)"
Remove-Item $state -Recurse -Force -ErrorAction SilentlyContinue
