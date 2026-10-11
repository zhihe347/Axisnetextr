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
    [CommandType("Complex", "08. 竖缝—直钢板")]
    public class Cmd_07_BoltLayout : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            ConnectionLayoutWindow.Open(commandData, 1);
            return Result.Succeeded;
        }

        public class BoltEngine
        {
            private ConnectionModelAccess doc;
            public BoltEngine(ConnectionModelAccess model) { doc = model; }
            private UserInterface ui;

            public BoltEngine(Document document, UserInterface userInterface) { doc = new ConnectionModelAccess(document); ui = userInterface; }

            // 求解两直线的几何交点算法，用于寻找真实的T型结构中心
            private DbPt GetLineIntersection(DbPt st1, DbPt ed1, DbPt st2, DbPt ed2)
            {
                double a1 = ed1.Y - st1.Y; double b1 = st1.X - ed1.X; double c1 = a1 * st1.X + b1 * st1.Y;
                double a2 = ed2.Y - st2.Y; double b2 = st2.X - ed2.X; double c2 = a2 * st2.X + b2 * st2.Y;
                double det = a1 * b2 - a2 * b1;
                if (Math.Abs(det) < 0.001) return null;
                return new DbPt((b2 * c1 - b1 * c2) / det, (a1 * c2 - a2 * c1) / det, st1.Z);
            }

            public string ExecuteLayout(double pWidth, double pHeight, double pThick, double gExt, double gDepth, double bDia)
            {
                doc.RequireNodeParameters("straight", pWidth,pHeight,pThick,gExt,gDepth,bDia);
                Dictionary<string, EbWallPanel> globalWalls = new Dictionary<string, EbWallPanel>();
                Dictionary<string, EbWallHole> globalHolesMap = new Dictionary<string, EbWallHole>();
                Dictionary<string, View> wallViews = new Dictionary<string, View>();

                Action<View> ExtractData = (v) => {
                    if (v == null) return;
                    try
                    {
                        foreach (DbElement ele in doc.GetElements(v))
                        {
                            if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) { globalWalls[wp.UniqueId] = wp; wallViews[wp.UniqueId] = v; }
                            if (ele is EbWallHole wh && wh.ConPts.Count >= 2) { globalHolesMap[wh.UniqueId] = wh; }
                        }
                    }
                    catch { if (doc.IsPreview) throw; }
                };

                ExtractData(doc.ActiveView2D);
                var floorViews = doc.GetViews(ViewFilter.FloorView);
                if (floorViews != null) foreach (var fvEle in floorViews) ExtractData(doc.GetViewByUniqueId(fvEle.UniqueId));

                List<EbWallPanel> allWalls = globalWalls.Values.ToList();
                List<EbWallHole> allHoles = globalHolesMap.Values.ToList();
                if (allWalls.Count == 0) return "【警告】未能在模型中捕捉到墙板图元！";

                int totalBolts = 0;
                Dictionary<View, List<EbStraightPlate>> platesToAddByView = new Dictionary<View, List<EbStraightPlate>>();
                HashSet<string> processedSeams = new HashSet<string>();

                for (int i = 0; i < allWalls.Count; i++)
                {
                    for (int j = i + 1; j < allWalls.Count; j++)
                    {
                        EbWallPanel w1 = allWalls[i]; EbWallPanel w2 = allWalls[j];
                        if (Math.Abs(w1.BotBaseElev - w2.BotBaseElev) > 500.0) continue;

                        DbPt A1 = w1.ConPts[0]; DbPt B1 = w1.ConPts[1];
                        DbPt A2 = w2.ConPts[0]; DbPt B2 = w2.ConPts[1];

                        double minDist = double.MaxValue; DbPt[] pair = new DbPt[2];
                        double dist1 = GMath.Distance2D(A1, A2); if (dist1 < minDist) { minDist = dist1; pair[0] = A1; pair[1] = A2; }
                        double dist2 = GMath.Distance2D(A1, B2); if (dist2 < minDist) { minDist = dist2; pair[0] = A1; pair[1] = B2; }
                        double dist3 = GMath.Distance2D(B1, A2); if (dist3 < minDist) { minDist = dist3; pair[0] = B1; pair[1] = A2; }
                        double dist4 = GMath.Distance2D(B1, B2); if (dist4 < minDist) { minDist = dist4; pair[0] = B1; pair[1] = B2; }

                        if (minDist > 5.0 && minDist < 50.0)
                        {
                            DbPt dir1 = GetDir(A1, B1); DbPt dir2 = GetDir(A2, B2);
                            double dot = dir1.X * dir2.X + dir1.Y * dir2.Y;

                            // 共线直缝
                            if (Math.Abs(Math.Abs(dot) - 1.0) < 0.05)
                            {
                                if (DistanceToInfiniteLine(pair[1], A1, B1) < 10.0)
                                {
                                    DbPt seamCenter = new DbPt((pair[0].X + pair[1].X) / 2.0, (pair[0].Y + pair[1].Y) / 2.0, w1.BotBaseElev);
                                    double baseLayer = Math.Round(w1.BotBaseElev / 100.0);
                                    string seamKey = $"{Math.Round(seamCenter.X, 0)}_{Math.Round(seamCenter.Y, 0)}_{baseLayer}";

                                    if (processedSeams.Contains(seamKey)) continue;

                                    List<EbWallPanel> perpWalls = new List<EbWallPanel>();
                                    foreach (EbWallPanel w3 in allWalls)
                                    {
                                        if (w3 == w1 || w3 == w2) continue;
                                        if (Math.Abs(w3.BotBaseElev - w1.BotBaseElev) > 500.0) continue;
                                        if (PointToLineSegmentDistance(seamCenter, w3.ConPts[0], w3.ConPts[1]) < 250.0)
                                        {
                                            DbPt dir3 = GetDir(w3.ConPts[0], w3.ConPts[1]);
                                            if (Math.Abs(dir1.X * dir3.X + dir1.Y * dir3.Y) < 0.2) perpWalls.Add(w3);
                                        }
                                    }

                                    // 跳过十字交叉
                                    if (perpWalls.Count > 1) continue;

                                    processedSeams.Add(seamKey);

                                    bool isTNode = (perpWalls.Count == 1);
                                    DbPt tWallNorm = null;
                                    double tNodeThick = 0.0;

                                    // 还原真正的理论结构中线
                                    DbPt trueSeamOrigin = new DbPt(seamCenter.X, seamCenter.Y, seamCenter.Z);

                                    if (isTNode)
                                    {
                                        EbWallPanel w3 = perpWalls[0];
                                        tNodeThick = w3.Thickness;
                                        DbPt pOther = w3.ConPts[0];
                                        if (GMath.Distance2D(w3.ConPts[0], seamCenter) < GMath.Distance2D(w3.ConPts[1], seamCenter)) pOther = w3.ConPts[1];
                                        tWallNorm = GetDir(seamCenter, pOther);

                                        DbPt inter = GetLineIntersection(w3.ConPts[0], w3.ConPts[1], seamCenter, new DbPt(seamCenter.X + dir1.X, seamCenter.Y + dir1.Y, seamCenter.Z));
                                        if (inter != null) trueSeamOrigin = new DbPt(inter.X, inter.Y, seamCenter.Z);
                                    }

                                    DbPt norm = new DbPt(-dir1.Y, dir1.X, 0);
                                    double tHalf = w1.Thickness / 2.0;

                                    // 以真实结构中线 trueSeamOrigin 为基准排布
                                    DbPt centerF1 = new DbPt(trueSeamOrigin.X + norm.X * tHalf, trueSeamOrigin.Y + norm.Y * tHalf, 0);
                                    DbPt unitDirF1 = new DbPt(dir1.X, dir1.Y, 0);
                                    DbPt unitNormF1 = new DbPt(-norm.X, -norm.Y, 0);
                                    DbPt dirPtF1 = new DbPt(centerF1.X + unitDirF1.X, centerF1.Y + unitDirF1.Y, 0);
                                    DbPt normPtF1 = new DbPt(centerF1.X + unitNormF1.X, centerF1.Y + unitNormF1.Y, 0);

                                    DbPt centerF2 = new DbPt(trueSeamOrigin.X - norm.X * tHalf, trueSeamOrigin.Y - norm.Y * tHalf, 0);
                                    DbPt unitDirF2 = new DbPt(-dir1.X, -dir1.Y, 0);
                                    DbPt unitNormF2 = new DbPt(norm.X, norm.Y, 0);
                                    DbPt dirPtF2 = new DbPt(centerF2.X + unitDirF2.X, centerF2.Y + unitDirF2.Y, 0);
                                    DbPt normPtF2 = new DbPt(centerF2.X + unitNormF2.X, centerF2.Y + unitNormF2.Y, 0);

                                    bool skipF1 = false; bool skipF2 = false;

                                    if (isTNode && tWallNorm != null)
                                    {
                                        if (tWallNorm.X * norm.X + tWallNorm.Y * norm.Y > 0) skipF1 = true;
                                        else skipF2 = true;
                                    }

                                    View targetView = wallViews[w1.UniqueId];
                                    List<EbLShapedPlate> viewLPlates = new List<EbLShapedPlate>();
                                    foreach (DbElement ele in doc.GetElements(targetView))
                                    {
                                        if (ele is EbLShapedPlate lp) viewLPlates.Add(lp);
                                    }

                                    // 物理断缝区域计算
                                    DbPt dVec = new DbPt(dir1.X, dir1.Y, 0);
                                    double p1End = (pair[0].X - trueSeamOrigin.X) * dVec.X + (pair[0].Y - trueSeamOrigin.Y) * dVec.Y;
                                    double p2End = (pair[1].X - trueSeamOrigin.X) * dVec.X + (pair[1].Y - trueSeamOrigin.Y) * dVec.Y;
                                    double gapS = Math.Min(p1End, p2End);
                                    double gapE = Math.Max(p1End, p2End);

                                    // =====================================================================
                                    // 核心修改：强制对齐机制，采用“木桶效应”截取最短有效高度
                                    // =====================================================================
                                    double effTop1 = w1.TopBaseElev - (w1.HasNotch ? w1.LapDepth : 0);
                                    double effTop2 = w2.TopBaseElev - (w2.HasNotch ? w2.LapDepth : 0);
                                    double wallTop = Math.Min(effTop1, effTop2);
                                    double wallBot = Math.Max(w1.BotBaseElev, w2.BotBaseElev);
                                    double wallH = wallTop - wallBot;
                                    // =====================================================================

                                    EbWallHole seamHole = null;
                                    foreach (var hole in allHoles)
                                    {
                                        if (Math.Abs(hole.ConPts[0].Z - wallBot) > 500.0) continue;
                                        DbPt hC = new DbPt((hole.ConPts[0].X + hole.ConPts[1].X) / 2.0, (hole.ConPts[0].Y + hole.ConPts[1].Y) / 2.0, 0);
                                        if (GMath.Distance2D(trueSeamOrigin, hole.ConPts[0]) < 20.0 || GMath.Distance2D(trueSeamOrigin, hole.ConPts[1]) < 20.0 || GMath.Distance2D(trueSeamOrigin, hC) < hole.OpeningWidth / 2.0 + 20.0) { seamHole = hole; break; }
                                    }

                                    List<double> zLevels = new List<double>();
                                    if (seamHole != null)
                                    {
                                        double hBottom = wallBot + seamHole.SillHeight; double hTop = hBottom + seamHole.OpeningHeight;
                                        if (seamHole.SillHeight < 100.0 || seamHole.IsDoor) { double segLen = wallTop - hTop; if (segLen > pHeight + 50.0) zLevels.Add(hTop + segLen / 2.0); }
                                        else { double segBotLen = hBottom - wallBot; if (segBotLen > pHeight + 50.0) zLevels.Add(wallBot + segBotLen / 2.0); double segTopLen = wallTop - hTop; if (segTopLen > pHeight + 50.0) zLevels.Add(hTop + segTopLen / 2.0); }
                                    }
                                    else
                                    {
                                        if (wallH >= 1000.0) { zLevels.Add(wallBot + wallH / 3.0); zLevels.Add(wallBot + wallH * 2.0 / 3.0); }
                                        else zLevels.Add(wallBot + wallH / 2.0);
                                    }
                                    zLevels.RemoveAll(z => z < wallBot + pHeight / 2.0 || z > wallTop - pHeight / 2.0);

                                    if (!platesToAddByView.ContainsKey(targetView)) platesToAddByView[targetView] = new List<EbStraightPlate>();

                                    foreach (double z in zLevels)
                                    {
                                        if (!skipF1)
                                        {
                                            GetLPlateProjections(viewLPlates, trueSeamOrigin, pWidth, unitDirF1, isTNode, tNodeThick, gDepth, out double lw1, out double rw1, out double lb1, out double rb1);
                                            EbStraightPlate p1 = new EbStraightPlate(new DbPt(centerF1.X, centerF1.Y, z), new DbPt(dirPtF1.X, dirPtF1.Y, z), new DbPt(normPtF1.X, normPtF1.Y, z), doc.IsPreview);
                                            p1.IsInitializing = true;
                                            p1.LeftW = lw1; p1.RightW = rw1; p1.LeftBolt = lb1; p1.RightBolt = rb1; p1.PlateHeight = pHeight; p1.PlateThickness = pThick; p1.BoltDiameter = bDia; p1.GrooveExtension = gExt; p1.GrooveDepth = gDepth; p1.GapStart = gapS; p1.GapEnd = gapE;
                                            p1.IsInitializing = false;
                                            doc.RecordNodeOwners(p1, w1.UniqueId, w2.UniqueId);
                                            platesToAddByView[targetView].Add(p1); totalBolts++;
                                        }
                                        if (!skipF2)
                                        {
                                            GetLPlateProjections(viewLPlates, trueSeamOrigin, pWidth, unitDirF2, isTNode, tNodeThick, gDepth, out double lw2, out double rw2, out double lb2, out double rb2);
                                            EbStraightPlate p2 = new EbStraightPlate(new DbPt(centerF2.X, centerF2.Y, z), new DbPt(dirPtF2.X, dirPtF2.Y, z), new DbPt(normPtF2.X, normPtF2.Y, z), doc.IsPreview);
                                            p2.IsInitializing = true;
                                            p2.LeftW = lw2; p2.RightW = rw2; p2.LeftBolt = lb2; p2.RightBolt = rb2; p2.PlateHeight = pHeight; p2.PlateThickness = pThick; p2.BoltDiameter = bDia; p2.GrooveExtension = gExt; p2.GrooveDepth = gDepth; p2.GapStart = -gapE; p2.GapEnd = -gapS;
                                            p2.IsInitializing = false;
                                            doc.RecordNodeOwners(p2, w1.UniqueId, w2.UniqueId);
                                            platesToAddByView[targetView].Add(p2); totalBolts++;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                foreach (var kvp in platesToAddByView)
                {
                    View viewToInsert = kvp.Key; List<DbElement> elementsToAdd = new List<DbElement>();
                    foreach (EbStraightPlate p in kvp.Value) { if (!doc.IsPreview) p.Activate(); if (!doc.IsPreview) p.CalSolid(); elementsToAdd.Add(p); }
                    doc.AddElements(elementsToAdd, viewToInsert);
                }

                if (totalBolts > 0) foreach (EbWallPanel w in allWalls) { if (!doc.IsPreview) w.Activate(); if (!doc.IsPreview) w.ElePreCut(); if (!doc.IsPreview) w.EleCut(); if (!doc.IsPreview) w.CalSolid(); }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine($"➤ 成功排布 {totalBolts} 块直钢板。");
                return sb.ToString();
            }

            // 核心算法：公式驱动
            private void GetLPlateProjections(List<EbLShapedPlate> viewLPlates, DbPt origin, double pWidth, DbPt unitDirF, bool isTNode, double tNodeThick, double G, out double leftW, out double rightW, out double leftBolt, out double rightBolt)
            {
                leftW = 0; rightW = 0; leftBolt = 0; rightBolt = 0;
                foreach (var lp in viewLPlates)
                {
                    if (GMath.Distance2D(origin, lp.ConPts[0]) > 400.0) continue;
                    DbPt C = lp.ConPts[0];

                    DbPt d_1 = GetDir(C, lp.ConPts[1]);
                    DbPt d_2 = GetDir(C, lp.ConPts[3]);

                    double dot1 = d_1.X * unitDirF.X + d_1.Y * unitDirF.Y;
                    double dot2 = d_2.X * unitDirF.X + d_2.Y * unitDirF.Y;

                    if (Math.Abs(dot1) > 0.9)
                    {
                        // 1. 钢板边缘推演：依据纯公式 (墙厚/2 - 凹槽深 + 对应L板肢长)
                        double w = 0;
                        if (isTNode) w = (tNodeThick / 2.0) - G + lp.Leg1Length;
                        else w = Math.Abs((C.X - origin.X) * unitDirF.X + (C.Y - origin.Y) * unitDirF.Y) + lp.Leg1Length;

                        // 2. 螺栓孔位锁定：直接在肢端边缘基础上向内退避 40mm
                        double b = w - 40.0;

                        if (dot1 > 0) { rightW = Math.Max(rightW, w); rightBolt = Math.Max(rightBolt, b); }
                        else { leftW = Math.Max(leftW, w); leftBolt = Math.Max(leftBolt, b); }
                    }
                    if (Math.Abs(dot2) > 0.9)
                    {
                        // 1. 钢板边缘推演
                        double w = 0;
                        if (isTNode) w = (tNodeThick / 2.0) - G + lp.Leg2Length;
                        else w = Math.Abs((C.X - origin.X) * unitDirF.X + (C.Y - origin.Y) * unitDirF.Y) + lp.Leg2Length;

                        // 2. 螺栓孔位锁定：距离肢端边缘 40mm
                        double b = w - 40.0;

                        if (dot2 > 0) { rightW = Math.Max(rightW, w); rightBolt = Math.Max(rightBolt, b); }
                        else { leftW = Math.Max(leftW, w); leftBolt = Math.Max(leftBolt, b); }
                    }
                }

                // 容错处理
                if (leftW < 10) leftW = pWidth / 2.0;
                if (rightW < 10) rightW = pWidth / 2.0;
                if (leftBolt < 10) leftBolt = pWidth * 0.3;
                if (rightBolt < 10) rightBolt = pWidth * 0.3;
            }

            private DbPt GetDir(DbPt p1, DbPt p2) { double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy); return len == 0 ? new DbPt(1, 0, 0) : new DbPt(dx / len, dy / len, 0); }
            private double DistanceToInfiniteLine(DbPt pt, DbPt p1, DbPt p2) { double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy); if (len < 0.0001) return GMath.Distance2D(pt, p1); return Math.Abs(dx * (pt.Y - p1.Y) - dy * (pt.X - p1.X)) / len; }
            private double PointToLineSegmentDistance(DbPt pt, DbPt p1, DbPt p2) { double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y)); if (l2 == 0) return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y))); double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2)); DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z); return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y))); }
        }
    }
}