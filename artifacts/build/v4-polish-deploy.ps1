$ErrorActionPreference='Continue'
"=== time $((Get-Date).ToString('o'))"
$app=Get-Process -Id 2924 -ErrorAction SilentlyContinue
if($app){"CloseMainWindow returned $($app.CloseMainWindow())"; if(-not $app.WaitForExit(4000)){"App did not exit gracefully; force stop"; Stop-Process -Id 2924 -Force -ErrorAction SilentlyContinue}else{"App exited gracefully"}}
Start-Sleep -Seconds 2
"App still running? " + [bool](Get-Process -Name WinControlBar -ErrorAction SilentlyContinue)
$b='C:\WCB\v4ui-backup'; New-Item -ItemType Directory -Force $b | Out-Null
Copy-Item 'C:\Program Files\WinControlBar\WinControlBar.dll' "$b\native2-WinControlBar.dll" -Force
Copy-Item 'C:\Program Files\WinControlBar\WinControlBar.pdb' "$b\native2-WinControlBar.pdb" -Force
"backup old native2 dll sha=$((Get-FileHash "$b\native2-WinControlBar.dll" -Algorithm SHA256).Hash)"
"staged native3 dll sha=$((Get-FileHash 'C:\WCB\app-native3\WinControlBar.dll' -Algorithm SHA256).Hash)"
Copy-Item 'C:\WCB\app-native3\WinControlBar.dll' 'C:\Program Files\WinControlBar\WinControlBar.dll' -Force
Copy-Item 'C:\WCB\app-native3\WinControlBar.pdb' 'C:\Program Files\WinControlBar\WinControlBar.pdb' -Force
"backup old sha=$((Get-FileHash "$b\native2-WinControlBar.dll" -Algorithm SHA256).Hash)"
"=== installed verification"
Get-FileHash 'C:\Program Files\WinControlBar\WinControlBar.dll','C:\Program Files\WinControlBar\WinControlBar.pdb','C:\Program Files\WinControlBar\WinControlBar.exe','C:\Program Files\WinControlBar\WinControlBar.Hub.exe','C:\Program Files\WinControlBar\WinControlBar.Hook.dll' -Algorithm SHA256 | ForEach-Object {"$($_.Hash)  $($_.Path)"}
(Get-Item 'C:\Program Files\WinControlBar\WinControlBar.dll').VersionInfo | Select-Object FileVersion,ProductVersion | Format-List | Out-String
"=== remaining processes relevant"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match '^WinControlBar|^python|^WindowsTerminal|^OpenConsole'} | Select-Object Name,ProcessId,ParentProcessId,ExecutablePath | Format-Table -AutoSize | Out-String
