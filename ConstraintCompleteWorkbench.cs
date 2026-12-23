using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed partial class ConstraintOptimizationWorkbench
    {
        private CancellationTokenSource completeCancellation;
        private readonly List<Button> completeButtons=new List<Button>();
        private readonly Button applyComplete=new Button{Content="应用选定划分",IsEnabled=false,Margin=new Thickness(4),Padding=new Thickness(12,6,12,6)};
        private JObject completeSource,completeSelected;
        private readonly DataGrid completeSolutions=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single};
        internal sealed class CompleteSolutionRow
        {
            public string Name{get;set;}public string Proof{get;set;}public string Engineering{get;set;}
            public double Cost{get;set;}public double TypeRatio{get;set;}public double SeamMm{get;set;}public int Panels{get;set;}
            public int TypeCount{get;set;}
            public JObject Candidate;
        }
        private bool IsWorking{get{return worker!=null||completeCancellation!=null;}}
        private void ResetCompleteResult(){completeSource=null;completeSelected=null;completeSolutions.ItemsSource=null;applyComplete.IsEnabled=false;foreach(var b in completeButtons)b.IsEnabled=false;}
        private void UpdateCompleteEnabled(){foreach(var b in completeButtons)b.IsEnabled=document!=null&&source!=null&&!IsWorking;completeSolutions.IsEnabled=source!=null&&!IsWorking;}
        private UIElement CompleteSolutionsView()
        {
            foreach(var column in new[]{new[]{"方案 / 目标","Name"},new[]{"实际成本 元","Cost"},new[]{"类型系数 Nt/Np","TypeRatio"},new[]{"接缝 mm","SeamMm"},new[]{"构件数","Panels"},new[]{"证明状态","Proof"},new[]{"工程状态","Engineering"}})
            {
                string property=column[1];var style=new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
                style.Setters.Add(new Setter(TextBlock.ToolTipProperty,new Binding(property)));
                var binding=new Binding(property);if(property=="Cost")binding.StringFormat="N2";else if(property=="TypeRatio")binding.StringFormat="0.0000";else if(property=="SeamMm")binding.StringFormat="N1";
                completeSolutions.Columns.Add(new DataGridTextColumn{Header=column[0],Binding=binding,ElementStyle=style,
                    MinWidth=property=="Proof"?220:property=="Name"?160:property=="Panels"?80:110,
                    Width=new DataGridLength(property=="Proof"?2:1,DataGridLengthUnitType.Star)});
            }
            var panel=new DockPanel();
            var note=new TextBlock{Text="比较实际三目标后选择方案。参考方案、权重比较和阈值网格各自保留证明状态；有限网格不代表完整Pareto前沿。应用前仍会核对当前模型及所选原生详图凭据。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
            DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
            var view=new Button{Content="查看所选方案的板体划分",Margin=new Thickness(8),HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,6,12,6)};
            view.Click+=(s,e)=>{if(completeSolutions.SelectedItem is CompleteSolutionRow)tabs.SelectedIndex=1;};DockPanel.SetDock(view,Dock.Bottom);panel.Children.Add(view);panel.Children.Add(completeSolutions);
            completeSolutions.SelectionChanged+=(s,e)=>SelectCompleteSolution();return panel;
        }
        internal static List<CompleteSolutionRow> CompleteSolutionRows(JObject solve,string operation)
        {
            var rows=new List<CompleteSolutionRow>();
            Action<string,JObject,bool> add=(name,result,pareto)=>{
                var best=result?["best"] as JObject;var metrics=best?["metrics"] as JArray;
                if(best==null||metrics==null||metrics.Count!=3||!(best["groups"] is JArray))return;
                rows.Add(new CompleteSolutionRow{Name=name,Cost=(double)metrics[0],TypeRatio=(double)metrics[1],SeamMm=(double)metrics[2],
                    TypeCount=(int?)best["engineering"]?["actual_type_count"]??0,
                    Panels=((JArray)best["groups"]).Sum(g=>(int)g["candidates"][0]["panel_count"]),Candidate=best,
                    Engineering=(string)best["engineering"]?["stage"]=="partition_comparison"?"划分通过，费用已估算":
                        (bool?)best["engineering"]?["feasible"]==true?"工程可行":"尚未完整可用",
                    Proof=pareto?"当前阈值下已证非支配点":(string)result["status"]=="finite_domain_optimal"?"本目标有限域最优已证明":(string)result["status"]=="finite_domain_gap_satisfied"?"已满足设定证明间隙的近似解":"有可行解，最优性未证"});
            };
            if(solve==null)return rows;
            if(operation=="ranked"||operation=="ga_ranked")
            {
                add((string)solve["status"]=="finite_domain_optimal"?"已证最优方案":operation=="ga_ranked"?"遗传算法最优可行":"当前最低可行",solve,false);
                var selections=new HashSet<string>(StringComparer.Ordinal);
                if((solve["best"] as JObject)?["selected"] is JArray best)selections.Add(best.ToString(Newtonsoft.Json.Formatting.None));
                foreach(var candidate in RankedAlternatives(solve))
                {
                    if((bool?)candidate["engineering"]?["feasible"]!=true||!(candidate["selected"] is JArray selected)||
                        !selections.Add(selected.ToString(Newtonsoft.Json.Formatting.None)))continue;
                    add($"备选方案 {rows.Count}",new JObject{["best"]=candidate},false);
                    if(rows.Count==5)break;
                }
            }
            else if(operation=="weighted")add("三目标加权",solve,false);
            else if(operation=="references"||operation=="sensitivity")
                foreach(JObject run in solve["runs"] as JArray??new JArray())
                {
                    string key=(string)run["objective"];
                    string name=operation=="sensitivity"?(string)run["name"]+" "+run["weights"]?.ToString(Newtonsoft.Json.Formatting.None):key=="cost"?"成本单目标":key=="type_ratio"?"类型系数单目标":"接缝单目标";
                    add(name,run["result"] as JObject,false);
                }
            else if(operation=="pareto")
            {
                add("成本参考（阈值筛选前）",solve["priority_result"] as JObject,false);
                foreach(JObject run in solve["runs"] as JArray??new JArray())
                {
                    var chain=run["lexicographic_chain"] as JArray;
                    if(chain==null||chain.Count==0)continue;
                    // A later lexicographic stage may stop before finding an
                    // incumbent. Keep the latest earlier feasible selection,
                    // but never promote it to a certified Pareto point.
                    var result=chain.OfType<JObject>().LastOrDefault(r=>r["best"] is JObject);
                    if(result==null)continue;
                    bool certified=(bool?)run["certified_nondominated"]==true&&chain.Count==3&&ReferenceEquals(result,chain.Last)
                        &&chain.All(r=>(string)r["status"]=="finite_domain_optimal"&&r["best"] is JObject);
                    add("阈值 "+run["epsilon_pair"].ToString(Newtonsoft.Json.Formatting.None),result,certified);
                    if(!certified&&rows.Count>0&&ReferenceEquals(rows.Last().Candidate,result["best"]))
                        rows.Last().Proof="阈值内阶段可行解，非支配性未证明";
                }
            }
            return rows;
        }
        internal static IEnumerable<JObject> RankedAlternatives(JObject solve)
        {
            if(solve["alternatives"] is JArray alternatives)return alternatives.OfType<JObject>();
            return solve.SelectTokens("runs[*].result.pareto[*]").OfType<JObject>()
                .Where(candidate=>candidate["metrics"] is JArray metrics&&metrics.Count==3)
                .OrderBy(candidate=>(double)candidate["metrics"][0])
                .ThenBy(candidate=>(int?)candidate["engineering"]?["actual_type_count"])
                .ThenBy(candidate=>(double)candidate["metrics"][2]);
        }
        private void SelectCompleteSolution()
        {
            completeSelected=null;applyComplete.IsEnabled=false;
            var row=completeSolutions.SelectedItem as CompleteSolutionRow;
            if(row==null||completeSource==null||source==null||IsWorking)return;
            ShowCompleteCandidate(row.Candidate);completeSelected=row.Candidate;
            var detail=row.Candidate["engineering"]?["reports"]?["native_connections"];
            applyComplete.IsEnabled=document!=null&&(bool?)row.Candidate["engineering"]?["feasible"]==true&&(bool?)detail?["actual_geometry_inventory_complete"]==true
                &&(bool?)detail?["actual_operation_space_verified"]==true&&(bool?)detail?["finished_concrete_stock_nonoverlap_verified"]==true&&(bool?)detail?["steel_finished_concrete_nonoverlap_verified"]==true;
            status.Text="已选择“"+row.Name+"”：成本 "+row.Cost+" 元，Nt/Np="+row.TypeRatio+"，接缝 "+row.SeamMm+" mm。"+row.Proof+"。";
        }
        private void AddCompleteActions(Panel actions)
        {
            foreach(var item in new[]{Tuple.Create("单目标参考方案","references"),Tuple.Create("三目标完整求解","weighted"),Tuple.Create("权重敏感性比较","sensitivity"),Tuple.Create("Pareto阈值比较","pareto")})
            {
                string operation=item.Item2;var button=new Button{Content=item.Item1,IsEnabled=false,Margin=new Thickness(4),Padding=new Thickness(12,6,12,6)};
                button.Click+=async(s,e)=>await RunComplete(operation);completeButtons.Add(button);actions.Children.Add(button);
            }
            applyComplete.Click+=(s,e)=>ApplyCompleteSelection();actions.Children.Add(applyComplete);
        }
        private async Task RunComplete(string operation)
        {
            if(IsWorking||document==null)return;
            RefreshModel();if(source==null)return;
            try
            {
                var captured=CompleteConstraintSourceCapture.Capture(document,true,profile);
                try{CompleteSupportContext.RestoreAndStore(captured,Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\complete-support-context")),profile.WallSlabInstallationGapMm,profile);}
                catch(Exception error) when(error is IOException||error is UnauthorizedAccessException||error is Newtonsoft.Json.JsonException)
                {captured["complete_support_context_cache_note"]=error.Message;}
                completeSource=captured;completeSelected=null;applyComplete.IsEnabled=false;applyModel.IsEnabled=false;
                bool developmentServices;
                string completeServices=CompleteConstraintRunner.ResolveServices(serviceRoot,out developmentServices);
                string python=CompleteConstraintRunner.FindPython(completeServices,developmentServices);
                var settings=new JObject{["coordinate_tolerance_mm"]=.000001,["area_tolerance_mm2"]=.000001};
                var parameters=CompleteProjectAdapter.Build(profile);
                completeCancellation=new CancellationTokenSource();run.IsEnabled=false;cancel.IsEnabled=true;UpdateCompleteEnabled();
                status.Text="正在进行完整路径域划分、连接原生校核与工程求解；缺失数据保持待核，不作为无解。";
                var gateway=CompleteNativeDetailGateway.CreateBackgroundGateway(document,captured,true,Dispatcher);
                var report=await CompleteConstraintRunner.RunWithBackgroundGatewayAsync(python,completeServices,Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\complete-constraint-workbench")),
                    captured,settings,parameters,operation,null,gateway,completeCancellation.Token,
                    text=>{status.Text=text;});
                lastReport=report;output.Text=DescribeCompleteReport(report);tabs.SelectedIndex=2;
                if((string)report["execution"]!="completed"){status.Text="完整计算未完成："+(string)report["error"];return;}
                var result=report["result"] as JObject;var solve=result?["result"] as JObject;
                var best=solve?["best"] as JObject;
                var alternatives=CompleteSolutionRows(solve,operation);completeSolutions.ItemsSource=alternatives;
                if(operation=="weighted"&&alternatives.Count==1)completeSolutions.SelectedIndex=0;
                else if(alternatives.Count>0){tabs.SelectedIndex=3;status.Text="已有 "+alternatives.Count+" 项方案可比较，请明确选择后查看划分或应用。";return;}
                status.Text=solve==null?"完整求解输入尚有待填写项目，详见报告。":(string)solve["status"]=="finite_domain_optimal"?
                    "完整工程组合已求得；可查看选中方案及连接校核报告，再应用到模型。":
                    (string)solve["status"]=="finite_domain_gap_satisfied"?"已达到设定证明间隙，得到完整工程可行的近似方案，可查看及应用。":
                    best!=null&&(bool?)best["engineering"]?["feasible"]==true?"已有完整可行方案，可查看及应用；最优性尚未证明，详见报告。":
                    "完整流程尚有待核数据或搜索未完成，详见报告；未修改模型。";
            }
            catch(OperationCanceledException){status.Text="完整计算已停止，工作进程已结束；未修改模型。";}
            catch(Exception error){status.Text="完整求解未完成："+error.Message;output.Text=error.ToString();tabs.SelectedIndex=2;}
            finally{completeCancellation?.Dispose();completeCancellation=null;cancel.IsEnabled=false;run.IsEnabled=source!=null;UpdateCompleteEnabled();if(completeSolutions.SelectedItem!=null)SelectCompleteSolution();}
        }
        private void ShowCompleteCandidate(JObject best)
        {
            var rows=new List<CandidateRow>();
            foreach(JObject group in (JArray)best["groups"])
            {
                var c=(JObject)group["candidates"][0];
                rows.Add(new CandidateRow{Region=(string)group["group_id"],Id=(string)c["candidate_id"],Panels=(int)c["panel_count"],
                    Exceptions=(int)c["modulus_exception_count"],SeamMm=(double)c["seam_total_length"],Data=c});
            }
            candidates.ItemsSource=rows;if(rows.Count>0)candidates.SelectedIndex=0;
        }
        internal static string DescribeGeometryIssues(JObject geometry)
        {
            var text=new StringBuilder();
            var search=geometry["search"] as JObject;
            AppendWallWidthSearch(text,search);
            var modulus=geometry["wall_modulus_fallback"] as JObject;
            if(modulus!=null)text.AppendLine(DescribeWallModulusFallback(modulus));
            var slabModulus=geometry["slab_modulus_fallback"] as JObject;
            if(slabModulus!=null)text.AppendLine(DescribeSlabModulusFallback(slabModulus));
            var limit=(double?)(search?["through_node_end_clearance_rule"] as JObject)?["minimum_exclusive_mm"];
            if(limit.HasValue)
                text.AppendLine($"T 形和十字形节点的贯通墙板沿墙轴线量至实际板端，各贯通侧须大于 {limit.Value:0.##} mm。");
            var transitions=geometry["wall_construction_transitions"] as JArray;
            if(transitions?.Count>0)text.AppendLine($"已读取 {transitions.Count} 面外墙的屋面与层间构造分界。");
            var coverage=(search?["node_mode_coverage"] as JArray??new JArray()).OfType<JObject>().ToList();
            if(coverage.Count>0)
            {
                var counts=string.Join("，",coverage.GroupBy(n=>(string)n["node_type"]).Select(g=>$"{g.Key} 形 {g.Count()} 处"));
                text.AppendLine("本次已核对节点模式："+counts+"。逐节点尝试记录及仍有完整墙路径的模式见导出报告。");
            }
            var issues=(geometry["issues"] as JArray??new JArray()).OfType<JObject>();
            if(issues.Any(issue=>(issue["unadapted_patterns"] as JArray)?.Count>0))
                text.AppendLine("当前节点模式覆盖不足，以下节点需核对现有做法与墙体标高。");
            foreach(var issue in issues)
            {
                string wall=(string)issue["element_id"]??"";
                string floor=(string)issue["floor_name"];
                string location=string.IsNullOrWhiteSpace(floor)?wall:$"{floor} / {wall}";
                var clearances=issue["through_node_clearance_rejections"] as JArray??new JArray();
                var openings=issue["continuous_opening_conflicts"] as JArray??new JArray();
                var unadapted=issue["unadapted_patterns"] as JArray;
                string reason=(string)issue["reason"];
                if((string)issue["field"] is string field)
                {
                    text.AppendLine($"{location} 的字段 {field} 待确认。{issue["message"]}");
                    continue;
                }
                if(reason=="wall_construction_requires_review")
                {
                    var axis=issue["axis_endpoints_xy_mm"] as JArray;
                    string endpoints=axis?.Count==2?$"，轴线 ({(double)axis[0][0]:0.##}, {(double)axis[0][1]:0.##}) 至 ({(double)axis[1][0]:0.##}, {(double)axis[1][1]:0.##}) mm":"";
                    text.AppendLine($"墙顶构造待核。{location}{endpoints}。{issue["message"]}");
                    continue;
                }
                if(unadapted?.Count>0)
                {
                    string nodeLocation=issue["center_xy_mm"] is JArray point?"，轴线交点 "+TrialPoint(point):"";
                    text.AppendLine($"{location} 的节点 {issue["node_id"]}{nodeLocation}，待核模式 {string.Join("、",unadapted.Values<string>())}。");
                    if((bool?)issue["same_vertical_extent"]==false&&issue["through_wall_elevation_mm"] is JArray through&&
                        issue["branch_wall_elevation_mm"] is JArray branch&&through.Count==2&&branch.Count==2)
                        text.AppendLine($"横墙标高 {through[0]} 至 {through[1]} mm，支墙标高 {branch[0]} 至 {branch[1]} mm。");
                    continue;
                }
                if(reason=="source_node_decomposition_unavailable")
                {
                    text.AppendLine($"{location} 的 {issue["node_type"]} 形节点无法从当前源几何分解。节点模式尚未完整校核。");
                    continue;
                }
                if(issue["axis_endpoints_xy_mm"] is JArray wallAxis&&wallAxis.Count==2)
                    location+=$"，轴线 {TrialPoint(wallAxis[0])} 至 {TrialPoint(wallAxis[1])}";
                var failures=issue["layout_rejection_counts"] as JObject;
                var remainder=(issue["wall_modulus_rejections"] as JArray)?.OfType<JObject>()
                    .OrderBy(row=>(int?)row["minimum_remainder_panels"]).FirstOrDefault();
                if(remainder!=null)
                {
                    var lengths=((JArray)remainder["off_module_pieces"]).Select(piece=>$"{(double)piece["length_mm"]:0.##} mm");
                    text.AppendLine($"{location} 有节点组合分成 {string.Join("、",lengths)} 的非模数墙段，至少需要 {remainder["minimum_remainder_panels"]} 块余尺板，允许 {remainder["allowed_remainder_panels"]} 块。");
                }
                else if((int?)failures?["separate_node_pieces_require_multiple_wall_modulus_exceptions"] is int count&&count>0)
                    text.AppendLine($"{location} 有 {count} 种节点组合因非模数墙段超过余尺板上限。");
                if(clearances.Count==0&&openings.Count==0)
                {
                    if(reason=="wall_path_waits_for_node_elevation_review")
                        text.AppendLine($"墙组 {location} 的划分路径依赖待核的异高节点做法。");
                    else text.AppendLine(reason=="no_compact_geometry_path"?$"墙组 {location} 无可用划分路径。":$"{location}  {reason}");
                    continue;
                }
                text.AppendLine($"墙组 {location} 无可用划分路径。");
                foreach(var opening in openings.Take(4))
                {
                    var interval=opening["opening_mm"] as JArray;
                    if(interval==null||interval.Count<3)continue;
                    text.AppendLine($"洞口位于墙轴 {((double)interval[0]):0.##}–{((double)interval[2]):0.##} mm。按洞口避缝要求，所在板至少需要 {((double?)opening["minimum_host_panel_width_mm"]):0.##} mm，板宽上限为 {((double?)opening["maximum_panel_width_mm"]):0.##} mm。");
                }
                foreach(var clearance in clearances.Take(4))
                {
                    var distances=clearance["end_clearances_mm"] as JObject;
                    if(distances==null)continue;
                    string measured=string.Join("，",distances.Properties().Select(side=>$"{(side.Name=="toward_start"?"起点侧":"终点侧")} {((double)side.Value):0.###} mm"));
                    string extent=(string)clearance["evidence"]=="maximum_nominal_core_owner_extent"?"最大可达端距":"候选实际板端距";
                    string station=(double?)clearance["center_station_mm"] is double position?$"，墙轴里程 {position:0.##} mm":"";
                    var interval=clearance["panel_interval_mm"] as JArray;
                    bool outside=(bool?)clearance["covers_node_center"]==false||
                        (interval?.Count==2&&(double?)clearance["center_station_mm"] is double center&&
                        (center<(double)interval[0]-1e-6||center>(double)interval[1]+1e-6));
                    string detail=outside?$"候选板区间 {interval?[0]:0.##} 至 {interval?[1]:0.##} mm，未覆盖节点中心":
                        $"{extent}不足，{measured}";
                    text.AppendLine($"节点 {clearance["node_id"]}（{clearance["pattern_id"]}{station}）{detail}。");
                }
                if(clearances.Count>4||openings.Count>4)text.AppendLine("其余冲突见导出的计算报告。");
            }
            return text.ToString();
        }
        internal static string DescribeAdaptiveWallModulus(JObject adaptive)
        {
            if(adaptive==null)return "";
            if((string)adaptive["rule"]=="localized_partition_trial")return DescribeAdaptivePartition(adaptive);
            switch((string)adaptive["status"])
            {
                case "preview_available":break;
                case "no_alternative":return "已自动试算每面连续墙最多 2 块余尺板，仍没有完整备选方案。";
                case "search_incomplete":return "余尺板放宽试算未完成。";
                case "model_input_incomplete":return "余尺板放宽试算仍需核对模型数据。";
                case "preview_failed":return "余尺板放宽试算失败。"+(string)adaptive["reason"];
                default:return "";
            }
            var lines=new StringBuilder();
            var walls=(JArray)adaptive["wall_relaxations"];
            lines.AppendLine($"已生成余尺板放宽备选。实际放宽 {walls.Count} 面连续墙，待完整工程校核。");
            foreach(JObject wall in walls)
            {
                lines.AppendLine($"楼层 {wall["floor_name"]}，源墙 {string.Join("、",((JArray)wall["source_ids"]).Values<string>())}，余尺板上限由 1 块试调为 2 块。");
                foreach(JObject panel in (JArray)wall["panels"])
                {
                    var axis=(JArray)panel["axis_segment_xy_mm"];
                    lines.AppendLine($"  名义宽 {(double)panel["nominal_width_mm"]:0.##} mm，轴线 ({(double)axis[0][0]:0.##}, {(double)axis[0][1]:0.##}) 至 ({(double)axis[1][0]:0.##}, {(double)axis[1][1]:0.##}) mm。");
                }
            }
            return lines.ToString();
        }

        private static string DescribeAdaptivePartition(JObject adaptive)
        {
            switch((string)adaptive["status"])
            {
                case "preview_available":break;
                case "no_alternative":return "已自动试排，本轮仍未得到覆盖全楼的方案。";
                case "search_incomplete":return "自动试排未完成。";
                case "preview_failed":return "自动试排失败。"+(string)adaptive["reason"];
                default:return "";
            }
            var lines=new StringBuilder();
            lines.AppendLine("已生成全楼划分试排，可在方案比较中查看。待完成工程校核。");
            if((int?)adaptive["through_junction_count"] is int throughCount)
                lines.AppendLine(throughCount==0?"本次试排的 T 形和十字形节点均采用非贯通板。":$"本次试排采用了 {throughCount} 处贯通节点。");
            foreach(JObject opening in adaptive["opening_relaxations"] as JArray??new JArray())
                lines.AppendLine($"洞口避缝试放宽，轴线分缝点 {TrialPoint(opening["seam_xy_mm"])}，实际净距 {(double)opening["actual_clearance_mm"]:0.##} mm，原要求 400 mm，试算下限 {opening["trial_clearance_mm"]} mm。");
            foreach(JObject node in adaptive["node_end_relaxations"] as JArray??new JArray())
            {
                var distances=(JObject)node["end_clearances_mm"];
                double minimum=distances.Properties().Min(p=>(double)p.Value);
                lines.AppendLine($"节点 {node["pattern_id"]} {TrialPoint(node["node_xy_mm"])} 端距试放宽，实际最小端距 {minimum:0.##} mm，原要求大于 1000 mm，试算要求大于 {node["trial_minimum_exclusive_mm"]} mm。");
            }
            foreach(JObject node in adaptive["conditional_node_choices"] as JArray??new JArray())
                lines.AppendLine($"异高节点 {TrialPoint(node["node_xy_mm"])} 试用 {node["pattern_id"]}，待核实三维构造。");
            foreach(JObject wall in adaptive["wall_relaxations"] as JArray??new JArray())
                lines.AppendLine($"楼层 {wall["floor_name"]}，连续墙 {string.Join("、",((JArray)wall["source_ids"]).Values<string>())}，实际使用 {wall["actual_exception_count"]} 块余尺板，原上限 1 块。");
            var alignment=adaptive["interfloor_review"] as JObject;
            var conflicts=alignment?["conflicts"] as JArray??new JArray();
            if(conflicts.Count>0)
            {
                lines.AppendLine($"{conflicts.Count} 组上下层墙未通过对缝校核，本方案仅供预览。");
                foreach(JObject conflict in conflicts)
                    lines.AppendLine($"墙组 {conflict["stack_id"]}，上层未对齐分缝 {string.Join("、",((JArray)conflict["unmatched_upper"]).Select(TrialPoint))}。");
            }
            else if((bool?)alignment?["feasible"]==true)lines.AppendLine("上下层对缝校核通过。");
            else lines.AppendLine("上下层对缝仍有待核项，见导出报告。");
            return lines.ToString();
        }

        private static string TrialPoint(JToken token)
        {
            var xy=token as JArray;
            return xy!=null&&xy.Count==2?$"({(double)xy[0]:0.##}, {(double)xy[1]:0.##}) mm":"坐标见导出报告";
        }

        internal static string DescribeAdaptivePricing(JObject adaptive)
        {
            var review=adaptive["pricing_review"] as JObject;
            if((string)review?["state"]=="comparable")
                return "已按项目报价表估算。试排所用的放宽条件与异高节点构造仍待确认。";
            var pending=(review?["missing"] as JArray??new JArray()).OfType<JObject>().ToList();
            var conflicts=(review?["conflicts"] as JArray??new JArray()).OfType<JObject>().ToList();
            var elevation=pending.Select(row=>row["details"] as JObject)
                .Where(detail=>(string)detail?["status"]=="source_slab_wall_top_elevation_detail_required").ToList();
            const string horizontalHoleRule="bare_J_hole_entry_outside_actual_wall_material";
            int horizontalHoles=pending.Count(row=>(string)row["details"]?["details"]?["rule"]==horizontalHoleRule)
                +conflicts.Count(row=>(string)row["evidence"]?["details"]?["rule"]==horizontalHoleRule);
            string holeMessage=horizontalHoles==0?"":$"{horizontalHoles} 段墙—墙水平缝的直板孔位超出墙体实体。位置见导出报告。";
            if(elevation.Count>0)
            {
                var levels=elevation.Select(item=>$"墙顶 {(double)item["wall_top_mm"]:0.##} mm、板顶 {(double)item["slab_top_mm"]:0.##} mm").Distinct();
                return $"计价待核。{elevation.Count} 段墙板与楼板的组合缺少适用的连接做法。"+
                    string.Join("；",levels)+"。"+holeMessage+"连接钢板和螺栓的用量尚不能确定。";
            }
            if((string)review?["stage"]=="engineering_time_budget")return "计价待核。试排的连接与计价校核已达到计算时间上限。";
            if(horizontalHoles>0)return "计价待核。"+holeMessage;
            if(conflicts.Count>0)return "计价待核。试排仍有工程校核冲突，位置和规则见导出报告。";
            return "计价待核。试排的连接用量或计价条件尚未确认，见工程校核与计算记录。";
        }

        private static void AppendWallWidthSearch(StringBuilder text,JObject solve)
        {
            foreach(var attempt in (solve?["wall_width_search"] as JArray??new JArray()).OfType<JObject>())
            {
                string state=(string)attempt["status"];
                string outcome=state=="infeasible"||state=="finite_domain_infeasible"?"无可行组合":
                    state=="feasible"||state=="finite_domain_optimal"||state=="feasible_search_incomplete"?"已有可行组合":"搜索未完成";
                text.AppendLine($"墙板宽度上限 {attempt["limit_mm"]} mm，{outcome}。");
            }
        }

        internal static string DescribeWallModulusFallback(JObject modulus)
            =>modulus==null?"":$"原墙板模数规则无可行组合。本方案在 {((JArray)modulus["affected_walls"]).Count} 面连续墙增加 {modulus["extra_panel_count"]} 块余尺板，单面最多使用 {modulus["maximum_per_wall"]} 块。";

        internal static string DescribeSlabModulusFallback(JObject modulus)
            =>modulus==null?"":$"原楼板模数规则无可行组合。本方案在 {((JArray)modulus["affected_slabs"]).Count} 块源楼板增加 {modulus["extra_panel_count"]} 块余尺板，单板最多使用 {modulus["maximum_per_slab"]} 块。";

        private static string ComparisonInputLabel(string key)
        {
            switch(key)
            {
                case "crane":case "actual_crane_resources":return "起重设备与吊装工况";
                case "truck":case "actual_truck_resources":return "运输车辆及装载条件";
                case "density_ton_m3":return "材料密度（t/m³）";
                case "actual_lifting_task_parameters":return "吊装半径与高度";
                default:return key;
            }
        }
        internal static string DescribeCompleteReport(JObject report)
        {
            var text=new StringBuilder();text.AppendLine("完整流程计算报告");
            text.AppendLine("本次计算未自动写回模型。完整数据仍保存在可导出的计算报告中。");
            if((string)report["execution"]!="completed"){text.AppendLine("计算未完成："+report["error"]);return text.ToString();}
            var result=report["result"] as JObject;
            string adaptive=DescribeAdaptiveWallModulus(result?["adaptive_wall_modulus"] as JObject);
            if(!string.IsNullOrEmpty(adaptive))text.AppendLine(adaptive);
            if(result?["adaptive_wall_modulus"] is JObject trial&&(string)trial["status"]=="preview_available")
                text.AppendLine(DescribeAdaptivePricing(trial));
            var controls=result?["solver_control"] as JObject;
            var preparation=result?["preparation"] as JObject;
            var solve=result?["result"] as JObject;
            if(result?["wall_modulus_search"] is JObject fallback)
            {
                AppendWallWidthSearch(text,new JObject{["wall_width_search"]=fallback["strict_wall_width_search"]?.DeepClone()});
                int maxSlab=(int?)fallback["maximum_per_slab_in_search"]??1;
                text.AppendLine(maxSlab>1?"原 300 mm 模数条件无可行组合，已进入墙板与楼板余尺板放宽阶段。":"原墙板模数条件无可行组合，进入墙板余尺板放宽阶段。");
            }
            string operation=(string)result?["operation"];
            string resultStatus=(string)result?["status"];
            if(operation=="weight_grid")
            {
                if(result["selected_weights_pct"] is JArray weights)
                    text.AppendLine("成本／板型／竖缝权重 "+string.Join(" / ",weights.Select(value=>value+"%"))+"。");
                string heightCheck=(string)result["junction_height_check"];
                if(heightCheck=="required"||heightCheck=="waived_for_this_run")
                    text.AppendLine(heightCheck=="required"?"本轮启用节点高差校核。":"本轮免查节点高差。");
                if(resultStatus=="weight_grid_candidate_paths_unavailable")
                    text.AppendLine("部分墙组在本轮规则下没有可用路径，尚未进入加权选解。具体墙段与节点见下文。");
            }
            if(resultStatus=="constraint_conflict")
                foreach(var opening in (result["conflicts"] as JArray??new JArray()).OfType<JObject>())
                    text.AppendLine(PlugIn_SlicingPanel.DescribeOpeningWidthConflict(opening));
            if(resultStatus=="search_interrupted")text.AppendLine("搜索已停止。已保存此前生成的可用方案。");
            if(resultStatus=="search_incomplete")text.AppendLine("搜索尚未完成。"+result["reason"]);
            bool comparison=((string)result?["comparison_scope"]??(string)preparation?["comparison_scope"])=="slicing_cost_estimate";
            bool projectTable=((string)result?["comparison_price_basis"]??(string)preparation?["comparison_price_basis"])=="project_cost_table";
            if(operation=="ranked"||operation=="ga_ranked")
            {
                bool wallRatio=(solve?["objective_priority"] as JArray)?.Values<string>().Contains("wall_post_connection_type_ratio")==true;
                if(wallRatio)text.AppendLine("线性整数规划先比较总成本，再比较墙板连接后类型数 ÷ 墙板块数，最后比较墙板竖缝总长度。");
                else text.AppendLine(projectTable?"按报价表含税总额、连接后类型数、墙板竖缝总长度分级优化。车型与吊车用于资源初核。":
                    comparison?"按综合估算费用、连接后类型数、墙板竖缝总长度分级优化。吊装按已有设备工况估算。":
                    "按总成本、连接后类型数、墙板竖缝总长度分级优化。");
                text.AppendLine("拐角缝 5 mm，普通墙板竖缝 10 mm，楼板拼缝 10 mm，沿宽度方向与墙相邻的楼板外边留 5 mm。");
                if((bool?)solve?["non_through_junctions_only"]==true)
                    text.AppendLine("本轮排序范围为 T 形和十字形节点均采用非贯通板的方案。");
                AppendWallWidthSearch(text,solve);
                if((int?)(solve?["best"] as JObject)?["through_junction_count"] is int throughCount)
                    text.AppendLine($"当前最佳方案采用贯通节点 {throughCount} 处。整体指标相同时优先采用非贯通墙板。");
                if((string)(solve?["topology_preference"] as JObject)?["status"]=="search_incomplete")
                    text.AppendLine("同等整体指标下的非贯通优先比较尚未完成。");
                if(operation=="ga_ranked"&&solve?["ga_stats"] is JObject ga)
                    text.AppendLine($"遗传算法搜索：第 {ga["generations_completed"]}/{ga["max_generations"]} 代，工程评价 {ga["engineering_calls"]} 次（缓存命中 {ga["cache_hits"]} 次，H1 预拦截 {ga["prescreen_h1_rejected"]} 次），可行 {ga["feasible_count"]} 次，耗时 {ga["elapsed_seconds"]} s。");
                else
                {
                    var proven=solve?["proven_levels"] as JArray;
                    if(proven!=null)text.AppendLine($"已证明最优的目标层级为 {proven.Count}/3。");
                }
            }
            if(resultStatus=="engineering_inputs_pending")
            {
                text.AppendLine("项目参数预检    尚缺以下条件");
                var inputs=result["reports"] as JObject;
                foreach(var item in inputs?["model_capture"]?["missing"] as JArray??new JArray())
                    text.AppendLine($"待补字段 {item["field"]}。{item["message"]}");
                int slabs=((JArray)inputs?["physical_interfaces"]?["missing"])?.Count??0;
                if(slabs>0)text.AppendLine("当前模型未带出 "+slabs+" 块楼板的实际搭接界面。请核对模型来源及已有墙板搭接构造，楼板编号见导出报告。");
                foreach(var table in inputs?["production"]?["missing"] as JArray??new JArray())
                    text.AppendLine("补充"+((string)table["category"]=="wall"?"墙板":"楼板")+"可用模台。");
                if(inputs?["transport"]!=null)text.AppendLine("运输缺少可用于完整校核的实际车辆或已核定装载方案。");
                var lifting=inputs?["lifting"]?["missing"] as JArray??new JArray();
                if(lifting.Any(t=>(string)t=="actual_crane_resources"))text.AppendLine("吊装缺少可用起重设备及性能资料。");
                if(lifting.Any(t=>(string)t=="actual_lifting_task_parameters"))text.AppendLine("吊装缺少实际工况参数。");
                if(inputs?["cost"]!=null)text.AppendLine("成本目标缺少计价范围或报价依据，具体类别见导出报告。");
                foreach(var item in inputs?["comparison_cost"]?["missing"] as JArray??new JArray())
                    text.AppendLine("待补充 "+ComparisonInputLabel((string)item)+"。");
                if(comparison)return text.ToString();
            }
            if(comparison)
            {
                var issues=report.SelectTokens("$..comparison_cost.options[*]").OfType<JObject>()
                    .SelectMany(r=>(r["Issues"] as JArray??new JArray()).Select(v=>(string)v)
                        .Concat(new[]{(string)r["Resources"]?["Issue"]}))
                    .Concat(report.SelectTokens("$..comparison_cost.reason").Select(v=>(string)v))
                    .Concat(resultStatus=="engineering_inputs_pending"?Enumerable.Empty<string>():
                        report.SelectTokens("$..comparison_cost.missing[*]").Select(v=>"待补充 "+ComparisonInputLabel((string)v)+"。"))
                    .Where(v=>!string.IsNullOrWhiteSpace(v)&&v!="方案尚未通过运输与吊装资源检查。").Distinct().Take(8);
                foreach(string issue in issues)text.AppendLine(issue);
            }
            if(controls!=null)text.AppendLine("本次工程反馈轮次："+controls["feedback_iterations_used"]+"；停止控制："+controls["configured"]?.ToString(Newtonsoft.Json.Formatting.None));
            var counts=preparation?["counts"] as JObject;
            if(counts?["complete_region_path_total"]!=null)text.AppendLine("完整区域候选路径总数："+counts["complete_region_path_total"]+"；区域数："+counts["groups"]+"。候选由路径图完整保存，显示行数不代表候选总数。");
            if(preparation!=null)text.Append(DescribeGeometryIssues(preparation));
            foreach(var reason in report.SelectTokens("$..blocking.stage").Select(t=>(string)t).Distinct())
            {
                if(reason=="feedback_iteration_limit")text.AppendLine("已达到设定反馈轮次上限，搜索未完成；已有可行方案保留。未因停止计算而放宽楼板模数。");
                else if(reason=="time_budget")text.AppendLine("已达到设定求解时限，搜索未完成；已有可行方案保留。");
                else if(reason=="master_domain_preparation_incomplete")text.AppendLine("求解模型准备未完成，可能已达到设定的总时限；已有可行方案保留，不能据此判定无解。");
            }
            if(report.SelectTokens("$..reason").Any(t=>(string)t=="master_domain_preparation_incomplete"))text.AppendLine("求解模型准备未完成，可能已达到设定的总时限；不能据此判定无解。");
            foreach(var deferred in report.SelectTokens("$..blocking").OfType<JObject>().Where(b=>(string)b["stage"]=="engineering_data_or_search_incomplete"&&(int?)b["deferred_count"]>0))
                text.AppendLine("有 "+deferred["deferred_count"]+" 个候选因数据或校核未完成而暂缓；程序已继续搜索，未将其判为不可行。存在可能影响结果的待核项时不宣称最优。");
            var names=new Dictionary<string,string>{{"interfloor","上下层分缝集合协调"},{"supports","实际分段支承与安装预留"},{"production","模台尺寸、净距和二维排布"},{"physical_interfaces","实际接缝与支承关系"},{"native_connections","连接模板与原生实体校核"},{"wall_slab_coordination","墙板—楼板错缝"},{"net_quantities","原生净量、综合密度与随板附件重量"},{"transport","实际运输资源、装载与许可"},{"lifting","起重性能、吊点与局部校核"},{"cost","有来源的费用明细、计价范围与标定"}};
            names["physical_support_bearing"]="实际支承段搁置长度与安装预留";
            var pending=report.SelectTokens("$..pending_modules[*]").Select(t=>(string)t).Distinct().ToList();
            foreach(string key in pending)text.AppendLine("待补/待核："+(names.ContainsKey(key)?names[key]:key));
            var missing=report.SelectTokens("$..missing").ToList();
            if(missing.Any(t=>t.ToString().Contains("same_floor_wall_vertical_extent_requires_correspondence_review")))text.AppendLine("部分同层墙体的实际高度范围不一致，上下层对应关系需要核对；相关墙组和楼层编号见导出报告，不能据此判定分缝冲突。");
            if(missing.Any(t=>t.ToString().Contains("provided_point_reactions_conflict_with_unique_static_analysis")))text.AppendLine("部分已填吊点反力与所选吊索几何计算结果不一致，需核对反力工况、位置和动力系数；构件及吊点编号见导出报告。");
            if(missing.Any(t=>t.ToString().Contains("source_auxiliary_support_classification")))text.AppendLine("部分楼板其他方向的墙体接触尚未确认是否为辅助支承；请结合工程依据核对，详细楼板及边缘编号见导出报告。");
            if(missing.Any(t=>t.ToString().Contains("actual_support_interval")||t.ToString().Contains("\"effective_interval_mm\"")))text.AppendLine("部分楼板支承区间缺失或无效；详细楼板、支承墙及边缘编号见导出报告，不能据此判定方案无解。");
            if(missing.Any(t=>t.ToString().Contains("confirmed_support_no_selected_wall_contact")))text.AppendLine("部分已确认支承在当前选中板体上没有找到实际墙板接触；请核对支承关系与模型几何，详细楼板、墙体及边缘编号见导出报告。");
            var recommendations=report.SelectTokens("$..regional_recommendations[*]").OfType<JObject>().ToList();
            if(recommendations.Any(r=>(string)r["status"]=="exceeds_recommendation"))text.AppendLine("部分楼板混凝土尺寸已超过地区推荐尺寸；这是提示项，详见导出报告。");
            var costNames=new Dictionary<string,string>{{"material","材料"},{"mold","模具"},{"connection","连接"},{"transport","运输"},{"lifting","吊装"}};
            foreach(string item in report.SelectTokens("$..cost.missing[*]").Select(t=>(string)t).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct())
            {
                var rowParts=item.Split(':');
                if(rowParts.Length==3&&rowParts[0]=="invalid_priced_item")
                {
                    string rowCategory=costNames.ContainsKey(rowParts[1])?costNames[rowParts[1]]:rowParts[1];
                    text.AppendLine("成本待补："+rowCategory+"成本报价第 "+rowParts[2]+" 行缺少有效计价数量、非负单价、人民币标识或报价依据；请检查项目参数。");
                    continue;
                }
                var parts=item.Split(new[]{':'},2);string category=parts.Length==2&&costNames.ContainsKey(parts[1])?costNames[parts[1]]:parts.Length==2?parts[1]:null;
                string detail=parts[0]=="sourced_core_accounting_coverage"?category+"成本缺少计价声明或依据":
                    parts[0]=="priced_items_required"?category+"成本声明为报价，但未填写报价明细":
                    parts[0]=="sourced_resource_tariffs_required"?category+"成本缺少有依据的资源报价":
                    parts[0]=="invalid_cost_inclusion_chain"?category+"成本的包含关系无效或循环":
                    parts[0]=="unresolved_cost_inclusion_target"?category+"成本的包含目标未填写完整":
                    parts[0].StartsWith("empty_cost_items_required_for_")?category+"成本声明与报价明细冲突":"缺少成本核算所需数据 "+item;
                text.AppendLine("成本待补："+detail+"；请检查项目参数，详细数据见导出报告。");
            }
            foreach(JObject issue in report.SelectTokens("$..cost.input_issues[*]").OfType<JObject>())
            {
                string category=(string)issue["category"];string label=category!=null&&costNames.ContainsKey(category)?costNames[category]:"未指定类别";
                text.AppendLine("成本待补：报价明细第 "+issue["row_number"]+" 行（"+label+"）填写不完整；请补齐类别、计费数量、单价、范围和依据。");
            }
            var transportNames=new Dictionary<string,string>{{"actual_permit_status_pending","普通/超限许可状态"},{"confirmed_route_and_special_transport_price","许可路线依据和特殊运输费用"},{"actual_continuous_vehicle_types","实际可用车辆"},{"actual_axle_groups","车辆轴组"},{"sourced_affine_axle_influence_functions","有依据的轴荷分配关系"},{"actual_mass_centroid_within_material_envelope","构件实际重心"},{"actual_upright_rack_geometry_and_balancing_limits","墙板运输架几何与两侧质量差限值"}};
            transportNames["confirmed_route_source"]="已确认的许可路线及依据";transportNames["trip_price_rmb"]="车辆单车次报价";transportNames["special_price_rmb"]="车辆特殊运输报价";
            transportNames["actual_equipment_loading_pattern"]="有依据的设备装载模式";
            transportNames["direct_design_actual_envelope_frame_review"]="既有运输设计与实际构件及附件外廓坐标需核对";
            transportNames["complete_attached_component_geometry_inventory"]="随板附件完整几何清单";
            transportNames["actual_native_cargo_local_bounds"]="构件实际运输外廓";transportNames["actual_native_cargo_frame"]="构件实际运输坐标系";
            var transportMessages=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in report.SelectTokens("$..transport.missing[*]").OfType<JObject>())
            {
                string owner=(string)item["panel_id"]??(string)item["vehicle_id"]??(string)item["category"]??"项目";
                var fields=(item["parameters"] as JArray??new JArray()).Select(v=>(string)v).Where(v=>!string.IsNullOrWhiteSpace(v))
                    .Select(v=>transportNames.ContainsKey(v)?transportNames[v]:v.StartsWith("actual_attachment_outer_geometry_in_native_cargo_frame:",StringComparison.Ordinal)?"随板附件实际外廓 "+v.Substring(v.IndexOf(':')+1):v).ToArray();
                if(fields.Length>0)transportMessages.Add("运输待补："+owner+"，"+string.Join("、",fields)+"；具体来源见导出报告。");
            }
            foreach(string message in transportMessages)text.AppendLine(message);
            var bearingMessages=new HashSet<string>(StringComparer.Ordinal);
            foreach(var section in report.SelectTokens("$..physical_support_bearing.results[*]").OfType<JObject>())
                foreach(var row in section["support_results"] as JArray??new JArray())
                {
                    string state=(string)row["status"];
                    if(state!="minimum_only"&&state!="below_minimum"&&state!="above_maximum"&&state!="data_incomplete")continue;
                    string description=state=="data_incomplete"?"数据待补："+row["missing_fields"]?.ToString(Newtonsoft.Json.Formatting.None):
                        "实际搁置 "+row["actual_bearing_mm"]+" mm，"+(state=="minimum_only"?"满足 40 mm 最低值":
                            state=="above_maximum"?"超过 100 mm 上限":"低于 40 mm 最低值");
                    string panel=(string)section["slab_panel_id"],role=(string)section["support_type"];
                    string context=(string.IsNullOrWhiteSpace(panel)?"":"楼板 "+panel+"，")+(role=="primary"?"主要支承，":role=="auxiliary"?"辅助支承，":"");
                    bearingMessages.Add(context+"支承段 "+(string)section["seam_id"]+"，墙 "+(string)section["source_wall_id"]+"："+description+"；实际接触位置见导出报告。");
                }
            foreach(var slab in report.SelectTokens("$..physical_support_bearing.slab_results[*]").OfType<JObject>().Where(s=>(string)s["status"]=="no_support_segments_assessed"))
                bearingMessages.Add("楼板 "+(string)slab["slab_panel_id"]+"：当前没有可校核的已确认支承段，未对该板支承作通过判定；原楼板及跨向见导出报告。");
            foreach(string message in bearingMessages)text.AppendLine(message);
            if(missing.Any(t=>t.ToString().Contains("weights")))text.AppendLine("目标权重尚未确定：可先运行单目标参考方案，不会代填权重。");
            if(missing.Any(t=>t.ToString().Contains("normalization_ranges")))text.AppendLine("请在完整流程目标参数中填写有依据的共同归一化范围。");
            var costBounds=controls?["cost_bounds"] as JObject;
            if((double?)costBounds?["lower_rmb"] is double lower)
            {
                string line="成本下界 "+lower.ToString("N2")+" 元";
                if((double?)costBounds?["best_feasible_rmb"] is double price&&(double?)costBounds?["gap_rmb"] is double difference)
                    line+="，最低可行价 "+price.ToString("N2")+" 元，差额 "+difference.ToString("N2")+" 元";
                text.AppendLine(line+"。");
            }
            else if(operation=="ranked"&&controls!=null)text.AppendLine("本次运行暂无成本下界。");
            var alternatives=CompleteSolutionRows(solve,operation);
            var statuses=new List<string>();
            if((string)solve?["status"]!=null)statuses.Add((string)solve["status"]);
            if(solve?["runs"] is JArray runs)statuses.AddRange(runs.OfType<JObject>()
                .Select(r=>(string)(r["result"] as JObject)?["status"]).Where(s=>s!=null));
            if(statuses.Contains("finite_domain_infeasible"))text.AppendLine("已证明：本次设置及当前有限分缝域内不存在满足已接入条件的组合；这不是整个连续位置范围或建筑设计不可行的证明。具体冲突见导出报告。");
            if(statuses.Contains("search_incomplete")||statuses.Contains("feasible_search_incomplete"))text.AppendLine("搜索未完成：请查看停止原因和待核数据；不能据此判定无解。若已有可行方案，可继续查看其校核状态。");
            foreach(var reason in report.SelectTokens("$..native_connections.reason").Select(t=>(string)t)
                .Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct().Take(4))
                text.AppendLine("原生连接校核未完成。"+reason);
            foreach(var row in alternatives)text.AppendLine(row.Name+"：成本 "+row.Cost+" 元，类型系数 "+row.TypeRatio+"，接缝 "+row.SeamMm+" mm；"+row.Proof+"；"+row.Engineering);
            if(solve?["best"] is JObject best)
            {
                text.AppendLine("已求得完整选中组合。");text.AppendLine("实际三目标（成本元、Nt/Np、接缝mm）："+best["metrics"]);
                text.AppendLine("证明状态："+((string)solve["status"]=="finite_domain_optimal"?"当前完整有限域内已证明最优":(string)solve["status"]=="finite_domain_gap_satisfied"?"已达到设定相对证明间隙："+solve["relative_gap"]:"已有可行方案，搜索证明尚未完成"));
            }
            else if(alternatives.Count==0)text.AppendLine("尚未得到所有已接通工程条件下的完整可用组合；待核或计算中断不表示已证明建筑模型无解。");
            foreach(var native in report.SelectTokens("$..native_connections").OfType<JObject>())
                foreach(var item in native["missing"] as JArray??new JArray())
                    text.AppendLine("连接位置/模板待核："+item);
            if(pending.Count==0&&solve==null&&resultStatus!=null)text.AppendLine("输入状态："+resultStatus);
            return text.ToString();
        }
        private void ApplyCompleteSelection()
        {
            if(IsWorking||completeSource==null||completeSelected==null)return;
            try
            {
                var detail=completeSelected["engineering"]?["reports"]?["native_connections"] as JObject;
                if(detail==null)throw new InvalidOperationException("缺少选中方案的原生详图校核结果。");
                var receipt=ConstraintModelApplication.CreateCompleteReceipt(completeSource,completeSelected);
                receipt["calculation_trace"]=ConstraintModelApplication.BindCalculationTrace(completeSource,completeSelected,lastReport);
                var applied=ConstraintModelApplication.ApplyVerifiedPartition(document,completeSource,(JObject)detail["geometry_result"],receipt,
                    Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-model-applications")));
                lastReport["model_application"]=applied;applyComplete.IsEnabled=false;source=null;completeSource=null;completeSelected=null;run.IsEnabled=false;UpdateCompleteEnabled();
                status.Text="墙板和楼板划分已应用，节点可在节点布置面板处理。请查看模型并保存工程。";output.AppendText(Environment.NewLine+applied.ToString());
                string saved=PersistConditionsAfterApplication();if(saved!=null){status.Text+=" "+saved;output.AppendText(Environment.NewLine+saved);}
                try{redraw?.Invoke();}catch(Exception error){status.Text+=" 视图刷新失败，请手动刷新："+error.Message;}
            }
            catch(Exception error){status.Text="完整应用未完成："+error.Message;output.AppendText(Environment.NewLine+error.ToString());tabs.SelectedIndex=2;}
        }
        private string PersistConditionsAfterApplication()
        {
            try
            {
                var current=StructuralLayoutHost.Capture(document);string key=StructuralLayoutWorkflow.InputFingerprint(current);
                string path=Path.GetFullPath(Path.Combine(serviceRoot,@"..\output\constraint-project-settings",key+".json"));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,Newtonsoft.Json.JsonConvert.SerializeObject(profile,Newtonsoft.Json.Formatting.Indented),new UTF8Encoding(false));
                return null;
            }
            catch(Exception error){return "模型已应用，但应用后项目参数存档失败："+error.Message;}
        }
    }
}
