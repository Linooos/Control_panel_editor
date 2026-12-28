$ErrorActionPreference='Continue'
$r=[wmiclass]::new('Win32_Process').Create('"C:\Program Files\WinControlBar\WinControlBar.exe"')
"WMI Create App ReturnValue=$($r.ReturnValue) pid=$($r.ProcessId)"
Start-Sleep -Seconds 7
Get-Process WinControlBar -ErrorAction SilentlyContinue | Select-Object Id,MainWindowTitle,MainWindowHandle,Responding,StartTime | Format-Table -AutoSize | Out-String
