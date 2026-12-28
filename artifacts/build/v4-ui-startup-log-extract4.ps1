$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"
Get-ChildItem $sd -Filter 'hub.log*' | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
"--- lifecycle entries in any log"
foreach($f in (Get-ChildItem $sd -Filter 'hub.log*')){ $hits=Select-String -Path $f.FullName -Pattern 'hub_start|hook_supervisor|hub_stopped|http_started' | Select-Object -Last 12; if($hits){"FILE $($f.Name)"; $hits | ForEach-Object {$_.Line}} }
