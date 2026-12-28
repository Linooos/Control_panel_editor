$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"
"=== hub.log startup lines since 18:49:55Z"
Get-Content "$sd\hub.log" | Where-Object {$_ -match '18:49:5[5-9]|18:50:0[0-5]'} | Select-Object -First 30
"=== hook log attachment lines"
Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" | Where-Object {$_ -match '^\[02:50:0'} | Select-Object -First 20
