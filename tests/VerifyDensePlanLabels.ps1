$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$members=[Collections.Generic.List[Axisnetextr.RebarMember]]::new();$connections=[Collections.Generic.List[Axisnetextr.RebarConnection]]::new();$codes=[Collections.Generic.Dictionary[string,string]]::new();$plates=[Collections.Generic.Dictionary[string,string]]::new()
$m=[Axisnetextr.RebarMember]::new();$m.Uid='m';$m.Kind='wall';$m.Geometry=@(0,0,0,4000,0,0);$m.Width=4000;$m.Height=3000;$m.Thickness=200;$members.Add($m);$codes.Add('m','WQ-001')
for($i=0;$i -lt 620;$i++){$c=[Axisnetextr.RebarConnection]::new();$c.Uid='c'+$i;$c.Geometry=@(2000,0,1000);$connections.Add($c);$plates.Add($c.Uid,('GB-{0:D3}' -f $i))}
$s=[Axisnetextr.RebarNativeDrawings+Sheet]::new();$s.PlotScale=100;$s.AtModelCoordinates=$true
$watch=[Diagnostics.Stopwatch]::StartNew();[Axisnetextr.RebarNativeDrawings]::DrawPlanAnnotations($s,$members,$connections,$codes,$plates)
$labels=@($s.Items|Where-Object Role -eq '平面编号')
if($labels.Count -ne 621){throw 'Dense callouts lost'}
if(@($s.Items|Where-Object Role -eq '平面引线').Count -ne 1242){throw 'Dense callout anchors lost'}
for($i=0;$i -lt $labels.Count;$i++){
 $a=$labels[$i];$aw=$a.Text.Length*$a.Size*.65
 for($j=$i+1;$j -lt $labels.Count;$j++){$b=$labels[$j];$bw=$b.Text.Length*$b.Size*.65;if($a.X -lt $b.X+$bw -and $a.X+$aw -gt $b.X -and $a.Y -lt $b.Y+$b.Size -and $a.Y+$a.Size -gt $b.Y){throw "Overlapping labels $($a.Text) $($b.Text)"}}
}
if(-not($labels|Where-Object {$_.Y -lt -1000})){throw 'Overflow lane not exercised'}
"PASS 620 coincident distinct steel types retain 621 labels and anchors without overlapping text or abort; total test ms $($watch.ElapsedMilliseconds)"