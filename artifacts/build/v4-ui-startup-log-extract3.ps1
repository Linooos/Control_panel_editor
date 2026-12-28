$p="$env:LOCALAPPDATA\WinControlBarDeck\v2\hub.log"
"len=$((Get-Item $p).Length)"
Get-Content $p -TotalCount 8
"--- non-http tail"
$m=Select-String -Path $p -Pattern '"event":"http"' -NotMatch | Select-Object -Last 20
$m | ForEach-Object {$_.Line}
