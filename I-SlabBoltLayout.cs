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

            public string ExecuteLayout(double baseWidth, double baseHeight, double plateThick, double boltDia, double edgeDist, double defaultGap, double grooveExt, double grooveDepth)
            {
                Dictionary<string, EbSlab> globalSlabs = new Dictionary<string, EbSlab>();
                Dictionary<string, EbWallPanel> globalWalls = new Dictionary<string, EbWallPanel>();
                Dictionary<string, View> slabViews = new Dictionary<string, View>();

                Action<View> ExtractData = (v) => {
                    if (v == null) return;
                    try
                    {
                        foreach (DbElement ele in doc.GetElements(v))
                        {
                            if (ele is EbSlab slab && slab.ConPts.Count >= 4) { globalSlabs[slab.UniqueId] = slab; slabViews[slab.UniqueId] = v; }
                            if (ele is EbWallPanel wall) { globalWalls[wall.UniqueId] = wall; }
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

                int totalPlates = 0;
                Dictionary<View, List<EbSlabPlate>> platesToAddByView = new Dictionary<View, List<EbSlabPlate>>();
                HashSet<string> processedSeams = new HashSet<string>();

                for (int i = 0; i < allSlabs.Count; i++)
                {
                    for (int j = i + 1; j < allSlabs.Count; j++)
                    {
                        EbSlab s1 = allSlabs[i]; EbSlab s2 = allSlabs[j];
                        if (Math.Abs(s1.Elevation - s2.Elevation) > 50.0) continue;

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
                                string seamKey = $"{Math.Round(seamMid.X, 0)}_{Math.Round(seamMid.Y, 0)}";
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
                                List<double> ratios = useLongRule ? new List<double> { 1.0 / 3.0, 2.0 / 3.0 } : new List<double> { 1.0 / 4.0, 3.0 / 4.0 };

                                foreach (double ratio in ratios)
                                {
                                    DbPt insertPtTop = new DbPt(seamStart.X + dir1.X * overlapLen * ratio + halfGapVec.X,
                                                                seamStart.Y + dir1.Y * overlapLen * ratio + halfGapVec.Y,
                                                                s1.Elevation);
                                    DbPt ptDir = new DbPt(insertPtTop.X + dir1.X, insertPtTop.Y + dir1.Y, s1.Elevation);
                                    DbPt normTop = new DbPt(insertPtTop.X, insertPtTop.Y, s1.Elevation + 100);

                                    EbSlabPlate topPlate = new EbSlabPlate(insertPtTop, ptDir, normTop)
                                    {
                                        BaseWidth = baseWidth,
                                        BaseHeight = baseHeight,
                                        EdgeDist = edgeDist,
                                        BoltDiameter = boltDia,
                                        PlateThickness = plateThick,
                                        CenterGap = actualGap,
                                        GrooveExt = grooveExt,
                                        GrooveDepth = grooveDepth
                                    };

                                    bool hasWallBelow = false;
                                    foreach (EbWallPanel wall in allWalls)
                                    {
                                        if (IsPointInWallArea(insertPtTop, wall) && Math.Abs(wall.TopBaseElev - s1.Elevation) < 300.0)
                                        {
                                            topPlate.CenterGap = wall.Thickness;
                                            hasWallBelow = true;
                                            break;
                                        }
                                    }

                                    platesToAddByView[targetView].Add(topPlate);
                                    totalPlates++;

                                    if (!hasWallBelow)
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
                                            CenterGap = topPlate.CenterGap,
                                            GrooveExt = grooveExt,
                                            GrooveDepth = grooveDepth
                                        };
                                        platesToAddByView[targetView].Add(botPlate);
                                        totalPlates++;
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
                }

                if (totalPlates > 0)
                {
                    foreach (EbSlab slab in allSlabs)
                    {
                        slab.Activate();
                        // 【彻底修复报错】：调用系统标准生命周期，不再使用被废弃的 ApplySlabPlateCut 方法
                        slab.ElePreCut();
                        slab.EleCut();
                    }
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
        }
    }
}