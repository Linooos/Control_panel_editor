$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"
$hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$h=@{Authorization="Bearer $($hj.manageToken)"}
"=== sample $((Get-Date).ToString('o'))"
"=== GET /control/v1/status (manageToken)"
$s=Invoke-RestMethod -Uri "$($hj.url)/control/v1/status" -Headers $h -Method Get
$s | ConvertTo-Json -Depth 12
"=== deployments (manageToken)"
$d=Invoke-RestMethod -Uri "$($hj.url)/control/v1/deployments" -Headers $h -Method Get
"count=$($d.deployments.Count)"
$d.deployments | ForEach-Object { "id=$($_.deploymentId) rev=$($_.revision) status=$($_.status) groups=$(($_.blueprint.groups|ForEach-Object {$_.id}) -join ',') provider=$($_.blueprint.provider.id)" }
"=== hub.log tail"
Get-Content "$sd\hub.log" -Tail 18
"=== listening"
Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object {$_.OwningProcess -eq $hj.pid} | Select-Object LocalAddress,LocalPort,OwningProcess | Format-Table -AutoSize | Out-String
"=== provider process before manual launch"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match '^python|^WindowsTerminal|^OpenConsole'} | Select-Object Name,ProcessId,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 240
