@echo off
set OUT=C:\Windows\Temp\wcb-info.txt
(
  whoami /groups
  echo ----VmAgent----
  sc query VmAgent
  echo ----OS----
  ver
  reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v ProductName
  reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v DisplayVersion
  reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v CurrentBuildNumber
  echo ----Drives----
  wmic logicaldisk get caption,freespace,size
  echo ----Devs----
  dir C:\
  echo ----Toolchains----
  where dotnet
  where cl
  where powershell
  echo ----QuickSettings----
  tasklist /fi "imagename eq ShellHost.exe"
  echo ----VmwareTools----
  sc query VMTools
) > "%OUT%" 2>&1
exit /b 0
