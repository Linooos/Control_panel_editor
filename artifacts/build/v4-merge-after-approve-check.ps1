$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $h=@{Authorization="Bearer $($hj.manageToken)"}
"=== time $((Get-Date).ToString('o'))"
"=== GET /control/v1/deployments/power_preview"
$d=Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $h
$r=$d.deployment
$r | Select-Object deploymentId,revision,status,approvedBy,approvedAt,digest,activatedAt,rollbackOf,@{n='provider';e={$_.blueprint.provider}},@{n='groups';e={($_.blueprint.groups|ForEach-Object {"$($_.id)|$($_.title)|$($_.template)|items=$($_.items.Count)|"+(($_.items|ForEach-Object {"$($_.id):$($_.kind)"}) -join ',')}) -join '; '}} | Format-List | Out-String -Width 260
"=== GET /control/v1/status summary"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $h
"runtime=$($s.runtime) active=$($s.deployments.active) retired=$($s.deployments.retired) revisionsRetained=$($s.deployments.revisionsRetained) providers="+(($s.providers|ConvertTo-Json -Depth 4 -Compress))
"=== /v4/snapshot summary (readToken)"
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers @{Authorization="Bearer $($hj.readToken)"}
"keys=" + (($snap.PSObject.Properties.Name) -join ',')
"seq=$($snap.seq) providers count=$($snap.providers.Count)"
foreach($p in $snap.providers){"provider id=$($p.id) title=$($p.title) online=$($p.online) groups="+(($p.groups|ForEach-Object {"$($_.id)|$($_.title)|$($_.template)|items=$($_.items.Count)"}) -join '; ')} 
"=== provider state"
if(Test-Path 'C:\WCB\logs\v4-native-provider-state.json'){ $ps=Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw|ConvertFrom-Json; "eventsSeen=$($ps.eventsSeen) patches=$($ps.patches) lastEvent=$($ps.lastEvent|ConvertTo-Json -Compress) lastPatch=$($ps.lastPatch|ConvertTo-Json -Compress)" }
"=== hook log tail"
Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 10
