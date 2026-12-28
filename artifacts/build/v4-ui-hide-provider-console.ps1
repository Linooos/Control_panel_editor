Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public class HideW { public delegate bool EnumProc(IntPtr h, IntPtr l); [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l); [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h,int n); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder b,int n); public static List<string> Hide(uint pid){var a=new List<string>(); EnumWindows((h,l)=>{uint p;GetWindowThreadProcessId(h,out p);if(p==pid && IsWindowVisible(h)){var t=new StringBuilder(512);var c=new StringBuilder(256);GetWindowText(h,t,512);GetClassName(h,c,256);a.Add(c+"|"+t);ShowWindowAsync(h,0);}return true;},IntPtr.Zero);return a;} }
"@
$p=Get-Process -Id 6932 -ErrorAction SilentlyContinue
if($p){"python pid=6932 mainHwnd=$($p.MainWindowHandle) title=$($p.MainWindowTitle)"; [HideW]::Hide([uint32]6932) | ForEach-Object {"hidden $_"}}
Start-Sleep -Milliseconds 700
"visible python mainHwnd=$((Get-Process -Id 6932).MainWindowHandle)"
