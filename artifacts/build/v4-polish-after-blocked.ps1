$ErrorActionPreference='Continue'
"=== after blocked retired re-approval $((Get-Date).ToString('o'))"
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm; "active=$($s.deployments.active) retired=$($s.deployments.retired) retained=$($s.deployments.revisionsRetained) providerOnline=$($s.providers[0].online)"
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment; "slot power_preview revision=$($d.revision) status=$($d.status) rollbackOf=$($d.rollbackOf)"
"state dir files:"; Get-ChildItem $sd -Force | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
