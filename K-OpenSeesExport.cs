using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Axisnetextr
{
    // ================================================================
    // OpenSEES 导出引擎（独立类，供多个命令共用）
    // ================================================================
    public class OpenSeesExporter
    {
        private Document doc;
        private readonly StructuralAnalysisOptions options;
        private readonly Action<int, string, string> progressReporter;
        private Dictionary<string, int> nodeMap = new Dictionary<string, int>();
        private Dictionary<int, AnalysisNodeRecord> analysisNodes = new Dictionary<int, AnalysisNodeRecord>();
        private List<ConnectionConstraintRecord> connectionConstraints = new List<ConnectionConstraintRecord>();
        private List<SkippedConnectionRecord> skippedConnections = new List<SkippedConnectionRecord>();
        private HashSet<int> shellMeshNodes = new HashSet<int>();
        private Dictionary<string, WallMeshData> wallAnalysisMeshes = new Dictionary<string, WallMeshData>();
        private Dictionary<string, SlabMeshData> slabAnalysisMeshes = new Dictionary<string, SlabMeshData>();
        private Dictionary<string, List<WallHoleRange>> wallHoleRanges = new Dictionary<string, List<WallHoleRange>>();
        private List<WallVerticalContactData> wallVerticalContacts = new List<WallVerticalContactData>();
        private long estimatedShellNodeCount;
        private const long MaxShellNodesPerComponent = 200000;
        private const long MaxShellNodesPerModel = 1500000;
        private const double MinMeshControlSpacingMm = 25.0;
        private int nodeId = 1, matId = 1, secId = 1, eleId = 1;
        private List<string> tcl = new List<string>();
        private List<EbWallPanel> walls = new List<EbWallPanel>();
        private List<EbSlab> slabs = new List<EbSlab>();
        private List<EbVerticalLPlate> lPlates = new List<EbVerticalLPlate>();
        private List<EbCoverPlate> coverPlates = new List<EbCoverPlate>();
        private List<EbSlabPlate> slabPlates = new List<EbSlabPlate>();
        private List<EbStraightPlate> straightPlates = new List<EbStraightPlate>();
        private List<EbLShapedPlate> lShapedPlates = new List<EbLShapedPlate>();
        private List<EbWallHole> wallHoles = new List<EbWallHole>();
        private List<StructuralTraceInput> g0TraceInputs = new List<StructuralTraceInput>();
        private List<StructuralSectionInput> g0SectionInputs = new List<StructuralSectionInput>();
        private List<StructuralElementResultMapEntry> elementResultMap = new List<StructuralElementResultMapEntry>();
        private Dictionary<string, int[]> wallNodes = new Dictionary<string, int[]>(); // wall.UniqueId → [nBS,nBE,nTE,nTS]
        private Dictionary<string, int[]> slabNodes = new Dictionary<string, int[]>(); // slab.UniqueId → [n1,n2,n3,n4]
        private Dictionary<ConcreteStrength, int> concMat = new Dictionary<ConcreteStrength, int>();
        private int steelMatTag = 0; // 钢筋 Steel02 材料标签
        private Dictionary<ConcreteStrength, int> concNDMat = new Dictionary<ConcreteStrength, int>(); // nDMaterial标签
        private Dictionary<string, int> secCache = new Dictionary<string, int>();
        private Dictionary<int, double> gravityLoads = new Dictionary<int, double>(); // 节点→累计自重(N)
        private Dictionary<int, double> horizontalModalWeights = new Dictionary<int, double>(); // 楼层节点→地震代表值(N)
        private SortedDictionary<double, double> seismicFloorWeights = new SortedDictionary<double, double>(); // 实际楼层标高→自重(N)
        private SortedDictionary<double, Dictionary<int, double>> seismicFloorNodeWeights = new SortedDictionary<double, Dictionary<int, double>>();
        // 墙板→OpenSEES节点映射: wall.UniqueId → [nBotStart, nBotEnd, nTopEnd, nTopStart]
        public Dictionary<string, int[]> WallNodeMap = new Dictionary<string, int[]>();
        // 节点位移结果 (分析后填充)
        public Dictionary<int, double[]> NodeDisps = new Dictionary<int, double[]>();

        public double MaxWallHeight { get; private set; } // 最大墙高(mm)，ParseResults用
        public int NodeCount { get { return nodeId - 1; } }
        public int ElementCount { get { return eleId - 1; } }
        public int WallCount { get { return walls.Count; } }
        public int SlabCount { get { return slabs.Count; } }
        public int LPlateCount { get { return lPlates.Count(p => !IsRoofCoverPlate(p)); } }
        public int CoverPlateCount { get { return coverPlates.Count + lPlates.Count(IsRoofCoverPlate); } }
        public int SlabPlateCount { get { return slabPlates.Count; } }
        public int StraightPlateCount { get { return straightPlates.Count; } }
        public int LShapedPlateCount { get { return lShapedPlates.Count; } }
        public int BaseNodeCount { get; private set; }
        public int BoltSpringCount = 0;
        public int SkippedL = 0, SkippedCover = 0, SkippedS = 0, SkippedSt = 0, SkippedLs = 0;
        public StructuralModelGateResult LastG0Result { get; private set; }
        public string StructuralSnapshotPath { get; private set; }
        public string ElementResultMapPath { get; private set; }
        public string NodeMapPath { get; private set; }
        public string ConnectionTopologyPath { get; private set; }
        public string ConnectionAuditPath { get; private set; }
        public bool LastG0CSolverReady { get; private set; }
        public StructuralConnectionAuditResult LastConnectionAuditResult { get; private set; }
        public IList<StructuralElementResultMapEntry> ElementResultMap { get { return elementResultMap.AsReadOnly(); } }

        private static bool IsRoofCoverPlate(EbVerticalLPlate plate)
        {
            return plate != null
                && string.Equals(plate.ConnectionRole, "roof_cover", StringComparison.OrdinalIgnoreCase);
        }
        // 与 zeroLength 单元生成顺序严格一致：[类型码, 轴向局部DOF, Fc(N), Vu(N)]。
        public IList<double[]> ConnectionCapacityData
        {
            get
            {
                return springPairs.Select(sd => new[]
                {
                    (double)ConnectionTypeCode(sd), (double)sd.axialDirection, sd.Fc, sd.Vu
                }).ToList().AsReadOnly();
            }
        }

        // 按同一墙板、同一墙长网格线比较上下边节点，返回各实际墙层区间包络：
        // [底标高, 顶标高, 最大方向相对侧移, 层高, 位移角]。
        public IList<double[]> GetWallStoryDriftEnvelopes(string direction)
        {
            int component = string.Equals(direction, "Y", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            var envelopes = new Dictionary<string, double[]>();
            foreach (var wall in walls)
            {
                WallMeshData mesh;
                if (!wallAnalysisMeshes.TryGetValue(wall.UniqueId, out mesh)
                    || mesh.Nodes == null || mesh.Z.Count < 2) continue;
                double zBottom = mesh.Z[0], zTop = mesh.Z[mesh.Z.Count - 1];
                double height = zTop - zBottom;
                if (height <= 100.0) continue;
                double maxRelative = 0.0;
                int bottomIndex = 0, topIndex = mesh.Z.Count - 1;
                for (int i = 0; i < mesh.T.Count; i++)
                {
                    double[] bottomDisp, topDisp;
                    if (!NodeDisps.TryGetValue(mesh.Nodes[i, bottomIndex], out bottomDisp)
                        || !NodeDisps.TryGetValue(mesh.Nodes[i, topIndex], out topDisp)) continue;
                    maxRelative = Math.Max(maxRelative, Math.Abs(topDisp[component] - bottomDisp[component]));
                }
                string key = zBottom.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                    + "|" + zTop.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                double[] current;
                if (!envelopes.TryGetValue(key, out current) || maxRelative > current[2])
                    envelopes[key] = new[] { zBottom, zTop, maxRelative, height, maxRelative / height };
            }
            return envelopes.Values.OrderBy(v => v[0]).ThenBy(v => v[1]).ToList().AsReadOnly();
        }
        public double AvgStiffnessEta = 0;
        public List<double[]> WallGeomData = new List<double[]>(); // 每片墙: [x1,y1,x2,y2,zBot,zTop, nx,ny,hT, extStart,extEnd]
        public List<string> WallUidData = new List<string>(); // 与 WallGeomData 同序
        public List<int[]> WallVisualNodeData = new List<int[]>(); // 与 WallGeomData 同序: [nBS,nBE,nTE,nTS]
        public List<double[]> SlabGeomData = new List<double[]>(); // 每块楼板: [x1,y1,x2,y2,x3,y3,x4,y4,z]
        public List<int[]> SlabVisualNodeData = new List<int[]>(); // 与 SlabGeomData 同序: [n1,n2,n3,n4]
        public List<int[]> WallShellVisualCells = new List<int[]>(); // 实际墙壳单元四节点，与洞口网格同源
        public List<int[]> SlabShellVisualCells = new List<int[]>(); // 实际楼板壳单元四节点
        public Dictionary<int, double[]> NodePositions = new Dictionary<int, double[]>(); // nodeId→[x,y,z]
        public List<double[]> SpringGeomData = new List<double[]>(); // type:0=L板 1=楼板拼缝板 2=直板 3=墙角L板 4=顶层盖板
        public List<double[]> HoleData = new List<double[]>(); // [wallIdx, holeCx, holeCy, holeCz, halfLen, halfH, wallAngle]

        private class SpringData
        {
            public string connectionUid, connectionType;
            public string layoutAssemblyId, declaredSourceWallUid, declaredUpperWallUid;
            public string sideAUid, sideAType, sideBUid, sideBType;
            public string matchingRule;
            public double sideADistanceMm, sideBDistanceMm;
            public int n1, n2;
            public int attachmentA, attachmentB;
            public string couplingA, couplingB;
            public int[] elem1Nodes;                 // n1 rigidLink到的4个壳节点
            public int[] elem2Nodes;                 // n2 rigidLink到的4个壳节点
            public double Fa, Da, Fc, Dc, Fd, Dd, Vu, Fs, Ds;
            public bool isShearOnly;
            public int axialDirection;
            public bool useOrient;
            public double ox1, oy1, oz1, ox2, oy2, oz2;
            public double kr1, kr2, kr3;
            public string rotationalModel;
            public double bx, by, bz;
            public bool isLShaped;
            public double ax1, ay1, az1, ax2, ay2, az2, ax3, ay3, az3;
        }

        private static int ConnectionTypeCode(SpringData sd)
        {
            if (sd.connectionType == "wall_slab_lplate") return 0;
            if (sd.connectionType == "slab_slab_plate") return 1;
            if (sd.connectionType == "wall_wall_straight") return 2;
            if (sd.connectionType == "wall_wall_corner") return 3;
            return 4; // wall_slab_cover
        }

        private sealed class AnalysisNodeRecord
        {
            public int NodeId;
            public string OwnerUid;
            public string OwnerType;
            public string Role;
            public double X, Y, Z;
        }

        private sealed class ConnectionConstraintRecord
        {
            public string Kind;
            public string SideAUid;
            public string SideBUid;
            public int RetainedNode;
            public int ConstrainedNode;
            public string Dofs;
            public bool IsLegacyFallback;
            public string Reason;
        }

        private sealed class SkippedConnectionRecord
        {
            public string ConnectionUid;
            public string ConnectionType;
            public double[] CoordinatesMm;
            public string Reason;
        }

        private sealed class WallMeshData
        {
            public List<double> T = new List<double>();
            public List<double> Z = new List<double>();
            public int[,] Nodes;
        }

        private sealed class WallHoleRange
        {
            public double T0, T1, Z0, Z1;
        }

        private sealed class WallVerticalContactData
        {
            public string UpperWallUid, SupportUid, SupportType;
            public int UpperNode, SupportNode;
            public double UpperT, SupportT, SupportZ, X, Y, Z, PlanProjectionMm, VerticalGapMm;
        }

        private sealed class PendingSlabBearing
        {
            public EbWallPanel UpperWall;
            public EbSlab SupportSlab;
            public double UpperT, U, V, X, Y, Z, PlanProjectionMm, VerticalGapMm;
        }

        private sealed class PendingVerticalBearing
        {
            public double UpperT;
            public PendingSlabBearing SlabBearing;
            public WallVerticalContactData WallBearing;
        }

        private sealed class SlabMeshData
        {
            public List<double> U = new List<double>();
            public List<double> V = new List<double>();
            public int[,] Nodes;
        }
        private List<SpringData> springPairs = new List<SpringData>();
        private List<global::System.Tuple<int, double, double, double>> dualNodes = new List<global::System.Tuple<int, double, double, double>>();

        public OpenSeesExporter(Document document, StructuralAnalysisOptions analysisOptions = null,
            Action<int, string, string> analysisProgress = null)
        {
            doc = document;
            options = analysisOptions ?? StructuralAnalysisOptions.CreateDefault("");
            progressReporter = analysisProgress;
        }

        private void ReportProgress(int percent, string stage, string detail)
        {
            if (progressReporter != null) progressReporter(percent, stage, detail);
        }

        private int NewDualNode(string connectionUid, string side, double x, double y, double z)
        {
            return Node("connection:" + connectionUid + ":" + side, "connection", "interface_" + side, x, y, z);
        }

        public string Export(string outputPath = null)
        {
            if (string.IsNullOrEmpty(outputPath))
                outputPath = @"F:\EasyBIM\EasyBIM_Model.tcl";

            var optionErrors = options.Validate();
            if (optionErrors.Count > 0)
                throw new InvalidDataException("结构计算参数无效，未开始导出：" + string.Join("；", optionErrors));

            ReportProgress(5, "读取 EasyBIM 模型", "正在扫描墙板、楼板、钢板及螺栓连接件……");
            ScanElements();
            if (walls.Count == 0 && slabs.Count == 0) return "";

            string outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            Directory.CreateDirectory(outputDirectory);
            ReportProgress(10, "G0 模型校验", "正在校验构件身份、划分追踪和截面厚度守恒……");
            LastG0Result = ValidateStructuralModel();
            StructuralSnapshotPath = WriteStructuralSnapshot(outputDirectory, LastG0Result);
            if (!LastG0Result.Passed)
            {
                string detail = string.Join(Environment.NewLine, LastG0Result.Issues
                    .Select(issue => issue.Code + (string.IsNullOrWhiteSpace(issue.ElementUid) ? "" : " [" + issue.ElementUid + "]") + ": " + issue.Message));
                throw new InvalidDataException("G0 结构模型校验失败，未生成 OpenSees 模型。" + Environment.NewLine + detail
                    + Environment.NewLine + "审计文件：" + StructuralSnapshotPath);
            }

            tcl.Clear(); nodeMap.Clear(); analysisNodes.Clear(); connectionConstraints.Clear(); skippedConnections.Clear(); shellMeshNodes.Clear(); wallAnalysisMeshes.Clear(); slabAnalysisMeshes.Clear(); wallHoleRanges.Clear(); wallVerticalContacts.Clear(); concMat.Clear(); concNDMat.Clear(); secCache.Clear(); gravityLoads.Clear(); horizontalModalWeights.Clear(); seismicFloorWeights.Clear(); seismicFloorNodeWeights.Clear(); WallNodeMap.Clear();
            elementResultMap.Clear();
            NodePositions.Clear(); SpringGeomData.Clear(); WallGeomData.Clear(); WallUidData.Clear(); SlabGeomData.Clear();
            WallVisualNodeData.Clear(); SlabVisualNodeData.Clear();
            WallShellVisualCells.Clear(); SlabShellVisualCells.Clear();
            wallNodes.Clear(); slabNodes.Clear(); wallSubdiv.Clear(); slabSubdiv.Clear();
            nodeId = 1; matId = 1; secId = 1; eleId = 1; BoltSpringCount = 0;
            BaseNodeCount = 0;
            estimatedShellNodeCount = 0;

            ReportProgress(15, "建立分析模型", "正在初始化 OpenSees 材料、节点和单元编号……");
            Header();
            WriteModel();
            WriteMaterials();
            ReportProgress(22, "转换连接拓扑", "正在识别每个钢板连接的 Side A / Side B……");
            WriteNodes();
            ReportProgress(36, "生成有限元网格", "正在将全部连接位置写入墙板和楼板壳网格……");
            WriteSections();
            WriteWalls();
            WriteSlabs();
            WriteHorizontalFloorMasses();
            ReportProgress(48, "生成连接弹簧", "正在写入连接局部坐标、本构和旁路控制……");
            WriteSlabWallConnections();
            WriteSprings();
            ReportProgress(54, "施加边界与荷载", "正在生成支座、质量、重力和侧向荷载……");
            WriteBoundaries();
            WriteLoads();
            WriteRecorders();
            WriteAnalysis();

            File.WriteAllLines(outputPath, tcl);
            ElementResultMapPath = WriteElementResultMap(outputDirectory);
            NodeMapPath = WriteNodeMap(outputDirectory);
            ConnectionAuditPath = WritePreSolveConnectionAudit(outputDirectory);
            ConnectionTopologyPath = WriteConnectionTopology(outputDirectory);
            ReportProgress(60, "G0-C 连接校验", "节点、壳单元和全部钢板连接拓扑已经生成并完成审计。 ");
            return outputPath;
        }

        private string WriteNodeMap(string outputDirectory)
        {
            string path = Path.Combine(outputDirectory, "opensees_node_map.json");
            var payload = new
            {
                schema_version = "opensees-node-map/1.0",
                generated_at_utc = DateTime.UtcNow.ToString("o"),
                identity_rule = "component_uid + rounded_xyz; cross-component coincident coordinates remain distinct",
                units = "mm",
                nodes = analysisNodes.Values.OrderBy(n => n.NodeId).Select(n => new
                {
                    node_id = n.NodeId,
                    owner_uid = n.OwnerUid,
                    owner_type = n.OwnerType,
                    role = n.Role,
                    coordinates_mm = new[] { n.X, n.Y, n.Z }
                }).ToList()
            };
            File.WriteAllText(path, JsonConvert.SerializeObject(payload, Formatting.Indented));
            return path;
        }

        private string WritePreSolveConnectionAudit(string outputDirectory)
        {
            string path = Path.Combine(outputDirectory, "pre_solve_connection_audit.json");
            double foundationElevation = walls.Count == 0 ? 0.0 : walls.Min(w => w.BotBaseElev);
            var wallInputs = walls.Where(w => w.ConPts.Count >= 2).Select(w =>
            {
                DbPt a = w.ConPts[0], b = w.ConPts[w.ConPts.Count - 2];
                int baseConnections = springPairs.Where(sd =>
                    {
                        if (sd.sideAUid != w.UniqueId && sd.sideBUid != w.UniqueId) return false;
                        double[] point;
                        return NodePositions.TryGetValue(sd.n1, out point)
                            && Math.Abs(point[2] - w.BotBaseElev) <= 500.0;
                    })
                    .Select(sd => !string.IsNullOrWhiteSpace(sd.layoutAssemblyId)
                        ? sd.layoutAssemblyId : sd.connectionUid)
                    .Distinct(StringComparer.Ordinal)
                    .Count();
                return new StructuralConnectionAuditWallInput
                {
                    WallUid = w.UniqueId,
                    IsFoundationWall = Math.Abs(w.BotBaseElev - foundationElevation) <= 10.0,
                    HasVerticalBearing = wallVerticalContacts.Any(c => c.UpperWallUid == w.UniqueId),
                    BaseLateralConnectionCount = baseConnections,
                    RecommendedBaseConnectionCount = StructuralConnectionAudit.MinimumWallBaseConnectionCount(w.WallLength),
                    MarkerX = 0.5 * (a.X + b.X), MarkerY = 0.5 * (a.Y + b.Y), MarkerZ = w.BotBaseElev + 150.0
                };
            }).ToList();

            var assemblyParts = lPlates.Where(p => !string.IsNullOrWhiteSpace(p.LayoutAssemblyId))
                .Select(p => new
                {
                    id = p.LayoutAssemblyId, source = p.LayoutSourceWallUid, upper = p.LayoutUpperWallUid,
                    type = IsRoofCoverPlate(p) ? "cover" : "l", x = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].X,
                    y = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Y, z = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Z
                })
                .Concat(straightPlates.Where(p => !string.IsNullOrWhiteSpace(p.LayoutAssemblyId))
                .Select(p => new
                {
                    id = p.LayoutAssemblyId, source = p.LayoutSourceWallUid, upper = p.LayoutUpperWallUid,
                    type = "straight", x = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].X,
                    y = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Y, z = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Z
                }))
                .Concat(coverPlates.Where(p => !string.IsNullOrWhiteSpace(p.LayoutAssemblyId))
                .Select(p => new
                {
                    id = p.LayoutAssemblyId, source = p.LayoutSourceWallUid, upper = p.LayoutUpperWallUid,
                    type = "cover", x = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].X,
                    y = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Y, z = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Z
                }))
                .Concat(slabPlates.Where(p => !string.IsNullOrWhiteSpace(p.LayoutAssemblyId))
                .Select(p => new
                {
                    id = p.LayoutAssemblyId, source = p.LayoutSourceWallUid, upper = p.LayoutUpperWallUid,
                    type = "cover", x = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].X,
                    y = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Y, z = p.ConPts.Count == 0 ? 0.0 : p.ConPts[0].Z
                })).ToList();
            var assemblyInputs = assemblyParts.GroupBy(p => p.id).Select(g =>
            {
                var sources = g.Select(p => p.source).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
                var uppers = g.Select(p => p.upper).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
                int separator = g.Key.IndexOf(':');
                string assemblyType = separator > 0 ? g.Key.Substring(0, separator) : "legacy_single_interstory";
                bool oneWallAssembly = assemblyType == "single_side_roof" || assemblyType == "double_side_roof"
                    || assemblyType == StructuralConnectionAudit.UpperWallSlabAssemblyType;
                return new StructuralConnectionAuditAssemblyInput
                {
                    AssemblyId = g.Key,
                    AssemblyType = assemblyType,
                    SourceWallUid = sources.Count == 1 ? sources[0] : "",
                    UpperWallUid = uppers.Count == 1 ? uppers[0] : "",
                    MetadataConsistent = sources.Count == 1 && (oneWallAssembly ? uppers.Count == 0 : uppers.Count == 1),
                    SourceLPlateCount = g.Count(p => p.type == "l"),
                    SourceStraightPlateCount = g.Count(p => p.type == "straight"),
                    SourceCoverPlateCount = g.Count(p => p.type == "cover"),
                    MarkerX = g.Average(p => p.x), MarkerY = g.Average(p => p.y), MarkerZ = g.Average(p => p.z)
                };
            }).ToList();

            var connectionInputs = springPairs.Select(sd =>
            {
                double[] point;
                if (!NodePositions.TryGetValue(sd.n1, out point)) point = new[] { 0.0, 0.0, 0.0 };
                return new StructuralConnectionAuditConnectionInput
                {
                    ConnectionUid = sd.connectionUid,
                    ConnectionType = sd.connectionType,
                    AssemblyId = sd.layoutAssemblyId ?? "",
                    SideAUid = sd.sideAUid,
                    SideBUid = sd.sideBUid,
                    AttachmentValid = sd.attachmentA > 0 && sd.attachmentB > 0
                        && shellMeshNodes.Contains(sd.attachmentA) && shellMeshNodes.Contains(sd.attachmentB),
                    InsideWallOpening = IsConnectionInsideWallOpening(sd, point),
                    MaximumMatchingDistanceMm = Math.Max(sd.sideADistanceMm, sd.sideBDistanceMm),
                    X = point[0], Y = point[1], Z = point[2]
                };
            }).ToList();

            LastConnectionAuditResult = StructuralConnectionAudit.Validate(wallInputs, assemblyInputs, connectionInputs);
            var payload = new
            {
                schema_version = "easybim-pre-solve-connection-audit/1.0",
                generated_at_utc = DateTime.UtcNow.ToString("o"),
                gate = new
                {
                    name = "G0-CW",
                    status = LastConnectionAuditResult.Passed ? "passed" : "failed",
                    error_count = LastConnectionAuditResult.ErrorCount,
                    warning_count = LastConnectionAuditResult.WarningCount,
                    policy = "wall-limb base support + through-assembly completeness + opening exclusion + duplicate connection"
                },
                walls = wallInputs.Select(w => new
                {
                    wall_uid = w.WallUid, foundation = w.IsFoundationWall,
                    vertical_bearing = w.HasVerticalBearing,
                    base_lateral_connections = w.BaseLateralConnectionCount,
                    recommended_connections = w.RecommendedBaseConnectionCount,
                    marker_mm = new[] { w.MarkerX, w.MarkerY, w.MarkerZ }
                }).ToList(),
                assemblies = assemblyInputs.Select(a => new
                {
                    assembly_id = a.AssemblyId, assembly_type = a.AssemblyType,
                    source_wall_uid = a.SourceWallUid, upper_wall_uid = a.UpperWallUid,
                    source_lplates = a.SourceLPlateCount, source_straight_plates = a.SourceStraightPlateCount,
                    source_cover_plates = a.SourceCoverPlateCount,
                    metadata_consistent = a.MetadataConsistent,
                    marker_mm = new[] { a.MarkerX, a.MarkerY, a.MarkerZ }
                }).ToList(),
                issues = LastConnectionAuditResult.Issues.Select(i => new
                {
                    severity = i.Severity, code = i.Code, element_uid = i.ElementUid,
                    assembly_id = i.AssemblyId, message = i.Message,
                    marker_mm = new[] { i.X, i.Y, i.Z }
                }).ToList()
            };
            File.WriteAllText(path, JsonConvert.SerializeObject(payload, Formatting.Indented));
            return path;
        }

        private bool IsConnectionInsideWallOpening(SpringData connection, double[] point)
        {
            foreach (string uid in new[] { connection.sideAUid, connection.sideBUid })
            {
                EbWallPanel wall = walls.FirstOrDefault(w => w.UniqueId == uid);
                if (wall == null || wall.ConPts.Count < 2) continue;
                DbPt a = wall.ConPts[0], b = wall.ConPts[wall.ConPts.Count - 2];
                double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
                if (length2 < 1.0) continue;
                double t = ((point[0] - a.X) * dx + (point[1] - a.Y) * dy) / length2;
                if (IsStrictlyInsideWallHole(uid, t, point[2])) return true;
            }
            return false;
        }

        private string WriteConnectionTopology(string outputDirectory)
        {
            string path = Path.Combine(outputDirectory, "connection_topology_g0c.json");
            var connections = springPairs.Select(sd => new
            {
                connection_uid = sd.connectionUid,
                connection_type = sd.connectionType,
                layout_assembly_id = sd.layoutAssemblyId,
                declared_source_wall_uid = sd.declaredSourceWallUid,
                declared_upper_wall_uid = sd.declaredUpperWallUid,
                matching_rule = sd.matchingRule,
                side_a = new { component_uid = sd.sideAUid, component_type = sd.sideAType, matching_distance_mm = sd.sideADistanceMm, interface_node_id = sd.n1, attachment_node_id = sd.attachmentA, attachment_in_shell = shellMeshNodes.Contains(sd.attachmentA), coupling = sd.couplingA },
                side_b = new { component_uid = sd.sideBUid, component_type = sd.sideBType, matching_distance_mm = sd.sideBDistanceMm, interface_node_id = sd.n2, attachment_node_id = sd.attachmentB, attachment_in_shell = shellMeshNodes.Contains(sd.attachmentB), coupling = sd.couplingB },
                coincident_interface_nodes = AreCoincident(sd.n1, sd.n2),
                nodes_are_distinct = sd.n1 != sd.n2,
                local_axes = new
                {
                    e1 = new[] { sd.ax1, sd.ay1, sd.az1 },
                    e2 = new[] { sd.ax2, sd.ay2, sd.az2 },
                    e3 = new[] { sd.ax3, sd.ay3, sd.az3 }
                },
                constitutive = new
                {
                    solver_mode = options.ConnectionConstitutiveMode,
                    Fa_N = sd.Fa, Da_mm = sd.Da, Fc_N = sd.Fc, Dc_mm = sd.Dc,
                    Fd_N = sd.Fd, Dd_mm = sd.Dd, Vu_N = sd.Vu,
                    Fs_N = sd.Fs, Ds_mm = sd.Ds,
                    rotational_model = sd.rotationalModel,
                    Kr1_Nmm_per_rad = sd.kr1,
                    Kr2_Nmm_per_rad = sd.kr2,
                    Kr3_Nmm_per_rad = sd.kr3
                },
                status = sd.n1 != sd.n2 && !string.IsNullOrWhiteSpace(sd.sideAUid) && !string.IsNullOrWhiteSpace(sd.sideBUid)
                    && shellMeshNodes.Contains(sd.attachmentA) && shellMeshNodes.Contains(sd.attachmentB) ? "generated" : "invalid"
            }).ToList();
            int skipped = SkippedL + SkippedCover + SkippedS + SkippedSt + SkippedLs;
            int invalid = connections.Count(c => c.status == "invalid");
            int legacy = connectionConstraints.Count(c => c.IsLegacyFallback);
            int fallbackCouplings = springPairs.Count(sd =>
                (sd.couplingA ?? "").Contains("fallback") || (sd.couplingB ?? "").Contains("fallback"));
            int componentNodesOutsideShell = analysisNodes.Values.Count(n =>
                (n.OwnerType == "wall" || n.OwnerType == "slab") && !shellMeshNodes.Contains(n.NodeId));
            int longDistanceMatches = springPairs.Count(sd => sd.sideADistanceMm > 1000.0 || sd.sideBDistanceMm > 1000.0);
            int invalidRotationalModels = springPairs.Count(sd => sd.kr1 <= 0 || sd.kr2 <= 0 || sd.kr3 <= 0
                || string.IsNullOrWhiteSpace(sd.rotationalModel));
            List<string> unreachableComponents = FindComponentsUnreachableFromFoundation();
            var issues = new List<object>();
            if (skipped > 0) issues.Add(new { severity="error", code="G0C_CONNECTOR_SIDE_UNRESOLVED", count=skipped, message="部分 EB 连接件未能识别到两个构件侧。" });
            if (invalid > 0) issues.Add(new { severity="error", code="G0C_CONNECTION_IDENTITY_INVALID", count=invalid, message="连接两侧 UID 或独立节点无效。" });
            if (legacy > 0) issues.Add(new { severity="warning", code="G0C_LEGACY_RIGID_RELATION", count=legacy, message="仍有未由 EB 连接件定义的兼容刚性关系，需确认其为现浇/理想刚接或补充连接件。" });
            if (fallbackCouplings > 0) issues.Add(new { severity="warning", code="G0C_COUPLING_FALLBACK", count=fallbackCouplings, message="多连接楼板仍有连接使用最近角点耦合，尚需完成多点局部网格划分。" });
            if (componentNodesOutsideShell > 0) issues.Add(new { severity="error", code="G0C_COMPONENT_NODE_OUTSIDE_SHELL", count=componentNodesOutsideShell, message="存在未进入任何墙板/楼板壳单元的构件节点。" });
            if (longDistanceMatches > 0) issues.Add(new { severity="warning", code="G0C_LONG_DISTANCE_SIDE_MATCH", count=longDistanceMatches, message="部分连接件到所匹配构件边界的距离超过1000mm，需要人工核对 Side A/Side B。" });
            if (invalidRotationalModels > 0) issues.Add(new { severity="error", code="G0C_ROTATIONAL_STIFFNESS_INVALID", count=invalidRotationalModels, message="部分凝聚钢板连接缺少有效的螺栓群等效转动刚度。" });
            if (unreachableComponents.Count > 0) issues.Add(new { severity="error", code="G0C_COMPONENT_GRAPH_UNSUPPORTED", count=unreachableComponents.Count, message="部分构件无法通过显式钢板连接及墙底承压路径追踪到基础。" });
            int wallAuditErrors = LastConnectionAuditResult == null ? 0 : LastConnectionAuditResult.ErrorCount;
            int wallAuditWarnings = LastConnectionAuditResult == null ? 0 : LastConnectionAuditResult.WarningCount;
            if (wallAuditErrors > 0) issues.Add(new { severity="error", code="G0C_WALL_LIMB_AUDIT_FAILED", count=wallAuditErrors, message="墙肢级连接完整性审计未通过，详见 pre_solve_connection_audit.json。" });
            if (wallAuditWarnings > 0) issues.Add(new { severity="warning", code="G0C_WALL_LIMB_AUDIT_WARNING", count=wallAuditWarnings, message="部分墙肢连接覆盖偏低或匹配距离偏大，需要复核。" });
            bool solverTopologyReady = skipped == 0 && invalid == 0 && fallbackCouplings == 0
                && componentNodesOutsideShell == 0 && invalidRotationalModels == 0 && unreachableComponents.Count == 0
                && wallAuditErrors == 0;
            bool readyForExplicitConnectionAnalysis = solverTopologyReady && legacy == 0;
            LastG0CSolverReady = solverTopologyReady;
            var payload = new
            {
                schema_version = "easybim-connection-topology-g0c/1.0",
                generated_at_utc = DateTime.UtcNow.ToString("o"),
                summary = new
                {
                    source_connectors = lPlates.Count + slabPlates.Count + straightPlates.Count + lShapedPlates.Count,
                    generated_connections = connections.Count,
                    skipped_connectors = skipped,
                    legacy_rigid_constraints = legacy,
                    fallback_couplings = fallbackCouplings,
                    component_nodes_outside_shell = componentNodesOutsideShell,
                    long_distance_side_matches = longDistanceMatches,
                    invalid_rotational_models = invalidRotationalModels,
                    explicit_graph_unreachable_components = unreachableComponents.Count,
                    wall_limb_audit_errors = wallAuditErrors,
                    wall_limb_audit_warnings = wallAuditWarnings,
                    explicit_connection_bypasses = connectionConstraints.Count(c => c.Kind == "blocked_bypass"),
                    vertical_bearing_contacts = wallVerticalContacts.Count,
                    supported_upper_walls = wallVerticalContacts.Select(c => c.UpperWallUid).Distinct().Count(),
                    max_bearing_vertical_gap_mm = wallVerticalContacts.Count == 0 ? 0.0 : wallVerticalContacts.Max(c => c.VerticalGapMm),
                    max_bearing_plan_projection_mm = wallVerticalContacts.Count == 0 ? 0.0 : wallVerticalContacts.Max(c => c.PlanProjectionMm)
                },
                gate = new
                {
                    name = "G0-C",
                    enforcement = "block_on_topology_error",
                    solver_topology_ready = solverTopologyReady,
                    ready_for_explicit_connection_analysis = readyForExplicitConnectionAnalysis,
                    message = solverTopologyReady
                        ? (readyForExplicitConnectionAnalysis ? "连接拓扑满足显式连接分析要求。" : "求解拓扑有效，但仍有兼容刚性关系需要研究确认。")
                        : "连接拓扑存在错误，已阻止进入 OpenSees 求解。"
                },
                issues = issues,
                pre_solve_wall_limb_audit_path = ConnectionAuditPath,
                wall_limb_audit_issues = LastConnectionAuditResult == null ? null : LastConnectionAuditResult.Issues,
                unreachable_component_uids = unreachableComponents,
                skipped_connections = skippedConnections,
                bearing_contacts = wallVerticalContacts.Select(c => new
                {
                    upper_wall_uid = c.UpperWallUid,
                    support_uid = c.SupportUid,
                    support_type = c.SupportType,
                    support_slab_uid = c.SupportType == "slab" ? c.SupportUid : null,
                    upper_node_id = c.UpperNode,
                    support_node_id = c.SupportNode,
                    upper_wall_point_mm = new[] { c.X, c.Y, c.Z },
                    vertical_gap_mm = c.VerticalGapMm,
                    plan_projection_mm = c.PlanProjectionMm,
                    constrained_dof = 3
                }).ToList(),
                connections = connections,
                constraints = connectionConstraints
            };
            File.WriteAllText(path, JsonConvert.SerializeObject(payload, Formatting.Indented));
            return path;
        }

        private List<string> FindComponentsUnreachableFromFoundation()
        {
            var all = new HashSet<string>(walls.Select(w => w.UniqueId).Concat(slabs.Select(s => s.UniqueId)));
            var adjacency = all.ToDictionary(uid => uid, uid => new HashSet<string>());
            foreach (var sd in springPairs)
            {
                if (!adjacency.ContainsKey(sd.sideAUid) || !adjacency.ContainsKey(sd.sideBUid)) continue;
                adjacency[sd.sideAUid].Add(sd.sideBUid);
                adjacency[sd.sideBUid].Add(sd.sideAUid);
            }
            foreach (var contact in wallVerticalContacts)
            {
                if (!adjacency.ContainsKey(contact.UpperWallUid) || !adjacency.ContainsKey(contact.SupportUid)) continue;
                adjacency[contact.UpperWallUid].Add(contact.SupportUid);
                adjacency[contact.SupportUid].Add(contact.UpperWallUid);
            }
            double minWallBase = walls.Count == 0 ? double.MaxValue : walls.Min(w => w.BotBaseElev);
            var queue = new Queue<string>();
            var visited = new HashSet<string>();
            foreach (var wall in walls.Where(w => Math.Abs(w.BotBaseElev - minWallBase) <= 10.0))
                if (visited.Add(wall.UniqueId)) queue.Enqueue(wall.UniqueId);
            if (queue.Count == 0 && slabs.Count > 0)
            {
                double minSlab = slabs.Min(s => s.Elevation);
                foreach (var slab in slabs.Where(s => Math.Abs(s.Elevation - minSlab) <= 10.0))
                    if (visited.Add(slab.UniqueId)) queue.Enqueue(slab.UniqueId);
            }
            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                foreach (string next in adjacency[current])
                    if (visited.Add(next)) queue.Enqueue(next);
            }
            return all.Where(uid => !visited.Contains(uid)).OrderBy(uid => uid, StringComparer.Ordinal).ToList();
        }

        private bool AreCoincident(int nodeA, int nodeB)
        {
            double[] a, b;
            if (!NodePositions.TryGetValue(nodeA, out a) || !NodePositions.TryGetValue(nodeB, out b)) return false;
            return Math.Abs(a[0] - b[0]) <= 0.1 && Math.Abs(a[1] - b[1]) <= 0.1 && Math.Abs(a[2] - b[2]) <= 0.1;
        }

        public List<OpenSeesElementResponseExpectation> GetElementResponseExpectations()
        {
            var expectations = elementResultMap.GroupBy(m => new { m.ResponseFile, m.NodeCount })
                .OrderBy(g => g.Key.ResponseFile, StringComparer.Ordinal)
                .Select(g => new OpenSeesElementResponseExpectation
                {
                    FileName = g.Key.ResponseFile,
                    ElementCount = g.Count(),
                    ComponentsPerElement = g.Key.NodeCount * 6
                }).ToList();
            expectations.AddRange(elementResultMap.GroupBy(m => new { m.SectionResponseFile, m.IntegrationPointCount, m.SectionComponentsPerPoint })
                .OrderBy(g => g.Key.SectionResponseFile, StringComparer.Ordinal)
                .Select(g => new OpenSeesElementResponseExpectation
                {
                    FileName = g.Key.SectionResponseFile,
                    ElementCount = g.Count(),
                    ComponentsPerElement = g.Key.IntegrationPointCount * g.Key.SectionComponentsPerPoint
                }));
            return expectations;
        }

        private string WriteElementResultMap(string outputDirectory)
        {
            string path = Path.Combine(outputDirectory, "element_result_map.json");
            var payload = new
            {
                schema_version = "opensees-element-map/1.0",
                generated_at_utc = DateTime.UtcNow.ToString("o"),
                response_basis = "OpenSees shell force response; global nodal generalized forces",
                units = new { force = "N", moment = "N*mm" },
                elements = elementResultMap.OrderBy(m => m.OpenSeesElementId).Select(m => new
                {
                    opensees_element_id = m.OpenSeesElementId,
                    source_element_uid = m.SourceElementUid,
                    source_element_type = m.SourceElementType,
                    opensees_element_type = m.OpenSeesElementType,
                    response_file = m.ResponseFile,
                    section_response_file = m.SectionResponseFile,
                    node_count = m.NodeCount,
                    segment_index = m.SegmentIndex,
                    integration_point_count = m.IntegrationPointCount,
                    section_components_per_point = m.SectionComponentsPerPoint,
                    node_ids = m.NodeIds,
                    node_coordinates_mm = m.NodeCoordinates
                }).ToList()
            };
            File.WriteAllText(path, JsonConvert.SerializeObject(payload, Formatting.Indented));
            return path;
        }

        private void MapShellElement(int elementId, string sourceUid, string sourceType,
            string openSeesType, string responseFile, int[] nodes, int segmentIndex)
        {
            var entry = new StructuralElementResultMapEntry
            {
                OpenSeesElementId = elementId,
                SourceElementUid = sourceUid ?? "",
                SourceElementType = sourceType ?? "",
                OpenSeesElementType = openSeesType,
                ResponseFile = responseFile,
                SectionResponseFile = responseFile.Replace("_forces.txt", "_section_forces.txt"),
                NodeCount = nodes.Length,
                SegmentIndex = segmentIndex
            };
            foreach (int node in nodes)
            {
                shellMeshNodes.Add(node);
                entry.NodeIds.Add(node);
                double[] position;
                if (!NodePositions.TryGetValue(node, out position))
                    throw new InvalidDataException("壳单元节点缺少坐标: " + node);
                entry.NodeCoordinates.Add(position[0]);
                entry.NodeCoordinates.Add(position[1]);
                entry.NodeCoordinates.Add(position[2]);
            }
            elementResultMap.Add(entry);
        }

        private StructuralModelGateResult ValidateStructuralModel()
        {
            g0TraceInputs.Clear();
            g0SectionInputs.Clear();
            foreach (EbWallPanel wall in walls)
            {
                g0TraceInputs.Add(StructuralElementIdentity.BuildWallTrace(wall));
                g0SectionInputs.Add(new StructuralSectionInput
                {
                    SectionId = "wall:" + wall.UniqueId, ElementUid = wall.UniqueId, TotalThickness = wall.Thickness,
                    LayerThicknesses = BuildWallLayers(wall)
                });
            }
            foreach (EbSlab slab in slabs)
            {
                g0TraceInputs.Add(StructuralElementIdentity.BuildSlabTrace(slab));
                g0SectionInputs.Add(new StructuralSectionInput
                {
                    SectionId = "slab:" + slab.UniqueId, ElementUid = slab.UniqueId, TotalThickness = slab.Thickness,
                    LayerThicknesses = BuildSlabLayers(slab)
                });
            }
            return StructuralModelGate.Validate(g0TraceInputs, g0SectionInputs);
        }

        private string WriteStructuralSnapshot(string outputDirectory, StructuralModelGateResult result)
        {
            string path = Path.Combine(outputDirectory, "structural_model_g0.json");
            var sourceElements = g0TraceInputs
                .OrderBy(t => t.ElementUid, StringComparer.Ordinal)
                .Select(t => new
                {
                    uid = t.ElementUid, type = t.ElementType, scheme_id = t.SchemeId,
                    parent_uid = t.ParentUid, segment_id = t.SegmentId,
                    persisted_fingerprint = t.PersistedFingerprint,
                    recomputed_fingerprint = t.RecomputedFingerprint,
                    trace_mode = string.IsNullOrWhiteSpace(t.SchemeId) ? "native" : "sliced"
                }).ToList();
            var payload = new
            {
                schema_version = "structural-model-g0/1.0",
                generated_at_utc = DateTime.UtcNow.ToString("o"),
                scheme_id = result.EffectiveSchemeId,
                payload_sha256 = result.PayloadSha256,
                units = new { force = "N", length = "mm", stress = "MPa" },
                analysis_parameters = new
                {
                    seismic_grade_override = options.SeismicGradeOverride,
                    alpha_max_override = options.AlphaMaxOverride,
                    seismic_direction = options.SeismicDirection,
                    concrete_unit_weight_kn_m3 = options.ConcreteUnitWeightKNPerM3,
                    gravity_load_factor = options.GravityLoadFactor,
                    seismic_weight_factor = options.SeismicWeightFactor,
                    seismic_load_factor = options.SeismicLoadFactor,
                    modal_mass_model = "distributed-horizontal-with-1e-6-vertical-stabilizer",
                    connection_constitutive_mode = options.ConnectionConstitutiveMode,
                    static_steps = options.StaticSteps,
                    convergence_tolerance = options.ConvergenceTolerance,
                    max_iterations = options.MaxIterations,
                    mode_count = options.ModeCount,
                    timeout_seconds = options.TimeoutSeconds,
                    drift_limit_denominator = options.DriftLimitDenominator,
                    min_shear_weight_ratio = options.MinShearWeightRatio
                },
                source_elements = sourceElements,
                sections = g0SectionInputs.OrderBy(s => s.SectionId, StringComparer.Ordinal).Select(s => new
                {
                    section_id = s.SectionId,
                    element_uid = s.ElementUid,
                    total_thickness_mm = s.TotalThickness,
                    layer_thicknesses_mm = s.LayerThicknesses,
                    layer_sum_mm = s.LayerThicknesses == null ? 0 : s.LayerThicknesses.Sum()
                }).ToList(),
                gate = new
                {
                    name = "G0",
                    status = result.Passed ? "passed" : "failed",
                    issues = result.Issues.Select(i => new { code = i.Code, element_uid = i.ElementUid, message = i.Message }).ToList()
                }
            };
            File.WriteAllText(path, JsonConvert.SerializeObject(payload, Formatting.Indented));
            return path;
        }

        private static double EquivalentRebarThickness(double diameter, double spacing)
        {
            if (diameter <= 0 || spacing <= 0) return double.NaN;
            return Math.PI * diameter * diameter / (4.0 * spacing);
        }

        private static List<double> BuildWallLayers(EbWallPanel wall)
        {
            double cov = RoundLayer(Math.Min(15.0, wall.Thickness * 0.1));
            double tV = RoundLayer(EquivalentRebarThickness(wall.VerticalRebarDia, wall.VerticalRebarSpacing));
            double tH = RoundLayer(EquivalentRebarThickness(wall.HorizontalRebarDia, wall.HorizontalRebarSpacing));
            double core = wall.Thickness - 2 * cov - 2 * tH - 2 * tV;
            return new List<double> { cov, tH, tV, core, tV, tH, cov };
        }

        private static List<double> BuildSlabLayers(EbSlab slab)
        {
            double cov = RoundLayer(Math.Min(15.0, slab.Thickness * 0.1));
            double tTX = RoundLayer(EquivalentRebarThickness(slab.TopRebarDiaX, slab.TopRebarSpacingX));
            double tTY = RoundLayer(EquivalentRebarThickness(slab.TopRebarDiaY, slab.TopRebarSpacingY));
            double tBX = RoundLayer(EquivalentRebarThickness(slab.BotRebarDiaX, slab.BotRebarSpacingX));
            double tBY = RoundLayer(EquivalentRebarThickness(slab.BotRebarDiaY, slab.BotRebarSpacingY));
            double core = slab.Thickness - 2 * cov - tTX - tTY - tBX - tBY;
            return new List<double> { cov, tTX, tTY, core, tBX, tBY, cov };
        }

        private static double RoundLayer(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value)
                ? value : Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }

        // ========== 扫描 ==========
        private void ScanElements()
        {
            walls.Clear(); slabs.Clear(); lPlates.Clear(); coverPlates.Clear(); slabPlates.Clear(); straightPlates.Clear();
            lShapedPlates.Clear(); wallHoles.Clear();
            var seenIds = new HashSet<string>();

            Action<View> scan = (v) => {
                if (v == null) return;
                foreach (DbElement ele in doc.GetElements(v))
                {
                    if (!seenIds.Add(ele.UniqueId)) continue; // 跨视图去重
                    if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) walls.Add(wp);
                    if (ele.GetType().Name == "EbSlab" && ele is EbSlab sl && sl.ConPts.Count >= 4) slabs.Add(sl);
                    if (ele is EbVerticalLPlate lp && lp.ConPts.Count >= 4) lPlates.Add(lp);
                    if (ele is EbCoverPlate cp && cp.ConPts.Count >= 3) coverPlates.Add(cp);
                    if (ele is EbSlabPlate sp && sp.ConPts.Count >= 3) slabPlates.Add(sp);
                    if (ele is EbStraightPlate stp && stp.ConPts.Count >= 3 && !stp.IsContinuousWallBackingPlate) straightPlates.Add(stp);
                    if (ele is EbLShapedPlate lsp && lsp.ConPts.Count >= 5) lShapedPlates.Add(lsp);
                    if (ele is EbWallHole hole && hole.ConPts.Count >= 2) wallHoles.Add(hole);
                }
            };

            scan(doc.ActiveView2D);
            var views = doc.GetViews(ViewFilter.FloorView);
            if (views != null)
                foreach (var fv in views) scan(doc.GetViewByUniqueId(fv.UniqueId));
        }

        // ========== 文件头 ==========
        private void Header()
        {
            tcl.Add("# =================================================================");
            tcl.Add("# EasyBIM -> OpenSEES");
            tcl.Add("# " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            tcl.Add("# 墙板:" + walls.Count + " 楼板:" + slabs.Count);
            tcl.Add("# L板:" + LPlateCount + " 盖板:" + CoverPlateCount + " 平钢板:" + slabPlates.Count + " 直钢板:" + straightPlates.Count + " L型钢板:" + lShapedPlates.Count);
            tcl.Add("# 单位: N, mm, MPa");
            tcl.Add(string.Format("# 参数: γc={0:F3}kN/m3, gravityFactor={1:F3}, seismicWeightFactor={2:F3}, seismicFactor={3:F3}, direction={4}",
                options.ConcreteUnitWeightKNPerM3, options.GravityLoadFactor, options.SeismicWeightFactor,
                options.SeismicLoadFactor, options.SeismicDirection));
            tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "# 四边形壳网格最大边长: {0:F1} mm", options.ShellMeshMaxSizeMm));
            tcl.Add("# =================================================================");
            tcl.Add("");
        }

        // ========== 模型 ==========
        private void WriteModel()
        {
            tcl.Add("model BasicBuilder -ndm 3 -ndf 6;");
            tcl.Add("");
        }

        // ========== 材料 ==========
        private void WriteMaterials()
        {
            tcl.Add("# --- 材料 ---");
            var used = new HashSet<ConcreteStrength>();
            foreach (var w in walls) used.Add(w.MaterialStrength);
            foreach (var s in slabs) used.Add(s.MaterialStrength);
            if (used.Count == 0) used.Add(ConcreteStrength.C30);

            foreach (var cs in used)
            {
                double fc = -Fc(cs);
                int id = matId++;
                concMat[cs] = id;
                tcl.Add(string.Format("uniaxialMaterial Concrete01 {0}  {1:F1}  -0.002  {2:F1}  -0.0035;  # {3}",
                    id, fc, fc * 0.2, cs));

                // 对应的 nDMaterial (用于壳截面)
                int ndId = matId++;
                concNDMat[cs] = ndId;
                double E = Ec(cs);
                tcl.Add(string.Format("nDMaterial ElasticIsotropic {0}  {1:F0}  0.2  0.0;  # {2} E={1:F0}MPa；质量由水平节点质量单独施加",
                    ndId, E, cs));
            }

            int steel = matId++;
            steelMatTag = steel;
            tcl.Add(string.Format("uniaxialMaterial Steel02 {0}  400.0  200000.0  0.01  18.5  0.925  0.15;  # HRB400", steel));

            int q235 = matId++;
            tcl.Add(string.Format("uniaxialMaterial Elastic {0}  206000.0;  # Q235", q235));
            tcl.Add("");
        }

        private double Fc(ConcreteStrength cs)
        {
            switch (cs)
            {
                case ConcreteStrength.C20: return 13.4;
                case ConcreteStrength.C30: return 20.1;
                case ConcreteStrength.C40: return 26.8;
                case ConcreteStrength.C50: return 32.4;
                case ConcreteStrength.C60: return 38.5;
                case ConcreteStrength.C70: return 44.5;
                default: return 20.1;
            }
        }

        private double Ec(ConcreteStrength cs) { return 4700.0 * Math.Sqrt(Fc(cs)); }

        // ========== 节点 ==========
        private int Node(string ownerUid, string ownerType, string role, double x, double y, double z)
        {
            string safeOwner = string.IsNullOrWhiteSpace(ownerUid) ? "unowned" : ownerUid;
            string key = safeOwner + "|" + Math.Round(x, 1) + "_" + Math.Round(y, 1) + "_" + Math.Round(z, 1);
            if (!nodeMap.TryGetValue(key, out int id))
            {
                id = nodeId++;
                nodeMap[key] = id;
                NodePositions[id] = new[] { x, y, z };
                analysisNodes[id] = new AnalysisNodeRecord
                {
                    NodeId = id,
                    OwnerUid = safeOwner,
                    OwnerType = ownerType ?? "",
                    Role = role ?? "mesh",
                    X = x,
                    Y = y,
                    Z = z
                };
            }
            return id;
        }

        private int WallNode(EbWallPanel wall, double x, double y, double z, string role = "mesh")
        {
            return Node(wall.UniqueId, "wall", role, x, y, z);
        }

        private int SlabNode(EbSlab slab, double x, double y, double z, string role = "mesh")
        {
            return Node(slab.UniqueId, "slab", role, x, y, z);
        }

        private void WriteNodes()
        {
            tcl.Add("# --- 节点 ---");
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                // 数组对象会被 SpringData 持有；实际节点在洞口网格完成后原位填入，
                // 避免先创建随后没有壳单元使用的墙角孤立节点。
                wallNodes[wall.UniqueId] = new int[4];
            }
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                slabNodes[slab.UniqueId] = new int[4];
            }

            // --- 预生成弹簧节点对 (投影法: 找板所属墙/楼板, 不依赖角部节点距离) ---
            springPairs.Clear(); dualNodes.Clear();
            double fc2 = 20.1, ft2 = 1.78;
            if (walls.Count > 0) { fc2 = Fc(walls[0].MaterialStrength); ft2 = 0.1 * fc2; }

            // 辅助: 点到线段最近距离+最近端点
            Func<double,double,double,double,double,double,global::System.Tuple<double,double,double>> nearestOnSeg = (px,py,x1,y1,x2,y2) => {
                double dx=x2-x1, dy=y2-y1, len2=dx*dx+dy*dy;
                if(len2<0.01) return new global::System.Tuple<double,double,double>(x1,y1,Math.Sqrt((px-x1)*(px-x1)+(py-y1)*(py-y1)));
                double t=((px-x1)*dx+(py-y1)*dy)/len2;
                t=Math.Max(0,Math.Min(1,t));
                double rx=x1+t*dx, ry=y1+t*dy;
                return new global::System.Tuple<double,double,double>(rx,ry,Math.Sqrt((px-rx)*(px-rx)+(py-ry)*(py-ry)));
            };

            // 辅助: 点在多边形内
            Func<double,double,List<DbPt>,bool> pointInPoly = (px,py,pts) => {
                bool inside=false; int j=pts.Count-1;
                for(int i=0;i<pts.Count;i++){if((pts[i].Y>py)!=(pts[j].Y>py)&&px<(pts[j].X-pts[i].X)*(py-pts[i].Y)/(pts[j].Y-pts[i].Y)+pts[i].X)inside=!inside;j=i;}
                return inside;
            };
            Func<double,double,List<DbPt>,double> distanceToPoly = (px,py,pts) => {
                if (pointInPoly(px,py,pts)) return 0.0;
                double best=double.MaxValue;
                int count=Math.Min(4,pts.Count);
                for(int i=0;i<count;i++){
                    int j=(i+1)%count;
                    var r=nearestOnSeg(px,py,pts[i].X,pts[i].Y,pts[j].X,pts[j].Y);
                    if(r.Item3<best)best=r.Item3;
                }
                return best;
            };

            int skippedL=0,skippedCover=0,skippedS=0,skippedSt=0;
            foreach (var lp in lPlates)
            {
                if (lp.ConPts.Count < 4) continue;
                bool isRoofCover = IsRoofCoverPlate(lp);
                bool isUpperWallSlab = Cmd_10_WallSlabJoint.IsUpperWallSlabAssembly(lp.LayoutAssemblyId);
                var declaredOwners = isUpperWallSlab ? CompleteConnectionOwnership.Owners(lp) : null;
                string connectionType = isRoofCover ? "wall_slab_cover" : "wall_slab_lplate";
                double cx=lp.ConPts[0].X,cy=lp.ConPts[0].Y,cz=lp.ConPts[0].Z;
                double intoWallX=lp.ConPts[2].X-cx, intoWallY=lp.ConPts[2].Y-cy;
                double intoWallLength=Math.Sqrt(intoWallX*intoWallX+intoWallY*intoWallY);
                if(intoWallLength>0.01){intoWallX/=intoWallLength;intoWallY/=intoWallLength;}
                // L板第三控制点指向墙体，反向取样才是该L板所属的楼板一侧。
                double slabProbeDistance=Math.Max(150.0,lp.SlabLegLength/2.0);
                double slabProbeX=cx-intoWallX*slabProbeDistance;
                double slabProbeY=cy-intoWallY*slabProbeDistance;
                int[] sNodes=null; EbSlab matchedSlab=null; double bestSD=double.MaxValue;
                foreach(var sl in slabs){
                    if(sl.ConPts.Count<4)continue;
                    if(isUpperWallSlab && (declaredOwners == null || !declaredOwners.Contains(sl.UniqueId)))continue;
                    if(Math.Abs(sl.Elevation-cz)>800)continue;
                    double dz=distanceToPoly(slabProbeX,slabProbeY,sl.ConPts);
                    if(dz<bestSD){bestSD=dz; sNodes=slabNodes[sl.UniqueId]; matchedSlab=sl;}
                }
                int[] wNodes=null; EbWallPanel matchedWall=null; double bestWD=double.MaxValue;
                var wallCandidates = new List<global::System.Tuple<EbWallPanel,int[],double,double,bool>>();
                foreach(var w in walls){
                    if(w.ConPts.Count<2)continue;
                    double zT=w.TopBaseElev,zB=w.BotBaseElev;
                    if(cz<zB-500||cz>zT+500)continue;
                    var r=nearestOnSeg(cx,cy,w.ConPts[0].X,w.ConPts[0].Y,w.ConPts[w.ConPts.Count-2].X,w.ConPts[w.ConPts.Count-2].Y);
                    double verticalDistance=cz<zB?zB-cz:(cz>zT?cz-zT:0.0);
                    bool isWallAboveSlab=matchedSlab!=null
                        && zB>=matchedSlab.Elevation-10.0
                        && zB-matchedSlab.Elevation<=250.0
                        && r.Item3<=500.0;
                    wallCandidates.Add(new global::System.Tuple<EbWallPanel,int[],double,double,bool>(
                        w,wallNodes[w.UniqueId],r.Item3,verticalDistance,isWallAboveSlab));
                }
                // 同一层上下墙在平面上重合时，单纯按平面距离会把楼板上表面的连接板
                // 错配给下层墙。板位于楼板顶面时优先匹配上层墙脚；位于板底/板内时
                // 则按三维邻近度匹配下层墙顶。这样上下表面钢板仍各自保留独立弹簧。
                bool plateAtSlabTop=matchedSlab!=null && Math.Abs(cz-matchedSlab.Elevation)<=30.0;
                bool hasUpperCandidate=plateAtSlabTop && wallCandidates.Any(c=>c.Item5);
                double bestWallScore=double.MaxValue;
                foreach(var candidate in wallCandidates){
                    if(hasUpperCandidate&&!candidate.Item5)continue;
                    double score=candidate.Item3+candidate.Item4;
                    if(score<bestWallScore){
                        bestWallScore=score;
                        bestWD=candidate.Item3;
                        matchedWall=candidate.Item1;
                        wNodes=candidate.Item2;
                    }
                }
                // Step10生成件优先按声明的上下墙身份映射，几何最近邻仅作为旧模型回退。
                string preferredWallUid = plateAtSlabTop && !string.IsNullOrWhiteSpace(lp.LayoutUpperWallUid)
                    ? lp.LayoutUpperWallUid : lp.LayoutSourceWallUid;
                if (!string.IsNullOrWhiteSpace(preferredWallUid))
                {
                    EbWallPanel declaredWall = walls.FirstOrDefault(w => w.UniqueId == preferredWallUid);
                    if (declaredWall != null)
                    {
                        var declaredDistance = nearestOnSeg(cx,cy,declaredWall.ConPts[0].X,declaredWall.ConPts[0].Y,
                            declaredWall.ConPts[declaredWall.ConPts.Count-2].X,declaredWall.ConPts[declaredWall.ConPts.Count-2].Y);
                        matchedWall = declaredWall;
                        wNodes = wallNodes[declaredWall.UniqueId];
                        bestWD = declaredDistance.Item3;
                        hasUpperCandidate = plateAtSlabTop && preferredWallUid == lp.LayoutUpperWallUid;
                    }
                }
                if(wNodes==null||sNodes==null){if(isRoofCover)skippedCover++;else skippedL++; skippedConnections.Add(new SkippedConnectionRecord{ConnectionUid=lp.UniqueId,ConnectionType=connectionType,CoordinatesMm=new[]{cx,cy,cz},Reason=wNodes==null?"未识别墙板侧":"未识别楼板侧"}); continue;}
                int n1=NewDualNode(lp.UniqueId,"A",cx,cy,cz);int n2=NewDualNode(lp.UniqueId,"B",cx,cy,cz);
                double dwx=lp.ConPts[1].X-cx, dwy=lp.ConPts[1].Y-cy;
                double dwL=Math.Sqrt(dwx*dwx+dwy*dwy); if(dwL>0.01){dwx/=dwL;dwy/=dwL;}
                double nwx=lp.ConPts[2].X-cx, nwy=lp.ConPts[2].Y-cy;
                double nwL=Math.Sqrt(nwx*nwx+nwy*nwy); if(nwL>0.01){nwx/=nwL;nwy/=nwL;}
                double tpL=lp.PlateThickness,pwL=lp.PlateWidth,bdL=lp.BoltDiameter;
                int nbL=isRoofCover?4:8,npL=1;double lpDL=pwL-2*lp.EdgeDist;
                var bb=CalcTensileBackbone(tpL,pwL,bdL,nbL,npL,lpDL,fc2,ft2);
                double Fa=bb[0],Da=bb[1],Fc=bb[3],Dc=bb[4],Fd=bb[5],Dd=bb[6];
                double Vu=CalcShearCapacity(tpL,pwL,bdL,nbL,npL,lpDL,ft2,100,140);
                var lData = new SpringData{connectionUid=lp.UniqueId,connectionType=connectionType,layoutAssemblyId=lp.LayoutAssemblyId,declaredSourceWallUid=lp.LayoutSourceWallUid,declaredUpperWallUid=lp.LayoutUpperWallUid,matchingRule=isUpperWallSlab?"declared_upper_wall_and_slab_through_bolt":(isRoofCover?"declared_wall_and_roof_slab":(hasUpperCandidate?"slab_top_to_upper_wall_base":"3d_nearest_wall_surface")),sideAUid=matchedWall.UniqueId,sideAType="wall",sideBUid=matchedSlab.UniqueId,sideBType="slab",sideADistanceMm=bestWD,sideBDistanceMm=bestSD,n1=n1,n2=n2,elem1Nodes=wNodes,elem2Nodes=sNodes,Fa=Fa,Da=Da,Fc=Fc,Dc=Dc,Fd=Fd,Dd=Dd,Vu=Vu,isShearOnly=false,axialDirection=1,
                    useOrient=true, ox1=nwx,oy1=nwy,oz1=0, ox2=dwx,oy2=dwy,oz2=0, bx=nwx,by=nwy,bz=0,
                    ax1=nwx,ay1=nwy,az1=0, ax2=dwx,ay2=dwy,az2=0, ax3=0,ay3=0,az3=1};
                ApplyBoltGroupRotationalStiffness(lData,
                    isRoofCover ? 0.0 : Math.Max(0.0, (lp.SlabLegLength - 2.0 * lp.EdgeDist) / 2.0),
                    Math.Max(0.0, lp.PlateWidth / 2.0 - lp.EdgeDist),
                    Math.Max(0.0, (lp.WallLegLength - 2.0 * lp.EdgeDist) / 2.0));
                springPairs.Add(lData);
            }
            foreach (var cp in coverPlates)
            {
                if (Cmd_10_WallSlabJoint.IsUpperWallSlabAssembly(cp.LayoutAssemblyId)) continue;
                if (cp.ConPts.Count < 3) continue;
                double cx=cp.ConPts[0].X,cy=cp.ConPts[0].Y,cz=cp.ConPts[0].Z;

                EbWallPanel matchedWall = null;
                int[] wNodes = null;
                double bestWD = double.MaxValue;
                if (!string.IsNullOrWhiteSpace(cp.LayoutSourceWallUid))
                {
                    matchedWall = walls.FirstOrDefault(w => w.UniqueId == cp.LayoutSourceWallUid);
                    if (matchedWall != null)
                    {
                        wNodes = wallNodes[matchedWall.UniqueId];
                        bestWD = nearestOnSeg(cx,cy,matchedWall.ConPts[0].X,matchedWall.ConPts[0].Y,
                            matchedWall.ConPts[matchedWall.ConPts.Count-2].X,matchedWall.ConPts[matchedWall.ConPts.Count-2].Y).Item3;
                    }
                }
                if (matchedWall == null)
                {
                    foreach (var wall in walls)
                    {
                        if (wall.ConPts.Count < 2 || cz < wall.BotBaseElev-500 || cz > wall.TopBaseElev+500) continue;
                        var r = nearestOnSeg(cx,cy,wall.ConPts[0].X,wall.ConPts[0].Y,
                            wall.ConPts[wall.ConPts.Count-2].X,wall.ConPts[wall.ConPts.Count-2].Y);
                        if (r.Item3 < bestWD) { bestWD=r.Item3; matchedWall=wall; wNodes=wallNodes[wall.UniqueId]; }
                    }
                }

                EbSlab matchedSlab = null;
                int[] sNodes = null;
                double bestSD = double.MaxValue;
                foreach (var slab in slabs)
                {
                    if (slab.ConPts.Count < 4 || Math.Abs(slab.Elevation-cz) > 300.0) continue;
                    double distance = distanceToPoly(cx,cy,slab.ConPts);
                    if (distance < bestSD) { bestSD=distance; matchedSlab=slab; sNodes=slabNodes[slab.UniqueId]; }
                }
                if (wNodes==null || sNodes==null)
                {
                    skippedCover++;
                    skippedConnections.Add(new SkippedConnectionRecord{ConnectionUid=cp.UniqueId,ConnectionType="wall_slab_cover",
                        CoordinatesMm=new[]{cx,cy,cz},Reason=wNodes==null?"未识别盖板墙侧":"未识别盖板楼板侧"});
                    continue;
                }

                int n1=NewDualNode(cp.UniqueId,"A",cx,cy,cz), n2=NewDualNode(cp.UniqueId,"B",cx,cy,cz);
                double dwx=cp.ConPts[1].X-cx,dwy=cp.ConPts[1].Y-cy;
                double dwLen=Math.Sqrt(dwx*dwx+dwy*dwy); if(dwLen>0.01){dwx/=dwLen;dwy/=dwLen;} else {dwx=1;dwy=0;}
                double nwx=-dwy,nwy=dwx;
                if (matchedWall != null)
                {
                    DbPt a=matchedWall.ConPts[0], b=matchedWall.ConPts[matchedWall.ConPts.Count-2];
                    double wx=b.X-a.X, wy=b.Y-a.Y, wl=Math.Sqrt(wx*wx+wy*wy);
                    if(wl>0.01)
                    {
                        wx/=wl;wy/=wl;nwx=-wy;nwy=wx;
                        var projection=nearestOnSeg(cx,cy,a.X,a.Y,b.X,b.Y);
                        double sideX=cx-projection.Item1, sideY=cy-projection.Item2;
                        double sideLength=Math.Sqrt(sideX*sideX+sideY*sideY);
                        if(sideLength>0.01)
                        {
                            sideX/=sideLength;sideY/=sideLength;
                            double probeX=cx+sideX*Math.Max(150.0,cp.LegLength/2.0);
                            double probeY=cy+sideY*Math.Max(150.0,cp.LegLength/2.0);
                            matchedSlab=null;sNodes=null;bestSD=double.MaxValue;
                            foreach(var slab in slabs)
                            {
                                if(slab.ConPts.Count<4||Math.Abs(slab.Elevation-cz)>300.0)continue;
                                double distance=distanceToPoly(probeX,probeY,slab.ConPts);
                                if(distance<bestSD){bestSD=distance;matchedSlab=slab;sNodes=slabNodes[slab.UniqueId];}
                            }
                        }
                    }
                }
                double tp=cp.PlateThickness,pw=cp.PlateWidth,bd=cp.BoltDiameter;
                int nb=4,np=1;double lpD=Math.Max(1.0,pw-2*cp.EdgeDist);
                var bb=CalcTensileBackbone(tp,pw,bd,nb,np,lpD,fc2,ft2);
                double vu=CalcShearCapacity(tp,pw,bd,nb,np,lpD,ft2,100,140);
                var coverData = new SpringData{connectionUid=cp.UniqueId,connectionType="wall_slab_cover",
                    layoutAssemblyId=cp.LayoutAssemblyId,declaredSourceWallUid=cp.LayoutSourceWallUid,
                    declaredUpperWallUid=cp.LayoutUpperWallUid,matchingRule="declared_wall_and_roof_slab",
                    sideAUid=matchedWall.UniqueId,sideAType="wall",sideBUid=matchedSlab.UniqueId,sideBType="slab",
                    sideADistanceMm=bestWD,sideBDistanceMm=bestSD,n1=n1,n2=n2,elem1Nodes=wNodes,elem2Nodes=sNodes,
                    Fa=bb[0],Da=bb[1],Fc=bb[3],Dc=bb[4],Fd=bb[5],Dd=bb[6],Vu=vu,isShearOnly=false,axialDirection=1,
                    useOrient=true,ox1=nwx,oy1=nwy,oz1=0,ox2=dwx,oy2=dwy,oz2=0,
                    bx=nwx,by=nwy,bz=0,ax1=nwx,ay1=nwy,az1=0,ax2=dwx,ay2=dwy,az2=0,ax3=0,ay3=0,az3=1};
                ApplyBoltGroupRotationalStiffness(coverData,0.0,
                    Math.Max(0.0,cp.PlateWidth/2.0-cp.EdgeDist),Math.Max(0.0,cp.LegLength/2.0-cp.EdgeDist));
                springPairs.Add(coverData);
            }
            foreach (var sp in slabPlates)
            {
                if(sp.ConPts.Count<3)continue;
                double cx=sp.ConPts[0].X,cy=sp.ConPts[0].Y,cz=sp.ConPts[0].Z;
                int[] sNodes1=null,sNodes2=null;double bestD1=double.MaxValue,bestD2=double.MaxValue;
                string sid1="",sid2="";
                foreach(var sl in slabs){
                    if(sl.ConPts.Count<4)continue;
                    if(Math.Abs(sl.Elevation-cz)>800)continue;
                    double dz=distanceToPoly(cx,cy,sl.ConPts);
                    int[] ns=slabNodes[sl.UniqueId];
                    string sid=sl.UniqueId;
                    if(dz<bestD1){bestD2=bestD1;sNodes2=sNodes1;sid2=sid1;bestD1=dz;sNodes1=ns;sid1=sid;}
                    else if(dz<bestD2&&sid!=sid1){bestD2=dz;sNodes2=ns;sid2=sid;}
                }
                if(sNodes1==null||sNodes2==null){skippedS++;skippedConnections.Add(new SkippedConnectionRecord{ConnectionUid=sp.UniqueId,ConnectionType="slab_slab_plate",CoordinatesMm=new[]{cx,cy,cz},Reason="未识别两个不同楼板侧"});continue;}
                int n1=NewDualNode(sp.UniqueId,"A",cx,cy,cz);int n2=NewDualNode(sp.UniqueId,"B",cx,cy,cz);
                double tpS=sp.PlateThickness,pwS=sp.BaseHeight,bdS=sp.BoltDiameter;
                int nbS=sp.BoltNumPerSide*2,npS=2;double lpDS=sp.BaseWidth-2*sp.EdgeDist;
                var bb2=CalcTensileBackbone(tpS,pwS,bdS,nbS,npS,lpDS,fc2,ft2);
                double Fa2=bb2[0],Da2=bb2[1],Fc2=bb2[3],Dc2=bb2[4],Fd2=bb2[5],Dd2=bb2[6];
                double Vu2=CalcShearCapacity(tpS,pwS,bdS,nbS,npS,lpDS,ft2,100,140);
                double ssx=sp.ConPts[1].X-cx, ssy=sp.ConPts[1].Y-cy;
                double ssL=Math.Sqrt(ssx*ssx+ssy*ssy);
                if(ssL>0.01){ssx/=ssL;ssy/=ssL;} else {ssx=1;ssy=0;}
                double stx=-ssy, sty=ssx;
                var slabData = new SpringData{connectionUid=sp.UniqueId,connectionType="slab_slab_plate",layoutAssemblyId=sp.LayoutAssemblyId,declaredSourceWallUid=sp.LayoutSourceWallUid,declaredUpperWallUid=sp.LayoutUpperWallUid,sideAUid=sid1,sideAType="slab",sideBUid=sid2,sideBType="slab",sideADistanceMm=bestD1,sideBDistanceMm=bestD2,n1=n1,n2=n2,elem1Nodes=sNodes1,elem2Nodes=sNodes2,Fa=Fa2,Da=Da2,Fc=Fc2,Dc=Dc2,Fd=Fd2,Dd=Dd2,Vu=Vu2,isShearOnly=false,axialDirection=3,
                    useOrient=true,ox1=ssx,oy1=ssy,oz1=0,ox2=stx,oy2=sty,oz2=0,
                    bx=0,by=0,bz=1, ax1=ssx,ay1=ssy,az1=0, ax2=stx,ay2=sty,az2=0, ax3=0,ay3=0,az3=1};
                double slabR1=Math.Max(0.0, sp.BaseHeight/2.0-sp.EdgeDist);
                double innerR=sp.CenterGap/2.0+sp.EdgeDist;
                double outerR=sp.CenterGap/2.0+sp.BaseWidth-sp.EdgeDist;
                double slabR2=Math.Sqrt((innerR*innerR+outerR*outerR)/2.0);
                ApplyBoltGroupRotationalStiffness(slabData,slabR1,slabR2,0.0);
                springPairs.Add(slabData);
            }
            foreach (var stp in straightPlates)
            {
                if(stp.ConPts.Count<3)continue;
                double cx=stp.ConPts[0].X,cy=stp.ConPts[0].Y,cz=stp.ConPts[0].Z;
                int[] wNodes1=null,wNodes2=null;string wid1="",wid2="";double bestD1=double.MaxValue,bestD2=double.MaxValue;
                foreach(var wa in walls){
                    if(wa.ConPts.Count<2)continue;
                    double zT=wa.TopBaseElev,zB=wa.BotBaseElev;
                    if(cz<zB-500||cz>zT+500)continue;
                    var r=nearestOnSeg(cx,cy,wa.ConPts[0].X,wa.ConPts[0].Y,wa.ConPts[wa.ConPts.Count-2].X,wa.ConPts[wa.ConPts.Count-2].Y);
                    int[] ns=wallNodes[wa.UniqueId];
                    if(r.Item3<bestD1){bestD2=bestD1;wNodes2=wNodes1;wid2=wid1;bestD1=r.Item3;wNodes1=ns;wid1=wa.UniqueId;}
                    else if(r.Item3<bestD2&&wa.UniqueId!=wid1){bestD2=r.Item3;wNodes2=ns;wid2=wa.UniqueId;}
                }
                if (!string.IsNullOrWhiteSpace(stp.LayoutSourceWallUid)
                    && !string.IsNullOrWhiteSpace(stp.LayoutUpperWallUid))
                {
                    EbWallPanel declaredLow = walls.FirstOrDefault(w => w.UniqueId == stp.LayoutSourceWallUid);
                    EbWallPanel declaredUpper = walls.FirstOrDefault(w => w.UniqueId == stp.LayoutUpperWallUid);
                    if (declaredLow != null && declaredUpper != null && declaredLow.UniqueId != declaredUpper.UniqueId)
                    {
                        wid1=declaredLow.UniqueId; wNodes1=wallNodes[wid1];
                        wid2=declaredUpper.UniqueId; wNodes2=wallNodes[wid2];
                        bestD1=nearestOnSeg(cx,cy,declaredLow.ConPts[0].X,declaredLow.ConPts[0].Y,
                            declaredLow.ConPts[declaredLow.ConPts.Count-2].X,declaredLow.ConPts[declaredLow.ConPts.Count-2].Y).Item3;
                        bestD2=nearestOnSeg(cx,cy,declaredUpper.ConPts[0].X,declaredUpper.ConPts[0].Y,
                            declaredUpper.ConPts[declaredUpper.ConPts.Count-2].X,declaredUpper.ConPts[declaredUpper.ConPts.Count-2].Y).Item3;
                    }
                }
                if(wNodes1==null||wNodes2==null){skippedSt++;skippedConnections.Add(new SkippedConnectionRecord{ConnectionUid=stp.UniqueId,ConnectionType="wall_wall_straight",CoordinatesMm=new[]{cx,cy,cz},Reason="未识别两个不同墙板侧"});continue;}
                int n1=NewDualNode(stp.UniqueId,"A",cx,cy,cz);int n2=NewDualNode(stp.UniqueId,"B",cx,cy,cz);
                double sdx=stp.ConPts[1].X-cx, sdy=stp.ConPts[1].Y-cy;
                double sL=Math.Sqrt(sdx*sdx+sdy*sdy); if(sL>0.01){sdx/=sL;sdy/=sL;}
                double stBx=-sdy, stBy=sdx;
                double tpSt=stp.PlateThickness,pwSt=stp.PlateHeight,bdSt=stp.BoltDiameter;
                int nbSt=4,npSt=2;double lpDSt=90;
                var bb3=CalcTensileBackbone(tpSt,pwSt,bdSt,nbSt,npSt,lpDSt,fc2,ft2);
                double Fa3=bb3[0],Da3=bb3[1],Fc3=bb3[3],Dc3=bb3[4],Fd3=bb3[5],Dd3=bb3[6];
                double Vu3=CalcShearCapacity(tpSt,pwSt,bdSt,nbSt,npSt,lpDSt,ft2,100,140);
                var straightData = new SpringData{connectionUid=stp.UniqueId,connectionType="wall_wall_straight",layoutAssemblyId=stp.LayoutAssemblyId,declaredSourceWallUid=stp.LayoutSourceWallUid,declaredUpperWallUid=stp.LayoutUpperWallUid,sideAUid=wid1,sideAType="wall",sideBUid=wid2,sideBType="wall",sideADistanceMm=bestD1,sideBDistanceMm=bestD2,n1=n1,n2=n2,elem1Nodes=wNodes1,elem2Nodes=wNodes2,Fa=Fa3,Da=Da3,Fc=Fc3,Dc=Dc3,Fd=Fd3,Dd=Dd3,Vu=Vu3,isShearOnly=false,axialDirection=1,
                    useOrient=true,ox1=stBx,oy1=stBy,oz1=0,ox2=sdx,oy2=sdy,oz2=0,
                    bx=stBx,by=stBy,bz=0, ax1=stBx,ay1=stBy,az1=0, ax2=sdx,ay2=sdy,az2=0, ax3=0,ay3=0,az3=1};
                ApplyBoltGroupRotationalStiffness(straightData,0.0,stp.BoltSpacing/2.0,stp.PlateHeight/4.0);
                springPairs.Add(straightData);
            }
            int skippedLs = 0;
            foreach (var lsp in lShapedPlates)
            {
                if (lsp.ConPts.Count < 5) continue;
                double cx = lsp.ConPts[0].X, cy = lsp.ConPts[0].Y, cz = lsp.ConPts[0].Z;
                int[] lsWNodes1=null,lsWNodes2=null; string lswid1="",lswid2=""; double bestD1=double.MaxValue,bestD2=double.MaxValue;
                foreach (var w in walls)
                {
                    if (w.ConPts.Count < 2) continue;
                    double zT = w.TopBaseElev, zB = w.BotBaseElev;
                    if (cz < zB - 500 || cz > zT + 500) continue;
                    var r = nearestOnSeg(cx, cy, w.ConPts[0].X, w.ConPts[0].Y, w.ConPts[w.ConPts.Count - 2].X, w.ConPts[w.ConPts.Count - 2].Y);
                    int[] ns=wallNodes[w.UniqueId];
                    if (r.Item3 < bestD1) { bestD2 = bestD1; lsWNodes2 = lsWNodes1; lswid2=lswid1; bestD1 = r.Item3; lsWNodes1 = ns; lswid1=w.UniqueId; }
                    else if (r.Item3 < bestD2 && w.UniqueId != lswid1) { bestD2 = r.Item3; lsWNodes2 = ns; lswid2=w.UniqueId; }
                }
                if (lsWNodes1 == null || lsWNodes2 == null) { skippedLs++; skippedConnections.Add(new SkippedConnectionRecord{ConnectionUid=lsp.UniqueId,ConnectionType="wall_wall_corner",CoordinatesMm=new[]{cx,cy,cz},Reason="未识别两个不同墙板侧"}); continue; }
                int n1 = NewDualNode(lsp.UniqueId,"A",cx, cy, cz); int n2 = NewDualNode(lsp.UniqueId,"B",cx, cy, cz);
                // 螺栓对穿方向: 两腿法向量的平均方向(角平分线)
                double n1x = lsp.ConPts[2].X - cx, n1y = lsp.ConPts[2].Y - cy;
                double n1L = Math.Sqrt(n1x * n1x + n1y * n1y); if (n1L > 0.01) { n1x /= n1L; n1y /= n1L; }
                double n2x = lsp.ConPts[4].X - cx, n2y = lsp.ConPts[4].Y - cy;
                double n2L = Math.Sqrt(n2x * n2x + n2y * n2y); if (n2L > 0.01) { n2x /= n2L; n2y /= n2L; }
                double lsBx = n1x + n2x, lsBy = n1y + n2y;
                double lsBL = Math.Sqrt(lsBx * lsBx + lsBy * lsBy); if (lsBL > 0.01) { lsBx /= lsBL; lsBy /= lsBL; }
                double tpLs = lsp.PlateThickness, pwLs = lsp.PlateHeight, bdLs = lsp.BoltDiameter;
                int nbLs = 4, npLs = 2; double lpDLs = 90;
                var bb4 = CalcTensileBackbone(tpLs, pwLs, bdLs, nbLs, npLs, lpDLs, fc2, ft2);
                double Fa4 = bb4[0], Da4 = bb4[1], Fc4 = bb4[3], Dc4 = bb4[4], Fd4 = bb4[5], Dd4 = bb4[6];
                double Vu4 = CalcShearCapacity(tpLs, pwLs, bdLs, nbLs, npLs, lpDLs, ft2, 100, 140);
                var cornerData = new SpringData { connectionUid=lsp.UniqueId,connectionType="wall_wall_corner",sideAUid=lswid1,sideAType="wall",sideBUid=lswid2,sideBType="wall",sideADistanceMm=bestD1,sideBDistanceMm=bestD2,n1 = n1, n2 = n2, elem1Nodes = lsWNodes1, elem2Nodes = lsWNodes2, Fa = Fa4, Da = Da4, Fc = Fc4, Dc = Dc4, Fd = Fd4, Dd = Dd4, Vu = Vu4, isShearOnly = false, axialDirection=1,
                    useOrient=true,ox1=lsBx,oy1=lsBy,oz1=0,ox2=-lsBy,oy2=lsBx,oz2=0,
                    bx = lsBx, by = lsBy, bz = 0, isLShaped = true,
                    ax1 = lsBx, ay1 = lsBy, az1 = 0, ax2 = -lsBy, ay2 = lsBx, az2 = 0, ax3 = 0, ay3 = 0, az3 = 1 };
                double cornerR=Math.Max(0.0,Math.Min(lsp.Leg1Length,lsp.Leg2Length)/2.0);
                ApplyBoltGroupRotationalStiffness(cornerData,cornerR,cornerR,lsp.PlateHeight/4.0);
                springPairs.Add(cornerData);
            }
            SkippedL = skippedL; SkippedCover = skippedCover; SkippedS = skippedS; SkippedSt = skippedSt; SkippedLs = skippedLs;
            tcl.Add(string.Format("# 弹簧预生成: L板跳过{0} 盖板跳过{1} 平钢板跳过{2} 直钢板跳过{3} L型钢板跳过{4}", skippedL, skippedCover, skippedS, skippedSt, skippedLs));

            // 收集弹簧几何数据 [x,y,z,type,halfGap, ax1..az3]  14个值
            SpringGeomData.Clear();
            foreach (var sd in springPairs)
            {
                if (!NodePositions.TryGetValue(sd.n1, out var p1)) continue;
                int type = ConnectionTypeCode(sd);
                double hg = type == 1 ? 75 : 100;
                SpringGeomData.Add(new[] { p1[0], p1[1], p1[2], (double)type, hg,
                    sd.ax1, sd.ay1, sd.az1, sd.ax2, sd.ay2, sd.az2, sd.ax3, sd.ay3, sd.az3 });
            }

            // 收集洞口数据 [wallIdx, t0, t1, zBot, zTop] — 用洞口两端点直接匹配
            HoleData.Clear();
            wallHoleRanges.Clear();
            for (int hi = 0; hi < wallHoles.Count; hi++)
            {
                var hole = wallHoles[hi];
                if (hole.ConPts.Count < 2) continue;
                double hx1 = hole.ConPts[0].X, hy1 = hole.ConPts[0].Y;
                double hx2 = hole.ConPts[1].X, hy2 = hole.ConPts[1].Y;
                int bestWi = -1; double bestSum = double.MaxValue;
                for (int wi = 0; wi < walls.Count; wi++)
                {
                    var w = walls[wi];
                    if (w.ConPts.Count < 2) continue;
                    // Z高程检查: 洞口Z应接近墙底标高(洞口ConPts Z=楼层底标高)
                    double wzB = w.BotBaseElev, wzT = w.TopBaseElev;
                    double hz = hole.ConPts[0].Z;
                    if (Math.Abs(hz - wzB) > 100) continue; // 洞口Z必须≈墙底Z, 容差100mm
                    double wx1 = w.ConPts[0].X, wy1 = w.ConPts[0].Y;
                    double wx2 = w.ConPts[w.ConPts.Count - 2].X, wy2 = w.ConPts[w.ConPts.Count - 2].Y;
                    double wdx = wx2 - wx1, wdy = wy2 - wy1;
                    double wLenSq = wdx * wdx + wdy * wdy;
                    if (wLenSq < 10000) continue;
                    double t1 = ((hx1 - wx1) * wdx + (hy1 - wy1) * wdy) / wLenSq;
                    double t2 = ((hx2 - wx1) * wdx + (hy2 - wy1) * wdy) / wLenSq;
                    if (t1 < -0.02 || t1 > 1.02 || t2 < -0.02 || t2 > 1.02) continue;
                    double px1 = wx1 + t1 * wdx, py1 = wy1 + t1 * wdy;
                    double px2 = wx1 + t2 * wdx, py2 = wy1 + t2 * wdy;
                    double d1 = Math.Sqrt((hx1 - px1) * (hx1 - px1) + (hy1 - py1) * (hy1 - py1));
                    double d2 = Math.Sqrt((hx2 - px2) * (hx2 - px2) + (hy2 - py2) * (hy2 - py2));
                    if (d1 > 100 || d2 > 100) continue;
                    double sum = d1 + d2;
                    if (sum < bestSum) { bestSum = sum; bestWi = wi; }
                }
                if (bestWi < 0) continue;
                var bw = walls[bestWi];
                double bdx = bw.ConPts[bw.ConPts.Count - 2].X - bw.ConPts[0].X;
                double bdy = bw.ConPts[bw.ConPts.Count - 2].Y - bw.ConPts[0].Y;
                double bLenSq = bdx * bdx + bdy * bdy;
                double ht0 = ((hx1 - bw.ConPts[0].X) * bdx + (hy1 - bw.ConPts[0].Y) * bdy) / bLenSq;
                double ht1 = ((hx2 - bw.ConPts[0].X) * bdx + (hy2 - bw.ConPts[0].Y) * bdy) / bLenSq;
                if (ht0 > ht1) { var tmp = ht0; ht0 = ht1; ht1 = tmp; }
                ht0 = Math.Max(0, ht0); ht1 = Math.Min(1, ht1);
                double zB = bw.BotBaseElev, zT = bw.TopBaseElev;
                double hZBot = hole.SillHeight > 0 ? zB + hole.SillHeight : zB;
                double hZTop = hZBot + hole.OpeningHeight;
                if (hZTop > zT) hZTop = zT;
                if (ht1 - ht0 < 0.01 || hZTop - hZBot < 50) continue;
                HoleData.Add(new[] { (double)bestWi, ht0, ht1, hZBot, hZTop });
                List<WallHoleRange> ranges;
                if (!wallHoleRanges.TryGetValue(bw.UniqueId, out ranges))
                {
                    ranges = new List<WallHoleRange>();
                    wallHoleRanges[bw.UniqueId] = ranges;
                }
                ranges.Add(new WallHoleRange { T0 = ht0, T1 = ht1, Z0 = hZBot, Z1 = hZTop });
            }

            BuildSlabAnalysisMeshes();
            BuildWallAnalysisMeshes();

            foreach (var wall in walls)
            {
                WallMeshData mesh;
                int[] ids;
                if (!wallAnalysisMeshes.TryGetValue(wall.UniqueId, out mesh) || !wallNodes.TryGetValue(wall.UniqueId, out ids)) continue;
                ids[0] = mesh.Nodes[0, 0];
                ids[1] = mesh.Nodes[mesh.T.Count - 1, 0];
                ids[2] = mesh.Nodes[mesh.T.Count - 1, mesh.Z.Count - 1];
                ids[3] = mesh.Nodes[0, mesh.Z.Count - 1];
            }
            foreach (var slab in slabs)
            {
                SlabMeshData mesh;
                int[] ids;
                if (!slabAnalysisMeshes.TryGetValue(slab.UniqueId, out mesh) || !slabNodes.TryGetValue(slab.UniqueId, out ids)) continue;
                ids[0] = mesh.Nodes[0, 0];
                ids[1] = mesh.Nodes[mesh.U.Count - 1, 0];
                ids[2] = mesh.Nodes[mesh.U.Count - 1, mesh.V.Count - 1];
                ids[3] = mesh.Nodes[0, mesh.V.Count - 1];
            }

            foreach (var nr in analysisNodes.Values.OrderBy(n => n.NodeId))
                tcl.Add(string.Format("node {0}  {1:F1}  {2:F1}  {3:F1};  # owner={4} role={5}",
                    nr.NodeId, nr.X, nr.Y, nr.Z, nr.OwnerUid, nr.Role));
            tcl.Add("");
        }

        private static void AddAxisValue(List<double> values, double value, double tolerance)
        {
            if (!values.Any(v => Math.Abs(v - value) <= tolerance)) values.Add(value);
        }

        private static int AxisIndex(IList<double> values, double value)
        {
            int bestIndex = 0;
            double best = double.MaxValue;
            for (int i = 0; i < values.Count; i++)
            {
                double d = Math.Abs(values[i] - value);
                if (d < best) { best = d; bestIndex = i; }
            }
            return bestIndex;
        }

        /// <summary>
        /// 保留洞口边、连接点等已有控制线，并对相邻控制线之间继续等分，
        /// 从而生成最大物理边长受控的结构化四边形网格。
        /// </summary>
        private static void RefineAxisValues(List<double> values, double physicalLength, double maxSize, double tolerance)
        {
            if (values == null || values.Count < 2 || physicalLength <= 0 || maxSize <= 0) return;
            values.Sort();
            var refined = new List<double>();
            for (int i = 0; i < values.Count - 1; i++)
            {
                double a = values[i], b = values[i + 1];
                if (i == 0) refined.Add(a);
                double span = Math.Abs(b - a) * physicalLength;
                int parts = Math.Max(1, (int)Math.Ceiling(span / maxSize));
                for (int k = 1; k <= parts; k++)
                    AddAxisValue(refined, a + (b - a) * k / parts, tolerance);
            }
            values.Clear();
            values.AddRange(refined.OrderBy(v => v));
        }

        private void ValidateMeshComplexity(string componentType, string uid, int axis1, int axis2)
        {
            long componentNodes = (long)axis1 * axis2;
            estimatedShellNodeCount += componentNodes;
            if (componentNodes > MaxShellNodesPerComponent || estimatedShellNodeCount > MaxShellNodesPerModel)
                throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "G0M_MESH_COMPLEXITY_EXCEEDED：{0} {1} 的网格轴为 {2}×{3}（约 {4:N0} 节点），模型累计约 {5:N0} 节点，已在写出TCL前中止以防内存耗尽。请把四边形网格最大边长设为500mm或更大，并清理重叠/过密连接后重试。",
                    componentType, uid, axis1, axis2, componentNodes, estimatedShellNodeCount));
        }

        private bool IsStrictlyInsideWallHole(string wallUid, double t, double z)
        {
            List<WallHoleRange> ranges;
            if (!wallHoleRanges.TryGetValue(wallUid, out ranges)) return false;
            const double epsT = 1.0e-7, epsZ = 0.01;
            return ranges.Any(h => t > h.T0 + epsT && t < h.T1 - epsT
                && z > h.Z0 + epsZ && z < h.Z1 - epsZ);
        }

        private bool IsWallCellInsideHole(string wallUid, double t0, double t1, double z0, double z1)
        {
            return IsStrictlyInsideWallHole(wallUid, 0.5 * (t0 + t1), 0.5 * (z0 + z1));
        }

        private double[] WallBottomBearingParameters(EbWallPanel wall)
        {
            double start = 0.0, end = 1.0;
            List<WallHoleRange> ranges;
            if (!wallHoleRanges.TryGetValue(wall.UniqueId, out ranges)) return new[] { start, end };
            var bottomOpenings = ranges.Where(h => h.Z0 <= wall.BotBaseElev + 0.1 && h.Z1 > wall.BotBaseElev + 0.1)
                .OrderBy(h => h.T0).ToList();

            bool changed;
            do
            {
                changed = false;
                foreach (var h in bottomOpenings)
                    if (h.T0 <= start + 1.0e-7 && h.T1 > start + 1.0e-7)
                    {
                        start = h.T1;
                        changed = true;
                    }
            } while (changed);
            do
            {
                changed = false;
                foreach (var h in bottomOpenings)
                    if (h.T1 >= end - 1.0e-7 && h.T0 < end - 1.0e-7)
                    {
                        end = h.T0;
                        changed = true;
                    }
            } while (changed);

            if (end - start < 0.01)
                throw new InvalidDataException("G0V_WALL_BOTTOM_BEARING_ABSENT：上层墙 " + wall.UniqueId
                    + " 的墙底被落地洞口完全切断，无法建立两个有效承压点。");
            return new[] { start, end };
        }

        private bool IsWallBottomSolid(EbWallPanel wall, double t)
        {
            List<WallHoleRange> ranges;
            if (!wallHoleRanges.TryGetValue(wall.UniqueId, out ranges)) return true;
            const double epsT = 1.0e-7;
            return !ranges.Any(h => h.Z0 <= wall.BotBaseElev + 0.1
                && h.Z1 > wall.BotBaseElev + 0.1
                && t > h.T0 + epsT && t < h.T1 - epsT);
        }

        private PendingSlabBearing FindSlabBearing(EbWallPanel upper, double upperT)
        {
            DbPt p0 = upper.ConPts[0], p1 = upper.ConPts[upper.ConPts.Count - 2];
            double epX = p0.X + upperT * (p1.X - p0.X);
            double epY = p0.Y + upperT * (p1.Y - p0.Y);
            const double maxVerticalGapMm = 250.0;
            PendingSlabBearing best = null;
            double bestDistance = double.MaxValue;
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double verticalGap = upper.BotBaseElev - slab.Elevation;
                if (verticalGap < -10.0 || verticalGap > maxVerticalGapMm) continue;
                double u, v, px, py;
                SlabCoordinates(slab, epX, epY, out u, out v);
                SlabPoint(slab, u, v, out px, out py);
                double planDistance = Math.Sqrt((epX - px) * (epX - px) + (epY - py) * (epY - py));
                double planTolerance = Math.Max(150.0, upper.Thickness / 2.0 + 25.0);
                if (planDistance > planTolerance || planDistance >= bestDistance) continue;
                bestDistance = planDistance;
                best = new PendingSlabBearing
                {
                    UpperWall = upper,
                    SupportSlab = slab,
                    UpperT = upperT,
                    U = u,
                    V = v,
                    X = epX,
                    Y = epY,
                    Z = upper.BotBaseElev,
                    PlanProjectionMm = planDistance,
                    VerticalGapMm = verticalGap
                };
            }
            return best;
        }

        private WallVerticalContactData FindLowerWallBearing(EbWallPanel upper, double upperT)
        {
            DbPt up0 = upper.ConPts[0], up1 = upper.ConPts[upper.ConPts.Count - 2];
            double ux = up1.X - up0.X, uy = up1.Y - up0.Y;
            double upperLength = Math.Sqrt(ux * ux + uy * uy);
            if (upperLength < 1.0) return null;
            double epX = up0.X + upperT * ux, epY = up0.Y + upperT * uy;
            WallVerticalContactData best = null;
            double bestScore = double.MaxValue;
            foreach (var lower in walls)
            {
                if (lower.UniqueId == upper.UniqueId || lower.ConPts.Count < 2) continue;
                double verticalGap = upper.BotBaseElev - lower.TopBaseElev;
                if (verticalGap < -10.0 || verticalGap > 250.0) continue;
                DbPt lo0 = lower.ConPts[0], lo1 = lower.ConPts[lower.ConPts.Count - 2];
                double lx = lo1.X - lo0.X, ly = lo1.Y - lo0.Y;
                double lowerLen2 = lx * lx + ly * ly;
                if (lowerLen2 < 1.0) continue;
                double lowerLength = Math.Sqrt(lowerLen2);
                double parallel = Math.Abs((ux * lx + uy * ly) / (upperLength * lowerLength));
                if (parallel < 0.95) continue;
                double lowerT = ((epX - lo0.X) * lx + (epY - lo0.Y) * ly) / lowerLen2;
                lowerT = Math.Max(0.0, Math.Min(1.0, lowerT));
                double px = lo0.X + lowerT * lx, py = lo0.Y + lowerT * ly;
                double planDistance = Math.Sqrt((epX - px) * (epX - px) + (epY - py) * (epY - py));
                // 下层墙必须近似同轴；这里不能沿用楼板边界容差，否则可能误连附近的平行墙。
                double planTolerance = Math.Max(50.0, Math.Abs(upper.Thickness - lower.Thickness) / 2.0 + 50.0);
                planTolerance = Math.Min(100.0, planTolerance);
                if (planDistance > planTolerance) continue;
                double score = planDistance + Math.Max(0.0, verticalGap) * 0.05;
                if (score >= bestScore) continue;
                bestScore = score;
                best = new WallVerticalContactData
                {
                    UpperWallUid = upper.UniqueId,
                    SupportUid = lower.UniqueId,
                    SupportType = "lower_wall",
                    UpperT = upperT,
                    SupportT = lowerT,
                    SupportZ = lower.TopBaseElev,
                    UpperNode = 0,
                    SupportNode = 0,
                    X = epX,
                    Y = epY,
                    Z = upper.BotBaseElev,
                    PlanProjectionMm = planDistance,
                    VerticalGapMm = verticalGap
                };
            }
            return best;
        }

        private void BuildWallAnalysisMeshes()
        {
            wallAnalysisMeshes.Clear();
            wallSubdiv.Clear();
            var attachedByWall = new Dictionary<string, List<global::System.Tuple<SpringData, bool, double, double>>>();

            // 第一遍：建立每片墙的网格轴。洞口四边和所有连接点都必须成为网格线。
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                DbPt p0 = wall.ConPts[0], p1 = wall.ConPts[wall.ConPts.Count - 2];
                double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
                double len2 = dx * dx + dy * dy;
                if (len2 < 1.0) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                var mesh = new WallMeshData();
                mesh.T.Add(0.0); mesh.T.Add(1.0);
                mesh.Z.Add(zB); mesh.Z.Add(zT);

                List<WallHoleRange> holes;
                if (wallHoleRanges.TryGetValue(wall.UniqueId, out holes))
                    foreach (var h in holes)
                    {
                        AddAxisValue(mesh.T, h.T0, 1.0e-7);
                        AddAxisValue(mesh.T, h.T1, 1.0e-7);
                        AddAxisValue(mesh.Z, h.Z0, 0.01);
                        AddAxisValue(mesh.Z, h.Z1, 0.01);
                    }

                // 承压点可能从几何端点向实体墙肢内侧移动，必须把真实 t 值插入墙网格轴。
                // 否则 AxisIndex 只能吸附到附近普通网格点，显示位置与实际约束位置会不一致。
                foreach (var contact in wallVerticalContacts.Where(c => c.UpperWallUid == wall.UniqueId))
                {
                    AddAxisValue(mesh.T, contact.UpperT, 1.0e-7);
                    AddAxisValue(mesh.Z, contact.Z, 0.01);
                }
                foreach (var contact in wallVerticalContacts.Where(c => c.SupportType == "lower_wall" && c.SupportUid == wall.UniqueId))
                {
                    AddAxisValue(mesh.T, contact.SupportT, 1.0e-7);
                    AddAxisValue(mesh.Z, contact.SupportZ, 0.01);
                }

                var attached = new List<global::System.Tuple<SpringData, bool, double, double>>();
                foreach (var sd in springPairs)
                {
                    bool isA = sd.sideAUid == wall.UniqueId;
                    bool isB = sd.sideBUid == wall.UniqueId;
                    if (!isA && !isB) continue;
                    int connectionNode = isA ? sd.n1 : sd.n2;
                    double[] cp;
                    if (!NodePositions.TryGetValue(connectionNode, out cp)) continue;
                    double t = ((cp[0] - p0.X) * dx + (cp[1] - p0.Y) * dy) / len2;
                    t = Math.Max(0.0, Math.Min(1.0, t));
                    double z = Math.Max(zB, Math.Min(zT, cp[2]));
                    if (IsStrictlyInsideWallHole(wall.UniqueId, t, z))
                        throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "G0H_CONNECTION_INSIDE_OPENING：连接 {0}（{1}）在墙 {2} 的 t={3:F4}、z={4:F1}mm 落入洞口，已阻止生成错误模型。请清理并重新布置墙—板—墙连接。",
                            sd.connectionUid, sd.connectionType, wall.UniqueId, t, z));
                    double wallLength = Math.Sqrt(len2);
                    AddAxisValue(mesh.T, t, Math.Max(1.0e-4, MinMeshControlSpacingMm / wallLength));
                    AddAxisValue(mesh.Z, z, MinMeshControlSpacingMm);
                    attached.Add(new global::System.Tuple<SpringData, bool, double, double>(sd, isA, t, z));
                }
                RefineAxisValues(mesh.T, Math.Sqrt(len2), options.ShellMeshMaxSizeMm, 1.0e-7);
                // mesh.T 是0—1归一化参数，需要乘墙长；mesh.Z 已经是毫米绝对标高。
                // 旧写法再次乘以墙高，4000mm墙会被错误当成1600万mm细分，产生约32000个纵向网格。
                RefineAxisValues(mesh.Z, 1.0, options.ShellMeshMaxSizeMm, 0.01);
                ValidateMeshComplexity("墙板", wall.UniqueId, mesh.T.Count, mesh.Z.Count);
                wallAnalysisMeshes[wall.UniqueId] = mesh;
                attachedByWall[wall.UniqueId] = attached;
            }

            // 第二遍：创建洞口外部及洞口边界节点。洞内节点不进入 OpenSees 域。
            foreach (var wall in walls)
            {
                WallMeshData mesh;
                if (!wallAnalysisMeshes.TryGetValue(wall.UniqueId, out mesh)) continue;
                DbPt p0 = wall.ConPts[0], p1 = wall.ConPts[wall.ConPts.Count - 2];
                double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
                mesh.T.Sort(); mesh.Z.Sort();
                mesh.Nodes = new int[mesh.T.Count, mesh.Z.Count];
                for (int i = 0; i < mesh.T.Count; i++)
                {
                    double x = p0.X + mesh.T[i] * dx, y = p0.Y + mesh.T[i] * dy;
                    for (int j = 0; j < mesh.Z.Count; j++)
                    {
                        bool usedByShell = false;
                        for (int ci = Math.Max(0, i - 1); ci <= Math.Min(i, mesh.T.Count - 2) && !usedByShell; ci++)
                            for (int cj = Math.Max(0, j - 1); cj <= Math.Min(j, mesh.Z.Count - 2); cj++)
                                if (!IsWallCellInsideHole(wall.UniqueId,
                                    mesh.T[ci], mesh.T[ci + 1], mesh.Z[cj], mesh.Z[cj + 1]))
                                {
                                    usedByShell = true;
                                    break;
                                }
                        if (usedByShell && !IsStrictlyInsideWallHole(wall.UniqueId, mesh.T[i], mesh.Z[j]))
                            mesh.Nodes[i, j] = WallNode(wall, x, y, mesh.Z[j], "analysis_mesh");
                    }
                }
            }

            // 第三遍：把弹簧端绑定到真实壳节点。
            foreach (var wall in walls)
            {
                WallMeshData mesh;
                List<global::System.Tuple<SpringData, bool, double, double>> attached;
                if (!wallAnalysisMeshes.TryGetValue(wall.UniqueId, out mesh)
                    || !attachedByWall.TryGetValue(wall.UniqueId, out attached)) continue;
                var supportDivs = new List<global::System.Tuple<double, int, int, int>>();
                foreach (var a in attached)
                {
                    int ti = AxisIndex(mesh.T, a.Item3), zi = AxisIndex(mesh.Z, a.Item4);
                    int attachment = mesh.Nodes[ti, zi];
                    if (attachment <= 0)
                        throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "G0H_CONNECTION_NODE_REMOVED：连接 {0}（{1}）映射到墙 {2} 的 t={3:F4}、z={4:F1}mm，但该节点已被洞口删除。请清理并重新布置连接。",
                            a.Item1.connectionUid, a.Item1.connectionType, wall.UniqueId, a.Item3, a.Item4));
                    if (a.Item2) { a.Item1.attachmentA = attachment; a.Item1.couplingA = "inserted_wall_grid_node"; }
                    else { a.Item1.attachmentB = attachment; a.Item1.couplingB = "inserted_wall_grid_node"; }
                    int bottomNode = mesh.Nodes[ti, 0];
                    if (bottomNode > 0)
                        supportDivs.Add(new global::System.Tuple<double, int, int, int>(mesh.T[ti], bottomNode, attachment, a.Item2 ? a.Item1.n1 : a.Item1.n2));
                }
                if (supportDivs.Count > 0) wallSubdiv[wall.UniqueId] = supportDivs;
            }

            // 第四遍：把上层墙底节点绑定到已插入楼板网格的承压节点。
            foreach (var contact in wallVerticalContacts)
            {
                WallMeshData upperMesh;
                if (!wallAnalysisMeshes.TryGetValue(contact.UpperWallUid, out upperMesh))
                    throw new InvalidDataException("G0V_UPPER_WALL_MESH_MISSING：上层承压墙缺少分析网格。");
                contact.UpperNode = upperMesh.Nodes[AxisIndex(upperMesh.T, contact.UpperT), AxisIndex(upperMesh.Z, contact.Z)];
                if (contact.SupportType == "lower_wall")
                {
                    WallMeshData supportMesh;
                    if (!wallAnalysisMeshes.TryGetValue(contact.SupportUid, out supportMesh))
                        throw new InvalidDataException("G0V_LOWER_WALL_MESH_MISSING：下层承压墙缺少分析网格。");
                    contact.SupportNode = supportMesh.Nodes[
                        AxisIndex(supportMesh.T, contact.SupportT),
                        AxisIndex(supportMesh.Z, contact.SupportZ)];
                }
                if (contact.UpperNode <= 0 || contact.SupportNode <= 0)
                    throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "G0V_VERTICAL_CONTACT_NODE_MISSING：墙 {0} 在 t={1:F4}、({2:F1},{3:F1},{4:F1}) 的墙底—支承构件 {5} 承压节点未生成（upperNode={6}, supportNode={7}）。",
                        contact.UpperWallUid, contact.UpperT, contact.X, contact.Y, contact.Z,
                        contact.SupportUid, contact.UpperNode, contact.SupportNode));
            }
            double globalBase = walls.Count == 0 ? 0.0 : walls.Min(w => w.BotBaseElev);
            foreach (var upper in walls.Where(w => w.ConPts.Count >= 2 && w.BotBaseElev > globalBase + 10.0))
                if (wallVerticalContacts.Count(c => c.UpperWallUid == upper.UniqueId) < 2)
                    throw new InvalidDataException("G0V_UPPER_WALL_SUPPORT_INCOMPLETE：上层墙 " + upper.UniqueId
                        + " 少于两个墙底—楼板承压接触，已阻止求解。");
        }

        private static void SlabPoint(EbSlab slab, double u, double v, out double x, out double y)
        {
            DbPt p0=slab.ConPts[0], p1=slab.ConPts[1], p2=slab.ConPts[2], p3=slab.ConPts[3];
            x=(1-u)*(1-v)*p0.X+u*(1-v)*p1.X+u*v*p2.X+(1-u)*v*p3.X;
            y=(1-u)*(1-v)*p0.Y+u*(1-v)*p1.Y+u*v*p2.Y+(1-u)*v*p3.Y;
        }

        private static void SlabCoordinates(EbSlab slab, double x, double y, out double u, out double v)
        {
            DbPt p0=slab.ConPts[0], p1=slab.ConPts[1], p2=slab.ConPts[2], p3=slab.ConPts[3];
            double ax=p1.X-p0.X, ay=p1.Y-p0.Y, bx=p3.X-p0.X, by=p3.Y-p0.Y;
            double det=ax*by-ay*bx;
            if (Math.Abs(det)>1.0e-9)
            {
                u=((x-p0.X)*by-(y-p0.Y)*bx)/det;
                v=(ax*(y-p0.Y)-ay*(x-p0.X))/det;
            }
            else { u=0.5; v=0.5; }
            for(int k=0;k<10;k++)
            {
                double qx,qy; SlabPoint(slab,u,v,out qx,out qy);
                double rx=qx-x, ry=qy-y;
                double dux=(1-v)*(p1.X-p0.X)+v*(p2.X-p3.X);
                double duy=(1-v)*(p1.Y-p0.Y)+v*(p2.Y-p3.Y);
                double dvx=(1-u)*(p3.X-p0.X)+u*(p2.X-p1.X);
                double dvy=(1-u)*(p3.Y-p0.Y)+u*(p2.Y-p1.Y);
                double jd=dux*dvy-duy*dvx;
                if(Math.Abs(jd)<1.0e-12)break;
                double du=(rx*dvy-ry*dvx)/jd;
                double dv=(dux*ry-duy*rx)/jd;
                u-=du;v-=dv;
                if(Math.Abs(du)+Math.Abs(dv)<1.0e-9)break;
            }
            u=Math.Max(0.0,Math.Min(1.0,u));
            v=Math.Max(0.0,Math.Min(1.0,v));
        }

        private void BuildSlabAnalysisMeshes()
        {
            slabAnalysisMeshes.Clear();
            slabSubdiv.Clear();
            wallVerticalContacts.Clear();

            // 沿上层墙实体墙肢寻找左右两个真实承压点：优先楼板，板面域外允许同轴下层墙承压。
            // 几何端点可能恰好位于转角、板缝或洞口边缘，不能把“端点”机械等同于“承压点”。
            var pendingBySlab = new Dictionary<string, List<PendingSlabBearing>>();
            double globalBase = walls.Count == 0 ? 0.0 : walls.Min(w => w.BotBaseElev);
            foreach (var upper in walls.Where(w => w.ConPts.Count >= 2 && w.BotBaseElev > globalBase + 10.0))
            {
                DbPt p0 = upper.ConPts[0], p1 = upper.ConPts[upper.ConPts.Count - 2];
                double[] bearingT = WallBottomBearingParameters(upper);
                double wallLength = Math.Sqrt((p1.X - p0.X) * (p1.X - p0.X) + (p1.Y - p0.Y) * (p1.Y - p0.Y));
                int sampleCount = Math.Max(2, Math.Min(400,
                    (int)Math.Ceiling(Math.Max(1.0, wallLength * (bearingT[1] - bearingT[0])) / 50.0)));
                var supported = new List<PendingVerticalBearing>();
                for (int sampleIndex = 0; sampleIndex <= sampleCount; sampleIndex++)
                {
                    double upperT = bearingT[0] + (bearingT[1] - bearingT[0]) * sampleIndex / sampleCount;
                    if (!IsWallBottomSolid(upper, upperT)) continue;
                    PendingSlabBearing slabBearing = FindSlabBearing(upper, upperT);
                    if (slabBearing != null)
                    {
                        supported.Add(new PendingVerticalBearing { UpperT = upperT, SlabBearing = slabBearing });
                        continue;
                    }
                    WallVerticalContactData wallBearing = FindLowerWallBearing(upper, upperT);
                    if (wallBearing != null)
                        supported.Add(new PendingVerticalBearing { UpperT = upperT, WallBearing = wallBearing });
                }
                if (supported.Count == 0)
                    throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "G0V_UPPER_WALL_SUPPORT_MISSING：上层墙 {0} 的整个实体墙底（{1:F1},{2:F1}）—（{3:F1},{4:F1}），标高 {5:F1}mm，均未找到 250mm 竖向、受控平面容差内的楼板或同轴下层墙承压支承。请检查该墙下方构件缺失、板边退让或层间划分错位。",
                        upper.UniqueId,
                        p0.X + bearingT[0] * (p1.X - p0.X), p0.Y + bearingT[0] * (p1.Y - p0.Y),
                        p0.X + bearingT[1] * (p1.X - p0.X), p0.Y + bearingT[1] * (p1.Y - p0.Y),
                        upper.BotBaseElev));

                PendingVerticalBearing[] selected = { supported.First(), supported.Last() };
                double bearingSeparation = wallLength * Math.Abs(selected[1].UpperT - selected[0].UpperT);
                double minimumSeparation = Math.Min(100.0, Math.Max(25.0, wallLength * 0.05));
                if (bearingSeparation < minimumSeparation)
                    throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "G0V_UPPER_WALL_SUPPORT_TOO_SHORT：上层墙 {0} 仅找到 {1:F1}mm 有效竖向承压范围，小于双点承压所需 {2:F1}mm。请检查短墙肢、洞口、板边或下层墙划分。",
                        upper.UniqueId, bearingSeparation, minimumSeparation));

                foreach (PendingVerticalBearing selectedBearing in selected)
                {
                    if (selectedBearing.WallBearing != null)
                    {
                        wallVerticalContacts.Add(selectedBearing.WallBearing);
                        continue;
                    }
                    PendingSlabBearing best = selectedBearing.SlabBearing;
                    List<PendingSlabBearing> list;
                    if (!pendingBySlab.TryGetValue(best.SupportSlab.UniqueId, out list))
                    {
                        list = new List<PendingSlabBearing>();
                        pendingBySlab[best.SupportSlab.UniqueId] = list;
                    }
                    list.Add(best);
                }
            }

            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                var mesh = new SlabMeshData();
                mesh.U.Add(0.0); mesh.U.Add(1.0);
                mesh.V.Add(0.0); mesh.V.Add(1.0);
                var attached = new List<global::System.Tuple<SpringData, bool, double, double>>();
                foreach (var sd in springPairs)
                {
                    bool isA = sd.sideAUid == slab.UniqueId;
                    bool isB = sd.sideBUid == slab.UniqueId;
                    if (!isA && !isB) continue;
                    int connectionNode = isA ? sd.n1 : sd.n2;
                    double[] cp;
                    if (!NodePositions.TryGetValue(connectionNode, out cp)) continue;
                    double u,v; SlabCoordinates(slab,cp[0],cp[1],out u,out v);
                    double preliminaryULength = 0.5 * (GMath.Distance2D(slab.ConPts[0], slab.ConPts[1]) + GMath.Distance2D(slab.ConPts[3], slab.ConPts[2]));
                    double preliminaryVLength = 0.5 * (GMath.Distance2D(slab.ConPts[0], slab.ConPts[3]) + GMath.Distance2D(slab.ConPts[1], slab.ConPts[2]));
                    AddAxisValue(mesh.U, u, Math.Max(1.0e-4, MinMeshControlSpacingMm / Math.Max(1.0, preliminaryULength)));
                    AddAxisValue(mesh.V, v, Math.Max(1.0e-4, MinMeshControlSpacingMm / Math.Max(1.0, preliminaryVLength)));
                    attached.Add(new global::System.Tuple<SpringData, bool, double, double>(sd,isA,u,v));
                }
                List<PendingSlabBearing> bearings;
                if (pendingBySlab.TryGetValue(slab.UniqueId, out bearings))
                    foreach (var bearing in bearings)
                    {
                        double bearingULength = 0.5 * (GMath.Distance2D(slab.ConPts[0], slab.ConPts[1]) + GMath.Distance2D(slab.ConPts[3], slab.ConPts[2]));
                        double bearingVLength = 0.5 * (GMath.Distance2D(slab.ConPts[0], slab.ConPts[3]) + GMath.Distance2D(slab.ConPts[1], slab.ConPts[2]));
                        AddAxisValue(mesh.U, bearing.U, Math.Max(1.0e-7, MinMeshControlSpacingMm / Math.Max(1.0, bearingULength)));
                        AddAxisValue(mesh.V, bearing.V, Math.Max(1.0e-7, MinMeshControlSpacingMm / Math.Max(1.0, bearingVLength)));
                    }
                double uLength = 0.5 * (GMath.Distance2D(slab.ConPts[0], slab.ConPts[1]) + GMath.Distance2D(slab.ConPts[3], slab.ConPts[2]));
                double vLength = 0.5 * (GMath.Distance2D(slab.ConPts[0], slab.ConPts[3]) + GMath.Distance2D(slab.ConPts[1], slab.ConPts[2]));
                RefineAxisValues(mesh.U, uLength, options.ShellMeshMaxSizeMm, 1.0e-7);
                RefineAxisValues(mesh.V, vLength, options.ShellMeshMaxSizeMm, 1.0e-7);
                ValidateMeshComplexity("楼板", slab.UniqueId, mesh.U.Count, mesh.V.Count);
                mesh.U.Sort(); mesh.V.Sort();
                mesh.Nodes=new int[mesh.U.Count,mesh.V.Count];
                for(int i=0;i<mesh.U.Count;i++)
                    for(int j=0;j<mesh.V.Count;j++)
                    {
                        double px,py;SlabPoint(slab,mesh.U[i],mesh.V[j],out px,out py);
                        mesh.Nodes[i,j]=SlabNode(slab,px,py,slab.Elevation,"analysis_mesh");
                    }
                slabAnalysisMeshes[slab.UniqueId]=mesh;
                var subdivs=new List<global::System.Tuple<int,double,double>>();
                foreach(var a in attached)
                {
                    int ui=AxisIndex(mesh.U,a.Item3),vi=AxisIndex(mesh.V,a.Item4);
                    int attachment=mesh.Nodes[ui,vi];
                    if(a.Item2){a.Item1.attachmentA=attachment;a.Item1.couplingA="inserted_slab_grid_node";}
                    else{a.Item1.attachmentB=attachment;a.Item1.couplingB="inserted_slab_grid_node";}
                    double px,py;SlabPoint(slab,mesh.U[ui],mesh.V[vi],out px,out py);
                    subdivs.Add(new global::System.Tuple<int,double,double>(attachment,px,py));
                }
                if(subdivs.Count>0)slabSubdiv[slab.UniqueId]=subdivs;
                if (bearings != null)
                    foreach (var bearing in bearings)
                    {
                        int supportNode = mesh.Nodes[AxisIndex(mesh.U, bearing.U), AxisIndex(mesh.V, bearing.V)];
                        if (supportNode <= 0)
                            throw new InvalidDataException("G0V_SLAB_SUPPORT_NODE_MISSING：楼板承压投影节点未生成。");
                        wallVerticalContacts.Add(new WallVerticalContactData
                        {
                            UpperWallUid = bearing.UpperWall.UniqueId,
                            SupportUid = slab.UniqueId,
                            SupportType = "slab",
                            UpperT = bearing.UpperT,
                            UpperNode = 0,
                            SupportNode = supportNode,
                            X = bearing.X,
                            Y = bearing.Y,
                            Z = bearing.Z,
                            PlanProjectionMm = bearing.PlanProjectionMm,
                            VerticalGapMm = bearing.VerticalGapMm
                        });
                    }
            }
        }

        private static bool MatchNodes(int[] n1, int[] n2)
        {
            if (n1 == null || n2 == null || n1.Length < 4 || n2.Length < 4) return false;
            var s = new HashSet<int>(n2);
            return s.Contains(n1[0]) && s.Contains(n1[1]) && s.Contains(n1[2]) && s.Contains(n1[3]);
        }

        // wall.UniqueId → [(t, nBot, nTop, nSpring), ...] sorted by t
        private Dictionary<string, List<global::System.Tuple<double, int, int, int>>> wallSubdiv
            = new Dictionary<string, List<global::System.Tuple<double, int, int, int>>>();
        // slab.UniqueId → [(springNodeId, px, py), ...]
        private Dictionary<string, List<global::System.Tuple<int, double, double>>> slabSubdiv
            = new Dictionary<string, List<global::System.Tuple<int, double, double>>>();

        // ========== 截面（墙7层含钢筋+楼板7层含PlateRebar）==========
        private void WriteSections()
        {
            tcl.Add("# --- 截面 LayeredShell (墙含双层钢筋网 + 楼板含PlateRebar) ---");

            // 墙板截面: 7层 — 保护层|水平筋|竖向筋|核心|竖向筋|水平筋|保护层
            foreach (var wall in walls)
            {
                string key = string.Format("wall_{0}_{1}_V{2}@{3}_H{4}@{5}",
                    (int)wall.Thickness, (int)wall.MaterialStrength,
                    (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing,
                    (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing);
                if (secCache.ContainsKey(key)) continue;
                int sid = secId++; secCache[key] = sid;

                double t = wall.Thickness;
                int ndMat = concNDMat.ContainsKey(wall.MaterialStrength) ? concNDMat[wall.MaterialStrength] : 1;

                // 钢筋等效厚度: π×d²/(4×s)  mm²/m → mm
                List<double> layers = BuildWallLayers(wall);
                double cov = layers[0], tH = layers[1], tV = layers[2], cr = layers[3];

                int rH = matId++; // 水平筋 (沿墙长, angle=0°)
                int rV = matId++; // 竖向筋 (沿墙高, angle=90°)
                tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  0.0;    # 水平分布筋 φ{2}@{3}", rH, steelMatTag, (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing));
                tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  90.0;  # 竖向分布筋 φ{2}@{3}", rV, steelMatTag, (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing));

                tcl.Add(string.Format("section LayeredShell {0}  7  {1} {2:F3}  {3} {4:F3}  {5} {6:F3}  {1} {7:F6}  {5} {6:F3}  {3} {4:F3}  {1} {2:F3};  # 墙 t={8}mm Vφ{9}@{10} Hφ{11}@{12}",
                    sid, ndMat, cov, rH, tH, rV, tV, cr, (int)t,
                    (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing,
                    (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing));
                tcl.Add("");
            }
        }

        // ========== 墙板（竖向壳，弹簧位置剖分节点插入→多段壳）==========
        private void WriteWalls()
        {
            tcl.Add("# --- 墙板 ShellMITC4 (钢板位置剖分) ---");
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev, zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                double H = zT - zB;
                if (H < 10) continue;
                if (H > MaxWallHeight) MaxWallHeight = H;

                WallMeshData wallMesh;
                bool hasWallMesh = wallAnalysisMeshes.TryGetValue(wall.UniqueId, out wallMesh);
                int nBS = hasWallMesh ? wallMesh.Nodes[0, 0] : WallNode(wall, wS.X, wS.Y, zB, "corner");
                int nTS = hasWallMesh ? wallMesh.Nodes[0, wallMesh.Z.Count - 1] : WallNode(wall, wS.X, wS.Y, zT, "corner");
                int nBE = hasWallMesh ? wallMesh.Nodes[wallMesh.T.Count - 1, 0] : WallNode(wall, wE.X, wE.Y, zB, "corner");
                int nTE = hasWallMesh ? wallMesh.Nodes[wallMesh.T.Count - 1, wallMesh.Z.Count - 1] : WallNode(wall, wE.X, wE.Y, zT, "corner");

                WallNodeMap[wall.UniqueId] = new[] { nBS, nBE, nTE, nTS };
                double wdx=wE.X-wS.X, wdy=wE.Y-wS.Y, wlen=Math.Sqrt(wdx*wdx+wdy*wdy);
                double nx=wlen>1?-wdy/wlen:0, ny=wlen>1?wdx/wlen:1;
                double hT=wall.Thickness/2.0;
                double extDistS=0, extDistE=0;
                foreach(var w2 in walls){
                    if(w2.UniqueId==wall.UniqueId||w2.ConPts.Count<2)continue;
                    double w2x1=w2.ConPts[0].X,w2y1=w2.ConPts[0].Y;
                    double w2x2=w2.ConPts[w2.ConPts.Count-2].X,w2y2=w2.ConPts[w2.ConPts.Count-2].Y;
                    double w2dx=w2x2-w2x1,w2dy=w2y2-w2y1;
                    double w2len=Math.Sqrt(w2dx*w2dx+w2dy*w2dy);
                    if(w2len<10)continue;
                    double dot=Math.Abs(wdx*w2dx+wdy*w2dy)/(wlen*w2len);
                    if(dot>0.1)continue;
                    double n2x=-w2dy/w2len, n2y=w2dx/w2len;
                    double hT2=w2.Thickness/2.0;
                    double projS=((wS.X-w2x1)*w2dx+(wS.Y-w2y1)*w2dy)/w2len;
                    if(projS>-50&&projS<w2len+50){
                        double projX=w2x1+projS*w2dx/w2len, projY=w2y1+projS*w2dy/w2len;
                        double sign=((wS.X-projX)*n2x+(wS.Y-projY)*n2y)>0?1:-1;
                        double faceX=projX+sign*hT2*n2x, faceY=projY+sign*hT2*n2y;
                        double dist=(faceX-wS.X)*nx+(faceY-wS.Y)*ny;
                        if(dist>0)extDistS=Math.Max(extDistS,Math.Min(dist,hT*1.5));
                    }
                    double projE=((wE.X-w2x1)*w2dx+(wE.Y-w2y1)*w2dy)/w2len;
                    if(projE>-50&&projE<w2len+50){
                        double projX=w2x1+projE*w2dx/w2len, projY=w2y1+projE*w2dy/w2len;
                        double sign=((wE.X-projX)*n2x+(wE.Y-projY)*n2y)>0?1:-1;
                        double faceX=projX+sign*hT2*n2x, faceY=projY+sign*hT2*n2y;
                        double dist=(faceX-wE.X)*nx+(faceY-wE.Y)*ny;
                        if(dist>0)extDistE=Math.Max(extDistE,Math.Min(dist,hT*1.5));
                    }
                }
                WallGeomData.Add(new[] { wS.X, wS.Y, wE.X, wE.Y, zB, zT, nx, ny, hT, extDistS, extDistE });
                WallUidData.Add(wall.UniqueId);
                WallVisualNodeData.Add(new[] { nBS, nBE, nTE, nTS });

                string key = string.Format("wall_{0}_{1}_V{2}@{3}_H{4}@{5}",
                    (int)wall.Thickness, (int)wall.MaterialStrength,
                    (int)wall.VerticalRebarDia, (int)wall.VerticalRebarSpacing,
                    (int)wall.HorizontalRebarDia, (int)wall.HorizontalRebarSpacing);
                secCache.TryGetValue(key, out int sid);
                if (sid == 0) sid = 1;

                if (hasWallMesh)
                {
                    int segment=0;
                    for(int i=0;i<wallMesh.T.Count-1;i++)
                    for(int j=0;j<wallMesh.Z.Count-1;j++)
                    {
                        if (IsWallCellInsideHole(wall.UniqueId,
                            wallMesh.T[i], wallMesh.T[i + 1], wallMesh.Z[j], wallMesh.Z[j + 1]))
                            continue;
                        int a=wallMesh.Nodes[i,j],b=wallMesh.Nodes[i+1,j],c=wallMesh.Nodes[i+1,j+1],d=wallMesh.Nodes[i,j+1];
                        if (a <= 0 || b <= 0 || c <= 0 || d <= 0)
                            throw new InvalidDataException("G0H_SHELL_NODE_MISSING：洞口外墙壳单元存在缺失节点。");
                        int e = eleId++;
                        segment++;
                        WallShellVisualCells.Add(new[] { a, b, c, d });
                        MapShellElement(e, wall.UniqueId, "wall", "ShellMITC4", "wall_shell_forces.txt",
                            new[] { a,b,c,d }, segment);
                        tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 墙网格 t={6:F4}-{7:F4} z={8:F1}-{9:F1}",
                            e,a,b,c,d,sid,wallMesh.T[i],wallMesh.T[i+1],wallMesh.Z[j],wallMesh.Z[j+1]));
                        double cellLength=wall.WallLength*(wallMesh.T[i+1]-wallMesh.T[i]);
                        double cellHeight=wallMesh.Z[j+1]-wallMesh.Z[j];
                        double cellW=wall.Thickness*cellLength*cellHeight*options.ConcreteUnitWeightKNPerM3*1.0e-6;
                        foreach(int node in new[]{a,b,c,d})
                        {
                            if(!gravityLoads.ContainsKey(node))gravityLoads[node]=0;
                            gravityLoads[node]+=cellW/4.0;
                        }
                    }
                }
                else
                {
                    int e = eleId++;
                    WallShellVisualCells.Add(new[] { nBS, nBE, nTE, nTS });
                    MapShellElement(e, wall.UniqueId, "wall", "ShellMITC4", "wall_shell_forces.txt", new[] { nBS, nBE, nTE, nTS }, 1);
                    tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 墙 L={6} H={7} t={8}",
                        e, nBS, nBE, nTE, nTS, sid, (int)wall.WallLength, (int)H, (int)wall.Thickness));
                    double w = wall.Thickness * wall.WallLength * H * options.ConcreteUnitWeightKNPerM3 * 1.0e-6;
                    foreach (int n in new[] { nBS, nBE, nTE, nTS })
                    {
                        if (!gravityLoads.ContainsKey(n)) gravityLoads[n] = 0;
                        gravityLoads[n] += w / 4.0;
                    }
                }
            }
            tcl.Add("");
        }

        // ========== 楼板 (7层: 保护层+钢筋+核心+钢筋+保护层) ==========
        private void WriteSlabs()
        {
            tcl.Add("# --- 楼板 ShellMITC4 (含PlateRebar) ---");
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                int[] n = new int[4];
                for (int i = 0; i < 4; i++) n[i] = SlabNode(slab, slab.ConPts[i].X, slab.ConPts[i].Y, z, "corner");

                string key = string.Format("slab_{0}_{1}_TX{2}@{3}_TY{4}@{5}_BX{6}@{7}_BY{8}@{9}",
                    (int)slab.Thickness, (int)slab.MaterialStrength,
                    (int)slab.TopRebarDiaX, (int)slab.TopRebarSpacingX,
                    (int)slab.TopRebarDiaY, (int)slab.TopRebarSpacingY,
                    (int)slab.BotRebarDiaX, (int)slab.BotRebarSpacingX,
                    (int)slab.BotRebarDiaY, (int)slab.BotRebarSpacingY);
                if (!secCache.TryGetValue(key, out int ss))
                {
                    ss = secId++; secCache[key] = ss;
                    int ndMat = concNDMat.ContainsKey(slab.MaterialStrength) ? concNDMat[slab.MaterialStrength] : 1;

                    List<double> layers = BuildSlabLayers(slab);
                    double cov = layers[0], tTX = layers[1], tTY = layers[2], cr = layers[3], tBX = layers[4], tBY = layers[5];

                    int rTX = matId++, rTY = matId++, rBX = matId++, rBY = matId++;
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  0.0;    # 上层X筋 φ{2}@{3}", rTX, steelMatTag, (int)slab.TopRebarDiaX, (int)slab.TopRebarSpacingX));
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  90.0;  # 上层Y筋 φ{2}@{3}", rTY, steelMatTag, (int)slab.TopRebarDiaY, (int)slab.TopRebarSpacingY));
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  0.0;    # 下层X筋 φ{2}@{3}", rBX, steelMatTag, (int)slab.BotRebarDiaX, (int)slab.BotRebarSpacingX));
                    tcl.Add(string.Format("nDMaterial PlateRebar {0}  {1}  90.0;  # 下层Y筋 φ{2}@{3}", rBY, steelMatTag, (int)slab.BotRebarDiaY, (int)slab.BotRebarSpacingY));

                    tcl.Add(string.Format("section LayeredShell {0}  7  {1} {2:F3}  {3} {4:F3}  {5} {6:F3}  {1} {7:F6}  {8} {9:F3}  {10} {11:F3}  {1} {2:F3};  # 楼板 t={12}mm",
                        ss, ndMat, cov, rTX, tTX, rTY, tTY, cr, rBX, tBX, rBY, tBY, (int)slab.Thickness));
                }

                SlabGeomData.Add(new[] { slab.ConPts[0].X, slab.ConPts[0].Y,
                    slab.ConPts[1].X, slab.ConPts[1].Y, slab.ConPts[2].X, slab.ConPts[2].Y,
                    slab.ConPts[3].X, slab.ConPts[3].Y, slab.Elevation });
                SlabVisualNodeData.Add(new[] { n[0], n[1], n[2], n[3] });

                SlabMeshData slabMesh;
                if (slabAnalysisMeshes.TryGetValue(slab.UniqueId, out slabMesh))
                {
                    int segment=0;
                    for(int i=0;i<slabMesh.U.Count-1;i++)
                    for(int j=0;j<slabMesh.V.Count-1;j++)
                    {
                        int a=slabMesh.Nodes[i,j],b=slabMesh.Nodes[i+1,j],c=slabMesh.Nodes[i+1,j+1],d=slabMesh.Nodes[i,j+1];
                        int e=eleId++;segment++;
                        SlabShellVisualCells.Add(new[] { a, b, c, d });
                        MapShellElement(e,slab.UniqueId,"slab","ShellMITC4","slab_shell4_forces.txt",new[]{a,b,c,d},segment);
                        tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 楼板网格 u={6:F4}-{7:F4} v={8:F4}-{9:F4}",
                            e,a,b,c,d,ss,slabMesh.U[i],slabMesh.U[i+1],slabMesh.V[j],slabMesh.V[j+1]));
                        double area=QuadArea(a,b,c,d);
                        double cellW=area*slab.Thickness*options.ConcreteUnitWeightKNPerM3*1.0e-6;
                        foreach(int node in new[]{a,b,c,d})
                        {
                            if(!gravityLoads.ContainsKey(node))gravityLoads[node]=0;
                            gravityLoads[node]+=cellW/4.0;
                        }
                    }
                }
                else
                {
                    int e = eleId++;
                    SlabShellVisualCells.Add(new[] { n[0], n[1], n[2], n[3] });
                    MapShellElement(e, slab.UniqueId, "slab", "ShellMITC4", "slab_shell4_forces.txt", new[] { n[0], n[1], n[2], n[3] }, 1);
                    tcl.Add(string.Format("element ShellMITC4 {0}  {1} {2} {3} {4}  {5};  # 楼板 t={6}",
                        e, n[0], n[1], n[2], n[3], ss, (int)slab.Thickness));
                    double area = PolygonArea(slab.ConPts);
                    double w = area * slab.Thickness * options.ConcreteUnitWeightKNPerM3 * 1.0e-6;
                    for (int i = 0; i < 4; i++)
                    {
                        if (!gravityLoads.ContainsKey(n[i])) gravityLoads[n[i]] = 0;
                        gravityLoads[n[i]] += w / 4.0;
                    }
                }
            }
            tcl.Add("");
        }

        private double PolygonArea(List<DbPt> pts)
        {
            double area = 0;
            for (int i = 0; i < pts.Count && i < 4; i++)
            {
                int j = (i + 1) % 4;
                area += pts[i].X * pts[j].Y - pts[j].X * pts[i].Y;
            }
            return Math.Abs(area) / 2.0;
        }

        private double QuadArea(int n1, int n2, int n3, int n4)
        {
            int[] ids={n1,n2,n3,n4};
            double area=0;
            for(int i=0;i<4;i++)
            {
                double[] a=NodePositions[ids[i]],b=NodePositions[ids[(i+1)%4]];
                area+=a[0]*b[1]-b[0]*a[1];
            }
            return Math.Abs(area)/2.0;
        }

        private bool HasExplicitConnection(string componentAUid, string componentBUid)
        {
            if (string.IsNullOrWhiteSpace(componentAUid) || string.IsNullOrWhiteSpace(componentBUid)) return false;
            return springPairs.Any(sd =>
                (sd.sideAUid == componentAUid && sd.sideBUid == componentBUid) ||
                (sd.sideAUid == componentBUid && sd.sideBUid == componentAUid));
        }

        // ========== 楼板-墙板 equalDOF 连接 ==========
        private void WriteSlabWallConnections()
        {
            if (springPairs.Count > 0)
            {
                tcl.Add("# --- 显式装配连接模式 ---");
                tcl.Add("# 已检测到钢板-螺栓连接：水平滑移与转动仅由显式弹簧控制，不生成跨构件刚性旁路。");
                tcl.Add("# 上层墙底与楼层板/同轴下层墙仅在全局Z向建立闭合承压兼容；该接触不约束水平自由度和转角。");
                foreach (var contact in wallVerticalContacts)
                {
                    tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "equalDOF {0} {1}  3;  # 墙底-竖向支承闭合承压 {2}->{3} @({4:F1},{5:F1},{6:F1}) gapZ={7:F1}mm projXY={8:F1}mm",
                        contact.SupportNode, contact.UpperNode, contact.SupportUid, contact.UpperWallUid,
                        contact.X, contact.Y, contact.Z, contact.VerticalGapMm, contact.PlanProjectionMm));
                    connectionConstraints.Add(new ConnectionConstraintRecord
                    {
                        Kind = "vertical_bearing_contact",
                        SideAUid = contact.SupportUid,
                        SideBUid = contact.UpperWallUid,
                        RetainedNode = contact.SupportNode,
                        ConstrainedNode = contact.UpperNode,
                        Dofs = "3",
                        IsLegacyFallback = false,
                        Reason = contact.SupportType == "lower_wall"
                            ? "upper wall bearing on aligned lower wall in linear design state; in-plane slip and rotations remain connector-controlled"
                            : "upper wall bearing on floor slab in linear design state; in-plane slip and rotations remain connector-controlled"
                    });
                }
                tcl.Add(string.Format("# 墙底竖向承压接触: {0}对，覆盖上层墙 {1}片",
                    wallVerticalContacts.Count,
                    wallVerticalContacts.Select(c => c.UpperWallUid).Distinct().Count()));
                tcl.Add("# 构件到基础的可达性由 G0-C 显式连接图强制校验；自由度稳定性由 G1-S 检查。");
                tcl.Add("");
                return;
            }
            tcl.Add("# --- 楼板-墙板 equalDOF ---");
            int connected = 0;
            var doneSlabNodes = new HashSet<int>(); // 防重复约束

            // 收集墙顶+墙底节点 (多层: 上层墙底需连下层楼板)
            var wallCornerNodes = new List<global::System.Tuple<double, double, double, int, string>>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zT = wall.TopBaseElev, zB = wall.BotBaseElev;
                DbPt wS = wall.ConPts[0];
                DbPt wE = wall.ConPts[wall.ConPts.Count - 2];
                int nTS = WallNode(wall, wS.X, wS.Y, zT, "corner"), nTE = WallNode(wall, wE.X, wE.Y, zT, "corner");
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int, string>(wS.X, wS.Y, zT, nTS, wall.UniqueId));
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int, string>(wE.X, wE.Y, zT, nTE, wall.UniqueId));
                // 墙底也加入 (非基底楼层): 上层墙底需连下层楼板
                int nBS = WallNode(wall, wS.X, wS.Y, zB, "corner"), nBE = WallNode(wall, wE.X, wE.Y, zB, "corner");
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int, string>(wS.X, wS.Y, zB, nBS, wall.UniqueId));
                wallCornerNodes.Add(new global::System.Tuple<double, double, double, int, string>(wE.X, wE.Y, zB, nBE, wall.UniqueId));
            }

            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                for (int i = 0; i < 4; i++)
                {
                    int slabN = SlabNode(slab, slab.ConPts[i].X, slab.ConPts[i].Y, z, "corner");
                    double sx = slab.ConPts[i].X, sy = slab.ConPts[i].Y;

                    // 找最近的墙角节点 (同楼层Z, XY距离<800mm)
                    double bestDist = 800 * 800;
                    int bestWallNode = 0;
                    string bestWallUid = "";
                    foreach (var wn in wallCornerNodes)
                    {
                        if (Math.Abs(wn.Item3 - z) > 500) continue;
                        double dx = sx - wn.Item1, dy = sy - wn.Item2;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestDist) { bestDist = d2; bestWallNode = wn.Item4; bestWallUid = wn.Item5; }
                    }
                    if (bestWallNode > 0 && doneSlabNodes.Add(slabN))
                    {
                        if (HasExplicitConnection(bestWallUid, slab.UniqueId))
                        {
                            tcl.Add(string.Format("# 已阻止 equalDOF {0} {1} 1 2 3：构件间存在显式连接弹簧", bestWallNode, slabN));
                            connectionConstraints.Add(new ConnectionConstraintRecord { Kind="blocked_bypass", SideAUid=bestWallUid, SideBUid=slab.UniqueId, RetainedNode=bestWallNode, ConstrainedNode=slabN, Dofs="1 2 3", Reason="explicit connector controls interface" });
                        }
                        else
                        {
                            tcl.Add(string.Format("equalDOF {0} {1}  1 2 3;  # 楼板角→墙顶(兼容刚性连接)", bestWallNode, slabN));
                            connectionConstraints.Add(new ConnectionConstraintRecord { Kind="equalDOF", SideAUid=bestWallUid, SideBUid=slab.UniqueId, RetainedNode=bestWallNode, ConstrainedNode=slabN, Dofs="1 2 3", IsLegacyFallback=true, Reason="no explicit EB connector identified" });
                            connected++;
                        }
                    }
                }
            }
            // 多层: 上层墙底直连下层墙顶 —— 调试开关
            bool ENABLE_UPPER_WALL = true; // 第2步: 原始角节点逻辑, 不加剖分节点
            int upperWallConnected = 0;
            var upperWallDone = new HashSet<int>();
            if (ENABLE_UPPER_WALL)
            {
            // 收集所有下层墙顶节点
            var lowerWallTopNodes = new List<global::System.Tuple<double, double, double, int, string>>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zT = wall.TopBaseElev;
                DbPt wS = wall.ConPts[0], wE = wall.ConPts[wall.ConPts.Count - 2];
                lowerWallTopNodes.Add(new global::System.Tuple<double, double, double, int, string>(wS.X, wS.Y, zT, WallNode(wall, wS.X, wS.Y, zT, "corner"), wall.UniqueId));
                lowerWallTopNodes.Add(new global::System.Tuple<double, double, double, int, string>(wE.X, wE.Y, zT, WallNode(wall, wE.X, wE.Y, zT, "corner"), wall.UniqueId));
            }
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev;
                if (zB < 500) continue; // 跳过基底墙
                DbPt wS = wall.ConPts[0], wE = wall.ConPts[wall.ConPts.Count - 2];
                double wdx = wE.X - wS.X, wdy = wE.Y - wS.Y;
                // 角部+剖分中间底部节点
                var botNodes = new List<global::System.Tuple<int, double, double>>();
                botNodes.Add(new global::System.Tuple<int, double, double>(WallNode(wall, wS.X, wS.Y, zB, "corner"), wS.X, wS.Y));
                botNodes.Add(new global::System.Tuple<int, double, double>(WallNode(wall, wE.X, wE.Y, zB, "corner"), wE.X, wE.Y));
                if (wallSubdiv.TryGetValue(wall.UniqueId, out var divs))
                    foreach (var d in divs)
                    {
                        double px = wS.X + d.Item1 * wdx, py = wS.Y + d.Item1 * wdy;
                        botNodes.Add(new global::System.Tuple<int, double, double>(d.Item2, px, py));
                    }
                foreach (var bn in botNodes)
                {
                    int wbN = bn.Item1; double bx = bn.Item2, by = bn.Item3;
                    double bestD = 500 * 500; int bestWT = 0; string bestLowerWallUid="";
                    foreach (var wt in lowerWallTopNodes)
                    {
                        if (Math.Abs(wt.Item3 - zB) > 500) continue;
                        double dx = wt.Item1 - bx, dy = wt.Item2 - by;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestD && wt.Item4 != wbN) { bestD = d2; bestWT = wt.Item4; bestLowerWallUid=wt.Item5; }
                    }
                    if (bestWT > 0)
                    {
                        // 上下层墙按连续墙肢处理。仅约束平移会保留绕墙底线的刚体转动机构，
                        // 必须同时传递壳节点的三个转动自由度。
                        if (HasExplicitConnection(bestLowerWallUid, wall.UniqueId))
                        {
                            tcl.Add(string.Format("# 已阻止 equalDOF {0} {1} 1 2 3 4 5 6：上下墙间存在显式连接弹簧", bestWT, wbN));
                            connectionConstraints.Add(new ConnectionConstraintRecord { Kind="blocked_bypass", SideAUid=bestLowerWallUid, SideBUid=wall.UniqueId, RetainedNode=bestWT, ConstrainedNode=wbN, Dofs="1 2 3 4 5 6", Reason="explicit connector controls interface" });
                        }
                        else
                        {
                            tcl.Add(string.Format("equalDOF {0} {1}  1 2 3 4 5 6;  # 下层墙顶→上层墙底(兼容连续墙)", bestWT, wbN));
                            connectionConstraints.Add(new ConnectionConstraintRecord { Kind="equalDOF", SideAUid=bestLowerWallUid, SideBUid=wall.UniqueId, RetainedNode=bestWT, ConstrainedNode=wbN, Dofs="1 2 3 4 5 6", IsLegacyFallback=true, Reason="no explicit EB connector identified" });
                            upperWallConnected++;
                        }
                        upperWallDone.Add(wbN);
                    }
                }
            }
            // 多层: 未被equalDOF覆盖的上层墙底节点全约束XYZ (含剖分中间节点)
            int safetyFixed = 0;
            var safetyDone = new HashSet<int>();
            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double zB = wall.BotBaseElev;
                if (zB < 500) continue;
                int nBS = WallNode(wall, wall.ConPts[0].X, wall.ConPts[0].Y, zB, "corner");
                int nBE = WallNode(wall, wall.ConPts[wall.ConPts.Count-2].X, wall.ConPts[wall.ConPts.Count-2].Y, zB, "corner");
                var allBotNodes = new List<int> { nBS, nBE };
                if (wallSubdiv.TryGetValue(wall.UniqueId, out var sdivs))
                    foreach (var d in sdivs) allBotNodes.Add(d.Item2);
                foreach (int n in allBotNodes)
                {
                    if (upperWallDone.Contains(n)) continue;
                    if (safetyDone.Add(n))
                    {
                        tcl.Add(string.Format("fix {0}  1 1 1 1 1 1;  # 上层墙底安全约束(六自由度)", n));
                        AnalysisNodeRecord fixedNode;
                        analysisNodes.TryGetValue(n, out fixedNode);
                        connectionConstraints.Add(new ConnectionConstraintRecord { Kind="fix", SideAUid=fixedNode == null ? "" : fixedNode.OwnerUid, SideBUid="support:fallback", RetainedNode=0, ConstrainedNode=n, Dofs="1 2 3 4 5 6", IsLegacyFallback=true, Reason="unconnected upper-wall safety restraint" });
                        safetyFixed++;
                    }
                }
            }
            if (safetyFixed > 0)
                tcl.Add(string.Format("# 上层墙底全约束: {0}个", safetyFixed));
            } // END ENABLE_UPPER_WALL
            // 未连接的楼板节点：至少固定一个角XYZ，其余Z向约束
            int zFixed = 0;
            foreach (var slab in slabs)
            {
                if (slab.ConPts.Count < 4) continue;
                double z = slab.Elevation;
                var slabCornerNodes = new List<int>();
                for (int i = 0; i < 4; i++)
                    slabCornerNodes.Add(SlabNode(slab, slab.ConPts[i].X, slab.ConPts[i].Y, z, "corner"));

                // 统计此楼板已被equalDOF连接的角数
                int connectedCorners = slabCornerNodes.Count(n => doneSlabNodes.Contains(n));
                bool hasFirstAnchor = false;

                for (int i = 0; i < 4; i++)
                {
                    int slabN = slabCornerNodes[i];
                    if (doneSlabNodes.Contains(slabN)) continue;

                    if (connectedCorners == 0 && !hasFirstAnchor)
                    {
                        // 完全悬空楼板的第1个角：固定XYZ防止刚体位移
                        tcl.Add(string.Format("fix {0}  1 1 1 0 0 0;  # 楼板角XYZ约束(防刚体)", slabN));
                        connectionConstraints.Add(new ConnectionConstraintRecord { Kind="fix", SideAUid=slab.UniqueId, SideBUid="support:fallback", RetainedNode=0, ConstrainedNode=slabN, Dofs="1 2 3", IsLegacyFallback=true, Reason="floating slab safety restraint" });
                        hasFirstAnchor = true;
                    }
                    else
                    {
                        tcl.Add(string.Format("fix {0}  0 0 1 0 0 0;  # 楼板角Z约束", slabN));
                        connectionConstraints.Add(new ConnectionConstraintRecord { Kind="fix", SideAUid=slab.UniqueId, SideBUid="support:fallback", RetainedNode=0, ConstrainedNode=slabN, Dofs="3", IsLegacyFallback=true, Reason="unconnected slab vertical safety restraint" });
                    }
                    zFixed++;
                    doneSlabNodes.Add(slabN);
                }
            }
            tcl.Add(string.Format("# 楼板-墙板连接: {0}对, 上层墙底: {1}对, Z约束: {2}个", connected, upperWallConnected, zFixed));
            tcl.Add("");
        }

        // ================================================================
        // 螺栓连接节点本构模型（论文1：熊峰等，2025）
        // 四阶段骨架曲线：OA弹性→AB滑移→BC挤压强化→CD破坏
        // ================================================================

        // 材料常数
        private const double ES_STEEL = 206000.0;   // Q235钢板 E (MPa)
        private const double GS_STEEL = 79000.0;    // G = E/2(1+ν) ≈ 79000
        private const double FU_STEEL = 400.0;      // Q235 抗拉强度 (MPa)
        private const double FY_STEEL = 235.0;      // Q235 屈服强度 (MPa)
        private const double FSU_STEEL = 240.0;     // 0.6×fu 抗剪强度 (MPa)
        private const double FV_BOLT = 310.0;       // 10.9S M20 抗剪强度 (MPa)
        private const double MU1 = 0.35;            // 钢板-混凝土摩擦系数
        private const double PRELOAD_109S_M20 = 85000.0; // M20 10.9S 预紧力50% (N)
        private const double DELTA_BC = 2.5;        // BC段变形 (mm), 拟合值2-3mm
        private const double CONC_HOLE_D = 24.0;    // 混凝土螺栓孔直径 (mm)

        // 计算单个螺栓连接节点的受拉骨架曲线参数
        // 返回: [Fa, Δa, Δb, Fc, Δc, Fd, Δd] (N, mm)
        private double[] CalcTensileBackbone(double tp, double plateW, double boltDia,
            int nb, int np, double lp, double fc_conc, double ft_conc)
        {
            double Ap = tp * plateW;                // 钢板受拉截面面积 (mm²)
            double d = boltDia;
            double d1 = CONC_HOLE_D;
            double d2 = d + 4.0;                    // 钢板孔直径 (mm)

            // OA段: 弹性刚度
            double frictionForce = nb * MU1 * PRELOAD_109S_M20;

            // AB段: 滑移
            double deltaB = (d1 - d) + (d2 - d);

            // 各破坏模式承载力 (式5-9)
            double Np_cap = np * FY_STEEL * Ap;                     // 钢板受拉 (式5)
            double nv = 2.0;
            double Nvb = (nb / 2.0) * nv * (Math.PI * d * d / 4.0) * FV_BOLT; // 螺栓受剪 (式6)
            double Fl = 0.5 * ft_conc * 1.0 * (4 * 250) * (tp + 40) + 0.8 * 400 * 100 + 400 * 100; // 冲切简化 (式7)
            double k = 0.7;
            double Fsc = nb * MU1 * PRELOAD_109S_M20 + k * fc_conc * d * tp; // 孔壁承压 (式9)

            double Fc = Math.Min(Math.Min(Np_cap, Nvb), Math.Min(Fl, Fsc));  // 式10

            // 当输入几何使摩擦阶段理论值高于后续控制承载力时，原始三点
            // Hysteretic 曲线会产生非物理的陡降。凝聚模型将 A 点限制为
            // 0.8Fc，并按弹性刚度重新计算位移，保持正的强化段切线。
            double Fa = Math.Min(frictionForce, 0.8 * Fc);
            double deltaA = Fa * lp / (np * ES_STEEL * Ap);

            double deltaC = deltaB + DELTA_BC;
            double Fd = 0.9 * Fc;
            double deltaD = deltaC + 3.0 * DELTA_BC;

            return new double[] { Fa, deltaA, deltaB, Fc, deltaC, Fd, deltaD };
        }

        // 计算剪切骨架曲线 (式11-14)
        private double CalcShearCapacity(double tp, double plateW, double boltDia,
            int nb, int np, double lp, double ft_conc, double a, double b)
        {
            double d = boltDia;
            double ls = plateW;

            // 混凝土冲切 (式11)
            double Fl_shear = 0.5 * ft_conc * 1.0 * (4 * 250) * (tp + 40) + 0.8 * 400 * 100 + 400 * 100;
            double Vws = 2.0 * Fl_shear * b / a;

            // 钢板受弯 (式12)
            double Vpf = np * FU_STEEL * tp * ls * ls / (lp * lp);

            // 钢板受剪 (式13)
            double Vps = np * tp * lp * FSU_STEEL;

            return Math.Min(Math.Min(Vws, Vpf), Vps); // 式14
        }

        // 将实际螺栓群凝聚到钢板中心的零长度单元。
        // 小转角下 u = theta × r，因此 Kr_i = Σ(K_j * r_k²)。r1/r2/r3 为
        // 螺栓群相对连接中心在局部 e1/e2/e3 方向的均方根力臂(mm)。
        private void ApplyBoltGroupRotationalStiffness(SpringData sd, double r1, double r2, double r3)
        {
            double kAxial = sd.Da > 1e-9 ? Math.Abs(sd.Fa / sd.Da) : 0.0;
            sd.Fs = Math.Min(sd.Fa, 0.6 * sd.Vu);
            sd.Ds = sd.Fa > 1e-9 ? sd.Da * sd.Fs / sd.Fa : 0.0;
            double kShear = sd.Ds > 1e-9 ? Math.Abs(sd.Fs / sd.Ds) : 0.0;
            if (kAxial <= 0.0 || kShear <= 0.0 || double.IsNaN(kAxial) || double.IsInfinity(kAxial)
                || double.IsNaN(kShear) || double.IsInfinity(kShear))
            {
                sd.kr1 = sd.kr2 = sd.kr3 = 0.0;
                sd.rotationalModel = "invalid_bolt_group_condensation";
                return;
            }

            double k1 = (!sd.isShearOnly && sd.axialDirection == 1) ? kAxial : kShear;
            double k2 = (!sd.isShearOnly && sd.axialDirection == 2) ? kAxial : kShear;
            double k3 = (!sd.isShearOnly && sd.axialDirection == 3) ? kAxial : kShear;
            sd.kr1 = k2 * r3 * r3 + k3 * r2 * r2;
            sd.kr2 = k1 * r3 * r3 + k3 * r1 * r1;
            sd.kr3 = k1 * r2 * r2 + k2 * r1 * r1;

            // 某一投影退化时，采用其余两个方向非零转动刚度的最小值；这代表
            // 被凝聚掉的钢板厚度/螺栓杆臂，而不是构件间刚接。数值只用于避免
            // 单点凝聚造成的虚假自由转动，主导刚度仍由实际螺栓间距计算。
            double positiveMin = new[] { sd.kr1, sd.kr2, sd.kr3 }.Where(v => v > 0.0).DefaultIfEmpty(0.0).Min();
            if (sd.kr1 <= 0.0) sd.kr1 = positiveMin;
            if (sd.kr2 <= 0.0) sd.kr2 = positiveMin;
            if (sd.kr3 <= 0.0) sd.kr3 = positiveMin;
            sd.rotationalModel = "condensed_bolt_group_small_rotation";
        }

        private void WriteSprings()
        {
            tcl.Add("# --- 螺栓连接弹簧 (壳节点六自由度耦合 + 螺栓群凝聚转动刚度) ---");

            if (eleStartSpring == 0) eleStartSpring = eleId;
            BoltSpringCount = 0;
            foreach (var sd in springPairs)
            {
                int n1 = sd.n1, n2 = sd.n2;
                int c1 = sd.attachmentA > 0 ? sd.attachmentA : NearestNodeInSet(n1, sd.elem1Nodes);
                int c2 = sd.attachmentB > 0 ? sd.attachmentB : NearestNodeInSet(n2, sd.elem2Nodes);
                if (sd.attachmentA <= 0) sd.couplingA = "nearest_component_node_fallback";
                if (sd.attachmentB <= 0) sd.couplingB = "nearest_component_node_fallback";
                if (c1 <= 0 || c2 <= 0)
                    throw new InvalidDataException("连接 " + sd.connectionUid + " 缺少有效构件侧附着节点，已阻止生成错误弹簧。");
                tcl.Add(string.Format("equalDOF {0} {1}  1 2 3 4 5 6;  # {2} SideA→构件节点 ({3})", c1, n1, sd.connectionUid, sd.couplingA));
                tcl.Add(string.Format("equalDOF {0} {1}  1 2 3 4 5 6;  # {2} SideB→构件节点 ({3})", c2, n2, sd.connectionUid, sd.couplingB));
                connectionConstraints.Add(new ConnectionConstraintRecord { Kind="connector_side_coupling", SideAUid=sd.sideAUid, SideBUid=sd.connectionUid, RetainedNode=c1, ConstrainedNode=n1, Dofs="1 2 3 4 5 6", Reason=sd.couplingA });
                connectionConstraints.Add(new ConnectionConstraintRecord { Kind="connector_side_coupling", SideAUid=sd.sideBUid, SideBUid=sd.connectionUid, RetainedNode=c2, ConstrainedNode=n2, Dofs="1 2 3 4 5 6", Reason=sd.couplingB });
                AddHystereticSpring(sd);
                BoltSpringCount++;
            }

            tcl.Add(string.Format("# 等效弹簧总数: {0}", BoltSpringCount));
            tcl.Add("");
        }

        private int NearestNode(double cx, double cy, double cz,
            List<global::System.Tuple<double, double, double, int>> pool, double maxDist)
        {
            double best = maxDist * maxDist; int bestId = 0;
            foreach (var p in pool)
            {
                double dx = cx - p.Item1, dy = cy - p.Item2, dz = cz - p.Item3;
                double d3 = dx * dx + dy * dy + dz * dz;
                if (d3 < best) { best = d3; bestId = p.Item4; }
            }
            return bestId;
        }

        private int NearestNodeExcluding(double cx, double cy, double cz,
            List<global::System.Tuple<double, double, double, int>> pool, double maxDist, int excludeId)
        {
            double best = maxDist * maxDist; int bestId = 0;
            foreach (var p in pool)
            {
                if (p.Item4 == excludeId) continue;
                double dx = cx - p.Item1, dy = cy - p.Item2, dz = cz - p.Item3;
                double d3 = dx * dx + dy * dy + dz * dz;
                if (d3 < best) { best = d3; bestId = p.Item4; }
            }
            return bestId;
        }

        // 三向平移沿连接局部坐标使用论文骨架；三个转角使用螺栓群凝聚刚度。
        private void AddHystereticSpring(SpringData sd)
        {
            double pinchX = 0.6, pinchY = 0.35; // 螺栓滑移捏缩
            int ms = matId++;
            int ma = ms;
            if (options.ConnectionConstitutiveMode == "ELASTIC_DESIGN")
            {
                double kShear = sd.Fs / sd.Ds;
                tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "uniaxialMaterial Elastic {0} {1:G17}; # 设计分析剪切刚度，承载力在结果阶段验算(Vu={2:F0}N)",
                    ms, kShear, sd.Vu));
                if (!sd.isShearOnly)
                {
                    ma = matId++;
                    double kAxial = sd.Fa / sd.Da;
                    tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "uniaxialMaterial Elastic {0} {1:G17}; # 设计分析轴向刚度，承载力在结果阶段验算(Fc={2:F0}N)",
                        ma, kAxial, sd.Fc));
                }
            }
            else
            {
                tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 剪切(Vu={3:F0}N)",
                    ms, sd.Fs, sd.Ds, sd.Vu, sd.Dc, 0.9 * sd.Vu, sd.Dd,
                    -sd.Fs, -sd.Ds, -sd.Vu, -sd.Dc, -0.9 * sd.Vu, -sd.Dd, pinchX, pinchY));
                if (!sd.isShearOnly)
                {
                    ma = matId++;
                    double compK = 1e7;
                    tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "uniaxialMaterial Hysteretic {0}  {1:F0} {2:F3}  {3:F0} {4:F3}  {5:F0} {6:F3}  {7:F0} {8:F3}  {9:F0} {10:F3}  {11:F0} {12:F3}  {13:F2} {14:F2}  0.0 0.0 0.0;  # 轴向拉压(Fc={3:F0}N)",
                        ma, sd.Fa, sd.Da, sd.Fc, sd.Dc, sd.Fd, sd.Dd,
                        -compK, -0.001, -compK * 10, -0.01, -compK * 100, -0.1, pinchX, pinchY));
                }
            }

            int m1 = (!sd.isShearOnly && sd.axialDirection == 1) ? ma : ms;
            int m2 = (!sd.isShearOnly && sd.axialDirection == 2) ? ma : ms;
            int m3 = (!sd.isShearOnly && sd.axialDirection == 3) ? ma : ms;
            int mr1 = matId++, mr2 = matId++, mr3 = matId++;
            tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "uniaxialMaterial Elastic {0} {1:G17}; uniaxialMaterial Elastic {2} {3:G17}; uniaxialMaterial Elastic {4} {5:G17};  # 螺栓群等效转动刚度 Nmm/rad",
                mr1, sd.kr1, mr2, sd.kr2, mr3, sd.kr3));
            int ez = eleId++;
            tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "element zeroLength {0} {1} {2} -mat {3} {4} {5} {6} {7} {8} -dir 1 2 3 4 5 6 -orient {9:G17} {10:G17} {11:G17} {12:G17} {13:G17} {14:G17}; # {15} 显式钢板螺栓连接",
                ez, sd.n1, sd.n2, m1, m2, m3, mr1, mr2, mr3,
                sd.ax1, sd.ay1, sd.az1, sd.ax2, sd.ay2, sd.az2, sd.connectionType));
        }

        // ================================================================
        // 抗侧刚度降低系数 (论文2: 熊峰等, 2022, 式19)
        // η = 0.05·ln(μ) + 0.29·ln(β) + (104α³+0.71)/(104α³+1) − 0.37·ξa
        // ================================================================
        private void WriteStiffnessReduction()
        {
            if (walls.Count == 0) return;

            tcl.Add("# --- 抗侧刚度降低系数 (论文2 式19) ---");
            double totalEta = 0; int wallCnt = 0;

            foreach (var wall in walls)
            {
                if (wall.ConPts.Count < 2) continue;
                double H = wall.TopBaseElev - wall.BotBaseElev;
                double b = wall.WallLength;
                double t = wall.Thickness;
                if (H < 10 || b < 10) continue;

                double beta = H / b;                         // 高宽比
                double As_steel = t * 190.0;                 // 近似钢板截面积
                double mu = As_steel / (b * t) * 100.0;      // 配钢率 (%)
                double alpha = 0.015;                        // 轴压比 (低多层≈0.015)
                double xi_a = 100.0 / b;                     // 节点相对位置 as/b

                double lnMu = mu > 0.001 ? Math.Log(mu) : 0;
                double alpha3 = alpha * alpha * alpha;
                double eta = 0.05 * lnMu + 0.29 * beta
                    + (10000.0 * alpha3 + 0.71) / (10000.0 * alpha3 + 1.0)
                    - 0.37 * xi_a;

                if (eta > 1.0) eta = 1.0;
                if (eta < 0.1) eta = 0.1;
                totalEta += eta;
                wallCnt++;

                tcl.Add(string.Format("# 墙 L={0:F0} H={1:F0} t={2:F0} β={3:F2} μ={4:F2}% α={5:F3} ξa={6:F3} → η={7:F3}",
                    b, H, t, beta, mu, alpha, xi_a, eta));
            }

            if (wallCnt > 0)
            {
                AvgStiffnessEta = totalEta / wallCnt;
                tcl.Add(string.Format("# 平均刚度降低系数 η_avg = {0:F3}  (共{1}片墙)", AvgStiffnessEta, wallCnt));
                tcl.Add(string.Format("# → 等效现浇刚度折减至 {0:F1}%", AvgStiffnessEta * 100));
            }
            tcl.Add("");
        }

        private DbPt Norm(DbPt p)
        {
            double l = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
            return l < 0.001 ? new DbPt(1, 0, 0) : new DbPt(p.X / l, p.Y / l, p.Z / l);
        }

        // ========== 水平地震质量模型 ==========
        // 建筑整体抗震模态采用水平节点质量；壳单元仍保留完整刚度和显式连接。
        // Z向仅给百万分之一的数值稳定质量，避免楼板竖向弯曲模态挤占低阶水平模态，
        // 同时避免大量零质量自由度拖慢 OpenSees 广义特征值求解。
        private void WriteHorizontalFloorMasses()
        {
            horizontalModalWeights.Clear();
            seismicFloorWeights.Clear();
            seismicFloorNodeWeights.Clear();

            double baseElevation = walls.Count > 0 ? walls.Min(w => w.BotBaseElev)
                : (slabs.Count > 0 ? slabs.Min(s => s.Elevation) : 0.0);
            List<double> floorElevations = slabs.Select(s => s.Elevation)
                .Where(z => z > baseElevation + 10.0)
                .Distinct(new ElevationComparer(10.0))
                .OrderBy(z => z).ToList();
            if (floorElevations.Count == 0)
            {
                floorElevations = walls.Select(w => w.TopBaseElev)
                    .Where(z => z > baseElevation + 10.0)
                    .Distinct(new ElevationComparer(10.0))
                    .OrderBy(z => z).ToList();
            }
            if (floorElevations.Count == 0)
                throw new InvalidDataException("未识别到基础以上的实际楼层标高，无法建立水平抗震质量模型。");

            foreach (double elevation in floorElevations)
            {
                seismicFloorWeights[elevation] = 0.0;
                seismicFloorNodeWeights[elevation] = new Dictionary<int, double>();
            }

            // 墙、板自重按其节点标高归入本层或其上最近的真实楼层；不再按500mm伪楼层分组。
            foreach (var entry in gravityLoads)
            {
                double[] position;
                if (entry.Value <= 0.0 || !NodePositions.TryGetValue(entry.Key, out position)) continue;
                double targetFloor = floorElevations.FirstOrDefault(z => z >= position[2] - 10.0);
                if (targetFloor <= baseElevation + 10.0) targetFloor = floorElevations[floorElevations.Count - 1];
                seismicFloorWeights[targetFloor] += entry.Value;
            }

            foreach (double elevation in floorElevations)
            {
                List<int> candidates = analysisNodes.Values
                    .Where(n => n.OwnerType == "slab" && shellMeshNodes.Contains(n.NodeId)
                        && Math.Abs(n.Z - elevation) <= 10.0)
                    .Select(n => n.NodeId).Distinct().OrderBy(n => n).ToList();
                if (candidates.Count == 0)
                {
                    candidates = analysisNodes.Values
                        .Where(n => n.OwnerType == "wall" && shellMeshNodes.Contains(n.NodeId)
                            && Math.Abs(n.Z - elevation) <= 10.0)
                        .Select(n => n.NodeId).Distinct().OrderBy(n => n).ToList();
                }
                if (candidates.Count == 0)
                    throw new InvalidDataException(string.Format(
                        "实际楼层标高 {0:F1}mm 没有可承载水平质量的壳节点。", elevation));

                double candidateWeight = candidates.Sum(n => gravityLoads.ContainsKey(n) ? gravityLoads[n] : 0.0);
                double floorWeight = seismicFloorWeights[elevation];
                foreach (int node in candidates)
                {
                    double ratio = candidateWeight > 1.0e-9
                        ? (gravityLoads.ContainsKey(node) ? gravityLoads[node] : 0.0) / candidateWeight
                        : 1.0 / candidates.Count;
                    double nodalWeight = floorWeight * ratio;
                    if (nodalWeight <= 0.0) continue;
                    seismicFloorNodeWeights[elevation][node] = nodalWeight;
                }
            }

            double sourceWeight = gravityLoads.Values.Sum();
            double assignedWeight = seismicFloorWeights.Values.Sum();
            if (sourceWeight <= 0.0 || Math.Abs(assignedWeight - sourceWeight) > Math.Max(1.0, sourceWeight * 1.0e-8))
                throw new InvalidDataException("实际楼层质量归集不守恒，已阻止生成模态模型。");

            // 水平质量保留在原壳节点，既保持半刚性楼板/显式接缝的动力自由度，
            // 又避免只在少量楼层节点赋质量造成高度奇异的广义质量矩阵。
            foreach (var entry in gravityLoads)
                if (entry.Value > 0.0 && shellMeshNodes.Contains(entry.Key))
                    horizontalModalWeights[entry.Key] = entry.Value * options.SeismicWeightFactor;

            tcl.Add("# --- 水平抗震节点质量 + 真实楼层地震力分配 ---");
            tcl.Add("# X/Y保留壳网格水平质量；Z仅为1e-6数值稳定质量，抑制竖向局部板振型进入低阶结果。");
            foreach (var entry in horizontalModalWeights.OrderBy(k => k.Key))
            {
                double mass = entry.Value / 9810.0; // N / (mm/s^2)
                tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "mass {0} {1:R} {1:R} {2:R} 0.0 0.0 0.0;", entry.Key, mass, mass * 1.0e-6));
            }
            foreach (var floor in seismicFloorWeights)
                tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "# 楼层 z={0:F1}mm：重量={1:F1}N，质量节点={2}",
                    floor.Key, floor.Value * options.SeismicWeightFactor,
                    seismicFloorNodeWeights[floor.Key].Count));
            tcl.Add("");
        }

        private sealed class ElevationComparer : IEqualityComparer<double>
        {
            private readonly double tolerance;
            public ElevationComparer(double toleranceMm) { tolerance = Math.Max(0.001, toleranceMm); }
            public bool Equals(double x, double y) { return Math.Abs(x - y) <= tolerance; }
            public int GetHashCode(double value) { return 0; }
        }

        // ========== 边界 ==========
        private void WriteBoundaries()
        {
            tcl.Add("# --- 边界 ---");
            double zMin = walls.Count > 0 ? walls.Min(w => w.BotBaseElev)
                : (slabs.Count > 0 ? slabs.Min(s => s.Elevation) : 0.0);
            List<int> baseNodes = analysisNodes.Values
                .Where(n => n.OwnerType == (walls.Count > 0 ? "wall" : "slab")
                    && shellMeshNodes.Contains(n.NodeId) && Math.Abs(n.Z - zMin) < 10.0)
                .Select(n => n.NodeId).Distinct().OrderBy(n => n).ToList();
            if (baseNodes.Count == 0)
                throw new InvalidDataException("未识别到真实构件壳网格的基础节点，已阻止生成无支座模型。");
            BaseNodeCount = baseNodes.Count;
            foreach (int n in baseNodes) tcl.Add(string.Format("fix {0}  1 1 1 1 1 1;", n));
            tcl.Add(string.Format("recorder Node -file baseReaction.txt -node {0} -dof 1 2 3 reaction;",
                string.Join(" ", baseNodes)));
            tcl.Add(string.Format("# {0}个基底节点固结", baseNodes.Count));
            tcl.Add("");
        }

        // ========== 荷载（底部剪力法 GB 50011）==========
        private void WriteLoads()
        {
            tcl.Add("# --- 荷载 ---");
            tcl.Add("timeSeries Linear 1;");
            tcl.Add("");

            // 重力
            tcl.Add("# 重力荷载");
            tcl.Add("# 当前G1研究工况仅含结构自重；尚未包含附加恒载、活载、设备集中荷载及规范荷载组合。");
            tcl.Add("pattern Plain 1 1 {");
            foreach (var kvp in gravityLoads)
                if (kvp.Value > 0.1)
                    tcl.Add(string.Format("  load {0}  0.0  0.0  {1:F1}  0.0  0.0  0.0;", kvp.Key, -kvp.Value * options.GravityLoadFactor));
            tcl.Add("};");
            tcl.Add("");

            // === 底部剪力法计算水平地震力 ===
            // 1. 总重力荷载代表值 G_eq = 用户系数 × 总自重
            double totalGravity = 0;
            foreach (var kvp in gravityLoads) totalGravity += kvp.Value;
            double G_eq = totalGravity * options.SeismicWeightFactor;

            // 2. 水平地震影响系数 α_max (按抗震等级)
            int seismicGrade = 3; // 默认三级
            foreach (var w in walls) { seismicGrade = w.SeismicGrade; break; }
            if (options.SeismicGradeOverride > 0) seismicGrade = options.SeismicGradeOverride;
            double alphaMax = options.ResolveAlphaMax(seismicGrade);

            double F_Ek = alphaMax * G_eq * options.SeismicLoadFactor; // 底部总剪力 (N)

            // 3. 按真实楼层高度分配: F_i = F_Ek × (G_i × H_i) / Σ(G_j × H_j)
            // 与模态质量使用同一份楼层归集结果，避免把墙身每500mm误当成一个楼层。
            if (seismicFloorWeights.Count == 0 || seismicFloorNodeWeights.Count == 0)
                throw new InvalidDataException("水平地震楼层质量尚未建立。");
            double zMin = walls.Count > 0 ? walls.Min(w => w.BotBaseElev)
                : seismicFloorWeights.Keys.Min();
            double sumGH = 0;
            foreach (var fg in seismicFloorWeights)
                sumGH += fg.Value * (fg.Key - zMin);

            // 4. 输出每层水平力
            int floorCnt = 0;
            double totalF = 0;
            tcl.Add(string.Format("# 地震力: F_Ek={0:F0}N α_max={1:F2} 抗震等级={2}",
                F_Ek, alphaMax, seismicGrade));
            tcl.Add("timeSeries Linear 2;");
            tcl.Add("pattern Plain 2 2 {");
            foreach (var fg in seismicFloorWeights)
            {
                double F_floor = sumGH > 0 ? F_Ek * fg.Value * (fg.Key - zMin) / sumGH : 0;
                if (F_floor < 100) continue;
                floorCnt++;

                Dictionary<int, double> nodeWeights;
                if (seismicFloorNodeWeights.TryGetValue(fg.Key, out nodeWeights) && nodeWeights.Count > 0)
                {
                    foreach (var nodeWeight in nodeWeights)
                    {
                        int n = nodeWeight.Key;
                        double F_per_node = F_floor * nodeWeight.Value / Math.Max(fg.Value, 1.0);
                        if (options.SeismicDirection == "Y")
                            tcl.Add(string.Format("  load {0}  0.0  {1:F1}  0.0  0.0  0.0  0.0;", n, F_per_node));
                        else
                            tcl.Add(string.Format("  load {0}  {1:F1}  0.0  0.0  0.0  0.0  0.0;", n, F_per_node));
                    }
                    totalF += F_floor;
                }
            }
            tcl.Add("};");
            tcl.Add(string.Format("# 楼层数:{0} 总底部剪力:{1:F0}N ({2:F1}kN)", floorCnt, totalF, totalF / 1000.0));
            tcl.Add("");
        }

        // ========== 输出（必须在分析前定义）==========
        private void WriteRecorders()
        {
            tcl.Add("# --- 输出记录 ---");
            tcl.Add(string.Format("recorder Node -file displacement.txt -nodeRange 1 {0} -dof 1 2 3 disp;", nodeId - 1));
            tcl.Add("# 基底反力节点 (单独记录)");
            foreach (var group in elementResultMap.GroupBy(m => m.ResponseFile, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                string ids = string.Join(" ", group.OrderBy(m => m.OpenSeesElementId)
                    .Select(m => m.OpenSeesElementId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                tcl.Add(string.Format("recorder Element -file {0} -ele {1} force;", group.Key, ids));
            }
            foreach (var group in elementResultMap.GroupBy(m => m.SectionResponseFile, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                string ids = string.Join(" ", group.OrderBy(m => m.OpenSeesElementId)
                    .Select(m => m.OpenSeesElementId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                tcl.Add(string.Format("recorder Element -file {0} -ele {1} stresses;", group.Key, ids));
            }
            tcl.Add("");
        }

        private int NearestNodeInSet(int sourceNode, int[] candidates)
        {
            double[] source;
            if (!NodePositions.TryGetValue(sourceNode, out source) || candidates == null || candidates.Length == 0) return 0;
            double best = double.MaxValue;
            int bestNode = 0;
            foreach (int candidate in candidates)
            {
                double[] p;
                if (!NodePositions.TryGetValue(candidate, out p)) continue;
                double dx = source[0] - p[0], dy = source[1] - p[1], dz = source[2] - p[2];
                double d2 = dx * dx + dy * dy + dz * dz;
                if (d2 < best) { best = d2; bestNode = candidate; }
            }
            return bestNode;
        }

        // ========== 分析 ==========
        private int eleStartSpring = 0; // 第一个弹簧单元ID

        private void WriteAnalysis()
        {
            // 弹簧力记录
            if (eleStartSpring > 0 && eleId > eleStartSpring)
            {
                tcl.Add("# --- 螺栓弹簧内力记录 ---");
                tcl.Add(string.Format("recorder Element -file springForces.txt -eleRange {0} {1} localForce;",
                    eleStartSpring, eleId - 1));
                tcl.Add("");
            }

            int totalNodes = nodeId - 1;

            tcl.Add("# --- AnalysisRun 机器可读状态 ---");
            tcl.Add("proc writeAnalysisStatus {status analyzeCode message} {");
            tcl.Add("  set cleanMessage [string map [list \"\\n\" \" \" \"\\r\" \" \" \"=\" \":\"] $message];");
            tcl.Add("  set statusFile [open \"analysis_status.txt\" \"w\"];");
            tcl.Add("  puts $statusFile \"schema_version=1\";");
            tcl.Add("  puts $statusFile \"status=$status\";");
            tcl.Add("  puts $statusFile \"analyze_return_code=$analyzeCode\";");
            tcl.Add("  puts $statusFile \"message=$cleanMessage\";");
            tcl.Add("  close $statusFile;");
            tcl.Add("}");
            tcl.Add("writeAnalysisStatus running -999 \"analysis not started\";");
            tcl.Add("");

            tcl.Add("# --- 分析设置 ---");
            tcl.Add("constraints Transformation;");
            tcl.Add("numberer RCM;");
            tcl.Add("system UmfPack;");
            tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "test NormDispIncr {0:R} {1} 0;", options.ConvergenceTolerance, options.MaxIterations));
            tcl.Add("algorithm Newton;");
            tcl.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "integrator LoadControl {0:R};", 1.0 / options.StaticSteps));
            tcl.Add("analysis Static;");
            tcl.Add("puts \"EASYBIM_PROGRESS|66|STABILITY|probe\";");
            tcl.Add("# --- G1-S 初始刚度稳定性检查（静力分析前）---");
            tcl.Add("if {[catch {set stabilityLambda [eigen 1]} stabilityError]} {");
            tcl.Add("  writeAnalysisStatus stability_failed -20 $stabilityError;");
            tcl.Add("  puts stderr \"EASYBIM_G1_STABILITY_FAILED: eigen probe error: $stabilityError\";");
            tcl.Add("  wipe;");
            tcl.Add("  exit 12;");
            tcl.Add("}");
            tcl.Add("set stabilityFirst [lindex $stabilityLambda 0];");
            tcl.Add("if {![string is double -strict $stabilityFirst] || $stabilityFirst <= 1.0e-10} {");
            tcl.Add("  writeAnalysisStatus stability_failed -21 \"initial stiffness has a rigid-body or near-zero mode\";");
            tcl.Add("  puts stderr \"EASYBIM_G1_STABILITY_FAILED: first eigenvalue=$stabilityFirst\";");
            tcl.Add("  wipe;");
            tcl.Add("  exit 12;");
            tcl.Add("}");
            tcl.Add("puts \"G1-S stability probe: first eigenvalue=$stabilityFirst\";");
            tcl.Add("puts \"EASYBIM_PROGRESS|72|STATIC|solve\";");
            tcl.Add(string.Format("set ok [analyze {0}];", options.StaticSteps));
            tcl.Add("if {$ok != 0} {");
            tcl.Add("  writeAnalysisStatus static_failed $ok \"static analysis failed\";");
            tcl.Add("  puts stderr \"EASYBIM_G1_ANALYSIS_FAILED: analyze returned $ok\";");
            tcl.Add("  wipe;");
            tcl.Add("  exit 10;");
            tcl.Add("}");
            tcl.Add("");

            tcl.Add(string.Format("# --- 模态分析 ({0}阶) ---", options.ModeCount));
            tcl.Add("puts \"EASYBIM_PROGRESS|84|MODAL|eigen\";");
            tcl.Add("if {[catch {");
            tcl.Add(string.Format("  set lambda [eigen {0}];", options.ModeCount));
            tcl.Add(string.Format("  if {{[llength $lambda] != {0}}} {{ error \"eigen did not return {0} values\"; }}", options.ModeCount));
            tcl.Add("  set pi 3.14159265359;");
            tcl.Add(string.Format("  for {{set i 0}} {{$i < {0}}} {{incr i}} {{", options.ModeCount));
            tcl.Add("    set lambdaI [lindex $lambda $i];");
            tcl.Add("    if {![string is double -strict $lambdaI] || $lambdaI <= 0.0} { error \"invalid eigenvalue at mode [expr $i+1]: $lambdaI\"; }");
            tcl.Add("    set omega [expr sqrt($lambdaI)];");
            tcl.Add("    set T [expr 2.0*$pi/$omega];");
            tcl.Add("    set f [expr 1.0/$T];");
            tcl.Add("    puts \"Mode [expr $i+1]: T=$T s  f=$f Hz\";");
            tcl.Add("  }");
            tcl.Add("  remove recorders;");
            tcl.Add(string.Format("  for {{set i 1}} {{$i <= {0}}} {{incr i}} {{", options.ModeCount));
            tcl.Add(string.Format("    recorder Node -file eigen_mode$i.txt -nodeRange 1 {0} -dof 1 2 3 \"eigen $i\";", totalNodes));
            tcl.Add("  }");
            tcl.Add("  record;");
            tcl.Add("  modalProperties -print;");
            tcl.Add("} modalError]} {");
            tcl.Add("  writeAnalysisStatus modal_failed $ok $modalError;");
            tcl.Add("  puts stderr \"EASYBIM_G1_MODAL_FAILED: $modalError\";");
            tcl.Add("  wipe;");
            tcl.Add("  exit 11;");
            tcl.Add("}");
            tcl.Add("");

            tcl.Add("puts \"EASYBIM_PROGRESS|91|OUTPUT|write\";");
            tcl.Add("writeAnalysisStatus passed $ok \"static and modal analysis passed\";");
            tcl.Add("puts \"EASYBIM_ANALYSIS_COMPLETED\";");
            tcl.Add("wipe;");
            tcl.Add("exit 0;");
        }
    }

    // ================================================================
    // 结构计算结果数据（传递给WPF窗口展示）
    // ================================================================
    public class StructuralResultData
    {
        // 状态
        public bool Success;
        public string ErrorInfo = "";
        public string ExePath = "";
        public string RunDirectory = "";
        public string ManifestPath = "";
        public string GateIssueCode = "";
        public int ProcessExitCode = int.MinValue;
        public int AnalyzeReturnCode = int.MinValue;
        public int RequestedModeCount = 20;
        public int StaticSteps = 10;
        public int TimeoutSeconds = 180;
        public string SeismicDirection = "X";

        // 模型概要
        public int WallCount, SlabCount;
        public int LPlateInput, CoverPlateInput, SlabPlateInput, StraightPlateInput, LShapedPlateInput;
        public int LPlateSprings, CoverPlateSprings, SlabPlateSprings, StraightPlateSprings, LShapedPlateSprings;
        public int TotalNodes, TotalElements, BoltSpringCount;
        public int SkippedL, SkippedCover, SkippedS, SkippedSt, SkippedLs;
        public int BaseNodeCount;

        // 位移
        public double MaxDisp, MaxDispX, MaxDispY, MaxDispZ;
        public int MaxDispNode;
        public double MaxHorizDisp;
        public double DriftRatio;
        public double DriftLimit = 1.0 / 1200.0;
        public double MinShearWeightRatio = 0.032;
        public double MaxWallHeight = 3000;
        public bool DriftOK;

        // 每层位移
        public List<global::System.Tuple<double, double, double>> FloorDrifts = new List<global::System.Tuple<double, double, double>>();

        // 基底反力
        public double SumFx, SumFy, SumFz;
        public double BaseShear;

        // 抗震参数
        public int SeismicGrade = 3;
        public double AlphaMax = 0.08;
        public double TotalGravity;
        public double SeismicForce;
        public double StiffnessEta;

        // 模态
        public int NumModes = 0;
        public double[] Periods = new double[0];
        public double[] Freqs = new double[0];
        public string[] ModeTypes = new string[0];      // "X向平动"/"Y向平动"/"扭转"
        public double[] ModePMR_X = new double[0];       // X向参与质量比
        public double[] ModePMR_Y = new double[0];
        public double[] ModePMR_RZ = new double[0];
        public double[] ModeSpatialParticipation = new double[0]; // 壳节点振型空间参与率；过低表示局部振型
        public double CumulativeModePMR_X;
        public double CumulativeModePMR_Y;
        public bool ModalMassCoverageOK;
        public string ModalQualityAuditPath = "";
        public double PeriodRatio;                       // 扭转周期比 Tt/T1
        public bool PeriodRatioOK;
        public List<double[]> ModeVectors = new List<double[]>(); // 各阶振型(dx,dy,dz)

        // 连接验算
        public double SpringMaxUtilL;     // L板最大利用率
        public double SpringMaxUtilS;     // 平钢板最大利用率
        public double SpringMaxUtilSt;    // 直钢板最大利用率
        public int SpringOverstressCount; // 超限弹簧数

        // 综合判定
        public bool DriftCheckOK;         // 位移角
        public bool PeriodCheckOK;        // 周期比
        public bool ShearWeightOK;        // 剪重比
        public string OverallVerdict = ""; // 综合结论

        // 配筋反馈
        public double WallVertRebarUtil;   // 墙竖向筋利用率
        public double WallHorizRebarUtil;  // 墙水平筋利用率
        public string RebarSuggestion = "";

        // 建筑几何 (用于振型可视化)
        public List<double[]> WallGeom = new List<double[]>(); // 每片墙: [x1,y1, x2,y2, zBot, zTop, nx, ny, hT, extS, extE]
        public List<string> WallUids = new List<string>();       // 与 WallGeom 同序
        public List<int[]> WallNodes = new List<int[]>();     // 每片墙: [nBotS,nBotE,nTopE,nTopS] 对应节点ID
        public List<double[]> SlabGeom = new List<double[]>(); // 每块楼板: [x1,y1, x2,y2, x3,y3, x4,y4, z]
        public List<int[]> SlabNodes = new List<int[]>();      // 每块楼板: [n1,n2,n3,n4] 对应节点ID
        public List<int[]> WallShellCells = new List<int[]>(); // 实际墙壳单元四节点，洞口区域无单元
        public List<int[]> SlabShellCells = new List<int[]>(); // 实际楼板壳单元四节点
        public Dictionary<int, double[]> VisualNodePositions = new Dictionary<int, double[]>();

        // 文件
        public string TclPath = "", LogPath = "", Html3DPath = "", AnalysisModelHtmlPath = "";
        public string ConnectionAuditPath = "";
        public string ElementResultMapPath = "", DemandEnvelopePath = "";
        public string SectionForceEnvelopePath = "";
        public int DemandEnvelopeComponentCount;

        // 分析模型演示
        public List<double[]> SpringGeom = new List<double[]>(); // [x,y,z,type,halfGap, ax1..az3] 14值
        public List<double[]> HoleData = new List<double[]>();   // [wallIdx, t0, t1, zBot, zTop]
        public List<StructuralConnectionAuditIssue> ConnectionAuditIssues = new List<StructuralConnectionAuditIssue>();
    }

    // ================================================================
    // 命令 11: 仅导出 .tcl
    // ================================================================
    [CommandType("Complex", "11. 导出OpenSEES模型")]
    public class Cmd_11_OpenSeesExport : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            try
            {
                var exporter = new OpenSeesExporter(commandData.Document);
                string path = exporter.Export();
                if (string.IsNullOrEmpty(path))
                    commandData.UI.ShowMessageDialog("未找到墙板或楼板图元。");
                else
                    commandData.UI.ShowMessageDialog(string.Format(
                        "OpenSEES 模型已导出:\n{0}\n\n节点: {1}  单元: {2}\n墙板: {3}  楼板: {4}\nL板: {5}  平钢板: {6}",
                        path, exporter.NodeCount, exporter.ElementCount,
                        exporter.WallCount, exporter.SlabCount,
                        exporter.LPlateCount, exporter.SlabPlateCount));
            }
            catch (Exception ex) { commandData.UI.ShowMessageDialog("导出失败: " + ex.Message); }
            return Result.Succeeded;
        }
    }

    // ================================================================
    // 命令 12: 参数确认→导出→求解→显示结果
    // ================================================================
    internal class Cmd_12_StructuralAnalysis
    {
        public Result Execute(ExternalCommandData commandData)
        {
            StructuralAnalysisProgressHost progress = null;
            string workDir = null;
            try
            {
                // 0. 只打开设置窗口，不创建运行目录、不导出、不求解。
                StructuralAnalysisOptions options = null;
                bool confirmed = false;
                string detectedSolverPath = FindOpenSees();
                commandData.UI.RunInMainThread(() =>
                {
                    var setupWindow = new StructuralAnalysisSetupWindow(
                        StructuralAnalysisOptions.CreateDefault(detectedSolverPath));
                    if (System.Windows.Application.Current != null)
                        setupWindow.Owner = System.Windows.Application.Current.MainWindow;
                    commandData.UI.ShowWindow(setupWindow, true);
                    confirmed = setupWindow.IsConfirmed;
                    if (confirmed) options = setupWindow.Options;
                });
                if (!confirmed || options == null) return Result.Cancelled;

                progress = new StructuralAnalysisProgressHost();
                progress.Report(2, "准备结构计算", "参数已确认，正在创建本次独立分析运行目录……");

                // 1. 用户确认后才创建 AnalysisRun 并导出
                DateTime runStartedUtc = DateTime.UtcNow;
                workDir = OpenSeesRunGate.CreateRunDirectory();
                var exporter = new OpenSeesExporter(commandData.Document, options, progress.Report);
                string tclPath = exporter.Export(Path.Combine(workDir, "EasyBIM_Model.tcl"));
                if (string.IsNullOrEmpty(tclPath))
                {
                    commandData.UI.ShowMessageDialog("未找到墙板或楼板图元。");
                    return Result.Succeeded;
                }

                int effectiveTimeoutSeconds = options.ResolveEffectiveTimeoutSeconds(exporter.NodeCount, exporter.ElementCount);
                var data = new StructuralResultData
                {
                    TclPath = tclPath,
                    LogPath = Path.Combine(workDir, "opensees_log.txt"),
                    RunDirectory = workDir,
                    WallCount = exporter.WallCount,
                    SlabCount = exporter.SlabCount,
                    LPlateInput = exporter.LPlateCount,
                    CoverPlateInput = exporter.CoverPlateCount,
                    SlabPlateInput = exporter.SlabPlateCount,
                    StraightPlateInput = exporter.StraightPlateCount,
                    LShapedPlateInput = exporter.LShapedPlateCount,
                    TotalNodes = exporter.NodeCount,
                    TotalElements = exporter.ElementCount,
                    BoltSpringCount = exporter.BoltSpringCount,
                    SkippedL = exporter.SkippedL,
                    SkippedCover = exporter.SkippedCover,
                    SkippedS = exporter.SkippedS,
                    SkippedSt = exporter.SkippedSt,
                    SkippedLs = exporter.SkippedLs,
                    LPlateSprings = exporter.LPlateCount - exporter.SkippedL,
                    CoverPlateSprings = exporter.CoverPlateCount - exporter.SkippedCover,
                    SlabPlateSprings = exporter.SlabPlateCount - exporter.SkippedS,
                    StraightPlateSprings = exporter.StraightPlateCount - exporter.SkippedSt,
                    LShapedPlateSprings = exporter.LShapedPlateCount - exporter.SkippedLs,
                    BaseNodeCount = exporter.BaseNodeCount,
                    MaxWallHeight = exporter.MaxWallHeight,
                    StiffnessEta = exporter.AvgStiffnessEta,
                    RequestedModeCount = options.ModeCount,
                    StaticSteps = options.StaticSteps,
                    TimeoutSeconds = effectiveTimeoutSeconds,
                    ConnectionAuditPath = exporter.ConnectionAuditPath,
                    SeismicDirection = options.SeismicDirection,
                    DriftLimit = 1.0 / options.DriftLimitDenominator,
                    MinShearWeightRatio = options.MinShearWeightRatio
                };
                data.ElementResultMapPath = exporter.ElementResultMapPath;
                // 传墙几何+节点映射 (用于振型可视化)
                for (int i = 0; i < exporter.WallGeomData.Count; i++)
                {
                    var w = exporter.WallGeomData[i];
                    data.WallGeom.Add(new[] { w[0], w[1], w[2], w[3], w[4], w[5], w[6], w[7], w[8], w[9], w[10] });
                    data.WallUids.Add(i < exporter.WallUidData.Count ? exporter.WallUidData[i] : "");
                }
                if (exporter.LastConnectionAuditResult != null)
                    foreach (var issue in exporter.LastConnectionAuditResult.Issues)
                        data.ConnectionAuditIssues.Add(issue);
                foreach (var wn in exporter.WallVisualNodeData)
                    data.WallNodes.Add(new[] { wn[0], wn[1], wn[2], wn[3] });
                foreach (var sg in exporter.SlabGeomData)
                    data.SlabGeom.Add(new[] { sg[0], sg[1], sg[2], sg[3], sg[4], sg[5], sg[6], sg[7], sg[8] });
                foreach (var sn in exporter.SlabVisualNodeData)
                    data.SlabNodes.Add(new[] { sn[0], sn[1], sn[2], sn[3] });
                foreach (var cell in exporter.WallShellVisualCells)
                    data.WallShellCells.Add(new[] { cell[0], cell[1], cell[2], cell[3] });
                foreach (var cell in exporter.SlabShellVisualCells)
                    data.SlabShellCells.Add(new[] { cell[0], cell[1], cell[2], cell[3] });
                foreach (int node in data.WallShellCells.SelectMany(c => c).Concat(data.SlabShellCells.SelectMany(c => c)).Distinct())
                {
                    double[] position;
                    if (!exporter.NodePositions.TryGetValue(node, out position))
                        throw new InvalidDataException("振型壳网格节点缺少坐标：" + node);
                    data.VisualNodePositions[node] = new[] { position[0], position[1], position[2] };
                }
                foreach (var sp in exporter.SpringGeomData)
                    data.SpringGeom.Add(new[] { sp[0], sp[1], sp[2], sp[3], sp[4], sp[5], sp[6], sp[7], sp[8], sp[9], sp[10], sp[11], sp[12], sp[13] });
                foreach (var h in exporter.HoleData)
                    data.HoleData.Add(new[] { h[0], h[1], h[2], h[3], h[4] });

                // 生成分析模型3D演示 (不依赖求解结果)
                progress.Report(61, "生成分析模型预览", "正在整理墙板、楼板、洞口和连接弹簧的三维展示数据……");
                GenerateAnalysisModelViewer(workDir, data);
                data.AnalysisModelHtmlPath = Path.Combine(workDir, "analysis_model_3d.html");

                // G0-CW/G0-C失败时仍保留分析模型3D与红黄问题标记，但绝不启动OpenSees。
                if (!exporter.LastG0CSolverReady)
                {
                    data.Success = false;
                    data.GateIssueCode = "G0C_PRE_SOLVE_AUDIT_FAILED";
                    data.ErrorInfo = string.Format("求解前连接与墙肢拓扑审计未通过，已阻止OpenSees。错误{0}项、警告{1}项。\n审计文件：{2}",
                        exporter.LastConnectionAuditResult == null ? 0 : exporter.LastConnectionAuditResult.ErrorCount,
                        exporter.LastConnectionAuditResult == null ? 0 : exporter.LastConnectionAuditResult.WarningCount,
                        exporter.ConnectionAuditPath);
                    var topologyFailure = new OpenSeesRunValidation
                    {
                        Passed = false,
                        IssueCode = data.GateIssueCode,
                        ErrorInfo = data.ErrorInfo,
                        ProcessExitCode = int.MinValue,
                        SolverStatus = "not_started"
                    };
                    data.ManifestPath = OpenSeesRunGate.WriteManifest(
                        workDir, options.SolverPath, tclPath, runStartedUtc, DateTime.UtcNow, topologyFailure);
                    progress.Report(100, "求解前审计未通过", "OpenSees未启动；请在分析模型3D中查看红色墙肢和问题点。 ");
                    progress.Close(); progress = null;
                    commandData.UI.RunInMainThread(() => { new StructuralAnalysisWindow(data).Show(); });
                    return Result.Succeeded;
                }

                // 2. 找 OpenSEES
                string exe = options.SolverPath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    data.Success = false;
                    data.GateIssueCode = "G1_SOLVER_NOT_FOUND";
                    data.ErrorInfo = "未找到 OpenSees.exe。\n请安装 OpenSEES 或将其路径加入系统 PATH。";
                    var missingSolver = new OpenSeesRunValidation
                    {
                        Passed = false,
                        IssueCode = data.GateIssueCode,
                        ErrorInfo = data.ErrorInfo,
                        ProcessExitCode = int.MinValue
                    };
                    data.ManifestPath = OpenSeesRunGate.WriteManifest(
                        workDir, "", tclPath, runStartedUtc, DateTime.UtcNow, missingSolver);
                    progress.Report(100, "计算未启动", "OpenSees.exe 路径无效，请返回参数设置重新选择。 ");
                    progress.Close(); progress = null;
                    commandData.UI.RunInMainThread(() => { new StructuralAnalysisWindow(data).Show(); });
                    return Result.Succeeded;
                }
                data.ExePath = exe;
                progress.Report(64, "启动 OpenSees", string.Format(
                    "模型拓扑校验通过；本模型最长等待 {0} 秒（用户设置最短 {1} 秒）。",
                    effectiveTimeoutSeconds, options.TimeoutSeconds));

                // 3. 运行
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "\"" + tclPath + "\"",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = new System.Text.UTF8Encoding(false),
                    StandardErrorEncoding = new System.Text.UTF8Encoding(false),
                    CreateNoWindow = true
                };

                var outputFull = new System.Text.StringBuilder();
                object outputLock = new object();
                int processExitCode = int.MinValue;
                bool timedOut = false;
                using (var proc = new Process { StartInfo = psi })
                {
                    proc.OutputDataReceived += (s, e) => { if (e.Data != null) { lock (outputLock) outputFull.AppendLine(e.Data); ReportSolverProgress(e.Data, progress); } };
                    proc.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (outputLock) outputFull.AppendLine(e.Data); ReportSolverProgress(e.Data, progress); } };
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(effectiveTimeoutSeconds * 1000))
                    {
                        timedOut = true;
                        proc.Kill();
                        proc.WaitForExit();
                    }
                    else proc.WaitForExit(); // 等待异步 stdout/stderr 回调排空
                    processExitCode = proc.ExitCode;
                }
                File.WriteAllText(data.LogPath, outputFull.ToString(), new System.Text.UTF8Encoding(false));
                data.ProcessExitCode = processExitCode;
                progress.Report(93, "校验求解输出", "OpenSees 已结束，正在执行 G1 状态、行列数和结果完整性校验……");

                OpenSeesRunValidation validation;
                if (timedOut)
                {
                    string timeoutStage = ResolveLastSolverStage(outputFull.ToString());
                    string timeoutMessage = string.Format(
                        "{0}阶段超过本模型自适应时限 {1} 秒，已终止。建议先用 6 阶模态完成初算；研究计算再提高阶数。",
                        timeoutStage, effectiveTimeoutSeconds);
                    File.WriteAllText(Path.Combine(workDir, OpenSeesRunGate.StatusFileName),
                        "schema_version=1\nstatus=timeout\nanalyze_return_code=-998\nmessage=" + timeoutMessage.Replace("\n", " ") + "\n",
                        new System.Text.UTF8Encoding(false));
                    validation = new OpenSeesRunValidation
                    {
                        Passed = false,
                        IssueCode = "G1_TIMEOUT",
                        ErrorInfo = timeoutMessage,
                        ProcessExitCode = processExitCode,
                        AnalyzeReturnCode = -998,
                        SolverStatus = "timeout"
                    };
                }
                else
                {
                    validation = OpenSeesRunGate.Validate(
                        workDir,
                        processExitCode,
                        exporter.NodeCount,
                        exporter.BaseNodeCount,
                        exporter.BoltSpringCount,
                        options.StaticSteps,
                        options.ModeCount,
                        exporter.GetElementResponseExpectations());
                }

                data.Success = validation.Passed;
                data.GateIssueCode = validation.IssueCode;
                data.ErrorInfo = validation.ErrorInfo;
                data.AnalyzeReturnCode = validation.AnalyzeReturnCode;

                // 只有 G1 硬门通过后，才允许解析、展示和后续配筋。
                if (data.Success)
                {
                    try
                    {
                        progress.Report(96, "整理结构响应", "正在汇总构件包络、连接弹簧内力及控制工况……");
                        ParseResults(workDir, exporter, data);
                        progress.Report(98, "生成结果展示", "正在生成模态与整体结构三维结果页面……");
                        Generate3DViewer(workDir, data);
                        data.Html3DPath = Path.Combine(workDir, "mode_shape_3d.html");
                    }
                    catch (InvalidDataException ex)
                    {
                        data.Success = false;
                        data.GateIssueCode = "G1_OUTPUT_PARSE_FAILED";
                        data.ErrorInfo = ex.Message;
                        validation.Passed = false;
                        validation.IssueCode = data.GateIssueCode;
                        validation.ErrorInfo = data.ErrorInfo;
                    }
                }

                // 5. 提取 stderr 中的诊断行，但不覆盖机器可读失败原因。
                if (!data.Success)
                {
                    var errLines = new List<string>();
                    foreach (var line in outputFull.ToString().Split('\n'))
                    {
                        string t = line.Trim();
                        if (t.Contains("WARNING") || t.Contains("failed") || t.Contains("ERROR") || t.Contains("singular"))
                            errLines.Add(t);
                    }
                    if (errLines.Count > 0)
                        data.ErrorInfo = data.ErrorInfo + "\n" + string.Join("\n", errLines.Take(5));
                    else if (string.IsNullOrEmpty(data.ErrorInfo))
                        data.ErrorInfo = "求解器未通过 G1 结果真实性校验。";
                }

                validation.Passed = data.Success;
                validation.IssueCode = data.GateIssueCode;
                validation.ErrorInfo = data.ErrorInfo;
                data.ManifestPath = OpenSeesRunGate.WriteManifest(
                    workDir, exe, tclPath, runStartedUtc, DateTime.UtcNow, validation);

                // 6. 弹出 WPF 窗口
                progress.Report(100, data.Success ? "结构计算完成" : "结构计算结束",
                    data.Success ? "所有求解和结果真实性校验均已完成。" : "计算已结束，请在结果窗口查看失败阶段和日志。 ");
                progress.Close(); progress = null;
                commandData.UI.RunInMainThread(() => { new StructuralAnalysisWindow(data).Show(); });
            }
            catch (Exception ex)
            {
                string issueCode = ex is OutOfMemoryException ? "G0M_OUT_OF_MEMORY" :
                    (ex is NullReferenceException ? "G0M_NULL_REFERENCE" : "G0M_EXPORT_EXCEPTION");
                if (!string.IsNullOrWhiteSpace(workDir))
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(workDir, "analysis_exception.log"),
                            DateTime.UtcNow.ToString("O") + Environment.NewLine + issueCode + Environment.NewLine + ex,
                            new System.Text.UTF8Encoding(false));
                    }
                    catch { }
                }
                string userMessage = issueCode + "：" + ex.Message;
                if (!string.IsNullOrWhiteSpace(workDir)) userMessage += "\n诊断目录：" + workDir;
                if (progress != null) { progress.Report(100, "结构计算异常", userMessage); progress.Close(); progress = null; }
                commandData.UI.ShowMessageDialog("计算异常: " + userMessage);
            }
            finally
            {
                if (progress != null) progress.Close();
            }
            return Result.Succeeded;
        }

        private static void ReportSolverProgress(string line, StructuralAnalysisProgressHost progress)
        {
            if (progress == null || string.IsNullOrWhiteSpace(line) || !line.StartsWith("EASYBIM_PROGRESS|", StringComparison.Ordinal)) return;
            string[] parts = line.Split(new[] { '|' }, 4);
            int percent;
            if (parts.Length != 4 || !int.TryParse(parts[1], out percent)) return;
            string stage, detail;
            switch (parts[2])
            {
                case "STABILITY":
                    stage = "初始刚度检查";
                    detail = "正在检查刚体模态和近零刚度自由度……";
                    break;
                case "STATIC":
                    stage = "静力分析";
                    detail = "初始刚度有效，正在执行分步静力求解……";
                    break;
                case "MODAL":
                    stage = "模态分析";
                    detail = "静力分析通过，正在提取结构振型与周期……";
                    break;
                case "OUTPUT":
                    stage = "写出求解结果";
                    detail = "正在保存位移、反力、弹簧力和模态文件……";
                    break;
                default:
                    stage = "OpenSees 求解";
                    detail = "求解器正在处理当前分析阶段……";
                    break;
            }
            progress.Report(percent, stage, detail);
        }

        private static string ResolveLastSolverStage(string output)
        {
            if (string.IsNullOrEmpty(output)) return "OpenSees 求解";
            if (output.LastIndexOf("EASYBIM_PROGRESS|91|OUTPUT|", StringComparison.Ordinal) >= 0) return "结果写出";
            if (output.LastIndexOf("EASYBIM_PROGRESS|84|MODAL|", StringComparison.Ordinal) >= 0) return "模态分析";
            if (output.LastIndexOf("EASYBIM_PROGRESS|72|STATIC|", StringComparison.Ordinal) >= 0) return "静力分析";
            if (output.LastIndexOf("EASYBIM_PROGRESS|66|STABILITY|", StringComparison.Ordinal) >= 0) return "初始刚度检查";
            return "OpenSees 求解";
        }

        private static string FindOpenSees()
        {
            string[] paths = {
                @"F:\opensees\tcleditor\bin\OpenSees.exe",
                @"F:\opensees\OpenSees.exe",
                @"F:\opensees\bin\OpenSees.exe",
                @"F:\OpenSees\OpenSees.exe",
                @"C:\OpenSEES\bin\OpenSees.exe",
                @"C:\OpenSees\bin\OpenSees.exe",
            };
            foreach (var p in paths) if (File.Exists(p)) return p;
            try
            {
                var psi = new ProcessStartInfo { FileName = "where", Arguments = "OpenSees.exe", UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                using (var proc = Process.Start(psi))
                {
                    string r = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(3000);
                    if (!string.IsNullOrEmpty(r)) return r.Split('\n')[0].Trim();
                }
            }
            catch { }
            return null;
        }

        private static void ParseResults(string dir, OpenSeesExporter exporter, StructuralResultData data)
        {
            string dispFile = Path.Combine(dir, "displacement.txt");
            string reactFile = Path.Combine(dir, "baseReaction.txt");

            if (!File.Exists(dispFile)) { data.Success = false; data.ErrorInfo = "未找到位移文件。"; return; }

            var allLines = File.ReadAllLines(dispFile);
            if (allLines.Length == 0) { data.Success = false; data.ErrorInfo = "位移文件为空。"; return; }

            // 解析最后一步
            var p = allLines[allLines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            exporter.NodeDisps.Clear();

            for (int i = 0; i + 2 < p.Length; i += 3)
            {
                int nodeId = i / 3 + 1;
                double dx = OpenSeesRunGate.ParseFiniteInvariant(p[i], "displacement.txt");
                double dy = OpenSeesRunGate.ParseFiniteInvariant(p[i + 1], "displacement.txt");
                double dz = OpenSeesRunGate.ParseFiniteInvariant(p[i + 2], "displacement.txt");
                exporter.NodeDisps[nodeId] = new[] { dx, dy, dz };
            }

            // 全局最大
            data.MaxDisp = 0; data.MaxDispNode = 0;
            foreach (var kvp in exporter.NodeDisps)
            {
                double d = Math.Sqrt(kvp.Value[0] * kvp.Value[0] + kvp.Value[1] * kvp.Value[1] + kvp.Value[2] * kvp.Value[2]);
                if (d > data.MaxDisp) { data.MaxDisp = d; data.MaxDispNode = kvp.Key;
                    data.MaxDispX = kvp.Value[0]; data.MaxDispY = kvp.Value[1]; data.MaxDispZ = kvp.Value[2]; }
            }
            data.MaxHorizDisp = exporter.NodeDisps.Values
                .Select(v => Math.Sqrt(v[0] * v[0] + v[1] * v[1])).DefaultIfEmpty(0.0).Max();
            data.MaxWallHeight = exporter.MaxWallHeight > 100 ? exporter.MaxWallHeight : 3000;
            data.DriftRatio = 0.0;
            data.FloorDrifts.Clear();
            // 层间位移角必须使用同一墙板上下边对应网格节点的方向相对侧移，
            // 不能用全楼最大绝对位移直接除以一片墙高。
            foreach (double[] story in exporter.GetWallStoryDriftEnvelopes(data.SeismicDirection))
            {
                double zTop = story[1], relativeDisp = story[2], height = story[3], ratio = story[4];
                data.FloorDrifts.Add(new global::System.Tuple<double, double, double>(
                    zTop, relativeDisp, relativeDisp > 1.0e-9 ? height / relativeDisp : 0.0));
                if (ratio > data.DriftRatio) data.DriftRatio = ratio;
            }
            data.DriftOK = data.FloorDrifts.Count > 0 && data.DriftRatio <= data.DriftLimit;

            // 基底反力
            if (File.Exists(reactFile))
            {
                var rlines = File.ReadAllLines(reactFile);
                if (rlines.Length > 0)
                {
                    var rp = rlines[rlines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    data.SumFx = 0; data.SumFy = 0; data.SumFz = 0;
                    for (int i = 0; i + 2 < rp.Length; i += 3)
                    {
                        double fx = OpenSeesRunGate.ParseFiniteInvariant(rp[i], "baseReaction.txt");
                        double fy = OpenSeesRunGate.ParseFiniteInvariant(rp[i + 1], "baseReaction.txt");
                        double fz = OpenSeesRunGate.ParseFiniteInvariant(rp[i + 2], "baseReaction.txt");
                        data.SumFx += fx; data.SumFy += fy; data.SumFz += fz;
                    }
                    data.BaseShear = Math.Sqrt(data.SumFx * data.SumFx + data.SumFy * data.SumFy);
                }
            }

            // 抗震参数 (从TCL注释提取)
            if (File.Exists(data.TclPath))
            {
                var tclLines = File.ReadAllLines(data.TclPath);
                foreach (var line in tclLines)
                {
                    if (line.Contains("F_Ek="))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(line, @"F_Ek=(\d+)N.*α_max=([\d.]+).*抗震等级=(\d+)");
                        if (m.Success)
                        {
                            data.SeismicForce = OpenSeesRunGate.ParseFiniteInvariant(m.Groups[1].Value, "Tcl F_Ek");
                            data.AlphaMax = OpenSeesRunGate.ParseFiniteInvariant(m.Groups[2].Value, "Tcl alpha_max");
                            int grade;
                            if (!int.TryParse(m.Groups[3].Value, System.Globalization.NumberStyles.Integer,
                                System.Globalization.CultureInfo.InvariantCulture, out grade))
                                throw new InvalidDataException("Tcl 抗震等级不是有效整数: " + m.Groups[3].Value);
                            data.SeismicGrade = grade;
                        }
                    }
                    if (line.Contains("G_eq") || line.Contains("totalGravity"))
                    {
                        // 从重力荷载求和
                    }
                }
                // 从基底反力估算总重
                if (data.TotalGravity < 100) data.TotalGravity = data.SumFz;
            }

            // === 模态分析 ===
            ParseModalResults(dir, data);
            WriteModalQualityAudit(dir, data);

            // === 弹簧内力 ===
            ParseSpringForces(dir, exporter, data);

            // === 构件级壳单元全局节点广义力包络（响应层，不等同于正式配筋需求） ===
            StructuralDemandEnvelopePackage demandPackage = StructuralDemandEnvelopeBuilder.Build(dir, exporter.ElementResultMap);
            if (exporter.LastG0Result != null)
            {
                demandPackage.SchemeId = exporter.LastG0Result.EffectiveSchemeId;
                demandPackage.StructuralPayloadSha256 = exporter.LastG0Result.PayloadSha256;
            }
            data.DemandEnvelopePath = Path.Combine(dir, "component_demand_envelopes.json");
            File.WriteAllText(data.DemandEnvelopePath, JsonConvert.SerializeObject(demandPackage, Formatting.Indented));
            data.DemandEnvelopeComponentCount = demandPackage.Components.Count;

            // === G2 壳截面广义力：Nx, Ny, Nxy, Mx, My, Mxy, Qx, Qy ===
            StructuralSectionForceEnvelopePackage sectionPackage = StructuralSectionForceEnvelopeBuilder.Build(dir, exporter.ElementResultMap);
            if (exporter.LastG0Result != null)
            {
                sectionPackage.SchemeId = exporter.LastG0Result.EffectiveSchemeId;
                sectionPackage.StructuralPayloadSha256 = exporter.LastG0Result.PayloadSha256;
            }
            data.SectionForceEnvelopePath = Path.Combine(dir, "component_section_force_envelopes.json");
            File.WriteAllText(data.SectionForceEnvelopePath, JsonConvert.SerializeObject(sectionPackage, Formatting.Indented));

            // === 综合判定 ===
            data.DriftCheckOK = data.DriftOK;
            data.PeriodCheckOK = data.PeriodRatioOK && data.ModalMassCoverageOK;
            data.ShearWeightOK = data.BaseShear / Math.Max(data.SumFz, 1) > data.MinShearWeightRatio;
            int okCount = (data.DriftCheckOK ? 1 : 0) + (data.PeriodCheckOK ? 1 : 0) + (data.ShearWeightOK ? 1 : 0);
            data.OverallVerdict = okCount == 3 ? "满足规范要求" : string.Format("{0}/3项通过", okCount);

            // 尚未完成壳单元局部截面内力换算与规范组合前，禁止伪造“配筋合理”结论。
            data.WallVertRebarUtil = double.NaN;
            data.WallHorizRebarUtil = double.NaN;
            data.RebarSuggestion = string.Format(
                "已生成 {0} 个构件的 G2 壳截面力包络；待完成独立工况、荷载组合与规范验算后给出正式配筋。",
                data.DemandEnvelopeComponentCount);
        }

        private static void ParseModalResults(string dir, StructuralResultData data)
        {
            // 提取周期
            string logPath = Path.Combine(dir, "opensees_log.txt");
            if (!File.Exists(logPath)) return;
            var periods = new List<double>();
            foreach (var line in File.ReadAllLines(logPath))
            {
                if (line.StartsWith("Mode ") && line.Contains("T="))
                {
                    int idx = line.IndexOf("T=");
                    int end = line.IndexOf(" s", idx);
                    if (idx > 0 && end > idx)
                    {
                        double T = OpenSeesRunGate.ParseFiniteInvariant(
                            line.Substring(idx + 2, end - idx - 2), "opensees_log.txt modal period");
                        if (T <= 0) throw new InvalidDataException("模态周期必须大于 0。");
                        periods.Add(T);
                    }
                }
            }
            if (periods.Count != data.RequestedModeCount)
                throw new InvalidDataException(string.Format(
                    "opensees_log.txt 应包含 {0} 个有效模态周期，实际为 {1}。",
                    data.RequestedModeCount, periods.Count));
            data.NumModes = periods.Count;
            data.Periods = periods.ToArray();
            data.Freqs = periods.Select(t => 1.0 / Math.Max(t, 0.001)).ToArray();
            data.ModeTypes = new string[data.NumModes];
            data.ModePMR_X = new double[data.NumModes];
            data.ModePMR_Y = new double[data.NumModes];
            data.ModePMR_RZ = new double[data.NumModes];
            data.ModeSpatialParticipation = new double[data.NumModes];

            // 读取振型向量
            for (int m = 0; m < data.NumModes; m++)
            {
                string modeFile = Path.Combine(dir, string.Format("eigen_mode{0}.txt", m + 1));
                if (!File.Exists(modeFile)) continue;
                var vecLines = File.ReadAllLines(modeFile);
                if (vecLines.Length == 0) continue;
                var vals = vecLines[vecLines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var vec = new List<double>();
                for (int i = 0; i + 2 < vals.Length; i += 3)
                {
                    double dx = OpenSeesRunGate.ParseFiniteInvariant(vals[i], modeFile);
                    double dy = OpenSeesRunGate.ParseFiniteInvariant(vals[i + 1], modeFile);
                    double dz = OpenSeesRunGate.ParseFiniteInvariant(vals[i + 2], modeFile);
                    vec.Add(dx); vec.Add(dy); vec.Add(dz);
                }
                data.ModeVectors.Add(vec.ToArray());
            }

            // 从 OpenSees modalProperties -print 的第9节解析参与质量比(%)。
            double[] pmrX = new double[data.NumModes], pmrY = new double[data.NumModes], pmrRZ = new double[data.NumModes];
            bool[] hasModePMR = new bool[data.NumModes];
            bool inMassRatioTable = false;
            foreach (var line in File.ReadAllLines(logPath))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("* 9. MODAL PARTICIPATION MASS RATIOS (%)", StringComparison.Ordinal))
                {
                    inMassRatioTable = true;
                    continue;
                }
                if (inMassRatioTable && trimmed.StartsWith("* 10.", StringComparison.Ordinal)) break;
                if (!inMassRatioTable || trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal)) continue;

                string[] columns = trimmed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                int modeNumber;
                if (columns.Length < 7 || !int.TryParse(columns[0],
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out modeNumber))
                    continue;
                if (modeNumber < 1 || modeNumber > data.NumModes) continue;

                int modeIndex = modeNumber - 1;
                pmrX[modeIndex] = OpenSeesRunGate.ParseFiniteInvariant(columns[1], "modalProperties PMR-X") / 100.0;
                pmrY[modeIndex] = OpenSeesRunGate.ParseFiniteInvariant(columns[2], "modalProperties PMR-Y") / 100.0;
                pmrRZ[modeIndex] = OpenSeesRunGate.ParseFiniteInvariant(columns[6], "modalProperties PMR-RZ") / 100.0;
                hasModePMR[modeIndex] = true;
            }

            if (!hasModePMR.All(value => value))
            {
                for (int m = 0; m < data.NumModes; m++) data.ModeTypes[m] = "未分类";
                data.PeriodRatio = 0;
                data.PeriodRatioOK = false;
                return;
            }

            for (int m = 0; m < data.NumModes; m++)
            {
                data.ModePMR_X[m] = pmrX[m];
                data.ModePMR_Y[m] = pmrY[m];
                data.ModePMR_RZ[m] = pmrRZ[m];
            }
            data.CumulativeModePMR_X = data.ModePMR_X.Sum();
            data.CumulativeModePMR_Y = data.ModePMR_Y.Sum();
            data.ModalMassCoverageOK = data.CumulativeModePMR_X >= 0.90
                && data.CumulativeModePMR_Y >= 0.90;

            // 用壳网格振型幅值的逆参与率识别“少量节点热点”局部模态。
            // effectiveFraction=(sum q)^2/(N*sum q^2), q=ux^2+uy^2+uz^2。
            // 该指标不依赖振型归一化尺度；小于5%说明振动集中在极少数壳节点。
            var modalShellNodes = data.WallShellCells.SelectMany(c => c)
                .Concat(data.SlabShellCells.SelectMany(c => c)).Distinct().ToList();
            for (int m = 0; m < data.NumModes && m < data.ModeVectors.Count; m++)
            {
                double sumQ = 0.0, sumQ2 = 0.0;
                int validNodes = 0;
                foreach (int nodeId in modalShellNodes)
                {
                    int index = (nodeId - 1) * 3;
                    if (index < 0 || index + 2 >= data.ModeVectors[m].Length) continue;
                    double x = data.ModeVectors[m][index], y = data.ModeVectors[m][index + 1], z = data.ModeVectors[m][index + 2];
                    double q = x * x + y * y + z * z;
                    sumQ += q;
                    sumQ2 += q * q;
                    validNodes++;
                }
                data.ModeSpatialParticipation[m] = validNodes > 0 && sumQ2 > 0.0
                    ? sumQ * sumQ / (validNodes * sumQ2) : 0.0;
            }

            // 判断振型类型 (基于 OpenSees 参与质量比，不再使用常数回退值)
            for (int m = 0; m < data.NumModes; m++)
            {
                double rx = data.ModePMR_X[m], ry = data.ModePMR_Y[m], rz = data.ModePMR_RZ[m];
                if (data.ModeSpatialParticipation[m] < 0.05) data.ModeTypes[m] = "局部振型";
                else if (Math.Max(rz, Math.Max(rx, ry)) < 1e-12) data.ModeTypes[m] = "未分类";
                else if (rz > Math.Max(rx, ry) * 0.6) data.ModeTypes[m] = "扭转";
                else if (rx > ry) data.ModeTypes[m] = "X向平动";
                else data.ModeTypes[m] = "Y向平动";
            }

            // 周期比: 最大扭转周期 / 最大平动周期；任一类型缺失时不作通过判定。
            double maxTranslationPeriod = 0;
            double maxTorsionPeriod = 0;
            for (int m = 0; m < data.NumModes; m++)
            {
                if (data.ModeTypes[m] == "扭转")
                    maxTorsionPeriod = Math.Max(maxTorsionPeriod, data.Periods[m]);
                else if (data.ModeTypes[m] == "X向平动" || data.ModeTypes[m] == "Y向平动")
                    maxTranslationPeriod = Math.Max(maxTranslationPeriod, data.Periods[m]);
            }

            if (maxTranslationPeriod <= 0 || maxTorsionPeriod <= 0)
            {
                data.PeriodRatio = 0;
                data.PeriodRatioOK = false;
            }
            else
            {
                data.PeriodRatio = maxTorsionPeriod / maxTranslationPeriod;
                data.PeriodRatioOK = data.PeriodRatio < 0.9;
            }
        }

        private static void WriteModalQualityAudit(string dir, StructuralResultData data)
        {
            if (data == null || data.NumModes <= 0 || data.ModeVectors.Count == 0) return;
            string nodeMapPath = Path.Combine(dir, "opensees_node_map.json");
            if (!File.Exists(nodeMapPath)) return;

            JObject root = JObject.Parse(File.ReadAllText(nodeMapPath));
            JArray nodeArray = root["nodes"] as JArray;
            if (nodeArray == null) return;
            var nodeById = nodeArray.Children<JObject>()
                .Where(n => n["node_id"] != null)
                .ToDictionary(n => n.Value<int>("node_id"), n => n);
            List<int> shellNodes = data.WallShellCells.SelectMany(c => c)
                .Concat(data.SlabShellCells.SelectMany(c => c)).Distinct().OrderBy(n => n).ToList();
            var modes = new List<object>();

            int modeCount = Math.Min(data.NumModes, data.ModeVectors.Count);
            for (int mode = 0; mode < modeCount; mode++)
            {
                double[] vector = data.ModeVectors[mode];
                var energies = new List<global::System.Tuple<int, double>>(shellNodes.Count);
                var ownerEnergy = new Dictionary<string, double>(StringComparer.Ordinal);
                double totalEnergy = 0.0;
                foreach (int nodeId in shellNodes)
                {
                    int index = (nodeId - 1) * 3;
                    if (index < 0 || index + 2 >= vector.Length) continue;
                    double x = vector[index], y = vector[index + 1], z = vector[index + 2];
                    double energy = x * x + y * y + z * z;
                    energies.Add(global::System.Tuple.Create(nodeId, energy));
                    totalEnergy += energy;
                    JObject node;
                    if (nodeById.TryGetValue(nodeId, out node))
                    {
                        string owner = node.Value<string>("owner_uid") ?? "";
                        if (!ownerEnergy.ContainsKey(owner)) ownerEnergy[owner] = 0.0;
                        ownerEnergy[owner] += energy;
                    }
                }
                energies.Sort((a, b) => b.Item2.CompareTo(a.Item2));
                int hotspotNodeId = energies.Count == 0 ? 0 : energies[0].Item1;
                JObject hotspotNode;
                nodeById.TryGetValue(hotspotNodeId, out hotspotNode);
                int topCount = Math.Max(1, (int)Math.Ceiling(energies.Count * 0.01));
                double topEnergy = energies.Take(topCount).Sum(e => e.Item2);
                var topOwner = ownerEnergy.OrderByDescending(e => e.Value).FirstOrDefault();

                modes.Add(new
                {
                    mode = mode + 1,
                    period_s = data.Periods.Length > mode ? data.Periods[mode] : 0.0,
                    frequency_hz = data.Freqs.Length > mode ? data.Freqs[mode] : 0.0,
                    classification = data.ModeTypes.Length > mode ? data.ModeTypes[mode] : "未分类",
                    pmr_x = data.ModePMR_X.Length > mode ? data.ModePMR_X[mode] : 0.0,
                    pmr_y = data.ModePMR_Y.Length > mode ? data.ModePMR_Y[mode] : 0.0,
                    pmr_rz = data.ModePMR_RZ.Length > mode ? data.ModePMR_RZ[mode] : 0.0,
                    spatial_participation = data.ModeSpatialParticipation.Length > mode ? data.ModeSpatialParticipation[mode] : 0.0,
                    top_1_percent_energy_ratio = totalEnergy > 0.0 ? topEnergy / totalEnergy : 0.0,
                    hotspot_node_id = hotspotNodeId,
                    hotspot_owner_uid = hotspotNode == null ? "" : hotspotNode.Value<string>("owner_uid") ?? "",
                    hotspot_owner_type = hotspotNode == null ? "" : hotspotNode.Value<string>("owner_type") ?? "",
                    hotspot_role = hotspotNode == null ? "" : hotspotNode.Value<string>("role") ?? "",
                    hotspot_coordinates_mm = hotspotNode == null ? new double[0]
                        : hotspotNode["coordinates_mm"].Values<double>().ToArray(),
                    dominant_owner_uid = topOwner.Key ?? "",
                    dominant_owner_energy_ratio = totalEnergy > 0.0 ? topOwner.Value / totalEnergy : 0.0
                });
            }

            data.ModalQualityAuditPath = Path.Combine(dir, "modal_quality_audit.json");
            var payload = new
            {
                schema_version = "easybim-modal-quality-audit/1.0",
                generated_at_utc = DateTime.UtcNow.ToString("o"),
                mass_model = "distributed-horizontal-with-1e-6-vertical-stabilizer",
                cumulative_pmr_x = data.CumulativeModePMR_X,
                cumulative_pmr_y = data.CumulativeModePMR_Y,
                coverage_90_percent_passed = data.ModalMassCoverageOK,
                local_mode_count = data.ModeTypes.Count(t => t == "局部振型"),
                interpretation = "局部振型热点用于定位墙肢、洞口边界、楼板分块或连接柔度；不得单独作为整体周期判定。",
                modes = modes
            };
            File.WriteAllText(data.ModalQualityAuditPath, JsonConvert.SerializeObject(payload, Formatting.Indented));
        }

        private static void ParseSpringForces(string dir, OpenSeesExporter exporter, StructuralResultData data)
        {
            string sfFile = Path.Combine(dir, "springForces.txt");
            if (!File.Exists(sfFile)) return;
            var lines = File.ReadAllLines(sfFile);
            if (lines.Length == 0) return;

            // 最后一步弹簧力。列数必须能按实际弹簧数等分；不同 OpenSees
            // 版本可能输出单端或双端局部力，不能再固定假设每个弹簧只有 6 列。
            var lastLine = lines[lines.Length - 1].Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int nSprings = data.BoltSpringCount;
            if (nSprings <= 0) return;
            if (lastLine.Length % nSprings != 0)
                throw new InvalidDataException(string.Format("springForces.txt 的 {0} 列不能按 {1} 个弹簧等分。", lastLine.Length, nSprings));
            int componentsPerSpring = lastLine.Length / nSprings;
            if (componentsPerSpring < 3)
                throw new InvalidDataException("springForces.txt 每个弹簧少于 3 个力分量。");
            double maxUtilL = 0, maxUtilS = 0, maxUtilSt = 0; int over = 0;
            IList<double[]> capacities = exporter.ConnectionCapacityData;
            if (capacities.Count != nSprings)
                throw new InvalidDataException(string.Format("连接容量记录数 {0} 与弹簧数 {1} 不一致。", capacities.Count, nSprings));

            for (int i = 0; i < nSprings; i++)
            {
                int idx = i * componentsPerSpring;
                double fx = OpenSeesRunGate.ParseFiniteInvariant(lastLine[idx], "springForces.txt");
                double fy = OpenSeesRunGate.ParseFiniteInvariant(lastLine[idx + 1], "springForces.txt");
                double fz = OpenSeesRunGate.ParseFiniteInvariant(lastLine[idx + 2], "springForces.txt");
                double[] capacity = capacities[i];
                int type = (int)capacity[0];
                int axialDirection = (int)capacity[1];
                double fc = capacity[2], vu = capacity[3];
                if (fc <= 0 || vu <= 0)
                    throw new InvalidDataException(string.Format("第 {0} 个连接的 Fc/Vu 不是正数。", i + 1));

                double[] local = { fx, fy, fz };
                double util;
                if (axialDirection >= 1 && axialDirection <= 3)
                {
                    int a = axialDirection - 1;
                    double axialDemand = Math.Abs(local[a]);
                    double shearSquared = 0.0;
                    for (int d = 0; d < 3; d++) if (d != a) shearSquared += local[d] * local[d];
                    util = Math.Max(axialDemand / fc, Math.Sqrt(shearSquared) / vu);
                }
                else
                {
                    util = Math.Sqrt(fx * fx + fy * fy + fz * fz) / vu;
                }

                if (type == 0 || type == 4) { if (util > maxUtilL) maxUtilL = util; }
                else if (type == 1) { if (util > maxUtilS) maxUtilS = util; }
                else { if (util > maxUtilSt) maxUtilSt = util; }
                if (util > 1.0) over++;
            }
            data.SpringMaxUtilL = maxUtilL;
            data.SpringMaxUtilS = maxUtilS;
            data.SpringMaxUtilSt = maxUtilSt;
            data.SpringOverstressCount = over;
        }

        private static void Generate3DViewer(string dir, StructuralResultData data)
        {
            if (data.WallShellCells.Count == 0 || data.SlabShellCells.Count == 0)
                throw new InvalidDataException("振型显示缺少实际墙/楼板壳单元网格。不能退回整墙四角近似显示。");
            int modeNodeCount = data.ModeVectors.Count == 0 ? 0 : data.ModeVectors.Min(v => v.Length / 3);
            var visualNodeIds = data.WallShellCells.SelectMany(ids => ids)
                .Concat(data.SlabShellCells.SelectMany(ids => ids)).Distinct().OrderBy(id => id).ToList();
            foreach (int nodeId in visualNodeIds)
            {
                if (nodeId < 1 || nodeId > modeNodeCount)
                    throw new InvalidDataException(string.Format(
                        "振型显示节点 {0} 超出 recorder 节点范围 1..{1}。", nodeId, modeNodeCount));
                if (!data.VisualNodePositions.ContainsKey(nodeId))
                    throw new InvalidDataException(string.Format("振型显示节点 {0} 缺少分析坐标。", nodeId));
            }

            string htmlPath = Path.Combine(dir, "mode_shape_3d.html");
            var sb = new System.Text.StringBuilder();
            sb.Append("<!DOCTYPE html><html lang='zh'><head><meta charset='utf-8'><title>结构振型 — 3D演示</title><style>");
            sb.Append("*{margin:0;padding:0}body{overflow:hidden;font:13px 'Microsoft YaHei',sans-serif;background:#1a1a2e}");
            sb.Append("#bar{position:fixed;top:12px;left:16px;z-index:99;background:#0d1117dd;color:#e6edf3;padding:10px 16px;border-radius:8px;border:1px solid #30363d;backdrop-filter:blur(8px)}");
            sb.Append("select{background:#21262d;color:#e6edf3;border:1px solid #30363d;border-radius:4px;padding:4px 8px;font-size:13px;margin:0 6px}");
            sb.Append("#info{margin-top:4px;font-size:12px;color:#8b949e}");
            sb.Append(".leg{position:fixed;bottom:24px;left:16px;z-index:99;background:#0d1117dd;color:#e6edf3;padding:8px 14px;border-radius:8px;border:1px solid #30363d;font-size:11px;line-height:1.8}");
            sb.Append(".grad{display:inline-block;width:100px;height:12px;background:linear-gradient(to right,#1a237e,#42a5f5,#66bb6a,#ffee58,#e53935);border-radius:2px;vertical-align:middle;margin:0 4px}");
            sb.Append("</style></head><body>");
            sb.Append("<div id='bar'>结构自振模态 <select id='msel'></select><br><span id='info'></span></div>");
            sb.Append("<div class='leg'><span class='grad'></span> 位移云图<br>");
            sb.Append("<span style='color:#e53935'>■</span> 大位移 <span style='color:#66bb6a'>■</span> <span style='color:#1a237e'>■</span> 小位移</div>");

            sb.Append("<script type='importmap'>{ \"imports\": { \"three\": \"https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js\" } }</script>");
            sb.Append("<script type='module'>");
            sb.Append("import * as THREE from 'three';import {OrbitControls} from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/controls/OrbitControls.js';");

            // JSON数据
            sb.Append("var shellNodePos=");
            sb.Append(JsonConvert.SerializeObject(data.VisualNodePositions));
            sb.Append(";");
            sb.Append("var wallCells=");
            sb.Append(JsonConvert.SerializeObject(data.WallShellCells));
            sb.Append(";");
            sb.Append("var slabCells=");
            sb.Append(JsonConvert.SerializeObject(data.SlabShellCells));
            sb.Append(";");
            sb.Append("var periods=");
            sb.Append(JsonConvert.SerializeObject(data.Periods));
            sb.Append(";");
            sb.Append("var mtypes=");
            sb.Append(JsonConvert.SerializeObject(data.ModeTypes));
            sb.Append(";");
            sb.Append("var modes=[");
            foreach (var vec in data.ModeVectors)
            {
                sb.Append("[");
                for (int i = 0; i < vec.Length; i += 3)
                    sb.AppendFormat("{0:E4},{1:E4},{2:E4},", vec[i], vec[i + 1], vec[i + 2]);
                sb.Append("],");
            }
            sb.Append("];");

            // Three.js场景 — 建筑Z轴→Three.js Y轴(上), 建筑XY→Three.js XZ(水平面)
            sb.Append("var sc=new THREE.Scene();sc.background=new THREE.Color(0xf8f9fa);"); // 白色背景,统一风格
            sb.Append("sc.fog=new THREE.Fog(0x1b1b2e,30000,70000);");
            sb.Append("var cam=new THREE.PerspectiveCamera(42,innerWidth/innerHeight,200,150000);");
            sb.Append("cam.position.set(18000,14000,16000);");
            sb.Append("var r=new THREE.WebGLRenderer({antialias:true});");
            sb.Append("r.setSize(innerWidth,innerHeight);r.setPixelRatio(Math.min(devicePixelRatio,2));");
            sb.Append("r.toneMapping=THREE.ACESFilmicToneMapping;r.toneMappingExposure=1.15;");
            sb.Append("document.body.appendChild(r.domElement);");
            sb.Append("var ctrl=new OrbitControls(cam,r.domElement);ctrl.enableDamping=true;ctrl.dampingFactor=0.08;");
            sb.Append("ctrl.target.set(0,2000,0);ctrl.update();");

            // 灯光
            sb.Append("sc.add(new THREE.AmbientLight(0xffffff,0.7));");
            sb.Append("var dl=new THREE.DirectionalLight(0xffffff,1.8);dl.position.set(20000,30000,15000);sc.add(dl);");
            sb.Append("var dl2=new THREE.DirectionalLight(0xddeeff,0.6);dl2.position.set(-15000,8000,-10000);sc.add(dl2);");
            sb.Append("sc.add(new THREE.GridHelper(24000,24,0xcccccc,0xe8e8e8));");

            // 色标: 蓝(0)→青→绿→黄→红(1)
            sb.Append("function dispColor(v){v=Math.max(0,Math.min(1,v));");
            sb.Append("var r=Math.min(1,Math.max(0,v<0.5?0:v*2-1));");
            sb.Append("var g=Math.min(1,Math.max(0,v<0.5?v*2:2-v*2));");
            sb.Append("var b=Math.min(1,Math.max(0,v<0.5?1-v*2:0));");
            sb.Append("return new THREE.Color(r,g,b);}");

            // 直接按 OpenSees 实际壳单元绘制；洞口区域没有壳单元，因此不会被整墙面遮盖。
            sb.Append("var gU=new THREE.Group(),gD=new THREE.Group();sc.add(gU);sc.add(gD);var shellDefs=[];");
            sb.Append("function makeShell(cells,color,opacity){var base=[],ids=[],idx=[];cells.forEach(function(c){var o=ids.length;c.forEach(function(id){var p=shellNodePos[id];if(!p)throw new Error('missing shell node '+id);base.push(p[0],p[2],-p[1]);ids.push(id);});idx.push(o,o+1,o+2,o,o+2,o+3);});");
            sb.Append("var ug=new THREE.BufferGeometry();ug.setAttribute('position',new THREE.BufferAttribute(new Float32Array(base),3));ug.setIndex(idx);ug.computeVertexNormals();var um=new THREE.Mesh(ug,new THREE.MeshStandardMaterial({color:color,roughness:.55,side:THREE.DoubleSide,transparent:true,opacity:opacity,depthWrite:false}));gU.add(um);");
            sb.Append("var edgePos=[];for(var q=0;q<base.length;q+=12){var p=[];for(var qi=0;qi<4;qi++)p.push([base[q+qi*3],base[q+qi*3+1],base[q+qi*3+2]]);[[0,1],[1,2],[2,3],[3,0]].forEach(function(e){edgePos.push(...p[e[0]],...p[e[1]]);});}var eg=new THREE.BufferGeometry();eg.setAttribute('position',new THREE.BufferAttribute(new Float32Array(edgePos),3));var wire=new THREE.LineSegments(eg,new THREE.LineBasicMaterial({color:0x7f8c96,transparent:true,opacity:.30}));gU.add(wire);");
            sb.Append("var dg=new THREE.BufferGeometry();dg.setAttribute('position',new THREE.BufferAttribute(new Float32Array(base),3));dg.setIndex(idx);dg.computeVertexNormals();var dm=new THREE.Mesh(dg,new THREE.MeshStandardMaterial({vertexColors:true,side:THREE.DoubleSide,roughness:.35,transparent:true,opacity:.78}));gD.add(dm);shellDefs.push({geo:dg,mesh:dm,base:base,ids:ids});}");
            sb.Append("makeShell(wallCells,0xbcc6d0,.42);makeShell(slabCells,0xc8d0d8,.32);");

            // 更新振型：每个可视顶点直接读取同一 OpenSees 节点的三个平动特征向量。
            sb.Append("var visualIds=[...new Set(wallCells.flat().concat(slabCells.flat()))];");
            sb.Append("function upd(m){var v=modes[m];if(!v)return;var disps=[];for(var i=0;i<v.length;i+=3)disps.push(Math.sqrt(v[i]*v[i]+v[i+1]*v[i+1]+v[i+2]*v[i+2]));");
            sb.Append("var visualMax=0,visualMin=1e99;visualIds.forEach(function(id){var d=disps[id-1];if(Number.isFinite(d)){visualMax=Math.max(visualMax,d);visualMin=Math.min(visualMin,d);}});if(visualMax<1e-12)visualMax=1;if(visualMin>visualMax)visualMin=0;var amp=1600/visualMax,dr=visualMax-visualMin;");
            sb.Append("shellDefs.forEach(function(d){var pos=d.geo.attributes.position,clrs=new Float32Array(d.ids.length*3);for(var k=0;k<d.ids.length;k++){var ni=d.ids[k]-1,ux=v[ni*3]||0,uy=v[ni*3+1]||0,uz=v[ni*3+2]||0,mag=disps[ni]||0;pos.setXYZ(k,d.base[k*3]+ux*amp,d.base[k*3+1]+uz*amp,d.base[k*3+2]-uy*amp);var t=dr>1e-15?(mag-visualMin)/dr:0,col=dispColor(t);clrs[k*3]=col.r;clrs[k*3+1]=col.g;clrs[k*3+2]=col.b;}pos.needsUpdate=true;d.geo.setAttribute('color',new THREE.BufferAttribute(clrs,3));d.geo.computeVertexNormals();});");

            sb.Append("document.getElementById('info').textContent='T'+(m+1)+' = '+periods[m]+'s  |  '+mtypes[m]+'  |  归一化振型幅值 '+visualMin.toExponential(2)+'~'+visualMax.toExponential(2)+'  显示放大'+amp.toFixed(0)+'×';}");
            sb.Append("var sel=document.getElementById('msel');");
            sb.Append("for(var i=0;i<periods.length;i++){var o=document.createElement('option');o.value=i;o.text='T'+(i+1)+':'+periods[i]+'s';sel.appendChild(o);}");
            sb.Append("sel.onchange=function(){upd(parseInt(this.value));};upd(0);");
            sb.Append("function anim(){requestAnimationFrame(anim);ctrl.update();r.render(sc,cam);}anim();");
            sb.Append("window.onresize=function(){cam.aspect=innerWidth/innerHeight;cam.updateProjectionMatrix();r.setSize(innerWidth,innerHeight);};");
            sb.Append("</script></body></html>");
            File.WriteAllText(htmlPath, sb.ToString());
        }

        // ================================================================
        // 分析模型3D演示 (轻量版: 墙/楼板/弹簧拓扑)
        // ================================================================
        private static void GenerateAnalysisModelViewer(string dir, StructuralResultData data)
        {
            string htmlPath = Path.Combine(dir, "analysis_model_3d.html");
            var sb = new System.Text.StringBuilder();
            sb.Append("<!DOCTYPE html><html lang='zh'><head><meta charset='utf-8'><title>分析模型 — 3D演示</title><style>");
            sb.Append("*{margin:0;padding:0}body{overflow:hidden;font:14px 'Microsoft YaHei',-apple-system,sans-serif;background:#f8f9fa}");
            sb.Append("#panel{position:fixed;top:16px;left:16px;z-index:99;background:#ffffffff;padding:16px 20px;border-radius:6px;box-shadow:0 2px 12px rgba(0,0,0,0.08);border:1px solid #e0e0e0;min-width:260px}");
            sb.Append("#panel h3{font-size:15px;color:#1a1a1a;margin-bottom:6px;font-weight:600}");
            sb.Append("#panel .stat{font-size:12px;color:#555;line-height:1.7}");
            sb.Append("#panel .stat b{color:#222}");
            sb.Append(".leg{position:fixed;bottom:24px;left:16px;z-index:99;background:#ffffffff;padding:12px 16px;border-radius:6px;box-shadow:0 2px 12px rgba(0,0,0,0.08);border:1px solid #e0e0e0;font-size:11px;line-height:2.2}");
            sb.Append(".leg .dot{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:6px;vertical-align:middle}");
            sb.Append(".leg .line{display:inline-block;width:14px;height:3px;border-radius:1px;margin-right:6px;vertical-align:middle}");
            sb.Append("</style></head><body>");

            // 信息栏
            sb.Append("<div id='panel'><h3>分析模型</h3>");
            sb.AppendFormat("<div class='stat'><b>{0}</b>片墙板 + <b>{1}</b>块楼板</div>", data.WallCount, data.SlabCount);
            sb.AppendFormat("<div class='stat'>节点<b>{0}</b> / 单元<b>{1}</b> / 弹簧<b>{2}</b></div>", data.TotalNodes, data.TotalElements, data.BoltSpringCount);
            int lsCount = data.SpringGeom.Count(s => s[3] == 3);
            sb.AppendFormat("<div class='stat'>L板<b>{0}</b> / 盖板<b>{1}</b> / 平钢板<b>{2}</b> / 直钢板<b>{3}</b> / L型钢板<b>{4}</b></div>",
                data.LPlateSprings, data.CoverPlateSprings, data.SlabPlateSprings, data.StraightPlateSprings, lsCount);
            int auditErrors = data.ConnectionAuditIssues.Count(i => i.Severity == "error");
            int auditWarnings = data.ConnectionAuditIssues.Count(i => i.Severity == "warning");
            sb.AppendFormat("<div class='stat' style='color:{0}'>连接审计：错误<b>{1}</b> / 警告<b>{2}</b></div>",
                auditErrors > 0 ? "#c62828" : "#2e7d32", auditErrors, auditWarnings);
            if (auditErrors + auditWarnings > 0)
                sb.Append("<div id='auditList' class='stat' style='margin-top:5px;max-width:430px;white-space:pre-line;color:#8e2424'></div>");
            sb.Append("<div class='stat' style='color:#999;margin-top:4px'>按S键切换楼板 · 鼠标拖拽旋转</div>");
            sb.Append("</div>");

            // 图例
            sb.Append("<div class='leg'>");
            sb.Append("<span style='color:#d94535;font-weight:bold'>━━</span> X' 轴向拉压<br>");
            sb.Append("<span style='color:#388e3c;font-weight:bold'>━━</span> Y' 剪切方向1<br>");
            sb.Append("<span style='color:#2979c1;font-weight:bold'>━━</span> Z' 剪切方向2<br>");
            sb.Append("<span style='color:#d32f2f;font-weight:bold'>●</span> 审计错误（阻止求解）<br>");
            sb.Append("<span style='color:#f9a825;font-weight:bold'>●</span> 审计警告（需要复核）");
            sb.Append("</div>");

            // Three.js
            sb.Append("<script type='importmap'>{\"imports\":{\"three\":\"https://cdn.jsdelivr.net/npm/three@0.160.0/build/three.module.js\"}}</script>");
            sb.Append("<script type='module'>");
            sb.Append("import * as THREE from 'three';import {OrbitControls} from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/controls/OrbitControls.js';");

            // 墙数据 [x1,y1,x2,y2,zBot,zTop, nx,ny,hT, extS,extE]
            sb.Append("var walls=[");
            foreach (var g in data.WallGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},{6:F3},{7:F3},{8:F1},{9:F0},{10:F0}],",
                    g[0], g[1], g[2], g[3], g[4], g[5], g[6], g[7], g[8], g[9], g[10]);
            sb.Append("];");
            sb.Append("var wallUids=");
            sb.Append(JsonConvert.SerializeObject(data.WallUids));
            sb.Append(";");
            sb.Append("var auditIssues=");
            sb.Append(JsonConvert.SerializeObject(data.ConnectionAuditIssues.Select(i => new
            {
                severity = i.Severity, code = i.Code, uid = i.ElementUid,
                assembly = i.AssemblyId, message = i.Message, x = i.X, y = i.Y, z = i.Z
            })));
            sb.Append(";");
            sb.Append("var al=document.getElementById('auditList');if(al)al.textContent=auditIssues.slice(0,8).map(function(i){return (i.severity==='error'?'✗ ':'△ ')+i.code+'：'+i.message;}).join('\\n');");

            // 楼板数据 [x1,y1,x2,y2,x3,y3,x4,y4,z]
            sb.Append("var slabs=[");
            foreach (var sg in data.SlabGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F1},{4:F1},{5:F1},{6:F1},{7:F1},{8:F1}],",
                    sg[0], sg[1], sg[2], sg[3], sg[4], sg[5], sg[6], sg[7], sg[8]);
            sb.Append("];");

            // 洞口数据 [wallIdx, t0, t1, zBot, zTop]
            sb.Append("var holes=[");
            foreach (var h in data.HoleData)
                sb.AppendFormat("[{0:F0},{1:F4},{2:F4},{3:F1},{4:F1}],",
                    h[0], h[1], h[2], h[3], h[4]);
            sb.Append("];");

            // 弹簧数据 [x,y,z,type,halfGap, ax1..az3] 14值
            sb.Append("var springs=[");
            foreach (var sp in data.SpringGeom)
                sb.AppendFormat("[{0:F1},{1:F1},{2:F1},{3:F0},{4:F0},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11:F3},{12:F3},{13:F3}],",
                    sp[0], sp[1], sp[2], sp[3], sp[4], sp[5], sp[6], sp[7], sp[8], sp[9], sp[10], sp[11], sp[12], sp[13]);
            sb.Append("];");

            // 场景
            sb.Append("var sc=new THREE.Scene();sc.background=new THREE.Color(0xf8f9fa);");
            sb.Append("sc.fog=new THREE.Fog(0xf8f9fa,25000,80000);");
            sb.Append("var cam=new THREE.PerspectiveCamera(42,innerWidth/innerHeight,200,150000);");
            sb.Append("cam.position.set(18000,14000,16000);");
            sb.Append("var r=new THREE.WebGLRenderer({antialias:true});");
            sb.Append("r.setSize(innerWidth,innerHeight);r.setPixelRatio(Math.min(devicePixelRatio,2));");
            sb.Append("document.body.appendChild(r.domElement);");
            sb.Append("var ctrl=new OrbitControls(cam,r.domElement);ctrl.enableDamping=true;ctrl.dampingFactor=0.08;");
            sb.Append("ctrl.target.set(0,2500,0);ctrl.update();");

            sb.Append("sc.add(new THREE.AmbientLight(0xffffff,0.7));");
            sb.Append("var dl=new THREE.DirectionalLight(0xffffff,1.8);dl.position.set(20000,30000,15000);sc.add(dl);");
            sb.Append("var dl2=new THREE.DirectionalLight(0xddeeff,0.6);dl2.position.set(-15000,8000,-10000);sc.add(dl2);");
            sb.Append("sc.add(new THREE.GridHelper(24000,24,0xcccccc,0xe8e8e8));");

            // === 墙体(含洞口挖掉) ===
            sb.Append("var matWall=new THREE.MeshStandardMaterial({color:0xd5dbe0,roughness:0.55,metalness:0.05,transparent:true,opacity:0.35,depthWrite:false});");
            sb.Append("var matWallError=new THREE.MeshStandardMaterial({color:0xef5350,roughness:0.5,transparent:true,opacity:0.72,depthWrite:false});");
            sb.Append("var matWallWarning=new THREE.MeshStandardMaterial({color:0xffb74d,roughness:0.5,transparent:true,opacity:0.62,depthWrite:false});");
            sb.Append("var matWEdge=new THREE.LineBasicMaterial({color:0x99aabb,transparent:true,opacity:0.55});");
            sb.Append("var wallGroup=new THREE.Group();sc.add(wallGroup);");
            sb.Append("var wallSeverity={};auditIssues.forEach(function(i){if(!i.uid)return;if(i.severity==='error'||!wallSeverity[i.uid])wallSeverity[i.uid]=i.severity;});");
            sb.Append("var holeByWall={};holes.forEach(function(h){var wi=h[0];if(!holeByWall[wi])holeByWall[wi]=[];holeByWall[wi].push(h);});");
            // === 墙体 (ShapeGeometry薄面=壳单元中面, 洞口挖掉) ===
            sb.Append("walls.forEach(function(w,wi){");
            sb.Append("var x1=w[0],y1=w[1],x2=w[2],y2=w[3],zb=w[4],zt=w[5];");
            sb.Append("var dx=x2-x1,dy=y2-y1,len=Math.sqrt(dx*dx+dy*dy),h=zt-zb;if(len<10||h<10)return;");
            sb.Append("var wh=holeByWall[wi]||[];var zMid=(zb+zt)/2;");
            sb.Append("var shape=new THREE.Shape();");
            sb.Append("shape.moveTo(-len/2,-h/2);shape.lineTo(len/2,-h/2);shape.lineTo(len/2,h/2);shape.lineTo(-len/2,h/2);shape.closePath();");
            sb.Append("wh.forEach(function(ho){var hx0=ho[1]*len-len/2,hx1=ho[2]*len-len/2;if(hx1-hx0<10)return;");
            sb.Append("var hp=new THREE.Path();hp.moveTo(hx0,ho[3]-zMid);hp.lineTo(hx1,ho[3]-zMid);hp.lineTo(hx1,ho[4]-zMid);hp.lineTo(hx0,ho[4]-zMid);hp.closePath();shape.holes.push(hp);});");
            sb.Append("var geo=new THREE.ShapeGeometry(shape);");
            sb.Append("var sev=wallSeverity[wallUids[wi]||''];var m=new THREE.Mesh(geo,sev==='error'?matWallError:(sev==='warning'?matWallWarning:matWall));");
            sb.Append("var ang=Math.atan2(-dy,dx);");
            sb.Append("m.position.set((x1+x2)/2,(zb+zt)/2,-(y1+y2)/2);m.rotation.y=-ang;wallGroup.add(m);");
            sb.Append("var e=new THREE.LineSegments(new THREE.EdgesGeometry(geo),matWEdge);e.position.copy(m.position);e.rotation.y=-ang;wallGroup.add(e);");
            sb.Append("});");

            // === 楼板 ===
            sb.Append("var slabGroup=new THREE.Group();sc.add(slabGroup);");
            sb.Append("var matSlab=new THREE.MeshStandardMaterial({color:0xc8d0d8,roughness:0.6,metalness:0.05,transparent:true,opacity:0.35,side:THREE.DoubleSide,depthWrite:false});");
            sb.Append("var matSlEdge=new THREE.LineBasicMaterial({color:0xaabbcc,transparent:true,opacity:0.5});");
            sb.Append("slabs.forEach(function(s){");
            sb.Append("var z=s[8];var pts=[];");
            sb.Append("for(var k=0;k<4;k++)pts.push(new THREE.Vector3(s[k*2],z,-s[k*2+1]));");
            sb.Append("var shape=new THREE.Shape();shape.moveTo(pts[0].x,pts[0].z);");
            sb.Append("for(var k=1;k<4;k++)shape.lineTo(pts[k].x,pts[k].z);shape.closePath();");
            sb.Append("var gs=new THREE.ShapeGeometry(shape);");
            sb.Append("var ms=new THREE.Mesh(gs,matSlab);ms.rotation.x=Math.PI/2;ms.position.y=z;slabGroup.add(ms);");
            sb.Append("var ls=new THREE.LineLoop(new THREE.BufferGeometry().setFromPoints(pts),matSlEdge);slabGroup.add(ls);");
            sb.Append("});");

            // === 弹簧 (rigidLink beam→壳4节点, zeroLength连接双节点) ===
            sb.Append("var axisLen=180;");
            sb.Append("var axisColors=[0xd94535,0x388e3c,0x2979c1];"); // X'红 Y'绿 Z'蓝
            sb.Append("springs.forEach(function(sp){");
            sb.Append("var sx=sp[0],sy=sp[1],sz=sp[2],type=sp[3];");
            sb.Append("var ax1=sp[5],ay1=sp[6],az1=sp[7],ax2=sp[8],ay2=sp[9],az2=sp[10],ax3=sp[11],ay3=sp[12],az3=sp[13];");
            sb.Append("var sPos=new THREE.Vector3(sx,sz,-sy);");
            sb.Append("var a1=new THREE.Vector3(ax1,az1,-ay1).normalize();");
            sb.Append("var a2=new THREE.Vector3(ax2,az2,-ay2).normalize();");
            sb.Append("var a3=new THREE.Vector3(ax3,az3,-ay3).normalize();");
            sb.Append("if(a1.length()<0.01)a1.set(0,0,1);if(a2.length()<0.01)a2.set(1,0,0);if(a3.length()<0.01)a3.set(0,1,0);");
            sb.Append("[{d:a1,c:axisColors[0]},{d:a2,c:axisColors[1]},{d:a3,c:axisColors[2]}].forEach(function(ax){");
            sb.Append("var tip=sPos.clone().add(ax.d.clone().multiplyScalar(axisLen));");
            sb.Append("sc.add(new THREE.Line(new THREE.BufferGeometry().setFromPoints([sPos,tip]),new THREE.LineBasicMaterial({color:ax.c,transparent:true,opacity:0.85})));");
            sb.Append("var cone=new THREE.ConeGeometry(18,40,4,2);");
            sb.Append("var cm=new THREE.MeshStandardMaterial({color:ax.c,roughness:0.2,metalness:0.3,emissive:ax.c,emissiveIntensity:0.3});");
            sb.Append("var cn=new THREE.Mesh(cone,cm);cn.position.copy(tip);");
            sb.Append("cn.quaternion.setFromUnitVectors(new THREE.Vector3(0,1,0),ax.d.clone().normalize());sc.add(cn);");
            sb.Append("});});");

            // === 审计问题点：红色=阻断求解，橙色=需要复核 ===
            sb.Append("auditIssues.forEach(function(i){var c=i.severity==='error'?0xd32f2f:0xf9a825;var g=new THREE.SphereGeometry(i.severity==='error'?85:65,16,12);var m=new THREE.Mesh(g,new THREE.MeshStandardMaterial({color:c,emissive:c,emissiveIntensity:0.35}));m.position.set(i.x,i.z,-i.y);m.userData=i;sc.add(m);});");

            // 按S键切换楼板
            sb.Append("document.addEventListener('keydown',function(e){if(e.key==='s'||e.key==='S')slabGroup.visible=!slabGroup.visible;});");

            sb.Append("function anim(){requestAnimationFrame(anim);ctrl.update();r.render(sc,cam);}anim();");
            sb.Append("window.onresize=function(){cam.aspect=innerWidth/innerHeight;cam.updateProjectionMatrix();r.setSize(innerWidth,innerHeight);};");
            sb.Append("</script></body></html>");

            File.WriteAllText(htmlPath, sb.ToString());
        }
    }
}
