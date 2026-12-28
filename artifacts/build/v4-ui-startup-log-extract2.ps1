$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"
Get-Content "$sd\hub.log" | Where-Object {$_ -match 'hub_start|hook_supervisor|hub_stopped|http_started'} | Select-Object -Last 20
