$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[AppDomain]::CurrentDomain.add_AssemblyResolve({
 param($sender,$event)
 $file=Join-Path 'D:\EasyBIM\CSWADI EasyBIM' (([Reflection.AssemblyName]$event.Name).Name+'.dll')
 if(Test-Path -LiteralPath $file){ return [Reflection.Assembly]::LoadFrom($file) }
 return $null
})
[Reflection.Assembly]::LoadFrom('D:\EasyBIM\CSWADI EasyBIM\Newtonsoft.Json.dll') | Out-Null
$rebarDll=if($env:EASYBIM_TEST_PLUGIN_DLL){$env:EASYBIM_TEST_PLUGIN_DLL}else{'F:\EasyBIM\Axisnetextr\bin\rebar-workbench\Axisnetextr.dll'}
[Reflection.Assembly]::LoadFrom($rebarDll) | Out-Null
$out='F:\EasyBIM\Axisnetextr\tests\rebar-artifacts'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$script:count=0
function Assert($value,$message){ if(!$value){throw $message}; $script:count++; Write-Output "PASS $message" }
function Reject($action,$message){$rejected=$false; try{& $action | Out-Null}catch{$rejected=$true}; Assert $rejected $message}
$p=[Axisnetextr.RebarProject]::new()
$p.Model.Fingerprint='model-v1'
foreach($kind in @('wall','slab')){
 $m=[Axisnetextr.RebarMember]::new(); $m.Uid=$kind; $m.Name=$kind+'-TEST'; $m.Kind=$kind; $m.Floor='1F'; $m.FloorId='floor-1'; $m.Material='C30'; $m.Width=3000; $m.Height=2800; $m.Thickness=200; $m.Geometry=@(0.0,0.0,0.0,3000.0,0.0,0.0);if($kind -eq "slab"){$m.Geometry=@(0,0,3000,3000,0,3000,3000,2800,3000,0,2800,3000)}
 foreach($face in @('A','B')){foreach($direction in @('X','Y')){
  $g=[Axisnetextr.RebarGroup]::new(); $g.Face=$face; $g.Direction=$direction; $g.Diameter=10; $g.Spacing=200; $m.ExistingGroups.Add($g)
 }}
 $p.Model.Members.Add($m)
}
$c=[Axisnetextr.RebarConnection]::new(); $c.Uid='plate-1'; $c.Floor='1F'; $c.Type='TEST plate'; $c.Parameters='{"Width":200,"Height":300,"Thickness":10}'; $p.Model.Connections.Add($c)
$template=[Axisnetextr.RebarExternalTemplate]::Create($p.Model)
Reject { [Axisnetextr.RebarWorkflow]::ParseExternalForces($template,'template.json','model-v1') } 'unfilled template rejected'
$payload=@{
 SchemaVersion='easybim-external-forces/1.0'; SourceSoftware='TEST ONLY'; SourceModelId='test'; SourceRevision='r1'; SignConvention='TEST convention'; ForceBasis='shell-resultants-per-unit-width'; ResultKind='concurrent-design-combinations'; MembraneAndShearUnit='kN/m'; BendingMomentUnit='kN*m/m'; Components=@()
}
foreach($kind in @('wall','slab')){
 $cases=@(); foreach($limit in @('ULS','SLS-characteristic')){
  $cases+=@{CombinationId=$limit+'-01'; SectionId='section-01'; LimitState=$limit; Values=@{Nx=-100;Ny=20;Nxy=-5;Mx=-2;My=3;Mxy=-1;Qx=5;Qy=6}}
 }
 $payload.Components+=@{ExternalId='ext-'+$kind;Kind=$kind;FaceDefinition='TEST A=+Z';LocalX=@(1,0,0);LocalY=@(0,1,0);LocalZ=@(0,0,1);Cases=$cases}
}
$json=ConvertTo-Json $payload -Depth 15
$b=[Axisnetextr.RebarWorkflow]::ParseExternalForces($json,'test.json','model-v1')
Assert ($b.Members.Count -eq 2 -and $b.Members[0].Values.Count -eq 16) 'concurrent combinations retained'
Assert (($b.Members[0].Values | Where-Object Component -eq Mx)[0].Value -eq -2000) 'signed moment units converted'
Assert (($b.Members[0].Values | Where-Object Component -eq Nx)[0].Value -eq -100) 'signed membrane retained'
Reject { [Axisnetextr.RebarWorkflow]::ParseExternalForces($json.Replace('concurrent-design-combinations','independent-envelope'),'bad.json','model-v1') } 'independent envelopes rejected'
Reject { [Axisnetextr.RebarWorkflow]::ParseExternalForces($json.Replace('kN/m','unknown'),'bad.json','model-v1') } 'unknown units rejected'
$payload.Components[0].Cases[0].Values.Remove('Mxy')
Reject { [Axisnetextr.RebarWorkflow]::ParseExternalForces((ConvertTo-Json $payload -Depth 15),'bad.json','model-v1') } 'missing force rejected'
$payload.Components[0].Cases[0].Values.Mxy=-1; $payload.Components[0].LocalZ=@(0,0,-1)
Reject { [Axisnetextr.RebarWorkflow]::ParseExternalForces((ConvertTo-Json $payload -Depth 15),'bad.json','model-v1') } 'left handed axes rejected'
[Axisnetextr.RebarWorkflow]::Import($p,$b)
$maps=[System.Collections.Generic.List[Axisnetextr.RebarMemberMap]]::new()
foreach($kind in @('wall','slab')){$map=[Axisnetextr.RebarMemberMap]::new(); $map.ExternalId='ext-'+$kind; $map.ModelUid=$kind; $maps.Add($map)}
[Axisnetextr.RebarWorkflow]::SetMappings($p,$maps)
Assert ([Axisnetextr.RebarWorkflow]::ForceMember($p,'wall').Uid -eq 'ext-wall') 'explicit member mapping'
$maps[0].ModelUid='slab'
Reject { [Axisnetextr.RebarWorkflow]::SetMappings($p,$maps) } 'duplicate mapping rejected'
$maps[0].ModelUid='wall'
$d=[Axisnetextr.RebarWorkflow]::EditDraft($p,$p.Model.Members[0]); $d.Cover=25; $d.SteelGrade='HRB400'; $d.Groups[0].Locked=$true
[Axisnetextr.RebarWorkflow]::SaveDraft($p,$d)
$d=[Axisnetextr.RebarWorkflow]::EditDraft($p,$p.Model.Members[0]); $d.Groups[0].Diameter=12
Reject { [Axisnetextr.RebarWorkflow]::SaveDraft($p,$d) } 'locked rebar edits rejected'
$d.Groups[0].Locked=$false
[Axisnetextr.RebarWorkflow]::SaveDraft($p,$d)
[Axisnetextr.RebarWorkflow]::BuildSheetIndex($p)
$numbers=@($p.Sheets | ForEach-Object Number) -join ','
[Axisnetextr.RebarWorkflow]::BuildSheetIndex($p)
Assert ((@($p.Sheets | ForEach-Object Number) -join ',') -eq $numbers) 'sheet numbering stable'
[Axisnetextr.RebarWorkflow]::Save((Join-Path $out 'test-project.json'),$p)
$loaded=[Axisnetextr.RebarWorkflow]::Load((Join-Path $out 'test-project.json'))
Assert ($loaded.Batches.Count -eq 1 -and $loaded.Drafts.Count -eq 1 -and $loaded.Sheets.Count -eq $p.Sheets.Count) 'project round trip'
$changed=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($p.Model),[Axisnetextr.RebarModelSnapshot]); $changed.Fingerprint='model-v2'
[Axisnetextr.RebarWorkflow]::Refresh($p,$changed)
Assert ([Axisnetextr.RebarWorkflow]::ResultState($p,$p.Model.Members[0]).Contains('待更新')) 'model change invalidates results'
Reject { [Axisnetextr.RebarWorkflow]::SetMappings($p,$maps) } 'stale results cannot be remapped current'
Reject { [Axisnetextr.RebarWorkflow]::SaveDraft($p,$d) } 'stale draft rejected'
[Axisnetextr.RebarWorkflow]::Import($p,[Axisnetextr.RebarWorkflow]::ParseExternalForces($json,'test.json','model-v2'))
Assert ($p.Batches.Count -eq 1 -and [Axisnetextr.RebarWorkflow]::SelectedBatch($p).ObservedModelFingerprint -eq 'model-v1') 'reimport cannot renew stale results'
$window=[Axisnetextr.RebarWorkbenchWindow]::new($loaded,$null,$null,$null)
$tabs=$window.GetType().GetField('tabs',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($window)
foreach($size in @(@(1280,820),@(1000,680))){foreach($i in 0..3){
 $tabs.SelectedIndex=$i
 $content=$window.Content; $content.Measure([Windows.Size]::new($size[0],$size[1])); $content.Arrange([Windows.Rect]::new(0,0,$size[0],$size[1])); $content.UpdateLayout()
 $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($size[0],$size[1],96,96,[Windows.Media.PixelFormats]::Pbgra32); $bitmap.Render($content)
 $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new(); $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
 $stream=[IO.File]::Create((Join-Path $out ("tab-$i-"+$size[0]+'.png'))); try{$encoder.Save($stream)}finally{$stream.Dispose()}
}}
Assert ($tabs.Items.Count -eq 4) 'four WPF pages rendered at both sizes'
Write-Output "TOTAL PASS: $script:count"
 [Axisnetextr.RebarWorkflow]::EnsureDisplayNumbers($loaded)
$wallName=$loaded.Model.Members[0].Name
Assert ($wallName.Contains('Q-001')) 'readable wall number'
$loaded.Model.Members.Reverse();[Axisnetextr.RebarWorkflow]::EnsureDisplayNumbers($loaded)
Assert (($loaded.Model.Members | Where-Object Uid -eq 'wall').Name -eq $wallName) 'numbers survive model order changes'
$before=[Newtonsoft.Json.JsonConvert]::SerializeObject($loaded.Drafts[0])
$report=[Axisnetextr.RebarWorkflow]::CreateMissingDrafts($loaded,[string[]]@('wall','slab'))
Assert ($loaded.Drafts.Count -eq 2) 'batch initializes missing drafts'
Assert ([Newtonsoft.Json.JsonConvert]::SerializeObject(($loaded.Drafts | Where-Object MemberUid -eq 'wall')) -eq $before) 'batch preserves existing edits and locks'
[Axisnetextr.RebarWorkflow]::CreateMissingDrafts($loaded,[string[]]@('wall','slab'))|Out-Null
Assert ($loaded.Drafts.Count -eq 2) 'batch repeat does not duplicate'
[Axisnetextr.RebarWorkflow]::Save((Join-Path $out 'numbered-project.json'),$loaded)
$numbered=[Axisnetextr.RebarWorkflow]::Load((Join-Path $out 'numbered-project.json'))
Assert ($numbered.DisplayNumbers['wall'] -eq 'Q-001') 'display numbers persist with UID'
Write-Output "TOTAL PASS INCLUDING USABILITY: $script:count"
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$mapGrid=$window.GetType().GetField('mappings',$flags).GetValue($window)
$batch=[Axisnetextr.RebarWorkflow]::SelectedBatch($loaded)
foreach($source in $batch.Members){$source.EasyBimUidReference=$source.Kind}
foreach($row in $mapGrid.ItemsSource){$row.ModelUid=$null}
$window.GetType().GetMethod('SuggestMappings',$flags).Invoke($window,@())|Out-Null
Assert (@($mapGrid.ItemsSource | Where-Object {[string]::IsNullOrEmpty($_.ModelUid)}).Count -eq 0) 'UID suggestions prefill all unique referenced members'
$review=$window.GetType().GetField('mappingReview',$flags).GetValue($window)
Assert ($review.IsChecked -ne $true) 'suggestion does not confirm axes or faces'
$loc=$window.GetType().GetField('location',$flags).GetValue($window)
$loc.Measure([Windows.Size]::new(700,450));$loc.Arrange([Windows.Rect]::new(0,0,700,450));$loc.UpdateLayout()
$window.GetType().GetMethod('DrawLocation',$flags).Invoke($window,@())|Out-Null
Assert ($loc.Children.Count -eq 2) 'same floor geometry rendered'
Assert (@($loc.Children | Where-Object {$_.StrokeThickness -eq 3}).Count -eq 1) 'exactly selected member highlighted'
$bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(700,450,96,96,[Windows.Media.PixelFormats]::Pbgra32);$bitmap.Render($loc)
$encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new();$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$stream=[IO.File]::Create((Join-Path $out 'location.png'));try{$encoder.Save($stream)}finally{$stream.Dispose()}
Write-Output "FINAL TOTAL PASS: $script:count"
[Axisnetextr.RebarWorkflow]::ApplyGlobalSettings($loaded,'HRB400',25,15)
Assert (@($loaded.Drafts | Where-Object {$_.SteelGrade -ne 'HRB400'}).Count -eq 0) 'global grade applied'
foreach($d in $loaded.Drafts){$m=$loaded.Model.Members|Where-Object Uid -eq $d.MemberUid;$expected=if($m.Kind -eq 'wall'){25}else{15};Assert ($d.Cover -eq $expected) 'cover uses member kind'}
$firstDraft=$loaded.Drafts[0];$firstDraft.ModelFingerprint=$loaded.Model.Fingerprint
$secondDraft=$loaded.Drafts[1];$secondDraft.ModelFingerprint='old-model'
$report=[Axisnetextr.RebarWorkflow]::ConfirmFiltered($loaded,[string[]]@($firstDraft.MemberUid,$secondDraft.MemberUid))
Assert (@(($loaded.Drafts | Where-Object MemberUid -eq $firstDraft.MemberUid).Groups | Where-Object {-not $_.Locked}).Count -eq 0) 'batch confirms current valid draft'
Assert (($loaded.Drafts | Where-Object MemberUid -eq $secondDraft.MemberUid).ModelFingerprint -eq 'old-model') 'batch does not renew stale draft'
$vp=$window.GetType().GetField('location3D',$flags).GetValue($window)
Assert ($vp.Camera -is [Windows.Media.Media3D.OrthographicCamera]) 'embedded 3D has camera'
Assert ($vp.Children[0].Content.Children.Count -eq 3) 'embedded 3D includes both members and light'
[Axisnetextr.RebarWorkflow]::Save((Join-Path $out 'global-settings.json'),$loaded)
$settings=[Axisnetextr.RebarWorkflow]::Load((Join-Path $out 'global-settings.json'))
Assert ($settings.GlobalSteelGrade -eq 'HRB400' -and $settings.WallCover -eq 25 -and $settings.SlabCover -eq 15) 'global settings persist'
'PASS global settings, per-kind covers, batch lock, stale exclusion and embedded 3D'
