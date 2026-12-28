$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $rm=@{Authorization="Bearer $($hj.readToken)"}
"=== time $((Get-Date).ToString('o')) hubPid=$($hj.pid)"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm; "runtime=$($s.runtime) active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) hook.injected=$($s.hook.injected) targetPid=$($s.hook.targetPid) bridge=$($s.bridge.hookConnected) providerOnline=$($s.providers[0].online) registered=$($s.providers[0].registered)"
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment
"deployment=$($d.deploymentId) rev=$($d.revision) status=$($d.status) rollbackOf=$($d.rollbackOf) approvedAt=$($d.approvedAt) digest=$($d.digest) provider=$($d.blueprint.provider.id)/$($d.blueprint.provider.title)/$($d.blueprint.provider.order)"
"groups=" + (($d.blueprint.groups|ForEach-Object {"$($_.id):$($_.title):$($_.template):items=$($_.items.Count)"}) -join '; ')
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers $rm; "snapshot seq=$($snap.seq) providers=$($snap.providers.Count) online=$($snap.providers[0].online) groups=" + (($snap.providers[0].groups|ForEach-Object {"$($_.id):items=$($_.items.Count)"}) -join ', ')
"=== hook tail"; Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 12
"=== provider state"; $ps=Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw|ConvertFrom-Json; "pid=$($ps.pid) started=$($ps.started) registered=$($ps.registered) eventsSeen=$($ps.eventsSeen) patches=$($ps.patches) lastError=$($ps.lastError|ConvertTo-Json -Compress)"
