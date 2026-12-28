$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$p=Get-Process WinControlBar -ErrorAction SilentlyContinue | Select-Object -First 1
if(-not $p){'WINDOW_NOT_FOUND';exit 1}
$win=[System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$lines=New-Object System.Collections.Generic.List[string]
$lines.Add("WINDOW pid=$($p.Id) hwnd=$($p.MainWindowHandle) rect=$($win.Current.BoundingRectangle)")
$script:n=0
function Walk($el,[int]$depth){
 if($null -eq $el -or $depth -gt 25 -or $script:n -ge 1200){return}
 $script:n++
 $c=$el.Current
 $ct=$c.ControlType.ProgrammaticName -replace '^ControlType\.',''
 $r=$c.BoundingRectangle
 $rect=if($r.IsEmpty){'empty'}else{'{0:0},{1:0},{2:0}x{3:0}' -f $r.X,$r.Y,$r.Width,$r.Height}
 $name=($c.Name -replace "`r?`n",'\n')
 $extra=''
 if($c.IsOffscreen){$extra+=' offscreen'}
 try{$vp=$el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern);if($vp){$extra+=' value=['+($vp.Current.Value -replace "`r?`n",'\n')+']'}}catch{}
 try{$tp=$el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern);if($tp){$extra+=' toggle='+$tp.Current.ToggleState}}catch{}
 try{$sel=$el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern);if($sel){$extra+=' selected='+$sel.Current.IsSelected}}catch{}
 try{$ep=$el.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern);if($ep){$extra+=' expand='+$ep.Current.ExpandCollapseState}}catch{}
 if($name -or $ct -in @('Button','Edit','ComboBox','ListItem','Window','ScrollBar')){ $lines.Add(('{0}{1} | id={2} | {3} | {4} | aid={5}{6}' -f ('  '*$depth),$ct,$c.AutomationId,$name,$rect,$c.AutomationId,$extra)) }
 $walker=[System.Windows.Automation.TreeWalker]::ControlViewWalker
 $child=$walker.GetFirstChild($el)
 while($null -ne $child){Walk $child ($depth+1);if($script:n -ge 1200){break};try{$child=$walker.GetNextSibling($child)}catch{break}}
}
Walk $win 0
$lines.Add("TOTAL_NODES=$script:n")
[IO.File]::WriteAllLines('C:\WCB\logs\v4ui-uia-current.txt',$lines,(New-Object Text.UTF8Encoding($false)))
$lines | Where-Object {$_ -notmatch 'ScrollBar|Thumb|TitleBar|Minimize|Maximize|Restore|Close$'}
