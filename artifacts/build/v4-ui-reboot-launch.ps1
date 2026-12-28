$ErrorActionPreference='Continue'
"guest_time=$((Get-Date).ToString('o'))"
"uptime_before=$((Get-Date)-(Get-CimInstance Win32_OperatingSystem).LastBootUpTime)"
"procs_before=" + ((Get-CimInstance Win32_Process | Where-Object {$_.Name -match 'WinControlBar|python|WindowsTerminal|OpenConsole'} | ForEach-Object {$_.Name+':'+$_.ProcessId}) -join ',')
& "$env:SystemRoot\System32\shutdown.exe" /r /t 0 /f
"shutdown_exit=$LASTEXITCODE"
