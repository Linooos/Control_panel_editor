$p='C:\WCB\logs\v4-native-provider.jsonl'
"=== provider jsonl current-run extract (>= 2026-12-28T18:52) ==="
Get-Content $p | Where-Object {$_ -match '2026-12-28T18:5[2-9]:'} | Select-Object -Last 20
