$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $h=@{Authorization="Bearer $($hj.manageToken)"}
"=== time $((Get-Date).ToString('o'))"
"=== active deployments list"
$list=Invoke-RestMethod "$($hj.url)/control/v1/deployments" -Headers $h
"count=$($list.deployments.Count)"
foreach($rec in $list.deployments){ "id=$($rec.deploymentId) revision=$($rec.revision) status=$($rec.status) rollbackOf=$($rec.rollbackOf) groups=$(($rec.blueprint.groups|ForEach-Object {$_.id}) -join ',')" }
"=== GET deployment power_preview"
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $h).deployment
$d | Select-Object deploymentId,revision,status,approvedAt,digest,activatedAt,rollbackOf,@{n='provider';e={$_.blueprint.provider|ConvertTo-Json -Compress}},@{n='groups';e={($_.blueprint.groups|ForEach-Object {"$($_.id)|$($_.title)|$($_.template)|items=$($_.items.Count)"}) -join '; '}} | Format-List | Out-String -Width 220
"=== GET deployment revision 1 and 2/3 fields"
foreach($rev in 1,2,3){ try{$x=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview?revision=$rev" -Headers $h).deployment; "rev=$($x.revision) status=$($x.status) approvedAt=$($x.approvedAt) rollbackOf=$($x.rollbackOf) groups=$(($x.blueprint.groups|ForEach-Object {$_.id}) -join ',')"}catch{"rev=$rev error=$($_.Exception.Message)"} }
"=== status"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $h
"runtime=$($s.runtime); active=$($s.deployments.active) retired=$($s.deployments.retired) revisionsRetained=$($s.deployments.revisionsRetained); hook.injected=$($s.hook.injected) hook.targetPid=$($s.hook.targetPid); bridge.hookConnected=$($s.bridge.hookConnected); provider s1s2.demo online=$($s.providers[0].online) registered=$($s.providers[0].registered)"
"=== snapshot"
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers @{Authorization="Bearer $($hj.readToken)"}
"seq=$($snap.seq) providers=$($snap.providers.Count)"
foreach($p in $snap.providers){"provider=$($p.id) online=$($p.online) groups="+(($p.groups|ForEach-Object {"$($_.id)|$($_.title)|$($_.template)"}) -join '; ')}
"=== hook tail"
Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 10
"=== disk deployments summary"
$disk=Get-Content "$sd\deployments.json" -Raw -Encoding UTF8|ConvertFrom-Json
foreach($slot in $disk.slots){"slot=$($slot.deploymentId) status=$($slot.status) currentRevision=$($slot.currentRevision) revisions="+(($slot.revisions|ForEach-Object {"rev$($_.revision)"+(if($_.rollbackOf){"(rollbackOf=$($_.rollbackOf))"})}) -join ', ')+" groupsLast="+(($slot.revisions[-1].blueprint.groups|ForEach-Object {$_.id}) -join ',')}
