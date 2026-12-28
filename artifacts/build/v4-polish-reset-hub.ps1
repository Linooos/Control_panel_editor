$ErrorActionPreference='Continue'
"=== reset start $((Get-Date).ToString('o'))"
$app=Get-Process -Id 4092 -ErrorAction SilentlyContinue
if($app){"App CloseMainWindow=$($app.CloseMainWindow())"; if(-not $app.WaitForExit(4000)){"force stop App"; Stop-Process -Id 4092 -Force -ErrorAction SilentlyContinue}else{"App exited gracefully"}}
Start-Sleep -Seconds 1
$hub=Get-Process -Id 5412 -ErrorAction SilentlyContinue
if($hub){"Stop old Hub PID 5412"; Stop-Process -Id 5412 -Force -ErrorAction SilentlyContinue}
Start-Sleep -Seconds 1
Get-Process -Name ShellHost -ErrorAction SilentlyContinue | ForEach-Object {"Stop hooked ShellHost PID $($_.Id)"; Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue}
Start-Sleep -Seconds 4
"post-stop proc: " + ((Get-CimInstance Win32_Process | Where-Object {$_.Name -match '^WinControlBar|^python|^ShellHost|^explorer'} | ForEach-Object {"$($_.Name):$($_.ProcessId) parent=$($_.ParentProcessId)"}) -join '; ')
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $b='C:\WCB\v4ui-backup'; New-Item -ItemType Directory -Force $b | Out-Null
Copy-Item "$sd\deployments.json" "$b\deployments.retired-before-polish-reset.json" -Force
Copy-Item "$sd\hub.json" "$b\hub.before-polish-reset.json" -Force -ErrorAction SilentlyContinue
"archived retired store sha=$((Get-FileHash "$b\deployments.retired-before-polish-reset.json" -Algorithm SHA256).Hash) bytes=$((Get-Item "$b\deployments.retired-before-polish-reset.json").Length)"
foreach($f in @('deployments.json','hub.json','bridge.json','hub.lock')){ $p=Join-Path $sd $f; if(Test-Path $p){Remove-Item $p -Force; "$f removed=$(-not (Test-Path $p))"} }
"drafts/config untouched (deployments removed temporarily)."
$r=[wmiclass]::new('Win32_Process').Create('"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background')
"WMI Create new Hub ReturnValue=$($r.ReturnValue) pid=$($r.ProcessId)"
Start-Sleep -Seconds 7
"=== after clean Hub start"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match '^WinControlBar|^python|^ShellHost|^explorer|^WindowsTerminal|^OpenConsole'} | Sort-Object Name | Select-Object Name,ProcessId,ParentProcessId,CreationDate,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 280
"hub.json exists=$(Test-Path "$sd\hub.json")"; Get-ChildItem $sd -Filter 'deployments*' -Force | Select-Object Name,Length | Format-Table -AutoSize | Out-String
if(Test-Path "$sd\hub.json"){$hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; "hub.json pid=$($hj.pid) url=$($hj.url) runtime=$($hj.runtime) version=$($hj.runtimeVersion)"; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm; "status ok=$($s.ok) runtime=$($s.runtime) pid=$($s.pid) active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) hook.injected=$($s.hook.injected) targetPid=$($s.hook.targetPid) bridge=$($s.bridge.hookConnected) providers="+(($s.providers|ConvertTo-Json -Depth 4 -Compress))}
