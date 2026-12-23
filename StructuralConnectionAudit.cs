using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public sealed class StructuralConnectionAuditWallInput
    {
        public string WallUid = "";
        public bool IsFoundationWall;
        public bool HasVerticalBearing;
        public int BaseLateralConnectionCount;
        public int RecommendedBaseConnectionCount = 1;
        public double MarkerX, MarkerY, MarkerZ;
    }

    public sealed class StructuralConnectionAuditAssemblyInput
    {
        public string AssemblyId = "";
        public string AssemblyType = "";
        public string SourceWallUid = "";
        public string UpperWallUid = "";
        public bool MetadataConsistent = true;
        public int SourceLPlateCount;
        public int SourceStraightPlateCount;
        public int SourceCoverPlateCount;
        public double MarkerX, MarkerY, MarkerZ;
    }

    public sealed class StructuralConnectionAuditConnectionInput
    {
        public string ConnectionUid = "";
        public string ConnectionType = "";
        public string AssemblyId = "";
        public string SideAUid = "";
        public string SideBUid = "";
        public bool AttachmentValid = true;
        public bool InsideWallOpening;
        public double MaximumMatchingDistanceMm;
        public double X, Y, Z;
    }

    public sealed class StructuralConnectionAuditIssue
    {
        public string Severity = "warning";
        public string Code = "";
        public string ElementUid = "";
        public string AssemblyId = "";
        public string Message = "";
        public double X, Y, Z;
    }

    public sealed class StructuralConnectionAuditResult
    {
        public bool Passed { get { return !Issues.Any(i => i.Severity == "error"); } }
        public IList<StructuralConnectionAuditIssue> Issues { get; } = new List<StructuralConnectionAuditIssue>();
        public int ErrorCount { get { return Issues.Count(i => i.Severity == "error"); } }
        public int WarningCount { get { return Issues.Count(i => i.Severity == "warning"); } }
    }

    /// <summary>
    /// 墙肢级连接审计。它补充构件图可达性检查，专门识别“仍可绕路到基础，
    /// 但某片墙脚缺少横向连接”以及对穿组件不完整等局部振型风险。
    /// </summary>
    public static class StructuralConnectionAudit
    {
        public const string UpperWallSlabAssemblyType = "upper_wall_slab_through_bolt";
        public static int MinimumWallBaseConnectionCount(double widthMm) => widthMm < 900.0 - 1e-6 ? 1 : 2;

        public static StructuralConnectionAuditResult Validate(
            IEnumerable<StructuralConnectionAuditWallInput> walls,
            IEnumerable<StructuralConnectionAuditAssemblyInput> assemblies,
            IEnumerable<StructuralConnectionAuditConnectionInput> connections)
        {
            var result = new StructuralConnectionAuditResult();
            var wallList = (walls ?? Enumerable.Empty<StructuralConnectionAuditWallInput>()).ToList();
            var assemblyList = (assemblies ?? Enumerable.Empty<StructuralConnectionAuditAssemblyInput>()).ToList();
            var connectionList = (connections ?? Enumerable.Empty<StructuralConnectionAuditConnectionInput>()).ToList();

            foreach (var wall in wallList.Where(w => !w.IsFoundationWall))
            {
                if (!wall.HasVerticalBearing)
                    Add(result, "error", "G0C_WALL_VERTICAL_SUPPORT_MISSING", wall.WallUid, "",
                        "上层墙肢没有识别到墙底—楼板承压支承。", wall.MarkerX, wall.MarkerY, wall.MarkerZ);
                if (wall.BaseLateralConnectionCount <= 0)
                    Add(result, "error", "G0C_WALL_BASE_LATERAL_CONNECTION_MISSING", wall.WallUid, "",
                        "上层墙肢墙脚没有显式钢板弹簧，可能形成局部侧移振型。", wall.MarkerX, wall.MarkerY, wall.MarkerZ);
                else if (wall.BaseLateralConnectionCount < Math.Max(1, wall.RecommendedBaseConnectionCount))
                    Add(result, "warning", "G0C_WALL_BASE_CONNECTION_COVERAGE_LOW", wall.WallUid, "",
                        string.Format("墙脚连接仅 {0} 处，按墙肢长度建议不少于 {1} 处。",
                            wall.BaseLateralConnectionCount, wall.RecommendedBaseConnectionCount),
                        wall.MarkerX, wall.MarkerY, wall.MarkerZ);
            }

            foreach (var connection in connectionList)
            {
                if (!connection.AttachmentValid)
                    Add(result, "error", "G0C_CONNECTION_ATTACHMENT_INVALID", connection.ConnectionUid,
                        connection.AssemblyId, "连接端点未同时进入两侧壳网格。", connection.X, connection.Y, connection.Z);
                if (connection.InsideWallOpening)
                    Add(result, "error", "G0C_CONNECTION_INSIDE_OPENING", connection.ConnectionUid,
                        connection.AssemblyId, "连接中心落入门窗洞口实体空区。", connection.X, connection.Y, connection.Z);
                if (connection.MaximumMatchingDistanceMm > 350.0)
                    Add(result, "warning", "G0C_CONNECTION_SIDE_MATCH_FAR", connection.ConnectionUid,
                        connection.AssemblyId, "连接与匹配构件表面的距离超过350mm。", connection.X, connection.Y, connection.Z);
            }

            foreach (var duplicateUid in connectionList.Where(c => !string.IsNullOrWhiteSpace(c.ConnectionUid))
                .GroupBy(c => c.ConnectionUid).Where(g => g.Count() > 1))
            {
                var first = duplicateUid.First();
                Add(result, "error", "G0C_CONNECTION_UID_DUPLICATE", first.ConnectionUid, first.AssemblyId,
                    "同一连接UID生成了多个弹簧。", first.X, first.Y, first.Z);
            }

            foreach (var duplicate in connectionList.GroupBy(ConnectionGeometryKey).Where(g => g.Count() > 1))
            {
                var first = duplicate.First();
                Add(result, "error", "G0C_CONNECTION_GEOMETRY_DUPLICATE", first.ConnectionUid, first.AssemblyId,
                    "同一构件对在同一位置生成了重叠弹簧。", first.X, first.Y, first.Z);
            }

            foreach (var assembly in assemblyList)
            {
                var generated = connectionList.Where(c => c.AssemblyId == assembly.AssemblyId).ToList();
                int generatedL = generated.Count(c => c.ConnectionType == "wall_slab_lplate");
                int generatedStraight = generated.Count(c => c.ConnectionType == "wall_wall_straight");
                int generatedCover = generated.Count(c => c.ConnectionType == "wall_slab_cover"
                    || c.ConnectionType == "slab_slab_plate");
                bool isRoof = assembly.AssemblyType == "single_side_roof" || assembly.AssemblyType == "double_side_roof";
                bool isDoorOpeningBridge = assembly.AssemblyType == "door_opening_double_slab";
                bool isUpperWallSlab = assembly.AssemblyType == UpperWallSlabAssemblyType;
                bool identityInvalid = !assembly.MetadataConsistent || string.IsNullOrWhiteSpace(assembly.SourceWallUid)
                    || (isUpperWallSlab && !string.IsNullOrWhiteSpace(assembly.UpperWallUid))
                    || (!isRoof && !isUpperWallSlab && (string.IsNullOrWhiteSpace(assembly.UpperWallUid)
                        || assembly.SourceWallUid == assembly.UpperWallUid));
                if (identityInvalid)
                    Add(result, "error", "G0C_THROUGH_ASSEMBLY_IDENTITY_INVALID", assembly.UpperWallUid,
                        assembly.AssemblyId, "连接组件的节点类型或上下墙身份不完整、不一致。",
                        assembly.MarkerX, assembly.MarkerY, assembly.MarkerZ);

                int expectedL=2, expectedStraight=1, expectedCover=0;
                if (assembly.AssemblyType == "double_side_interstory") { expectedL=4; expectedStraight=0; }
                else if (assembly.AssemblyType == "single_side_roof") { expectedL=1; expectedStraight=0; expectedCover=2; }
                else if (assembly.AssemblyType == "double_side_roof") { expectedL=2; expectedStraight=0; expectedCover=1; }
                else if (isDoorOpeningBridge) { expectedL=2; expectedStraight=0; expectedCover=1; }
                else if (isUpperWallSlab) { expectedL=1; expectedStraight=0; expectedCover=1; }

                if (assembly.SourceLPlateCount != expectedL || assembly.SourceStraightPlateCount != expectedStraight
                    || assembly.SourceCoverPlateCount != expectedCover)
                    Add(result, "error", "G0C_THROUGH_ASSEMBLY_PART_MISSING", assembly.UpperWallUid,
                        assembly.AssemblyId, string.Format("{0}组件应为L板{1}/直板{2}/盖板{3}，模型中为{4}/{5}/{6}。",
                            assembly.AssemblyType, expectedL, expectedStraight, expectedCover,
                            assembly.SourceLPlateCount, assembly.SourceStraightPlateCount, assembly.SourceCoverPlateCount),
                        assembly.MarkerX, assembly.MarkerY, assembly.MarkerZ);
                // 板底直板是同一组对穿螺栓的背板，分析中不另加并联弹簧。
                int expectedCoverSprings = isUpperWallSlab ? 0 : expectedCover;
                if (generatedL != expectedL || generatedStraight != expectedStraight || generatedCover != expectedCoverSprings)
                    Add(result, "error", "G0C_THROUGH_ASSEMBLY_SPRING_INCOMPLETE", assembly.UpperWallUid,
                        assembly.AssemblyId, string.Format("{0}组件弹簧应为L板{1}/直板{2}/盖板{3}，实际为{4}/{5}/{6}。",
                            assembly.AssemblyType, expectedL, expectedStraight, expectedCoverSprings,
                            generatedL, generatedStraight, generatedCover), assembly.MarkerX, assembly.MarkerY, assembly.MarkerZ);

                if (isUpperWallSlab && (generated.Count != 1 || !generated.Any(c => c.ConnectionType == "wall_slab_lplate" &&
                    c.SideAUid == assembly.SourceWallUid && !string.IsNullOrWhiteSpace(c.SideBUid) && c.SideBUid != c.SideAUid)))
                    Add(result, "error", "G0C_UPPER_WALL_SLAB_MAPPING_MISMATCH", assembly.SourceWallUid, assembly.AssemblyId,
                        "墙底对穿组件须由同一组弹簧连接声明墙板及楼板。", assembly.MarkerX, assembly.MarkerY, assembly.MarkerZ);
                else if (!isRoof && !isDoorOpeningBridge && !isUpperWallSlab
                    && !string.IsNullOrWhiteSpace(assembly.SourceWallUid)
                    && !string.IsNullOrWhiteSpace(assembly.UpperWallUid))
                {
                    bool straightMapped = expectedStraight == 0 || generated.Where(c => c.ConnectionType == "wall_wall_straight")
                        .Any(c => SamePair(c.SideAUid, c.SideBUid, assembly.SourceWallUid, assembly.UpperWallUid));
                    var lWallUids = new HashSet<string>(generated.Where(c => c.ConnectionType == "wall_slab_lplate")
                        .SelectMany(c => new[] { c.SideAUid, c.SideBUid }));
                    if (!straightMapped || !lWallUids.Contains(assembly.SourceWallUid) || !lWallUids.Contains(assembly.UpperWallUid))
                        Add(result, "error", "G0C_THROUGH_ASSEMBLY_MAPPING_MISMATCH", assembly.UpperWallUid,
                            assembly.AssemblyId, "对穿组件弹簧没有正确映射到同一组下层墙—楼板—上层墙。",
                            assembly.MarkerX, assembly.MarkerY, assembly.MarkerZ);
                }
                else if ((isRoof || isDoorOpeningBridge) && !string.IsNullOrWhiteSpace(assembly.SourceWallUid))
                {
                    var wallRoofParts = generated.Where(c => c.ConnectionType != "slab_slab_plate").ToList();
                    bool wallPartsMappedToSource = wallRoofParts.All(c => c.SideAUid == assembly.SourceWallUid
                        || c.SideBUid == assembly.SourceWallUid);
                    var slabSplices = generated.Where(c => c.ConnectionType == "slab_slab_plate").ToList();
                    bool slabSpliceRequired = assembly.AssemblyType == "double_side_roof" || isDoorOpeningBridge;
                    bool slabSpliceMapped = !slabSpliceRequired
                        || (slabSplices.Count == 1
                            && !string.IsNullOrWhiteSpace(slabSplices[0].SideAUid)
                            && !string.IsNullOrWhiteSpace(slabSplices[0].SideBUid)
                            && slabSplices[0].SideAUid != slabSplices[0].SideBUid);
                    if (!wallPartsMappedToSource || !slabSpliceMapped)
                        Add(result, "error", isDoorOpeningBridge
                                ? "G0C_DOOR_OPENING_BRIDGE_MAPPING_MISMATCH"
                                : "G0C_ROOF_ASSEMBLY_MAPPING_MISMATCH",
                            assembly.SourceWallUid, assembly.AssemblyId,
                            "下侧L板未映射到声明墙板，或双侧连续平钢板未映射到两块不同楼板。",
                            assembly.MarkerX, assembly.MarkerY, assembly.MarkerZ);
                }
            }
            return result;
        }

        private static string ConnectionGeometryKey(StructuralConnectionAuditConnectionInput c)
        {
            string a = c.SideAUid ?? "", b = c.SideBUid ?? "";
            if (string.CompareOrdinal(a, b) > 0) { string t = a; a = b; b = t; }
            return (c.ConnectionType ?? "") + "|" + a + "|" + b + "|"
                + Math.Round(c.X, 0) + "|" + Math.Round(c.Y, 0) + "|" + Math.Round(c.Z, 0);
        }

        private static bool SamePair(string a, string b, string x, string y)
        {
            return (a == x && b == y) || (a == y && b == x);
        }

        private static void Add(StructuralConnectionAuditResult result, string severity, string code,
            string elementUid, string assemblyId, string message, double x, double y, double z)
        {
            result.Issues.Add(new StructuralConnectionAuditIssue
            {
                Severity = severity, Code = code, ElementUid = elementUid ?? "", AssemblyId = assemblyId ?? "",
                Message = message, X = x, Y = y, Z = z
            });
        }
    }
}
