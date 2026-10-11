$ErrorActionPreference='Stop'
$taskBoot=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $taskBoot.Substring(0,$taskBoot.IndexOf('$taskProject='))
$taskReports=@()
foreach($taskName in @('一层','二层')) {
 $taskInput=Get-Content -LiteralPath (Join-Path $PSScriptRoot ('jintang-topology\'+$taskName+'.json')) -Raw -Encoding UTF8|ConvertFrom-Json
 $taskScheme=[Axisnetextr.ArrangementScheme]::new();$taskScheme.Name='实际图元交接回归 '+$taskName
 $taskFloor=[Axisnetextr.ArrangementFloor]::new();$taskFloor.SourceId=$taskName;$taskFloor.Name=$taskName;$taskScheme.Floors.Add($taskFloor)
 foreach($taskWall in @($taskInput.Items|Where-Object Kind -eq '墙体')){$m=[Axisnetextr.ArrangementMember]::new();$m.Id=$taskWall.Id;$m.SourceIds.Add($taskWall.Id);$m.FloorId=$taskName;$m.Kind='wall';$m.Name=$taskWall.Label;$m.Coordinates=$taskWall.Coordinates;$m.Thickness=$taskWall.Thickness;$taskScheme.Members.Add($m)}
 $taskBefore=@{};foreach($m in $taskScheme.Members){$taskBefore[$m.Id]=[Axisnetextr.ArrangementEngine]::Geometry($taskScheme,$m)}
 $taskChanged=[Axisnetextr.ArrangementEngine]::ResolveWallJunctions($taskScheme)
 if($taskChanged -ne 0){throw ($taskName+' architectural recognition left unrepaired junctions')}
 foreach($m in $taskScheme.Members){$g=[Axisnetextr.ArrangementEngine]::Geometry($taskScheme,$m);$old=$taskBefore[$m.Id];$axis=if([Math]::Abs($old[2]-$old[0]) -gt [Math]::Abs($old[3]-$old[1])){0}else{1};if([Math]::Min($g[$axis],$g[$axis+2]) -gt [Math]::Min($old[$axis],$old[$axis+2])+1 -or [Math]::Max($g[$axis],$g[$axis+2]) -lt [Math]::Max($old[$axis],$old[$axis+2])-1){throw 'Junction correction shortened source wall'};if([Math]::Abs($g[1-$axis]-$old[1-$axis]) -gt 1){throw 'Junction correction moved wall sideways'}}
 if([Axisnetextr.ArrangementEngine]::ResolveWallJunctions($taskScheme) -ne 0){throw 'Real source junction correction is not idempotent'}
 foreach($taskOpening in @($taskInput.Items|Where-Object {$_.Kind -eq '门窗洞口' -and $_.ParentId})){$taskParent=$taskScheme.Members|Where-Object Id -eq $taskOpening.ParentId;if(-not $taskParent){throw 'Parent wall lost'};$g=[Axisnetextr.ArrangementEngine]::Geometry($taskScheme,$taskParent);$o=[Axisnetextr.ArchitecturalWorkflow]::Points($taskOpening.Coordinates);$axis=if([Math]::Abs($g[2]-$g[0]) -gt [Math]::Abs($g[3]-$g[1])){0}else{1};if([Math]::Min($o[$axis],$o[$axis+2]) -lt [Math]::Min($g[$axis],$g[$axis+2])-1 -or [Math]::Max($o[$axis],$o[$axis+2]) -gt [Math]::Max($g[$axis],$g[$axis+2])+1){throw 'Opening outside repaired wall'}}
 $taskReports+=[ordered]@{Floor=$taskName;Walls=$taskScheme.Members.Count;RemainingStructuralAdjustments=$taskChanged;ArchitecturalRepairedWalls=@($taskInput.Items|Where-Object {$_.Evidence -like '*建筑交接补齐*'}).Count;Idempotent=$true;OpeningParentsPreserved=$true;SourceSha256=$taskInput.SourceSha256}
}
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'jintang-topology\junction-regression.json'),($taskReports|ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($true))
$taskReports|ConvertTo-Json -Depth 5
