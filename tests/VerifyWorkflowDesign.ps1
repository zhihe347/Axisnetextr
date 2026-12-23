param([string]$PluginDll=$env:EASYBIM_TEST_PLUGIN_DLL,[string]$Artifacts=$env:EASYBIM_TEST_ARTIFACTS,[string]$Archive="",
    [string]$Sections="All")
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginDll).Path
$boot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $boot.Substring(0,$boot.IndexOf('$taskOut='))
[IO.Directory]::CreateDirectory($Artifacts) | Out-Null
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
function Test-Section($key) { return $Sections -eq "All" -or ($Sections.Split(',') -contains $key) }
function Read-Field($obj,$key) {
    $field=$obj.GetType().GetField($key,$flags)
    if(!$field){throw "Could not find $key"}
    return ,$field.GetValue($obj)
}
function Assert-Design([bool]$test,[string]$message) {
    if(!$test) {throw $message}
    "PASS $message"
}
function Save-View($w,[string]$name,[int]$width=1160,[int]$height=690) {
    $root=$w.Content
    $root.Measure([Windows.Size]::new($width,$height))
    $root.Arrange([Windows.Rect]::new(0,0,$width,$height))
    $root.UpdateLayout()
    $img=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $paper=[Windows.Media.DrawingVisual]::new()
    $dc=$paper.RenderOpen()
    $dc.DrawRectangle([Windows.Media.Brushes]::White,$null,[Windows.Rect]::new(0,0,$width,$height))
    $dc.Close()
    $img.Render($paper)
    $img.Render($root)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($img))
    $file=[IO.File]::Create((Join-Path $Artifacts "$name.png"))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
$backend=[Axisnetextr.LayoutAssessment].Assembly
if(Test-Section 'Ribbon'){
    $front=[Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $env:EASYBIM_TEST_PLUGIN_DLL) 'AxisnetextrUI.dll'))
    $reader=[Resources.ResourceReader]::new($front.GetManifestResourceStream('AxisnetextrUI.g.resources'))
    $icons=@{}
    try {
        $iterator=$reader.GetEnumerator()
        while ($iterator.MoveNext()) {
            if($iterator.Key -like 'images/workflow/*.png'){
                $decoder=[Windows.Media.Imaging.PngBitmapDecoder]::new($iterator.Value,[Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,[Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
                if($decoder.Frames[0].PixelWidth -ne 32 -or $decoder.Frames[0].PixelHeight -ne 32){throw "Icon size: $($iterator.Key)"}
                $icons[$iterator.Key]=$true
            }
        }
    } finally { $reader.Close() }
    $ui=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\AxisnetextrUI\APIUI.cs'))
    $list=[regex]::Matches($ui,'ribbon\.AddButton\([^,]+,\s*"[^"]+",\s*"([^"]+)",\s*icons\s*\+\s*"([^"]+)"')
    foreach($row in $list){
        $type=$backend.GetType($row.Groups[1].Value)
        if(!$type -or !$type.IsPublic -or !$type.GetInterface('IExternalCommand')){throw $row.Groups[1].Value}
        if(!$icons.ContainsKey('images/workflow/'+$row.Groups[2].Value)){throw $row.Groups[2].Value}
    }
    Assert-Design ($list.Count -eq 8 -and $icons.Count -eq 8) 'Eight ribbon commands and matching PNG resources in the compiled assemblies'
}
if(Test-Section 'Drawings'){
    $drawingFixture=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyNativeDrawings.ps1'))
    $start=$drawingFixture.IndexOf('$p=[Axisnetextr.RebarProject]')
    Invoke-Expression $drawingFixture.Substring($start,$drawingFixture.IndexOf('$result=')-$start)
    $c.Type='楼板拼缝钢板'
    $before=[Newtonsoft.Json.JsonConvert]::SerializeObject($p)
    $pages=[Axisnetextr.RebarNativeDrawings]::Preview($p,$null,$null)
    $scope=[Axisnetextr.RebarNativeDrawings]::Preview($p,'1F',$null)
    Assert-Design ($before -eq [Newtonsoft.Json.JsonConvert]::SerializeObject($p)) 'Preview leaves model, drafts and numbering untouched'
    Assert-Design ($pages.Count -eq 5 -and $scope.Count -eq 3 -and @($scope|Where-Object {$_.FloorId -eq 'floor2'}).Count -eq 0) 'Floor filter includes its plan, unique wall and steel detail only'
    $barsPage=$pages|Where-Object {$_.Title -eq '墙板详图'} | Select-Object -First 1
    $hBars=$barsPage.Bars|Where-Object {$_.Direction -eq '水平'}|Select-Object -First 1
    $vBars=$barsPage.Bars|Where-Object {$_.Direction -eq '竖向'}|Select-Object -First 1
    Assert-Design ($barsPage.Bars.Count -eq 4 -and $hBars.Positions -eq 14 -and $vBars.Positions -eq 15 -and $hBars.Segments -eq 21 -and $vBars.Segments -eq 21) 'Opening splits the horizontal and vertical centrelines into 21 runs per group'
    Assert-Design ($hBars.LineLength -eq (14*2938-7*1062) -and $vBars.LineLength -eq (15*2738-6*1262)) 'Centreline lengths exclude the opening and the draft cover'
    $barArgs=[object[]]::new(1);$barArgs[0]=$pages
    $csv=[Axisnetextr.DrawingPreviewWindow].GetMethod('BarRows',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,$barArgs)
    Assert-Design ($csv.Count -eq 5 -and $csv[1].Contains('33698') -and $csv[1].Contains('待补')) 'Bar export uses the same rows as the drawings and marks missing depth'
    [IO.File]::WriteAllLines((Join-Path $Artifacts 'bar-example.csv'),$csv,[Text.UTF8Encoding]::new($true))
    $skewed=[Axisnetextr.RebarWorkflow]::Clone($p)
    $skewSlab=$skewed.Model.Members|Where-Object {$_.Kind -eq 'slab'}|Select-Object -First 1
    $skewSlab.Geometry[6]=2450
    foreach($face in '顶面','底面'){
        foreach($dir in 'X','Y'){
            $group=[Axisnetextr.RebarGroup]::new()
            $group.Face=$face;$group.Direction=$dir;$group.Diameter=10;$group.Spacing=150
            $skewSlab.ExistingGroups.Add($group)
        }
    }
    $draft2=[Axisnetextr.RebarWorkflow]::EditDraft($skewed,$skewSlab);$draft2.Cover=20;$draft2.SteelGrade='HRB400'
    [Axisnetextr.RebarWorkflow]::SaveDraft($skewed,$draft2)
    $other=[Axisnetextr.RebarNativeDrawings]::Preview($skewed,'2F',$null)|Where-Object Title -eq '楼板详图'|Select-Object -First 1
    Assert-Design ($other.Bars.Count -eq 0 -and @($other.Items|Where-Object Role -eq '钢筋').Count -eq 0 -and $other.State.Contains('异形板')) 'Do not draw or count a rectangular mesh on a skew slab'
    $preview=[Axisnetextr.DrawingPreviewWindow]::new($pages,$false)
    $catalog=Read-Field $preview 'catalog'
    foreach($i in 0..($pages.Count-1)){
        $catalog.SelectedIndex=$i
        $page=$pages[$i]
        if(!$page.Plan -and @($page.Items|Where-Object Role -eq '图框').Count -lt 4){throw 'Page frame missing'}
        Save-View $preview "drawing-$i" 1290 770
        "$i  $($page.ListName) $($page.State)  $($page.Items.Count)"
    }
    $catalog.SelectedIndex=1
    Save-View $preview 'drawing-small' 850 540
    $drawing=Read-Field $preview 'drawing'
    $locate=Read-Field $preview 'focusBars'
    $locate.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Save-View $preview 'drawing-bars-compact' 850 540
    Assert-Design ((Read-Field $drawing 'zoom') -gt 1.5 -and $locate.Visibility -eq 'Visible') 'Jump directly to the plotted schedule at compact size'
    $catalog.SelectedIndex=0
    $preview.Content.UpdateLayout()
    $drawing.GetType().GetMethod('Zoom',$flags).Invoke($drawing,@([double]1.25,$null))
    $boxes=Read-Field $drawing 'codeBoxes'
    $box=$boxes|Where-Object Item2 -eq $barsPage.Code|Select-Object -First 1
    $point=[Windows.Point]::new($box.Item1.X+$box.Item1.Width/2,$box.Item1.Y+$box.Item1.Height/2)
    $pixel=(Read-Field $drawing 'graphic').Transform.Transform($point)
    $hit=$drawing.GetType().GetMethod('CodeAt',$flags).Invoke($drawing,@($pixel))
    Assert-Design ($hit -eq $barsPage.Code -and $locate.Visibility -eq 'Collapsed') 'Plan callout hit test correct after zoom'
    (Read-Field $drawing 'Navigate').Invoke($hit)
    $preview.Content.UpdateLayout()
    $return=Read-Field $preview 'goBack'
    Assert-Design ($catalog.SelectedItem -eq $barsPage -and $return.Visibility -eq 'Visible') 'Callout opens the matching detail'
    $locate.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Save-View $preview 'drawing-bars' 1290 770
    $matrix=(Read-Field $drawing 'graphic').Transform
    $isTable=[Axisnetextr.RebarNativeDrawings+Primitive].GetField('IsBarTable',$flags)
    $schedule=@($barsPage.Items|Where-Object {$isTable.GetValue($_)})
    foreach($item in $schedule){
        $pt=$matrix.Transform([Windows.Point]::new($item.X,-$item.Y))
        if($pt.X -lt 0 -or $pt.Y -lt 0 -or $pt.X -gt $drawing.ActualWidth -or $pt.Y -gt $drawing.ActualHeight){throw 'Table out of view after resize'}
    }
    Assert-Design ($schedule.Count -gt 20) 'Schedule stays visible while resizing the preview' 
    $return.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Assert-Design ($catalog.SelectedIndex -eq 0 -and (Read-Field $drawing 'zoom') -eq 1.25) 'Return retains plan position'
    $query=Read-Field $preview 'query'
    $query.Text='___'
    Assert-Design ($catalog.Items.Count -eq 0) 'No match clears preview'
    $query.Text=''
    Assert-Design ($catalog.Items.Count -eq 5 -and !(Read-Field $preview 'generate').IsEnabled) 'Restores catalog without allowing a model write in offline mode'
    $preview.Close()
}
if(Test-Section 'Redraw'){
    $drawingFixture=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyNativeDrawings.ps1'))
    $start=$drawingFixture.IndexOf('$p=[Axisnetextr.RebarProject]')
    Invoke-Expression $drawingFixture.Substring($start,$drawingFixture.IndexOf('$result=')-$start)
    $c.Type='楼板拼缝钢板'
    $second=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($slab),[Axisnetextr.RebarMember])
    $second.Uid='copy';$second.Floor='1F';$second.FloorId='floor1'
    $second.Geometry=@(10000,0,0,13000,0,0,13000,2000,0,10000,2000,0)
    $p.Model.Members.Add($second)
    [Axisnetextr.RebarWorkflow]::BuildSheetIndex($p)
    $sheets=[Axisnetextr.RebarNativeDrawings]::Build($p,$null)
    $flagsStatic=[Reflection.BindingFlags]'Static,NonPublic'
    $draw=[Axisnetextr.RebarNativeDrawings]
    $describe=$draw.GetMethod('DescribeRun',$flagsStatic)
    $forUpdate=$draw.GetMethod('ForUpdate',$flagsStatic)
    $retire=$draw.GetMethod('RetireDrawings',$flagsStatic)
    $prior=[Collections.Generic.HashSet[string]]::new()
    $null=$prior.Add('floor1')
    $argsFor=[object[]]::new(3);$argsFor[0]=$sheets;$argsFor[1]=$prior;$argsFor[2]=$false
    $append=$forUpdate.Invoke($null,$argsFor)
    $plans=@($append|Where-Object AtModelCoordinates)
    Assert-Design ($plans.Count -eq 1 -and $plans[0].FloorId -eq 'floor2' -and @($append|Where-Object {!$_.AtModelCoordinates}).Count -ge 1) 'Keep plan at the old floor and add labels only on the new floor'
    $argsFor[2]=$true
    $replace=$forUpdate.Invoke($null,$argsFor)
    Assert-Design (@($replace|Where-Object AtModelCoordinates).Count -eq 2) 'Full replacement includes both floor plans'
    $arg=[object[]]::new(1);$arg[0]=$sheets
    $run=$describe.Invoke($null,$arg)
    $run.ModelFingerprint=$p.Model.Fingerprint
    $run.DraftFingerprint=[Axisnetextr.RebarWorkflow]::Hash([Newtonsoft.Json.JsonConvert]::SerializeObject($p.Drafts))
    $run.ElementIds.Add('A');$run.ElementIds.Add('B')
    $p.DrawingRuns.Add($run)
    $index=$p.Sheets|Where-Object TargetUid -eq 'slab'|Select-Object -First 1
    $plan=$p.Sheets|Where-Object TargetUid -eq 'floor1'|Select-Object -First 1
    Assert-Design ($run.DetailLocations['slab'] -eq 'floor1' -and $run.DetailCodes['slab'] -eq $run.DetailCodes['copy']) 'Same slab type on two floors shares the physical sheet'
    $arg[0]=$append
    $extra=$describe.Invoke($null,$arg)
    $extra.ModelFingerprint='outdated';$p.DrawingRuns.Add($extra)
    Assert-Design ([Axisnetextr.RebarWorkflow]::SheetState($p,$plan) -eq '平面已生成') 'A details-only update does not supersede the prior plan'
    $p.DrawingRuns.Remove($extra)|Out-Null
    $arg[0]=[Axisnetextr.RebarNativeDrawings]::Build($p,'1F')
    $new=$describe.Invoke($null,$arg)
    $new.ModelFingerprint=$run.ModelFingerprint;$new.DraftFingerprint=$run.DraftFingerprint
    $gone=[Collections.Generic.HashSet[string]]::new();$null=$gone.Add('A')
    $argsRetire=[object[]]::new(4);$argsRetire[0]=$p.DrawingRuns;$argsRetire[1]=$new;$argsRetire[2]=$prior;$argsRetire[3]=$gone
    $retire.Invoke($null,$argsRetire)
    $p.DrawingRuns.Add($new)
    Assert-Design ($run.ElementIds.Count -eq 1 -and $new.DetailCodes.ContainsKey('slab') -and [Axisnetextr.RebarWorkflow]::SheetState($p,$index).Contains('详图待核')) 'Renew a common type link when the stored drawing is regenerated'
    $new.ElementIds.Add('A')
    $newer=$describe.Invoke($null,$arg)
    $newer.ModelFingerprint=$run.ModelFingerprint;$newer.DraftFingerprint=$run.DraftFingerprint
    $newer.DetailCodes.Remove('copy')|Out-Null
    $newer.DetailLocations.Remove('copy')|Out-Null
    $argsRetire[1]=$newer
    $retire.Invoke($null,$argsRetire)
    $p.DrawingRuns.Add($newer)
    Assert-Design ([Axisnetextr.RebarWorkflow]::SheetState($p,$index) -eq '待出图') 'A removed type cannot appear as generated on another floor'
    $type=$backend.GetType('Axisnetextr.DrawingUpdateWindow')
    foreach($orphan in $false,$true){
        $w=$type.GetConstructors($flags)[0].Invoke([object[]]@('1F、2F',1248,12,$orphan))
        Save-View $w "update-drawing-$orphan" 520 300
        $actions=$w.Content.Children[0]
        Assert-Design ($actions.Children.Count -eq $(if($orphan){2}else{3})) "Update choices for unknown prior drawing = $orphan"
        $w.Close()
    }
}
if(Test-Section 'Joints'){
    function New-MeshBox([double]$x,[double]$y,[double]$z,[double]$dx,[double]$dy,[double]$dz) {
        $faces=[Collections.Generic.List[double[]]]::new()
        $points=@()
        for($k=0;$k -lt 8;$k++){
            $points+=,([double[]]@(($x+($k%2)*$dx),($y+(($k -shr 1)%2)*$dy),($z+($k -shr 2)*$dz)))
        }
        foreach($face in @('012','132','456','576','015','054','237','276','046','062','137','175')){
            $row=@()
            foreach ($index in $face.ToCharArray()){ $row+=$points[[int]::Parse($index)] }
            $faces.Add([double[]]$row)
        }
        return ,$faces
    }
    $j=[Axisnetextr.RebarProject]::new()
    $j.Model.Fingerprint='joint-section'
    foreach($i in 1..2){
        $m=[Axisnetextr.RebarMember]::new()
        $m.Uid='wall'+$i;$m.FloorId='f'+$i;$m.Floor=[string]$i+'F'
        $m.Kind='wall';$m.Width=3000;$m.Height=2750;$m.Thickness=200;$m.Material='C30'
        $z=($i-1)*3000
        $m.Geometry=@(0,0,$z,3000,0,$z)
        $m.SurfaceTriangles=New-MeshBox 0 -100 $z 3000 200 2750
        $j.Model.Members.Add($m)
        $conn=[Axisnetextr.RebarConnection]::new()
        $conn.Floor=$m.Floor;$conn.FloorId=$m.FloorId;$conn.Uid="plate$i";$conn.Type='直钢板'
        $conn.Parameters='{"PlateWidth":200,"PlateHeight":200,"PlateThickness":6,"LeftW":100,"LeftBolt":50,"RightBolt":50,"BoltDiameter":20}'
        $conn.Geometry=@(1500,97,($z+1000))
        $conn.SurfaceTriangles=New-MeshBox 1400 94 ($z+900) 200 6 200
        $j.Model.Connections.Add($conn)
    }
    $all=[Axisnetextr.RebarNativeDrawings]::Preview($j,$null,$null)
    $node=@($all|Where-Object Title -eq '节点剖面')
    Assert-Design ($node.Count -eq 1 -and $node[0].Quantity -eq 2 -and $node[0].Total -eq 2) 'Two translated solid junctions share one detail'
    Assert-Design (@($node[0].Items|Where-Object Role -eq '剖切').Count -gt 0 -and @($node[0].Items|Where-Object Role -eq '钢板').Count -gt 0) 'Node cut includes both member and steel'
    $first=[Axisnetextr.RebarNativeDrawings]::Preview($j,'1F',$null)
    $one=$first|Where-Object Title -eq '节点剖面'
    Assert-Design ($one.Code -eq $node[0].Code -and $one.Quantity -eq 1 -and $one.Total -eq 2) 'Current floor quantity separated from total'
    $window=[Axisnetextr.DrawingPreviewWindow]::new($all,$false)
    $catalog=Read-Field $window 'catalog'
    $level=$all|Where-Object {$_.Plan -and $_.Floor -eq '2F'}|Select-Object -First 1
    $catalog.SelectedItem=$level
    Save-View $window 'node-plan' 1200 700
    $drawing=Read-Field $window 'drawing'
    $boundsMethod=[Axisnetextr.RebarNativeDrawings].GetMethod('InkBounds',[Reflection.BindingFlags]'Static,NonPublic')
    $crosses=[Axisnetextr.RebarNativeDrawings].GetMethod('IntersectsBox',[Reflection.BindingFlags]'Static,NonPublic')
    foreach($mark in ($level.Items | Where-Object Role -eq '平面编号')){
        $bounds=$boundsMethod.Invoke($null,@($mark.PSObject.BaseObject))
        foreach($line in ($level.Items|Where-Object {$_.Role -eq '尺寸' -and $_.Kind -eq 'line'})){
            $co=[double[]]@($line.X,$line.Y,$line.X2,$line.Y2)
            if($crosses.Invoke($null,[object[]]@($co,$bounds))){throw 'Dimension extension crosses plan callout'}
        }
    }
    'PASS Joint and plate labels clear the dimension lines'
    $codes=@((Read-Field $drawing 'codeBoxes') | ForEach-Object {$_.Item2})
    Assert-Design ($codes -contains $node[0].Code -and @($codes|Where-Object {$_ -like 'GB-*'}).Count -gt 0) 'Plate and section have independent targets within one label'
    (Read-Field $drawing 'Navigate').Invoke($node[0].Code)
    Assert-Design ($catalog.SelectedItem -eq $node[0]) 'Second storey opens the shared first-storey detail'
    (Read-Field $window 'goBack').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    Assert-Design ($catalog.SelectedItem -eq $level) 'Shared detail returns to the originating storey'
    $catalog.SelectedItem=$node[0]
    Save-View $window 'node' 1200 700
    $window.Close()
    $j.Model.Members[1].SurfaceTriangles=New-MeshBox 0 -130 3000 3000 230 2750
    $diff=[Axisnetextr.RebarNativeDrawings]::Preview($j,$null,$null)
    Assert-Design (@($diff|Where-Object Title -eq '节点剖面').Count -eq 2) 'Same plate with a different local wall slice gets a separate detail'
    $conn.SurfaceTriangles.Clear()
    $empty=[Axisnetextr.RebarNativeDrawings]::Preview($j,'2F',$null)
    Assert-Design (@($empty|Where-Object Title -eq '节点剖面').Count -eq 0) 'No invented node drawing for a missing surface'
    [Axisnetextr.RebarWorkflow]::BuildSheetIndex($j)
    $index=$j.Sheets | Where-Object { $_.Kind -eq '节点大样图' -and $_.TargetUid -eq $conn.Uid } |Select-Object -First 1
    Assert-Design ([Axisnetextr.RebarWorkflow]::SheetState($j,$index) -eq '待补节点实体') 'Sheet index status linked to actual node geometry'
}
if(Test-Section 'Slicing'){
    $panel=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
    $algo=$panel.FindName('cmbAlgorithmMode')
    $integer=Read-Field $panel '_integerMode'
    Assert-Design ($algo.SelectedItem -eq $integer) 'Integer workflow selected on opening'
    Assert-Design (!$panel.FindName('externalTools').IsExpanded -and !$panel.FindName('btnStopCandidates').IsEnabled) 'Secondary tools folded and no idle stop command'
    $view=Read-Field $panel 'overview'
    $study=[Axisnetextr.ArrangementFeedback]::Analyze($taskProject,$taskScheme,[Axisnetextr.FeedbackLimits]::new(),$null,$null,$false)
    $layout=$taskScheme
    if($Archive) {
        $src=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $Archive 'input.json')))['source']
        $source=[Axisnetextr.LayoutFeedbackSource]::Read([Axisnetextr.ArchitecturalProject]::new(),$src,$null)
        $study=$source.Analyze([Axisnetextr.FeedbackLimits]::new())
        $layout=$source.Scheme
        $panel.FindName('inputOverview').Text=($layout.Floors.Count.ToString()+' 层    墙 '+$src['counts']['walls'].ToString()+' 面    板区 '+$src['counts']['slabs'].ToString()+' 个    洞口 '+$src['counts']['openings'].ToString()+' 个')
    }
    $view.GetType().GetField('Study',$flags).SetValue($view,$study)
    $view.GetType().GetField('Layout',$flags).SetValue($view,$layout)
    $picker=$panel.FindName('floorOverview')
    $picker.ItemsSource=$layout.Floors
    $picker.SelectedIndex=0
    Save-View $panel 'slicing' 1290 760
    Save-View $panel 'slicing-small' 960 580
    foreach($control in 'btnGenerate','btnFirstPartitionPreview','btnApplyScheme'){
        $b=$panel.FindName($control)
        if($b.ActualWidth -lt 40 -or $b.ActualHeight -lt 20){throw "Hidden command $control"}
    }
    Assert-Design ($panel.FindName('btnLayoutFeedback').Visibility -eq 'Collapsed' -and
        $panel.FindName('btnSlabReview').Visibility -eq 'Collapsed') 'No wall or slab remediation before a partition has failed'
    Assert-Design ($view.ActualWidth -gt 150 -and $view.ActualHeight -gt 100) 'Floor plan viewport and primary actions at compact resolution'
    $waiver=Read-Field $panel '_skipWeightedJunctionHeightCheck'
    $operations=Read-Field $panel '_integerOperation'
    Assert-Design ($waiver.ActualHeight -gt 10 -and $panel.FindName('btnClear').Visibility -eq 'Collapsed') 'Weighted height-check setting remains visible and deletion is hidden before an application'
    $weightMode=$operations.SelectedItem
    $operations.SelectedItem=($operations.Items|Where-Object Tag -eq 'first_partition'|Select-Object -First 1)
    Assert-Design ($waiver.Visibility -eq 'Collapsed') 'Hide weight-only setting during preview'
    $operations.SelectedItem=$weightMode
    $algo.SelectedIndex=0
    $algo.SelectedItem=$integer
    Assert-Design ($panel.FindName('btnLayoutFeedback').Visibility -eq 'Collapsed' -and
        $panel.FindName('btnSlabReview').Visibility -eq 'Collapsed') 'Switching solver modes does not inject extra review steps before a result'
    $panel.Close()
}
if(Test-Section 'Architecture'){
    $window=[Axisnetextr.ArchitecturalDrawingWizard]::new($null,$taskProject,2)
    Save-View $window 'architecture' 1230 740
    Save-View $window 'architecture-small' 960 580
    $steps=Read-Field $window 'steps'
    Assert-Design ($steps.Children.Count -eq 3 -and $steps.Children[0] -is [Windows.Controls.Button]) 'Architectural stages directly navigable'
    $window.GetType().GetMethod('ShowStep',$flags).Invoke($window,@(0))
    Save-View $window 'architecture-file' 1060 640
    Assert-Design ((Read-Field $window 'captureBar').Visibility -eq 'Collapsed') 'No snapping strip before floor selection'
    $window.Close()
}
if(Test-Section 'Connection'){
    $type=$backend.GetType('Axisnetextr.ConnectionLayoutWindow')
    $data=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($type.GetConstructors($flags)[0].GetParameters()[0].ParameterType)
    $window=$type.GetConstructors($flags)[0].Invoke(@($data))
    $nav=Read-Field $window 'navigation'
    $panes=Read-Field $window 'panes'
    for($i=0;$i -lt 4;$i++){
        $nav.SelectedIndex=$i
        Save-View $window "connection-$i" 1080 670
        $mesh=$panes[$i].FindName('platePreview')
        Assert-Design ($mesh.HasGeometry -and $mesh.HoleCount -eq @(4,4,8,8)[$i]) "3D geometry and holes on connection page $i"
    }
    $window.Close()
}
if(Test-Section 'Delivery'){
    $stats=[Axisnetextr.AnalysisIfcModelSummary]::new()
    $stats.WallCount=41;$stats.SlabCount=21;$stats.PlateCount=4;$stats.OpeningCount=23;$stats.OrphanOpeningCount=1;$stats.BoltCount=32
    $window=[Axisnetextr.AnalysisIfcExportWindow]::new($stats)
    Save-View $window 'export' 670 460
    $wall=Read-Field $window 'walls'
    $holes=Read-Field $window 'openings'
    $steel=Read-Field $window 'plates'
    $bolts=Read-Field $window 'bolts'
    $count=Read-Field $window 'count'
    $wall.IsChecked=$false
    Assert-Design (!$holes.IsEnabled -and $count.Text.Contains('57')) 'Wall toggle removes dependent openings from export count'
    $wall.IsChecked=$true
    $bolts.IsChecked=$false
    $steel.IsChecked=$false
    Assert-Design (!$bolts.IsEnabled -and $count.Text.Contains('85')) 'Plate toggle suppresses bolt selection'
    $steel.IsChecked=$true
    Assert-Design ($bolts.IsEnabled -and !$bolts.IsChecked -and $count.Text.Contains('89')) 'Restore previous manual bolt choice'
    $box=Read-Field $window 'outputPath'
    $box.Text=Join-Path $Artifacts ([guid]::NewGuid().ToString('N'))
    $window.GetType().GetMethod('Export',$flags).Invoke($window,@())
    Assert-Design ($window.IsConfirmed -and !$window.Options.ExportBolts -and $window.Options.ExportOpenings -and $window.FilePath.EndsWith('.ifc')) 'IFC options and extension returned without touching the host'
    $data=[Runtime.Serialization.FormatterServices]::GetUninitializedObject([Axisnetextr.PlugIn_ScanCompare].GetConstructors()[0].GetParameters()[0].ParameterType)
    $window=[Axisnetextr.PlugIn_ScanCompare]::new($data)
    Save-View $window 'scan' 500 490
    $window.Close()
}
'PASS interface rendering and workflow checks'
