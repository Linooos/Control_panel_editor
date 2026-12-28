$ErrorActionPreference='Continue'
$now=Get-Date
"=== time $($now.ToString('o'))"
"=== uptime/lastboot"
(Get-CimInstance Win32_OperatingSystem | Select-Object LastBootUpTime,Caption,Version | Format-List | Out-String).Trim()
"=== proc"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match 'WinControlBar|python|WindowsTerminal|OpenConsole|conhost|explorer|ShellHost'} | Sort-Object Name | Select-Object Name,ProcessId,ParentProcessId,CreationDate,ExecutablePath,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 300
"=== run"
Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue | Select-Object * -ExcludeProperty PS* | Format-List | Out-String
"=== installed files"
Get-ChildItem 'C:\Program Files\WinControlBar' -Filter 'WinControlBar*' | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
Get-FileHash 'C:\Program Files\WinControlBar\WinControlBar.exe','C:\Program Files\WinControlBar\WinControlBar.dll','C:\Program Files\WinControlBar\WinControlBar.Hub.exe','C:\Program Files\WinControlBar\WinControlBar.Hook.dll' -ErrorAction SilentlyContinue | Select-Object Hash,Path | Format-List | Out-String
"=== state dir files"
Get-ChildItem "$env:LOCALAPPDATA\WinControlBarDeck\v2" -Force -ErrorAction SilentlyContinue | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
"=== hook file"
$h="$env:LOCALAPPDATA\WinControlBarDeck\v2\hook.log"; if(Test-Path $h){"hook.log bytes=$((Get-Item $h).Length) mtime=$((Get-Item $h).LastWriteTime.ToString('o'))"; Get-Content $h -Tail 12}
"=== visible windows"
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public class WEnum { public delegate bool EnumProc(IntPtr h, IntPtr l); [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid); public static List<string> All(){var a=new List<string>(); EnumWindows((h,l)=>{if(IsWindowVisible(h)){var t=new StringBuilder(512);var c=new StringBuilder(256);GetWindowText(h,t,512);GetClassName(h,c,256);uint p;GetWindowThreadProcessId(h,out p);if(t.Length>0)a.Add(p+"|"+c+"|"+t);}return true;},IntPtr.Zero);return a;} }
"@
[WEnum]::All() | Where-Object {$_ -match 'WinControlBar|Terminal|OpenConsole|python|conhost|WinUI'} | ForEach-Object {$_}
