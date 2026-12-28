$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}
"=== time $((Get-Date).ToString('o'))"
"=== active list GET /control/v1/deployments"
$list=Invoke-RestMethod "$($hj.url)/control/v1/deployments" -Headers $hm
"count=$($list.deployments.Count)"
"=== GET /control/v1/deployments/power_preview"
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment
$d | Select-Object deploymentId,revision,status,approvedAt,digest,activatedAt,rollbackOf,@{n='provider';e={$_.blueprint.provider.id}},@{n='groups';e={($_.blueprint.groups|ForEach-Object {$_.id}) -join ','}} | Format-List | Out-String
"=== status"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm
"runtime=$($s.runtime); active=$($s.deployments.active) retired=$($s.deployments.retired) revisionsRetained=$($s.deployments.revisionsRetained); hook.injected=$($s.hook.injected) hook.targetPid=$($s.hook.targetPid) hook.lastError=$($s.hook.lastError); bridge.hookConnected=$($s.bridge.hookConnected); providers="+(($s.providers|ConvertTo-Json -Depth 5 -Compress))
"=== snapshot"
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers @{Authorization="Bearer $($hj.readToken)"}
"keys=" + (($snap.PSObject.Properties.Name) -join ','); "seq=$($snap.seq) providers.Count=$($snap.providers.Count) truncated=$($snap.truncated)"
"=== provider state"
$ps=Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw|ConvertFrom-Json; "pid=$($ps.pid) registered=$($ps.registered) eventsSeen=$($ps.eventsSeen) patches=$($ps.patches) lastError=$($ps.lastError|ConvertTo-Json -Compress)"
Get-CimInstance Win32_Process -Filter "Name='python.exe'" | Select-Object ProcessId,CommandLine | Format-Table -AutoSize | Out-String
"=== hook tail"
Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 12
"=== disk deployments slots summary"
$disk=Get-Content "$sd\deployments.json" -Raw -Encoding UTF8|ConvertFrom-Json
foreach($slot in $disk.slots){$revtxt=@(); foreach($rv in $slot.revisions){$s2="rev$($rv.revision)"; if($null -ne $rv.rollbackOf){$s2+="(rollbackOf=$($rv.rollbackOf))"}; $revtxt+=$s2}; $gl=($slot.revisions[-1].blueprint.groups|ForEach-Object {$_.id}) -join ','; "slot=$($slot.deploymentId) status=$($slot.status) currentRevision=$($slot.currentRevision) revisions=$($revtxt -join ', ') lastGroups=$gl"}
