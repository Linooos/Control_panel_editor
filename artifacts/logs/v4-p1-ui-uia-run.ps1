# Uploads the guest UIA dump helper, runs it for the current screen, saves the
# ASCII-safe tree under artifacts/logs/v4-p1-uia-<Label>.txt and prints a summary.
param([Parameter(Mandatory=$true)][string]$Label, [int]$MaxDepth = 40, [int]$MaxNodes = 4000)
$ErrorActionPreference = 'Continue'
$logs = $PSScriptRoot
$vt = Join-Path $logs 'v4-p1-ui-vt.ps1'
$src = Join-Path $logs 'v4-p1-ui-uia.ps1'
$b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($src))
$gOut = "C:\WCB\v4_uia_$Label.txt"
$s = "[IO.File]::WriteAllBytes('C:\WCB\v4_uia_dump.ps1',[Convert]::FromBase64String('$b64')); & powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\WCB\v4_uia_dump.ps1' -OutFile '$gOut' -MaxDepth $MaxDepth -MaxNodes $MaxNodes"
$run = & $vt -Tool vm_powershell -ArgsJson (@{script=$s; timeout_seconds=90} | ConvertTo-Json -Compress)
$runLine = ($run | Select-Object -First 3) -join ' '
$readJson = Join-Path $logs ("v4-p1-uia-$Label.json")
$argsJson = @{path=$gOut; max_bytes=900000; encoding='utf8'} | ConvertTo-Json -Compress
$null = & $vt -Tool vm_read_file -ArgsJson $argsJson -SaveJson $readJson
$raw = [IO.File]::ReadAllText($readJson)
$obj = $raw | ConvertFrom-Json
$content = $obj.structuredContent.content
$txtPath = Join-Path $logs ("v4-p1-uia-$Label.txt")
[IO.File]::WriteAllText($txtPath, $content, (New-Object System.Text.UTF8Encoding($false)))
Write-Output ("run: " + $runLine)
Write-Output ("saved: " + $txtPath + " chars=" + $content.Length)
