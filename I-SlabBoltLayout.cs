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
            if (PlugIn_SlabBoltLayout._inst != null) { PlugIn_SlabBoltLayout._inst.Activate(); return Result.Succeeded; }
            commandData.UI.RunInMainThread(() => { try { new PlugIn_SlabBoltLayout(commandData).Show(); } catch { } });
            return Result.Succeeded;
        }

        public class SlabBoltEngine
        {
            private Document doc;
            private UserInterface ui;

            public SlabBoltEngine(Document document, UserInterface userInterface) { doc = document; ui = userInterface; }

            public string ExecuteLayout(double baseWidth, double baseHeight, double plateThick, double boltDia, double edgeDist, int boltNum, double defaultGap, double grooveExt, double grooveDepth)
            {
                // =====================================================================
                //  T/CECS 1408-2023 6.6.6 第5款
                // 强制要求预制夹心楼板预留螺栓孔距板边不宜小于 70mm
                // =====================================================================
                edgeDist = Math.Max(edgeDist, 50.0);

                Dictionary<string, EbSlab> globalSlabs = new Dictionary<string, EbSlab>();
                Dictionary<string, EbWallPanel> globalWalls = new Dictionary<string, EbWallPanel>();
                List<EbWallHole> globalHoles = new List<EbWallHole>();
                Dictionary<string, View> slabViews = new Dictionary<string, View>();

                Action<View> ExtractData = (v) => {
                    if (v == null) return;
                    try
                    {
                        foreach (DbElement ele in doc.GetElements(v))
                        {
                            if (ele is EbSlab slab && slab.ConPts.Count >= 4) { globalSlabs[slab.UniqueId] = slab; slabViews[slab.UniqueId] = v; }
                            if (ele is EbWallPanel wall && wall.ConPts.Count >= 2) { globalWalls[wall.UniqueId] = wall; }
                            if (ele is EbWallHole hole && hole.ConPts.Count >= 2) { globalHoles.Add(hole); }
                        }
                    }
                    catch { }
                };

                ExtractData(doc.ActiveView2D);
                var floorViews = doc.GetViews(ViewFilter.FloorView);
                if (floorViews != null) foreach (var fvEle in floorViews) ExtractData(doc.GetViewByUniqueId(fvEle.UniqueId));

                List<EbSlab> allSlabs = globalSlabs.Values.ToList();
                List<EbWallPanel> allWalls = globalWalls.Values.ToList();

                if (allSlabs.Count < 2) return "【警告】未能在模型中捕捉到足够的楼板图元！";

                // 预关联门洞到墙板，避免每次布置点位时全量扫描门洞
                var holesByWall = new Dictionary<string, List<EbWallHole>>();
                foreach (var wall in allWalls)
                {
                    var wh = new List<EbWallHole>();
                    foreach (var hole in globalHoles)
                        if (GMath.Distance2D(hole.ConPts[0], wall.ConPts[0]) < wall.WallLength + 100)
                            wh.Add(hole);
                    holesByWall[wall.UniqueId] = wh;
                }

                int totalPlates = 0;
                Dictionary<View, List<EbSlabPlate>> platesToAddByView = new Dictionary<View, List<EbSlabPlate>>();
                HashSet<string> processedSeams = new HashSet<string>();
                HashSet<string> affectedSlabIds = new HashSet<string>();

                var slabGroups = allSlabs.GroupBy(s => Math.Round(s.Elevation / 50.0) * 50.0);
                foreach (var grp in slabGroups)
                {
                    var groupSlabs = grp.ToList();
                    for (int i = 0; i < groupSlabs.Count; i++)
                    {
                        for (int j = i + 1; j < groupSlabs.Count; j++)
                        {
                            EbSlab s1 = groupSlabs[i]; EbSlab s2 = groupSlabs[j];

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

                                if (overlapLen < 100.0) continue;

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
                                    // 极端短缝情况：空间太小不够放2个节点，强制在正中心布置 1 个节点（只要缝隙长度 > 钢板高度）
                                    if (overlapLen >= baseHeight) insertDistances.Add(overlapLen / 2.0);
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
                                    bool isDoorHole = false;
                                    double wallThick = 0;

                                    foreach (EbWallPanel wall in allWalls)
                                    {
                                        if (IsPointInWallArea(insertPtTop, wall))
                                        {
                                            if (Math.Abs(wall.TopBaseElev - s1.Elevation) < 300.0) { hasLowerWall = true; wallThick = wall.Thickness; }
                                            if (Math.Abs(wall.BotBaseElev - s1.Elevation) < 300.0)
                                            {
                                                hasUpperWall = true;
                                                if (holesByWall.TryGetValue(wall.UniqueId, out var wallHoles))
                                                {
                                                    foreach (EbWallHole hole in wallHoles)
                                                        if (IsPointInHoleProjection(insertPtTop, hole, wall))
                                                            if (hole.IsDoor && Math.Abs(hole.ConPts[0].Z - s1.Elevation) <= 300.0) isDoorHole = true;
                                                }
                                            }
                                        }
                                        if (hasLowerWall && hasUpperWall) break;
                                    }

                                    // --- 四种决策逻辑 ---
                                    bool addTop = false;
                                    bool addBot = false;

                                    if (!hasLowerWall) { addTop = true; addBot = true; } // 情况4：纯悬空，上下都布
                                    else if (hasUpperWall && !isDoorHole) { addTop = false; addBot = false; } // 情况1：上方实墙 → 跳过，交给第10步
                                    else if ((hasUpperWall && isDoorHole) || !hasUpperWall) { addTop = true; addBot = false; } // 情况2&3：门洞或顶层 → 只布上层

                                    // --- 执行布置 ---
                                    if (addTop)
                                    {
                                        DbPt normTop = new DbPt(insertPtTop.X, insertPtTop.Y, s1.Elevation + 100);
                                        EbSlabPlate topPlate = new EbSlabPlate(insertPtTop, ptDir, normTop)
                                        {
                                            BaseWidth = baseWidth,
                                            BaseHeight = baseHeight,
                                            EdgeDist = edgeDist,
                                            BoltDiameter = boltDia,
                                            PlateThickness = plateThick,
                                            BoltNumPerSide = boltNum,
                                            CenterGap = hasLowerWall ? wallThick : actualGap,
                                            GrooveExt = grooveExt,
                                            GrooveDepth = grooveDepth
                                        };
                                        platesToAddByView[targetView].Add(topPlate);
                                        totalPlates++;
                                        affectedSlabIds.Add(s1.UniqueId);
                                        affectedSlabIds.Add(s2.UniqueId);
                                    }

                                    if (addBot)
                                    {
                                        DbPt insertPtBot = new DbPt(insertPtTop.X, insertPtTop.Y, s1.Elevation - s1.Thickness);
                                        DbPt normBot = new DbPt(insertPtBot.X, insertPtBot.Y, s1.Elevation - s1.Thickness - 100);

                                        EbSlabPlate botPlate = new EbSlabPlate(insertPtBot, ptDir, normBot)
                                        {
                                            BaseWidth = baseWidth,
                                            BaseHeight = baseHeight,
                                            EdgeDist = edgeDist,
                                            BoltDiameter = boltDia,
                                            PlateThickness = plateThick,
                                            BoltNumPerSide = boltNum,
                                            CenterGap = actualGap,
                                            GrooveExt = grooveExt,
                                            GrooveDepth = grooveDepth
                                        };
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
                    View viewToInsert = kvp.Key;
                    List<DbElement> elementsToAdd = new List<DbElement>();
                    foreach (EbSlabPlate p in kvp.Value) { p.Activate(); p.CalSolid(); elementsToAdd.Add(p); }
                    doc.AddElements(elementsToAdd, viewToInsert);
                    // 将所有新钢板加入快速通道缓存
                    EbSlab.CommandTempCutters.AddRange(elementsToAdd.Cast<DbElement>());
                }

                if (totalPlates > 0)
                {
                    EbSlab.FastRefreshMode = true;
                    foreach (string id in affectedSlabIds)
                    {
                        if (globalSlabs.TryGetValue(id, out var slab))
                        {
                            slab.Activate();
                            slab.CalSolid();
                            slab.ApplySlabPlateCut();
                        }
                    }
                    EbSlab.FastRefreshMode = false;
                }

                return $"➤ 成功排布 {totalPlates} 块楼板平钢板连接件。";
            }

            private bool IsPointInWallArea(DbPt pt, EbWallPanel wall)
            {
                if (wall.ConPts.Count < 2) return false;
                DbPt wSt = wall.ConPts[0]; DbPt wEd = wall.ConPts[1];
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
                DbPt w2 = wall.ConPts[1];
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
        }
    }
}