$ErrorActionPreference='Continue'
"=== v4-polish final sample $((Get-Date).ToString('o'))"
Get-CimInstance Win32_OperatingSystem | ForEach-Object {"LastBootUpTime=$($_.LastBootUpTime.ToString('o')) Caption=$($_.Caption)"}
"=== processes"
Get-CimInstance Win32_Process | Where-Object {$_.Name -match '^WinControlBar|^python|^WindowsTerminal|^OpenConsole|^explorer|^ShellHost'} | Sort-Object Name | Select-Object Name,ProcessId,ParentProcessId,CreationDate,ExecutablePath,CommandLine | Format-Table -Wrap -AutoSize | Out-String -Width 300
$app=Get-Process WinControlBar -ErrorAction SilentlyContinue | Select-Object -First 1; if($app){"App pid=$($app.Id) responding=$($app.Responding) hwnd=$($app.MainWindowHandle) title=$($app.MainWindowTitle)"}
"=== HKCU Run"; "WinControlBar.Hub=" + (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').'WinControlBar.Hub'
"=== installed hashes"
Get-FileHash 'C:\Program Files\WinControlBar\WinControlBar.exe','C:\Program Files\WinControlBar\WinControlBar.dll','C:\Program Files\WinControlBar\WinControlBar.pdb','C:\Program Files\WinControlBar\WinControlBar.Hub.exe','C:\Program Files\WinControlBar\WinControlBar.Hub.dll','C:\Program Files\WinControlBar\WinControlBar.Hub.Core.dll','C:\Program Files\WinControlBar\WinControlBar.Hook.dll' -Algorithm SHA256 | ForEach-Object {"$($_.Hash)  $($_.Path)"}
"=== visible windows"
Add-Type @"
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public class WFinP { public delegate bool EnumProc(IntPtr h, IntPtr l); [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,StringBuilder b,int n); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid); public static List<string> All(){var a=new List<string>(); EnumWindows((h,l)=>{if(IsWindowVisible(h)){var t=new StringBuilder(512);var c=new StringBuilder(256);GetWindowText(h,t,512);GetClassName(h,c,256);uint p;GetWindowThreadProcessId(h,out p);if(t.Length>0)a.Add(p+"|"+c+"|"+t);}return true;},IntPtr.Zero);return a;} }
"@
[WFinP]::All() | Where-Object {$_ -match 'WinControlBar|Terminal|OpenConsole|ConsoleWindow|python'} | ForEach-Object {$_}
"=== hub"
$sd="$env:LOCALAPPDATA\WinControlBarDeck\v2"; $hj=Get-Content "$sd\hub.json" -Raw -Encoding UTF8|ConvertFrom-Json; $hm=@{Authorization="Bearer $($hj.manageToken)"}; $rm=@{Authorization="Bearer $($hj.readToken)"}
"hub.json pid=$($hj.pid) port=$($hj.port) runtime=$($hj.runtime) runtimeVersion=$($hj.runtimeVersion) hubInstanceId=$($hj.hubInstanceId)"
$s=Invoke-RestMethod "$($hj.url)/control/v1/status" -Headers $hm
$s | Select-Object ok,name,runtime,runtimeVersion,pid,legacyProviderPublish,@{n='bridge.hookConnected';e={$_.bridge.hookConnected}},@{n='hook.injected';e={$_.hook.injected}},@{n='hook.targetPid';e={$_.hook.targetPid}},@{n='hook.lastError';e={$_.hook.lastError}},deployments,providers | ConvertTo-Json -Depth 6
"active list count=" + ((Invoke-RestMethod "$($hj.url)/control/v1/deployments" -Headers $hm).deployments.Count)
$d=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview" -Headers $hm).deployment; "GET power_preview: id=$($d.deploymentId) rev=$($d.revision) status=$($d.status) rollbackOf=$($d.rollbackOf) groups=" + (($d.blueprint.groups|ForEach-Object {$_.id}) -join ',')
foreach($rev in 1,2,3){$x=(Invoke-RestMethod "$($hj.url)/control/v1/deployments/power_preview?revision=$rev" -Headers $hm).deployment; "history rev=$($x.revision) status=$($x.status) approvedAt=$($x.approvedAt) rollbackOf=$($x.rollbackOf) groups=" + (($x.blueprint.groups|ForEach-Object {$_.id}) -join ',')}
$snap=Invoke-RestMethod "$($hj.url)/v4/snapshot" -Headers $rm; "snapshot seq=$($snap.seq) providers.Count=$($snap.providers.Count) truncated=$($snap.truncated)"
"=== test provider state"
$ps=Get-Content 'C:\WCB\logs\v4-native-provider-state.json' -Raw|ConvertFrom-Json; "pid=$($ps.pid) registered=$($ps.registered) eventsSeen=$($ps.eventsSeen) patches=$($ps.patches) lastError=$($ps.lastError|ConvertTo-Json -Compress)"
"=== hook log tail"; Get-Content "$env:LOCALAPPDATA\WinControlBar\hook.log" -Tail 8
"=== disk deployments summary"
$disk=Get-Content "$sd\deployments.json" -Raw -Encoding UTF8|ConvertFrom-Json; foreach($slot in $disk.slots){$revtxt=@(); foreach($rv in $slot.revisions){$s2="rev$($rv.revision)"; if($null -ne $rv.rollbackOf){$s2+="(rollbackOf=$($rv.rollbackOf))"}; $revtxt+=$s2}; "slot=$($slot.deploymentId) status=$($slot.status) currentRevision=$($slot.currentRevision) revisions=$($revtxt -join ', ')"}
