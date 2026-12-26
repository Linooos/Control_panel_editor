@echo off
set OUT=C:\Windows\Temp\wcb-info2.txt
(
  echo ----ProgramFiles----
  dir "C:\Program Files"
  echo ----ProgramFilesX86----
  dir "C:\Program Files (x86)"
  echo ----Users----
  dir C:\Users
  echo ----dotnet----
  if exist "C:\Program Files\dotnet\dotnet.exe" (dir "C:\Program Files\dotnet") else echo no-dotnet-dir
  echo ----VS----
  if exist "C:\Program Files\Microsoft Visual Studio" (dir "C:\Program Files\Microsoft Visual Studio") else echo no-vs
  if exist "C:\Program Files (x86)\Microsoft Visual Studio" (dir "C:\Program Files (x86)\Microsoft Visual Studio") else echo no-vs-x86
  echo ----WinKits----
  if exist "C:\Program Files (x86)\Windows Kits" (dir "C:\Program Files (x86)\Windows Kits") else echo no-kits
  echo ----net----
  echo.
  echo ----queryuser----
  query user
  echo ----netstat----
  netsh interface ipv4 show addresses "Ethernet0"
) > "%OUT%" 2>&1
exit /b 0
