$ErrorActionPreference='Stop'
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers @{Authorization="Bearer $($hj.readToken)"}
"seq=$($snap.seq)"
foreach($p in $snap.providers){foreach($g in $p.groups){"GROUP $($g.id) title=$($g.title) template=$($g.template)"; foreach($i in $g.items){$json=$i|ConvertTo-Json -Depth 8 -Compress; if($json.Length -gt 800){$json=$json.Substring(0,800)}; "  $json"}}}
