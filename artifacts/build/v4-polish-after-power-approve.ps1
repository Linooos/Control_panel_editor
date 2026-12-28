$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $rm=@{Authorization="Bearer $($hj.readToken)"}
"=== time $((Get-Date).ToString('o')) hubPid=$($hj.pid) port=$($hj.port)"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm; "runtime=$($s.runtime) active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) hook.injected=$($s.hook.injected) targetPid=$($s.hook.targetPid) bridge=$($s.bridge.hookConnected) providerOnline=$($s.providers[0].online) registered=$($s.providers[0].registered)"
$list=Invoke-RestMethod "$($hj.url)/control/v1/deployments" -Headers $hm; "activeList count=$($list.deployments.Count)"
foreach($r in $list.deployments){"id=$($r.deploymentId) rev=$($r.revision) status=$($r.status) title=$($r.blueprint.provider.title) order=$($r.blueprint.provider.order) groups=$(($r.blueprint.groups|ForEach-Object {$_.id}) -join ',') digest=$($r.digest)"}
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers $rm; "snapshot seq=$($snap.seq) providers=$($snap.providers.Count) groups=$(($snap.providers[0].groups|ForEach-Object {$_.id}) -join ',')"
"=== hook tail"; Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 8
