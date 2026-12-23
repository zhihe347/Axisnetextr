$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$members=[Collections.Generic.List[Axisnetextr.RebarMember]]::new();$connections=[Collections.Generic.List[Axisnetextr.RebarConnection]]::new();$codes=[Collections.Generic.Dictionary[string,string]]::new();$plates=[Collections.Generic.Dictionary[string,string]]::new()
foreach($spec in @(@('a',0,2000),@('b',5020,2020))){$m=[Axisnetextr.RebarMember]::new();$m.Uid=$spec[0];$m.Kind='wall';$m.Thickness=200;$m.Width=[Math]::Abs($spec[2]-$spec[1]);$m.Height=3000;$m.Geometry=@($spec[1],0,0,$spec[2],0,0);$members.Add($m);$codes.Add($m.Uid,'WQ-'+$m.Uid)}
foreach($id in @('p1','p2')){$c=[Axisnetextr.RebarConnection]::new();$c.Uid=$id;$c.Geometry=@(1000,100,100);if($id -eq 'p2'){$c.Geometry[2]=2000};$connections.Add($c);$plates.Add($id,'GB-001')}
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$s.PlotScale=100;$s.AtModelCoordinates=$true
[Axisnetextr.RebarNativeDrawings]::DrawPlanAnnotations($s,$members,$connections,$codes,$plates)
foreach($label in @('2000','20','3000','5020')){if(-not($s.Items|Where-Object {$_.Role -eq '尺寸' -and $_.Text -eq $label})){throw "Missing numeric chain $label"}}
if(@($s.Items|Where-Object {$_.Text -eq 'GB-001 ×2'}).Count -ne 1){throw 'Stacked plate types not aggregated'}
if(@($s.Items|Where-Object {$_.Kind -eq 'text' -and $_.Role -eq '平面编号'}).Count -ne 3){throw 'Member callouts omitted'}
if(@($s.Items|Where-Object Role -eq '平面引线').Count -ne 6){throw 'Callout leaders missing'}
# Oblique walls retain true length instead of X/Y projection length.
$m=$members[0];$m.Geometry=@(0,0,0,1200,1600,0);$members.RemoveAt(1)
$q=[Axisnetextr.RebarNativeDrawings+Sheet]::new();[Axisnetextr.RebarNativeDrawings]::DrawPlanAnnotations($q,$members,[Collections.Generic.List[Axisnetextr.RebarConnection]]::new(),$codes,$plates)
if(-not($q.Items|Where-Object {$_.Role -eq '尺寸' -and $_.Text -eq '2000'})){throw 'Oblique wall measured in projected length'}
'PASS continuous panel/seam/overall chain, reversed wall axis, stacked plate count, leader callouts and oblique true length'