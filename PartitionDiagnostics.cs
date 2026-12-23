using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    // Only read reports tied to the captured input. A stopped search is not geometric evidence.
    public sealed class PartitionConflict
    {
        public string ElementId { get; set; }
        public string Floor { get; set; }
        public string Code { get; set; }
        public string Reason { get; set; }
        public string Detail { get; set; }
        public bool Geometry { get; set; }
        public double? Station { get; set; }
        public double[] Point { get; set; }
        internal string Subject;
        public string Change { get; internal set; }
        public string PreviousDetail { get; internal set; }
        public override string ToString() => (string.IsNullOrEmpty(Floor) ? "" : Floor + " · ") + Reason;
    }

    public static class PartitionDiagnostics
    {
        internal const string ProductionMessage="未设置生产模台，无法进行三目标比选。请在“项目参数”中设置模台，或先做几何试排。";

        internal static bool ProductionPending(JObject result) =>
            (string)result?["reason"]=="production_tables_required";

        internal static string Mm(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + " mm";

        private static IEnumerable<JObject> Rows(JToken token) =>
            (token as JArray ?? new JArray()).OfType<JObject>();

        internal static string PathMessage(JObject result,JObject source)
        {
            var issues = Read(result,(string)source["source_fingerprint"]);
            var item = issues.FirstOrDefault(i => i.Geometry);
            if (item == null) return issues.FirstOrDefault()?.Detail ?? "未找到连续分缝，核对板区和墙段尺寸。";
            var element = Rows(source["source_elements"]).FirstOrDefault(e => (string)e["Id"] == item.ElementId);
            string floor = (string)element?["FloorName"] ?? item.Floor;
            string label = string.IsNullOrEmpty(floor) ? "" : (int.TryParse(floor,out _) ? floor+" 层" : floor) + " · ";
            if ((string)element?["Kind"] == "slab")
            {
                var pts = element.ToObject<LayoutInputElement>();
                string dir = (string)PhaseTwoSourceCapture.ParseScalar(pts.Content)["LayoutSpanDirection"];
                if ((dir == "X" || dir == "Y") && pts.Geometry?.Length >= 6 && item.Code == "no_compact_geometry_path")
                {
                    var issue = Rows(result["preparation"]?["issues"]).FirstOrDefault(i =>
                        (string)i["element_id"] == item.ElementId && (string)i["reason"] == item.Code);
                    if ((double?)issue?["length_mm"] is double width && width < FeedbackLimits.WeightedSlabMinimum - 1e-6)
                        return label + dir + " 向楼板分格长度 " + Mm(width) + "，小于加权划分下限 " + Mm(FeedbackLimits.WeightedSlabMinimum) + "，差 " + Mm(FeedbackLimits.WeightedSlabMinimum-width) + "。";
                    var span = pts.Geometry.Where((v,i) => i%3 == (dir == "X" ? 0 : 1));
                    double length = span.Max() - span.Min();
                    if (length > FeedbackLimits.CompactSpanLimit + 1e-6)
                        return label + dir + " 向楼板跨度 " + Mm(length) + "，超过划分程序限跨 " + Mm(FeedbackLimits.CompactSpanLimit) + "。";
                }
                label += "楼板 · ";
            }
            else if ((string)element?["Kind"] == "wall") label += "墙板 · ";
            return label + item.Detail;
        }

        public static List<PartitionConflict> Read(JObject result, string fingerprint)
        {
            var found = new List<PartitionConflict>();
            if (result == null) return found;
            string origin = (string)result["source_fingerprint"];
            if (!string.IsNullOrEmpty(origin) && origin != fingerprint) return found;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var inner = result["result"] as JObject;
            bool Matches(JObject data)
            {
                string owner=(string)data?["source_fingerprint"] ?? (string)(data?["geometry_result"] as JObject)?["source_fingerprint"];
                return string.IsNullOrEmpty(owner) || owner==fingerprint;
            }
            if(!Matches(result))return found;
            if(!Matches(inner))inner=null;
            var preview = result["first_partition_preview"] as JObject ?? inner?["first_partition_preview"] as JObject
                ?? Rows(result["partition_previews"]).FirstOrDefault(Matches);
            if(!Matches(preview))preview=null;
            foreach (var block in new[] { result["preparation"], result["geometry_result"], inner?["preparation"],
                inner?["geometry_result"], preview?["geometry_result"], preview, result, inner }.OfType<JObject>())
            {
                if(!Matches(block))continue;
                foreach (var row in Rows(block["issues"]).Concat(Rows(block["conflicts"]))
                    .Concat(Rows(block["preliminary_conflicts"])).Concat(Rows(block["opening_width_conflicts"]))
                    .Concat(Rows((block["interfloor_review"] as JObject)?["conflicts"])))
                {
                    var item = Describe(row);
                    if (item.ElementId == null && row["panel_ids"] is JArray panels)
                    {
                        var geometry = block["geometry_result"] ?? preview?["geometry_result"] ?? result["geometry_result"];
                        var candidates = Rows(geometry?["groups"]).SelectMany(g => Rows(g["candidates"]));
                        var idsInPlan = new HashSet<string>(panels.Values<string>());
                        var selected = candidates.FirstOrDefault(c => Rows(c["panel_dimensions"])
                            .Select((panel,index) => (string)c["candidate_id"]+":"+index).Any(idsInPlan.Contains));
                        item.ElementId = (string)(selected?["source_ids"] as JArray)?.First;
                        item.Floor = item.Floor ?? (string)selected?["floor_name"];
                    }
                    var ids = new[] { item.ElementId }.Concat((row["source_ids"] as JArray ?? new JArray())
                        .Values<string>()).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                    if (ids.Count == 0) ids.Add(null);
                    foreach (string id in ids)
                    {
                        if (!seen.Add(id + "|" + item.Code + "|" + item.Detail)) continue;
                        found.Add(new PartitionConflict { ElementId = id, Floor = item.Floor, Code = item.Code,
                            Geometry = item.Geometry, Reason = item.Reason, Detail = item.Detail, Station = item.Station, Point=item.Point });
                    }
                }
            }
            // A trial can exist only by relaxing a condition. These are review items,
            // not infeasibility evidence and never trigger automatic wall joins.
            foreach(var item in TrialConditions(preview ?? inner ?? result))
                if(seen.Add(item.ElementId+"|"+item.Subject+"|"+item.Code+"|"+item.Detail))found.Add(item);
            if (found.Count != 0) return found;
            string state = (string)result["status"] ?? (string)inner?["status"];
            if (ProductionPending(result))
            {
                found.Add(new PartitionConflict { Code="production_tables_required", Reason="模台未设置", Detail=ProductionMessage });
                return found;
            }
            string text = null;
            switch (state)
            {
                case "geometry_search_incomplete": case "search_incomplete": case "search_interrupted":
                case "weight_grid_anchors_incomplete": case "weight_grid_normalization_incomplete":
                case "fixed_weight_incomplete":
                    text = "计算未完成，尚无法判断布置是否需要调整。"; break;
                case "engineering_inputs_pending": case "model_input_incomplete": case "geometry_inputs_missing":
                    text = "模型或项目参数有缺项。可在计算明细中查找缺项。"; break;
                case "finite_domain_infeasible": case "geometry_infeasible": case "no_candidate":
                case "preliminary_review_infeasible": case "weight_grid_candidate_paths_unavailable":
                case "candidate_generation_failed": case "constraint_conflict":
                    text = "当前分缝范围未找到可用组合，报告未指明冲突构件。"; break;
                case "engineering_search_failed": text = "计算执行失败，原因见计算明细。"; break;
            }
            if (text != null) found.Add(new PartitionConflict { Code = state, Reason = "划分结果", Detail = text });
            return found;
        }

        internal static List<PartitionConflict> Compare(JObject before,JObject after,string fingerprint)
        {
            var current=Read(after,fingerprint);
            bool available=(string)before?["status"]=="preview_available";
            if (!available || (string)after?["status"]!="preview_available")
            {
                foreach (var item in current) item.Change=available ? "未完成" : "无基线";
                return current;
            }
            var prior=Read(before,(string)before["geometry_result"]?["source_fingerprint"]);
            bool sameRules=((bool?)before["weight_grid_measurement"]==true)==((bool?)after["weight_grid_measurement"]==true);
            bool Related(PartitionConflict old,PartitionConflict now) =>
                old.ElementId==now.ElementId && old.Code==now.Code && old.Subject==now.Subject &&
                (old.Point??Array.Empty<double>()).SequenceEqual(now.Point??Array.Empty<double>()) && old.Station==now.Station;
            // Match by the affected opening/member and rule first. Identical
            // counts on opposite sides of a floor do not cancel each other out.
            foreach (var item in current)
            {
                var old=prior.Where(p=>Related(p,item)).OrderByDescending(p=>p.Detail==item.Detail).FirstOrDefault();
                if(old==null) { item.Change=sameRules ? "新增" : "本轮"; continue; }
                prior.Remove(old);
                item.PreviousDetail=old.Detail;
                item.Change="保留";
            }
            foreach (var old in prior)
            {
                old.PreviousDetail=old.Detail;
                bool unknown=!sameRules || old.Code=="conditional_node_choices" ||
                    (old.Code=="pending_laps" && after["preliminary_review"]?["laps"]==null) ||
                    (old.Code=="pending_production" && after["preliminary_review"]?["production"]==null);
                old.Change=unknown ? "未核" : "已消除";
                current.Add(old);
            }
            return current.OrderBy(i=>i.Change=="新增" ? 0 : i.Change=="已消除" ? 2 : 1).ToList();
        }

        private static double[] XY(JToken token)
        {
            if (!(token is JArray pt) || pt.Count < 2 || pt.Take(2).Any(p=>p.Type!=JTokenType.Float && p.Type!=JTokenType.Integer)) return null;
            return new[]{ (double)pt[0], (double)pt[1] };
        }
        private static IEnumerable<PartitionConflict> TrialConditions(JObject preview)
        {
            foreach(var row in Rows(preview["construction_pending"]))
            {
                var issue=Describe(row);
                issue.Geometry=false;
                issue.Reason="墙顶构造待核";
                issue.Detail=issue.Detail.Replace("LapWidth","搭接宽度").Replace("LapDepth","搭接深度").Replace("ParapetWallHeight","女儿墙高度");
                yield return issue;
            }
            foreach(var pending in (preview["pending_preliminary_modules"] as JArray ?? new JArray()).OfType<JValue>())
            {
                string module=(string)pending;
                if(module=="laps")
                {
                    var locations=Rows(preview["preliminary_review"]?["laps"]?["location_details"])
                        .Where(d=>(string)d["status"]=="data_incomplete" && (string)d["slab"]?["source_id"]!=null)
                        .GroupBy(d=>(string)d["slab"]["source_id"]).ToList();
                    foreach(var group in locations)
                    {
                        var points=group.SelectMany(d=>Rows(d["locations"])).ToList();
                        bool missing=points.Any(r=>(string)r["reason"]=="actual_support_edge_snapshot");
                        yield return new PartitionConflict { Code="pending_laps",Reason="板边搭接待核",ElementId=group.Key,
                            Floor=(string)group.First()["floor_name"],
                            Point=points.Select(r=>XY(r["location_xy_mm"])).FirstOrDefault(pt=>pt!=null),
                            Detail=(missing?"板边支承资料不完整。":"搭接尺寸尚未核定。")+"涉及 "+group.Count()+" 块楼板，核对支承墙、接触宽度和安装缝。" };
                    }
                    if(locations.Count>0)continue;
                }
                yield return new PartitionConflict { Code="pending_"+module,
                    Reason=module=="laps"?"板边搭接待核":module=="production"?"模台待核":module=="interfloor"?"层间对缝待核":"构造初核未完成",
                    Detail=module=="laps"?"核对支承边、墙顶构造和板端净搁置。":module=="production"?"核对模台可用尺寸和构件生产条件。":
                        module=="interfloor"?"核对相邻楼层的墙段和接缝位置。":"缺少初核条件，请查看计算明细。" };
            }
            foreach (string key in new[] {"opening_relaxations","node_end_relaxations","wall_relaxations","conditional_node_choices"})
            foreach (var row in Rows(preview[key]))
            {
                var item = new PartitionConflict {
                    Code=key, Floor=(string)row["floor_name"] ?? (string)row["floor_id"],
                    Subject=(string)row["opening_id"] ?? (string)row["node_id"] ??
                        string.Join(",",(row["source_ids"] as JArray ?? new JArray()).Values<string>().OrderBy(x=>x,StringComparer.Ordinal)),
                    ElementId=(string)(row["source_ids"] as JArray)?.First ?? (string)row["wall_id"] ??
                        (string)row["opening_id"] ?? (string)row["element_id"],
                    Point=XY(row["seam_xy_mm"] ?? row["node_xy_mm"])
                };
                if (key=="opening_relaxations")
                {
                    item.Reason="洞边净距放宽";
                    item.Detail=(double?)row["actual_clearance_mm"] is double actual && (double?)row["strict_clearance_mm"] is double required
                        ? "洞边至板缝 "+Mm(actual)+"，原要求 "+Mm(required)+"，少 "+Mm(Math.Max(0,required-actual))+"。"
                        : "洞边至板缝的净距小于原要求。";
                }
                else if (key=="wall_relaxations")
                {
                    item.Reason="余尺板超限";
                    item.Detail="该段连续墙使用 "+row["actual_exception_count"]+" 块余尺板，原上限 "+row["strict_maximum"]+" 块。";
                }
                else if (key=="node_end_relaxations")
                {
                    item.Reason="节点端距放宽";
                    var minimum=(row["end_clearances_mm"] as JObject)?.Properties().Select(p=>(double?)p.Value).Min();
                    item.Detail=minimum.HasValue ? "节点最小端距 "+Mm(minimum.Value)+"，低于原条件。" : "本次试排放宽了节点端距。";
                }
                else
                {
                    item.Reason="异高节点待核";
                    item.Detail="该处采用 "+row["pattern_id"]+"，核对墙顶标高和连接空间。";
                }
                if (item.Point!=null) item.Detail+=" 位置 ("+item.Point[0].ToString("0.#")+", "+item.Point[1].ToString("0.#")+") mm。";
                yield return item;
            }
        }

        private static PartitionConflict Describe(JObject row)
        {
            var issue = new PartitionConflict {
                ElementId = (string)row["element_id"] ?? (string)row["slab_id"] ?? (string)row["wall_id"]
                    ?? (string)row["opening_id"] ?? (string)row["source_id"],
                Floor = (string)row["floor_name"] ?? (string)row["floor_id"],
                Code = (string)row["reason"] ?? (string)row["rule"] ?? (row["unmatched_upper"]!=null ? "interfloor" : "unclassified"),
                Point = XY(row["seam_xy_mm"] ?? row["node_xy_mm"] ?? (row["unmatched_upper"] as JArray)?.First),
                Reason = "划分条件待核",
                Detail = (string)row["message"] ?? "请核对计算明细中的构件条件。"
            };
            double? width = (double?)row["minimum_actual_panel_width_mm"];
            double? limit = (double?)row["wall_nominal_width_limit_mm"];
            if (width.HasValue && limit.HasValue && width > limit)
            {
                issue.Code = "opening_width";
                issue.Geometry = true;
                issue.Reason = "洞口所在墙板超宽";
                issue.Detail = "按洞边净距至少需要 " + Mm(width.Value) + "，板宽上限 " + Mm(limit.Value)
                    + "，超出 " + Mm(width.Value - limit.Value) + "。仅移动洞口无法消除这一差值。";
                return issue;
            }
            var continuous = Rows(row["continuous_opening_conflicts"])
                .Where(o => (double?)o["minimum_host_panel_width_mm"] > (double?)o["maximum_panel_width_mm"])
                .OrderBy(o => (double)o["minimum_host_panel_width_mm"] - (double)o["maximum_panel_width_mm"]).FirstOrDefault();
            var nodes = Rows(row["through_node_clearance_rejections"]).ToList();
            if (continuous != null)
            {
                issue.Geometry = true;
                issue.Reason = "洞边与分缝冲突";
                double minimum = (double)continuous["minimum_host_panel_width_mm"];
                double maximum = (double)continuous["maximum_panel_width_mm"];
                var interval = continuous["forbidden_cut_interval_mm"] as JArray;
                if (interval?.Count == 2) issue.Station = ((double)interval[0]+(double)interval[1])/2;
                issue.Detail = (interval?.Count == 2 ? "距墙起点 " + Mm((double)interval[0]) + " 至 " + Mm((double)interval[1]) + " 不能分缝。" : "")
                    + "该节点组合需板宽 " + Mm(minimum) + "，超过上限 " + Mm(maximum) + "。核对洞边墙肢和端部节点。";
            }
            else if (nodes.Count > 0)
            {
                issue.Geometry = true;
                issue.Reason = "节点附近无法分缝";
                var node = nodes[0];
                issue.Station = (double?)node["center_station_mm"];
                issue.Detail = (string)node["node_type"] + " 形节点"
                    + (node["center_station_mm"] == null ? "" : "距墙起点 " + Mm((double)node["center_station_mm"]))
                    + "。当前贯通方式下未找到连续分缝组合，请核对墙端净距及相交墙的位置。";
            }
            else switch (issue.Code)
            {
                case "geometry_field_missing_or_invalid":
                    string field = (string)row["field"];
                    if (field=="LayoutSpanDirection")
                    {
                        issue.Geometry=true; issue.Reason="跨向未定"; issue.Detail="板区没有有效跨向，需按支承边确定分格方向。";
                    }
                    else
                    {
                        issue.Reason="构件参数缺项"; issue.Detail="核对构件的 "+(field ?? "几何参数")+"。";
                    }
                    break;
                case "interfloor":
                    issue.Reason="上下层分缝未对齐";
                    issue.Detail="核对上层分缝位置及下层墙段。" + (issue.Point==null?"":" 位置 ("+issue.Point[0].ToString("0.#")+", "+issue.Point[1].ToString("0.#")+") mm。");
                    break;
                case "no_compact_geometry_path": case "no_candidate_path": case "no_feasible_partition":
                    issue.Geometry = true;
                    issue.Reason = "无法连续分缝";
                    issue.Detail = (row["length_mm"] == null ? "" : "分格长度 " + Mm((double)row["length_mm"]) + "。")
                        + "核对分格方向、端部余量与可用板宽。"; break;
                case "no_configured_table_fits_actual_panel_even_after_90_degree_rotation":
                    issue.Reason = (string)row["category"] == "slab" ? "楼板超出模台尺寸" : "墙板超出模台尺寸";
                    var dims = (row["actual_dimensions_mm"] as JArray)?.Values<double>().ToList();
                    issue.Detail = (dims?.Count >= 2 ? "板体实尺寸 " + dims[0].ToString("0.##") + " × " + Mm(dims[1]) + "，" : "")
                        + "旋转 90° 后仍无适用模台。核对模台净尺寸或调整分板。";
                    issue.Geometry = true;
                    break;
                case "existing_slab_support_relations_missing": case "slab_support_missing":
                case "missing_span_direction": case "slab_span_direction_missing": case "model_span_direction_missing":
                    issue.Geometry = true; issue.Reason = "板边支承待核";
                    issue.Detail = "核对跨向、支承墙和板底标高。"; break;
                case "wall_construction_requires_review": issue.Reason = "墙顶构造待核"; break;
                case "opening_host_ambiguous_or_missing":
                    issue.Reason = "洞口归属待核"; issue.Detail = "未能唯一匹配宿主墙，核对洞口端点及所在楼层。"; break;
                case "source_node_decomposition_unavailable":
                    issue.Reason = "墙交接节点待核"; issue.Detail = "该节点尚无对应的划分方式。核对交接墙段和节点范围。"; break;
                default:
                    if (row["message"] == null && issue.Code != "unclassified") issue.Detail += "（" + issue.Code + "）";
                    break;
            }
            return issue;
        }
    }
}
