param([string]$PluginDll='F:\EasyBIM\Axisnetextr\bin\WorkflowReview\Axisnetextr.dll',[string]$Artifacts)
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$boot=[IO.File]::ReadAllText("$PSScriptRoot\VerifyArrangementWorkbench.ps1")
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskProject='))
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Field($o,$n){return ,($o.GetType().GetField($n,$flags).GetValue($o))}
function Call($o,$n,[object[]]$v){return $o.GetType().GetMethod($n,$flags).Invoke($o,$v)}
function SetField($o,$n,$v){$o.GetType().GetField($n,$flags).SetValue($o,$v)}
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText("$PSScriptRoot\workflow-20261017\fixture.json"),[Axisnetextr.ArchitecturalProject])
$outDir=if($Artifacts){$Artifacts}else{Join-Path $PSScriptRoot 'engineering-20261019'}
[IO.Directory]::CreateDirectory($outDir)|Out-Null
$env:TEMP=$env:TMP=[IO.Directory]::CreateDirectory((Join-Path $outDir 'scratch')).FullName
[Axisnetextr.WorkflowProjectFiles]::Remember($p,(Join-Path $outDir 'test-project.json'))
$f=$p.Sources[0];$sheet=[Axisnetextr.DrawingSheet]::new();$sheet.Path=$f.Path;$sheet.FileHash=$f.FileHash;$sheet.MillimetresConfirmed=$true
$p.Drawings.Clear();$p.Drawings.Add($sheet)
foreach($item in $p.Items|Where-Object { $_.SourceId -eq $f.Id -and $_.Kind -eq '墙体'}){$g=[Axisnetextr.ArchitecturalWorkflow]::Points($item.Coordinates);$l=[Axisnetextr.DrawingStroke]::new();$l.Layer='A-WALL';$l.X1=$g[0];$l.Y1=$g[1];$l.X2=$g[2];$l.Y2=$g[3];$sheet.Lines.Add($l)}
$w=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$p,2)
Call $w 'SelectItem' @($p.Items[0])|Out-Null
Call $w 'TrackArchitecture' @([Action]{(Field $w 'label').Text='edited';Call $w 'StoreEditor' @()|Out-Null})|Out-Null
if($p.Items[0].Label -ne 'edited'){throw 'Edit not applied'}
Call $w 'UndoArchitecture' @($false)|Out-Null
if($p.Items[0].Label -eq 'edited'){throw 'Undo failed'}
Call $w 'UndoArchitecture' @($true)|Out-Null
if($p.Items[0].Label -ne 'edited'){throw 'Redo failed'}
'PASS architecture edit undo and redo preserve project identity'
Call $w 'SelectItem' @($p.Items[0])|Out-Null
SetField $w 'mode' 'editline';SetField $w 'drawKind' '墙体';(Field $w 'polygon').Add([Windows.Point]::new(13,27))
$state=Call $w 'InteractionState' @();Call $w 'RestoreInteraction' @($state)|Out-Null
if((Field $w 'mode') -ne 'editline' -or (Field $w 'polygon').Count -ne 1 -or (Field $w 'selected').Id -ne $p.Items[0].Id){throw 'Selected-item draft was cleared on restore'}
'PASS selected object and unfinished geometry restore together'
$old=$p.Items.Count
try{Call $w 'TrackArchitecture' @([Action]{$p.Items.RemoveAt(0);throw 'test rejection'})|Out-Null;throw 'Expected rejection missing'}catch{if($_.Exception.Message -eq 'Expected rejection missing'){throw}}
if($p.Items.Count -ne $old){throw 'Rejected action partially mutated project'}
'PASS rejected operation rolls back architecture'
$path=[Axisnetextr.WorkflowProjectFiles]::PathFor($p);Call $w 'ScheduleRecovery' @()|Out-Null;Call $w 'FlushRecovery' @()|Out-Null
$backup=[Axisnetextr.WorkflowProjectFiles]::RecoveryPath($p)
if(-not [IO.File]::Exists($backup) -or [Axisnetextr.WorkflowProjectFiles]::PathFor($p) -ne $path){throw 'Recovery changed primary save target'}
$q=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($backup),[Axisnetextr.ArchitecturalProject])
if($q.WizardSession.Points.Count -ne 2 -or $q.WizardSession.Mode -ne 'editline'){throw 'Recovery omitted in-progress geometry'}
'PASS recovery file preserves draft without redirecting primary save'
Call $w 'BeginRegion' @()|Out-Null;Call $w 'PickRegion' @([Windows.Point]::new(1500,1500))|Out-Null
if((Field $w 'mode') -ne 'regionPreview' -or (Field $w 'polygon').Count -ne 4){throw 'Region preview failed'}
$finish=Field $w 'primary'
if((Field $w 'reviewScroll').Content -ne (Field $w 'drawingGuide') -or -not $finish.IsEnabled -or $finish.Visibility -ne 'Visible' -or $finish.Content -ne '完成当前绘制'){throw 'Single region completion action missing'}
$before=$p.Items.Count;$finish.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($p.Items.Count -ne $before+1 -or $p.Items[$p.Items.Count-1].Reviewed){throw 'Region did not create unreviewed geometry'}
'PASS region preview commits an unreviewed slab only on explicit finish'
if($w.Title.Contains('工作版')){throw 'Build label leaked into workflow'}
$opening=[Axisnetextr.ArchitecturalItem]::new();$opening.SourceId=(Field $w 'active').Id;$opening.Kind='门窗洞口';$opening.OpeningType='Door';$opening.Label='M-test';$opening.Coordinates='0,100;0,1000';$opening.ParentId=@($p.Items|Where-Object {$_.Kind -eq '墙体' -and $_.SourceId -eq $opening.SourceId})[0].Id;$p.Items.Add($opening)
$table=Call $w 'BuildOpeningDimensionsWindow' @();$panel=$table.Content.Content
$save=@($panel.Children|Where-Object {$_ -is [Windows.Controls.Button] -and $_.Content -eq '应用本层同编号门窗'})[0]
if($save.Style -ne $table.FindResource('EconomicsPrimary')){throw 'Opening apply action is not primary blue'}
$script:tableClosed=$false;$table.Add_Closed({$script:tableClosed=$true})
$row=@($panel.Children|Where-Object {$_ -is [Windows.Controls.StackPanel]})[0];$row.Children[1].Text='2150'
$save.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($script:tableClosed -or -not @($p.Items|Where-Object {$_.Kind -eq '门窗洞口' -and $_.Height -eq 2150}).Count){throw 'Apply closed dimension table or did not save'}
$row.Children[1].Text='2200';$save.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($script:tableClosed -or -not @($p.Items|Where-Object {$_.Kind -eq '门窗洞口' -and $_.Height -eq 2200}).Count){throw 'Repeated dimension edit failed'}
$table.Close()
'PASS opening dimensions stay open for repeated edits and use the primary style'
$w.Close()
# Use an unchanged reviewed fixture for the structural UI checks.
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText("$PSScriptRoot\workflow-20261017\fixture.json"),[Axisnetextr.ArchitecturalProject])
$work=[Axisnetextr.ArrangementWorkbench]::new($null,$p);$s=$p.Structure.Schemes[0];$slab=@($s.Members|Where-Object Kind -eq 'slab')[0]
(Field $work 'members').SelectedItem=$slab
$manual=@((Field $work 'editor').Children|Where-Object {$_ -is [Windows.Controls.Expander] -and $_.Header -eq '手动调整跨向（按需）'})[0]
if($manual.IsExpanded -or (Field $work 'direction').IsEnabled -or -not $slab.Direction){throw 'Default slab workflow still requires manual direction'}
$root=$work.Content;$root.Measure([Windows.Size]::new(1380,880));$root.Arrange([Windows.Rect]::new(0,0,1380,880));$root.UpdateLayout()
$bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(1380,880,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create((Join-Path $outDir 'automatic-span-editor.png'));try{$encoder.Save($stream)}finally{$stream.Dispose()}
'PASS automatic span is shown by default and manual controls stay collapsed'
$window=Call $work 'BuildBearingWindow' @($slab.PSObject.BaseObject)
$root=$window.Content;$root.Measure([Windows.Size]::new(960,700));$root.Arrange([Windows.Rect]::new(0,0,960,700));$root.UpdateLayout()
$body=$root.Children[1].Content;$table=@($body.Children|Where-Object {$_ -is [Windows.Controls.DataGrid]})[0]
if($table.Items.Count -ne 4){throw 'Bearing UI lacks edge results'}
$combo=@($body.Children|Where-Object {$_ -is [Windows.Controls.ComboBox]})
if($combo[0].SelectedItem -ne '待核定'){throw 'Connection default incorrectly assumed'}
$bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new(960,700,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bmp.Render($root)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp));$stream=[IO.File]::Create((Join-Path $outDir 'bearing-review.png'));try{$encoder.Save($stream)}finally{$stream.Dispose()}
if(@($table.Columns|Where-Object {$_.ActualWidth -lt 100}).Count -gt 0){throw 'Bearing columns collapse below readable width'}
$window.Close()
$window=Call $work 'BuildSlabConditionsWindow' @($slab.PSObject.BaseObject)
$body=$window.Content.Children[1].Content;$fields=@($body.Children|Where-Object {$_ -is [Windows.Controls.TextBox]});$role=@($body.Children|Where-Object {$_ -is [Windows.Controls.ComboBox]})[0]
$role.SelectedIndex=1;$fields[0].Text='-100';$fields[1].Text='Test occupancy';$fields[2].Text='1';$fields[3].Text='2';$fields[4].Text='Test load basis'
(@($body.Children|Where-Object {$_ -is [Windows.Controls.CheckBox]})[0]).IsChecked=$true
$save=$window.Content.Children[0].Children[1].Children[0];$save.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($slab.LevelOffset -ne -100 -or $slab.BoundaryRole -ne 'PhysicalComponent' -or $slab.LiveLoad -ne 2 -or -not $slab.LoadsReviewed){throw 'Slab condition UI did not commit validated input'}
Call $work 'UndoScheme' @()|Out-Null
$restored=@($p.Structure.Schemes[0].Members|Where-Object Id -eq $slab.Id)[0]
if($restored.LevelOffset -ne 0 -or $restored.LoadsReviewed){throw 'Slab conditions undo failed'}
Call $work 'RedoScheme' @()|Out-Null
$slab=@($p.Structure.Schemes[0].Members|Where-Object Id -eq $slab.Id)[0]
if($slab.LevelOffset -ne -100 -or $slab.LiveLoad -ne 2){throw 'Slab conditions redo failed'}
'PASS slab boundary, level and load inputs commit together and support undo/redo'
$window=Call $work 'BuildSlabConditionsWindow' @($slab.PSObject.BaseObject)
$body=$window.Content.Children[1].Content;(@($body.Children|Where-Object {$_ -is [Windows.Controls.TextBox]})[0]).Text='-10000'
$window.Content.Children[0].Children[1].Children[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($slab.LevelOffset -ne -100 -or -not $window.Content.Children[0].Children[0].Text){throw 'Invalid slab level partially committed'}
$window.Close()
$before=[Axisnetextr.ArrangementEngine]::Stamp($p.Structure.Schemes[0]);$preview=Call $work 'BuildRepairWindow' @();$preview.Close()
if([Axisnetextr.ArrangementEngine]::Stamp($p.Structure.Schemes[0]) -ne $before){throw 'Repair preview mutated scheme before acceptance'}
'PASS invalid slab values and cancelled repair preview preserve the prior scheme'
$pathWindow=Call $work 'BuildVerticalPathWindow' @()
if($pathWindow.Content.Children[1].Items.Count -lt 5){throw 'Vertical path UI omitted objects'}
$pathWindow.Close()
$targetFloor=$p.Structure.Schemes[0].Floors[1];(Field $work 'floors').SelectedItem=$targetFloor
$targetMember=@($p.Structure.Schemes[0].Members|Where-Object FloorId -eq $targetFloor.SourceId)[0];(Field $work 'members').SelectedItem=$targetMember
SetField $work 'scale' ([double]0.08);SetField $work 'ox' ([double]123);SetField $work 'oy' ([double]456);Call $work 'CaptureWorkspaceView' @()|Out-Null
(Field $work 'floors').SelectedItem=$p.Structure.Schemes[0].Floors[0];SetField $work 'scale' ([double]2);Call $work 'RestoreWorkspaceView' @()|Out-Null
if((Field $work 'floors').SelectedItem.SourceId -ne $targetFloor.SourceId -or (Field $work 'selected').Id -ne $targetMember.Id -or (Field $work 'scale') -ne 0.08){throw ("Structural session restoration lost floor/member/view: expected={0}/{1}/.08 actual={2}/{3}/{4} session={5}" -f $targetFloor.SourceId,$targetMember.Id,(Field $work 'floors').SelectedItem.SourceId,(Field $work 'selected').Id,(Field $work 'scale'),[Newtonsoft.Json.JsonConvert]::SerializeObject($p.Structure.Session))}
$primary=Join-Path $outDir 'structural-session.json';[Axisnetextr.WorkflowProjectFiles]::Save($p,$primary);$s=$p.Structure.Schemes[0];$s.EngineeringNote='recovery-only edit';Call $work 'ScheduleSchemeRecovery' @()|Out-Null;Call $work 'FlushSchemeRecovery' @()|Out-Null
$recovered=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText($primary+'.autosave.json'),[Axisnetextr.ArchitecturalProject])
if($recovered.Structure.Session.FloorId -ne $targetFloor.SourceId -or $recovered.Structure.Schemes[0].EngineeringNote -ne 'recovery-only edit' -or [IO.File]::ReadAllText($primary).Contains('recovery-only edit')){throw 'Structural recovery lost state or overwrote primary project'}
$work.Close()
'PASS structural view recovery restores floor/member/zoom and writes a separate backup'


'PASS bearing window renders edge results and leaves connection undetermined'
$method=[Axisnetextr.ArchitecturalDrawingWizard].Assembly.GetType('Axisnetextr.DrawingSession').GetMethod('ReferenceMatches',[Reflection.BindingFlags]'Static,NonPublic')
if(-not $method.Invoke($null,@('F:\plans\a.dwg','F:\plans','a.dwg')) -or $method.Invoke($null,@('F:\plans\a.dwg','F:\other\a.dwg','a.dwg'))){throw 'DWG reference path isolation failed'}
'PASS DWG selector distinguishes identical filenames in different directories'

$calProject=[Axisnetextr.ArchitecturalProject]::new();$calSheet=[Axisnetextr.DrawingSheet]::new();$calSheet.Path='calibration.dwg';$calSheet.FileHash='fixture';$line=[Axisnetextr.DrawingStroke]::new();$line.X2=3;$line.Layer='A-GRID';$calSheet.Lines.Add($line);$calProject.Drawings.Add($calSheet)
$wizard=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$calProject,0);$box=Call $wizard 'BuildCalibrationWindow' @();$body=$box.Content.Children[1].Content
$fields=@($body.Children|Where-Object {$_ -is [Windows.Controls.TextBox]});$fields[0].Text='1000';$fields[1].Text='90'
(@($body.Children|Where-Object {$_ -is [Windows.Controls.CheckBox]})[0]).IsChecked=$true
$box.Content.Children[0].Children[1].Children[0].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if([Math]::Abs($calSheet.Lines[0].Y2-3000) -gt .001 -or -not $calSheet.MillimetresConfirmed -or $calSheet.OriginalLines[0].X2 -ne 3){throw 'Calibration dialog did not preserve original and apply confirmed transformation'}
$wizard.Close()
'PASS calibration dialog commits verified unit/rotation with original cache retained'
$p=[Newtonsoft.Json.JsonConvert]::DeserializeObject([IO.File]::ReadAllText("$PSScriptRoot\workflow-20261017\fixture.json"),[Axisnetextr.ArchitecturalProject])
$work=[Axisnetextr.ArrangementWorkbench]::new($null,$p);$scheme=$p.Structure.Schemes[0]
foreach($m in $scheme.Members){$m.Reviewed=$true;$m.BearingReviewed=$true;$m.LoadsReviewed=$true}
$box=Call $work 'BuildConditionsWindow' @();$body=$box.Content.Children[1].Content
$sync=@($box.Content.Children[0].Children|Where-Object {$_.Content -eq '保存并同步建模楼层'})[0]
if($sync.Style -ne $box.FindResource('EconomicsPrimary')){throw 'Floor synchronization action is not primary blue'}
$levels=@($body.Children|Where-Object {$_ -is [Windows.Controls.Primitives.UniformGrid]})[0]
$top=@($levels.Children[1].Children|Where-Object {$_ -is [Windows.Controls.TextBox]})[0];$originalTop=$scheme.Floors[0].Top;$top.Text=([double]$originalTop-50).ToString()
(@($box.Content.Children[0].Children|Where-Object {$_.Content -eq '仅保存条件，暂不同步'})[0]).RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
if($scheme.Floors[0].Top -ne ($originalTop-50) -or @($scheme.Members|Where-Object {$_.FloorId -eq $scheme.Floors[0].SourceId -and ($_.Reviewed -or $_.BearingReviewed -or $_.LoadsReviewed)}).Count -gt 0){throw 'Floor change retained stale engineering review'}
if(@($scheme.Members|Where-Object {$_.FloorId -eq $scheme.Floors[1].SourceId -and -not $_.Reviewed}).Count -gt 0){throw 'Floor edit invalidated unrelated floor'}
Call $work 'UndoScheme' @()|Out-Null
if($p.Structure.Schemes[0].Floors[0].Top -ne $originalTop){throw 'Floor condition undo failed'}
$work.Close()
'PASS floor elevation edits invalidate dependent review and can be undone'
