$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient; Add-Type -AssemblyName UIAutomationTypes
$p=Get-Process WinControlBar | Select-Object -First 1
$win=[System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$cond=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'NavSliderArea')
$el=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond)
if($el){$el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); 'selected NavSliderArea'}else{'NavSliderArea not found'}
Start-Sleep -Seconds 3
