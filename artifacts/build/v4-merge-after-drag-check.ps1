$ErrorActionPreference='Continue'
"=== time $((Get-Date).ToString('o'))"
"=== provider state"
Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw
"=== provider jsonl tail"
Get-Content 'C:\WCB\logs\v4-native-provider.jsonl' -Tail 12
"=== snapshot seq/duty"
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers @{Authorization="Bearer $($hj.readToken)"}
"seq=$($snap.seq)"
foreach($p in $snap.providers){foreach($g in $p.groups){foreach($i in $g.items){if($i.id -in @('duty','value')){"group=$($g.id) item=$($i.id) kind=$($i.kind) stateRev=$($i.stateRev) props=$($i.props|ConvertTo-Json -Compress)"}}}}
"=== hook.log tail"
Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 12
