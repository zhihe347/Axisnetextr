$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyProjectionDrawings.ps1"
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new()
$s.Line(0,0,100,0);$s.Line(100,0,0,0);$s.LineRole='钢筋';$s.Line(0,0,100,0);$s.Line(110,0,120,0)
$s.Text(0,0,'a',10);$s.Text(0,0,'b',10)
if($s.RemoveDuplicateLines() -ne 1 -or $s.Items.Count -ne 5){throw 'Compaction lost role distinction, text or separate segment'}
# An occluding triangle behind a front face must not fragment its visible boundary.
$triangles=[Collections.Generic.List[double[]]]::new()
$triangles.Add([double[]]@(0,0,0,1000,0,0,1000,1000,0));$triangles.Add([double[]]@(0,0,0,1000,1000,0,0,1000,0))
for($i=1;$i -lt 50;$i++){$a=$i*20;$triangles.Add([double[]]@($a,-100,100,$a+10,1100,100,$a+15,-100,100))}
$q=[Axisnetextr.RebarNativeDrawings+Sheet]::new();[Axisnetextr.RebarNativeDrawings]::ProjectSurface($q,$triangles,0,0,0,$false)
$bottom=@($q.Items|Where-Object {$_.Y -eq 0 -and $_.Y2 -eq 0 -and [Math]::Abs($_.X2-$_.X) -gt 999})
if($bottom.Count -ne 1){throw 'Unchanged visible boundary still fragmented by background triangles'}
'PASS unchanged visible spans merged; reverse duplicates removed without deleting roles, separate lines or text'