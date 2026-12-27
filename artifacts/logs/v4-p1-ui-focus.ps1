# Guest-side: print the UIA focused element (ASCII-escaped) for keyboard reachability evidence.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$f = [System.Windows.Automation.AutomationElement]::FocusedElement
if (-not $f) { 'FOCUSED=none'; exit 0 }
$c = $f.Current
$name = -join ($c.Name.ToCharArray() | ForEach-Object { if ([int]$_ -gt 126 -or [int]$_ -lt 32) { '\u{0:x4}' -f [int]$_ } else { $_ } })
$pats = @(); try { foreach ($sp in $f.GetSupportedPatterns()) { $pats += ($sp.ProgrammaticName -replace 'PatternIdentifiers\.', '') } } catch {}
$r = $c.BoundingRectangle
'FOCUSED type={0} name="{1}" aid="{2}" enabled={3} keyboardFocusable={4} rect={5},{6},{7}x{8} patterns={9}' -f ($c.ControlType.ProgrammaticName -replace '^ControlType\.', ''), $name, $c.AutomationId, $c.IsEnabled, $c.IsKeyboardFocusable, [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height, ($pats -join ',')
