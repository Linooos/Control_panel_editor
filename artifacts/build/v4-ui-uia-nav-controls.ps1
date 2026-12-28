$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient; Add-Type -AssemblyName UIAutomationTypes
$p=Get-Process WinControlBar | Select-Object -First 1
$win=[System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$cond=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'NavSliderArea')
$el=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond)
if(-not $el){'NavSliderArea not found';exit 1}
$sp=$el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern); $sp.Select(); 'selected NavSliderArea'
Start-Sleep -Seconds 3
$all=$win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
"descendants=$($all.Count)"
foreach($a in $all){$c=$a.Current; $ct=$c.ControlType.ProgrammaticName -replace '^ControlType\.',''; if($c.Name -or $ct -in @('Button','Edit','ComboBox','ListItem')){ $r=$c.BoundingRectangle; "{0} | id={1} | {2} | {3:0},{4:0},{5:0}x{6:0}" -f $ct,$c.AutomationId,($c.Name -replace "`r?`n",'\n'),$r.X,$r.Y,$r.Width,$r.Height }}
