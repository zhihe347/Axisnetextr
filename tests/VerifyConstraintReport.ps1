param(
    [Parameter(Mandatory=$true)][string]$PluginPath,
    [string]$InfeasibleReportPath,
    [string]$PreflightReportPath,
    [string]$FeasibleReportPath,
    [string]$CoverageReportPath,
    [string]$AdaptiveProjectReportPath,
    [string]$AdaptiveProjectInputPath
)
$ErrorActionPreference='Stop'
$env:EASYBIM_TEST_PLUGIN_DLL=(Resolve-Path -LiteralPath $PluginPath).ProviderPath
$bootstrap=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'VerifyArrangementWorkbench.ps1'))
Invoke-Expression $bootstrap.Substring(0,$bootstrap.IndexOf('$taskProject='))
$method=[Axisnetextr.ConstraintOptimizationWorkbench].GetMethod(
    'DescribeCompleteReport',[Reflection.BindingFlags]'Static,NonPublic')

function CheckReport([string]$label,[Newtonsoft.Json.Linq.JObject]$report,[string[]]$expected){
    $text=[string]$method.Invoke($null,[object[]](,$report))
    foreach($part in $expected){
        if(-not $text.Contains($part)){throw "$label missing expected summary: $part"}
    }
    Write-Output "PASS $label"
}

$empty=[Newtonsoft.Json.Linq.JObject]::Parse(@'
{
  "execution":"completed",
  "result":{
    "operation":"ranked",
    "solver_control":{"cost_bounds":null},
    "result":{"status":"finite_domain_infeasible","best":null,"runs":[]}
  }
}
'@)
CheckReport 'Explicit null cost bounds and best' $empty @('暂无成本下界','当前有限分缝域内不存在')

$bounded=[Newtonsoft.Json.Linq.JObject]::Parse(@'
{
  "execution":"completed",
  "result":{
    "operation":"ranked",
    "solver_control":{"cost_bounds":{"lower_rmb":99,"best_feasible_rmb":null,"gap_rmb":null}},
    "result":{"status":"search_incomplete","best":null,"runs":[{"result":null}]}
  }
}
'@)
CheckReport 'Finite lower bound with no incumbent' $bounded @('成本下界 99','搜索未完成')

$preflight=[Newtonsoft.Json.Linq.JObject]::Parse(@'
{
  "execution":"completed",
  "result":{
    "operation":"ranked",
    "status":"engineering_inputs_pending",
    "comparison_scope":"slicing_cost_estimate",
    "result":null,
    "solver_control":null,
    "reports":{"comparison_cost":{"missing":["crane"]}}
  }
}
'@)
CheckReport 'Preflight before any solve report' $preflight @('项目参数预检','起重设备与吊装工况')

$coverage=[Newtonsoft.Json.Linq.JObject]::Parse(@'
{
  "execution":"completed",
  "result":{
    "operation":"ranked",
    "status":"model_input_incomplete",
    "preparation":{"issues":[{"element_id":"wall","node_id":"t-joint","unadapted_patterns":["T2"],
      "same_vertical_extent":false,"through_wall_elevation_mm":[-50,3500],"branch_wall_elevation_mm":[-50,3350]}]}
  }
}
'@)
CheckReport 'Unadapted node mode keeps its source explanation' $coverage @('模式覆盖不足','待核模式 T2','3350')

if($InfeasibleReportPath){
    $report=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Resolve-Path $InfeasibleReportPath).ProviderPath))
    CheckReport 'Archived infeasible project' $report @('暂无成本下界','当前有限分缝域内不存在','墙轴里程')
    if($report['result']['result']['wall_width_search']){
        CheckReport 'Infeasible width tiers' $report @('墙板宽度上限 3000 mm，无可行组合','墙板宽度上限 4200 mm，无可行组合','墙板宽度上限 4500 mm，无可行组合')
    }
}
if($PreflightReportPath){
    $report=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Resolve-Path $PreflightReportPath).ProviderPath))
    CheckReport 'Archived project preflight' $report @('项目参数预检','至少一台已填写实际工况的起重设备')
}
if($FeasibleReportPath){
    $report=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Resolve-Path $FeasibleReportPath).ProviderPath))
    CheckReport 'Archived feasible project' $report @('最低可行价','已求得完整选中组合')
}
if($CoverageReportPath){
    $report=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Resolve-Path $CoverageReportPath).ProviderPath))
    CheckReport 'Replayed project with incomplete mode coverage' $report @('已核对节点模式','模式覆盖不足','待核模式 T2','非模数','余尺板')
}
if($AdaptiveProjectReportPath -and $AdaptiveProjectInputPath){
    $report=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Resolve-Path $AdaptiveProjectReportPath).ProviderPath))
    $request=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Resolve-Path $AdaptiveProjectInputPath).ProviderPath))
    $adaptive=$report['result']['adaptive_wall_modulus']
    $geometry=$adaptive['geometry_result']
    if([Axisnetextr.ConstraintModelApplication]::CanApplyGeometryResult($geometry)){throw 'Trial bypassed writeback gate'}
    $preview=[Axisnetextr.ConstraintModelApplication].GetMethod('BuildAdaptivePreviewPlan',[Reflection.BindingFlags]'Static,NonPublic')
    $plan=$preview.Invoke($null,[object[]]($request['source'],$geometry))
    if($plan.Panels.Count -eq 0){throw 'Full-model trial did not produce panel geometry'}
    CheckReport 'Replayed adaptive project' $report @('全楼划分试排','洞口避缝试放宽','异高节点','对缝')
    Write-Output "PASS complete native preview with $($plan.Panels.Count) panels and writeback disabled"
    if($adaptive['pricing_review']){
        $flags=[Reflection.BindingFlags]'Static,NonPublic'
        $describePricing=[Axisnetextr.ConstraintOptimizationWorkbench].GetMethod('DescribeAdaptivePricing',$flags)
        $status=[string]$describePricing.Invoke($null,[object[]](,$adaptive))
        $details=[Axisnetextr.PlugIn_SlicingPanel].GetMethod('CreateCostDetailsWindow',$flags)
        $window=$details.Invoke($null,[object[]]('全楼划分试排',$adaptive['comparison_quote'],$null,'工程校核待核',$true,$status))
        if($null -eq $window -or $window.Content.Items[0].Header -ne '计价表与费用构成'){throw 'Trial pricing window replaced by text'}
        if($adaptive['comparison_quote'] -eq $null -and $status -notmatch '计价待核'){throw 'Unpriced trial must show why pricing is pending'}
        $window.Close()
        $panel=[Axisnetextr.PlugIn_SlicingPanel]::new($null)
        $row=[Axisnetextr.SlicingCandidatePreview]::new()
        $row.Name='全楼划分试排';$row.IntegerWorkflow=$true;$row.AdaptivePreview=$true;$row.PricingStatus=$status
        $row.Apply=[Action]{throw 'An archived permissive trial must never execute a writeback callback'}
        $grid=$panel.FindName('gridCostSchemes');$grid.ItemsSource=@($row);$grid.SelectedIndex=0
        $apply=$panel.FindName('btnApplyScheme')
        if($apply.IsEnabled -or $null -eq $apply.ToolTip -or -not [Windows.Controls.ToolTipService]::GetShowOnDisabled($apply)){
            throw 'Trial application gate must remain closed with a visible explanation'
        }
        $ordinary=[Axisnetextr.SlicingCandidatePreview]::new()
        $ordinary.Name='按已确认约束生成的几何划分';$ordinary.IntegerWorkflow=$true;$ordinary.GeometryOnlyApplication=$true
        $ordinary.Apply=[Action]{}
        $grid.ItemsSource=@($row,$ordinary);$grid.SelectedIndex=1
        if(-not $apply.IsEnabled){throw 'A compliant geometry-only application must remain available'}
        $panel.Close()
        Write-Output 'PASS archived trial prices remain viewable, and compliant geometry remains applicable'
    }
}
