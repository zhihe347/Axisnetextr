$ErrorActionPreference='Stop'
$taskBoot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
$taskBoot=$taskBoot.Substring(0,$taskBoot.IndexOf('$taskProject=' )).Replace('结构布置闭环验证','建筑拓扑验证')
Invoke-Expression $taskBoot
$taskSourceFile='C:\Users\PC\Desktop\结构平面布置\金堂布置图\CAD\副本-建环学院-金堂示范项目-建筑-P_t3.dwg'
$taskMapping=Get-Content -LiteralPath 'F:\结构布置\02_建筑信息\01_图纸筛选与楼层对应\楼层与图纸区域对应_版本01.json' -Raw -Encoding UTF8 | ConvertFrom-Json
$taskHashStream=[IO.File]::Open($taskSourceFile,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
try{$taskSha=[Security.Cryptography.SHA256]::Create();$taskActualHash=[BitConverter]::ToString($taskSha.ComputeHash($taskHashStream)).Replace('-','')}finally{$taskHashStream.Dispose();if($taskSha){$taskSha.Dispose()}}
if($taskActualHash -ne $taskMapping.source_sha256){throw 'Cached evidence does not match the requested DWG'}
$taskOutput='F:\EasyBIM\Axisnetextr\tests\jintang-topology'
[IO.Directory]::CreateDirectory($taskOutput) | Out-Null
$taskRaw=Get-Content -LiteralPath 'F:\结构布置\02_建筑信息\01_图纸筛选与楼层对应\图元与来源索引_版本01.json' -Raw -Encoding UTF8 | ConvertFrom-Json
foreach($taskName in @('一层','二层')) {
 $taskInput=Get-Content -LiteralPath ('F:\结构布置\02_建筑信息\02_墙体洞口与楼板识别\'+$taskName+'_建筑墙线与门窗标记_版本01.json') -Raw -Encoding UTF8 | ConvertFrom-Json
 $taskLines=[System.Collections.Generic.List[Axisnetextr.DrawingStroke]]::new()
 foreach($edge in $taskInput.wall_edge_evidence){for($i=0;$i -lt $edge.points.Count-1;$i++){$l=[Axisnetextr.DrawingStroke]::new();$l.X1=$edge.points[$i][0];$l.Y1=$edge.points[$i][1];$l.X2=$edge.points[$i+1][0];$l.Y2=$edge.points[$i+1][1];$l.Layer=$edge.layer;$taskLines.Add($l)}}
 $taskLabels=[System.Collections.Generic.List[Axisnetextr.DrawingLabel]]::new()
 foreach($text in ($taskRaw | Where-Object { $_.text -and $_.bbox[0][0] -ge $taskInput.crop_bounds_drawing_units[0] -and $_.bbox[1][0] -le $taskInput.crop_bounds_drawing_units[2] -and $_.bbox[0][1] -ge $taskInput.crop_bounds_drawing_units[1] -and $_.bbox[1][1] -le $taskInput.crop_bounds_drawing_units[3] })){$l=[Axisnetextr.DrawingLabel]::new();$l.X=($text.bbox[0][0]+$text.bbox[1][0])/2;$l.Y=($text.bbox[0][1]+$text.bbox[1][1])/2;$l.Text=$text.text;$taskLabels.Add($l)}
 $taskFloor=[Axisnetextr.DrawingSource]::new();$taskFloor.Id=$taskName;$taskFloor.FloorName=$taskName;$taskFloor.Path=$taskSourceFile;$taskFloor.FileHash=$taskMapping.source_sha256;$taskFloor.BaseX=$taskInput.origin_at_axis_A1[0];$taskFloor.BaseY=$taskInput.origin_at_axis_A1[1];$taskFloor.Scope=[double[]]$taskInput.crop_bounds_drawing_units
 $taskTraces=[Axisnetextr.DrawingPrecision]::Walls($taskLines)
 $taskItems=[System.Collections.Generic.List[Axisnetextr.ArchitecturalItem]]::new()
 foreach($trace in $taskTraces){$w=[Axisnetextr.ArchitecturalItem]::new();$w.SourceId=$taskFloor.Id;$w.SourceRevision=[Axisnetextr.ArchitecturalWorkflow]::SourceRevision($taskFloor);$w.Kind=if($trace.NeedsReview){'待核墙线'}else{'墙体'};$w.Label='墙 '+($taskItems.Count+1);$w.Thickness=$trace.Thickness;$w.Coordinates=([double[]]@(($trace.Line.X1-$taskFloor.BaseX),($trace.Line.Y1-$taskFloor.BaseY),($trace.Line.X2-$taskFloor.BaseX),($trace.Line.Y2-$taskFloor.BaseY)) | ForEach-Object {$_.ToString('R',[Globalization.CultureInfo]::InvariantCulture)}) -join ',';$w.Evidence='实际 DWG 的同哈希图元缓存';$taskItems.Add($w)}
 $taskAfter=[Axisnetextr.ArchitecturalTopology]::Reconstruct($taskFloor,$taskItems,$taskLabels,$taskLines)
 $taskAutomatic=@($taskAfter|Where-Object {$_.Kind -eq '门窗洞口' -and -not $_.RecognitionIssue})
 $taskExpected=if($taskName -eq '一层'){10}else{8}
 if(@($taskAutomatic|Where-Object {$_.Label -notlike '无编号门洞*'}).Count -ne $taskExpected){throw ($taskName+' automatic opening regression')}
 $taskUnnumbered=@($taskAutomatic|Where-Object {$_.Label -like '无编号门洞*'})
 $taskExpectedUnnumbered=if($taskName -eq '一层'){4}else{2}
 if($taskUnnumbered.Count -ne $taskExpectedUnnumbered){throw ($taskName+' unnumbered opening regression')}
 if(@($taskUnnumbered|Where-Object {$_.OpeningType -ne 'Door' -or $_.Sill -ne 0 -or $null -ne $_.Height}).Count -ne 0){throw 'Unnumbered doors must retain measured width, zero sill and unknown height'}
 foreach($taskOpening in $taskAutomatic){$taskParent=$taskAfter|Where-Object Id -eq $taskOpening.ParentId;if(-not $taskParent -or $taskParent.Kind -ne '墙体'){throw 'Opening lost parent wall'}}
 if($taskName -eq '二层'){$taskSpecial=$taskAutomatic|Where-Object Label -eq "M10'21";$taskGeo=[Axisnetextr.ArchitecturalWorkflow]::Points($taskSpecial.Coordinates);if([Math]::Abs([Math]::Abs($taskGeo[2]-$taskGeo[0])-1050) -gt 1){throw 'Special door measured width was lost'}}
 $taskReport=[ordered]@{Floor=$taskName;SourceSha256=$taskMapping.source_sha256;WallTraces=$taskTraces.Count;LogicalWalls=@($taskAfter|Where-Object Kind -eq '墙体').Count;QuestionableTraces=@($taskAfter|Where-Object Kind -eq '待核墙线').Count;SourceTexts=$taskLabels.Count;Openings=@($taskAfter|Where-Object Kind -eq '门窗洞口').Count;AutomaticOpenings=@($taskAfter|Where-Object {$_.Kind -eq '门窗洞口' -and -not $_.RecognitionIssue}).Count;Unassigned=@($taskAfter|Where-Object {$_.Kind -eq '门窗洞口' -and -not $_.ParentId}).Count;Items=$taskAfter}
 [IO.File]::WriteAllText((Join-Path $taskOutput ($taskName+'.json')),([Newtonsoft.Json.JsonConvert]::SerializeObject($taskReport,[Newtonsoft.Json.Formatting]::Indented)),[Text.UTF8Encoding]::new($false))
 $taskReport.GetEnumerator() | Where-Object Key -ne 'Items' | Format-Table -AutoSize
 $taskAfter | Where-Object Kind -eq '门窗洞口' | Select-Object Label,Coordinates,ParentId,RecognitionIssue | Format-Table -AutoSize
 $taskProject=[Axisnetextr.ArchitecturalProject]::new();$taskProject.Sources.Add($taskFloor);$taskProject.Items.AddRange($taskAfter)
 $taskSheet=[Axisnetextr.DrawingSheet]::new();$taskSheet.Path=$taskSourceFile;$taskSheet.FileHash=$taskMapping.source_sha256;$taskSheet.Lines=$taskLines;$taskSheet.Labels=$taskLabels;$taskSheet.MillimetresConfirmed=$true;$taskProject.Drawings.Add($taskSheet)
 if($taskName -eq '一层') {
  $taskDoor=@($taskProject.Items|Where-Object {$_.Kind -eq '门窗洞口' -and [Math]::Abs(([Axisnetextr.ArchitecturalWorkflow]::Points($_.Coordinates))[0]-2950) -lt 1 -and [Math]::Abs(([Axisnetextr.ArchitecturalWorkflow]::Points($_.Coordinates))[1]-4300) -lt 1})
  if($taskDoor.Count -ne 1){throw 'B axis between 1 and 2 doorway not found'}
  $taskProject.Items.Remove($taskDoor[0])|Out-Null
  if([Axisnetextr.ArchitecturalTopology]::RecoverOpenings($taskFloor,$taskProject.Items,$taskSheet) -ne 1){throw 'Missing B-axis doorway not recovered'}
  $taskRecovered=$taskProject.Items[$taskProject.Items.Count-1];$taskRecovered.Height=2100;$taskRecovered.Excluded=$true
  if([Axisnetextr.ArchitecturalTopology]::RecoverOpenings($taskFloor,$taskProject.Items,$taskSheet) -ne 0 -or $taskRecovered.Height -ne 2100 -or -not $taskRecovered.Excluded){throw 'Recovery replaced user dimensions or exclusion'}
  $taskRecovered.Excluded=$false
  Write-Output 'PASS actual B/1-2 doorway recovered; repeat preserves dimensions and exclusion'
 }
 $taskWindow=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$taskProject,2)
 $taskRoot=$taskWindow.Content;$taskRoot.Measure([Windows.Size]::new(1390,840));$taskRoot.Arrange([Windows.Rect]::new(0,0,1390,840));$taskRoot.UpdateLayout()
 $taskWindow.GetType().GetMethod('SelectFloor',[Reflection.BindingFlags]'Instance,NonPublic').Invoke($taskWindow,@($taskFloor))|Out-Null
 $taskRoot.UpdateLayout();$taskBmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1390,840,96,96,[Windows.Media.PixelFormats]::Pbgra32);$taskBmp.Render($taskRoot)
 $taskEncoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBmp));$taskStream=[IO.File]::Create((Join-Path $taskOutput ($taskName+'-核对界面.png')))
 try{$taskEncoder.Save($taskStream)}finally{$taskStream.Dispose()};$taskWindow.Close()
}
