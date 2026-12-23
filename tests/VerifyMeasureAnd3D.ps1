$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll'
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
$type=[Axisnetextr.PlugIn_SlicingPanel]
function Static($name,[object[]]$values){$type.GetMethod($name,$static).Invoke($null,$values)}
$sheet=[Axisnetextr.DrawingSheet]::new()
$m=[Axisnetextr.DrawingMeasureWindow]::new($sheet,$null)
$m.GetType().GetField('a',$flags).SetValue($m,[Windows.Point]::new(0,0))
$m.GetType().GetField('b',$flags).SetValue($m,[Windows.Point]::new(3,4))
$direction=$m.GetType().GetField('direction',$flags).GetValue($m)
$factor=$m.GetType().GetField('factor',$flags).GetValue($m)
foreach($test in @(@(0,5),@(1,3),@(2,4))){$direction.SelectedIndex=$test[0];$v=$m.GetType().GetMethod('Value',$flags).Invoke($m,@());if($v -ne $test[1]){throw 'Measurement direction incorrect'}}
$factor.Text='1000.25'
if($m.GetType().GetMethod('Value',$flags).Invoke($m,@()) -ne 4001){throw 'Decimal scale incorrect'}
$factor.Text='0'
try{$m.GetType().GetMethod('Value',$flags).Invoke($m,@());throw 'Zero scale accepted'}catch{if($_.Exception.Message -eq 'Zero scale accepted'){throw}}
$m.Close()
$w=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
$json='{"schema":"easybim-economic-comparison-v1","candidates":[{"Name":"old","Walls":1,"Slabs":0,"Geometry":[{"Id":"a","Floor":"1","FloorName":"1F","Kind":"墙板","Points":[0,0,3000,0],"Bottom":[0,0],"Top":[3000,3000],"Thickness":200}]},{"Name":"old2","Walls":1,"Slabs":0,"Geometry":[{"Id":"b","Floor":"1","FloorName":"1F","Kind":"墙板","Points":[0,1000,3000,1000],"Bottom":[0,0],"Top":[3000,3000],"Thickness":200}]}]}'
$w.GetType().GetMethod('LoadComparisonRecord',$flags).Invoke($w,@($json))|Out-Null
$rows=$w.GetType().GetField('_pendingSchemes',$flags).GetValue($w)
if($rows[0].Name -ne '方案一' -or $rows[1].Name -ne '方案二'){throw 'Names not normalized'}
$g=$rows[0].Geometry[0]
$key=Static 'GeometryKey' @($g)
$mesh=Static 'VolumeMesh' @($g,[Windows.Media.Media3D.Point3D]::new(0,0,0))
if($mesh.Positions.Count -ne 8 -or $mesh.TriangleIndices.Count -ne 36){throw 'Invalid wall solid'}
$g.Points=[double[]]@(3000,0,0,0)
if((Static 'GeometryKey' @($g)) -ne $key){throw 'Reversed endpoints not deduplicated'}
$g.Thickness=201
if((Static 'GeometryKey' @($g)) -eq $key){throw 'Thickness difference lost'}
$compare=$w.GetType().GetMethod('BuildThreeDimensionalComparison',$flags).Invoke($w,@())
$root=$compare.Content;$root.Measure([Windows.Size]::new(1240,760));$root.Arrange([Windows.Rect]::new(0,0,1240,760));$root.UpdateLayout()
$grid=$root.Children[1]
foreach($border in $grid.Children){if($border.Child.Children.Count -eq 0){throw 'Empty 3D viewport'}}
$out=Join-Path $PSScriptRoot 'ui-artifacts/slicing-layout/comparison3d.png'
$bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1240,760,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create($out);try{$encoder.Save($stream)}finally{$stream.Dispose()}
$compare.Close();$w.Close()
'PASS measurement directions, decimal calibration, invalid scale, names, solid mesh, orientation deduplication, thickness differences and 3D rendering'
