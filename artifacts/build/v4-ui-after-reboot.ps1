$ErrorActionPreference='Continue'
"=== sample time $((Get-Date).ToString('o'))"
"=== LastBootUpTime / uptime"
Get-CimInstance Win32_OperatingSystem | ForEach-Object {"LastBoot=$($_.LastBootUpTime.ToString('o')) Caption=$($_.Caption)"}
"=== session"
(Get-Process -Id $PID).SessionId
"=== processes"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match 'WinControlBar|python|WindowsTerminal|OpenConsole|conhost|explorer|ShellHost|WindowsAppRuntime'} | Sort-Object Name,ProcessId | Select-Object Name,ProcessId,ParentProcessId,CreationDate,ExecutablePath,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 320
"=== Run key"
(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').'WinControlBar.Hub'
"=== visible windows"
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public class WEnum2 { public delegate bool EnumProc(IntPtr h, IntPtr l); [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid); public static List<string> All(){var a=new List<string>(); EnumWindows((h,l)=>{if(IsWindowVisible(h)){var t=new StringBuilder(512);var c=new StringBuilder(256);GetWindowText(h,t,512);GetClassName(h,c,256);uint p;GetWindowThreadProcessId(h,out p);if(t.Length>0)a.Add(p+"|"+c+"|"+t);}return true;},IntPtr.Zero);return a;} }
"@
[WEnum2]::All() | ForEach-Object {$_}
"=== state dir"
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"
Get-ChildItem $sd -Force | Select-Object Name,Length,LastWriteTime | Format-Table -AutoSize | Out-String
$hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8 | ConvertFrom-Json
"hub.json keys=" + (($hj.PSObject.Properties.Name) -join ',')
$hj | Select-Object * -ExcludeProperty '*token*','*Token*' | ConvertTo-Json -Depth 4
"token fields: " + (($hj.PSObject.Properties | Where-Object {$_.Name -match 'token'} | ForEach-Object {"$($_.Name)(len=$($_.Value.Length))"}) -join ', ')
$bj=Get-Content "$sd\bridge.json" -Raw -Encoding UTF8 | ConvertFrom-Json
"bridge.json nonsecret: " + (($bj | Select-Object * -ExcludeProperty '*token*','*Token*' | ConvertTo-Json -Depth 3 -Compress))
"=== deployments.json (non-secret)"
Get-Content "$sd\deployments.json" -Raw -Encoding UTF8
"=== hook log"
$h="$env:LOCALAPPDATA\WinControlBar\hook.log"; if(Test-Path $h){"hook.log bytes=$((Get-Item $h).Length) mtime=$((Get-Item $h).LastWriteTime.ToString('o'))"; Get-Content $h -Tail 20}
