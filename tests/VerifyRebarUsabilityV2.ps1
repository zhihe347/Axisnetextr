. "$PSScriptRoot\VerifyRebarWorkbench.ps1"
$sample=[Axisnetextr.RebarMember]::new();$sample.Kind='wall';$sample.IsExterior=$false
Assert ([Axisnetextr.RebarWorkflow]::MemberPrefix($sample) -eq 'NQ') 'internal plain prefix'
$sample.Openings.Add([double[]]@(500,900,1500,2100))
Assert ([Axisnetextr.RebarWorkflow]::MemberPrefix($sample) -eq 'NCQ') 'internal window prefix'
$sample.Openings.Clear();$sample.Openings.Add([double[]]@(500,0,1500,2100))
Assert ([Axisnetextr.RebarWorkflow]::MemberPrefix($sample) -eq 'NMQ') 'internal door prefix'
$sample.IsExterior=$true
Assert ([Axisnetextr.RebarWorkflow]::MemberPrefix($sample) -eq 'WMQ') 'external door prefix'
$sample.Openings.Add([double[]]@(1700,900,2500,2100))
Assert ([Axisnetextr.RebarWorkflow]::MemberPrefix($sample) -eq 'WMCQ') 'combined opening prefix'
$floor=[Axisnetextr.RebarModelSnapshot]::new()
foreach($g in @(@(0,0,0,1500,0,0),@(1500,0,0,6000,0,0),@(6000,0,0,6000,6000,0),@(6000,6000,0,0,6000,0),@(0,6000,0,0,0,0),@(0,3000,0,6000,3000,0))){
 $wall=[Axisnetextr.RebarMember]::new();$wall.Kind='wall';$wall.FloorId='1';$wall.Thickness=200;$wall.Geometry=[double[]]$g;$floor.Members.Add($wall)
}
[Axisnetextr.RebarWorkflow]::ClassifyMemberSides($floor)
Assert ($floor.Members[0].IsExterior -and -not $floor.Members[5].IsExterior) 'short exterior and wide-span internal wall classification'
$all=[Axisnetextr.RebarProject]::new();$all.Model=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($loaded.Model),[Axisnetextr.RebarModelSnapshot])
$all.Model.Members[1].Floor='2F';$all.Model.Members[1].FloorId='floor-2'
[Axisnetextr.RebarWorkflow]::ApplyGlobalSettings($all,'HRB400',25,20)
$ui=[Axisnetextr.RebarWorkbenchWindow]::new($all,$null,$null,$null)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$grade=$ui.GetType().GetField('globalGrade',$flags).GetValue($ui)
Assert ($grade -is [Windows.Controls.ComboBox] -and $grade.Items.Contains('HRB400E')) 'steel grade selector options'
$filter=$ui.GetType().GetField('floors',$flags).GetValue($ui);$filter.SelectedIndex=1
$null=$ui.GetType().GetMethod('ConfirmAllDrafts',$flags).Invoke($ui,@())
Assert ($all.Drafts.Count -eq 2 -and -not ($all.Drafts | ForEach-Object {$_.Groups} | Where-Object {-not $_.Locked})) 'one click locks all floors despite active floor filter'
Assert ($all.Model.Connections[0].Number -match '^GB-\d{3}$') 'steel plate readable code'
[Axisnetextr.RebarWorkflow]::BuildSheetIndex($all)
Assert (@($all.Sheets | Where-Object {$_.TargetUid -eq 'plate-1' -and $_.Title -match '^GB-'}).Count -eq 2) 'plate drawing index uses readable code'
'PASS revised workbench UX and numbering'
$duplicate=[Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($all.Model.Connections[0]),[Axisnetextr.RebarConnection]);$duplicate.Uid='other-plate';$all.Model.Connections.Add($duplicate)
[Axisnetextr.RebarWorkflow]::EnsureDisplayNumbers($all)
Assert ($duplicate.Number -eq $all.Model.Connections[0].Number) 'identical steel types share drawing and UI number'
foreach($t in @([Axisnetextr.EbStraightPlate],[Axisnetextr.EbSlabPlate],[Axisnetextr.EbVerticalLPlate],[Axisnetextr.EbCoverPlate])){Assert ($t.GetMethod('GetCutSolids3D').GetParameters().Count -eq 0) 'original reflection API preserved'}