$ErrorActionPreference='Continue'
"=== followup baseline $((Get-Date).ToString('o'))"
Get-CimInstance Win32_OperatingSystem | ForEach-Object {"LastBoot=$($_.LastBootUpTime.ToString('o'))"}
Get-CimInstance Win32_Process | Where-Object {$_.Name -match '^WinControlBar|^python|^WindowsTerminal|^OpenConsole|^explorer|^ShellHost'} | Sort-Object Name | Select-Object Name,ProcessId,ParentProcessId,ExecutablePath,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 280
Get-Process WinControlBar -ErrorAction SilentlyContinue | Select-Object Id,MainWindowTitle,Responding | Format-Table -AutoSize | Out-String
Get-FileHash 'C:\Program Files\WinControlBar\WinControlBar.dll','C:\Program Files\WinControlBar\WinControlBar.exe','C:\Program Files\WinControlBar\WinControlBar.Hub.exe','C:\Program Files\WinControlBar\WinControlBar.Hook.dll' -Algorithm SHA256 | ForEach-Object {"$($_.Hash)  $($_.Path)"}
"=== HKCU Run"; (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').'WinControlBar.Hub'
"=== hub state API summary"
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $rm=@{Authorization="Bearer $($hj.readToken)"}
"hub pid=$($hj.pid) port=$($hj.port) runtime=$($hj.runtime)"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm
"ok=$($s.ok) runtime=$($s.runtime) active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) hook.injected=$($s.hook.injected) targetPid=$($s.hook.targetPid) providerOnline=$($s.providers[0].online) providerRegistered=$($s.providers[0].registered)"
"activeList=" + ((Invoke-RestMethod "$($hj.url)/control/v1/deployments" -Headers $hm).deployments.Count)
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment; "slot power_preview revision=$($d.revision) status=$($d.status) rollbackOf=$($d.rollbackOf)"
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers $rm; "snapshot seq=$($snap.seq) providers=$($snap.providers.Count)"
$ps=Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw|ConvertFrom-Json; "provider pid=$($ps.pid) registered=$($ps.registered) eventsSeen=$($ps.eventsSeen) patches=$($ps.patches) lastError=$($ps.lastError|ConvertTo-Json -Compress)"
