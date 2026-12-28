$ErrorActionPreference='Continue'
"=== time $((Get-Date).ToString('o'))"
"provider script sha256=$((Get-FileHash 'C:\WCB\e2e_provider.py' -Algorithm SHA256).Hash)"
$start=[wmiclass]::new('Win32_Process').Create('"C:\WCB\python\python.exe" C:\WCB\e2e_provider.py')
"WMI Create ReturnValue=$($start.ReturnValue) pid=$($start.ProcessId)"
Start-Sleep -Seconds 4
"=== provider state"
if(Test-Path 'C:\WCB\logs\v4-native-provider-state.json'){Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw}
"=== proc"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match 'python|WinControlBar'} | Select-Object Name,ProcessId,ParentProcessId,ExecutablePath,CommandLine | Format-Table -AutoSize | Out-String -Width 240
"=== status"
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw|ConvertFrom-Json; $h=@{Authorization="Bearer $($hj.manageToken)"}
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $h
$s | Select-Object ok,runtime,runtimeVersion,pid,hubInstanceId,legacyProviderPublish,@{n='bridge.hookConnected';e={$_.bridge.hookConnected}},@{n='hook.injected';e={$_.hook.injected}},@{n='hook.targetPid';e={$_.hook.targetPid}},@{n='hook.lastError';e={$_.hook.lastError}},deployments,providers | ConvertTo-Json -Depth 8
"=== snapshot summary"
try{$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers @{Authorization="Bearer $($hj.readToken)"}; "seq=$($snap.seq) connected=$($snap.connected) providers=$(($snap.providers|ConvertTo-Json -Depth 4 -Compress)) rows=" + (($snap.rows|ForEach-Object {"$($_.id):$($_.provider):$($_.template):items=$($_.items.Count)"}) -join '; ')}catch{"snapshot error: $($_.Exception.Message)"}
