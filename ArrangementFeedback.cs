using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class FeedbackLimits
    {
        // Geometric screening values from candidate_rules.py, not a structural capacity check.
        public double MinimumWidth { get; set; } = 600;
        public double MaximumSlabWidth { get; set; } = 3000;
        public double Joint { get; set; } = 10;
        public double EndGap { get; set; } = 5;
        public double InstallationGap { get; set; } = 5;
        public double? MaximumSpan { get; set; }
        // Keep wall limits distinct from the selected slab domain. These are
        // solver limits in mm, not structural design capacities.
        internal const double CompactSpanLimit = 9000;
        internal const double WeightedSlabMinimum = 900;
        internal bool WeightedSlabs;
        internal string OperationLabel;
        internal double SlabMinimum => WeightedSlabs ? Math.Max(MinimumWidth,WeightedSlabMinimum) : MinimumWidth;
        internal double SpanLimit => Math.Min(MaximumSpan ?? CompactSpanLimit,CompactSpanLimit);
        private List<double[]> netTables=new List<double[]>();
        internal bool TablesPending { get; private set; }
        internal FeedbackLimits WithSpan(double? span)
        {
            var copy=(FeedbackLimits)MemberwiseClone();
            copy.MaximumSpan=span;
            return copy;
        }

        internal void SetProductionTables(JArray tables)
        {
            var valid=new List<double[]>();
            foreach(var t in (tables??new JArray()).OfType<JObject>())
            {
                if((string)t["category"]!="slab")continue;
                double? length=(double?)t["length_mm"]-(double?)t["left_mm"]-(double?)t["right_mm"];
                double? width=(double?)t["width_mm"]-(double?)t["front_mm"]-(double?)t["back_mm"];
                if(!(length>0 && width>0)) { valid.Clear();break; }
                valid.Add(new[]{length.Value,width.Value});
            }
            netTables=valid;
            TablesPending=valid.Count==0;
        }

        // Only screen complete project data. The solver checks each actual
        // panel and all other manufacturing constraints after the cuts are known.
        internal double? TableWidth(double span)
        {
            if(netTables.Count==0)return null;
            return netTables.Max(t=>Math.Max(t[0]>=span?t[1]:0,t[1]>=span?t[0]:0));
        }
        internal double LongestTable => netTables.Select(t=>Math.Max(t[0],t[1])).DefaultIfEmpty().Max();
        internal void Check()
        {
            if (new[] { MinimumWidth, MaximumSlabWidth, Joint, EndGap, InstallationGap, MaximumSpan ?? 1 }
                .Any(x => !StructuralLayoutWorkflow.Finite(x) || x < 0) ||
                MinimumWidth <= 0 || MaximumSlabWidth < MinimumWidth || MaximumSpan <= 0)
                throw new ArgumentException("检查板宽、缝宽和限跨，尺寸单位为 mm。");
        }
    }

    public sealed class LayoutChange
    {
        public string Kind { get; internal set; }
        public string MemberId { get; internal set; }
        public string SecondId { get; internal set; }
        public string FloorId { get; internal set; }
        public string Floor { get; internal set; }
        public string Member { get; internal set; }
        public string Title { get; internal set; }
        public string Cause { get; internal set; }
        public string Before { get; internal set; }
        public string After { get; internal set; }
        public string Impact { get; internal set; }
        public string Direction { get; internal set; }
        public bool CanApply => Kind != "review";
        public string ReviewChange { get; internal set; }
        public string ReviewMark => ReviewChange == "已消除" ? "消除" :
            ReviewChange == "新增" || ReviewChange == "保留" || ReviewChange == "未核" ? ReviewChange : "待核";
        public bool ReviewOnly => !CanApply;
        internal bool KeepAfterTrial;
        internal string ComparisonDirection;
        public bool IsRepair { get; internal set; }
        internal double[] Cuts = Array.Empty<double>();
        internal double? Station;
        internal double[] Point;
        internal string[] Children = Array.Empty<string>();
        internal int Priority;
        internal double Length;
        internal IEnumerable<string> Affected => new[] { MemberId, SecondId }.Where(id => id != null);
    }

    public sealed class LayoutAssessment
    {
        public List<LayoutChange> Options { get; internal set; } = new List<LayoutChange>();
        public string SchemeStamp { get; internal set; }
        public bool Live { get; internal set; }
        internal string ArchitectureStamp;
        internal FeedbackLimits Limits;
        internal ArrangementScheme Baseline;
        internal ArchitecturalProject Project;
        internal Dictionary<string,string> NativeToMember;
        public List<LayoutChange> Suggested()
        {
            var used = new HashSet<string>();
            var result = new List<LayoutChange>();
            foreach (var option in Options.Where(x => x.IsRepair && x.CanApply).OrderBy(x => x.Priority).ThenBy(x => x.Length))
            {
                if (option.Affected.Any(used.Contains)) continue;
                used.UnionWith(option.Affected);
                result.Add(option);
            }
            return result;
        }
        public ArrangementScheme Preview(IEnumerable<LayoutChange> selection)
        {
            var copy = ArrangementFeedback.Copy(Baseline);
            var used = new HashSet<string>();
            foreach (var option in selection)
            {
                if (!Options.Contains(option) || !option.CanApply || option.Affected.Any(used.Contains))
                    throw new InvalidOperationException("同一构件只能选一种调整方式。");
                used.UnionWith(option.Affected);
                ArrangementFeedback.ApplyOne(Project, copy, option);
            }
            if (used.Count == 0) throw new InvalidOperationException("请选择要调整的构件。");
            copy.ConfirmedStamp = null;
            copy.AdjustmentsAccepted = false;
            return copy;
        }
        public ArrangementScheme CreateScheme(ArchitecturalProject project, ArrangementScheme current, IEnumerable<LayoutChange> selection)
        {
            if (Live || project != Project || !ArchitecturalWorkflow.ArchitectureCurrent(project)
                || ArchitecturalWorkflow.Stamp(project) != ArchitectureStamp || ArrangementEngine.Stamp(current) != SchemeStamp)
                throw new InvalidOperationException("建筑输入或布置已变更，请重新研判。");
            var changes = selection.ToList();
            var next = Preview(changes);
            var oldIssues = new HashSet<string>(ArrangementEngine.Check(project, current).Where(i => i.Blocking)
                .Select(i => i.MemberId + "|" + i.Message));
            var added = ArrangementEngine.Check(project, next).FirstOrDefault(i => i.Blocking && !oldIssues.Contains(i.MemberId + "|" + i.Message));
            if (added != null) throw new InvalidOperationException("调整产生新问题。" + added.Message);
            foreach (var m in next.Members.Where(m => m.Kind == "slab" && m.Included &&
                changes.Any(c => c.MemberId == m.Id || c.Children.Contains(m.Id))))
                if (!ArrangementFeedback.CheckSpan(project, next, m, m.Direction, Limits).Ok)
                    throw new InvalidOperationException(m.Name + " 的组合调整未通过支承与分格复核。");
            next.Id = Guid.NewGuid().ToString();
            next.Name = current.Name + " · 调整 " + ((project.Structure?.Schemes.Count ?? 0) + 1);
            return next;
        }
    }

    public static class ArrangementFeedback
    {
        internal static ArrangementScheme Copy(ArrangementScheme source) =>
            JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(source));

        internal sealed class SpanCheck
        {
            internal string Direction, Description, Problem;
            internal double Length, Width;
            internal int Strips;
            internal bool Pending;
            internal bool Ok => Problem == null;
        }
        private static string Mm(double value) => PartitionDiagnostics.Mm(value);
        private static double Min(double[] g, int axis) => g.Where((v,i) => i % 2 == axis).Min();
        private static double Max(double[] g, int axis) => g.Where((v,i) => i % 2 == axis).Max();
        private static string Label(ArrangementMember m) => string.IsNullOrWhiteSpace(m.Name) ?
            (m.Kind == "wall" ? "墙 " : "板区 ") + m.Id.Substring(0, Math.Min(8, m.Id.Length)) : m.Name;

        // Only a continuous wall parallel to a long side consumes its end gap.
        // A perpendicular wall touching a corner is not side backing.
        private static int BackedSides(ArchitecturalProject project, ArrangementScheme scheme, ArrangementMember slab,
            int axis, double start, double end)
        {
            var sides = ArrangementEngine.Supports(project,scheme,slab,axis == 0 ? "Y" : "X").Edges;
            int covered = 0;
            var ids = new HashSet<string>(sides.SelectMany(e => e.Spans).Select(s => s.WallId));
            var parallel = new HashSet<string>(scheme.Members.Where(m => ids.Contains(m.Id)).Where(m => {
                var line = ArrangementEngine.Geometry(scheme,m);
                return line.Length == 4 && Math.Abs(line[1-axis] - line[3-axis]) <= 1e-6;
            }).Select(m => m.Id));
            foreach (var edge in sides)
            {
                double until = start;
                foreach (var span in edge.Spans.Where(r => parallel.Contains(r.WallId)).OrderBy(r => r.Start))
                {
                    if (span.Start > until + 1e-6) break;
                    until = Math.Max(until,span.End);
                }
                if (until >= end - 1e-6) covered++;
            }
            return covered;
        }

        internal static SpanCheck CheckSpan(ArchitecturalProject p, ArrangementScheme s, ArrangementMember m, string direction, FeedbackLimits limits)
        {
            var c = new SpanCheck { Direction = direction };
            var g = ArrangementEngine.Geometry(s, m);
            if (!ArrangementEngine.Rectangle(g) || (direction != "X" && direction != "Y"))
            {
                c.Problem = c.Description = !ArrangementEngine.Rectangle(g) ? "非矩形板区" : "跨向未定";
                return c;
            }
            int axis = direction == "X" ? 0 : 1;
            c.Length = Max(g, axis) - Min(g, axis);
            c.Width = Max(g, 1-axis) - Min(g, 1-axis);
            var support = ArrangementEngine.Supports(p, s, m, direction);
            var edges = support.Edges.Where(e => !e.IsCantileverFreeEdge).ToList();
            double net = edges.Select(e => e.MinimumContactWidth ?? 0).DefaultIfEmpty(0).Min() - limits.InstallationGap;
            // The solver bounds nominal widths. Gaps affect the concrete,
            // never the nominal width used to decide whether a cut is possible.
            c.Strips = Math.Max(1,(int)Math.Ceiling((c.Width - 1e-6) / limits.MaximumSlabWidth));
            int backed = limits.EndGap > 0 ? BackedSides(p,s,m,axis,Min(g,axis),Max(g,axis)) : 0;
            double clear=c.Width-backed*limits.EndGap;
            double? tableWidth=limits.TableWidth(c.Length);
            int forTable = tableWidth > 0 ?
                Math.Max(1,(int)Math.Ceiling((clear+limits.Joint-1e-6)/(tableWidth.Value+limits.Joint))) : 0;
            int nominalMinimum=c.Strips;
            c.Strips=Math.Max(c.Strips,forTable);
            double nominal = c.Width / c.Strips;
            double actual = (clear - (c.Strips-1)*limits.Joint) / c.Strips;
            var floor = s.Floors.First(f => f.SourceId == m.FloorId);
            double uncovered=edges.Sum(e=>Math.Max(0,e.Length-e.CoveredLength));
            if (!support.CandidateComplete)
                c.Problem = "缺支承 " + Mm(Math.Max(uncovered,support.MissingEdges.Sum(z => Math.Abs(z[0]-z[2]) + Math.Abs(z[1]-z[3]))));
            else if (!support.Complete) { c.Pending=true; c.Problem="洞口标高未核定"; }
            else if (uncovered>1e-6) c.Problem="板边存在 "+Mm(uncovered)+" 支承缺口";
            else if (!(m.Thickness > 0) || !(floor.Top > floor.Bottom)) { c.Pending=true; c.Problem="板厚或标高待补"; }
            else if (edges.Count==0 || edges.Any(e => !e.WidthKnown || !e.MinimumContactWidth.HasValue)) { c.Pending=true; c.Problem="接触宽度待核"; }
            else if (net <= 0 || net + 1e-6 < m.RequiredBearing) c.Problem = "净搁置 " + Mm(net) + " 不足";
            else if (c.Length > limits.SpanLimit + 1e-6)
                c.Problem = (limits.SpanLimit < FeedbackLimits.CompactSpanLimit ? "超过设定限跨 " : "超过划分程序限跨 ") + Mm(limits.SpanLimit);
            else if (tableWidth==0)
                c.Problem="跨度超过模台最大净长 "+Mm(limits.LongestTable)+"，差 "+Mm(c.Length-limits.LongestTable);
            else if (forTable>nominalMinimum && nominal+1e-6<limits.SlabMinimum)
                c.Problem="模台可用净宽 "+Mm(tableWidth.Value)+"，至少需 "+forTable+" 块，名义板宽不足 "+Mm(limits.SlabMinimum);
            else if (nominal + 1e-6 < limits.SlabMinimum)
                c.Problem = "名义板宽 " + Mm(nominal) + "，小于" + (limits.WeightedSlabs ? "加权划分下限 " : "下限 ") + Mm(limits.SlabMinimum) + "，差 " + Mm(limits.SlabMinimum-nominal);
            else if (actual <= 0) c.Problem = "拼缝和侧边预留超过可用分格宽度";
            c.Description = direction + " 向 · 跨 " + Mm(c.Length) + " · " +
                (c.Problem ?? "最小净搁置 " + Mm(net) + " · 估计 " + c.Strips + " 块，平均实宽 " + Mm(actual));
            return c;
        }

        public static LayoutAssessment Analyze(ArchitecturalProject project, ArrangementScheme scheme, FeedbackLimits limits,
            IEnumerable<PartitionConflict> conflicts = null, IDictionary<string,string> nativeToMember = null, bool live = false)
        {
            if (project == null || scheme == null) throw new ArgumentException("尚未读取结构布置。");
            limits.Check();
            var state = new LayoutAssessment {
                Project = project, Baseline = Copy(scheme), SchemeStamp = ArrangementEngine.Stamp(scheme), Live = live,
                Limits = limits, ArchitectureStamp = live ? null : ArchitecturalWorkflow.Stamp(project),
                NativeToMember = new Dictionary<string,string>(nativeToMember ?? new Dictionary<string,string>())
            };
            var s = state.Baseline;
            if (!live && (s.InputStamp != state.ArchitectureStamp || !ArchitecturalWorkflow.ArchitectureCurrent(project)))
                throw new InvalidOperationException("建筑输入发生变化，请先更新布置的建筑来源。");
            var members = ArrangementEngine.LayoutMembers(project, s).Where(m => m.Included).ToList();
            var issues = (conflicts ?? Enumerable.Empty<PartitionConflict>()).ToList();
            string MemberId(string id) => id != null && state.NativeToMember.TryGetValue(id, out string mid) ? mid : id;
            state.Options.AddRange(ReviewRows(state,issues));
            foreach (var m in members)
            {
                var floor = s.Floors.Single(f => f.SourceId == m.FloorId);
                var geometry = ArrangementEngine.Geometry(s, m);
                var related = issues.Where(i=>i.Geometry && MemberId(i.ElementId)==m.Id).ToList();
                var problem = related.OrderByDescending(i=>i.Code=="no_compact_geometry_path" || i.Code=="opening_width")
                    .FirstOrDefault();
                LayoutChange Item(string kind, string title, string reason, string original, string adjusted, string impact)
                {
                    return new LayoutChange { Kind = kind, Title = title, MemberId = m.Id, Member = Label(m), Floor = floor.Name,
                        FloorId = m.FloorId, Before = original, After = adjusted, Cause = reason, Impact = impact,
                        IsRepair = kind != "review", Priority = kind == "review" ? 9 : 0, KeepAfterTrial=kind=="review" };
                }
                if (m.Kind == "wall")
                {
                    if (live || m.Locked || m.StructuralRole != "Bearing" || geometry.Length != 4) continue;
                    double width = Math.Sqrt(Math.Pow(geometry[2]-geometry[0],2)+Math.Pow(geometry[3]-geometry[1],2));
                    if (problem == null && width + 1e-6 >= limits.MinimumWidth) continue;
                    bool joined = false;
                    foreach (var other in members.Where(w => w.Kind == "wall" && w != m && w.FloorId == m.FloorId
                        && !w.Locked && SameConstruction(m,w)))
                    {
                        if (state.Options.Any(o => o.Kind == "merge" && o.MemberId == other.Id && o.SecondId == m.Id)) continue;
                        var z = ArrangementEngine.Geometry(s, other);
                        if (z.Length != 4 || !Touching(geometry, z)) continue;
                        double combined = width + Math.Sqrt(Math.Pow(z[2]-z[0],2)+Math.Pow(z[3]-z[1],2));
                        if (combined + 1e-6 < limits.MinimumWidth) continue;
                        var change = Item("merge", "合并共线墙", problem?.Detail ?? "单段墙长小于最小板宽 " + Mm(limits.MinimumWidth) + "。",
                            Label(m) + " " + Mm(width) + "、" + Label(other) + " " + Mm(combined-width),
                            "连续墙长 " + Mm(combined), "保留墙轴线、洞口和材料，重排竖缝并复核节点。");
                        change.SecondId = other.Id;
                        change.Priority = 2;
                        change.Length = combined;
                        state.Options.Add(change);
                        joined = true;
                    }
                    if (!joined && problem == null && !state.Options.Any(o => o.SecondId == m.Id))
                        state.Options.Add(Item("review", "墙段较短", "墙长 " + Mm(width) + "，没有可合并的同构造共线墙。", Mm(width),
                            "保留原墙", "核对邻墙交接及洞口边界。"));
                    continue;
                }
                if (m.Kind != "slab") continue;
                if (!ArrangementEngine.Rectangle(geometry))
                {
                    state.Options.Add(Item("review", "非矩形板区", "需先核对轮廓与楼板洞口。", "原轮廓", "保留原板区", "可在布置中分区。"));
                    continue;
                }
                var before = CheckSpan(project,s,m,m.Direction,limits);
                if (before.Pending)
                {
                    state.Options.Add(Item("review","支承条件待补",before.Problem,before.Description,"保留原跨向",
                        "补齐缺项后重新检查板边支承。"));
                    continue;
                }
                bool repair = problem != null || !before.Ok;
                if (m.Locked || m.DirectionLocked || !string.IsNullOrWhiteSpace(m.CantileverRootEdge) || m.BearingReviewed)
                {
                    if (repair) state.Options.Add(Item("review","保留已定条件", m.Locked ? "构件已锁定。" :
                        m.DirectionLocked ? "已指定人工跨向。" : m.BearingReviewed ? "支承构造已核定。" : "悬挑根边已指定。",
                        before.Description,"保留原板区","如需调整，请在结构布置中复核所选条件。"));
                    continue;
                }
                int start = state.Options.Count;
                var cause = problem?.Detail ?? before.Problem;
                SpanCheck rejected = null;
                if(before.Width>0 && before.Width+1e-6<limits.SlabMinimum)
                    cause="分格长度 "+Mm(before.Width)+"，小于"+(limits.WeightedSlabs?"加权划分":"")+"最小名义板宽 "+Mm(limits.SlabMinimum)+"，差 "+Mm(limits.SlabMinimum-before.Width)+"。";
                foreach (var dir in new[]{"X","Y"}.Where(d => d != m.Direction))
                {
                    var after = CheckSpan(project,s,m,dir,limits);
                    if (!after.Ok) { if(rejected==null || after.Width>rejected.Width)rejected=after; continue; }
                    if (!repair && (after.Strips >= before.Strips || issues.Any(i=>i.Geometry))) continue;
                    var change = Item("direction", "改为 "+dir+" 向", cause ?? "另一跨向可减少分格数量。", before.Description, after.Description,
                        "板区边界不变。受力方向改变，需复核荷载、配筋和连接。");
                    change.Direction = dir;
                    change.Length = after.Length;
                    change.IsRepair = repair;
                    change.Priority = repair ? 0 : 5;
                    state.Options.Add(change);
                }
                if (repair && !live)
                {
                    foreach (var w in s.Members.Where(w => !w.Included && !w.Locked && w.Kind == "wall" && w.FloorId == m.FloorId
                        && w.StructuralRole == "Bearing" && w.Thickness > 0 && w.SeismicGrade.HasValue && !string.IsNullOrEmpty(w.Material)))
                    {
                        var trial = Copy(s);
                        var wall = trial.Members.First(v => v.Id == w.Id);
                        wall.Included = true;
                        var slab = trial.Members.First(v => v.Id == m.Id);
                        var spans = new[] {"X","Y"}.Select(d => CheckSpan(project,trial,slab,d,limits)).Where(c => c.Ok &&
                            ArrangementEngine.Supports(project,trial,slab,c.Direction).WallIds.Contains(w.Id)).OrderBy(c => c.Length);
                        var span = spans.FirstOrDefault();
                        if (span == null || ArrangementEngine.Check(project,trial).Any(i => i.Blocking && i.MemberId == w.Id)) continue;
                        var change = Item("restore", "恢复支承墙", cause, before.Description,
                            "纳入 " + Label(w) + "，" + span.Description, "仅恢复原有承重墙。复核上下层对位、墙底传力和基础。");
                        change.SecondId = w.Id;
                        change.Direction = span.Direction;
                        change.Priority = 3;
                        change.Length = span.Length;
                        state.Options.Add(change);
                    }
                    foreach (var set in InteriorSupports(s,m,geometry).GroupBy(t=>t.Item1))
                    {
                        foreach (var parts in SupportedPartitions(project,s,m,set.Key,set.Select(t=>t.Item2),limits))
                        {
                            var spans=parts.Skip(1).Select((end,i)=>end-parts[i]).ToList();
                            var change = Item("split","沿支承墙分区",cause,before.Description,
                                set.Key+" 向 "+spans.Count+" 跨，"+string.Join("、",spans.Select(Mm)),
                                "沿已有支承墙分为 "+spans.Count+" 个板区，复核中间支座、板缝和墙顶连接。");
                            change.Direction = set.Key;
                            change.Cuts = parts.Skip(1).Take(parts.Length-2).ToArray();
                            change.Children = change.Cuts.Select(c=>Guid.NewGuid().ToString()).ToArray();
                            change.Priority = 1;
                            change.Length = spans.Max();
                            state.Options.Add(change);
                        }
                    }
                }
                if (repair && state.Options.Count == start && (problem == null || rejected != null))
                {
                    var retained=Item("review",rejected==null?"板区待核":"改向受限",cause,before.Description,
                        rejected?.Description ?? "保留原板区","保留原跨向。核对支承墙、板区边界和标高。");
                    retained.ComparisonDirection=rejected?.Direction;
                    state.Options.Add(retained);
                }
            }
            var levels = s.Floors.ToDictionary(f=>f.SourceId,f=>f.Bottom??0);
            state.Options = state.Options.OrderBy(o => o.Priority).ThenBy(o=>o.FloorId!=null && levels.TryGetValue(o.FloorId,out double z)?z:double.MaxValue)
                .ThenBy(o => o.Floor).ThenBy(o => o.Member).ThenBy(o => o.Length).ToList();
            return state;
        }

        internal static IEnumerable<LayoutChange> ReviewRows(LayoutAssessment state,IEnumerable<PartitionConflict> issues)
        {
            var s=state.Baseline;
            var project=state.Project;
            var members=ArrangementEngine.LayoutMembers(project,s).Where(m=>m.Included).ToList();
            foreach(var issue in issues)
            {
                string id=issue.ElementId;
                if (id!=null && state.NativeToMember.TryGetValue(id,out string linked)) id=linked;
                var m = members.FirstOrDefault(x=>x.Id==id);
                if (m==null && id!=null) m=members.FirstOrDefault(x=>x.Kind=="wall" && ArrangementEngine.Openings(project,x).Any(o=>o.Id==id));
                var floor=s.Floors.FirstOrDefault(f=>f.SourceId==m?.FloorId)
                    ?? s.Floors.FirstOrDefault(f=>f.SourceId==issue.Floor||f.Name==issue.Floor);
                yield return new LayoutChange { Kind="review", MemberId=m?.Id, FloorId=floor?.SourceId,
                    Member=m!=null ? Label(m) : (issue.ElementId==null ? "全楼" : "待定位"),
                    Floor=floor?.Name ?? issue.Floor ?? "全楼",
                    ReviewChange=issue.Change,Title=issue.Reason,Cause=issue.Detail,Station=issue.Station,Point=issue.Point,
                    Before=issue.PreviousDetail ?? (m==null?"本轮计算":Label(m)+"  "+Coordinates(s,m)),
                    After=issue.Change=="已消除" ? "本轮未再出现" : issue.Change=="未核" ? "本轮条件不同，未核定" :
                        issue.Change=="无基线" ? "原布置无可比较结果" : issue.Change!=null ? "本次试排需复核" : "保留原布置",
                    Impact=issue.Change=="已消除" ? "仅记录本次分缝变化。" : issue.Code=="wall_relaxations" ? "核对非模数板的加工、模具和运输条件。" :
                        issue.Code=="opening_relaxations" ? "核对净墙肢、洞边配筋和连接预留。" : "参照计算明细复核。",
                    Priority=issue.Geometry ? 7 : 9,KeepAfterTrial=string.IsNullOrEmpty(issue.Code) };
            }
        }

        private static string Coordinates(ArrangementScheme s, ArrangementMember m)
        {
            var g = ArrangementEngine.Geometry(s,m);
            return g.Length != 4 ? "" : string.Format("({0:0.#}, {1:0.#}) 至 ({2:0.#}, {3:0.#}) mm",g[0],g[1],g[2],g[3]);
        }

        private static bool SameConstruction(ArrangementMember a, ArrangementMember b) =>
            a.StructuralRole == b.StructuralRole && a.Thickness == b.Thickness && a.Thickness > 0 &&
            !string.IsNullOrEmpty(a.Material) && a.Material == b.Material && a.SeismicGrade == b.SeismicGrade &&
            a.HasNotch == b.HasNotch && a.LapWidth == b.LapWidth && a.LapDepth == b.LapDepth &&
            a.HasParapetWall == b.HasParapetWall && a.ParapetWallHeight == b.ParapetWallHeight &&
            a.HasRabbet == b.HasRabbet && a.RabbetTopWidth == b.RabbetTopWidth && a.RabbetBottomWidth == b.RabbetBottomWidth &&
            a.RabbetDepth == b.RabbetDepth && a.ConnectionType == b.ConnectionType && a.ConnectionBasis == b.ConnectionBasis &&
            a.LevelOffset == b.LevelOffset && a.InstallationSupport == b.InstallationSupport &&
            a.UseCategory == b.UseCategory && a.SuperimposedDeadLoad == b.SuperimposedDeadLoad && a.LiveLoad == b.LiveLoad;

        private static bool Touching(double[] a, double[] b)
        {
            // A drawing tolerance must not silently fill a real gap or straighten a kink.
            const double eps = 1e-6;
            foreach (int i in new[]{0,2})
                foreach (int j in new[]{0,2})
                {
                    if (Math.Abs(a[i]-b[j]) > eps || Math.Abs(a[i+1]-b[j+1]) > eps) continue;
                    double x = a[2-i]-a[i], y = a[3-i]-a[i+1], u = b[2-j]-b[j], v = b[3-j]-b[j+1];
                    if (x*u+y*v < 0 && Math.Abs(x*v-y*u) <= eps * Math.Sqrt(x*x+y*y)) return true;
                }
            return false;
        }

        private static IEnumerable<Tuple<string,double>> InteriorSupports(ArrangementScheme s, ArrangementMember slab, double[] g)
        {
            var floor = s.Floors.Single(f => f.SourceId == slab.FloorId);
            var seen = new HashSet<Tuple<string,double>>();
            foreach (var wall in s.Members.Where(w => w.FloorId == slab.FloorId && ArrangementEngine.LoadBearing(w)))
            {
                var z = ArrangementEngine.Geometry(s,wall);
                if (z.Length != 4) continue;
                for (int axis = 0; axis < 2; axis++)
                {
                    if (Math.Abs(z[axis]-z[axis+2]) > 1e-6 || z[axis] <= Min(g,axis)+ArrangementEngine.Tolerance
                        || z[axis] >= Max(g,axis)-ArrangementEngine.Tolerance || Max(z,1-axis) <= Min(g,1-axis)
                        || Min(z,1-axis) >= Max(g,1-axis)) continue;
                    var cut = Tuple.Create(axis == 0 ? "X" : "Y", z[axis] - (axis == 0 ? floor.OffsetX : floor.OffsetY));
                    if (seen.Add(cut)) yield return cut;
                }
            }
        }

        // A cut is a local support axis. Check the actual two edges of every
        // resulting span, including both faces of an interior support.
        private static IEnumerable<double[]> SupportedPartitions(ArchitecturalProject project, ArrangementScheme scheme,
            ArrangementMember slab, string direction, IEnumerable<double> cuts, FeedbackLimits limits)
        {
            int axis=direction=="X"?0:1;
            var g=ArchitecturalWorkflow.Points(slab.Coordinates);
            var at=new[]{Min(g,axis)}.Concat(cuts.OrderBy(c=>c)).Concat(new[]{Max(g,axis)}).ToArray();
            int last=at.Length-1;
            var probe=JsonConvert.DeserializeObject<ArrangementMember>(JsonConvert.SerializeObject(slab));
            probe.Direction=direction;
            var valid=new Dictionary<Tuple<int,int>,bool>();
            bool CanSpan(int from,int to)
            {
                double length=at[to]-at[from];
                if(length<=ArrangementEngine.Tolerance || length>limits.SpanLimit+1e-6)return false;
                var key=Tuple.Create(from,to);
                if(valid.TryGetValue(key,out bool previous))return previous;
                probe.Coordinates=axis==0 ? ArrangementEngine.RectText(at[from],Min(g,1),at[to],Max(g,1))
                    : ArrangementEngine.RectText(Min(g,0),at[from],Max(g,0),at[to]);
                return valid[key]=CheckSpan(project,scheme,probe,direction,limits).Ok;
            }
            // Keep the individual single-cut options available to the designer.
            bool simple=false;
            for(int mid=1;mid<last;mid++)
            {
                if(!CanSpan(0,mid)||!CanSpan(mid,last))continue;
                simple=true;
                yield return new[]{at[0],at[mid],at[last]};
            }
            if(simple || last<3)yield break;
            // Otherwise solve a forward interval graph. Minimize the number of
            // new supports, then the longest span, without guessing a span limit.
            var count=Enumerable.Repeat(int.MaxValue,at.Length).ToArray();
            var longest=new double[at.Length];
            var prev=new int[at.Length];
            count[0]=0;
            for(int to=1;to<=last;to++)
            {
                for(int from=to-1;from>=0;from--)
                {
                    double length=at[to]-at[from];
                    if(length>limits.SpanLimit+1e-6)break;
                    if((from==0&&to==last) || count[from]==int.MaxValue || count[from]+1>count[to])continue;
                    double max=Math.Max(longest[from],length);
                    if(count[from]+1==count[to] && max>=longest[to])continue;
                    if(!CanSpan(from,to))continue;
                    prev[to]=from;
                    count[to]=count[from]+1;
                    longest[to]=max;
                }
            }
            if(count[last]==int.MaxValue)yield break;
            var path=new double[count[last]+1];
            for(int index=last;index>0;index=prev[index])path[count[index]]=at[index];
            path[0]=at[0];
            yield return path;
        }

        internal static void ApplyOne(ArchitecturalProject p, ArrangementScheme s, LayoutChange change)
        {
            var m = s.Members.Single(x => x.Id == change.MemberId);
            var other = change.SecondId == null ? null : s.Members.Single(x => x.Id == change.SecondId);
            if (m.Locked || other?.Locked == true || (m.Kind == "slab" && (m.DirectionLocked || m.BearingReviewed || m.CantileverRootEdge?.Length > 0)))
                throw new InvalidOperationException("选中构件含有已锁定条件。");
            void Assign(ArrangementMember slab)
            {
                slab.Direction = change.Direction;
                // Retain the user's chosen span on the next automatic refresh.
                slab.DirectionLocked = true;
                slab.Reviewed = slab.BearingReviewed = slab.LoadsReviewed = false;
            }
            switch (change.Kind)
            {
                case "merge":
                    ArrangementEngine.MergeWalls(p,s,new List<ArrangementMember> { m,other });
                    m.Reviewed=m.LoadsReviewed=m.BearingReviewed=false;
                    foreach (var slab in ArrangementEngine.AdjacentSlabs(s,m)) slab.LoadsReviewed = slab.BearingReviewed = slab.Reviewed = false;
                    break;
                case "split":
                    var tail=m;
                    string name=m.Name;
                    for(int i=0;i<change.Cuts.Length;i++)
                    {
                        var child=ArrangementEngine.SplitSlab(s,tail,change.Cuts[i],change.Direction=="X");
                        child.Id=change.Children[i];
                        child.Name=name+" · 分区 "+(i+2);
                        Assign(tail);
                        tail=child;
                    }
                    m.Name=name+" · 分区 1";
                    Assign(tail);
                    break;
                case "restore":
                    other.Included = true;
                    other.Reviewed = other.LoadsReviewed = other.BearingReviewed = false;
                    foreach (var slab in ArrangementEngine.AdjacentSlabs(s,other)) slab.LoadsReviewed = slab.BearingReviewed = slab.Reviewed = false;
                    Assign(m);
                    break;
                case "direction": Assign(m); break;
                default: throw new InvalidOperationException("该项需要人工复核。");
            }
            string note = change.Floor + " " + change.Member + " " + change.Title + "，" + change.After;
            s.AdjustmentNote = string.IsNullOrWhiteSpace(s.AdjustmentNote) ? note : s.AdjustmentNote + Environment.NewLine + note;
        }
    }
}
