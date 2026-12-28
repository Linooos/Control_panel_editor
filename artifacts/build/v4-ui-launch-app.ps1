$ErrorActionPreference='Continue'
$r=[wmiclass]::new('Win32_Process').Create('"C:\Program Files\WinControlBar\WinControlBar.exe"')
"WMI Create App ReturnValue=$($r.ReturnValue) pid=$($r.ProcessId)"
Start-Sleep -Seconds 7
Get-Process | Where-Object {$_.ProcessName -match '^WinControlBar'} | Select-Object Id,ProcessName,MainWindowTitle,MainWindowHandle,Responding,StartTime | Format-Table -AutoSize | Out-String
Get-CimInstance Win32_Process | Where-Object {$_.Name -match 'WinControlBar|WindowsTerminal|OpenConsole'} | Select-Object Name,ProcessId,ParentProcessId,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 240
