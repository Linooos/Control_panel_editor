$ErrorActionPreference='Continue'
"=== before stop $(Get-Date -Format o)"
$targets=@(988,3348,3444,3380,1564,3548)
Get-Process -Id $targets -ErrorAction SilentlyContinue | Select-Object Id,ProcessName,MainWindowTitle,Responding | Format-Table -AutoSize | Out-String
$app=Get-Process -Id 988 -ErrorAction SilentlyContinue
if($app){ $closed=$app.CloseMainWindow(); "App CloseMainWindow=$closed"; if(-not $app.WaitForExit(3000)){"App did not exit in 3s; Stop-Process"; Stop-Process -Id 988 -Force -ErrorAction SilentlyContinue} else {"App exited gracefully"} }
foreach($id in @(3348,3444)){ $p=Get-Process -Id $id -ErrorAction SilentlyContinue; if($p){"Stop-Process $id $($p.ProcessName)"; Stop-Process -Id $id -Force -ErrorAction SilentlyContinue} }
Start-Sleep -Seconds 1
foreach($name in @('WindowsTerminal','OpenConsole')){ Get-Process -Name $name -ErrorAction SilentlyContinue | ForEach-Object {"Stop-Process $($_.Id) $name"; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue} }
$sh=Get-Process -Id 3548 -ErrorAction SilentlyContinue; if($sh){"Stop old Hooked ShellHost $($sh.Id)"; Stop-Process -Id 3548 -Force -ErrorAction SilentlyContinue}
Start-Sleep -Seconds 4
"=== after stop $(Get-Date -Format o)"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match 'WinControlBar|python|WindowsTerminal|OpenConsole|ShellHost'} | Sort-Object Name | Select-Object Name,ProcessId,ParentProcessId,CreationDate,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 280
"=== backup and clear stale pointers"
$b='C:\WCB\v4ui-backup'; New-Item -ItemType Directory -Force $b | Out-Null
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"
Copy-Item "$sd\deployments.json","$sd\hub.json","$sd\bridge.json" $b -Force -ErrorAction SilentlyContinue
if(Test-Path "$sd\hub.log"){Copy-Item "$sd\hub.log" "$b\hub.log.before-native2" -Force -ErrorAction SilentlyContinue}
Get-ChildItem $b | Select-Object Name,Length | Format-Table -AutoSize | Out-String
foreach($f in @('hub.json','bridge.json','hub.lock')){ $p=Join-Path $sd $f; if(Test-Path $p){Remove-Item $p -Force -ErrorAction SilentlyContinue; "removed stale $f exists=$(Test-Path $p)"} }
"deployments exists=$(Test-Path "$sd\deployments.json") bytes=$((Get-Item "$sd\deployments.json").Length)"
Get-ChildItem $sd -Force | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
"=== still locking install dir?"
Get-CimInstance Win32_Process | Where-Object {$_.ExecutablePath -like 'C:\Program Files\WinControlBar\*' -or $_.CommandLine -like '*WinControlBar*'} | Select-Object Name,ProcessId,CommandLine | Format-Table -AutoSize | Out-String -Width 260
