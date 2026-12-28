$ErrorActionPreference='Continue'
"=== time $(Get-Date -Format o)"
"guest zip sha256=$((Get-FileHash 'C:\WCB\app-native2.zip' -Algorithm SHA256).Hash)"
$stage='C:\WCB\app-native2-stage'
if(Test-Path $stage){Remove-Item $stage -Recurse -Force}
New-Item -ItemType Directory -Path $stage -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::ExtractToDirectory('C:\WCB\app-native2.zip',$stage); "extract ok; staged files=$((Get-ChildItem $stage -Recurse -File | Measure-Object).Count)"
"staged Hub hash=$((Get-FileHash "$stage\WinControlBar.Hub.exe" -Algorithm SHA256).Hash)"
"staged App.dll hash=$((Get-FileHash "$stage\WinControlBar.dll" -Algorithm SHA256).Hash)"
"=== robocopy /MIR staging => Program Files"
$ro=Start-Process -FilePath "$env:SystemRoot\System32\robocopy.exe" -ArgumentList @($stage,'C:\Program Files\WinControlBar','/MIR','/NFL','/NDL','/NP','/R:2','/W:1') -Wait -PassThru -WindowStyle Hidden
"robocopy exit=$($ro.ExitCode) (0-7 success)"
"=== installed verification"
Get-ChildItem 'C:\Program Files\WinControlBar' -Filter 'WinControlBar*' | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
Get-FileHash 'C:\Program Files\WinControlBar\WinControlBar.exe','C:\Program Files\WinControlBar\WinControlBar.dll','C:\Program Files\WinControlBar\WinControlBar.Hub.exe','C:\Program Files\WinControlBar\WinControlBar.Hub.dll','C:\Program Files\WinControlBar\WinControlBar.Hub.Core.dll','C:\Program Files\WinControlBar\WinControlBar.Hook.dll' -Algorithm SHA256 | ForEach-Object {"$($_.Hash)  $($_.Path)"}
"=== run reg"
(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').'WinControlBar.Hub'

