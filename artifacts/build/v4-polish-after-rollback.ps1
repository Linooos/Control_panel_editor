$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $rm=@{Authorization="Bearer $($hj.readToken)"}
"=== time $((Get-Date).ToString('o')) hubPid=$($hj.pid)"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm; "runtime=$($s.runtime) active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) hook.injected=$($s.hook.injected) targetPid=$($s.hook.targetPid) bridge=$($s.bridge.hookConnected) providerOnline=$($s.providers[0].online) registered=$($s.providers[0].registered)"
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment
"deployment=$($d.deploymentId) rev=$($d.revision) status=$($d.status) rollbackOf=$($d.rollbackOf) approvedAt=$($d.approvedAt) digest=$($d.digest) groups=" + (($d.blueprint.groups|ForEach-Object {"$($_.id):$($_.title)"}) -join ', ')
foreach($rev in 1,2,3){$x=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview?revision=$rev" -Headers $hm).deployment; "history rev=$($x.revision) status=$($x.status) approvedAt=$($x.approvedAt) rollbackOf=$($x.rollbackOf) groups=" + (($x.blueprint.groups|ForEach-Object {$_.id}) -join ',')}
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers $rm; "snapshot seq=$($snap.seq) providers=$($snap.providers.Count) groups=" + (($snap.providers[0].groups|ForEach-Object {"$($_.id):items=$($_.items.Count)"}) -join ',')
"=== hook tail"; Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 8
