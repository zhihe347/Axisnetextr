using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    internal static class SlicingPostReview
    {
        internal static IEnumerable<string> ComparisonModes(SlicingCostProfile profile)=>(profile.Trucks??new List<SlicingTruck>())
            .Where(SlicingResourceEstimator.ConfirmedComparisonTruck)
            .Select(t=>t.TransportMode).Distinct();

        private static string UprightHeightIssue(SlicingCostProfile profile,JObject source)
        {
            if(profile.WallTransportOrientation!="立式架"||!(source?["source_elements"] is JArray elements))return null;
            var modes=ComparisonModes(profile).ToHashSet();
            var trucks=(profile.Trucks??new List<SlicingTruck>()).Where(t=>t!=null&&t.RouteStatus=="已确认可用"&&modes.Contains(t.TransportMode)).ToList();
            if(trucks.Count==0||trucks.Any(t=>!(t.DeckHeightMm>=0)||!(t.RackBaseHeightMm>=0)||
                !(SlicingResourceEstimator.UprightHeightLimitMm(t)>0)))return null;
            decimal maxHeight=trucks.Max(t=>SlicingResourceEstimator.UprightHeightLimitMm(t).Value);
            var walls=new List<(decimal Height,string Floor)>();
            foreach(var wall in elements.Where(e=>(string)e["Kind"]=="wall"))
            {
                var content=JObject.Parse((string)wall["Content"]);
                var scalar=JObject.Parse((string)content["scalar"]);
                if(new[]{"TopStartOffset","TopEndOffset","BotStartOffset","BotEndOffset"}.Any(k=>((decimal?)scalar[k]??0)!=0))continue;
                string id=(string)wall["Id"];
                var sections=source["wall_construction_sections"]?[id] as JArray;
                var profiles=sections==null?new[]{source["wall_construction_overrides"]?[id]}:sections.Select(s=>s["construction"]);
                foreach(var model in profiles)
                {
                    decimal? top=(decimal?)(model?["TopBaseElev"]??scalar["TopBaseElev"]),bottom=(decimal?)scalar["BotBaseElev"];
                    if(!(top>bottom))continue;
                    decimal? Extension(string flag,string size)=>(bool?)(model?[flag]??scalar[flag])==true?
                        (decimal?)(model?[size]??scalar[size]):0m;
                    decimal? height=top-bottom+Extension("HasParapetWall","ParapetWallHeight")+Extension("HasBottomRabbet","BottomRabbetDepth");
                    if(height>maxHeight+0.00001m)walls.Add((height.Value,(string)wall["FloorName"]));
                }
            }
            if(walls.Count==0)return null;
            var highest=walls.OrderByDescending(w=>w.Height).First();
            return $"立式运输净高不足。模型楼层 {highest.Floor} 的墙板含女儿墙及底部构造后最高 {highest.Height:0.##} mm，" +
                $"已录车辆最多可容纳 {maxHeight:0.##} mm，相差 {highest.Height-maxHeight:0.##} mm。墙板沿宽度划分时该高度不变，请核对车型和装载方式";
        }

        internal static JObject ComparisonParameters(SlicingCostProfile profile,JObject source=null)
        {
            var conditions=profile.Complete??new CompleteProjectConditions();
            var issues=new JArray();
            if(!(profile.DensityTonM3>0))issues.Add("运输资源中的综合密度");
            if(!ComparisonModes(profile).Any())issues.Add("至少一辆路线已确认的运输车辆");
            var uprightIssue=UprightHeightIssue(profile,source);
            if(uprightIssue!=null)issues.Add(uprightIssue);
            if(!(profile.RiggingTon>=0)||!(profile.LiftFactor>=1)||!(profile.WorkingRadiusM>0)||!(profile.WorkingHeightM>0))
                issues.Add("吊具重量、吊装系数、工作半径和高度");
            if(!(profile.Cranes?.Any(c=>c!=null)??false))issues.Add("至少一台已填写实际工况的起重设备");
            bool table=profile.ProjectCostTable!=null;
            if(table)
            {
                SlicingProjectCostTable.FillModelArea(profile.ProjectCostTable,source);
                foreach(var issue in SlicingProjectCostTable.Missing(profile.ProjectCostTable))issues.Add(issue);
                if(profile.ProjectCostTable.UsesTripTransport)
                    foreach(var truck in (profile.Trucks??new List<SlicingTruck>()).Where(SlicingResourceEstimator.ConfirmedComparisonTruck))
                        if(!(truck.TripPrice>=0))issues.Add("缺少每车次报价的车型  "+truck.Name);
            }
            else if(!(profile.Quotes?.Any(q=>q!=null&&(q.UseBreakdown||q.Price>=0))??false))issues.Add("综合报价或参考估算单价");
            return new JObject{["comparison_model"]="existing_slicing_economics",["comparison_input_issues"]=issues,
                ["connection_comparison_method"]="analytical_projection",
                ["comparison_price_basis"]=table?"project_cost_table":"legacy_quotes",
                ["table_types"]=CompleteProjectAdapter.ProductionTableInputs(conditions),
                ["comparison_board_cost_lower_bounds"]=new JObject{
                    ["wall"]=table?0m:BasicWorkRate(profile,"wall-work"),["slab"]=table?0m:BasicWorkRate(profile,"slab-work")},
                ["comparison_project_cost_floor"]=table?SlicingProjectCostTable.SearchCostFloorWithConnections(profile.ProjectCostTable,profile.Nodes):null,
                ["comparison_transport_cost_floor"]=table&&profile.ProjectCostTable.UsesTripTransport?SlicingResourceEstimator.TransportCostFloorInputs(profile):null,
                ["solver_limits"]=JObject.FromObject(new {total_time_limit_seconds=conditions.TotalSolveTimeLimitSeconds,
                    max_feedback_iterations=conditions.MaxFeedbackIterations,connection_time_limit_seconds=conditions.ConnectionTimeLimitSeconds,
                    relative_gap_target=conditions.RelativeGapTarget})};
        }

        internal static JObject CompareProjectTable(SlicingQuantitySnapshot snapshot,SlicingCostProfile profile,decimal concreteM3,
            decimal steelPlateM3,int bolts,IReadOnlyList<SlicingCargo> moldCargo=null)
        {
            var trials=ComparisonModes(profile).Select(mode=>SlicingResourceEstimator.EvaluateForCostTable(snapshot.Cargo,profile,mode)).ToList();
            var selected=trials.Where(r=>r.Feasible).OrderBy(r=>profile.ProjectCostTable.UsesTripTransport?r.Trips*r.TripPrice:r.Trips)
                .ThenBy(r=>r.Trips).ThenBy(r=>r.Shifts).FirstOrDefault();
            var options=JArray.FromObject(trials.Select(r=>new {Resources=r}));
            if(selected==null||trials.Any(r=>!r.Feasible&&!r.OutsideConfiguredLimits))
                return new JObject{["state"]=trials.Count>0&&trials.All(r=>r.OutsideConfiguredLimits)?"outside_bounds":"pending",
                ["options"]=options};
            if(profile.WorkingHeightM<(decimal)snapshot.MinimumLiftHeightM)
                return new JObject{["state"]="pending",["reason"]="所填吊装高度低于模型构件的整体高度范围。"};
            var report=SlicingProjectCostTable.EstimateWithMoldCargo(profile.ProjectCostTable,concreteM3,steelPlateM3,bolts,selected,
                snapshot.Cargo,moldCargo??snapshot.Cargo);
            report["options"]=options;
            return report;
        }

        private static decimal BasicWorkRate(SlicingCostProfile profile,string key)
        {
            var quote=profile.Quotes?.FirstOrDefault(q=>q!=null&&q.Key==key);
            return quote!=null&&!quote.UseBreakdown&&quote.Price>=0?quote.Price.Value:0m;
        }

        internal static JObject CompareSelection(SlicingQuantitySnapshot snapshot,SlicingCostProfile profile,string schemeId)
        {
            var trials=ComparisonModes(profile).Select(mode=>{
                var resources=SlicingResourceEstimator.Evaluate(snapshot.Cargo,profile,mode);
                return new {Mode=mode,Resources=resources,Estimate=SlicingEconomics.Estimate(snapshot,profile,resources,schemeId+"|"+mode)};
            }).ToList();
            var selected=trials.Where(r=>r.Estimate.CanRank).OrderBy(r=>r.Estimate.Total).FirstOrDefault();
            // A configured mode with missing prices may still be the least expensive.
            bool pending=trials.Any(r=>!r.Estimate.CanRank&&!r.Resources.OutsideConfiguredLimits);
            string state=pending||trials.Count==0?"pending":selected!=null?"comparable":"outside_bounds";
            var required=snapshot.Quantities.Where(q=>q.Quantity>0).Select(q=>q.Key).ToHashSet();
            return new JObject{["state"]=state,["scope"]="existing_slicing_cost_estimate",
                ["options"]=JArray.FromObject(trials.Select(r=>new {r.Mode,r.Resources,r.Estimate.Issues,r.Estimate.Total})),
                ["selected"]=selected==null?(JToken)JValue.CreateNull():JObject.FromObject(new {selected.Mode,selected.Resources,selected.Estimate.Items}),
                ["unpriced_quotes"]=JArray.FromObject(profile.Quotes.Where(q=>required.Contains(q.Key)&&
                    q.Key.StartsWith("assembly:",StringComparison.Ordinal)&&!q.UseBreakdown&&!q.Price.HasValue)
                    .Select(q=>new {q.Key,q.Name,q.Unit,q.Coverage})),
                ["total_rmb"]=state=="comparable"?(JToken)new JValue(selected.Estimate.Total.Value):JValue.CreateNull()};
        }

        internal static string DescribeComparison(JToken estimate)
        {
            var selected=estimate?["selected"] as JObject;
            if(selected==null)return "";
            var resource=selected["Resources"];
            var text=new StringBuilder();
            text.AppendLine().AppendLine($"{resource["Truck"]}预计 {resource["Trips"]} 车次，{resource["Crane"]}预计 {resource["Shifts"]} 台班。");
            bool projectTable=(string)estimate["scope"]=="project_cost_table";
            if(projectTable)
            {
                var referenceRows=estimate["reference_rows"] as JArray??new JArray();
                var unpriced=estimate["unpriced_items"] as JArray??new JArray();
                text.AppendLine($"计价面积 {((decimal)estimate["accounting_area_m2"]):0.######} m²。{estimate["accounting_area_source"]}");
                if(estimate["mold_groups"] is JArray molds)
                    text.AppendLine($"同类别同尺寸共用一套。该方案共 {molds.Count} 套模具，合计展开面积 {((decimal)estimate["mold_formwork_area_m2"]):0.###} m²。");
                if((decimal?)estimate["mold_steel_ton"] is decimal moldTon)
                    text.AppendLine($"模具用钢 {moldTon:0.###} t。{estimate["mold_steel_basis"]}。");
                if(referenceRows.Count>0)text.AppendLine("按原表口径估算的行号 "+string.Join("、",referenceRows.Select(v=>(string)v))+"。");
                if(unpriced.Count>0)text.AppendLine("待确认金额 "+string.Join("、",unpriced.Select(v=>(string)v))+"。本次合计汇总已计价行。");
                bool partial=(string)estimate["state"]=="partial";
                var amount=partial?estimate["priced_subtotal_rmb"]:estimate["total_rmb"];
                text.AppendLine($"{(partial?"已计价小计，":"")}税前 {((decimal)estimate["before_tax_rmb"]):N2} 元，含税 {((decimal)amount):N2} 元。");
                if(!partial)text.AppendLine($"税前 {((decimal)estimate["before_tax_rmb_per_m2"]):N2} 元/m²，含税 {((decimal)estimate["after_tax_rmb_per_m2"]):N2} 元/m²。");
                if((string)estimate["transport_basis"] is string basis)text.AppendLine(basis);
                var subtotals=(JObject)estimate["sections_rmb"];
                foreach(var section in subtotals.Properties())text.AppendLine($"{section.Name}  {((decimal)section.Value):N2} 元");
            }
            foreach(var item in selected["Items"] as JArray??new JArray())
                text.AppendLine(projectTable
                    ?$"{item["Number"]} {item["Label"]}  {FormatProjectLine(item)}"
                    :$"{item["Label"]}  {((decimal)item["Quantity"]):0.###} {item["Unit"]}，合计 {((decimal)item["Amount"]):N2} 元");
            return text.ToString().TrimEnd();
        }

        private static string FormatProjectLine(JToken item)
        {
            var amount=(decimal?)item["Amount"];
            if(!amount.HasValue)return "待核金额";
            var quantity=(decimal?)item["Quantity"];
            string basis=quantity.HasValue?$"{quantity.Value:0.######} {item["Unit"]} × {((decimal)item["UnitPrice"]):0.###}":(string)item["Basis"];
            return $"{basis}，合计 {amount.Value:N2} 元（{((decimal)item["AmountPerM2"]):N2} 元/m²）";
        }

        internal static JObject EstimateResources(IReadOnlyList<SlicingCargo> cargo,SlicingCostProfile profile,double modelHeightM)
        {
            if(cargo.Count==0||cargo.Any(c=>!StructuralLayoutWorkflow.Finite(c.EnvelopeVolumeM3)||c.EnvelopeVolumeM3<=0)||!(profile.DensityTonM3>0))
                return new JObject{["transport"]=Pending("请核对构件包络和项目的综合密度。"),["lifting"]=Pending("请核对构件包络和项目的综合密度。")};
            try
            {
                decimal heaviest=cargo.Max(c=>(decimal)c.EnvelopeVolumeM3*profile.DensityTonM3.Value);
                return new JObject{["maximum_estimated_panel_ton"]=heaviest,
                    ["transport"]=EstimateTransport(cargo,profile),["lifting"]=EstimateLifting(cargo.Count,profile,heaviest,modelHeightM)};
            }
            catch(OverflowException)
            {
                return new JObject{["transport"]=Pending("资源参数或构件尺寸超出估算范围。"),["lifting"]=Pending("资源参数或构件尺寸超出估算范围。")};
            }
        }

        private static JObject Pending(string detail)=>new JObject{["state"]="pending",["detail"]=detail};

        private static JObject EstimateTransport(IReadOnlyList<SlicingCargo> cargo,SlicingCostProfile profile)
        {
            if(profile.WallTransportOrientation!="平放"&&profile.WallTransportOrientation!="立式架")return Pending("请选择墙板运输姿态。");
            bool standing=profile.WallTransportOrientation=="立式架"&&cargo.Any(c=>c.Kind=="墙板");
            var trucks=(profile.Trucks??new List<SlicingTruck>()).Where(t=>t!=null&&t.RouteStatus=="已确认可用"&&
                !string.IsNullOrWhiteSpace(t.Name)&&t.LongMm>0&&t.ShortMm>0&&t.ThickMm>0&&t.PayloadTon>0&&t.Slots>0&&
                (!standing||(t.DeckHeightMm>=0&&t.RackBaseHeightMm>=0&&t.MaxLoadedHeightMm>t.DeckHeightMm+t.RackBaseHeightMm&&
                 t.RackFixedWidthMm>=0&&t.RackFixedWidthMm<t.ShortMm&&t.RackGapMm>=0&&t.RackSlots>0))).ToList();
            if(trucks.Count==0)return Pending("可在「项目参数 → 资源估算 → 运输」填写可用车型、可装尺寸、净载重和每车块数，并确认路线。");
            var rows=new JArray();
            foreach(var truck in trucks)
            {
                var issues=new JArray();
                foreach(var part in cargo)
                {
                    decimal weight=(decimal)part.EnvelopeVolumeM3*profile.DensityTonM3.Value;
                    bool fitsDimensions=SlicingResourceEstimator.Fits(part,truck,profile),fitsPayload=weight<=truck.PayloadTon;
                    if(!fitsDimensions||!fitsPayload)issues.Add(new JObject{["panel_id"]=part.Id,["category"]=part.Kind,
                        ["dimensions_mm"]=new JArray(part.PanelLengthMm,part.PanelHeightMm,part.ThicknessMm),
                        ["estimated_weight_ton"]=weight,["fits_dimensions"]=fitsDimensions,["fits_payload"]=fitsPayload,
                        ["exceeds_upright_height"]=SlicingResourceEstimator.Upright(part,profile)&&!SlicingResourceEstimator.FitsUprightHeight(part,truck)});
                }
                var row=new JObject{["name"]=truck.Name,["source"]=truck.Source,["mode"]=truck.TransportMode,["outside_bounds"]=issues};
                if(standing)row["upright_panel_height_limit_mm"]=SlicingResourceEstimator.UprightHeightLimitMm(truck);
                if(issues.Count==0)
                {
                    int trips=SlicingResourceEstimator.EstimateTrips(cargo,truck,profile);
                    row["estimated_trips"]=trips;
                    if(truck.TripPrice>=0)row["estimated_cost_rmb"]=trips*truck.TripPrice.Value;
                }
                rows.Add(row);
            }
            return new JObject{["state"]=rows.Any(r=>r["estimated_trips"]!=null)?"checked":"outside_bounds",["options"]=rows};
        }

        private static JObject EstimateLifting(int count,SlicingCostProfile profile,decimal heaviest,double modelHeightM)
        {
            if(!(profile.RiggingTon>=0)||!(profile.LiftFactor>=1)||!(profile.WorkingRadiusM>0)||!(profile.WorkingHeightM>0))
                return Pending("可在「项目参数 → 资源估算 → 吊装」填写吊具重量、吊装系数、工作半径和所需高度。");
            if(profile.WorkingHeightM.Value<(decimal)modelHeightM)
                return Pending("所填吊装高度低于模型构件的整体高度范围，请核对起重机基准与工况高度。");
            var cranes=(profile.Cranes??new List<SlicingCrane>()).Where(c=>c!=null&&!string.IsNullOrWhiteSpace(c.Name)&&
                c.RadiusM>0&&c.HeightM>0&&c.AllowableTon>0).ToList();
            if(cranes.Count==0)return Pending("可在「项目参数 → 资源估算 → 吊装」填写实际工况的幅度、高度和允许吊重。");
            decimal demand=(heaviest+profile.RiggingTon.Value)*profile.LiftFactor.Value;
            var rows=new JArray();
            foreach(var crane in cranes)
            {
                bool fits=crane.AllowableTon>=demand&&crane.RadiusM>=profile.WorkingRadiusM&&crane.HeightM>=profile.WorkingHeightM;
                var row=new JObject{["name"]=crane.Name,["source"]=crane.Source,["matches_input_capacity"]=fits,
                    ["allowable_ton"]=crane.AllowableTon,["radius_m"]=crane.RadiusM,["height_m"]=crane.HeightM};
                if(fits&&crane.PanelsPerShift>0)
                {
                    int shifts=(int)Math.Ceiling((decimal)count/crane.PanelsPerShift.Value);
                    row["estimated_shifts"]=shifts;
                    if(crane.ShiftPrice>=0&&crane.MobilizationPrice>=0)
                        row["estimated_cost_rmb"]=shifts*crane.ShiftPrice.Value+crane.MobilizationPrice.Value;
                }
                rows.Add(row);
            }
            return new JObject{["state"]=rows.Any(r=>(bool?)r["matches_input_capacity"]==true)?"checked":"outside_bounds",
                ["estimated_lift_demand_ton"]=demand,["required_radius_m"]=profile.WorkingRadiusM,
                ["required_height_m"]=profile.WorkingHeightM,["options"]=rows};
        }

        private static string LapPanelName(JToken panel)
        {
            var sourceId=(string)panel?["source_id"];
            if(string.IsNullOrEmpty(sourceId))return "构件尚未关联";
            var piece=(int?)panel["piece"];
            var selectedId=(string)panel["panel_id"];
            var group=selectedId?.Split(':')[0];
            return sourceId.Split('-')[0]+(piece.HasValue&&!string.IsNullOrEmpty(group)?
                "  "+group.Substring(0,Math.Min(group.Length,8))+" 组第 "+piece.Value+" 块":"（原构件）");
        }

        internal static string DescribeFeedback(JObject feedback)
        {
            var text=new StringBuilder("工程初核记录\n");
            text.AppendLine("检查 "+feedback["check_count"]+" 次，加入 "+feedback["cut_count"]+" 条分缝反馈。");
            var checks=feedback["history"] as JArray??new JArray();
            for(int i=0;i<checks.Count;i++)
            {
                var check=checks[i];
                var cuts=check["cuts"] as JArray??new JArray();
                string policy=(string)check["selection_policy"]=="preferred_slab_widths"?"常用板宽优先":"少板优先";
                string state=(string)check["status"]=="checks_passed"?"搭接和模台检查符合":
                    (string)check["status"]=="checks_pending"?"现有资料待核":"发现冲突，调整分缝继续求解";
                text.AppendLine("第 "+(i+1)+" 次采用"+policy+"，"+state+"。");
                foreach(var cut in cuts)
                {
                    string panels=string.Join("、",cut["panel_ids"].Select(p=>{
                        string id=(string)p;return id.Length>8?id.Substring(0,8)+id.Substring(id.LastIndexOf(':')):id;
                    }));
                    if((string)cut["checking_module"]=="production")
                        text.AppendLine("  模台校核涉及板块 "+panels+"，外形 "+string.Join(" × ",cut["actual_dimensions_mm"].Select(d=>((double)d).ToString("0.##")))+" mm。");
                    else text.AppendLine("  搭接校核涉及板块 "+panels+"，净宽 "+((double)cut["net_width_mm"]).ToString("0.##")+" mm。");
                }
            }
            return text.ToString();
        }

        internal static string DescribeLapLocations(JObject review)
        {
            if(!(review?["laps"]?["location_details"] is JArray slabs)||slabs.Count==0)return null;
            var text=new StringBuilder("楼板搭接逐板明细\n");
            text.AppendLine("构件用原模型 ID 前段和划分组内块序标识，完整原件号及新板号见导出报告。坐标为模型平面坐标，单位 mm。");
            text.AppendLine("旧布置投影值用于追溯原关系。实算净宽以划分后板底与墙板预留台口或降高墙顶的实际相交为依据。");
            foreach(var slab in slabs)
            {
                text.AppendLine().AppendLine("楼层 "+(string)slab["floor_name"]+"，楼板 "+LapPanelName(slab["slab"])+
                    "，跨向 "+(string)slab["span_direction"]+((string)slab["status"]=="failed"?"（有冲突）":"（待核）"));
                foreach(var row in slab["locations"])
                {
                    text.Append("  ");
                    if(row["wall"]?["source_id"]?.Type==JTokenType.String)text.Append("墙 "+LapPanelName(row["wall"])+"  ");
                    switch((string)row["reason"])
                    {
                        case "perpendicular_wall_end":text.Append("原关系对应横向墙端，现有沿墙台口算法未量得净搭接宽度");break;
                        case "source_bearing_no_selected_wall_contact":text.Append("原关系对应的墙板在该板边没有平面接触");break;
                        case "net_width_below_minimum":text.Append("实算净搭接宽度低于当前规则要求");break;
                        case "net_width_above_maximum":text.Append("实算净搭接宽度超过当前规则上限");break;
                        case "lap_measurement_pending":text.Append("该段净搭接宽度或安装预留待核");break;
                        case "source_bearing_edge_without_segments":text.Append("原板边没有关联到搭接段");break;
                        case "source_bearing_edge_only_transverse_walls":text.Append("该板边只有横向相交的墙，沿板边的台口或墙顶搭接待核");break;
                        case "slab_end_without_measured_lap":text.Append("该板端未找到可量测的实际搭接区段");break;
                        case "actual_support_edge_snapshot":text.Append("缺少原板边与墙的关系记录");break;
                        case "actual_support_interval":text.Append("原墙接触区间缺失或无效");break;
                        case "confirmed_actual_support_relation":text.Append("原板边与墙的对应关系待核");break;
                        default:text.Append("未识别出可校核的搭接段");break;
                    }
                    if(row["location_xy_mm"] is JArray points)
                        text.Append("。区段 "+string.Join(" → ",points.Select(p=>"("+string.Join(", ",p.Values<double>().Select(n=>n.ToString("0.##")))+")")));
                    if((double?)row["distance_to_wall_plan_mm"] is double distance)text.Append("。距该原墙最近的划分件 "+distance.ToString("0.##")+" mm");
                    if((double?)row["original_contact_width_mm"] is double original)text.Append("。旧布置投影值 "+original.ToString("0.##")+" mm");
                    if((double?)row["observed_net_width_mm"] is double actual)text.Append("。实算净宽 "+actual.ToString("0.##")+" mm");
                    if(row["overlapping_walls_with_qualified_lap"] is JArray alternate&&alternate.Count>0)
                        text.Append("。同段另有已量得足宽的墙板 "+string.Join("、",alternate.Select(a=>LapPanelName(a["wall"]))));
                    if(row["transverse_wall_ids"] is JArray transverse&&transverse.Count>0)
                        text.Append("。横向墙 "+string.Join("、",transverse.Select(id=>((string)id).Split('-')[0])));
                    text.AppendLine("。");
                }
            }
            return text.ToString();
        }

        internal static string Describe(JObject review)
        {
            var text=new StringBuilder();
            var metrics=review["selection_metrics"];
            if((int?)metrics?["slab_count"]>0)
            {
                string widths=string.Join("、",metrics["preferred_slab_widths_mm"].Select(w=>(string)w));
                text.AppendLine("常用板宽 "+metrics["preferred_slab_panel_count"]+" / "+metrics["slab_count"]+" 块楼板（"+widths+" mm）。");
            }
            if((double?)metrics?["regional_seam_length_mm"] is double seamLength)
                text.AppendLine("区域接缝长度合计 "+(seamLength/1000).ToString("N2")+" m。");
            text.AppendLine("运输和吊装按已录入的项目条件估算。");
            var slabs=review["laps"]?["slab_results"] as JArray??new JArray();
            if(review["laps"]?["error"]!=null)text.AppendLine("墙板—楼板搭接（待核）。"+(string)review["laps"]["error"]);
            else
            {
                var range=review["laps"]?["acceptable_net_width_mm"] as JArray;
                text.Append("墙板—楼板搭接");
                if(range?.Count==2)text.Append("（净宽 "+range[0]+"～"+range[1]+" mm）");
                text.AppendLine("，符合 "+slabs.Count(s=>(bool?)s["overall_support_valid"]==true)+" 块，发现局部冲突 "+
                    slabs.Count(s=>(bool?)s["overall_support_valid"]==false)+" 块，待核 "+slabs.Count(s=>s["overall_support_valid"]?.Type==JTokenType.Null)+" 块。逐板原因和位置见计算明细，完整构件号见导出报告。");
            }
            var production=review["production"];
            string productionStatus=(string)production?["status"];
            text.AppendLine(productionStatus=="individual_fit_checked"?"按输入尺寸进行生产校核，所有单块均可放入对应模台。":
                productionStatus=="production_infeasible"?"生产校核发现 "+((JArray)production["conflicts"]).Count+" 块超过已录入模台的可用尺寸。":"生产校核所需的模台或板体尺寸待补。");
            if(production?["error"]!=null)text.AppendLine((string)production["error"]);
            var resources=review["resources"];
            if(resources?["maximum_estimated_panel_ton"]!=null)text.AppendLine("按包络和综合密度估算的最大单块重量 "+((decimal)resources["maximum_estimated_panel_ton"]).ToString("0.###")+" t。");
            foreach(var key in new[]{"transport","lifting"})
            {
                var stage=resources?[key];string label=key=="transport"?"运输":"吊装";
                if((string)stage?["state"]=="pending"){text.AppendLine(label+"（待核）。"+(string)stage["detail"]);continue;}
                var options=stage?["options"] as JArray??new JArray();
                if((string)stage?["state"]=="outside_bounds")
                {
                    text.AppendLine(label+"校核发现当前构件超出已录入设备条件，详细构件和选项见导出报告。");
                    foreach(var height in options.Where(o=>(decimal?)o["upright_panel_height_limit_mm"]>0)
                        .GroupBy(o=>(decimal)o["upright_panel_height_limit_mm"]))
                    {
                        var tooTall=height.First()["outside_bounds"].Where(o=>(bool?)o["exceeds_upright_height"]==true).ToList();
                        if(tooTall.Count>0)
                            text.AppendLine("立式架可装墙板高度 "+height.Key.ToString("0.##")+" mm，"+tooTall.Count+" 块超过该高度，最高 "+
                                tooTall.Max(o=>(double)o["dimensions_mm"][1]).ToString("0.##")+" mm。");
                    }
                    continue;
                }
                foreach(var row in options.Where(r=>r["estimated_trips"]!=null||(bool?)r["matches_input_capacity"]==true))
                {
                    text.Append(label+"  "+(string)row["name"]);
                    if(row["estimated_trips"]!=null)text.Append("，约 "+row["estimated_trips"]+" 车次");
                    if(row["estimated_shifts"]!=null)text.Append("，约 "+row["estimated_shifts"]+" 台班");
                    if(row["estimated_cost_rmb"]!=null)text.Append("，本项估算 "+((decimal)row["estimated_cost_rmb"]).ToString("N2")+" 元");
                    text.AppendLine("。"+(string)row["source"]);
                }
            }
            bool priced=resources?.SelectTokens("$..estimated_cost_rmb").Any()==true;
            text.Append(priced?"已列出可估的运输或吊装费用，综合差异成本待核。":"当前没有可采用的运输或吊装费用估算，综合差异成本待核。");
            return text.ToString();
        }
    }
}
