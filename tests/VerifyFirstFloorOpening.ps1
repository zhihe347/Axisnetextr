$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText('F:\EasyBIM\Axisnetextr\tests\VerifyArrangementWorkbench.ps1')
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText('C:\Users\PC\Desktop\结构平面布置\金堂布置图\CAD\建筑与结构布置2.json'),[Axisnetextr.ArchitecturalProject])
$f=$p.Sources[0];$sheet=$p.Drawings[0]
$target=@($p.Items|Where-Object {$_.SourceId -eq $f.Id -and $_.Kind -eq '门窗洞口' -and $_.Coordinates.StartsWith('2950.')})
foreach($o in $target){'ORIGINAL '+$o.Label+' '+$o.Coordinates;$p.Items.Remove($o)|Out-Null}
'RECOVERED '+[Axisnetextr.ArchitecturalTopology]::RecoverOpenings($f,$p.Items,$sheet)
$p.Items|Where-Object {$_.SourceId -eq $f.Id -and $_.Kind -eq '门窗洞口'}|Select-Object Label,Coordinates,RecognitionIssue|Format-Table -AutoSize
$recovered=@($p.Items|Where-Object {$_.SourceId -eq $f.Id -and $_.Kind -eq '门窗洞口' -and $_.Coordinates.StartsWith('2950.') -and $_.Coordinates.Contains(',4300.')})
if($recovered.Count -ne 1 -or $recovered[0].Height -ne $null -or $recovered[0].Reviewed){throw 'Expected one unreviewed opening with unknown height'}
$g=[Axisnetextr.ArchitecturalWorkflow]::Points($recovered[0].Coordinates)
if([Math]::Abs($g[2]-$g[0]-2000) -gt 0.001){throw 'Measured opening width changed'}
if([Axisnetextr.ArchitecturalTopology]::RecoverOpenings($f,$p.Items,$sheet) -ne 0){throw 'Repeated recovery duplicated openings'}
$names=@($p.Items|Where-Object {$_.SourceId -eq $f.Id -and $_.Label -like '无编号门洞 *'}|Group-Object Label|Where-Object Count -gt 1)
if($names.Count){throw 'Duplicate unnumbered door names'}
'PASS first floor 2000 mm opening recovered, height unknown, repeat recovery unchanged, names unique'
