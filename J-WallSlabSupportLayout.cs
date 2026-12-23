using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    internal static class CompositeJointClearance
    {
        // D14、D14a 按实体边量距。默认预留已含每侧 20 mm 凹槽，槽宽增大时仍保留 100 mm。
        internal const double Net = 100.0;
        internal const double Allowance = 20.0;
        internal const double Epsilon = 1e-6;
        internal static double Margin(double width, double groove)
            => width / 2 + Net + Math.Max(Allowance, groove);

        // 先按真实边界分段再退让。两端恰好相接时，支承长度不满足严格大于的要求。
        internal static IEnumerable<Tuple<double, double>> Seats(double start, double end, double margin,
            IEnumerable<double> cuts = null)
        {
            double left = start;
            foreach (double right in (cuts ?? Enumerable.Empty<double>()).Where(x => x > start && x < end)
                .OrderBy(x => x).Concat(new[] { end }))
            {
                if (right - left > 2 * margin + Epsilon)
                    yield return Tuple.Create(left + margin, right - margin);
                left = right;
            }
        }
    }

    public partial class Cmd_10_WallSlabJoint
    {
        public partial class WallSlabEngine
        {
            private sealed class SlabSupportPlan
            {
                public readonly Dictionary<string, List<SupportStation>> ByWall = new Dictionary<string, List<SupportStation>>();
                public readonly List<string> Shortages = new List<string>();
                public readonly List<string> WallTopShortages = new List<string>();
                public readonly List<string> MissingUpperIds = new List<string>();
                public int EdgeCount;
                public int MissingStations;
                public int MissingWallStations;
                public IEnumerable<SupportStation> Stations => ByWall.Values.SelectMany(s => s);
                public int SharedCount => ByWall.Values.SelectMany(x => x).Count(s => s.Left != null && s.Right != null);
                public int SupportOnlyCount => ByWall.Values.SelectMany(x => x).Count(s => s.Upper == null);
            }

            private sealed class SupportStation
            {
                public double Offset;
                public SupportSlot Slot;
                public EbWallPanel Upper;
                public EbSlab Left => Slot.Spans.FirstOrDefault(s => s.Left)?.Edge.Slab;
                public EbSlab Right => Slot.Spans.FirstOrDefault(s => !s.Left)?.Edge.Slab;
                public IEnumerable<EbSlab> Slabs => new[] { Left, Right }.Where(s => s != null);
            }

            private sealed class SupportEdge
            {
                public EbSlab Slab;
                public DbPt Start;
                public DbPt Direction;
                public double Length;
                public readonly List<SupportSpan> Spans = new List<SupportSpan>();
                public double Project(DbPt point) => Along(point, Start, Direction);
            }

            private sealed class SupportSpan
            {
                public EbWallPanel Wall;
                public SupportEdge Edge;
                public bool Left;
                public double EdgeOrigin;
                public double EdgeSign;
                public double PhysicalStart;
                public double PhysicalEnd;
                public readonly List<Tuple<double, double>> Intervals = new List<Tuple<double, double>>();
                public readonly List<Tuple<EbWallPanel, double, double>> ThroughRanges = new List<Tuple<EbWallPanel, double, double>>();
                public double OnEdge(double offset) => EdgeOrigin + offset * EdgeSign;
                public double OnWall(double offset) => (offset - EdgeOrigin) / EdgeSign;
            }

            private sealed class SupportChoice
            {
                public SupportSlot Slot;
                public double Offset;
            }

            private sealed class SupportSlot
            {
                public SupportSpan[] Spans;
                public List<Tuple<double, double>> Intervals;
                public EbWallPanel Wall => Spans[0].Wall;
                public bool Covers(SupportEdge edge) => Spans.Any(s => s.Edge == edge);
                public double OnEdge(SupportEdge edge, double offset) => Spans.First(s => s.Edge == edge).OnEdge(offset);
            }

            private sealed class WallJointDemand
            {
                public EbWallPanel Wall;
                public double Length;
                public bool AtBase;
                public readonly List<Tuple<double, double>> Piers = new List<Tuple<double, double>>();
                public readonly List<WallJointRange> Ranges = new List<WallJointRange>();
                public int Minimum => MinimumWallJointGroups(Length);
            }

            private sealed class WallJointRange
            {
                public SupportSlot Slot;
                public EbWallPanel Upper;
                public Tuple<double, double> Interval;
                public double Origin;
                public double Sign = 1;
                public double OnDemand(double offset) => Origin + Sign * offset;
            }

            private sealed class WallJointChoice
            {
                public WallJointRange Range;
                public SupportChoice Choice;
                public double OnDemand => Range.OnDemand(Choice.Offset);
            }

            private sealed class ReservedGroove
            {
                public string WallUid;
                public double Top;
                public double Bottom;
                public DbPt[] Corners;
            }

            private static double Along(DbPt point, DbPt origin, DbPt axis)
                => (point.X - origin.X) * axis.X + (point.Y - origin.Y) * axis.Y;

            private static int MinimumWallJointGroups(double width) => StructuralConnectionAudit.MinimumWallBaseConnectionCount(width);

            private SlabSupportPlan PlanSlabSupports(IEnumerable<EbWallPanel> walls, IEnumerable<EbSlab> slabs,
                Dictionary<string, List<EbWallHole>> holes, double plateWidth, double leg, double groove, double grooveDepth)
            {
                var usableWalls = walls.Where(w => w.ConPts.Count >= 3 &&
                    GMath.Distance2D(w.ConPts[0], w.ConPts[w.ConPts.Count - 2]) > 1).ToList();
                var edges = new List<SupportEdge>();
                foreach (var slab in slabs)
                {
                    var corners = slab.ConPts.Take(4).ToArray();
                    var middle = new DbPt(corners.Average(p => p.X), corners.Average(p => p.Y), 0);
                    var levelWalls = usableWalls.Where(w => w.BotBaseElev < slab.Elevation - slab.Thickness - 1 &&
                        w.TopBaseElev >= slab.Elevation - slab.Thickness - 100 && w.TopBaseElev <= slab.Elevation + 100).ToList();
                    for (int index = 0; index < corners.Length; index++)
                    {
                        DbPt a = corners[index], b = corners[(index + 1) % corners.Length];
                        double length = GMath.Distance2D(a, b);
                        if (length < 1) continue;
                        var edge = new SupportEdge { Slab = slab, Start = a, Direction = GetDir(a, b), Length = length };
                        foreach (var wall in levelWalls)
                        {
                            var span = FindSupportSpan(edge, middle, wall, usableWalls, holes, plateWidth, leg, groove, grooveDepth);
                            if (span == null) continue;
                            edge.Spans.Add(span);
                        }
                        if (edge.Spans.Count > 0) edges.Add(edge);
                    }
                }

                var ordered = edges.OrderBy(e => e.Length).ThenBy(e => e.Slab.Elevation)
                    .ThenBy(e => e.Start.X).ThenBy(e => e.Start.Y).ToList();
                double spacing = plateWidth + 2 * groove;
                var spans = edges.SelectMany(e => e.Spans).ToLookup(s => s.Wall.UniqueId);
                var slots = spans.SelectMany(row => BuildSupportSlots(row.ToList(),
                    CompositeJointClearance.Margin(plateWidth, groove))).ToList();
                var demands = BuildWallJointDemands(slots, holes);
                var upperDemands = demands.Where(d => d.AtBase).OrderBy(d => d.Ranges.Sum(r => r.Interval.Item2 - r.Interval.Item1))
                    .ThenBy(d => d.Wall.ConPts[0].X).ThenBy(d => d.Wall.ConPts[0].Y).ToList();
                var lowerDemands = demands.Where(d => !d.AtBase).OrderBy(d => d.Length).ToList();
                var first = PlaceSupportEdges(ordered, slots, upperDemands.Concat(lowerDemands), spacing, leg, groove, grooveDepth);
                if (first.MissingUpperIds.Count == 0) return first;

                // 同一块板的转角凹槽可能互占。让首轮短缺的墙底先落位，再比较两次结果。
                var priority = new HashSet<string>(first.MissingUpperIds);
                var second = PlaceSupportEdges(ordered, slots,
                    upperDemands.OrderByDescending(d => priority.Contains(d.Wall.UniqueId)).Concat(lowerDemands), spacing, leg, groove, grooveDepth);
                return new[] { first, second }.OrderBy(p => p.MissingWallStations).ThenBy(p => p.MissingStations)
                    .ThenBy(p => p.Stations.Count()).First();
            }

            private IEnumerable<SupportSlot> BuildSupportSlots(List<SupportSpan> spans, double margin)
            {
                foreach (var span in spans)
                {
                    var opposite = spans.Where(s => s.Left != span.Left && s.Edge.Slab != span.Edge.Slab &&
                        Math.Abs(s.Edge.Slab.Elevation - span.Edge.Slab.Elevation) <= 1).ToList();
                    var single = SubtractStationExclusions(span.Intervals,
                        opposite.Select(s => Tuple.Create(s.PhysicalStart - margin, s.PhysicalEnd + margin)));
                    if (single.Count > 0) yield return new SupportSlot { Spans = new[] { span }, Intervals = single };
                    if (!span.Left) continue;
                    foreach (var other in opposite.Where(s => Math.Abs(s.Edge.Slab.Thickness - span.Edge.Slab.Thickness) <= 1))
                    {
                        var common = IntersectSupportIntervals(span.Intervals, other.Intervals)
                            .Where(c => c.Item2 - c.Item1 > CompositeJointClearance.Epsilon).ToList();
                        if (common.Count > 0) yield return new SupportSlot { Spans = new[] { span, other }, Intervals = common };
                    }
                }
            }

            private static IEnumerable<Tuple<double, double>> IntersectSupportIntervals(IEnumerable<Tuple<double, double>> a,
                IEnumerable<Tuple<double, double>> b)
            {
                return from left in a from right in b
                       let lo = Math.Max(left.Item1, right.Item1)
                       let hi = Math.Min(left.Item2, right.Item2)
                       where hi >= lo select Tuple.Create(lo, hi);
            }

            private List<WallJointDemand> BuildWallJointDemands(List<SupportSlot> slots, Dictionary<string, List<EbWallHole>> holes)
            {
                var upper = new Dictionary<string, WallJointDemand>();
                var lower = new Dictionary<string, WallJointDemand>();
                foreach (var slot in slots)
                {
                    var low = slot.Wall;
                    if (!lower.TryGetValue(low.UniqueId, out var lowDemand)) lower.Add(low.UniqueId, lowDemand = NewDemand(low, false, holes));
                    var a = low.ConPts[0];
                    var axis = GetDir(a, low.ConPts[low.ConPts.Count - 2]);
                    foreach (var range in slot.Spans[0].ThroughRanges)
                    {
                        var common = IntersectSupportIntervals(slot.Intervals, new[] { Tuple.Create(range.Item2, range.Item3) });
                        if (slot.Spans.Length == 2)
                            common = IntersectSupportIntervals(common, slot.Spans[1].ThroughRanges.Where(r => r.Item1 == range.Item1)
                                .Select(r => Tuple.Create(r.Item2, r.Item3)));
                        var wall = range.Item1;
                        var start = wall.ConPts[0];
                        var dir = GetDir(start, wall.ConPts[wall.ConPts.Count - 2]);
                        double origin = Along(a, start, dir), sign = axis.X * dir.X + axis.Y * dir.Y;
                        foreach (var c in common)
                        {
                            if (!upper.TryGetValue(wall.UniqueId, out var demand)) upper.Add(wall.UniqueId, demand = NewDemand(wall, true, holes));
                            demand.Ranges.Add(new WallJointRange { Slot = slot, Interval = c, Upper = wall, Origin = origin, Sign = sign });
                            lowDemand.Ranges.Add(new WallJointRange { Slot = slot, Interval = c, Upper = wall });
                        }
                    }
                    if (!lowDemand.Ranges.Any(r => r.Upper != null))
                        lowDemand.Ranges.AddRange(slot.Intervals.Select(i => new WallJointRange { Slot = slot, Interval = i }));
                }
                foreach (var demand in lower.Values.Where(d => d.Ranges.Any(r => r.Upper != null)))
                    demand.Ranges.RemoveAll(r => r.Upper == null);
                return upper.Values.Concat(lower.Values).ToList();
            }

            private WallJointDemand NewDemand(EbWallPanel wall, bool atBase, Dictionary<string, List<EbWallHole>> holes)
            {
                var start = wall.ConPts[0]; var end = wall.ConPts[wall.ConPts.Count - 2];
                var demand = new WallJointDemand { Wall = wall, AtBase = atBase, Length = GMath.Distance2D(start, end) };
                var doors = atBase ? OpeningExclusions(holes[wall.UniqueId].Where(h => h.IsDoor), start, GetDir(start, end),
                    0, wall.BotBaseElev, wall.BotBaseElev + 1) : Enumerable.Empty<Tuple<double, double>>();
                demand.Piers.AddRange(SubtractStationExclusions(new[] { Tuple.Create(0.0, demand.Length) }, doors));
                return demand;
            }

            private SlabSupportPlan PlaceSupportEdges(List<SupportEdge> edges, List<SupportSlot> slots, IEnumerable<WallJointDemand> demands,
                double spacing, double leg, double groove, double grooveDepth)
            {
                var plan = new SlabSupportPlan { EdgeCount = edges.Count };
                foreach (string uid in edges.SelectMany(e => e.Spans).Select(span => span.Wall.UniqueId).Distinct())
                    plan.ByWall.Add(uid, new List<SupportStation>());
                var reservedGrooves = new List<ReservedGroove>();
                var jointDemands = demands.ToList();
                var upperDemands = jointDemands.Where(d => d.AtBase).ToDictionary(d => d.Wall.UniqueId);
                // 先落贯通节点及必须居中的短墙，普通屋面墙由板边分配站位后再补足。
                bool PlaceBeforeEdges(WallJointDemand d) => d.AtBase || d.Minimum == 1 || d.Ranges.Any(r => r.Upper != null);
                foreach (var demand in jointDemands.Where(PlaceBeforeEdges))
                    PlaceWallJoints(demand, plan, upperDemands, reservedGrooves, spacing, leg, groove, grooveDepth);
                foreach (var edge in edges)
                {
                    var existing = plan.Stations.Where(s => s.Slot.Covers(edge)).ToList();
                    int needed = 2 - existing.Count;
                    if (needed <= 0) continue;
                    var targets = SlabEdgeTargets(edge);
                    var choices = slots.Where(s => s.Covers(edge)).SelectMany(slot =>
                    {
                        var span = slot.Spans.First(s => s.Edge == edge);
                        return SafeSupportIntervals(slot, slot.Intervals, plan, spacing, leg, groove, grooveDepth, reservedGrooves)
                            .SelectMany(r => MakeChoices(slot, r, new[] { span.OnWall(targets.Item1), span.OnWall(targets.Item2) }));
                    }).ToList();
                    var selected = PickSlabEdgeChoices(edge, choices, existing, plan, targets, spacing);
                    foreach (var choice in selected)
                        ReserveStation(plan, reservedGrooves, choice, null, spacing, leg, groove, grooveDepth);
                    int count = existing.Count + selected.Count;
                    if (count < 2)
                    {
                        plan.MissingStations += 2 - count;
                        plan.Shortages.Add($"楼板 {edge.Slab.UniqueId}，板边 ({edge.Start.X:0.#}, {edge.Start.Y:0.#})，"
                            + $"标高 {edge.Slab.Elevation:0.#} mm，已布 {count}/2 组。"
                            + (choices.Count == 0 ? "请核对板缝、墙板竖缝、洞口及相邻凹槽的可用长度。" : ""));
                    }
                }
                foreach (var demand in jointDemands.Where(d => !PlaceBeforeEdges(d)))
                    PlaceWallJoints(demand, plan, upperDemands, reservedGrooves, spacing, leg, groove, grooveDepth);
                foreach (var demand in jointDemands)
                {
                    int actual = WallJointOffsets(demand, plan).Count;
                    if (actual >= demand.Minimum) continue;
                    plan.MissingWallStations += demand.Minimum - actual;
                    if (demand.AtBase) plan.MissingUpperIds.Add(demand.Wall.UniqueId);
                    else plan.WallTopShortages.Add(DescribeWall(demand.Wall) + $"，已布 {actual}/{demand.Minimum} 组墙顶连接。");
                }
                return plan;
            }

            // 下墙、同轴相邻墙及楼面上的上墙共同限制站位。投影使用实体端面，不合并错开的缝。
            private IEnumerable<double> InterfaceCuts(EbWallPanel wall, EbSlab slab,
                IEnumerable<EbWallPanel> walls, DbPt start, DbPt axis)
            {
                var normal = new DbPt(-axis.Y, axis.X, 0);
                double soffit = slab.Elevation - slab.Thickness;
                foreach (var other in walls)
                {
                    if (other == wall || other.ConPts.Count < 3) continue;
                    if (Math.Abs(other.BotBaseElev - slab.Elevation) > 100 &&
                        (other.BotBaseElev >= soffit - 1 || other.TopBaseElev < soffit - 100 ||
                         other.TopBaseElev > slab.Elevation + 100)) continue;
                    var a = other.ConPts[0]; var b = other.ConPts[other.ConPts.Count - 2];
                    var direction = GetDir(a, b);
                    if (Math.Abs(axis.X * direction.X + axis.Y * direction.Y) < .9999 ||
                        Math.Abs(Along(a, start, normal)) > Math.Min(wall.Thickness, other.Thickness) / 2) continue;
                    yield return Along(a, start, axis);
                    yield return Along(b, start, axis);
                }
            }

            private SupportSpan FindSupportSpan(SupportEdge edge, DbPt slabMiddle, EbWallPanel wall,
                IEnumerable<EbWallPanel> walls, Dictionary<string, List<EbWallHole>> holes,
                double plateWidth, double leg, double groove, double grooveDepth)
            {
                var start = wall.ConPts[0];
                var end = wall.ConPts[wall.ConPts.Count - 2];
                var axis = GetDir(start, end);
                var normal = new DbPt(-axis.Y, axis.X, 0);
                double direction = axis.X * edge.Direction.X + axis.Y * edge.Direction.Y;
                if (Math.Abs(direction) < 0.9999) return null;
                double slabSide = Along(slabMiddle, start, normal);
                double edgeSide = Along(edge.Start, start, normal);
                if (Math.Abs(edgeSide) > wall.Thickness / 2 + 80 || Math.Abs(slabSide) <= Math.Abs(edgeSide) + 1) return null;
                double length = GMath.Distance2D(start, end);
                double edgeEnd = (edge.Length - edge.Project(start)) / direction;
                double edgeStart = -edge.Project(start) / direction;
                double overlapStart = Math.Max(0, Math.Min(edgeStart, edgeEnd));
                double overlapEnd = Math.Min(length, Math.Max(edgeStart, edgeEnd));
                if (overlapEnd - overlapStart <= 10) return null;

                double margin = CompositeJointClearance.Margin(plateWidth, groove);
                var result = new SupportSpan { Wall = wall, Edge = edge, PhysicalStart = overlapStart, PhysicalEnd = overlapEnd,
                    Left = slabSide > 0, EdgeOrigin = edge.Project(start), EdgeSign = direction };
                // 斜板边的两端可能不等长。角钢水平肢及其凹槽均需落在同一块板上。
                var outward = result.Left ? normal : new DbPt(-normal.X, -normal.Y, 0);
                double lo = overlapStart, hi = overlapEnd;
                if (!ClipSlabLine(edge.Slab, start, axis, outward, wall.Thickness / 2 - grooveDepth, ref lo, ref hi) ||
                    !ClipSlabLine(edge.Slab, start, axis, outward, wall.Thickness / 2 + leg + groove, ref lo, ref hi))
                    return result;
                var seats = CompositeJointClearance.Seats(lo, hi, margin, InterfaceCuts(wall, edge.Slab, walls, start, axis));
                double wallMargin = plateWidth / 2 + 100;
                var exclusion = OpeningExclusions(holes[wall.UniqueId], start, axis, wallMargin,
                    edge.Slab.Elevation - edge.Slab.Thickness - leg, edge.Slab.Elevation - edge.Slab.Thickness);
                result.Intervals.AddRange(SubtractStationExclusions(seats, exclusion));
                if (result.Intervals.Count == 0) return result;
                foreach (var upper in walls.Where(w => w.BotBaseElev > wall.BotBaseElev + 10 &&
                    Math.Abs(w.BotBaseElev - edge.Slab.Elevation) <= 100))
                {
                    DbPt upperStart = upper.ConPts[0], upperEnd = upper.ConPts[upper.ConPts.Count - 2];
                    DbPt upperAxis = GetDir(upperStart, upperEnd);
                    if (Math.Abs(axis.X * upperAxis.X + axis.Y * upperAxis.Y) < 0.9999 ||
                        Math.Abs(Along(upperStart, start, normal)) > upper.Thickness / 2) continue;
                    double p0 = Along(upperStart, start, axis), p1 = Along(upperEnd, start, axis);
                    var upperSeats = CompositeJointClearance.Seats(Math.Max(lo, Math.Min(p0, p1)), Math.Min(hi, Math.Max(p0, p1)), margin);
                    var upperOpenings = OpeningExclusions(holes[upper.UniqueId], start, axis, wallMargin,
                        edge.Slab.Elevation, edge.Slab.Elevation + leg);
                    foreach (var interval in SubtractStationExclusions(IntersectSupportIntervals(result.Intervals, upperSeats), upperOpenings))
                        result.ThroughRanges.Add(Tuple.Create(upper, interval.Item1, interval.Item2));
                }
                return result;
            }

            private static IEnumerable<Tuple<double, double>> OpeningExclusions(IEnumerable<EbWallHole> holes,
                DbPt start, DbPt axis, double margin, double bottom, double top)
            {
                foreach (var hole in holes)
                {
                    double sill = hole.ConPts[0].Z + hole.SillHeight;
                    if (sill >= top - 0.1 || sill + hole.OpeningHeight <= bottom + 0.1) continue;
                    double a = Along(hole.ConPts[0], start, axis), b = Along(hole.ConPts[1], start, axis);
                    yield return Tuple.Create(Math.Min(a, b) - margin, Math.Max(a, b) + margin);
                }
            }

            private EbWallPanel FindDoorBridgeHost(IEnumerable<EbWallPanel> upperWalls,
                Dictionary<string, List<EbWallHole>> holes, DbPt center, double margin)
            {
                foreach (var wall in upperWalls.Where(w => IsPointOnWallBand(center, w)).OrderBy(w => DistanceToWallAxis(center, w)))
                {
                    if (holes[wall.UniqueId].Where(h => h.IsDoor).Any(h =>
                    {
                        var axis = GetDir(h.ConPts[0], h.ConPts[1]);
                        double offset = Along(center, h.ConPts[0], axis);
                        return offset >= margin && offset <= GMath.Distance2D(h.ConPts[0], h.ConPts[1]) - margin;
                    })) return wall;
                }
                return null;
            }

            private IEnumerable<Tuple<double, double>> SafeSupportIntervals(SupportSlot slot,
                IEnumerable<Tuple<double, double>> intervals, SlabSupportPlan plan, double spacing,
                double leg, double groove, double grooveDepth, List<ReservedGroove> reserved)
            {
                var grooves = slot.Spans.SelectMany(s => GrooveExclusions(s.Edge, s, spacing / 2, leg, groove, grooveDepth, reserved));
                var previous = plan.ByWall[slot.Wall.UniqueId].Select(s => Tuple.Create(s.Offset - spacing, s.Offset + spacing));
                return SubtractStationExclusions(intervals, grooves.Concat(previous));
            }

            private static IEnumerable<SupportChoice> MakeChoices(SupportSlot slot, Tuple<double, double> interval, IEnumerable<double> targets)
            {
                return targets.Concat(new[] { interval.Item1, interval.Item2, (interval.Item1 + interval.Item2) / 2 })
                    .Select(t => Math.Max(interval.Item1, Math.Min(interval.Item2, t))).Distinct()
                    .Select(offset => new SupportChoice { Slot = slot, Offset = offset });
            }

            private void ReserveStation(SlabSupportPlan plan, List<ReservedGroove> reserved, SupportChoice choice,
                EbWallPanel upper, double spacing, double leg, double groove, double grooveDepth)
            {
                plan.ByWall[choice.Slot.Wall.UniqueId].Add(new SupportStation { Offset = choice.Offset, Slot = choice.Slot, Upper = upper });
                foreach (var span in choice.Slot.Spans)
                    reserved.Add(new ReservedGroove { WallUid = span.Wall.UniqueId, Top = span.Edge.Slab.Elevation,
                        Bottom = span.Edge.Slab.Elevation - span.Edge.Slab.Thickness,
                        Corners = GrooveFootprint(span, choice.Offset, spacing / 2, leg, groove, grooveDepth) });
            }

            private DbPt[] GrooveFootprint(SupportSpan span, double offset, double halfWidth, double leg,
                double groove, double grooveDepth)
            {
                var start = span.Wall.ConPts[0];
                var axis = GetDir(start, span.Wall.ConPts[span.Wall.ConPts.Count - 2]);
                var outward = span.Left ? new DbPt(-axis.Y, axis.X, 0) : new DbPt(axis.Y, -axis.X, 0);
                double face = span.Wall.Thickness / 2;
                return (from along in new[] { offset - halfWidth, offset + halfWidth }
                        from across in new[] { face - grooveDepth, face + leg + groove }
                        select new DbPt(start.X + along * axis.X + across * outward.X,
                            start.Y + along * axis.Y + across * outward.Y, 0)).ToArray();
            }

            private IEnumerable<Tuple<double, double>> GrooveExclusions(SupportEdge edge, SupportSpan span,
                double halfWidth, double leg, double groove, double grooveDepth, IEnumerable<ReservedGroove> reserved)
            {
                // 两个不同方向的节点会占用同一块板的板面。把已占凹槽投影成当前墙轴上的禁布区。
                var start = span.Wall.ConPts[0];
                var axis = GetDir(start, span.Wall.ConPts[span.Wall.ConPts.Count - 2]);
                var normal = new DbPt(-axis.Y, axis.X, 0);
                var transverse = GrooveFootprint(span, 0, halfWidth, leg, groove, grooveDepth)
                    .Select(p => Along(p, start, normal)).ToArray();
                double bottom = edge.Slab.Elevation - edge.Slab.Thickness;
                double depth = Math.Max(groove, grooveDepth);
                foreach (var other in reserved.Where(r => r.WallUid != span.Wall.UniqueId &&
                    (Math.Abs(r.Top - edge.Slab.Elevation) < 2 * depth || Math.Abs(r.Bottom - bottom) < 2 * depth ||
                     Math.Abs(r.Top - bottom) < 2 * depth || Math.Abs(r.Bottom - edge.Slab.Elevation) < 2 * depth)))
                {
                    var normalOffsets = other.Corners.Select(p => Along(p, start, normal)).ToArray();
                    if (normalOffsets.Max() <= transverse.Min() + 0.1 || normalOffsets.Min() >= transverse.Max() - 0.1) continue;
                    var offsets = other.Corners.Select(p => Along(p, start, axis)).ToArray();
                    yield return Tuple.Create(offsets.Min() - halfWidth - 0.1, offsets.Max() + halfWidth + 0.1);
                }
            }

            private static Tuple<double, double> SlabEdgeTargets(SupportEdge edge)
            {
                var ends = edge.Spans.SelectMany(s => new[] { s.OnEdge(s.PhysicalStart), s.OnEdge(s.PhysicalEnd) }).ToList();
                double lo = ends.Min(), hi = ends.Max();
                return Tuple.Create(lo + (hi - lo) / 4, hi - (hi - lo) / 4);
            }

            private static bool IsBetweenExteriorThroughStations(SupportChoice choice, SupportEdge edge,
                SlabSupportPlan plan, double spacing)
            {
                if (choice.Slot.Spans.Length != 1) return false;
                var span = choice.Slot.Spans[0];
                return plan.ByWall[choice.Slot.Wall.UniqueId]
                    .Where(s => s.Upper != null && s.Slot.Spans.Length == 1 && s.Slot.Spans[0].Left == span.Left &&
                        Math.Abs(s.Slot.Spans[0].Edge.Slab.Elevation - edge.Slab.Elevation) <= 1)
                    .GroupBy(s => s.Upper.UniqueId)
                    .Any(g => g.Count() >= 2 && choice.Offset >= g.Min(s => s.Offset) + spacing - 0.1 &&
                        choice.Offset <= g.Max(s => s.Offset) - spacing + 0.1);
            }

            private static List<SupportChoice> PickSlabEdgeChoices(SupportEdge edge, List<SupportChoice> choices,
                List<SupportStation> existing, SlabSupportPlan plan, Tuple<double, double> targets, double spacing)
            {
                double Pos(SupportChoice choice) => choice.Slot.OnEdge(edge, choice.Offset);
                double middle = (targets.Item1 + targets.Item2) / 2;
                if (existing.Count == 1)
                {
                    var old = existing[0];
                    double oldPosition = old.Slot.OnEdge(edge, old.Offset);
                    double target = oldPosition < middle ? targets.Item2 : targets.Item1;
                    return choices.Where(c => Math.Abs(Pos(c) - oldPosition) >= spacing - 0.1)
                        .OrderByDescending(c => IsBetweenExteriorThroughStations(c, edge, plan, spacing))
                        .ThenBy(c => Math.Abs(Pos(c) - target)).ThenByDescending(c => c.Slot.Spans.Length).Take(1).ToList();
                }
                var pair = (from first in choices from second in choices
                            where Pos(second) - Pos(first) >= spacing - 0.1
                            let sameHalf = Pos(first) >= middle || Pos(second) <= middle
                            let shared = first.Slot.Spans.Length + second.Slot.Spans.Length
                            let distance = Math.Abs(Pos(first) - targets.Item1) + Math.Abs(Pos(second) - targets.Item2)
                            orderby sameHalf, distance, shared descending
                            select new[] { first, second }).FirstOrDefault();
                return pair?.ToList() ?? choices.OrderByDescending(c => c.Slot.Spans.Length)
                    .ThenBy(c => Math.Abs(Pos(c) - middle)).Take(1).ToList();
            }

            private static Tuple<double, double> WallJointTargets(WallJointDemand demand)
            {
                var standard = Tuple.Create(demand.Length / 4, demand.Length * 3 / 4);
                if (!demand.AtBase || demand.Minimum != 2 || demand.Ranges.Any(r => r.Slot.Spans.Length != 1) ||
                    demand.Ranges.Select(r => r.Slot.Wall).Distinct().Count() != 1) return standard;

                var spans = demand.Ranges.GroupBy(r => r.Slot.Spans[0].Edge).Select(g =>
                {
                    var range = g.First(); var span = range.Slot.Spans[0];
                    double a = range.OnDemand(span.PhysicalStart), b = range.OnDemand(span.PhysicalEnd);
                    return Tuple.Create(Math.Max(0, Math.Min(a, b)), Math.Min(demand.Length, Math.Max(a, b)), span.Left);
                }).OrderBy(v => v.Item1).ToList();
                if (spans.Count < 2 || spans.Any(v => v.Item3 != spans[0].Item3)) return standard;
                var first = spans.First(); var last = spans.Last();
                if (first.Item2 > last.Item1 + 0.1) return standard;
                // 同一墙面跨多块楼板时，贯通节点取两张端板靠外的四分点，留出中部的支撑节点。
                return Tuple.Create(first.Item1 + (first.Item2 - first.Item1) / 4,
                    last.Item2 - (last.Item2 - last.Item1) / 4);
            }

            private static List<double> WallJointOffsets(WallJointDemand demand, SlabSupportPlan plan)
            {
                if (!demand.AtBase)
                    return plan.ByWall[demand.Wall.UniqueId]
                        .Where(s => s.Upper != null || !demand.Ranges.Any(r => r.Upper != null))
                        .Where(s => demand.Minimum > 1 || Math.Abs(s.Offset - demand.Length / 2) <= 0.1)
                        .Select(s => s.Offset).ToList();
                return plan.Stations.Where(s => s.Upper == demand.Wall)
                    .Select(s => demand.Ranges.First(r => r.Slot == s.Slot).OnDemand(s.Offset)).ToList();
            }

            private void PlaceWallJoints(WallJointDemand demand, SlabSupportPlan plan,
                Dictionary<string, WallJointDemand> upperDemands, List<ReservedGroove> reserved,
                double spacing, double leg, double groove, double grooveDepth)
            {
                var existing = WallJointOffsets(demand, plan);
                int needed = demand.Minimum - existing.Count;
                if (needed <= 0) return;
                var targets = WallJointTargets(demand);
                double leftTarget = targets.Item1, rightTarget = targets.Item2;
                double target = demand.Minimum == 1 ? demand.Length / 2 :
                    (existing.Count == 0 || existing[0] > demand.Length / 2 ? leftTarget : rightTarget);
                int PierAt(double offset) => demand.Piers.FindIndex(p => offset >= p.Item1 && offset <= p.Item2);
                var candidates = new List<WallJointChoice>();
                foreach (var range in demand.Ranges)
                {
                    if (range.Upper != null && MinimumWallJointGroups(range.Upper.WallLength) == 1 && plan.Stations.Any(s => s.Upper == range.Upper)) continue;
                    var upperDemand = range.Upper != null && !demand.AtBase ? upperDemands[range.Upper.UniqueId] : null;
                    var upperExisting = upperDemand != null && upperDemand.Piers.Count > 1 ? WallJointOffsets(upperDemand, plan) : null;
                    var upperRange = upperExisting?.Count == 1 ? upperDemand.Ranges.First(r => r.Slot == range.Slot) : null;
                    var occupiedPier = upperRange == null ? null : upperDemand.Piers.FirstOrDefault(p =>
                        upperExisting[0] >= p.Item1 && upperExisting[0] <= p.Item2);
                    var available = SafeSupportIntervals(range.Slot, new[] { range.Interval }, plan, spacing, leg, groove, grooveDepth, reserved);
                    var low = range.Slot.Wall;
                    double? center = demand.Minimum == 1 ? (demand.Length / 2 - range.Origin) / range.Sign : (double?)null;
                    if (MinimumWallJointGroups(low.WallLength) == 1) center = low.WallLength / 2;
                    if (range.Upper != null && MinimumWallJointGroups(range.Upper.WallLength) == 1)
                    {
                        var start = low.ConPts[0];
                        var axis = GetDir(start, low.ConPts[low.ConPts.Count - 2]);
                        DbPt upperStart = range.Upper.ConPts[0], upperEnd = range.Upper.ConPts[range.Upper.ConPts.Count - 2];
                        double upperCenter = Along(GMath.GetMidPt(upperStart, upperEnd), start, axis);
                        if (center.HasValue && Math.Abs(center.Value - upperCenter) > 0.1) continue;
                        center = upperCenter;
                    }
                    if (center.HasValue)
                        available = IntersectSupportIntervals(available, new[] { Tuple.Create(center.Value, center.Value) });
                    foreach (var interval in available)
                    foreach (var choice in MakeChoices(range.Slot, interval, new[] { (target - range.Origin) / range.Sign, (rightTarget - range.Origin) / range.Sign }))
                    {
                        double offset = range.OnDemand(choice.Offset);
                        if (existing.Any(p => Math.Abs(p - offset) < spacing - 0.1)) continue;
                        if (demand.Piers.Count > 1 && existing.Any(p => PierAt(p) == PierAt(offset))) continue;
                        if (occupiedPier != null && upperRange.OnDemand(choice.Offset) >= occupiedPier.Item1 &&
                            upperRange.OnDemand(choice.Offset) <= occupiedPier.Item2) continue;
                        candidates.Add(new WallJointChoice { Range = range, Choice = choice });
                    }
                }
                var pair = needed == 2
                    ? (from a in candidates from b in candidates
                       where b.OnDemand - a.OnDemand >= spacing - 0.1 && (demand.Piers.Count <= 1 || PierAt(a.OnDemand) != PierAt(b.OnDemand))
                       where a.Range.Upper == null || a.Range.Upper != b.Range.Upper || MinimumWallJointGroups(a.Range.Upper.WallLength) > 1
                       orderby Math.Abs(a.OnDemand - leftTarget) + Math.Abs(b.OnDemand - rightTarget),
                           a.Choice.Slot.Spans.Length + b.Choice.Slot.Spans.Length descending
                       select new[] { a, b }).FirstOrDefault() : null;
                var selected = pair ?? candidates.OrderBy(c => Math.Abs(c.OnDemand - target))
                    .ThenByDescending(c => c.Choice.Slot.Spans.Length).Take(1).ToArray();
                foreach (var c in selected)
                    ReserveStation(plan, reserved, c.Choice, c.Range.Upper, spacing, leg, groove, grooveDepth);
            }

            private static string SupportSignature(IEnumerable<SupportStation> stations)
            {
                return "|slab-edge-wall-seams-v4|" + string.Join(";", stations.OrderBy(s => s.Offset)
                    .Select(s => $"{s.Offset:R},{s.Left?.UniqueId},{s.Right?.UniqueId},{s.Upper?.UniqueId}"));
            }
        }
    }
}
