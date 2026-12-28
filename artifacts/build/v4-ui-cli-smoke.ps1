$ErrorActionPreference='Continue'
$exe='C:\Program Files\WinControlBar\WinControlBar.Hub.exe'
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public class WinListCli { public delegate bool EnumProc(IntPtr h, IntPtr l); [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid); public static List<string> All(){var a=new List<string>(); EnumWindows((h,l)=>{if(IsWindowVisible(h)){var t=new StringBuilder(512);var c=new StringBuilder(256);GetWindowText(h,t,512);GetClassName(h,c,256);uint p;GetWindowThreadProcessId(h,out p);if(t.Length>0)a.Add(p+"|"+c+"|"+t);}return true;},IntPtr.Zero);return a;} }
"@
function GetWinState { ($(Get-CimInstance Win32_Process -Filter "Name='WinControlBar.Hub.exe'" | ForEach-Object {"pid=$($_.ProcessId) parent=$($_.ParentProcessId) cmd=$($_.CommandLine)"}) -join ' ; ') + "`n  Run=" + ((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').'WinControlBar.Hub') + "`n  visible=" + (([WinListCli]::All() | Where-Object {$_ -match 'WinControlBar|Terminal|OpenConsole|WinUIDesktop|ConsoleWindow|python'}) -join ' ; ') }
"=== time $((Get-Date).ToString('o'))"
"=== exe"; Get-Item $exe | Select-Object Length,LastWriteTime | Format-List | Out-String
"=== BEFORE`n$(GetWinState)"
function Run-Cli([string]$label,[string[]]$cliArgs){
 "`n### $label"
 $sw=[Diagnostics.Stopwatch]::StartNew()
 $out=& $exe @cliArgs 2>&1 | Out-String
 $ec=$LASTEXITCODE; $sw.Stop()
 "exit=$ec elapsed_ms=$($sw.ElapsedMilliseconds) captured_chars=$($out.Length)"
 if($out.Length -gt 0){$out.TrimEnd()}
 Start-Sleep -Milliseconds 700
 "AFTER: $(GetWinState)"
}
$before=((Get-CimInstance Win32_Process -Filter "Name='WinControlBar.Hub.exe'" | ForEach-Object {$_.ProcessId}) -join ',')
Run-Cli '--version (direct PowerShell pipeline)' @('--version')
Run-Cli '--help (direct PowerShell pipeline)' @('--help')
Run-Cli 'autostart status (initial)' @('autostart','status')
Run-Cli 'autostart install (idempotent while installed)' @('autostart','install')
Run-Cli 'autostart remove' @('autostart','remove')
Run-Cli 'autostart status (after remove)' @('autostart','status')
Run-Cli 'autostart install (restore final)' @('autostart','install')
Run-Cli 'autostart status (final)' @('autostart','status')
"`n=== persistent Hub pid before=[$before] after=" + ((Get-CimInstance Win32_Process -Filter "Name='WinControlBar.Hub.exe'" | ForEach-Object {$_.ProcessId}) -join ',')
"=== FINAL`n$(GetWinState)"
