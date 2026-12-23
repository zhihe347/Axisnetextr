using EBAPI.Core;
using GuiDB;
using GuiMath;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Axisnetextr
{
    /// <summary>
    /// P5-C1 只读建筑关系图。只观察宏观骨架，不修改任何 EasyBIM 图元或拆分切点。
    /// </summary>
    public static class BuildingCoordinationGraphAudit
    {
        public const string SchemaId = "building-coordination-graph";
        public const string SchemaVersion = "1.1.0";
        private const double ElevationToleranceMm = 500.0;
        private const double ParallelDotThreshold = 0.95;
        private const double MinimumProjectedOverlapMm = 100.0;
        // 与现有 J-WallSlabJoint 的邻近扫描一致：墙厚之外再允许 200 mm 搜索带。
        private const double CandidateLateralClearanceMm = 200.0;

        public sealed class Result
        {
            public string AuditPath { get; set; }
            public string GraphSha256 { get; set; }
            public int StoreyCount { get; set; }
            public int WallStackCount { get; set; }
            public int MultiStoreyStackCount { get; set; }
            public int SameStoreyMultiWallGroupCount { get; set; }
            public int SameStoreyMultiWallStackCount { get; set; }
            public int SlabCount { get; set; }
            public int ConfirmedSupportEdgeCount { get; set; }
            public int CandidateSupportEdgeCount { get; set; }
            public int UnresolvedSlabCount { get; set; }
            public bool IntegrityPassed { get; set; }
            public List<string> Warnings { get; set; } = new List<string>();
        }

        public static Result BuildAndWrite(
            IList<EbWallPanel> walls,
            IList<EbSlab> slabs,
            IList<EbWallHole> holes,
            IList<Cmd_06_ModularSlicing.WallStack> wallStacks,
            IDictionary<DbElement, string> elementViewIds)
        {
            walls = walls ?? new List<EbWallPanel>();
            slabs = slabs ?? new List<EbSlab>();
            holes = holes ?? new List<EbWallHole>();
            wallStacks = wallStacks ?? new List<Cmd_06_ModularSlicing.WallStack>();

            var result = new Result();
            // 楼层以墙体底标高定义；楼板位于该层墙顶，不能再被误计为新增楼层。
            var storeyElevations = walls.Select(w => w.BotBaseElev)
                .Select(NormalizeElevation)
                .Distinct()
                .OrderBy(x => x)
                .ToList();
            if (storeyElevations.Count == 0)
                storeyElevations = slabs.Select(s => NormalizeElevation(s.Elevation)).Distinct().OrderBy(x => x).ToList();

            var storeys = new JArray();
            for (int i = 0; i < storeyElevations.Count; i++)
            {
                double elevation = storeyElevations[i];
                storeys.Add(new JObject
                {
                    ["storey_id"] = "ST_" + i.ToString("D3"),
                    ["elevation_mm"] = elevation,
                    ["wall_count"] = walls.Count(w => SameLevel(w.BotBaseElev, elevation)),
                    ["slab_count"] = slabs.Count(s => walls.Any(w => SameLevel(w.BotBaseElev, elevation) && Math.Abs(w.TopBaseElev - s.Elevation) <= ElevationToleranceMm)),
                });
            }

            var stackArray = new JArray();
            var wallToStack = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var stack in wallStacks.OrderBy(s => s.StackId, StringComparer.Ordinal))
            {
                var members = new JArray();
                foreach (EbWallPanel wall in stack.PhysicalWalls.OrderBy(w => w.BotBaseElev).ThenBy(w => w.UniqueId, StringComparer.Ordinal))
                {
                    wallToStack[wall.UniqueId] = stack.StackId;
                    members.Add(new JObject
                    {
                        ["wall_uid"] = wall.UniqueId,
                        ["view_id"] = GetViewId(wall, elementViewIds),
                        ["bottom_elevation_mm"] = RoundMm(wall.BotBaseElev),
                        ["top_elevation_mm"] = RoundMm(wall.TopBaseElev),
                        ["length_mm"] = RoundMm(wall.WallLength),
                        ["thickness_mm"] = RoundMm(wall.Thickness),
                        ["axis_start_mm"] = Point2D(wall.ConPts[0]),
                        ["axis_end_mm"] = Point2D(wall.ConPts[wall.ConPts.Count - 2]),
                    });
                }
                var memberLevels = stack.PhysicalWalls.Select(w => NormalizeElevation(w.BotBaseElev)).Distinct().OrderBy(x => x).ToList();
                JArray sameStoreyGroups = BuildSameStoreyMemberGroups(stack);
                stackArray.Add(new JObject
                {
                    ["stack_id"] = stack.StackId,
                    ["axis_start_mm"] = Point2D(stack.AxisStart),
                    ["axis_end_mm"] = Point2D(stack.AxisEnd),
                    ["length_mm"] = RoundMm(stack.Length),
                    ["is_outer_wall"] = stack.IsOuterWall,
                    ["is_shared_wall"] = stack.IsSharedWall,
                    ["storey_elevations_mm"] = new JArray(memberLevels),
                    ["same_storey_member_groups"] = sameStoreyGroups,
                    ["physical_walls"] = members,
                });
            }

            var slabArray = new JArray();
            var supportEdges = new JArray();
            int unresolvedSlabs = 0;
            int confirmedEdges = 0;
            int candidateEdges = 0;

            foreach (EbSlab slab in slabs.OrderBy(s => s.Elevation).ThenBy(s => s.UniqueId, StringComparer.Ordinal))
            {
                var corners = new JArray((slab.ConPts ?? new List<DbPt>()).Take(4).Select(Point2D));
                var confirmedStackIds = new HashSet<string>(StringComparer.Ordinal);
                var candidateStackIds = new HashSet<string>(StringComparer.Ordinal);

                foreach (var stack in wallStacks)
                {
                    SupportEvidence best = null;
                    foreach (EbWallPanel wall in stack.PhysicalWalls)
                    {
                        if (Math.Abs(wall.TopBaseElev - slab.Elevation) > ElevationToleranceMm) continue;
                        SupportEvidence evidence = EvaluateSupport(slab, wall);
                        if (evidence == null) continue;
                        if (best == null || evidence.Rank > best.Rank ||
                            (evidence.Rank == best.Rank && evidence.DistanceMm < best.DistanceMm)) best = evidence;
                    }

                    if (best == null) continue;
                    string relation = best.Confirmed ? "confirmed" : "candidate";
                    if (best.Confirmed) { confirmedStackIds.Add(stack.StackId); confirmedEdges++; }
                    else { candidateStackIds.Add(stack.StackId); candidateEdges++; }
                    supportEdges.Add(new JObject
                    {
                        ["edge_id"] = "SUP_" + slab.UniqueId + "_" + stack.StackId,
                        ["slab_uid"] = slab.UniqueId,
                        ["stack_id"] = stack.StackId,
                        ["relation_status"] = relation,
                        ["evidence_type"] = best.EvidenceType,
                        ["elevation_delta_mm"] = RoundMm(best.ElevationDeltaMm),
                        ["plan_distance_mm"] = best.Confirmed ? 0.0 : RoundMm(best.DistanceMm),
                        ["projected_overlap_mm"] = RoundMm(best.ProjectedOverlapMm),
                    });
                }

                if (confirmedStackIds.Count == 0) unresolvedSlabs++;
                slabArray.Add(new JObject
                {
                    ["slab_uid"] = slab.UniqueId,
                    ["view_id"] = GetViewId(slab, elementViewIds),
                    ["elevation_mm"] = RoundMm(slab.Elevation),
                    ["thickness_mm"] = RoundMm(slab.Thickness),
                    ["corners_mm"] = corners,
                    ["layout_span_direction"] = slab.LayoutSpanDirection,
                    ["confirmed_support_stack_ids"] = new JArray(confirmedStackIds.OrderBy(x => x, StringComparer.Ordinal)),
                    ["candidate_support_stack_ids"] = new JArray(candidateStackIds.Except(confirmedStackIds).OrderBy(x => x, StringComparer.Ordinal)),
                    ["support_resolution"] = confirmedStackIds.Count > 0 ? "resolved" : "unresolved",
                });
            }

            var holeArray = new JArray();
            foreach (EbWallHole hole in holes.OrderBy(h => h.UniqueId, StringComparer.Ordinal))
            {
                var hostStacks = new HashSet<string>(StringComparer.Ordinal);
                foreach (var stack in wallStacks)
                    if (stack.PhysicalWalls.Any(w => w.EleArea != null && hole.EleArea != null && w.EleArea.IfCross(hole.EleArea)))
                        hostStacks.Add(stack.StackId);
                var wallAxisPositions = new JObject();
                DbPt holeCenter = new DbPt((hole.ConPts[0].X + hole.ConPts[1].X) / 2.0,
                    (hole.ConPts[0].Y + hole.ConPts[1].Y) / 2.0, hole.ConPts[0].Z);
                foreach (var stack in wallStacks)
                    foreach (var wall in stack.PhysicalWalls)
                        if (wall.EleArea != null && hole.EleArea != null && wall.EleArea.IfCross(hole.EleArea)
                            && Math.Abs(hole.ConPts[0].Z - wall.BotBaseElev) <= ElevationToleranceMm)
                        {
                            DbPt start = wall.ConPts[0];
                            DbPt end = wall.ConPts[wall.ConPts.Count - 2];
                            wallAxisPositions[wall.UniqueId] = RoundMm(Projection(start, Direction(start, end), holeCenter));
                        }
                holeArray.Add(new JObject                {
                    ["hole_uid"] = hole.UniqueId,
                    ["view_id"] = GetViewId(hole, elementViewIds),
                    ["elevation_mm"] = hole.ConPts != null && hole.ConPts.Count > 0 ? RoundMm(hole.ConPts[0].Z) : (JToken)JValue.CreateNull(),
                    ["opening_width_mm"] = RoundMm(hole.OpeningWidth),
                    ["center_mm"] = Point2D(holeCenter),
                    ["wall_axis_positions_mm"] = wallAxisPositions,
                    ["is_door"] = hole.IsDoor,
                    ["host_stack_ids"] = new JArray(hostStacks.OrderBy(x => x, StringComparer.Ordinal)),
                });
            }

            var integrityErrors = new JArray();
            var duplicateWalls = wallToStack.GroupBy(x => x.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            foreach (string uid in duplicateWalls) integrityErrors.Add("wall_assigned_to_multiple_stacks:" + uid);
            foreach (EbWallPanel wall in walls)
                if (!wallToStack.ContainsKey(wall.UniqueId)) integrityErrors.Add("wall_without_stack:" + wall.UniqueId);
            foreach (JObject edge in supportEdges.OfType<JObject>())
            {
                string slabUid = (string)edge["slab_uid"];
                string stackId = (string)edge["stack_id"];
                if (!slabs.Any(s => s.UniqueId == slabUid)) integrityErrors.Add("dangling_slab_edge:" + (string)edge["edge_id"]);
                if (!wallStacks.Any(s => s.StackId == stackId)) integrityErrors.Add("dangling_stack_edge:" + (string)edge["edge_id"]);
            }

            result.StoreyCount = storeys.Count;
            result.WallStackCount = stackArray.Count;
            result.MultiStoreyStackCount = wallStacks.Count(s => s.PhysicalWalls.Select(w => NormalizeElevation(w.BotBaseElev)).Distinct().Count() > 1);
            result.SameStoreyMultiWallGroupCount = wallStacks.Sum(s =>
                s.PhysicalWalls.GroupBy(w => NormalizeElevation(w.BotBaseElev)).Count(g => g.Count() > 1));
            result.SameStoreyMultiWallStackCount = wallStacks.Count(s =>
                s.PhysicalWalls.GroupBy(w => NormalizeElevation(w.BotBaseElev)).Any(g => g.Count() > 1));
            result.SlabCount = slabArray.Count;
            result.ConfirmedSupportEdgeCount = confirmedEdges;
            result.CandidateSupportEdgeCount = candidateEdges;
            result.UnresolvedSlabCount = unresolvedSlabs;
            result.IntegrityPassed = integrityErrors.Count == 0;
            if (unresolvedSlabs > 0) result.Warnings.Add("unresolved_slabs=" + unresolvedSlabs);
            if (candidateEdges > 0) result.Warnings.Add("candidate_support_edges_require_review=" + candidateEdges);
            if (result.SameStoreyMultiWallGroupCount > 0)
                result.Warnings.Add("allowed_same_storey_multi_wall_groups=" + result.SameStoreyMultiWallGroupCount);

            var graph = new JObject
            {
                ["schema_id"] = SchemaId,
                ["schema_version"] = SchemaVersion,
                ["generated_at_utc"] = DateTime.UtcNow.ToString("o"),
                ["mode"] = "read_only_no_geometry_mutation",
                ["relation_policy"] = new JObject
                {
                    ["wall_group_semantics"] = "positional axis family; multiple separately-modelled room walls on the same storey are allowed",
                    ["same_storey_multi_wall_policy"] = "record coverage topology for audit; do not treat multiplicity alone as an integrity error",
                    ["confirmed"] = "same-level slab and wall plan areas intersect",
                    ["candidate"] = "same-level near-parallel geometry with >=100 mm projected overlap",
                    ["elevation_tolerance_mm"] = ElevationToleranceMm,
                    ["parallel_dot_threshold"] = ParallelDotThreshold,
                    ["minimum_projected_overlap_mm"] = MinimumProjectedOverlapMm,
                    ["candidate_max_plan_distance"] = "wall_thickness_mm + 200",
                },
                ["summary"] = new JObject
                {
                    ["storey_count"] = result.StoreyCount,
                    ["wall_stack_count"] = result.WallStackCount,
                    ["multi_storey_stack_count"] = result.MultiStoreyStackCount,
                    ["same_storey_multi_wall_group_count"] = result.SameStoreyMultiWallGroupCount,
                    ["same_storey_multi_wall_stack_count"] = result.SameStoreyMultiWallStackCount,
                    ["slab_count"] = result.SlabCount,
                    ["confirmed_support_edge_count"] = result.ConfirmedSupportEdgeCount,
                    ["candidate_support_edge_count"] = result.CandidateSupportEdgeCount,
                    ["unresolved_slab_count"] = result.UnresolvedSlabCount,
                    ["integrity_passed"] = result.IntegrityPassed,
                },
                ["storeys"] = storeys,
                ["wall_stacks"] = stackArray,
                ["slabs"] = slabArray,
                ["support_edges"] = supportEdges,
                ["openings"] = holeArray,
                ["integrity_errors"] = integrityErrors,
                ["warnings"] = new JArray(result.Warnings),
            };

            string canonical = JsonConvert.SerializeObject(graph, Formatting.None);
            result.GraphSha256 = Sha256(Encoding.UTF8.GetBytes(canonical));
            graph["graph_sha256"] = result.GraphSha256;

            string root = Environment.GetEnvironmentVariable("PRECAST_P5C1_AUDIT_ROOT");
            if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EasyBIM-WallPanel","logs","building_graph");
            string day = DateTime.UtcNow.ToString("yyyy-MM-dd");
            string folder = Path.Combine(root, day);
            Directory.CreateDirectory(folder);
            string file = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_building_coordination_graph.json";
            result.AuditPath = Path.Combine(folder, file);
            File.WriteAllText(result.AuditPath, JsonConvert.SerializeObject(graph, Formatting.Indented), new UTF8Encoding(false));
            return result;
        }

        /// <summary>
        /// 同一位置关系上的墙可能按房间分别建模。墙组表达“轴线位置族”，并不要求同层只有
        /// 一个连续物理墙对象。本审计保留每个物理墙，同时记录其沿墙组轴线的覆盖拓扑。
        /// </summary>
        private static JArray BuildSameStoreyMemberGroups(Cmd_06_ModularSlicing.WallStack stack)
        {
            var groups = new JArray();
            DbPt axisDirection = Direction(stack.AxisStart, stack.AxisEnd);
            foreach (var levelGroup in stack.PhysicalWalls
                .GroupBy(w => NormalizeElevation(w.BotBaseElev))
                .OrderBy(g => g.Key))
            {
                var intervals = new List<Tuple<EbWallPanel, double, double>>();
                foreach (EbWallPanel wall in levelGroup)
                {
                    if (wall.ConPts == null || wall.ConPts.Count < 2) continue;
                    DbPt a = wall.ConPts[0];
                    DbPt b = wall.ConPts[wall.ConPts.Count - 2];
                    double p0 = Projection(stack.AxisStart, axisDirection, a);
                    double p1 = Projection(stack.AxisStart, axisDirection, b);
                    intervals.Add(Tuple.Create(wall, Math.Min(p0, p1), Math.Max(p0, p1)));
                }
                intervals = intervals.OrderBy(x => x.Item2).ThenBy(x => x.Item3).ToList();

                double coveredUnion = 0.0;
                double overlap = 0.0;
                double maximumGap = 0.0;
                if (intervals.Count > 0)
                {
                    double currentStart = intervals[0].Item2;
                    double currentEnd = intervals[0].Item3;
                    for (int i = 1; i < intervals.Count; i++)
                    {
                        double start = intervals[i].Item2;
                        double end = intervals[i].Item3;
                        if (start <= currentEnd)
                        {
                            overlap += Math.Max(0.0, Math.Min(currentEnd, end) - start);
                            currentEnd = Math.Max(currentEnd, end);
                        }
                        else
                        {
                            coveredUnion += currentEnd - currentStart;
                            maximumGap = Math.Max(maximumGap, start - currentEnd);
                            currentStart = start;
                            currentEnd = end;
                        }
                    }
                    coveredUnion += currentEnd - currentStart;
                }

                string topology = intervals.Count <= 1
                    ? "single_object"
                    : overlap > 0.5
                        ? "multi_object_overlapping_or_nested"
                        : maximumGap <= 0.5
                            ? "multi_object_contiguous"
                            : "multi_object_discontinuous";
                var intervalArray = new JArray(intervals.Select(x => new JObject
                {
                    ["wall_uid"] = x.Item1.UniqueId,
                    ["axis_start_mm"] = RoundMm(x.Item2),
                    ["axis_end_mm"] = RoundMm(x.Item3),
                    ["axis_length_mm"] = RoundMm(x.Item3 - x.Item2),
                }));
                groups.Add(new JObject
                {
                    ["storey_elevation_mm"] = RoundMm(levelGroup.Key),
                    ["physical_wall_count"] = levelGroup.Count(),
                    ["grouping_interpretation"] = levelGroup.Count() > 1
                        ? "allowed_separately_modelled_room_walls_on_same_axis_family"
                        : "single_physical_wall",
                    ["coverage_topology"] = topology,
                    ["covered_union_length_mm"] = RoundMm(coveredUnion),
                    ["overlap_length_mm"] = RoundMm(overlap),
                    ["maximum_gap_mm"] = RoundMm(maximumGap),
                    ["wall_axis_intervals"] = intervalArray,
                });
            }
            return groups;
        }
        private sealed class SupportEvidence
        {
            public bool Confirmed { get; set; }
            public int Rank { get; set; }
            public string EvidenceType { get; set; }
            public double ElevationDeltaMm { get; set; }
            public double DistanceMm { get; set; }
            public double ProjectedOverlapMm { get; set; }
        }

        private static SupportEvidence EvaluateSupport(EbSlab slab, EbWallPanel wall)
        {
            double elevDelta = Math.Abs(wall.TopBaseElev - slab.Elevation);
            bool areaCross = slab.EleArea != null && wall.EleArea != null && slab.EleArea.IfCross(wall.EleArea);
            DbPt w0 = wall.ConPts[0];
            DbPt w1 = wall.ConPts[wall.ConPts.Count - 2];
            DbPt wDir = Direction(w0, w1);
            double wallLen = Distance(w0, w1);
            double bestDistance = double.MaxValue;
            double bestOverlap = 0.0;
            bool nearParallel = false;
            int count = Math.Min(4, slab.ConPts == null ? 0 : slab.ConPts.Count);
            for (int i = 0; i < count; i++)
            {
                DbPt a = slab.ConPts[i];
                DbPt b = slab.ConPts[(i + 1) % count];
                DbPt eDir = Direction(a, b);
                double dot = Math.Abs(wDir.X * eDir.X + wDir.Y * eDir.Y);
                if (dot < ParallelDotThreshold) continue;
                nearParallel = true;
                double distance = PointLineDistance(a, w0, w1);
                double p0 = Projection(w0, wDir, a);
                double p1 = Projection(w0, wDir, b);
                double overlap = Math.Max(0.0, Math.Min(wallLen, Math.Max(p0, p1)) - Math.Max(0.0, Math.Min(p0, p1)));
                if (overlap > bestOverlap || (Math.Abs(overlap - bestOverlap) < 0.5 && distance < bestDistance))
                {
                    bestOverlap = overlap;
                    bestDistance = distance;
                }
            }
            if (areaCross)
                return new SupportEvidence { Confirmed = true, Rank = 2, EvidenceType = "plan_area_intersection", ElevationDeltaMm = elevDelta, DistanceMm = bestDistance == double.MaxValue ? 0.0 : bestDistance, ProjectedOverlapMm = bestOverlap };
            if (nearParallel && bestOverlap >= MinimumProjectedOverlapMm &&
                bestDistance <= wall.Thickness + CandidateLateralClearanceMm)
                return new SupportEvidence { Confirmed = false, Rank = 1, EvidenceType = "near_parallel_candidate", ElevationDeltaMm = elevDelta, DistanceMm = bestDistance, ProjectedOverlapMm = bestOverlap };
            return null;
        }

        private static string GetViewId(DbElement element, IDictionary<DbElement, string> ids)
        {
            if (element != null && ids != null && ids.TryGetValue(element, out string value)) return value;
            return "unknown";
        }

        private static double NormalizeElevation(double value) => Math.Round(value / 50.0) * 50.0;
        private static bool SameLevel(double a, double b) => Math.Abs(NormalizeElevation(a) - b) < 0.5;
        private static double RoundMm(double value) => Math.Round(value, 3);
        private static JObject Point2D(DbPt point) => new JObject { ["x"] = RoundMm(point.X), ["y"] = RoundMm(point.Y) };
        private static DbPt Direction(DbPt a, DbPt b)
        {
            double d = Distance(a, b);
            return d < 0.000001 ? new DbPt(0, 0, 0) : new DbPt((b.X - a.X) / d, (b.Y - a.Y) / d, 0);
        }
        private static double Distance(DbPt a, DbPt b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
        private static double Projection(DbPt origin, DbPt direction, DbPt point) =>
            (point.X - origin.X) * direction.X + (point.Y - origin.Y) * direction.Y;
        private static double PointLineDistance(DbPt p, DbPt a, DbPt b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            return len < 0.000001 ? Distance(p, a) : Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / len;
        }
        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
        }
    }
}
