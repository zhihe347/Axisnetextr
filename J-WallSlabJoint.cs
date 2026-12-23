using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Axisnetextr
{
    [CommandType("Complex", "10. 墙-楼板-墙连接节点")]
    public partial class Cmd_10_WallSlabJoint : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            ConnectionLayoutWindow.Open(commandData, 3);
            return Result.Succeeded;
        }

        public partial class WallSlabEngine
        {
            private ConnectionModelAccess doc;
            public WallSlabEngine(ConnectionModelAccess model) { doc = model; }
            private UserInterface ui;
            private static System.Reflection.MethodInfo _cachedModifyElement;
            private readonly List<DbPt> generatedInterfacePoints = new List<DbPt>();
            private readonly HashSet<string> completedThroughUpperWalls = new HashSet<string>();
            private readonly Action<int, string> progressReporter;
            private bool lightweightLayout;
            private string currentSourceWallUid = "";
            private string currentLayoutSignature = "";
            private string currentUpperWallUid = "";
            private string currentAssemblyId = "";
            private readonly List<DbElement> assemblyParts = new List<DbElement>();
            private double layoutGroove, layoutExtension;
            private IReadOnlyDictionary<string,EbWallPanel> wallGeometry;
            private static void CheckWallFaces(IEnumerable<DbElement> parts,IReadOnlyDictionary<string,EbWallPanel> walls)
            {
                foreach(var part in parts)
                {
                    if(!(part is EbVerticalLPlate) && !(part is EbCoverPlate))continue;
                    string owner=GetLayoutSourceWallUid(part);
                    if(part is EbVerticalLPlate leg)
                    {
                        if(leg.IsFlatPad)continue;
                        if(leg.ConPts.Count<4) throw new InvalidOperationException("角钢缺少墙面或楼板方向。");
                        if(leg.ConPts[3].Z<leg.ConPts[0].Z && !string.IsNullOrWhiteSpace(GetLayoutUpperWallUid(leg)))
                            owner=GetLayoutUpperWallUid(leg);
                    }
                    if(part is EbCoverPlate cover && cover.ConPts.Count>=3 &&
                        Math.Abs(cover.ConPts[2].Z-cover.ConPts[0].Z)>.001)continue;
                    if(string.IsNullOrWhiteSpace(owner))continue;
                    walls.TryGetValue(owner,out var wall);
                    AnalysisIfcExporter.CheckWallSeat(part,wall);
                }
            }
            private void StagePlate(DbElement plate, View view)
            {
                if (currentAssemblyId.Length > 0) assemblyParts.Add(plate);
                else if (plate is EbStraightPlate)
                {
                    // 无楼板洞边的两块长直板也必须整组成对校核。
                    assemblyParts.Add(plate);
                    if(assemblyParts.Count==2)InstallAssembly(view);
                }
                else
                {
                    doc.AddElement(plate, view);
                    RegisterTempCutter(plate);
                }
            }

            private void InstallAssembly(View view)
            {
                // Validate the whole set before adding its first part to the document.
                AnalysisIfcExporter.RequirePairs(assemblyParts);
                CheckWallFaces(assemblyParts,wallGeometry);
                foreach (var part in assemblyParts)
                {
                    doc.AddElement(part, view);
                    RegisterTempCutter(part);
                }
                assemblyParts.Clear();
                currentAssemblyId = "";
            }
            private string[] currentSlabOwners = new string[0];
            private EbSlab[] participatingSlabs = new EbSlab[0];

            // 最后按整组复核，覆盖门洞、补布、屋面和旧版回退分支。有效跨距取全部参与构件的交集。
            private void RequireJointSeat(DbPt center, double width, EbWallPanel upper = null)
            {
                if (participatingSlabs.Length == 0) return;
                var wall = wallGeometry[currentSourceWallUid];
                var a = wall.ConPts[0]; var b = wall.ConPts[wall.ConPts.Count - 2];
                var axis = GetDir(a, b);
                double station = Along(center, a, axis), lo = 0, hi = GMath.Distance2D(a, b);
                double margin = CompositeJointClearance.Margin(width, layoutExtension);
                if (upper != null)
                {
                    double p = Along(upper.ConPts[0], a, axis), q = Along(upper.ConPts[upper.ConPts.Count - 2], a, axis);
                    lo = Math.Max(lo, Math.Min(p, q));
                    hi = Math.Min(hi, Math.Max(p, q));
                }
                foreach (var slab in participatingSlabs)
                {
                    var ends = slab.ConPts.Take(4).Select(p => Along(p, a, axis)).ToArray();
                    lo = Math.Max(lo, ends.Min());
                    hi = Math.Min(hi, ends.Max());
                }
                var cuts = InterfaceCuts(wall, participatingSlabs[0], wallGeometry.Values, a, axis);
                if (!CompositeJointClearance.Seats(lo, hi, margin, cuts).Any(r =>
                    station >= r.Item1 - CompositeJointClearance.Epsilon && station <= r.Item2 + CompositeJointClearance.Epsilon))
                    throw new InvalidOperationException($"复合节点 ({center.X:0.#}, {center.Y:0.#}) 距楼板拼缝或墙板竖缝过近。"
                        + $"节点中心距板边至少 {margin:0.#} mm，连续支承段须大于 {2 * margin:0.#} mm。");
            }
            private void SetSlabOwners(params EbSlab[] slabs)
            {
                var owners=slabs.Where(s=>s!=null).ToArray();
                if(owners.Length>1 && owners.Any(s=>Math.Abs(s.Elevation-owners[0].Elevation)>.01 ||
                    Math.Abs(s.Thickness-owners[0].Thickness)>.01))
                    throw new InvalidOperationException("两侧楼板顶面或底面不齐，不能共用对穿连接。");
                participatingSlabs = owners;
                currentSlabOwners = owners.Select(s => s.UniqueId).ToArray();
            }
            public WallSlabEngine(Document document, UserInterface userInterface, Action<int, string> progress = null)
            { doc = new ConnectionModelAccess(document); ui = userInterface; progressReporter = progress; }

            private void ReportProgress(int percent, string message)
            {
                if (progressReporter != null) progressReporter(Math.Max(0, Math.Min(100, percent)), message);
            }

            private static string DescribeWall(EbWallPanel wall)
            {
                var a=wall.ConPts[0];var b=wall.ConPts[wall.ConPts.Count-2];
                return "墙 " + wall.UniqueId + "（原墙 " + wall.ParentElementUid + "），底标高 "
                    + wall.BotBaseElev.ToString("0.#") + " mm，轴线 (" + a.X.ToString("0.#") + ","
                    + a.Y.ToString("0.#") + ") → (" + b.X.ToString("0.#") + "," + b.Y.ToString("0.#")
                    + ")，长度 " + GMath.Distance2D(a,b).ToString("0.#") + " mm";
            }

            private bool NoSlabStationFits(DbPt point, EbWallPanel wall,
                Dictionary<string,List<EbWallHole>> holesByWall, double plateWidth)
            {
                var a=wall.ConPts[0];var b=wall.ConPts[wall.ConPts.Count-2];var d=GetDir(a,b);
                double off=(point.X-a.X)*d.X+(point.Y-a.Y)*d.Y, margin=plateWidth/2+100;
                if(off<margin||off>GMath.Distance2D(a,b)-margin)return false;
                if(holesByWall.TryGetValue(wall.UniqueId,out var holes))foreach(var hole in holes.Where(h=>h.IsDoor))
                {
                    double x=(hole.ConPts[0].X-a.X)*d.X+(hole.ConPts[0].Y-a.Y)*d.Y;
                    double y=(hole.ConPts[1].X-a.X)*d.X+(hole.ConPts[1].Y-a.Y)*d.Y;
                    if(off>Math.Min(x,y)-margin && off<Math.Max(x,y)+margin)return false;
                }
                return true;
            }

            private void RegisterTempCutter(DbElement ele)
            {
                if (doc.IsPreview || lightweightLayout) return;
                if (!(ele is EbSlabPlate)) EbWallPanel.CommandTempCutters.Add(ele);
                EbSlab.CommandTempCutters.Add(ele);
            }

            public string ExecuteLayout(double strW, double strH, double lW, double leg, double thick, double boltD, double edge, double gE, double gD, double holeD,
                bool quickMode = true, bool incremental = false)
            {
                doc.RequireNodeParameters("composite",strW,strH,lW,leg,thick,boltD,edge,gE,gD,holeD);
                AnalysisIfcExporter.CheckSection(thick,gD,boltD,gE);
                try
                {
                    if (!(holeD>=gD && boltD<=edge*2 && Math.Min(leg,lW)-2*edge>=boltD) || double.IsInfinity(holeD))
                        throw new InvalidOperationException("请核对孔深、端距和孔距，孔不能出板或相交。");
                    if (strW < lW - 2 * edge + boltD || strH + 10 < leg - edge + boltD / 2)
                        throw new InvalidOperationException("外侧直板容纳不下角钢的孔列，请增加直板宽度或高度。");
                    doc.BeginPlacement();
                    currentAssemblyId="";
                    assemblyParts.Clear();
                    layoutGroove = gD;
                    layoutExtension = gE;
                    // 新连接先在内存中组对、校核，提交前统一生成带孔钢板。
                    lightweightLayout = true;
                    if (!doc.IsPreview) EbWallPanel.CommandTempCutters.Clear();
                    if (!doc.IsPreview) EbSlab.CommandTempCutters.Clear();
                    generatedInterfacePoints.Clear();
                    completedThroughUpperWalls.Clear();

                    Dictionary<string, EbWallPanel> walls = new Dictionary<string, EbWallPanel>();
                    wallGeometry=walls;
                    Dictionary<string, EbSlab> slabs = new Dictionary<string, EbSlab>();
                    List<EbWallHole> allHoles = new List<EbWallHole>();
                    List<EbSlabPlate> allPlatesGlobal = new List<EbSlabPlate>();
                    List<DbElement> existingStep10 = new List<DbElement>();
                    Dictionary<string, View> vMap = new Dictionary<string, View>();
                    HashSet<string> plateSeen = new HashSet<string>();
                    HashSet<string> holeSeen = new HashSet<string>();
                    int prunedSlabCollisions = 0;

                    Action<View> scan = (v) => {
                        if (v == null) return;
                        foreach (DbElement ele in doc.GetElements(v))
                        {
                            if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) { walls[wp.UniqueId] = wp; vMap[wp.UniqueId] = v; }
                            if (ele.GetType().Name == "EbSlab" && ele is EbSlab sl && sl.ConPts.Count >= 4) slabs[sl.UniqueId] = sl;
                            if (ele is EbWallHole hole && hole.ConPts.Count >= 2 && holeSeen.Add(hole.UniqueId)) { allHoles.Add(hole); }
                            if (ele is EbSlabPlate sp && sp.ConPts.Count >= 3 && plateSeen.Add(sp.UniqueId)) allPlatesGlobal.Add(sp);
                            bool step10Element = ele is EbVerticalLPlate || ele is EbCoverPlate
                                || (ele is EbSlabPlate slabPlate && !string.IsNullOrWhiteSpace(slabPlate.LayoutSourceWallUid))
                                || (ele is EbStraightPlate straight && straight.Suppress2D);
                            if (step10Element && !existingStep10.Any(x => x.UniqueId == ele.UniqueId)) existingStep10.Add(ele);
                        }
                    };

                    scan(doc.ActiveView2D);
                    var views = doc.GetViews(ViewFilter.FloorView);
                    if (views != null) foreach (var v in views) scan(doc.GetViewByUniqueId(v.UniqueId));

                    if (walls.Count < 1) return "扫描完毕：未找到有效墙板。";
                    // 第二道模型级互斥门禁：即使Step9来自旧版本，只要楼板拼缝钢板的完整轮廓
                    // 侵入任一墙顶/墙底连接带，就主动删除，避免两套连接在同一位置共存。
                    var conflictingSlabPlates = allPlatesGlobal
                        .Where(p => string.IsNullOrWhiteSpace(p.LayoutSourceWallUid)
                            && walls.Values.Any(w => SlabPlateConflictsWithWallInterface(p, w)))
                        .ToList();
                    foreach (EbSlabPlate plate in conflictingSlabPlates)
                    {
                        doc.RemoveElement(plate);
                        prunedSlabCollisions++;
                    }
                    if (prunedSlabCollisions > 0)
                    {
                        var removedIds = new HashSet<string>(conflictingSlabPlates.Select(p => p.UniqueId));
                        allPlatesGlobal.RemoveAll(p => removedIds.Contains(p.UniqueId));
                        ReportProgress(8, $"已清理 {prunedSlabCollisions} 个侵入墙—板连接区的楼板拼缝钢板");
                    }
                    ReportProgress(10, $"已读取 {walls.Count} 片墙、{slabs.Count} 块楼板和 {allHoles.Count} 个洞口");

                    if (!incremental && existingStep10.Count > 0)
                    {
                        ReportProgress(12, $"正在替换既有墙—板—墙连接，共 {existingStep10.Count} 个构件");
                        foreach (DbElement element in existingStep10) doc.RemoveElement(element);
                        existingStep10.Clear();
                    }
                    // 墙底补布依赖两侧楼板、下墙和其他节点。先移除旧的补布，再用本次界面重算。
                    foreach (var element in existingStep10.Where(e => IsUpperWallSlabAssembly(GetLayoutAssemblyId(e))).ToList())
                    {
                        doc.RemoveElement(element);
                        existingStep10.Remove(element);
                    }

                    // 楼板按标高预分组
                    var slabsByElev = new Dictionary<double, List<EbSlab>>();
                    foreach (var s in slabs.Values)
                    {
                        double key = Math.Round(s.Elevation / 50.0) * 50.0;
                        if (!slabsByElev.ContainsKey(key)) slabsByElev[key] = new List<EbSlab>();
                        slabsByElev[key].Add(s);
                    }

                    // 墙按底标高预分组
                    var wallsByBotElev = new Dictionary<double, List<EbWallPanel>>();
                    foreach (var w in walls.Values)
                    {
                        double key = Math.Round(w.BotBaseElev / 100.0) * 100.0;
                        if (!wallsByBotElev.ContainsKey(key)) wallsByBotElev[key] = new List<EbWallPanel>();
                        wallsByBotElev[key].Add(w);
                    }

                    // 洞口精确归属到共线、同层且投影相交的墙板。窗洞属于连接禁布区；
                    // 门洞墙肢同样需要避让，但门洞投影在双侧楼板条件下另建跨洞连接。
                    var holesByWall = new Dictionary<string, List<EbWallHole>>();
                    foreach (var wall in walls.Values)
                    {
                        var hosted = allHoles.Where(h => HoleBelongsToWall(h, wall)).ToList();
                        holesByWall[wall.UniqueId] = hosted;
                    }

                    var supportPlan = PlanSlabSupports(walls.Values, slabs.Values, holesByWall,
                        Math.Max(lW, strW), leg, gE, gD);
                    int count = 0, openingAvoided = 0, doorOpeningBridges = 0, shortWallFallback = 0, constrainedSingleStations = 0,
                        incompleteWallLimbs = 0, incrementalSkipped = 0;
                    HashSet<string> done = new HashSet<string>();
                    HashSet<string> affectedWalls = new HashSet<string>();
                    HashSet<string> affectedSlabs = new HashSet<string>();
                    var insufficientLimbDetails = new List<string>();
                    // A planned slab station may serve only the slab. Keep the
                    // door dimensions until the upper wall has a confirmed joint.
                    var plannedLimbDetails = new Dictionary<string,List<string>>();

                    int processedWalls = 0;
                    foreach (var lowWall in walls.Values)
                    {
                        processedWalls++;
                        if (processedWalls == 1 || processedWalls % 4 == 0)
                            ReportProgress(10 + (int)(55.0 * processedWalls / Math.Max(1, walls.Count)),
                                $"正在计算墙肢候选区 {processedWalls}/{walls.Count}");
                        DbPt L1 = lowWall.ConPts[0]; DbPt L2 = lowWall.ConPts[lowWall.ConPts.Count - 2];
                        double wLen = GMath.Distance2D(L1, L2);
                        if (wLen < 1.0) continue;

                        DbPt dirW = GetDir(L1, L2);
                        DbPt normLeft = new DbPt(-dirW.Y, dirW.X, 0);
                        DbPt nInner = (lowWall.NotchSide == NotchSideType.左侧) ? normLeft : new DbPt(-normLeft.X, -normLeft.Y, 0);
                        DbPt nOuter = new DbPt(-nInner.X, -nInner.Y, 0);
                        var criticalEdgeOffsets = new List<double> { 0.0, wLen };

                        // 找上层墙 + 收集所有上层墙板拼缝排除区（用预建字典 O(1)查找）
                        EbWallPanel upWall = null;
                        List<EbWallPanel> upperWalls = new List<EbWallPanel>();
                        List<Tuple<double, double>> upperSeamZones = new List<Tuple<double, double>>();
                        double targetBotKey = Math.Round(lowWall.TopBaseElev / 100.0) * 100.0;
                        for (double dk = -500.0; dk <= 500.0; dk += 100.0)
                        {
                            if (!wallsByBotElev.TryGetValue(targetBotKey + dk, out var cands)) continue;
                            foreach (var w in cands)
                            {
                                if (w == lowWall) continue;
                                DbPt U1 = w.ConPts[0]; DbPt U2 = w.ConPts[w.ConPts.Count - 2];
                                if (GMath.Distance2D(U1, U2) < 1.0) continue;
                                DbPt dirU = GetDir(U1, U2);
                                if (Math.Abs(dirW.X * dirU.X + dirW.Y * dirU.Y) < 0.95) continue;
                                double latDist = Math.Abs((U1.X - L1.X) * normLeft.X + (U1.Y - L1.Y) * normLeft.Y);
                                if (latDist > 200.0) continue;

                                double projU1 = (U1.X - L1.X) * dirW.X + (U1.Y - L1.Y) * dirW.Y;
                                double projU2 = (U2.X - L1.X) * dirW.X + (U2.Y - L1.Y) * dirW.Y;
                                double uMin = Math.Min(projU1, projU2);
                                double uMax = Math.Max(projU1, projU2);
                                if (Math.Min(wLen, uMax) - Math.Max(0, uMin) > 100.0)
                                {
                                    if (upWall == null) upWall = w;
                                    if (!upperWalls.Any(x => x.UniqueId == w.UniqueId)) upperWalls.Add(w);
                                    double seamMargin = CompositeJointClearance.Margin(Math.Max(lW, strW), gE);
                                    if (uMin > 10)
                                    {
                                        upperSeamZones.Add(new Tuple<double, double>(uMin - seamMargin, uMin + seamMargin));
                                        criticalEdgeOffsets.Add(uMin);
                                    }
                                    if (uMax < wLen - 10)
                                    {
                                        upperSeamZones.Add(new Tuple<double, double>(uMax - seamMargin, uMax + seamMargin));
                                        criticalEdgeOffsets.Add(uMax);
                                    }
                                }
                            }
                        }

                        // 补充同层墙板的内部拼缝。某些智能划分结果会让相邻墙板边界投影到
                        // 当前墙板内部，仅检查当前墙板自身端点会漏掉这类错缝。
                        double peerSeamMargin = CompositeJointClearance.Margin(Math.Max(lW, strW), gE);
                        foreach (EbWallPanel peer in walls.Values)
                        {
                            if (peer.UniqueId == lowWall.UniqueId || peer.ConPts.Count < 2) continue;
                            if (Math.Abs(peer.BotBaseElev - lowWall.BotBaseElev) > 10.0
                                || Math.Abs(peer.TopBaseElev - lowWall.TopBaseElev) > 500.0) continue;
                            DbPt peerDir = GetDir(peer.ConPts[0], peer.ConPts[peer.ConPts.Count - 2]);
                            if (Math.Abs(dirW.X * peerDir.X + dirW.Y * peerDir.Y) < 0.95) continue;
                            if (DistanceToWallAxis(peer.ConPts[0], lowWall) > 200.0) continue;
                            foreach (DbPt endPoint in new[] { peer.ConPts[0], peer.ConPts[peer.ConPts.Count - 2] })
                            {
                                double seam = (endPoint.X - L1.X) * dirW.X + (endPoint.Y - L1.Y) * dirW.Y;
                                if (seam <= 10.0 || seam >= wLen - 10.0) continue;
                                upperSeamZones.Add(new Tuple<double, double>(seam - peerSeamMargin, seam + peerSeamMargin));
                                criticalEdgeOffsets.Add(seam);
                            }
                        }

                        double elevKey = Math.Round(lowWall.TopBaseElev / 50.0) * 50.0;
                        List<EbSlab> nearSlabs = new List<EbSlab>();
                        for (double dk = -500.0; dk <= 500.0; dk += 50.0)
                            if (slabsByElev.TryGetValue(elevKey + dk, out var grp)) nearSlabs.AddRange(grp);
                        nearSlabs = nearSlabs.Where(s => Math.Abs(s.Elevation - lowWall.TopBaseElev) < 500.0).ToList();

                        currentSourceWallUid = lowWall.UniqueId;
                        currentLayoutSignature = BuildLayoutSignature(lowWall, upperWalls,
                            holesByWall, nearSlabs, strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD);
                        supportPlan.ByWall.TryGetValue(lowWall.UniqueId, out var plannedSupports);
                        if (plannedSupports != null)
                            currentLayoutSignature += SupportSignature(plannedSupports);
                    currentLayoutSignature += "|" + string.Join("/", new[] { strW,strH,lW,leg,thick,boltD,edge,gE,gD,holeD }
                        .Select(value => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                        currentUpperWallUid = "";
                        currentAssemblyId = "";

                        if (incremental)
                        {
                            List<DbElement> previous = existingStep10
                                .Where(e => string.Equals(GetLayoutSourceWallUid(e), lowWall.UniqueId, StringComparison.Ordinal))
                                .ToList();
                            bool unchanged = previous.Count > 0
                                && previous.All(e => string.Equals(CompleteConnectionOwnership.LayoutOnly(GetLayoutSignature(e)), currentLayoutSignature, StringComparison.Ordinal))
                                && HasCompleteThroughAssembly(previous)
                                && (doc.IsPreview || quickMode || !previous.Any(IsLightweightElement));
                            if (unchanged)
                            {
                                foreach (string upperUid in previous.Where(e => !GetLayoutAssemblyId(e).StartsWith(AssemblyDoorOpeningBridge + ":", StringComparison.Ordinal))
                                    .Select(GetLayoutUpperWallUid).Where(x => !string.IsNullOrWhiteSpace(x)))
                                    completedThroughUpperWalls.Add(upperUid);
                                incrementalSkipped++;
                                continue;
                            }
                            foreach (DbElement oldElement in previous)
                            {
                                doc.RemoveElement(oldElement);
                                existingStep10.Remove(oldElement);
                            }
                        }

                        // 楼梯间：无楼板但上下墙都存在 → 内外侧对称布置直钢板
                        if (nearSlabs.Count == 0)
                        {
                            SetSlabOwners();
                            currentUpperWallUid = upWall?.UniqueId ?? "";
                            if (upWall == null) continue;

                            double stairBoltStep = strW * 0.6;
                            double stairMinEndWall = Math.Ceiling((165.0 + stairBoltStep / 2.0) / 10.0) * 10.0;
                            double stairMinEnd = stairMinEndWall;

                            List<double> stairOffs = new List<double>();
                            if (wLen < strW + 100.0) continue;
                            if (MinimumWallJointGroups(wLen) == 1) { stairOffs.Add(wLen / 2.0); }
                            else if (wLen <= 2 * stairMinEnd) { continue; }
                            else
                            {
                                double stairAvail = wLen - 2 * stairMinEnd;
                                int stairN = 1;
                                if (stairAvail > 1500.0) stairN = (int)Math.Ceiling(stairAvail / 1500.0);
                                double stairStep = stairAvail / stairN;
                                for (int k = 0; k <= stairN; k++) stairOffs.Add(stairMinEnd + k * stairStep);
                            }

                            View stairTargetV = vMap[lowWall.UniqueId];
                            affectedWalls.Add(lowWall.UniqueId);
                            affectedWalls.Add(upWall.UniqueId);

                            foreach (double off in stairOffs)
                            {
                                if (off < 50 || off > wLen - 50) continue;
                                DbPt stairWallC = new DbPt(L1.X + dirW.X * off, L1.Y + dirW.Y * off, 0);
                                var stairUpper = FindUpperWallAtPoint(upperWalls, stairWallC);
                                if(stairUpper==null)continue;
                                if(!NoSlabStationFits(stairWallC,lowWall,holesByWall,strW)||!NoSlabStationFits(stairWallC,stairUpper,holesByWall,strW))continue;
                                currentUpperWallUid=stairUpper.UniqueId;
                                DbPt stairInner = new DbPt(stairWallC.X + nInner.X * (lowWall.Thickness / 2.0), stairWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                DbPt stairOuter = new DbPt(stairWallC.X + nOuter.X * (lowWall.Thickness / 2.0), stairWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                double stairElev = lowWall.TopBaseElev;

                                AddLongStraightPlate(stairTargetV, stairInner, dirW, nOuter, stairElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                AddLongStraightPlate(stairTargetV, stairOuter, dirW, nInner, stairElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                completedThroughUpperWalls.Add(stairUpper.UniqueId);
                                count++;
                            }
                            continue;
                        }

                        double boltStep = strW * 0.6;
                        double minEndWall = Math.Ceiling((165.0 + boltStep / 2.0) / 10.0) * 10.0;
                        double minEndSlab = Math.Ceiling((150.0 + boltStep / 2.0) / 10.0) * 10.0;
                        double minEnd = Math.Max(minEndWall, minEndSlab);

                        double connectionPlateWidth = Math.Max(lW, strW);
                        double slabSeamHalfWidth = CompositeJointClearance.Margin(connectionPlateWidth, gE);
                        var validSegs = CompositeJointClearance.Seats(0, wLen, slabSeamHalfWidth).ToList();
                        List<Tuple<double, double>> exclusionZones = new List<Tuple<double, double>>();
                        List<Tuple<double, double>> slabSeamCollisionZones = new List<Tuple<double, double>>();
                        List<double> slabSeamOffsets = new List<double>();

                        foreach (var slab in nearSlabs)
                        {
                            for (int i = 0; i < 4; i++)
                            {
                                if (i >= slab.ConPts.Count) break;
                                DbPt pSlabCorner = slab.ConPts[i];
                                double crossDist = Math.Abs((pSlabCorner.X - L1.X) * normLeft.X + (pSlabCorner.Y - L1.Y) * normLeft.Y);
                                if (crossDist < lowWall.Thickness + 200.0)
                                {
                                    double proj = (pSlabCorner.X - L1.X) * dirW.X + (pSlabCorner.Y - L1.Y) * dirW.Y;
                                    if (proj > 0 && proj < wLen)
                                    {
                                        // 从楼板实体边退让整组宽度的一半、凹槽和净距。
                                        slabSeamCollisionZones.Add(new Tuple<double, double>(
                                            proj - slabSeamHalfWidth, proj + slabSeamHalfWidth));
                                        slabSeamOffsets.Add(proj);
                                    }
                                }
                            }
                        }
                        // 门洞墙肢和普通站位共用一套板缝约束。
                        exclusionZones.AddRange(slabSeamCollisionZones);

                        // 收集所有上层墙洞口范围：完整切出墙肢。普通墙肢连接不得落入洞口；
                        // 门洞投影满足双侧楼板时，在后续独立生成跨洞节点。
                        List<Tuple<double, double>> doorZones = new List<Tuple<double, double>>();
                        var doorHosts=new HashSet<string>();
                        foreach (EbWallPanel candidateUpperWall in upperWalls)
                        {
                            List<EbWallHole> nearHoles = null;
                            holesByWall.TryGetValue(candidateUpperWall.UniqueId, out nearHoles);
                            if (nearHoles != null)
                            {
                                foreach (EbWallHole hole in nearHoles)
                                {
                                    double hProj0 = (hole.ConPts[0].X - L1.X) * dirW.X + (hole.ConPts[0].Y - L1.Y) * dirW.Y;
                                    double hProj1 = (hole.ConPts[1].X - L1.X) * dirW.X + (hole.ConPts[1].Y - L1.Y) * dirW.Y;
                                    double hMin = Math.Max(0.0, Math.Min(hProj0, hProj1));
                                    double hMax = Math.Min(wLen, Math.Max(hProj0, hProj1));
                                    if (hMax - hMin > 10.0 && hole.IsDoor)
                                    {
                                        double plateHalfWidth = Math.Max(lW, strW) / 2.0;
                                        // 洞口属于墙板真实边缘。只有目标站位与洞口冲突时才避让，
                                        // 避让后保证钢板边缘距洞口边缘不小于100mm。
                                        double openingMargin = plateHalfWidth + 100.0;
                                        exclusionZones.Add(new Tuple<double, double>(hMin - openingMargin, hMax + openingMargin));
                                        criticalEdgeOffsets.Add(hMin);
                                        criticalEdgeOffsets.Add(hMax);
                                        doorZones.Add(new Tuple<double, double>(hMin, hMax));
                                        doorHosts.Add(candidateUpperWall.UniqueId);
                                        openingAvoided++;
                                    }
                                }
                            }
                        }
                        // 上层墙板拼缝排除区
                        exclusionZones.AddRange(upperSeamZones);

                        if (plannedSupports != null)
                        {
                            foreach (var station in plannedSupports)
                            {
                                var point = new DbPt(L1.X + dirW.X * station.Offset, L1.Y + dirW.Y * station.Offset, 0);
                                var inside = lowWall.NotchSide == NotchSideType.左侧 ? station.Left : station.Right;
                                var outside = lowWall.NotchSide == NotchSideType.左侧 ? station.Right : station.Left;
                                var slab = inside ?? outside;
                                SetSlabOwners(inside, outside);
                                affectedWalls.Add(lowWall.UniqueId);
                                foreach (var owner in station.Slabs) affectedSlabs.Add(owner.UniqueId);
                                if (station.Upper != null)
                                {
                                    affectedWalls.Add(station.Upper.UniqueId);
                                    AddThroughAssembly(vMap[lowWall.UniqueId], point, dirW, nInner, nOuter, lowWall.Thickness,
                                        inside != null, outside != null, slab.Elevation, slab.Thickness,
                                        strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD, station.Upper);
                                }
                                else if (inside != null && outside != null && FindDoorBridgeHost(upperWalls, holesByWall,
                                    point, Math.Max(lW, strW) / 2 + gE) is EbWallPanel doorWall)
                                {
                                    AddDoorOpeningBridgeAssembly(vMap[lowWall.UniqueId], point, dirW, nInner, nOuter,
                                        lowWall.Thickness, slab.Elevation, slab.Thickness, lW, leg, thick, boltD, edge, gE, gD, holeD, doorWall);
                                    doorOpeningBridges++;
                                }
                                else
                                {
                                    AddRoofAssembly(vMap[lowWall.UniqueId], point, dirW, nInner, nOuter, lowWall.Thickness,
                                        inside != null, outside != null, slab.Elevation, slab.Thickness,
                                        lW, leg, thick, boltD, edge, gE, gD, holeD);
                                }
                                count++;
                            }
                        }

                        var jointCuts = slabSeamOffsets.Concat(upperSeamZones.Select(t => (t.Item1 + t.Item2) / 2)).ToArray();

                        validSegs = SubtractStationExclusions(

                            CompositeJointClearance.Seats(0, wLen, slabSeamHalfWidth, jointCuts), exclusionZones);

                        // 短墙回退只能落在真实剩余墙肢中点，绝不再使用可能位于洞口中的整墙中点。
                        double minimumFootprint = Math.Max(Math.Max(lW, strW), 2.0 * edge + boltD) + 200.0;
                        // validSegs already excludes plate half-width and opening clearance:
                        // these are feasible CENTER intervals, not raw wall-limb lengths.
                        // Requiring another full footprint here rejects valid 500 mm limbs.
                        var safeDoorOffsets = BuildDoorLimbCenteredOffsets(doorZones, validSegs, wLen, Math.Max(lW,strW))
                            .Where(off=>HasRequiredEdgeClearance(off,criticalEdgeOffsets,Math.Max(lW,strW))
                                && doorZones.All(d=>Math.Abs(off-d.Item1)>=minEnd && Math.Abs(off-d.Item2)>=minEnd)).ToList();
                        var eligibleSegs = doorZones.Count == 0 ? validSegs : validSegs
                            .Where(seg=>safeDoorOffsets.Any(off=>off>=seg.Item1 && off<=seg.Item2)).ToList();
                        if (doorZones.Count>0 && eligibleSegs.Count==0)
                        {
                            var lengths=new List<double>();
                            double endOfOpening=0;
                            foreach(var zone in doorZones.OrderBy(z=>z.Item1))
                            {
                                if(zone.Item1>endOfOpening+0.001)lengths.Add(zone.Item1-endOfOpening);
                                endOfOpening=Math.Max(endOfOpening,zone.Item2);
                            }
                            if(wLen>endOfOpening+0.001)lengths.Add(wLen-endOfOpening);
                            string detail=DescribeWall(lowWall)+"。沿下墙轴线扣除门洞后，剩余墙段 "+
                                (lengths.Count==0?"0":string.Join("、",lengths.Select(n=>n.ToString("0.##"))))+
                                " mm。按当前钢板和边距参数，所需宽度 "+minimumFootprint.ToString("0.##")+
                                " mm。核对洞口位置、板缝及螺栓端距。";
                            if(plannedSupports==null)
                            {
                                incompleteWallLimbs++;
                                insufficientLimbDetails.Add(detail);
                            }
                            else foreach(var id in doorHosts)
                            {
                                if(!plannedLimbDetails.TryGetValue(id,out var details))
                                    plannedLimbDetails[id]=details=new List<string>();
                                details.Add(detail);
                            }
                        }
                        bool geometricallyShort = doorZones.Count > 0 && safeDoorOffsets.Count == 1;
                        List<double> shortOffsets = geometricallyShort
                            ? safeDoorOffsets
                            : null;
                        // 旧逻辑在进入“短墙”分支后固定只读取 shortOffsets[0]，即使算法已经
                        // 找到两个安全站位也会丢掉第二个。只有确实不足两个站位时才允许单组回退。
                        if (plannedSupports == null && geometricallyShort && shortOffsets.Count < 2)
                        {
                            if (shortOffsets.Count > 0)
                            {
                                double midOff = shortOffsets[0];
                                if (!HasRequiredEdgeClearance(midOff, criticalEdgeOffsets, Math.Max(lW, strW))) continue;
                                DbPt midPt = new DbPt(L1.X + dirW.X * midOff, L1.Y + dirW.Y * midOff, 0);
                                EbSlab midI = GetSlabAt(nearSlabs, midPt, nInner, lowWall.Thickness);
                                EbSlab midO = GetSlabAt(nearSlabs, midPt, nOuter, lowWall.Thickness);
                                SetSlabOwners(midI, midO);
                                EbSlab midRef = midI ?? midO;
                                if (midRef != null)
                                {
                                    string midK = Math.Round(midPt.X, 0).ToString() + "_" + Math.Round(midPt.Y, 0).ToString() + "_" + Math.Round(midRef.Elevation, 0).ToString();
                                    if (!done.Contains(midK))
                                    {
                                        done.Add(midK);
                                        double midST = midRef.Thickness, midEL = midRef.Elevation;
                                        DbPt midInner = new DbPt(midPt.X + nInner.X * (lowWall.Thickness / 2.0), midPt.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                        DbPt midOuter = new DbPt(midPt.X + nOuter.X * (lowWall.Thickness / 2.0), midPt.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                        View midTV = vMap[lowWall.UniqueId];
                                        affectedWalls.Add(lowWall.UniqueId);
                                        EbWallPanel midUpper = FindUpperWallAtPoint(upperWalls, midPt);
                                        if (midI != null) affectedSlabs.Add(midI.UniqueId);
                                        if (midO != null) affectedSlabs.Add(midO.UniqueId);
                                        if (midUpper == null)
                                        {
                                            AddRoofAssembly(midTV, midPt, dirW, nInner, nOuter, lowWall.Thickness,
                                                midI != null, midO != null, midEL, midST, lW, leg,
                                                thick, boltD, edge, gE, gD, holeD);
                                            count++;
                                        }
                                        else
                                        {
                                            // 主布置始终以当前下层墙板为责任单元。短墙肢只能容纳
                                            // 一组时也必须立即建立完整的墙—板—墙节点，不得丢给后置补布。
                                            AddThroughAssembly(midTV, midPt, dirW, nInner, nOuter, lowWall.Thickness,
                                                midI != null, midO != null, midEL, midST,
                                                strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD, midUpper);
                                            affectedWalls.Add(midUpper.UniqueId);
                                            count++;
                                        }
                                        shortWallFallback++;
                                    }
                                }
                            }
                        }

                        validSegs = eligibleSegs;

                        if (plannedSupports == null && doorZones.Count == 0)
                        {
                            // ====================================================
                            // 无门洞 或 非双面楼板：保持原有间距算法
                            // ====================================================
                            // 实际墙板超过常规运输上限2700mm时，不论层间墙还是无上层墙的
                            // 顶层墙，均按相邻每块楼板与墙板的有效重合段1/4、3/4布置；
                            // 左右两侧楼板的相同站位只生成一次。节点构造仍由后续实际上层墙
                            // 判断决定：层间采用墙—板—墙组件，顶层采用盖板/L板组件。
                            bool wideTransportWall = wLen > 2700.0 + 1.0;
                            List<double> offsets = wideTransportWall
                                ? BuildWideTransportSlabQuarterOffsets(lowWall, nearSlabs, nInner, nOuter,
                                    jointCuts, Math.Max(lW, strW))
                                : BuildConnectionStationOffsets(
                                    validSegs, wLen, Math.Max(lW, strW), upperWalls.Count > 0,
                                    upperWalls.Count == 0);
                            if (wideTransportWall)
                            {
                                // 极端几何异常时仍退回整墙1/4、3/4，不能让超宽墙完全漏连。
                                if (offsets.Count == 0)
                                    offsets = BuildConnectionStationOffsets(
                                        validSegs, wLen, Math.Max(lW, strW), true, false);
                            }
                            if (offsets.Count == 1) constrainedSingleStations++;

                            foreach (double off in offsets)
                            {
                                if (off < 50 || off > wLen - 50) continue;
                                if (!validSegs.Any(s => off >= s.Item1 && off <= s.Item2)) continue;
                                DbPt pWallC = new DbPt(L1.X + dirW.X * off, L1.Y + dirW.Y * off, 0);

                                EbSlab slabInner = GetSlabAt(nearSlabs, pWallC, nInner, lowWall.Thickness);
                                EbSlab slabOuter = GetSlabAt(nearSlabs, pWallC, nOuter, lowWall.Thickness);
                                EbWallPanel actualUpper = FindUpperWallAtPoint(upperWalls, pWallC);
                                SetSlabOwners(slabInner, slabOuter);
                                currentUpperWallUid = actualUpper?.UniqueId ?? "";

                                if (slabInner == null && slabOuter == null)
                                {
                                    if (actualUpper != null)
                                    {
                                        if(!NoSlabStationFits(pWallC,lowWall,holesByWall,strW)||!NoSlabStationFits(pWallC,actualUpper,holesByWall,strW))continue;
                                        double noSlabElev = lowWall.TopBaseElev;
                                        DbPt noSlabInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                        DbPt noSlabOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                        View noSlabView = vMap[lowWall.UniqueId];
                                        affectedWalls.Add(lowWall.UniqueId); affectedWalls.Add(actualUpper.UniqueId);
                                        AddLongStraightPlate(noSlabView, noSlabInner, dirW, nOuter, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        AddLongStraightPlate(noSlabView, noSlabOuter, dirW, nInner, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        completedThroughUpperWalls.Add(actualUpper.UniqueId);
                                        count++;
                                    }
                                    continue;
                                }

                                EbSlab refSlab = slabInner ?? slabOuter;
                                string key = Math.Round(pWallC.X, 0).ToString() + "_" + Math.Round(pWallC.Y, 0).ToString() + "_" + Math.Round(refSlab.Elevation, 0).ToString();
                                if (done.Contains(key)) continue; done.Add(key);

                                double sT = refSlab.Thickness;
                                double elev = refSlab.Elevation;
                                DbPt pInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                DbPt pOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                View targetV = vMap[lowWall.UniqueId];

                                affectedWalls.Add(lowWall.UniqueId);
                                if (actualUpper != null) affectedWalls.Add(actualUpper.UniqueId);
                                if (slabInner != null) affectedSlabs.Add(slabInner.UniqueId);
                                if (slabOuter != null) affectedSlabs.Add(slabOuter.UniqueId);

                                if (actualUpper == null)
                                {
                                    AddRoofAssembly(targetV, pWallC, dirW, nInner, nOuter, lowWall.Thickness,
                                        slabInner != null, slabOuter != null, elev, sT, lW, leg,
                                        thick, boltD, edge, gE, gD, holeD);
                                    count++;
                                }
                                else
                                {
                                    // 正常层间节点在当前下层墙板的整墙 1/4、3/4 站位直接生成。
                                    // 只有与墙缝、板缝或洞口冲突时，BuildConnectionStationOffsets 才会
                                    // 在同一片墙板内移到满足钢板边缘净距 100mm 的最近安全点。
                                    AddThroughAssembly(targetV, pWallC, dirW, nInner, nOuter, lowWall.Thickness,
                                        slabInner != null, slabOuter != null, elev, sT,
                                        strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD, actualUpper);
                                    count++;
                                }
                            }
                        }
                        else if (plannedSupports == null && doorZones.Count > 0)
                        {
                            // ====================================================
                            // 带门洞墙板：每个有效短墙肢只设一个居中连接；
                            // 若墙肢中心与板缝禁区冲突，则在该墙肢内移到最近安全位置。
                            // ====================================================
                            foreach (double midOff in geometricallyShort
                                ? Enumerable.Empty<double>()
                                : BuildDoorLimbCenteredOffsets(doorZones, validSegs, wLen, Math.Max(lW, strW)))
                            {
                                if (midOff < 50 || midOff > wLen - 50) continue;
                                if (!HasRequiredEdgeClearance(midOff, criticalEdgeOffsets, Math.Max(lW, strW))) continue;
                                // 墙肢中点与门洞边缘保持安全距离
                                bool tooCloseToDoor = false;
                                foreach (var dz in doorZones)
                                    if (Math.Abs(midOff - dz.Item1) < minEnd || Math.Abs(midOff - dz.Item2) < minEnd)
                                    { tooCloseToDoor = true; break; }
                                if (tooCloseToDoor) continue;
                                DbPt pWallC = new DbPt(L1.X + dirW.X * midOff, L1.Y + dirW.Y * midOff, 0);

                                EbSlab slabInner = GetSlabAt(nearSlabs, pWallC, nInner, lowWall.Thickness);
                                EbSlab slabOuter = GetSlabAt(nearSlabs, pWallC, nOuter, lowWall.Thickness);
                                EbWallPanel actualUpper = FindUpperWallAtPoint(upperWalls, pWallC);
                                SetSlabOwners(slabInner, slabOuter);
                                currentUpperWallUid = actualUpper?.UniqueId ?? "";

                                if (slabInner == null && slabOuter == null)
                                {
                                    if (actualUpper != null)
                                    {
                                        if(!NoSlabStationFits(pWallC,lowWall,holesByWall,strW)||!NoSlabStationFits(pWallC,actualUpper,holesByWall,strW))continue;
                                        double noSlabElev = lowWall.TopBaseElev;
                                        DbPt noSlabInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                        DbPt noSlabOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                        View noSlabView = vMap[lowWall.UniqueId];
                                        affectedWalls.Add(lowWall.UniqueId); affectedWalls.Add(actualUpper.UniqueId);
                                        AddLongStraightPlate(noSlabView, noSlabInner, dirW, nOuter, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        AddLongStraightPlate(noSlabView, noSlabOuter, dirW, nInner, noSlabElev, 0, strW, strH, thick, boltD, edge, lW, leg);
                                        completedThroughUpperWalls.Add(actualUpper.UniqueId);
                                        count++;
                                    }
                                    continue;
                                }

                                EbSlab refSlab = slabInner ?? slabOuter;
                                string key = Math.Round(pWallC.X, 0).ToString() + "_" + Math.Round(pWallC.Y, 0).ToString() + "_" + Math.Round(refSlab.Elevation, 0).ToString();
                                if (done.Contains(key)) continue; done.Add(key);

                                double sT = refSlab.Thickness;
                                double elev = refSlab.Elevation;
                                DbPt pInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                                DbPt pOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                                View targetV = vMap[lowWall.UniqueId];

                                affectedWalls.Add(lowWall.UniqueId);
                                if (actualUpper != null) affectedWalls.Add(actualUpper.UniqueId);
                                if (slabInner != null) affectedSlabs.Add(slabInner.UniqueId);
                                if (slabOuter != null) affectedSlabs.Add(slabOuter.UniqueId);

                                if (actualUpper == null)
                                {
                                    AddRoofAssembly(targetV, pWallC, dirW, nInner, nOuter, lowWall.Thickness,
                                        slabInner != null, slabOuter != null, elev, sT, lW, leg,
                                        thick, boltD, edge, gE, gD, holeD);
                                    count++;
                                }
                                else
                                {
                                    // 带门洞时不使用普通墙的 1/4、3/4 双站位：每个真实墙肢仅取一个居中站位，
                                    // 但该站位仍必须在本次下层墙板遍历中生成，不允许遗漏。
                                    AddThroughAssembly(targetV, pWallC, dirW, nInner, nOuter, lowWall.Thickness,
                                        slabInner != null, slabOuter != null, elev, sT,
                                        strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD, actualUpper, doorLimb: true);
                                    count++;
                                }
                            }

                            // 门洞墙肢按上面的“一肢一组”规则；门洞投影本身若上下层界面两侧
                            // 都有楼板，则按“双侧顶层节点”等价构造补齐：板下左右L板，板面
                            // 一块连续直钢板。该构造跨越下层墙厚，同时承担两块楼板的连接。
                            foreach (double openingOff in BuildDoorOpeningBridgeOffsets(
                                doorZones, jointCuts, wLen, Math.Max(lW, strW)))
                            {
                                if (openingOff < 50.0 || openingOff > wLen - 50.0) continue;
                                if (!CompositeJointClearance.Seats(0, wLen, slabSeamHalfWidth, jointCuts)
                                    .Any(s => openingOff >= s.Item1 && openingOff <= s.Item2)) continue;
                                DbPt openingCenter = new DbPt(
                                    L1.X + dirW.X * openingOff,
                                    L1.Y + dirW.Y * openingOff, 0);
                                EbSlab openingInner = GetSlabAt(nearSlabs, openingCenter, nInner, lowWall.Thickness);
                                EbSlab openingOuter = GetSlabAt(nearSlabs, openingCenter, nOuter, lowWall.Thickness);
                                if (openingInner == null || openingOuter == null) continue;
                                if (openingInner.UniqueId == openingOuter.UniqueId || Math.Abs(openingInner.Elevation - openingOuter.Elevation) > 1.0) continue;
                                EbWallPanel openingUpper = FindUpperWallAtPoint(upperWalls, openingCenter);
                                if (openingUpper == null) continue;

                                string openingKey = Math.Round(openingCenter.X, 0).ToString() + "_"
                                    + Math.Round(openingCenter.Y, 0).ToString() + "_"
                                    + Math.Round(openingInner.Elevation, 0).ToString();
                                if (done.Contains(openingKey)) continue;
                                done.Add(openingKey);

                                SetSlabOwners(openingInner, openingOuter);
                                AddDoorOpeningBridgeAssembly(vMap[lowWall.UniqueId], openingCenter,
                                    dirW, nInner, nOuter, lowWall.Thickness,
                                    openingInner.Elevation, openingInner.Thickness,
                                    lW, leg, thick, boltD, edge, gE, gD, holeD, openingUpper);
                                affectedWalls.Add(lowWall.UniqueId);
                                affectedWalls.Add(openingUpper.UniqueId);
                                affectedSlabs.Add(openingInner.UniqueId);
                                affectedSlabs.Add(openingOuter.UniqueId);
                                count++;
                                doorOpeningBridges++;
                            }
                        }
                    }

                    // 上层墙板只做“零连接漏布”的最后兜底。正常站位已由上面
                    // 的每片下层墙板按整墙 1/4、3/4 生成；不得再用上层墙全局站位
                    // 覆盖主布置，否则上下墙划分不一致时会丢失某片下层墙的连接。
                    int alignmentRepairs = 0;
                    double modelBase = walls.Values.Min(w => w.BotBaseElev);
                    foreach (EbWallPanel upper in walls.Values
                        .Where(w => w.BotBaseElev > modelBase + 10.0
                            && !completedThroughUpperWalls.Contains(w.UniqueId)).ToList())
                    {
                        DbPt u0 = upper.ConPts[0], u1 = upper.ConPts[upper.ConPts.Count - 2];
                        DbPt uDir = GetDir(u0, u1);
                        var lowerCandidates = walls.Values
                            .Where(w => w.UniqueId != upper.UniqueId && Math.Abs(w.TopBaseElev - upper.BotBaseElev) <= 500.0)
                            .Where(w => !supportPlan.ByWall.ContainsKey(w.UniqueId))
                            .Where(w => w.ConPts.Count >= 2)
                            .Select(w => new
                            {
                                Wall = w,
                                Dot = Math.Abs(GetDir(w.ConPts[0], w.ConPts[w.ConPts.Count - 2]).X * uDir.X
                                    + GetDir(w.ConPts[0], w.ConPts[w.ConPts.Count - 2]).Y * uDir.Y),
                                AxisDistance = DistanceToWallAxis(u0, w)
                            })
                            .Where(x => x.Dot >= 0.95 && x.AxisDistance <= 200.0)
                            .OrderBy(x => x.AxisDistance)
                            .ToList();
                        double upperLength = GMath.Distance2D(u0, u1);
                        if (upperLength < 1.0 || lowerCandidates.Count == 0) continue;
                        List<EbSlab> upperLevelSlabs = slabs.Values
                            .Where(s => Math.Abs(s.Elevation - upper.BotBaseElev) < 500.0).ToList();
                        List<double> plannedUpperOffsets = BuildUpperWallInterfaceOffsets(
                            upper, lowerCandidates.Select(x => x.Wall), upperLevelSlabs,
                            holesByWall, Math.Max(lW, strW));
                        var assignedUpperOffsets = new HashSet<int>();

                        foreach (var lowerCandidate in lowerCandidates)
                        {
                            EbWallPanel low = lowerCandidate.Wall;
                            DbPt l0 = low.ConPts[0], l1 = low.ConPts[low.ConPts.Count - 2];
                            double lowLength = GMath.Distance2D(l0, l1);
                            if (lowLength < 1.0) continue;
                            DbPt dW = GetDir(l0, l1);
                            DbPt left = new DbPt(-dW.Y, dW.X, 0);
                            DbPt inner = low.NotchSide == NotchSideType.左侧 ? left : new DbPt(-left.X, -left.Y, 0);
                            DbPt outer = new DbPt(-inner.X, -inner.Y, 0);

                            double up0 = (u0.X - l0.X) * dW.X + (u0.Y - l0.Y) * dW.Y;
                            double up1 = (u1.X - l0.X) * dW.X + (u1.Y - l0.Y) * dW.Y;
                            double overlapStart = Math.Max(0.0, Math.Min(up0, up1));
                            double overlapEnd = Math.Min(lowLength, Math.Max(up0, up1));
                            if (overlapEnd - overlapStart < 1.0) continue;

                            double slabKey = Math.Round(low.TopBaseElev / 50.0) * 50.0;
                            List<EbSlab> repairSlabs = new List<EbSlab>();
                            for (double dk = -500.0; dk <= 500.0; dk += 50.0)
                                if (slabsByElev.TryGetValue(slabKey + dk, out var group)) repairSlabs.AddRange(group);
                            repairSlabs = repairSlabs.Where(s => Math.Abs(s.Elevation - low.TopBaseElev) < 500.0).Distinct().ToList();
                            View targetView = vMap[low.UniqueId];
                            currentSourceWallUid = low.UniqueId;
                            currentLayoutSignature = BuildLayoutSignature(low, new[] { upper }, holesByWall,
                                repairSlabs, strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD);
                            int repairedHere = 0;
                            var interfaceOffsets = plannedUpperOffsets
                                .Select((upperOff, index) => new { UpperOffset = upperOff, Index = index,
                                    Point = new DbPt(u0.X + uDir.X * upperOff, u0.Y + uDir.Y * upperOff, 0) })
                                .Where(x => !assignedUpperOffsets.Contains(x.Index))
                                .Select(x => new { x.Index, x.Point,
                                    LowerOffset = (x.Point.X - l0.X) * dW.X + (x.Point.Y - l0.Y) * dW.Y })
                                .Where(x => x.LowerOffset >= overlapStart + CompositeJointClearance.Margin(Math.Max(lW, strW), gE) - 1e-6
                                    && x.LowerOffset <= overlapEnd - CompositeJointClearance.Margin(Math.Max(lW, strW), gE) + 1e-6
                                    && IsPointOnWallBand(x.Point, low))
                                .ToList();
                            int existingInterfaceAssemblies = existingStep10
                                .Where(e => string.Equals(GetLayoutSourceWallUid(e), low.UniqueId, StringComparison.Ordinal)
                                    && string.Equals(GetLayoutUpperWallUid(e), upper.UniqueId, StringComparison.Ordinal))
                                .Select(GetLayoutAssemblyId)
                                .Where(id => !string.IsNullOrWhiteSpace(id))
                                .Distinct(StringComparer.Ordinal)
                                .Count();
                            if (existingInterfaceAssemblies >= interfaceOffsets.Count
                                && interfaceOffsets.Count > 0)
                            {
                                completedThroughUpperWalls.Add(upper.UniqueId);
                                continue;
                            }
                            if (existingInterfaceAssemblies > 0)
                            {
                                var incompleteExisting = existingStep10
                                    .Where(e => string.Equals(GetLayoutSourceWallUid(e), low.UniqueId, StringComparison.Ordinal)
                                        && string.Equals(GetLayoutUpperWallUid(e), upper.UniqueId, StringComparison.Ordinal))
                                    .ToList();
                                foreach (DbElement oldElement in incompleteExisting)
                                {
                                    doc.RemoveElement(oldElement);
                                    existingStep10.Remove(oldElement);
                                }
                            }
                            foreach (var planned in interfaceOffsets)
                            {
                                double off = planned.LowerOffset;
                                DbPt center = planned.Point;
                                if (!IsPointOnWallBand(center, upper)) continue;
                                EbSlab slabI = GetSlabAt(repairSlabs, center, inner, low.Thickness);
                                EbSlab slabO = GetSlabAt(repairSlabs, center, outer, low.Thickness);
                                SetSlabOwners(slabI, slabO);
                                EbSlab slabRef = slabI ?? slabO;
                                if (slabRef == null) continue;
                                AddThroughAssembly(targetView, center, dW, inner, outer, low.Thickness,
                                    slabI != null, slabO != null, slabRef.Elevation, slabRef.Thickness,
                                    strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD, upper);
                                affectedWalls.Add(low.UniqueId); affectedWalls.Add(upper.UniqueId);
                                if (slabI != null) affectedSlabs.Add(slabI.UniqueId);
                                if (slabO != null) affectedSlabs.Add(slabO.UniqueId);
                                count++; alignmentRepairs++; repairedHere++;
                                assignedUpperOffsets.Add(planned.Index);
                            }
                            // 不在此处break：其余计划站位可能由另一片下层墙承接，但每个上层站位只生成一次。
                        }
                    }

                    var wallBaseNodes = new SlicingNodeDimensions
                    {
                        CompositeLWidth = lW, CompositeLeg = leg, PlateThickness = thick, BoltDiameter = boltD,
                        EdgeDistance = edge, GrooveExtension = gE, GrooveDepth = gD, HoleDepth = holeD
                    };
                    var wallBaseCounts = PlaceUpperWallSlabConnections(walls.Values.ToList(), slabs.Values.ToList(),
                        holesByWall, vMap, wallBaseNodes, affectedWalls, affectedSlabs);
                    int wallBaseCount = wallBaseCounts.Values.Sum();
                    count += wallBaseCount;
                    int omittedDoorLimbs = 0;
                    var omittedUpperWalls = new HashSet<string>();
                    if (lightweightLayout)
                    {
                        var assemblies = new[] { doc.ActiveView2D }.Concat(views ?? Enumerable.Empty<View>())
                            .Where(view => view != null).SelectMany(view => doc.GetElements(view))
                            .Where(e => !string.IsNullOrWhiteSpace(GetLayoutAssemblyId(e)))
                            .GroupBy(e => e.UniqueId).Select(group => group.First()).ToList();
                        if (assemblies.Count>0)
                        {
                            var installed = new HashSet<string>(assemblies.Where(e => !IsLightweightElement(e)).Select(GetLayoutAssemblyId));
                            var skipped = FindUnplaceableDoorLimbAssemblies(assemblies.OfType<EbVerticalLPlate>(), installed, rejectOtherConflicts: !doc.IsPreview);
                            foreach (var element in assemblies.Where(e => skipped.Contains(GetLayoutAssemblyId(e))))
                            {
                                omittedUpperWalls.Add(GetLayoutUpperWallUid(element));
                                doc.RemoveElement(element);
                            }
                            omittedDoorLimbs = skipped.Count;
                        }
                    }
                    if (assemblyParts.Count!=0) throw new InvalidOperationException("连接组缺少配对钢板。");
                    lightweightLayout = quickMode || doc.IsPreview;

                    double globalBase = walls.Values.Min(w => w.BotBaseElev);
                    var missingUpperWalls = walls.Values
                        .Where(w => w.BotBaseElev > globalBase + 10.0)
                        .Where(w => !completedThroughUpperWalls.Contains(w.UniqueId))
                        .Where(w => !wallBaseCounts.ContainsKey(w.UniqueId))
                        .Where(w => !omittedUpperWalls.Contains(w.UniqueId))
                        .Select(w => w.UniqueId).Distinct().ToList();

                    foreach(var detail in missingUpperWalls.Where(plannedLimbDetails.ContainsKey)
                        .SelectMany(id=>plannedLimbDetails[id]).Distinct())
                    {
                        incompleteWallLimbs++;
                        insufficientLimbDetails.Add(detail);
                    }
                    string supportWarning = supportPlan.Shortages.Count > 0
                        ? "\n下列板边的完整支承节点不足两处\n" + string.Join("\n", supportPlan.Shortages) : "";
                    var wallParts = vMap.Values.Distinct().SelectMany(doc.GetElements)
                        .OfType<EbVerticalLPlate>().GroupBy(p => p.UniqueId).Select(g => g.First());
                    var upperCounts = wallParts.Where(p => p.LayoutAssemblyId.StartsWith(AssemblySingleInterstory + ":", StringComparison.Ordinal) ||
                        p.LayoutAssemblyId.StartsWith(AssemblyDoubleInterstory + ":", StringComparison.Ordinal))
                        .GroupBy(p => p.LayoutUpperWallUid).Where(g => !string.IsNullOrWhiteSpace(g.Key))
                        .ToDictionary(g => g.Key, g => g.Select(p => p.LayoutAssemblyId).Distinct().Count());
                    foreach (var baseCount in wallBaseCounts)
                        upperCounts[baseCount.Key] = (upperCounts.TryGetValue(baseCount.Key, out int existingBase) ? existingBase : 0) + baseCount.Value;
                    var deficient = upperCounts.Where(p => walls.TryGetValue(p.Key, out var w) && p.Value < MinimumWallJointGroups(w.WallLength))
                        .Select(p => DescribeWall(walls[p.Key]) + $"，已布 {p.Value}/{MinimumWallJointGroups(walls[p.Key].WallLength)} 组墙底连接。").ToList();
                    var wallShortages = supportPlan.WallTopShortages.Concat(deficient).ToList();
                    string upperWarning = wallShortages.Count == 0 ? "" :
                        "\n下列墙板的连接数量不足\n" + string.Join("\n", wallShortages);
                    if (doc.IsPreview && (incompleteWallLimbs > 0 || missingUpperWalls.Count > 0 || supportPlan.Shortages.Count > 0 || wallShortages.Count > 0))
                        throw new InvalidOperationException("节点预计算不完整：空间不足墙肢 " + incompleteWallLimbs + "，缺少墙底连接 " + missingUpperWalls.Count
                            + "\n" + string.Join("\n", insufficientLimbDetails.Select(x => "墙肢空间不足：" + x))
                            + "\n" + string.Join("\n", missingUpperWalls.Select(id => "未形成墙底连接：" + DescribeWall(walls[id])))
                            + supportWarning + upperWarning
                            + "\n核对门洞边距、上下墙重叠范围和相邻楼板。");
                    var lines=new List<string>{
                        (lightweightLayout?"连接预布置":"实体连接")+"  "+count+" 组，板边支承 "+supportPlan.EdgeCount+" 条。"
                    };
                    void Note(int n,string title,string unit="处"){if(n>0)lines.Add(title+" "+n+" "+unit+"。");}
                    Note(supportPlan.SharedCount,"两侧楼板共用支点");
                    Note(supportPlan.SupportOnlyCount,"仅支承楼板");
                    Note(wallBaseCount,"无下墙的墙底对穿连接","组");
                    Note(openingAvoided,"识别门洞");
                    Note(doorOpeningBridges,"跨门洞双侧楼板连接");
                    Note(prunedSlabCollisions,"清除重叠平钢板","块");
                    Note(shortWallFallback,"短墙采用单组连接");
                    Note(alignmentRepairs,"补齐上下层错缝处连接");
                    Note(incrementalSkipped,"沿用原墙板连接","片");
                    Note(omittedDoorLimbs,"门洞墙肢因凹槽冲突未布置");
                    Note(constrainedSingleStations,"因洞口或拼缝净距限制仅布置一组","片墙板");
                    lines.AddRange(insufficientLimbDetails.Select(detail=>"墙肢空间不足。"+detail));
                    lines.AddRange(missingUpperWalls.Select(id=>"缺少墙底连接。"+DescribeWall(walls[id])));
                    if(supportWarning.Length>0)lines.Add(supportWarning.Trim());
                    if(upperWarning.Length>0)lines.Add(upperWarning.Trim());
                    if(allPlatesGlobal.Count==0)lines.Add("未找到楼板拼缝钢板，门洞和顶层连接按墙段中点定位。");
                    if (!lightweightLayout)
                    {
                        var pending = doc.PendingNodes.ToList();
                        for (int i = 0; i < pending.Count; i++)
                        {
                            var element = pending[i];
                            SetLightweightElement(element, false);
                            element.Activate();
                            element.CalSolid();
                            if (i % 8 == 0) ReportProgress(65 + 5*(i+1)/pending.Count, $"生成带孔钢板  {i+1}/{pending.Count}");
                        }
                    }
                    doc.CommitPlacement(!lightweightLayout, ReportProgress);
                    ReportProgress(100, lightweightLayout ? "连接预布置完成" : "墙板、楼板及钢板已更新");
                    return string.Join("\n",lines);
                }
                catch (Exception ex) { if (doc.IsPreview) throw; return "墙板连接布置失败。"+ex.Message; }
                finally
                {
                    doc.DiscardPlacement();
                    if (!doc.IsPreview) EbWallPanel.FastRefreshMode = false;
                    if (!doc.IsPreview) EbSlab.FastRefreshMode = false;
                    if (!doc.IsPreview) EbWallPanel.CommandTempCutters.Clear();
                    if (!doc.IsPreview) EbSlab.CommandTempCutters.Clear();
                }
            }

            private void TryModifyElement(DbElement element)
            {
                try
                {
                    if (_cachedModifyElement == null) _cachedModifyElement = doc.GetType().GetMethod("ModifyElement");
                    if (_cachedModifyElement != null) _cachedModifyElement.Invoke(doc, new object[] { element });
                }
                catch { }
            }

            private static bool HoleBelongsToWall(EbWallHole hole, EbWallPanel wall)
            {
                if (hole == null || wall == null || hole.ConPts.Count < 2 || wall.ConPts.Count < 2) return false;
                if (Math.Abs(hole.ConPts[0].Z - wall.BotBaseElev) > 150.0) return false;

                DbPt w0 = wall.ConPts[0], w1 = wall.ConPts[wall.ConPts.Count - 2];
                double wx = w1.X - w0.X, wy = w1.Y - w0.Y;
                double wallLength = Math.Sqrt(wx * wx + wy * wy);
                if (wallLength < 1.0) return false;
                double ux = wx / wallLength, uy = wy / wallLength;
                double nx = -uy, ny = ux;

                DbPt h0 = hole.ConPts[0], h1 = hole.ConPts[1];
                double hx = h1.X - h0.X, hy = h1.Y - h0.Y;
                double holeLength = Math.Sqrt(hx * hx + hy * hy);
                if (holeLength < 1.0) return false;
                double alignment = Math.Abs((hx / holeLength) * ux + (hy / holeLength) * uy);
                if (alignment < 0.95) return false;

                double lateral0 = Math.Abs((h0.X - w0.X) * nx + (h0.Y - w0.Y) * ny);
                double lateral1 = Math.Abs((h1.X - w0.X) * nx + (h1.Y - w0.Y) * ny);
                double lateralTolerance = Math.Max(100.0, wall.Thickness / 2.0 + 50.0);
                if (lateral0 > lateralTolerance || lateral1 > lateralTolerance) return false;

                double p0 = (h0.X - w0.X) * ux + (h0.Y - w0.Y) * uy;
                double p1 = (h1.X - w0.X) * ux + (h1.Y - w0.Y) * uy;
                return Math.Min(wallLength, Math.Max(p0, p1)) - Math.Max(0.0, Math.Min(p0, p1)) > 10.0;
            }

            private static bool IsPointOnWallBand(DbPt point, EbWallPanel wall)
            {
                if (point == null || wall == null || wall.ConPts.Count < 2) return false;
                DbPt a = wall.ConPts[0], b = wall.ConPts[wall.ConPts.Count - 2];
                double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
                if (length2 < 1.0) return false;
                double t = ((point.X - a.X) * dx + (point.Y - a.Y) * dy) / length2;
                if (t < -0.02 || t > 1.02) return false;
                double px = a.X + Math.Max(0.0, Math.Min(1.0, t)) * dx;
                double py = a.Y + Math.Max(0.0, Math.Min(1.0, t)) * dy;
                double distance = Math.Sqrt((point.X - px) * (point.X - px) + (point.Y - py) * (point.Y - py));
                return distance <= wall.Thickness / 2.0 + 100.0;
            }

            private static bool SlabPlateConflictsWithWallInterface(EbSlabPlate plate, EbWallPanel wall)
            {
                if (plate == null || wall == null || plate.ConPts.Count < 2 || wall.ConPts.Count < 2) return false;
                double z = plate.ConPts[0].Z;
                if (Math.Abs(z - wall.TopBaseElev) > 350.0 && Math.Abs(z - wall.BotBaseElev) > 350.0) return false;

                DbPt center = plate.ConPts[0];
                DbPt pDir = plate.ConPts[1];
                double dx = pDir.X - center.X, dy = pDir.Y - center.Y;
                double dl = Math.Sqrt(dx * dx + dy * dy);
                if (dl < 1.0e-6) return false;
                double ux = dx / dl, uy = dy / dl, vx = -uy, vy = ux;
                double expand = Math.Max(0.0, wall.Thickness / 2.0);
                double halfAlong = plate.BaseHeight / 2.0 + plate.GrooveExt + 50.0 + expand;
                double halfAcross = plate.BaseWidth + plate.CenterGap / 2.0 + plate.GrooveExt + 50.0 + expand;
                DbPt w0 = wall.ConPts[0], w1 = wall.ConPts[wall.ConPts.Count - 2];
                double x0 = (w0.X - center.X) * ux + (w0.Y - center.Y) * uy;
                double y0 = (w0.X - center.X) * vx + (w0.Y - center.Y) * vy;
                double x1 = (w1.X - center.X) * ux + (w1.Y - center.Y) * uy;
                double y1 = (w1.X - center.X) * vx + (w1.Y - center.Y) * vy;
                return SegmentIntersectsBox(x0, y0, x1, y1, -halfAlong, halfAlong, -halfAcross, halfAcross);
            }

            private static bool SegmentIntersectsBox(double x0, double y0, double x1, double y1,
                double minX, double maxX, double minY, double maxY)
            {
                double t0 = 0.0, t1 = 1.0, dx = x1 - x0, dy = y1 - y0;
                if (!ClipSegment(-dx, x0 - minX, ref t0, ref t1)) return false;
                if (!ClipSegment(dx, maxX - x0, ref t0, ref t1)) return false;
                if (!ClipSegment(-dy, y0 - minY, ref t0, ref t1)) return false;
                return ClipSegment(dy, maxY - y0, ref t0, ref t1);
            }

            private static bool ClipSegment(double p, double q, ref double t0, ref double t1)
            {
                if (Math.Abs(p) < 1.0e-12) return q >= 0.0;
                double r = q / p;
                if (p < 0.0)
                {
                    if (r > t1) return false;
                    if (r > t0) t0 = r;
                }
                else
                {
                    if (r < t0) return false;
                    if (r < t1) t1 = r;
                }
                return true;
            }

            private static EbWallPanel FindUpperWallAtPoint(IEnumerable<EbWallPanel> upperWalls, DbPt wallCenter)
            {
                if (upperWalls == null) return null;
                return upperWalls
                    .Where(w => IsPointOnWallBand(wallCenter, w))
                    .OrderBy(w => DistanceToWallAxis(wallCenter, w))
                    .FirstOrDefault();
            }

            private static double DistanceToWallAxis(DbPt point, EbWallPanel wall)
            {
                if (point == null || wall == null || wall.ConPts.Count < 2) return double.MaxValue;
                DbPt a = wall.ConPts[0], b = wall.ConPts[wall.ConPts.Count - 2];
                double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
                if (length2 < 1.0) return double.MaxValue;
                double t = Math.Max(0.0, Math.Min(1.0, ((point.X - a.X) * dx + (point.Y - a.Y) * dy) / length2));
                double px = a.X + t * dx, py = a.Y + t * dy;
                return Math.Sqrt((point.X - px) * (point.X - px) + (point.Y - py) * (point.Y - py));
            }

            private static List<Tuple<double, double>> SubtractStationExclusions(
                IEnumerable<Tuple<double, double>> source, IEnumerable<Tuple<double, double>> exclusions)
            {
                var result = (source ?? Enumerable.Empty<Tuple<double, double>>())
                    .Select(s => new Tuple<double, double>(s.Item1, s.Item2)).ToList();
                foreach (var exclusion in exclusions ?? Enumerable.Empty<Tuple<double, double>>())
                {
                    var next = new List<Tuple<double, double>>();
                    foreach (var segment in result)
                    {
                        if (exclusion.Item2 <= segment.Item1 || exclusion.Item1 >= segment.Item2)
                            next.Add(segment);
                        else
                        {
                            if (exclusion.Item1 > segment.Item1)
                                next.Add(new Tuple<double, double>(segment.Item1, exclusion.Item1));
                            if (exclusion.Item2 < segment.Item2)
                                next.Add(new Tuple<double, double>(exclusion.Item2, segment.Item2));
                        }
                    }
                    result = next;
                }
                return result.Where(s => s.Item2 >= s.Item1).ToList();
            }

            // 超宽墙板按“每块相邻楼板”配置站位，而不是整面墙永远只有两组。
            // 每块楼板沿墙轴的有效重合区间各取1/4、3/4；楼板两侧投影相同则去重。
            private List<double> BuildWideTransportSlabQuarterOffsets(EbWallPanel wall,
                IEnumerable<EbSlab> slabs, DbPt nInner, DbPt nOuter,
                IEnumerable<double> slabSeams, double plateWidth)
            {
                var result = new List<double>();
                if (wall == null || wall.ConPts.Count < 2) return result;
                DbPt start = wall.ConPts[0];
                DbPt end = wall.ConPts[wall.ConPts.Count - 2];
                DbPt direction = GetDir(start, end);
                double wallLength = GMath.Distance2D(start, end);
                if (wallLength < plateWidth) return result;

                var intervals = new List<Tuple<double, double>>();
                foreach (EbSlab slab in slabs ?? Enumerable.Empty<EbSlab>())
                {
                    if (slab == null || slab.ConPts.Count < 4) continue;
                    var projections = slab.ConPts.Take(4)
                        .Select(point => (point.X - start.X) * direction.X
                            + (point.Y - start.Y) * direction.Y)
                        .ToList();
                    double left = Math.Max(0.0, projections.Min());
                    double right = Math.Min(wallLength, projections.Max());
                    if (right - left < plateWidth) continue;

                    double middle = 0.5 * (left + right);
                    DbPt probe = new DbPt(start.X + direction.X * middle,
                        start.Y + direction.Y * middle, 0);
                    var singleSlab = new List<EbSlab> { slab };
                    bool adjacent = GetSlabAt(singleSlab, probe, nInner, wall.Thickness) != null
                        || GetSlabAt(singleSlab, probe, nOuter, wall.Thickness) != null;
                    if (!adjacent) continue;

                    if (!intervals.Any(existing =>
                        Math.Abs(existing.Item1 - left) < 1.0
                        && Math.Abs(existing.Item2 - right) < 1.0))
                        intervals.Add(new Tuple<double, double>(left, right));
                }

                double margin = CompositeJointClearance.Margin(plateWidth, layoutExtension);
                foreach (Tuple<double, double> interval in intervals.OrderBy(x => x.Item1))
                {
                    double intervalLength = interval.Item2 - interval.Item1;
                    var localFeasible = CompositeJointClearance.Seats(0, intervalLength, margin,
                        (slabSeams ?? Enumerable.Empty<double>()).Select(s => s - interval.Item1));
                    List<double> localOffsets = BuildConnectionStationOffsets(
                        localFeasible, intervalLength, plateWidth, true, false);
                    foreach (double local in localOffsets)
                    {
                        double global = interval.Item1 + local;
                        if (!result.Any(existing => Math.Abs(existing - global) < plateWidth - 0.1))
                            result.Add(global);
                    }
                }
                return result.OrderBy(x => x).ToList();
            }

            private static List<double> BuildDoorLimbCenteredOffsets(
                IEnumerable<Tuple<double, double>> doorZones,
                IEnumerable<Tuple<double, double>> feasibleSegments,
                double wallLength, double plateWidth)
            {
                var doors = (doorZones ?? Enumerable.Empty<Tuple<double, double>>())
                    .Select(d => new Tuple<double, double>(Math.Max(0.0, d.Item1), Math.Min(wallLength, d.Item2)))
                    .Where(d => d.Item2 > d.Item1).OrderBy(d => d.Item1).ToList();
                var limbs = SubtractStationExclusions(
                    new[] { new Tuple<double, double>(0.0, wallLength) }, doors);
                var safe = (feasibleSegments ?? Enumerable.Empty<Tuple<double, double>>()).ToList();
                double endClearance = 100.0 + plateWidth / 2.0;
                var result = new List<double>();
                foreach (var limb in limbs)
                {
                    double target = 0.5 * (limb.Item1 + limb.Item2);
                    double best = double.NaN, bestDistance = double.MaxValue;
                    foreach (var segment in safe)
                    {
                        double left = Math.Max(limb.Item1, segment.Item1);
                        double right = Math.Min(limb.Item2, segment.Item2);
                        if (Math.Abs(limb.Item1) < 1.0) left = Math.Max(left, endClearance);
                        if (Math.Abs(limb.Item2 - wallLength) < 1.0) right = Math.Min(right, wallLength - endClearance);
                        if (right < left) continue;
                        double candidate = Math.Max(left, Math.Min(right, target));
                        double distance = Math.Abs(candidate - target);
                        if (distance < bestDistance) { bestDistance = distance; best = candidate; }
                    }
                    if (!double.IsNaN(best) && !result.Any(x => Math.Abs(x - best) < plateWidth - 0.1))
                        result.Add(best);
                }
                return result.OrderBy(x => x).ToList();
            }

            // 门洞投影处不是墙肢连接，但下层墙连续且楼板位于墙轴两侧时仍需要一处
            // 跨洞连接优先取门洞中心，遇到拼缝则投影到最近可用位置。
            private List<double> BuildDoorOpeningBridgeOffsets(
                IEnumerable<Tuple<double, double>> doorZones, IEnumerable<double> slabSeams,
                double wallLength, double plateWidth)
            {
                var result = new List<double>();
                var doors = (doorZones ?? Enumerable.Empty<Tuple<double, double>>())
                    .Select(d => new Tuple<double, double>(
                        Math.Max(0.0, d.Item1), Math.Min(wallLength, d.Item2)))
                    .Where(d => d.Item2 > d.Item1)
                    .GroupBy(d => Math.Round(d.Item1, 1).ToString() + "_" + Math.Round(d.Item2, 1).ToString())
                    .Select(group => group.First())
                    .OrderBy(d => d.Item1)
                    .ToList();
                foreach (Tuple<double, double> door in doors)
                {
                    double doorStart = door.Item1;
                    double doorEnd = door.Item2;
                    double half = plateWidth / 2.0;
                    double left = doorStart + half;
                    double right = doorEnd - half;
                    if (right < left) continue;
                    double margin = CompositeJointClearance.Margin(plateWidth, layoutExtension);
                    var feasible = IntersectSupportIntervals(CompositeJointClearance.Seats(0, wallLength, margin, slabSeams),
                        new[] { Tuple.Create(left, right) }).ToList();
                    if (feasible.Count == 0) continue;
                    double target = 0.5 * (doorStart + doorEnd);
                    double best = double.NaN;
                    double bestDistance = double.MaxValue;
                    foreach (Tuple<double, double> segment in feasible)
                    {
                        double candidate = Math.Max(segment.Item1, Math.Min(segment.Item2, target));
                        double distance = Math.Abs(candidate - target);
                        if (distance < bestDistance)
                        {
                            best = candidate;
                            bestDistance = distance;
                        }
                    }
                    if (!double.IsNaN(best)) result.Add(best);
                }
                return result.OrderBy(x => x).ToList();
            }

            private List<double> BuildUpperWallInterfaceOffsets(EbWallPanel upper,
                IEnumerable<EbWallPanel> lowerWalls, IEnumerable<EbSlab> slabs,
                Dictionary<string, List<EbWallHole>> holesByWall, double plateWidth)
            {
                DbPt u0 = upper.ConPts[0], u1 = upper.ConPts[upper.ConPts.Count - 2];
                DbPt direction = GetDir(u0, u1);
                DbPt normal = new DbPt(-direction.Y, direction.X, 0);
                double length = GMath.Distance2D(u0, u1);
                double margin = CompositeJointClearance.Margin(plateWidth, layoutExtension);
                var cuts = (lowerWalls ?? Enumerable.Empty<EbWallPanel>()).SelectMany(w =>
                    new[] { Along(w.ConPts[0], u0, direction), Along(w.ConPts[w.ConPts.Count - 2], u0, direction) }).ToList();
                var exclusions = new List<Tuple<double, double>>();
                var doors = new List<Tuple<double, double>>();

                foreach (EbSlab slab in slabs ?? Enumerable.Empty<EbSlab>())
                {
                    for (int i = 0; i < Math.Min(4, slab.ConPts.Count); i++)
                    {
                        DbPt corner = slab.ConPts[i];
                        double transverse = Math.Abs((corner.X - u0.X) * normal.X + (corner.Y - u0.Y) * normal.Y);
                        double station = (corner.X - u0.X) * direction.X + (corner.Y - u0.Y) * direction.Y;
                        if (transverse < upper.Thickness + 200.0 && station > 0 && station < length)
                            cuts.Add(station);
                    }
                }
                if (holesByWall != null && holesByWall.TryGetValue(upper.UniqueId, out var holes))
                {
                    foreach (EbWallHole hole in holes)
                    {
                        double h0 = (hole.ConPts[0].X - u0.X) * direction.X + (hole.ConPts[0].Y - u0.Y) * direction.Y;
                        double h1 = (hole.ConPts[1].X - u0.X) * direction.X + (hole.ConPts[1].Y - u0.Y) * direction.Y;
                        double left = Math.Max(0.0, Math.Min(h0, h1));
                        double right = Math.Min(length, Math.Max(h0, h1));
                        if (right <= left) continue;
                        if (hole.IsDoor)
                        {
                            double doorMargin = plateWidth / 2.0 + 100.0;
                            exclusions.Add(new Tuple<double, double>(left - doorMargin, right + doorMargin));
                            doors.Add(new Tuple<double, double>(left, right));
                        }
                    }
                }

                List<Tuple<double, double>> feasible = SubtractStationExclusions(
                    CompositeJointClearance.Seats(0, length, margin, cuts), exclusions);
                return doors.Count > 0
                    ? BuildDoorLimbCenteredOffsets(doors, feasible, length, plateWidth)
                    : BuildConnectionStationOffsets(feasible, length, plateWidth, true, false);
            }

            // 普通墙—楼板—墙层间节点采用整片墙板的 1/4、3/4 位置。
            // 常规宽度且无上层墙的顶层节点保持原1/3、2/3；超宽顶层墙由调用端
            // 改为按每块相邻楼板有效范围的1/4、3/4布置。
            // 输入已按墙缝和板缝裁切的中心区间。分别在两半区内搜索，避免把两组挤在墙的同一端。
            private static List<double> BuildConnectionStationOffsets(
                IEnumerable<Tuple<double, double>> segments, double wallLength, double plateWidth,
                bool interstoryWallSlabWall = false, bool requireHundredClearance = true)
            {
                var result = new List<double>();
                double half = plateWidth / 2.0;
                double endCenterClearance = half + (requireHundredClearance ? 100.0 : 0.0);
                var feasible = new List<Tuple<double, double>>();
                foreach (var segment in segments ?? Enumerable.Empty<Tuple<double, double>>())
                {
                    double left = segment.Item1;
                    double right = segment.Item2;
                    if (Math.Abs(left) < 1.0) left = endCenterClearance;
                    if (Math.Abs(right - wallLength) < 1.0) right = wallLength - endCenterClearance;
                    if (right >= left) feasible.Add(new Tuple<double, double>(left, right));
                }
                if (feasible.Count == 0) return result;

                double minimumCenterSpacing = plateWidth + (requireHundredClearance ? 100.0 : 0.0);
                double midpoint = wallLength / 2.0;
                double[] targets = interstoryWallSlabWall
                    ? new[] { wallLength / 4.0, 3.0 * wallLength / 4.0 }
                    : new[] { wallLength / 3.0, 2.0 * wallLength / 3.0 };
                for (int targetIndex = 0; targetIndex < targets.Length; targetIndex++)
                {
                    double target = targets[targetIndex];
                    // 两个目标点拥有各自独立的搜索半区，并在中线两侧预留钢板间净距。
                    double territoryLeft = targetIndex == 0 ? 0.0 : midpoint + minimumCenterSpacing / 2.0;
                    double territoryRight = targetIndex == 0 ? midpoint - minimumCenterSpacing / 2.0 : wallLength;
                    double best = double.NaN, bestDistance = double.MaxValue;
                    var available = feasible
                        .Select(segment => new Tuple<double, double>(
                            Math.Max(segment.Item1, territoryLeft),
                            Math.Min(segment.Item2, territoryRight)))
                        .Where(segment => segment.Item2 >= segment.Item1)
                        .ToList();
                    foreach (var segment in available)
                    {
                        double candidate = Math.Max(segment.Item1, Math.Min(segment.Item2, target));
                        double distance = Math.Abs(candidate - target);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = candidate;
                        }
                    }
                    if (!double.IsNaN(best)
                        && result.All(existing => Math.Abs(existing - best) >= minimumCenterSpacing - 0.1))
                        result.Add(best);
                }

                // 极短墙肢无法容纳两个站位时，保留一个安全站位，不越过真实边缘强放。
                if (result.Count == 0)
                {
                    var longest = feasible.OrderByDescending(x => x.Item2 - x.Item1).First();
                    result.Add(0.5 * (longest.Item1 + longest.Item2));
                }
                return result.OrderBy(x => x).ToList();
            }

            private static bool HasRequiredEdgeClearance(double station, IEnumerable<double> edges, double plateWidth)
            {
                double requiredCenterDistance = plateWidth / 2.0 + 100.0;
                return (edges ?? Enumerable.Empty<double>())
                    .All(edge => Math.Abs(station - edge) >= requiredCenterDistance - 0.1);
            }


            private const string AssemblySingleInterstory = "single_side_interstory";
            private const string AssemblyDoubleInterstory = "double_side_interstory";
            private const string AssemblySingleRoof = "single_side_roof";
            private const string AssemblyDoubleRoof = "double_side_roof";
            private const string AssemblyDoorOpeningBridge = "door_opening_double_slab";
            private const string DoorLimbSuffix = ":door_limb";

            private static string NewAssemblyId(string assemblyType)
            {
                return assemblyType + ":" + Guid.NewGuid().ToString("N");
            }

            // 墙—板—墙节点是不可拆分组件：
            // 单侧楼板=楼板侧上下L板+无楼板侧贯通直板；双侧楼板=两侧各上下L板，禁止直板。
            private void AddThroughAssembly(View v, DbPt wallCenter, DbPt dW, DbPt nInner, DbPt nOuter,
                double wallThickness, bool hasInnerSlab, bool hasOuterSlab, double elev, double slabThickness,
                double strW, double strH, double lW, double leg, double thick, double boltD,
                double edge, double gE, double gD, double holeD, EbWallPanel upperWall, bool doorLimb = false)
            {
                if (!hasInnerSlab && !hasOuterSlab) return;
                RequireJointSeat(wallCenter, Math.Max(strW, lW), upperWall);
                currentUpperWallUid = upperWall == null ? "" : upperWall.UniqueId;
                bool doubleSided = hasInnerSlab && hasOuterSlab;
                currentAssemblyId = NewAssemblyId(doubleSided ? AssemblyDoubleInterstory : AssemblySingleInterstory);
                if (doorLimb) currentAssemblyId += DoorLimbSuffix;

                DbPt pInner = new DbPt(wallCenter.X + nInner.X * wallThickness / 2.0,
                    wallCenter.Y + nInner.Y * wallThickness / 2.0, 0);
                DbPt pOuter = new DbPt(wallCenter.X + nOuter.X * wallThickness / 2.0,
                    wallCenter.Y + nOuter.Y * wallThickness / 2.0, 0);

                if (hasInnerSlab)
                    AddL(v, pInner, dW, nOuter, nInner, elev, slabThickness,
                        lW, leg, thick, boltD, edge, gE, gD, holeD);
                if (hasOuterSlab)
                    AddL(v, pOuter, dW, nInner, nOuter, elev, slabThickness,
                        lW, leg, thick, boltD, edge, gE, gD, holeD);

                if (!doubleSided)
                {
                    DbPt pStraight = hasInnerSlab ? pOuter : pInner;
                    DbPt straightIntoWall = hasInnerSlab ? nInner : nOuter;
                    AddLongStraightPlate(v, pStraight, dW, straightIntoWall, elev, slabThickness,
                        strW, strH, thick, boltD, edge, lW, leg);
                }
                if (upperWall != null) completedThroughUpperWalls.Add(upperWall.UniqueId);
                InstallAssembly(v);
                currentUpperWallUid = "";
            }

            // 顶层节点：每个有楼板侧各设一块板下L板；楼板顶面只设一块连续盖板，
            // 连续跨过“楼板肢+下层墙厚(+另一侧楼板肢)”，不得在墙顶断开。
            // 单侧楼板时，无楼板一侧另设与内侧L板对穿的外墙面竖向盖板。
            private void AddRoofAssembly(View v, DbPt wallCenter, DbPt dW, DbPt nInner, DbPt nOuter,
                double wallThickness, bool hasInnerSlab, bool hasOuterSlab, double elev, double slabThickness,
                double lW, double leg, double thick, double boltD, double edge, double gE, double gD, double holeD)
            {
                if (!hasInnerSlab && !hasOuterSlab) return;
                RequireJointSeat(wallCenter, lW);
                currentUpperWallUid = "";
                currentAssemblyId = NewAssemblyId(hasInnerSlab && hasOuterSlab ? AssemblyDoubleRoof : AssemblySingleRoof);
                if (hasInnerSlab)
                {
                    DbPt p = new DbPt(wallCenter.X + nInner.X * wallThickness / 2.0,
                        wallCenter.Y + nInner.Y * wallThickness / 2.0, 0);
                    AddBottomLOnly(v, p, dW, nOuter, elev, slabThickness,
                        lW, leg, thick, boltD, edge, gE, gD, holeD);
                }
                if (hasOuterSlab)
                {
                    DbPt p = new DbPt(wallCenter.X + nOuter.X * wallThickness / 2.0,
                        wallCenter.Y + nOuter.Y * wallThickness / 2.0, 0);
                    AddBottomLOnly(v, p, dW, nInner, elev, slabThickness,
                        lW, leg, thick, boltD, edge, gE, gD, holeD);
                }
                if (hasInnerSlab && hasOuterSlab)
                    AddDoubleSidedRoofSlabPlate(v, wallCenter, dW, nInner, wallThickness,
                        elev, lW, leg, thick, boltD, edge, gE, gD);
                else
                    AddSingleSidedRoofCover(v, wallCenter, dW,
                        hasInnerSlab ? nInner : nOuter, wallThickness, elev,
                        lW, leg, thick, boltD, edge, gE, gD, holeD);
                if (hasInnerSlab ^ hasOuterSlab)
                {
                    // 外墙面盖板位于无楼板一侧，与楼板侧板下L板及板面盖板共同闭合顶层节点。
                    DbPt exteriorNormal = hasInnerSlab ? nOuter : nInner;
                    DbPt pExterior = new DbPt(wallCenter.X + exteriorNormal.X * wallThickness / 2.0,
                        wallCenter.Y + exteriorNormal.Y * wallThickness / 2.0, 0);
                    AddCoverPlate(v, pExterior, dW, new DbPt(-exteriorNormal.X, -exteriorNormal.Y, 0),
                        elev - slabThickness - leg / 2.0, lW, leg, thick, boltD,
                        edge, gE, gD, holeD);
                }
                InstallAssembly(v);
            }

            // 门洞投影处双侧楼板节点：几何与双侧顶层节点一致，但保留上层宿主墙UID，
            // 便于完整性审计确认该门洞两侧墙肢和洞口跨越节点均属于同一层间界面。
            private void AddDoorOpeningBridgeAssembly(View v, DbPt wallCenter,
                DbPt dW, DbPt nInner, DbPt nOuter, double wallThickness,
                double elev, double slabThickness, double lW, double leg,
                double thick, double boltD, double edge, double gE, double gD,
                double holeD, EbWallPanel upperWall)
            {
                RequireJointSeat(wallCenter, lW, upperWall);
                currentUpperWallUid = upperWall == null ? "" : upperWall.UniqueId;
                currentAssemblyId = NewAssemblyId(AssemblyDoorOpeningBridge);

                DbPt innerPoint = new DbPt(
                    wallCenter.X + nInner.X * wallThickness / 2.0,
                    wallCenter.Y + nInner.Y * wallThickness / 2.0, 0);
                DbPt outerPoint = new DbPt(
                    wallCenter.X + nOuter.X * wallThickness / 2.0,
                    wallCenter.Y + nOuter.Y * wallThickness / 2.0, 0);
                AddBottomLOnly(v, innerPoint, dW, nOuter, elev, slabThickness,
                    lW, leg, thick, boltD, edge, gE, gD, holeD);
                AddBottomLOnly(v, outerPoint, dW, nInner, elev, slabThickness,
                    lW, leg, thick, boltD, edge, gE, gD, holeD);
                AddDoubleSidedRoofSlabPlate(v, wallCenter, dW, nInner, wallThickness,
                    elev, lW, leg, thick, boltD, edge, gE, gD);

                InstallAssembly(v);
                currentUpperWallUid = "";
            }

            private void TagGeneratedElement(DbElement element, params string[] owners)
            {
                var memberIds = owners.Length == 0
                    ? new[] { currentSourceWallUid, currentUpperWallUid }.Concat(currentSlabOwners).ToArray() : owners;
                doc.RecordNodeOwners(element, memberIds);
                // 楼板上的水平跨缝板仅扣楼板，不能把墙板一起切掉。
                var cutOwners = element is EbSlabPlate ? currentSlabOwners : memberIds;
                var signature = CompleteConnectionOwnership.JointSignature(currentLayoutSignature, cutOwners);
                if (element is EbVerticalLPlate lPlate)
                {
                    lPlate.LightweightMode = lightweightLayout;
                    lPlate.LayoutSourceWallUid = currentSourceWallUid;
                    lPlate.LayoutUpperWallUid = currentUpperWallUid;
                    lPlate.LayoutSignature = signature;
                    lPlate.LayoutAssemblyId = currentAssemblyId;
                }
                else if (element is EbStraightPlate straightPlate)
                {
                    straightPlate.LightweightMode = lightweightLayout;
                    straightPlate.LayoutSourceWallUid = currentSourceWallUid;
                    straightPlate.LayoutUpperWallUid = currentUpperWallUid;
                    straightPlate.LayoutSignature = signature;
                    straightPlate.LayoutAssemblyId = currentAssemblyId;
                }
                else if (element is EbCoverPlate coverPlate)
                {
                    coverPlate.LightweightMode = lightweightLayout;
                    coverPlate.LayoutSourceWallUid = currentSourceWallUid;
                    coverPlate.LayoutUpperWallUid = currentUpperWallUid;
                    coverPlate.LayoutSignature = signature;
                    coverPlate.LayoutAssemblyId = currentAssemblyId;
                }
                else if (element is EbSlabPlate slabPlate)
                {
                    slabPlate.LightweightMode = lightweightLayout;
                    slabPlate.LayoutSourceWallUid = currentSourceWallUid;
                    slabPlate.LayoutUpperWallUid = currentUpperWallUid;
                    slabPlate.LayoutSignature = signature;
                    slabPlate.LayoutAssemblyId = currentAssemblyId;
                }
            }

            public string GenerateDetailedSolids() => FinalizeSolids(false);
            public string RepairConnectionSolids() => FinalizeSolids(true);

            private string FinalizeSolids(bool repair)
            {
                var walls = new Dictionary<string, EbWallPanel>();
                var slabs = new Dictionary<string, EbSlab>();
                var generated = new Dictionary<string, DbElement>();
                Action<View> scan = view =>
                {
                    if (view == null) return;
                    foreach (DbElement element in doc.GetElements(view))
                    {
                        if (element is EbWallPanel wall) walls[wall.UniqueId] = wall;
                        else if (element is EbSlab slab) slabs[slab.UniqueId] = slab;
                        else if (element is EbSlabPlate || element is EbVerticalLPlate || element is EbCoverPlate
                            || (repair && (element is EbLShapedPlate || element is EbStraightPlate))
                            || (element is EbStraightPlate straight && straight.Suppress2D))
                            generated[element.UniqueId] = element;
                    }
                };

                try
                {
                    scan(doc.ActiveView2D);
                    var floorViews = doc.GetViews(ViewFilter.FloorView);
                    if (floorViews != null) foreach (var view in floorViews) scan(doc.GetViewByUniqueId(view.UniqueId));
                    var angles=generated.Values.OfType<EbLShapedPlate>().ToList();
                    var duplicates=generated.Values.OfType<EbStraightPlate>()
                        .Where(p=>repair && AnalysisIfcExporter.BackingAlreadyPaired(p,angles)).ToList();
                    var lightweight=generated.Values.Where(IsLightweightElement).ToList();
                    if(generated.Count==0 || (!repair && lightweight.Count==0))return repair?"未找到可更新的钢板连接。":"当前没有待扣槽的预布置节点。";
                    var groups=generated.Values.Where(e=>!string.IsNullOrEmpty(GetLayoutAssemblyId(e)))
                        .GroupBy(GetLayoutAssemblyId).Where(g=>repair || g.Any(IsLightweightElement)).ToList();
                    int through=0,manualCount=0;
                    var counted=new Dictionary<string,int>();
                    foreach(var group in groups)
                    {
                        counted[group.Key]=AnalysisIfcExporter.CheckPairs(group,null,IsUpperWallSlabAssembly(group.Key),null);
                        CheckWallFaces(group,walls);
                    }
                    if(repair)
                    {
                        // 旧转角与楼板拼缝可能没有组号，用同一宿主和孔轴关联。无标识的自定义背板保留给人工核对。
                        var loose=new List<DbElement>();
                        HashSet<string> Owners(DbElement e) => CompleteConnectionOwnership.Owners(e) ??
                            new HashSet<string>(doc.NodeOwnerIds(e));
                        foreach(var part in generated.Values.Where(e=>string.IsNullOrEmpty(GetLayoutAssemblyId(e))))
                        {
                            if(part is EbStraightPlate sp)
                            {
                                if(duplicates.Contains(sp))continue;
                                if(sp.CustomRightZOffsets?.Count>0 && Owners(sp).Count==0){manualCount++;continue;}
                            }
                            loose.Add(part);
                        }
                        if(loose.Count>0)through=AnalysisIfcExporter.CheckPairs(loose,null,false,Owners,walls.Values,slabs.Values);
                    }
                    var installedAssemblies = new HashSet<string>(generated.Values.Where(e => !IsLightweightElement(e)).Select(GetLayoutAssemblyId));
                    var skipped = FindUnplaceableDoorLimbAssemblies(generated.Values.OfType<EbVerticalLPlate>(), installedAssemblies);
                    foreach(var part in duplicates)
                    {
                        doc.RemoveElement(part);
                        generated.Remove(part.UniqueId);
                        lightweight.Remove(part);
                    }
                    foreach (var element in lightweight.Where(e => skipped.Contains(GetLayoutAssemblyId(e)))) doc.RemoveElement(element);
                    lightweight.RemoveAll(e => skipped.Contains(GetLayoutAssemblyId(e)));

                    lightweightLayout = false;
                    if (!doc.IsPreview) EbWallPanel.CommandTempCutters.Clear();
                    if (!doc.IsPreview) EbSlab.CommandTempCutters.Clear();
                    var affectedWallIds = repair ? new HashSet<string>(walls.Keys) : new HashSet<string>();
                    // 快速刷新不扫描其他楼层，必须同时保留已经安装的跨层节点。
                    foreach(var part in generated.Values.Where(e=>!IsLightweightElement(e))) RegisterTempCutter(part);
                    int completed = 0;
                    foreach (DbElement element in lightweight)
                    {
                        SetLightweightElement(element, false);
                        if (!doc.IsPreview) element.Activate(); if (!doc.IsPreview) element.CalSolid();
                        TryModifyElement(element);
                        RegisterTempCutter(element);
                        string source = GetLayoutSourceWallUid(element), upper = GetLayoutUpperWallUid(element);
                        if (!string.IsNullOrWhiteSpace(source)) affectedWallIds.Add(source);
                        if (!string.IsNullOrWhiteSpace(upper)) affectedWallIds.Add(upper);
                        completed++;
                        if (completed == 1 || completed % 10 == 0)
                            ReportProgress(5 + (int)(55.0 * completed / Math.Max(1, lightweight.Count)), $"正在生成带孔钢板实体 {completed}/{lightweight.Count}");
                    }

                    if (!doc.IsPreview) EbWallPanel.FastRefreshMode = true;
                    if (!doc.IsPreview) EbSlab.FastRefreshMode = true;
                    int refreshed = 0;
                    int refreshTotal = affectedWallIds.Count + slabs.Count;
                    foreach (string wallUid in affectedWallIds)
                    {
                        if (walls.TryGetValue(wallUid, out var wall))
                        {
                            if (!doc.IsPreview) wall.Activate(); if (!doc.IsPreview) wall.CalSolid(); if (!doc.IsPreview) wall.EleCut(); TryModifyElement(wall);
                        }
                        refreshed++;
                        ReportProgress(60 + (int)(38.0 * refreshed / Math.Max(1, refreshTotal)), $"正在切割主体构件 {refreshed}/{refreshTotal}");
                    }
                    foreach (EbSlab slab in slabs.Values)
                    {
                        if (!doc.IsPreview) slab.Activate(); if (!doc.IsPreview) slab.CalSolid(); TryModifyElement(slab);
                        refreshed++;
                        if (refreshed % 2 == 0)
                            ReportProgress(60 + (int)(38.0 * refreshed / Math.Max(1, refreshTotal)), $"正在切割主体构件 {refreshed}/{refreshTotal}");
                    }
                    ui?.RedrawAllViews();
                    ReportProgress(100, "精细钢板、螺栓孔和主体切割生成完成");
                    string omitted = skipped.Count > 0 ? $" {skipped.Count} 处门洞墙肢的凹槽与已有节点冲突，未布置该组连接。" : "";
                    through+=counted.Where(x=>!skipped.Contains(x.Key)).Sum(x=>x.Value);
                    if (repair)
                        return $"对穿孔已复核 {through} 对。已重切 {walls.Count} 块墙板、{slabs.Count} 块楼板。" +
                            (manualCount==0?"":$"另有 {manualCount} 块无来源标记的自定义背板，已保留，请核对。") +
                            (duplicates.Count==0?"":$"已清理 {duplicates.Count} 块十字节点重复背板。")+omitted;
                    return $"已生成 {lightweight.Count} 个连接实体。{omitted}";
                }
                catch (Exception ex)
                {
                    return "连接实体生成失败。" + ex.Message + (repair?" 请按当前模型重新布置相应节点。":"");
                }
                finally
                {
                    if (!doc.IsPreview) EbWallPanel.FastRefreshMode = false;
                    if (!doc.IsPreview) EbSlab.FastRefreshMode = false;
                    if (!doc.IsPreview) EbWallPanel.CommandTempCutters.Clear();
                    if (!doc.IsPreview) EbSlab.CommandTempCutters.Clear();
                }
            }

            internal static HashSet<string> FindUnplaceableDoorLimbAssemblies(IEnumerable<EbVerticalLPlate> plates, ISet<string> installedAssemblies,
                bool rejectOtherConflicts = true)
            {
                var assemblies = plates.Where(plate => !string.IsNullOrWhiteSpace(plate.LayoutAssemblyId))
                    .GroupBy(plate => plate.LayoutAssemblyId)
                    .Select(group => new { Id = group.Key, Plates = group.ToArray(),
                        Optional = group.Key.EndsWith(DoorLimbSuffix, StringComparison.Ordinal)&&!installedAssemblies.Contains(group.Key),
                        Axis = group.First().ConPts[1]-group.First().ConPts[0], Point = group.First().ConPts[0] })
                    .OrderBy(group => group.Optional).ThenByDescending(group => Math.Abs(group.Axis.X))
                    .ThenBy(group => group.Point.X).ThenBy(group => group.Point.Y).ToArray();
                var operations = assemblies.SelectMany(group => group.Plates.Select(plate => {
                    var groove = plate.GetDrawingCutSolids3D().FirstOrDefault();
                    if (groove == null || groove.IsEmpty())
                        throw new InvalidOperationException("J 型节点缺少可复核的操作凹槽：" + plate.UniqueId);
                    return new { Assembly = group, Plate = plate, Groove = groove, Bounds = CompleteNativeDetailGateway.Bounds(groove) };
                })).ToList();
                var skipped = new HashSet<string>();
                for (int j = 0; j < operations.Count; j++)
                for (int i = 0; i < j; i++)
                {
                    var a = operations[i];
                    var b = operations[j];
                    if (a.Assembly.Id == b.Assembly.Id || skipped.Contains(a.Assembly.Id) || skipped.Contains(b.Assembly.Id)
                        || (!a.Plate.LightweightMode && !b.Plate.LightweightMode)) continue;
                    if (!CompleteNativeDetailGateway.Overlap(a.Groove, b.Groove, a.Bounds, b.Bounds)) continue;
                    if (b.Assembly.Optional && Math.Abs(a.Assembly.Axis.X*b.Assembly.Axis.X+a.Assembly.Axis.Y*b.Assembly.Axis.Y) <= 1e-6)
                    {
                        skipped.Add(b.Assembly.Id);
                        continue;
                    }
                    if (!rejectOtherConflicts) continue;
                    var p = a.Plate.ConPts[0];
                    var q = b.Plate.ConPts[0];
                    throw new InvalidOperationException($"两个 J 型节点的操作凹槽相交，已停止精细实体生成。钢板定位点（mm） ({p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}) 和 ({q.X:0.#}, {q.Y:0.#}, {q.Z:0.#})。");
                }
                return skipped;
            }

            private static bool IsLightweightElement(DbElement element)
            {
                if (element is EbVerticalLPlate lp) return lp.LightweightMode;
                if (element is EbStraightPlate sp) return sp.LightweightMode;
                if (element is EbCoverPlate cp) return cp.LightweightMode;
                if (element is EbSlabPlate slabPlate) return slabPlate.LightweightMode;
                return false;
            }

            private static void SetLightweightElement(DbElement element, bool value)
            {
                if (element is EbVerticalLPlate lp) lp.LightweightMode = value;
                else if (element is EbStraightPlate sp) sp.LightweightMode = value;
                else if (element is EbCoverPlate cp) cp.LightweightMode = value;
                else if (element is EbSlabPlate slabPlate) slabPlate.LightweightMode = value;
            }

            private static string GetLayoutSourceWallUid(DbElement element)
            {
                if (element is EbVerticalLPlate lp) return lp.LayoutSourceWallUid;
                if (element is EbStraightPlate sp) return sp.LayoutSourceWallUid;
                if (element is EbCoverPlate cp) return cp.LayoutSourceWallUid;
                if (element is EbSlabPlate slabPlate) return slabPlate.LayoutSourceWallUid;
                return "";
            }

            private static string GetLayoutUpperWallUid(DbElement element)
            {
                if (element is EbVerticalLPlate lp) return lp.LayoutUpperWallUid;
                if (element is EbStraightPlate sp) return sp.LayoutUpperWallUid;
                if (element is EbCoverPlate cp) return cp.LayoutUpperWallUid;
                if (element is EbSlabPlate slabPlate) return slabPlate.LayoutUpperWallUid;
                return "";
            }

            private static string GetLayoutSignature(DbElement element)
            {
                if (element is EbVerticalLPlate lp) return lp.LayoutSignature;
                if (element is EbStraightPlate sp) return sp.LayoutSignature;
                if (element is EbCoverPlate cp) return cp.LayoutSignature;
                if (element is EbSlabPlate slabPlate) return slabPlate.LayoutSignature;
                return "";
            }

            private static string GetLayoutAssemblyId(DbElement element)
            {
                if (element is EbVerticalLPlate lp) return lp.LayoutAssemblyId;
                if (element is EbStraightPlate sp) return sp.LayoutAssemblyId;
                if (element is EbCoverPlate cp) return cp.LayoutAssemblyId;
                if (element is EbSlabPlate slabPlate) return slabPlate.LayoutAssemblyId;
                return "";
            }

            private static bool HasCompleteThroughAssembly(IEnumerable<DbElement> elements)
            {
                var groups = elements
                    .Where(e => !string.IsNullOrWhiteSpace(GetLayoutAssemblyId(e)))
                    .GroupBy(GetLayoutAssemblyId)
                    .ToList();
                return groups.Count > 0 && groups.All(group =>
                    {
                        string id = group.Key ?? "";
                        int separator = id.IndexOf(':');
                        string type = separator > 0 ? id.Substring(0, separator) : "legacy_single_interstory";
                        int lCount = group.Count(e => e is EbVerticalLPlate lp
                            && !string.Equals(lp.ConnectionRole, "roof_cover", StringComparison.OrdinalIgnoreCase));
                        int straightCount = group.Count(e => e is EbStraightPlate);
                        int coverCount = group.Count(e => e is EbCoverPlate || e is EbSlabPlate
                            || (e is EbVerticalLPlate lp
                                && string.Equals(lp.ConnectionRole, "roof_cover", StringComparison.OrdinalIgnoreCase)));
                        if (type == AssemblyDoubleInterstory) return lCount == 4 && straightCount == 0 && coverCount == 0;
                        if (type == AssemblyDoorOpeningBridge) return lCount == 2 && straightCount == 0 && coverCount == 1;
                        if (type == AssemblySingleRoof) return lCount == 1 && straightCount == 0 && coverCount == 2;
                        if (type == AssemblyDoubleRoof) return lCount == 2 && straightCount == 0 && coverCount == 1;
                        return lCount == 2 && straightCount == 1 && coverCount == 0;
                    });
            }

            private static string BuildLayoutSignature(EbWallPanel lowWall, IEnumerable<EbWallPanel> upperWalls,
                Dictionary<string, List<EbWallHole>> holesByWall, IEnumerable<EbSlab> slabs,
                double strW, double strH, double lW, double leg, double thick, double boltD,
                double edge, double gE, double gD, double holeD)
            {
                var text = new StringBuilder();
                // 布置规则版本必须进入签名。规则升级后不能错误复用旧的端部站位或旧平面盖板。
                text.Append("WALL_SLAB_LAYOUT_V18_JOINT_CLEARANCE|");
                Action<DbElement> appendElement = element =>
                {
                    text.Append(element.UniqueId).Append(':');
                    if (element.ConPts != null)
                        foreach (DbPt point in element.ConPts)
                            text.Append(Math.Round(point.X, 1)).Append(',').Append(Math.Round(point.Y, 1)).Append(',').Append(Math.Round(point.Z, 1)).Append(';');
                };

                appendElement(lowWall);
                text.Append(Math.Round(lowWall.BotBaseElev, 1)).Append('|').Append(Math.Round(lowWall.TopBaseElev, 1)).Append('|').Append(Math.Round(lowWall.Thickness, 1));
                foreach (EbWallPanel upper in (upperWalls ?? Enumerable.Empty<EbWallPanel>()).OrderBy(w => w.UniqueId))
                {
                    appendElement(upper);
                    if (holesByWall != null && holesByWall.TryGetValue(upper.UniqueId, out var holes))
                        foreach (EbWallHole hole in holes.OrderBy(h => h.UniqueId)) appendElement(hole);
                }
                foreach (EbSlab slab in (slabs ?? Enumerable.Empty<EbSlab>()).OrderBy(s => s.UniqueId))
                {
                    appendElement(slab);
                    text.Append(Math.Round(slab.Elevation, 1)).Append(',').Append(Math.Round(slab.Thickness, 1));
                }
                foreach (double value in new[] { strW, strH, lW, leg, thick, boltD, edge, gE, gD, holeD })
                    text.Append('|').Append(Math.Round(value, 3));

                ulong hash = 1469598103934665603UL;
                foreach (char value in text.ToString()) { hash ^= value; hash *= 1099511628211UL; }
                return hash.ToString("X16");
            }

            private void AddL(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double edge, double gE, double gD, double h)
            {
                generatedInterfacePoints.Add(new DbPt(p.X, p.Y, elev));
                EbVerticalLPlate up = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev), new DbPt(p.X + dW.X, p.Y + dW.Y, elev), new DbPt(p.X + nO.X, p.Y + nO.Y, elev), new DbPt(p.X, p.Y, elev - 1), doc.IsPreview);
                up.IsInitializing = true;
                up.PlateWidth = w; up.WallLegLength = l; up.SlabLegLength = l; up.PlateThickness = t; up.BoltDiameter = b; up.EdgeDist = edge; up.GrooveExt = gE; up.GrooveDepth = gD; up.BoltHoleDepth = h;
                TagGeneratedElement(up);
                up.IsInitializing = false;
                StagePlate(up, v);

                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1), doc.IsPreview);
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.EdgeDist = edge; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                TagGeneratedElement(low);
                low.IsInitializing = false;
                StagePlate(low, v);
            }

            // 门洞区域：只布下侧L板（Step9已在上方布平钢板）
            private void AddLowerLOnly(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double edge, double gE, double gD, double h)
            {
                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1), doc.IsPreview);
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.EdgeDist = edge; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                TagGeneratedElement(low);
                low.IsInitializing = false;
                StagePlate(low, v);
            }

            // 顶层内墙/门洞对齐：下侧L板，2D不显示（Step9平钢板已负责2D）
            private void AddLowerLOnlySuppressed(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double edge, double gE, double gD, double h)
            {
                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1), doc.IsPreview);
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.EdgeDist = edge; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                low.Suppress2D = true;
                TagGeneratedElement(low);
                low.IsInitializing = false;
                StagePlate(low, v);
            }

            private void AddBottomLOnly(View v, DbPt p, DbPt dW, DbPt nIntoWall,
                double elev, double sT, double w, double l, double t, double b,
                double edge, double gE, double gD, double h)
            {
                EbVerticalLPlate lpB = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1), doc.IsPreview);
                lpB.IsInitializing = true; lpB.PlateWidth = w; lpB.WallLegLength = l; lpB.SlabLegLength = l; lpB.PlateThickness = t; lpB.BoltDiameter = b; lpB.EdgeDist = edge; lpB.GrooveExt = gE; lpB.GrooveDepth = gD; lpB.BoltHoleDepth = h; TagGeneratedElement(lpB); lpB.IsInitializing = false;
                 StagePlate(lpB, v);
            }

            private void AddSingleSidedRoofCover(View v, DbPt wallCenter, DbPt dW,
                DbPt slabDirection, double wallThickness, double elev,
                double w, double l, double t, double b, double edge,
                double gE, double gD, double h)
            {
                // 单侧盖板只覆盖楼板侧L板的水平肢，不跨越、更不穿入墙体。
                double coverLength = l;
                double centerShift = wallThickness / 2.0 + l / 2.0;
                DbPt topCoverCenter = new DbPt(
                    wallCenter.X + slabDirection.X * centerShift,
                    wallCenter.Y + slabDirection.Y * centerShift,
                    elev);
                EbCoverPlate cp = new EbCoverPlate(topCoverCenter,
                    new DbPt(topCoverCenter.X + dW.X, topCoverCenter.Y + dW.Y, elev),
                    new DbPt(topCoverCenter.X, topCoverCenter.Y, elev - 1), doc.IsPreview);
                cp.IsInitializing = true;
                cp.PlateWidth = w; cp.LegLength = coverLength; cp.PlateThickness = t;
                cp.BoltDiameter = b; cp.EdgeDist = edge; cp.GrooveExt = gE;
                cp.GrooveDepth = gD; cp.BoltHoleDepth = h;
                cp.Suppress2D = true; TagGeneratedElement(cp); cp.IsInitializing = false;
                StagePlate(cp, v);
            }

            private void AddDoubleSidedRoofSlabPlate(View v, DbPt wallCenter, DbPt dW,
                DbPt slabDirection, double wallThickness, double elev,
                double w, double l, double t, double b, double edge, double gE, double gD)
            {
                // 双侧采用项目既有的楼板平钢板：中心空档恰好包络下墙厚，左右两翼分别落在两块楼板上。
                // BoltNumPerSide 保持 EbSlabPlate 的既定默认/面板值，不在墙板连接命令中改写孔数。
                DbPt center = new DbPt(wallCenter.X, wallCenter.Y, elev);
                EbSlabPlate plate = new EbSlabPlate(center,
                    new DbPt(center.X + dW.X, center.Y + dW.Y, elev),
                    new DbPt(center.X, center.Y, elev + 1.0), doc.IsPreview);
                plate.IsInitializing = true;
                plate.BaseWidth = l; plate.BaseHeight = w; plate.CenterGap = wallThickness;
                plate.PlateThickness = t; plate.BoltDiameter = b; plate.EdgeDist = edge;
                plate.GrooveExt = gE; plate.GrooveDepth = gD;
                TagGeneratedElement(plate);
                plate.IsInitializing = false;
                StagePlate(plate, v);
            }

            private void AddLongStraightPlate(View v, DbPt p, DbPt dW, DbPt nIntoWall, double elev, double sT, double strW, double strH, double thick, double boltD, double edge, double lW, double leg)
            {
                generatedInterfacePoints.Add(new DbPt(p.X, p.Y, elev));
                double totalH = 2 * strH + sT + 20.0;
                double outerCenterZ = elev - sT / 2.0;
                List<double> preciseZOffs = new List<double> { (elev + edge) - outerCenterZ, (elev + leg - edge) - outerCenterZ, (elev - sT - edge) - outerCenterZ, (elev - sT - leg + edge) - outerCenterZ };
                EbStraightPlate sp = new EbStraightPlate(new DbPt(p.X, p.Y, outerCenterZ), new DbPt(p.X + dW.X, p.Y + dW.Y, outerCenterZ), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, outerCenterZ), doc.IsPreview);
                sp.IsInitializing = true;
                sp.PlateWidth = strW; sp.PlateHeight = totalH; sp.PlateThickness = thick; sp.BoltDiameter = boltD;
                // Match the L plate columns even when the backing plate is wider.
                double boltOffset = (sT > 0 ? lW : strW) / 2.0 - edge;
                sp.LeftBolt = boltOffset; sp.RightBolt = boltOffset; sp.CustomZOffsets = preciseZOffs;
                sp.GrooveDepth = layoutGroove; sp.GrooveExtension = layoutExtension;
                sp.Suppress2D = true; TagGeneratedElement(sp); sp.IsInitializing = false;
                StagePlate(sp, v);
            }

            private void AddVerticalPad(View v, DbPt p, DbPt dW, DbPt nIntoWall, double elev, double sT, double w, double leg, double thick, double boltD, double edge)
            {
                EbStraightPlate spO = new EbStraightPlate(new DbPt(p.X, p.Y, elev - sT - leg / 2.0), new DbPt(p.X + dW.X, p.Y + dW.Y, 0), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, 0), doc.IsPreview);
                spO.IsInitializing = true;
                spO.PlateWidth = w; spO.PlateHeight = leg + 40; spO.PlateThickness = thick; spO.BoltDiameter = boltD;
                spO.LeftBolt = w / 2.0 - edge; spO.RightBolt = w / 2.0 - edge;
                spO.CustomZOffsets = new List<double> { -(leg / 2.0 - edge), leg / 2.0 - edge };
                spO.Suppress2D = true; TagGeneratedElement(spO); spO.IsInitializing = false;
                StagePlate(spO, v);
            }

            // 盖板：配对L板做对穿夹心，尺寸完全对标L板肢长
            private void AddCoverPlate(View v, DbPt p, DbPt dW, DbPt nIntoWall, double zCenter, double w, double leg, double thick, double boltD, double edge, double gE, double gD, double holeD, List<double> customZ = null)
            {
                EbCoverPlate cp = new EbCoverPlate(new DbPt(p.X, p.Y, zCenter), new DbPt(p.X + dW.X, p.Y + dW.Y, zCenter), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, zCenter), doc.IsPreview);
                cp.IsInitializing = true;
                cp.PlateWidth = w; cp.LegLength = leg; cp.PlateThickness = thick; cp.BoltDiameter = boltD; cp.EdgeDist = edge; cp.GrooveExt = gE; cp.GrooveDepth = gD; cp.BoltHoleDepth = holeD;
                cp.Suppress2D = true;
                if (customZ != null) cp.CustomZOffsets = customZ;
                TagGeneratedElement(cp);
                cp.IsInitializing = false;
                StagePlate(cp, v);
            }

            // ===== 查找Step9平钢板在墙上的投影范围（从预缓存列表过滤，不重复扫视图）=====
            private List<EbSlabPlate> FindSlabPlatesInRange(List<EbSlabPlate> plates, double rangeSt, double rangeEd, DbPt L1, DbPt dirW)
            {
                List<Tuple<double, EbSlabPlate>> pairs = new List<Tuple<double, EbSlabPlate>>();
                foreach (var sp in plates)
                {
                    double proj = (sp.ConPts[0].X - L1.X) * dirW.X + (sp.ConPts[0].Y - L1.Y) * dirW.Y;
                    if (proj > rangeSt && proj < rangeEd)
                        pairs.Add(new Tuple<double, EbSlabPlate>(proj, sp));
                }
                pairs.Sort((a, b) => a.Item1.CompareTo(b.Item1));
                return pairs.Select(p => p.Item2).ToList();
            }

            // ==========================================
            // 🚀 核心探针算法：替换原有的模糊大圆检测，彻底阻断十字交接误判
            // ==========================================
            private EbSlab GetSlabAt(List<EbSlab> slabs, DbPt pWallC, DbPt nIntoRoom, double wallThick)
            {
                // 多根探针：从墙表面逐步深入房间，适应有凹槽和无凹槽两种墙体
                double[] testDists = { wallThick / 2.0 + 5.0, wallThick / 2.0 + 30.0, wallThick / 2.0 + 80.0, wallThick / 2.0 + 200.0 };

                foreach (var s in slabs)
                {
                    if (s.ConPts.Count < 4) continue;
                    List<DbPt> poly = s.ConPts.Take(4).ToList();

                    foreach (double dist in testDists)
                    {
                        DbPt testPt = new DbPt(pWallC.X + nIntoRoom.X * dist, pWallC.Y + nIntoRoom.Y * dist, 0);

                        // 必须从数学上严格验证探针的坐标落在楼板的多边形投影内部！
                        if (PointInPolygon(testPt, poly) > 0)
                        {
                            return s;
                        }
                    }
                }
                return null;
            }

            // 二维多边形射线求交法核心
            private int PointInPolygon(DbPt pt, List<DbPt> poly)
            {
                int intersectCount = 0;
                for (int i = 0; i < poly.Count; i++)
                {
                    DbPt p1 = poly[i]; DbPt p2 = poly[(i + 1) % poly.Count];

                    // 边缘容差判定
                    double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y));
                    double dist = 0;
                    if (l2 == 0) dist = Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y)));
                    else
                    {
                        double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                        DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                        dist = Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y)));
                    }
                    if (dist < 5.0) return 2; // 正好在边界上，也算命中

                    // 射线穿透计数
                    if (((p1.Y > pt.Y) != (p2.Y > pt.Y)) && (pt.X < (p2.X - p1.X) * (pt.Y - p1.Y) / (p2.Y - p1.Y) + p1.X))
                    {
                        intersectCount++;
                    }
                }
                return (intersectCount % 2 == 1) ? 1 : 0; // 奇数次穿透证明点在内部
            }

            private DbPt GetDir(DbPt p1, DbPt p2)
            {
                double dx = p2.X - p1.X; double dy = p2.Y - p1.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                return len == 0 ? new DbPt(1, 0, 0) : new DbPt(dx / len, dy / len, 0);
            }

            private double DistanceToPolygon(DbPt pt, List<DbPt> poly)
            {
                double minDist = double.MaxValue;
                for (int i = 0; i < poly.Count; i++)
                {
                    DbPt p1 = poly[i]; DbPt p2 = poly[(i + 1) % poly.Count];
                    double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y));
                    if (l2 == 0) { minDist = Math.Min(minDist, Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y)))); continue; }
                    double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                    DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                    minDist = Math.Min(minDist, Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y))));
                }
                return minDist;
            }
        }
    }
}
