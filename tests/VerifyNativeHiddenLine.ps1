$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$s.HiddenLine(0,0,100000,0)
if($s.Items.Count -ne 1 -or -not $s.Items[0].Hidden){throw 'Hidden edge expanded into short segments'}
# SDK native Line construction requires an active EasyBIM project; host conversion is not run here.

$mgr=[GuiDB.LineStyleMgr]::new();if($mgr.GetName(4) -ne 'HIDDEN'){throw 'SDK hidden style changed'}
$s.Line(0,0,100000,0);if($s.RemoveDuplicateLines() -ne 0){throw 'Solid and hidden semantics lost'}
'PASS 100m hidden edge uses one descriptor; SDK HIDDEN style exists; solid style kept distinct (native host conversion pending)'