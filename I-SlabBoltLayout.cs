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
    [CommandType("Complex", "09. 楼板—平钢板")]
    public class Cmd_09_SlabBoltLayout : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            ConnectionLayoutWindow.Open(commandData, 2);
            return Result.Succeeded;
        }

        public class SlabBoltEngine
        {
            private sealed class PlateReservation
            {
                public double X, Y, Z, Ux, Uy, Vx, Vy, HalfAlong, HalfAcross;
            }

            private ConnectionModelAccess doc;
            public SlabBoltEngine(ConnectionModelAccess model) { doc = model; }
            private UserInterface ui;
            private readonly Action<int, string> progressReporter;

            public SlabBoltEngine(Document document, UserInterface userInterface, Action<int, string> progress = null)
            { doc = new ConnectionModelAccess(document); ui = userInterface; progressReporter = progress; }

            private void ReportProgress(int percent, string message)
            {
                if (progressReporter != null) progressReporter(Math.Max(0, Math.Min(100, percent)), message);
            }

            public string ExecuteLayout(double baseWidth, double baseHeight, double plateThick, double boltDia, double edgeDist, int boltNum, double defaultGap, double grooveExt, double grooveDepth,
                bool quickMode = true)
            {
                doc.RequireNodeParameters("slab",baseWidth,baseHeight,plateThick,boltDia,edgeDist,boltNum,defaultGap,grooveExt,grooveDepth);
                AnalysisIfcExporter.CheckSection(plateThick,grooveDepth,boltDia,grooveExt);
                // =====================================================================
                //  T/CECS 1408-2023 6.6.6 第5款
                // 强制要求预制夹心楼板预留螺栓孔距板边不宜小于 70mm
                // =====================================================================
                doc.BeginPlacement();
                try
                {
                    edgeDist = Math.Max(edgeDist, 50.0);
                    if (!(edgeDist*2+boltDia<=baseHeight && (boltNum==2?boltDia:edgeDist*2+boltDia)<=baseWidth))
                        throw new InvalidOperationException("螺栓孔超过楼板钢板边界或孔距小于孔径。请调整钢板尺寸与孔边距。");

                    Dictionary<string, EbSlab> globalSlabs = new Dictionary<string, EbSlab>();
                    Dictionary<string, EbWallPanel> globalWalls = new Dictionary<string, EbWallPanel>();
                    List<EbWallHole> globalHoles = new List<EbWallHole>();
                    HashSet<string> globalHoleIds = new HashSet<string>();
                    Dictionary<string, View> slabViews = new Dictionary<string, View>();
                    Dictionary<string, EbSlabPlate> existingPlates = new Dictionary<string, EbSlabPlate>();

                    Action<View> ExtractData = (v) => {
                        if (v == null) return;
                        try
                        {
                            foreach (DbElement ele in doc.GetElements(v))
                            {
                                if (ele is EbSlab slab && slab.ConPts.Count >= 4) { globalSlabs[slab.UniqueId] = slab; slabViews[slab.UniqueId] = v; }
                                if (ele is EbSlabPlate existingPlate
                                    && !ConnectionWorkflowRules.IsWallAssemblyPlate(existingPlate.LayoutSourceWallUid, existingPlate.LayoutAssemblyId))
                                    existingPlates[existingPlate.UniqueId] = existingPlate;
                                if (ele is EbWallPanel wall && wall.ConPts.Count >= 2) { globalWalls[wall.UniqueId] = wall; }
                                if (ele is EbWallHole hole && hole.ConPts.Count >= 2 && globalHoleIds.Add(hole.UniqueId)) { globalHoles.Add(hole); }
                            }
                        }
                        catch { if (doc.IsPreview) throw; }
                    };

                    ExtractData(doc.ActiveView2D);
                    var floorViews = doc.GetViews(ViewFilter.FloorView);
                    if (floorViews != null) foreach (var fvEle in floorViews) ExtractData(doc.GetViewByUniqueId(fvEle.UniqueId));

                    List<EbSlab> allSlabs = globalSlabs.Values.ToList();
                    List<EbWallPanel> allWalls = globalWalls.Values.ToList();

                    if (allSlabs.Count < 2) return "【警告】未能在模型中捕捉到足够的楼板图元！";
                    ReportProgress(10, $"已读取 {allSlabs.Count} 块楼板、{allWalls.Count} 片墙和 {globalHoles.Count} 个洞口");
                    if (existingPlates.Count > 0)
                    {
                        ReportProgress(12, $"正在替换既有楼板拼缝连接，共 {existingPlates.Count} 个构件");
                        foreach (EbSlabPlate existingPlate in existingPlates.Values) doc.RemoveElement(existingPlate);
                    }

                    // 按墙底/墙顶标高建立索引。候选点只检查相邻楼层墙板，避免每个点全楼扫描。
                    var wallsByBottom = allWalls.GroupBy(w => ElevationKey(w.BotBaseElev))
                        .ToDictionary(g => g.Key, g => g.ToList());
                    var wallsByTop = allWalls.GroupBy(w => ElevationKey(w.TopBaseElev))
                        .ToDictionary(g => g.Key, g => g.ToList());

                    // 预关联门洞到墙板，避免每次布置点位时全量扫描门洞
                    var holesByWall = new Dictionary<string, List<EbWallHole>>();
                    foreach (var wall in allWalls)
                    {
                        var wh = new List<EbWallHole>();
                        foreach (var hole in globalHoles)
                            if (HoleBelongsToWall(hole, wall))
                                wh.Add(hole);
                        holesByWall[wall.UniqueId] = wh;
                    }

                    int totalPlates = 0;
                    int overlappingCandidatesSkipped = 0;
                    var plateReservations = new List<PlateReservation>();
                    Dictionary<View, List<EbSlabPlate>> platesToAddByView = new Dictionary<View, List<EbSlabPlate>>();
                    HashSet<string> processedSeams = new HashSet<string>();
                    HashSet<string> affectedSlabIds = new HashSet<string>();

                    var slabGroups = allSlabs.GroupBy(s => Math.Round(s.Elevation / 50.0) * 50.0);
                    var slabGroupList = slabGroups.ToList();
                    int processedGroups = 0;
                    foreach (var grp in slabGroupList)
                    {
                        processedGroups++;
                        ReportProgress(10 + (int)(55.0 * processedGroups / Math.Max(1, slabGroupList.Count)),
                            $"正在检查第 {processedGroups}/{slabGroupList.Count} 个楼层的楼板拼缝");
                        var groupSlabs = grp.ToList();
                        for (int i = 0; i < groupSlabs.Count; i++)
                        {
                            for (int j = i + 1; j < groupSlabs.Count; j++)
                            {
                                EbSlab s1 = groupSlabs[i]; EbSlab s2 = groupSlabs[j];
                                // A single flat plate cannot seat on a stepped top or soffit.
                                if (Math.Abs(s1.Elevation - s2.Elevation) > 0.01 || Math.Abs(s1.Thickness - s2.Thickness) > 0.01) continue;

                            for (int e1 = 0; e1 < 4; e1++)
                            {
                                DbPt p1Start = s1.ConPts[e1]; DbPt p1End = s1.ConPts[(e1 + 1) % 4];
                                for (int e2 = 0; e2 < 4; e2++)
                                {
                                    DbPt p2Start = s2.ConPts[e2]; DbPt p2End = s2.ConPts[(e2 + 1) % 4];

                                    DbPt d1 = new DbPt(p1End.X - p1Start.X, p1End.Y - p1Start.Y, 0);
                                    double L1 = Math.Sqrt(d1.X * d1.X + d1.Y * d1.Y);
                                    if (L1 < 1.0) continue;
                                    DbPt dir1 = new DbPt(d1.X / L1, d1.Y / L1, 0);
                                    DbPt cross1 = new DbPt(-dir1.Y, dir1.X, 0);

                                    DbPt d2 = new DbPt(p2End.X - p2Start.X, p2End.Y - p2Start.Y, 0);
                                    double L2 = Math.Sqrt(d2.X * d2.X + d2.Y * d2.Y);
                                    if (L2 < 1.0) continue;
                                    DbPt dir2 = new DbPt(d2.X / L2, d2.Y / L2, 0);

                                    double crossZ = dir1.X * dir2.Y - dir1.Y * dir2.X;
                                    if (Math.Abs(crossZ) > 0.05) continue;

                                    DbPt v1to2 = new DbPt(p2Start.X - p1Start.X, p2Start.Y - p1Start.Y, 0);
                                    double distToLine = Math.Abs(v1to2.X * cross1.X + v1to2.Y * cross1.Y);
                                    if (distToLine > 100.0) continue;

                                    double projS = v1to2.X * dir1.X + v1to2.Y * dir1.Y;
                                    DbPt v1to2E = new DbPt(p2End.X - p1Start.X, p2End.Y - p1Start.Y, 0);
                                    double projE = v1to2E.X * dir1.X + v1to2E.Y * dir1.Y;

                                    double minP = Math.Min(projS, projE);
                                    double maxP = Math.Max(projS, projE);

                                    double overS = Math.Max(0, minP);
                                    double overE = Math.Min(L1, maxP);
                                    double overlapLen = overE - overS;

                                    double grooveLength = baseHeight + 2.0 * grooveExt;
                                    if (overlapLen < grooveLength - 1e-6) continue;

                                    DbPt seamStart = new DbPt(p1Start.X + dir1.X * overS, p1Start.Y + dir1.Y * overS, s1.Elevation);
                                    DbPt seamEnd = new DbPt(p1Start.X + dir1.X * overE, p1Start.Y + dir1.Y * overE, s1.Elevation);

                                    DbPt seamMid = new DbPt((seamStart.X + seamEnd.X) / 2.0, (seamStart.Y + seamEnd.Y) / 2.0, s1.Elevation);
                                    string seamKey = $"{Math.Round(seamMid.X, 0)}_{Math.Round(seamMid.Y, 0)}_{Math.Round(s1.Elevation, 0)}";
                                    if (processedSeams.Contains(seamKey)) continue;
                                    processedSeams.Add(seamKey);

                                    View targetView = slabViews[s1.UniqueId];
                                    if (!platesToAddByView.ContainsKey(targetView)) platesToAddByView[targetView] = new List<EbSlabPlate>();

                                    double gapProj = v1to2.X * cross1.X + v1to2.Y * cross1.Y;
                                    double actualGap = Math.Abs(gapProj);
                                    DbPt halfGapVec = new DbPt(cross1.X * (gapProj / 2.0), cross1.Y * (gapProj / 2.0), 0);

                                    double S1L1 = GMath.Distance2D(s1.ConPts[0], s1.ConPts[1]);
                                    double S1L2 = GMath.Distance2D(s1.ConPts[1], s1.ConPts[2]);
                                    double s1Max = Math.Max(S1L1, S1L2);
                                    bool s1IsLong = Math.Abs(L1 - s1Max) < 10.0;

                                    double S2L1 = GMath.Distance2D(s2.ConPts[0], s2.ConPts[1]);
                                    double S2L2 = GMath.Distance2D(s2.ConPts[1], s2.ConPts[2]);
                                    double s2Max = Math.Max(S2L1, S2L2);
                                    bool s2IsLong = Math.Abs(L2 - s2Max) < 10.0;

                                    bool useLongRule = s1IsLong && s2IsLong && Math.Abs(overlapLen - s1Max) < 10.0;

                                    // =====================================================================
                                    // 智能动态间距算法与物理碰撞规避
                                    // 规范 T/CECS 1408-2023 6.6.3 和 6.6.6 要求：端距 >= 150mm，间距 <= 1500mm
                                    // =====================================================================
                                    List<double> insertDistances = new List<double>();

                                    // 钢板中心点到其外侧螺栓孔的纵向绝对距离
                                    double boltOffset = (baseHeight / 2.0) - edgeDist;
                                    // 为满足孔距板端>=150mm，推算出钢板【中心点】的极限最小端距
                                    double minEndDist = 150.0 + Math.Max(0, boltOffset);

                                    // 碰撞检测：如果首尾各放一个，两块钢板加上安全间距（50mm）是否会发生物理重叠？
                                    if (overlapLen < (minEndDist * 2) + baseHeight + 50.0)
                                    {
                                        // 放得下完整钢板和槽口时，短缝在有效重叠段中心布置一处。
                                        insertDistances.Add(overlapLen / 2.0);
                                    }
                                    else
                                    {
                                        // 常规情况：根据长短边拼接原则，先计算”理想美学端距” (长边1/3，短边1/4)
                                        double idealEndDist = useLongRule ? (overlapLen / 3.0) : (overlapLen / 4.0);

                                        // 规范触底反弹：如果理想端距小于规范允许的极限距离，强制顶回极限距离
                                        double targetEndDist = Math.Max(minEndDist, idealEndDist);

                                        // 计算两端节点排好后，内部剩余的缝隙空间
                                        double innerSpace = overlapLen - 2 * targetEndDist;

                                        if (innerSpace <= 1500.0)
                                        {
                                            // 内部间距满足 <= 1500mm 的规范要求，正常布置首尾 2 个节点
                                            insertDistances.Add(targetEndDist);
                                            insertDistances.Add(overlapLen - targetEndDist);
                                        }
                                        else
                                        {
                                            // 内部间距超标！根据 1500mm 规范上限，自动计算需追加多少个节点进行均分
                                            int numGaps = (int)Math.Ceiling(innerSpace / 1500.0);
                                            double actualSpacing = innerSpace / numGaps;
                                            for (int k = 0; k <= numGaps; k++)
                                            {
                                                insertDistances.Add(targetEndDist + k * actualSpacing);
                                            }
                                        }
                                    }

                                    // 根据上面计算出的所有安全合规的位置，精准循环插入钢板
                                    foreach (double dist in insertDistances)
                                    {
                                        DbPt insertPtTop = new DbPt(seamStart.X + dir1.X * dist + halfGapVec.X,
                                                                    seamStart.Y + dir1.Y * dist + halfGapVec.Y,
                                                                    s1.Elevation);
                                        DbPt ptDir = new DbPt(insertPtTop.X + dir1.X, insertPtTop.Y + dir1.Y, s1.Elevation);

                                        // --- 探测环境：判断该点位上下墙体和门洞情况 ---
                                        bool hasLowerWall = false;
                                        bool hasUpperWall = false;
                                        bool isOpening = false;
                                        double wallThick = 0;

                                        var nearbyWalls = new List<EbWallPanel>();
                                        long slabElevationKey = ElevationKey(s1.Elevation);
                                        for (long elevationOffset = -1; elevationOffset <= 1; elevationOffset++)
                                        {
                                            List<EbWallPanel> lowerCandidates, upperCandidates;
                                            if (wallsByTop.TryGetValue(slabElevationKey + elevationOffset, out lowerCandidates)) nearbyWalls.AddRange(lowerCandidates);
                                            if (wallsByBottom.TryGetValue(slabElevationKey + elevationOffset, out upperCandidates)) nearbyWalls.AddRange(upperCandidates);
                                        }
                                        foreach (EbWallPanel wall in nearbyWalls.Distinct())
                                        {
                                            // 不能只用钢板中心点判断。平钢板横跨拼缝，中心可能位于墙轴线之外，
                                            // 但钢板实体和螺栓仍会侵入墙—板连接区，造成两套连接重叠。
                                            bool footprintHitsWall = IsPlateFootprintNearWall(insertPtTop, dir1,
                                                baseHeight / 2.0 + 50.0,
                                                baseWidth + actualGap / 2.0 + 50.0,
                                                wall);
                                            if (footprintHitsWall)
                                            {
                                                if (Math.Abs(wall.TopBaseElev - s1.Elevation) < 300.0) { hasLowerWall = true; wallThick = wall.Thickness; }
                                                if (Math.Abs(wall.BotBaseElev - s1.Elevation) < 300.0)
                                                {
                                                    hasUpperWall = true;
                                                    if (holesByWall.TryGetValue(wall.UniqueId, out var wallHoles))
                                                    {
                                                        foreach (EbWallHole hole in wallHoles)
                                                            if (IsPointInHoleProjection(insertPtTop, hole, wall))
                                                                if (Math.Abs(hole.ConPts[0].Z - s1.Elevation) <= 300.0) isOpening = true;
                                                    }
                                                }
                                            }
                                            if (hasLowerWall && hasUpperWall) break;
                                        }

                                        // --- 四种决策逻辑 ---
                                        bool addTop = false;
                                        bool addBot = false;

                                        if (isOpening) continue; // 洞口范围是严格禁布区，连接移到相邻墙肢处理
                                        // 只要钢板 footprint 与下层墙顶或上层墙底相交，该位置就不是“楼板—楼板”连接。
                                        // 顶层墙—板和起始层墙—板也统一交给第10步，防止平钢板与L板/垫板打架。
                                        if (hasLowerWall || hasUpperWall) { addTop = false; addBot = false; }
                                        else { addTop = true; addBot = true; }

                                        double reserveHalfAlong = baseHeight / 2.0 + grooveExt + 25.0;
                                        double reserveHalfAcross = baseWidth + actualGap / 2.0 + grooveExt + 25.0;
                                        if (!addTop || !addBot) continue;
                                        int startCount = plateReservations.Count;
                                        var reserveBotPoint = new DbPt(insertPtTop.X, insertPtTop.Y, s1.Elevation - s1.Thickness);
                                        if (!TryReservePlate(plateReservations, insertPtTop, dir1, reserveHalfAlong, reserveHalfAcross) ||
                                            !TryReservePlate(plateReservations, reserveBotPoint, dir1, reserveHalfAlong, reserveHalfAcross))
                                        {
                                            plateReservations.RemoveRange(startCount, plateReservations.Count - startCount);
                                            overlappingCandidatesSkipped++;
                                            continue;
                                        }
                                        if (addTop)
                                        {
                                            DbPt normTop = new DbPt(insertPtTop.X, insertPtTop.Y, s1.Elevation + 100);
                                            EbSlabPlate topPlate = new EbSlabPlate(insertPtTop, ptDir, normTop, doc.IsPreview);
                                            topPlate.IsInitializing = true;
                                            topPlate.BaseWidth = baseWidth; topPlate.BaseHeight = baseHeight; topPlate.EdgeDist = edgeDist; topPlate.BoltDiameter = boltDia; topPlate.PlateThickness = plateThick; topPlate.BoltNumPerSide = boltNum; topPlate.CenterGap = hasLowerWall ? wallThick : actualGap; topPlate.GrooveExt = grooveExt; topPlate.GrooveDepth = grooveDepth;
                                            topPlate.LightweightMode = quickMode;
                                            topPlate.IsInitializing = false;
                                            if (doc.IsPreview) doc.RecordNodeOwners(topPlate, s1.UniqueId, s2.UniqueId);
                                                else CompleteConnectionOwnership.Stamp(topPlate, new[] { s1.UniqueId, s2.UniqueId });
                                            platesToAddByView[targetView].Add(topPlate);
                                            totalPlates++;
                                            affectedSlabIds.Add(s1.UniqueId);
                                            affectedSlabIds.Add(s2.UniqueId);
                                        }

                                        if (addBot)
                                        {
                                            DbPt insertPtBot = new DbPt(insertPtTop.X, insertPtTop.Y, s1.Elevation - s1.Thickness);
                                            DbPt normBot = new DbPt(insertPtBot.X, insertPtBot.Y, s1.Elevation - s1.Thickness - 100);

                                            EbSlabPlate botPlate = new EbSlabPlate(insertPtBot,
                                                    new DbPt(ptDir.X, ptDir.Y, insertPtBot.Z), normBot, doc.IsPreview);
                                            botPlate.IsInitializing = true;
                                            botPlate.BaseWidth = baseWidth; botPlate.BaseHeight = baseHeight; botPlate.EdgeDist = edgeDist; botPlate.BoltDiameter = boltDia; botPlate.PlateThickness = plateThick; botPlate.BoltNumPerSide = boltNum; botPlate.CenterGap = actualGap; botPlate.GrooveExt = grooveExt; botPlate.GrooveDepth = grooveDepth;
                                            botPlate.LightweightMode = quickMode;
                                            botPlate.IsInitializing = false;
                                            AnalysisIfcExporter.RequirePairs(new[] { platesToAddByView[targetView].Last(), botPlate });
                                                if (doc.IsPreview) doc.RecordNodeOwners(botPlate, s1.UniqueId, s2.UniqueId);
                                                else CompleteConnectionOwnership.Stamp(botPlate, new[] { s1.UniqueId, s2.UniqueId });
                                            platesToAddByView[targetView].Add(botPlate);
                                            totalPlates++;
                                            affectedSlabIds.Add(s1.UniqueId);
                                            affectedSlabIds.Add(s2.UniqueId);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    }

                    foreach (var kvp in platesToAddByView)
                    {
                        ReportProgress(70, "候选位置检查完成，正在批量创建楼板连接");
                        View viewToInsert = kvp.Key;
                        List<DbElement> elementsToAdd = new List<DbElement>();
                        foreach (EbSlabPlate p in kvp.Value) { if (!doc.IsPreview) p.Activate(); if (!doc.IsPreview) p.CalSolid(); elementsToAdd.Add(p); }
                        doc.AddElements(elementsToAdd, viewToInsert);
                        // 将所有新钢板加入快速通道缓存
                    }

                    if (totalPlates == 0 && existingPlates.Count > 0) return "未找到新的成对孔位，已保留原拼缝钢板。";
                    doc.CommitPlacement(!quickMode, ReportProgress);

                    ReportProgress(100, quickMode ? "楼板连接快速布置完成；未执行主体布尔切割" : "楼板连接布置和实体更新完成");

                    return $"已布置 {totalPlates} 块楼板拼缝钢板，跳过 {overlappingCandidatesSkipped} 处重叠或相交位置。{(quickMode ? "主体尚未扣槽。" : "")}";
                }
                finally
                {
                    doc.DiscardPlacement();
                    if(!doc.IsPreview)
                    {
                        EbSlab.FastRefreshMode=false;
                        EbSlab.CommandTempCutters.Clear();
                    }
                }
            }

            private static bool TryReservePlate(List<PlateReservation> reservations, DbPt center, DbPt direction,
                double halfAlong, double halfAcross)
            {
                double dl = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
                if (dl < 1.0e-6) return false;
                var candidate = new PlateReservation
                {
                    X = center.X, Y = center.Y, Z = center.Z,
                    Ux = direction.X / dl, Uy = direction.Y / dl,
                    HalfAlong = halfAlong, HalfAcross = halfAcross
                };
                candidate.Vx = -candidate.Uy;
                candidate.Vy = candidate.Ux;
                foreach (PlateReservation existing in reservations)
                {
                    if (Math.Abs(existing.Z - candidate.Z) > 5.0) continue;
                    if (OrientedRectanglesOverlap(existing, candidate)) return false;
                }
                reservations.Add(candidate);
                return true;
            }

            private static bool OrientedRectanglesOverlap(PlateReservation a, PlateReservation b)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y;
                return OverlapsOnAxis(a, b, dx, dy, a.Ux, a.Uy)
                    && OverlapsOnAxis(a, b, dx, dy, a.Vx, a.Vy)
                    && OverlapsOnAxis(a, b, dx, dy, b.Ux, b.Uy)
                    && OverlapsOnAxis(a, b, dx, dy, b.Vx, b.Vy);
            }

            private static bool OverlapsOnAxis(PlateReservation a, PlateReservation b,
                double dx, double dy, double ax, double ay)
            {
                double centerDistance = Math.Abs(dx * ax + dy * ay);
                double radiusA = a.HalfAlong * Math.Abs(a.Ux * ax + a.Uy * ay)
                    + a.HalfAcross * Math.Abs(a.Vx * ax + a.Vy * ay);
                double radiusB = b.HalfAlong * Math.Abs(b.Ux * ax + b.Uy * ay)
                    + b.HalfAcross * Math.Abs(b.Vx * ax + b.Vy * ay);
                return centerDistance < radiusA + radiusB - 1.0e-6;
            }

            private bool IsPointInWallArea(DbPt pt, EbWallPanel wall)
            {
                if (wall.ConPts.Count < 2) return false;
                DbPt wSt = wall.ConPts[0]; DbPt wEd = wall.ConPts[wall.ConPts.Count - 2];
                double length = GMath.Distance2D(wSt, wEd);
                if (length < 1) return false;
                DbPt dir = new DbPt((wEd.X - wSt.X) / length, (wEd.Y - wSt.Y) / length, 0);
                DbPt cross = new DbPt(-dir.Y, dir.X, 0);
                double proj = (pt.X - wSt.X) * dir.X + (pt.Y - wSt.Y) * dir.Y;
                double dist = Math.Abs((pt.X - wSt.X) * cross.X + (pt.Y - wSt.Y) * cross.Y);
                return (proj >= -50 && proj <= length + 50) && (dist <= wall.Thickness / 2.0 + 20.0);
            }

            private bool IsPointInHoleProjection(DbPt pt, EbWallHole hole, EbWallPanel wall)
            {
                if (hole.ConPts.Count < 2 || wall.ConPts.Count < 2) return false;
                DbPt w1 = wall.ConPts[0];
                DbPt w2 = wall.ConPts[wall.ConPts.Count - 2];
                double wdx = w2.X - w1.X;
                double wdy = w2.Y - w1.Y;
                double wlen = Math.Sqrt(wdx * wdx + wdy * wdy);
                if (wlen < 0.001) return false;
                DbPt wallDir = new DbPt(wdx / wlen, wdy / wlen, 0);

                double hProj0 = (hole.ConPts[0].X - w1.X) * wallDir.X + (hole.ConPts[0].Y - w1.Y) * wallDir.Y;
                double hProj1 = (hole.ConPts[1].X - w1.X) * wallDir.X + (hole.ConPts[1].Y - w1.Y) * wallDir.Y;
                double ptProj = (pt.X - w1.X) * wallDir.X + (pt.Y - w1.Y) * wallDir.Y;

                double hMin = Math.Min(hProj0, hProj1) - 50.0;
                double hMax = Math.Max(hProj0, hProj1) + 50.0;
                return ptProj >= hMin && ptProj <= hMax;
            }

            private static bool IsPlateFootprintNearWall(DbPt center, DbPt plateDir,
                double halfAlong, double halfAcross, EbWallPanel wall)
            {
                if (wall == null || wall.ConPts.Count < 2) return false;
                DbPt w0 = wall.ConPts[0], w1 = wall.ConPts[wall.ConPts.Count - 2];
                double dl = Math.Sqrt(plateDir.X * plateDir.X + plateDir.Y * plateDir.Y);
                if (dl < 1.0e-6) return false;
                double ux = plateDir.X / dl, uy = plateDir.Y / dl;
                double vx = -uy, vy = ux;
                double expand = Math.Max(0.0, wall.Thickness / 2.0);
                double minX = -halfAlong - expand, maxX = halfAlong + expand;
                double minY = -halfAcross - expand, maxY = halfAcross + expand;
                double x0 = (w0.X - center.X) * ux + (w0.Y - center.Y) * uy;
                double y0 = (w0.X - center.X) * vx + (w0.Y - center.Y) * vy;
                double x1 = (w1.X - center.X) * ux + (w1.Y - center.Y) * uy;
                double y1 = (w1.X - center.X) * vx + (w1.Y - center.Y) * vy;
                return SegmentIntersectsBox(x0, y0, x1, y1, minX, maxX, minY, maxY);
            }

            private static bool SegmentIntersectsBox(double x0, double y0, double x1, double y1,
                double minX, double maxX, double minY, double maxY)
            {
                double t0 = 0.0, t1 = 1.0;
                double dx = x1 - x0, dy = y1 - y0;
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

            private static bool HoleBelongsToWall(EbWallHole hole, EbWallPanel wall)
            {
                if (hole == null || wall == null || hole.ConPts.Count < 2 || wall.ConPts.Count < 2) return false;
                if (Math.Abs(hole.ConPts[0].Z - wall.BotBaseElev) > 150.0) return false;
                DbPt w0 = wall.ConPts[0], w1 = wall.ConPts[wall.ConPts.Count - 2];
                double wx = w1.X - w0.X, wy = w1.Y - w0.Y;
                double wl = Math.Sqrt(wx * wx + wy * wy);
                if (wl < 1.0) return false;
                double ux = wx / wl, uy = wy / wl, nx = -uy, ny = ux;
                DbPt h0 = hole.ConPts[0], h1 = hole.ConPts[1];
                double hx = h1.X - h0.X, hy = h1.Y - h0.Y;
                double hl = Math.Sqrt(hx * hx + hy * hy);
                if (hl < 1.0 || Math.Abs((hx / hl) * ux + (hy / hl) * uy) < 0.95) return false;
                double tol = Math.Max(100.0, wall.Thickness / 2.0 + 50.0);
                if (Math.Abs((h0.X - w0.X) * nx + (h0.Y - w0.Y) * ny) > tol
                    || Math.Abs((h1.X - w0.X) * nx + (h1.Y - w0.Y) * ny) > tol) return false;
                double p0 = (h0.X - w0.X) * ux + (h0.Y - w0.Y) * uy;
                double p1 = (h1.X - w0.X) * ux + (h1.Y - w0.Y) * uy;
                return Math.Min(wl, Math.Max(p0, p1)) - Math.Max(0.0, Math.Min(p0, p1)) > 10.0;
            }

            private static long ElevationKey(double elevation)
            {
                return (long)Math.Round(elevation / 300.0, MidpointRounding.AwayFromZero);
            }
        }
    }
}
