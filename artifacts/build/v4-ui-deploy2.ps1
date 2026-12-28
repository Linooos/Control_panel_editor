$ErrorActionPreference='Continue'
"time $(Get-Date -Format o)"
"who=$env:USERDOMAIN\$env:USERNAME admin=$(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
try { Expand-Archive -Path 'C:\WCB\app-native2.zip' -DestinationPath 'C:\Program Files\WinControlBar' -Force -ErrorAction Stop; "Expand-Archive OK" } catch { "Expand-Archive ERROR: $($_.Exception.Message)" }
"=== installed verification after Expand"
Get-FileHash 'C:\Program Files\WinControlBar\WinControlBar.exe','C:\Program Files\WinControlBar\WinControlBar.dll','C:\Program Files\WinControlBar\WinControlBar.Hub.exe','C:\Program Files\WinControlBar\WinControlBar.Hub.dll','C:\Program Files\WinControlBar\WinControlBar.Hub.Core.dll','C:\Program Files\WinControlBar\WinControlBar.Hook.dll' -Algorithm SHA256 | ForEach-Object {"$($_.Hash)  $($_.Path)"}
(Get-Item 'C:\Program Files\WinControlBar\WinControlBar.exe').VersionInfo | Select-Object FileVersion,ProductVersion | Format-List | Out-String
(Get-Item 'C:\Program Files\WinControlBar\WinControlBar.Hub.dll').VersionInfo | Select-Object FileVersion,ProductVersion | Format-List | Out-String
