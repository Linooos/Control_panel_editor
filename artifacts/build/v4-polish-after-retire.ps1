$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $rm=@{Authorization="Bearer $($hj.readToken)"}
"=== time $((Get-Date).ToString('o')) hubPid=$($hj.pid)"
$list=Invoke-RestMethod "$($hj.url)/control/v1/deployments" -Headers $hm; "activeList count=$($list.deployments.Count)"
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment; "deployment=$($d.deploymentId) rev=$($d.revision) status=$($d.status) rollbackOf=$($d.rollbackOf) groups=" + (($d.blueprint.groups|ForEach-Object {$_.id}) -join ',')
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm; "runtime=$($s.runtime) active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) hook.injected=$($s.hook.injected) targetPid=$($s.hook.targetPid) bridge=$($s.bridge.hookConnected) providers="+(($s.providers|ConvertTo-Json -Depth 4 -Compress))
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers $rm; "snapshot seq=$($snap.seq) providers=$($snap.providers.Count) truncated=$($snap.truncated)"
$ps=Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw|ConvertFrom-Json; "provider pid=$($ps.pid) registered=$($ps.registered) online hub above; eventsSeen=$($ps.eventsSeen) patches=$($ps.patches)"
"=== hook tail"; Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 10
$disk=Get-Content "$sd\deployments.json" -Raw -Encoding UTF8|ConvertFrom-Json; foreach($slot in $disk.slots){$revtxt=@(); foreach($rv in $slot.revisions){$s2="rev$($rv.revision)"; if($null -ne $rv.rollbackOf){$s2+="(rollbackOf=$($rv.rollbackOf))"}; $revtxt+=$s2}; "disk slot=$($slot.deploymentId) status=$($slot.status) currentRevision=$($slot.currentRevision) revisions=$($revtxt -join ', ')"}
