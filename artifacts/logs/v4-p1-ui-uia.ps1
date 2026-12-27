# Guest-side UIA dump for WinControlBar.exe (evidence helper; read-only).
param([string]$OutFile = 'C:\WCB\v4_uia_dump.txt', [int]$MaxDepth = 30, [int]$MaxNodes = 2500)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'WinControlBar')
$win = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $win) {
    $p = Get-Process WinControlBar -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($p) { $win = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle) }
}
if (-not $win) { 'WINDOW_NOT_FOUND'; exit 1 }
$lines = New-Object System.Collections.Generic.List[string]
$script:count = 0
function Walk($el, [int]$depth) {
    if ($null -eq $el -or $depth -gt $MaxDepth -or $script:count -ge $MaxNodes) { return }
    $script:count++
    $c = $el.Current
    $ct = $c.ControlType.ProgrammaticName -replace '^ControlType\.', ''
    $r = $c.BoundingRectangle
    $rect = if ($r.IsEmpty) { 'empty' } else { '{0:0},{1:0},{2:0}x{3:0}' -f $r.X, $r.Y, $r.Width, $r.Height }
    $pats = @()
    try {
        $supported = $el.GetSupportedPatterns()
        foreach ($sp in $supported) { $pats += ($sp.ProgrammaticName -replace '^PatternIdentifiers\.Pattern$', '' -replace 'PatternIdentifiers\.', '') }
    } catch {}
    $name = ($c.Name -replace "`r?`n", ' \n ')
    $aid = $c.AutomationId
    # ASCII-escape non-ASCII so the host console code page cannot corrupt evidence text.
    $name = -join ($name.ToCharArray() | ForEach-Object { if ([int]$_ -gt 126 -or [int]$_ -lt 32) { '\u{0:x4}' -f [int]$_ } else { $_ } })
    $aid = -join ($aid.ToCharArray() | ForEach-Object { if ([int]$_ -gt 126 -or [int]$_ -lt 32) { '\u{0:x4}' -f [int]$_ } else { $_ } })
    $line = ('{0}[{1}] name="{2}" aid="{3}" enabled={4} focusable={5} offscreen={6} rect={7} patterns={8}' -f ('  ' * $depth), $ct, $name, $aid, $c.IsEnabled, $c.IsKeyboardFocusable, $c.IsOffscreen, $rect, ($pats -join ','))
    $lines.Add($line)
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $child = $walker.GetFirstChild($el)
    while ($null -ne $child) {
        Walk $child ($depth + 1)
        if ($script:count -ge $MaxNodes) { break }
        try { $child = $walker.GetNextSibling($child) } catch { break }
    }
}
$hwnd = $win.Current.NativeWindowHandle
$lines.Add("WINDOW name=$($win.Current.Name) class=$($win.Current.ClassName) hwnd=$hwnd rect=$($win.Current.BoundingRectangle) pid=$($win.Current.ProcessId)")
Walk $win 0
$lines.Add("TOTAL_NODES=$script:count")
[System.IO.File]::WriteAllLines($OutFile, $lines, (New-Object System.Text.UTF8Encoding($false)))
"WROTE $OutFile nodes=$script:count"
