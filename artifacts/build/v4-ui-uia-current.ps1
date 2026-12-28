$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient; Add-Type -AssemblyName UIAutomationTypes
$p=Get-Process WinControlBar | Select-Object -First 1
$win=[System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
"window=$($win.Current.Name) rect=$($win.Current.BoundingRectangle)"
$all=$win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
"descendants=$($all.Count)"
foreach($a in $all){$c=$a.Current; $ct=$c.ControlType.ProgrammaticName -replace '^ControlType\.',''; $r=$c.BoundingRectangle; $n=($c.Name -replace "`r?`n",'\n'); if($n -or $ct -in @('Button','Edit','ComboBox','ListItem','Slider')){ $off=if($c.IsOffscreen){' OFF'}else{''}; $rect=if($r.IsEmpty){'empty'}else{'{0:0},{1:0},{2:0}x{3:0}' -f $r.X,$r.Y,$r.Width,$r.Height}; $extra=''; try{$vp=$a.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern);if($vp){$extra+=' value=['+($vp.Current.Value -replace "`r?`n",'\n')+']'}}catch{}; try{$tp=$a.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern);if($tp){$extra+=' toggle='+$tp.Current.ToggleState}}catch{}; try{$rp=$a.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern);if($rp){$extra+=' range='+$rp.Current.Value+' min='+$rp.Current.Minimum+' max='+$rp.Current.Maximum}}catch{}; try{$selp=$a.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern);if($selp){$extra+=' selected='+$selp.Current.IsSelected}}catch{}; "$ct | id=$($c.AutomationId) | $n | $rect$off$extra" }}
