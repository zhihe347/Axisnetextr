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
            private const double FaceTolerance = 5.0;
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

            internal Action<int, string> Progress { get; set; }

            public string ExecuteLayout(double pWidth, double pHeight, double pThick, double gExt, double gDepth, double bDia)
            {
                doc.BeginPlacement();
                try
                {
                    var result = Plan(pWidth,pHeight,pThick,gExt,gDepth,bDia);
                    doc.CommitPlacement(true, Progress);
                    return result;
                }
                finally { doc.DiscardPlacement(); }
            }

            private string Plan(double pWidth, double pHeight, double pThick, double gExt, double gDepth, double bDia)
            {
                doc.RequireNodeParameters("straight", pWidth,pHeight,pThick,gExt,gDepth,bDia);
                AnalysisIfcExporter.CheckSection(pThick,gDepth,bDia,gExt);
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

                var lPlatesByView = wallViews.Values.GroupBy(v => v.UniqueId).ToDictionary(
                    g => g.Key, g => doc.GetElements(g.First()).OfType<EbLShapedPlate>().Where(p => p.ConPts.Count >= 5).ToList());
                double longestLeg = lPlatesByView.Values.SelectMany(plates => plates)
                    .Select(p => Math.Max(p.GetLegEndDistance(1), p.GetLegEndDistance(2))).DefaultIfEmpty(0).Max();
                double maxPairedGap = Math.Max(50.0, allWalls.Max(w => w.Thickness) + 2 * longestLeg);
                var wallsByView = allWalls.GroupBy(w => wallViews[w.UniqueId].UniqueId).ToDictionary(g => g.Key, g => g.ToList());
                var existingByView = new Dictionary<string, List<EbStraightPlate>>();
                List<EbStraightPlate> ExistingPlates(View view)
                {
                    if (!existingByView.TryGetValue(view.UniqueId, out var plates))
                    {
                        plates = doc.GetElements(view).OfType<EbStraightPlate>().Where(p => !p.Suppress2D && p.ConPts.Count >= 3).ToList();
                        existingByView.Add(view.UniqueId, plates);
                    }
                    return plates;
                }
                int totalBolts = 0;
                Dictionary<View, List<EbStraightPlate>> platesToAddByView = new Dictionary<View, List<EbStraightPlate>>();
                HashSet<string> processedSeams = new HashSet<string>();

                for (int i = 0; i < allWalls.Count; i++)
                {
                    for (int j = i + 1; j < allWalls.Count; j++)
                    {
                        EbWallPanel w1 = allWalls[i]; EbWallPanel w2 = allWalls[j];
                        if (wallViews[w1.UniqueId].UniqueId != wallViews[w2.UniqueId].UniqueId ||
                            Math.Abs(w1.BotBaseElev - w2.BotBaseElev) > 500.0) continue;

                        DbPt A1 = w1.ConPts[0]; DbPt B1 = w1.ConPts[1];
                        DbPt A2 = w2.ConPts[0]; DbPt B2 = w2.ConPts[1];

                        double minDist = double.MaxValue; DbPt[] pair = new DbPt[2];
                        double dist1 = GMath.Distance2D(A1, A2); if (dist1 < minDist) { minDist = dist1; pair[0] = A1; pair[1] = A2; }
                        double dist2 = GMath.Distance2D(A1, B2); if (dist2 < minDist) { minDist = dist2; pair[0] = A1; pair[1] = B2; }
                        double dist3 = GMath.Distance2D(B1, A2); if (dist3 < minDist) { minDist = dist3; pair[0] = B1; pair[1] = A2; }
                        double dist4 = GMath.Distance2D(B1, B2); if (dist4 < minDist) { minDist = dist4; pair[0] = B1; pair[1] = B2; }

                        if (minDist <= maxPairedGap)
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
                                        if (w3 == w1 || w3 == w2 || wallViews[w3.UniqueId].UniqueId != wallViews[w1.UniqueId].UniqueId) continue;
                                        if (Math.Abs(w3.BotBaseElev - w1.BotBaseElev) > 500.0) continue;
                                        if (PointToLineSegmentDistance(seamCenter, w3.ConPts[0], w3.ConPts[1]) < 250.0)
                                        {
                                            DbPt dir3 = GetDir(w3.ConPts[0], w3.ConPts[1]);
                                            if (Math.Abs(dir1.X * dir3.X + dir1.Y * dir3.Y) < 0.2) perpWalls.Add(w3);
                                        }
                                    }

                                    View targetView = wallViews[w1.UniqueId];
                                    List<EbLShapedPlate> viewLPlates = lPlatesByView[targetView.UniqueId];
                                    if (perpWalls.Count > 0 && viewLPlates.Count > 0 && wallViews[w2.UniqueId].UniqueId == targetView.UniqueId &&
                                        Math.Abs(dot) > 0.9999 && Math.Abs(w1.Thickness - w2.Thickness) <= 1.0 &&
                                        DistanceToInfiniteLine(pair[1], A1, B1) <= 1.0)
                                    {
                                        var localPerpWalls = perpWalls.Where(w => wallViews[w.UniqueId].UniqueId == targetView.UniqueId).ToList();
                                        int? added = AddPairedPlates(w1, w2, pair, seamCenter, dir1, localPerpWalls, viewLPlates,
                                            allHoles, ExistingPlates(targetView), targetView, platesToAddByView, pHeight, pThick, gExt, gDepth);
                                        if (added.HasValue)
                                        {
                                            processedSeams.Add(seamKey);
                                            totalBolts += added.Value;
                                            continue;
                                        }
                                    }

                                    if (minDist <= 5.0 || minDist >= 50.0 || perpWalls.Count > 1) continue;
                                // No flat plate can share two offset or inclined faces without a step.
                                if (Math.Abs(dot) < 0.99999999 || Math.Abs(w1.Thickness - w2.Thickness) > 0.01 ||
                                    DistanceToInfiniteLine(pair[1], A1, B1) > 0.01) continue;

                                    processedSeams.Add(seamKey);

                                    // A T splice is made only from the two actual leg projections above.
                                    if (perpWalls.Count != 0) continue;
                                    DbPt trueSeamOrigin = seamCenter;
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

                                    var installed = ExistingPlates(targetView);
                                    DbPt dVec = new DbPt(dir1.X, dir1.Y, 0);
                                    double p1End = (pair[0].X - trueSeamOrigin.X) * dVec.X + (pair[0].Y - trueSeamOrigin.Y) * dVec.Y;
                                    double p2End = (pair[1].X - trueSeamOrigin.X) * dVec.X + (pair[1].Y - trueSeamOrigin.Y) * dVec.Y;
                                    double gapS = Math.Min(p1End, p2End);
                                    double gapE = Math.Max(p1End, p2End);

                                    // =====================================================================
                                    // 核心修改：强制对齐机制，采用“木桶效应”截取最短有效高度
                                    // =====================================================================
                                    double wallTop = Math.Min(EffectiveTop(w1), EffectiveTop(w2));
                                    double wallBot = Math.Max(w1.BotBaseElev, w2.BotBaseElev);
                                    double wallH = wallTop - wallBot;
                                    // =====================================================================

                                    EbWallHole seamHole = FindSeamHole(allHoles, trueSeamOrigin, wallBot);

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

                                    // Generate the rear face from the same seam and hole offsets.
                                    double bolt = pWidth * 0.3;
                                    foreach (double z in zLevels)
                                    {
                                        bool present(DbPt pt) => installed.Any(p => GMath.Distance2D(p.ConPts[0], pt) < 0.01 &&
                                            Math.Abs(p.ConPts[0].Z - z) < 0.01);
                                        if (present(centerF1) || present(centerF2)) continue;
                                        if (Math.Min(w1.WallLength, w2.WallLength) + minDist / 2 < pWidth / 2 ||
                                            bolt - bDia / 2 <= minDist / 2) continue;
                                        EbStraightPlate MakePlate(DbPt pt, DbPt dir, DbPt normal, double left, double right)
                                        {
                                            var plate = new EbStraightPlate(new DbPt(pt.X, pt.Y, z), new DbPt(dir.X, dir.Y, z),
                                                new DbPt(normal.X, normal.Y, z), doc.IsPreview)
                                            {
                                                IsInitializing = true, PlateWidth = pWidth, LeftBolt = bolt, RightBolt = bolt,
                                                PlateHeight = pHeight, PlateThickness = pThick, BoltDiameter = bDia,
                                                GrooveExtension = gExt, GrooveDepth = gDepth, GapStart = left, GapEnd = right,
                                                ThroughWallThickness = w1.Thickness
                                            };
                                            plate.IsInitializing = false;
                                            return plate;
                                        }
                                        var pairPlates = new[] { MakePlate(centerF1, dirPtF1, normPtF1, gapS, gapE),
                                                                 MakePlate(centerF2, dirPtF2, normPtF2, -gapE, -gapS) };
                                        AnalysisIfcExporter.RequirePairs(pairPlates);
                                        foreach (var plate in pairPlates)
                                        {
                                            if (doc.IsPreview) doc.RecordNodeOwners(plate, w1.UniqueId, w2.UniqueId);
                                            else CompleteConnectionOwnership.Stamp(plate, new[] { w1.UniqueId, w2.UniqueId });
                                            platesToAddByView[targetView].Add(plate);
                                            installed.Add(plate);
                                            totalBolts++;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }


                foreach (var floor in wallsByView)
                {
                    List<EbLShapedPlate> lPlates = lPlatesByView[floor.Key];
                    if (lPlates.Count < 2) continue;
                    View view = wallViews[floor.Value[0].UniqueId];
                    foreach (EbWallPanel host in floor.Value)
                    {
                        DbPt start = host.ConPts[0], end = host.ConPts[1];
                        DbPt along = GetDir(start, end);
                        double half = host.Thickness / 2;
                        var branches = floor.Value.Where(w => w != host && Math.Abs(w.BotBaseElev - host.BotBaseElev) <= 500 &&
                            Math.Abs(Project(w.ConPts[1], w.ConPts[0], along)) < GMath.Distance2D(w.ConPts[0], w.ConPts[1]) * 0.2).ToList();
                        foreach (EbWallPanel branch in branches)
                        {
                            DbPt axis = GetLineIntersection(start, end, branch.ConPts[0], branch.ConPts[1]);
                            if (axis == null || Project(axis, start, along) <= branch.Thickness / 2 ||
                                Project(end, axis, along) <= branch.Thickness / 2) continue;
                            DbPt outward = GetOppositeFaceNormal(branch, axis, along);
                            double a = Project(branch.ConPts[0], axis, outward), b = Project(branch.ConPts[1], axis, outward);
                            double near = Math.Max(a, b);
                            if (near > FaceTolerance || near < -half - 50 || Math.Min(a, b) >= -half) continue;

                            totalBolts += AddTeeFacePlates(host, host, branch, axis, along, outward, 0, 0, branches, lPlates,
                                allHoles, ExistingPlates(view), view, platesToAddByView, pHeight, pThick, gExt, gDepth) ?? 0;
                        }
                    }
                }

                foreach (var kvp in platesToAddByView)
                {
                    View viewToInsert = kvp.Key; List<DbElement> elementsToAdd = new List<DbElement>();
                    foreach (EbStraightPlate p in kvp.Value) { if (!doc.IsPreview) p.Activate(); if (!doc.IsPreview) p.CalSolid(); elementsToAdd.Add(p); }
                    doc.AddElements(elementsToAdd, viewToInsert);
                }


                StringBuilder sb = new StringBuilder();
                sb.AppendLine($"已布置 {totalBolts} 块直钢板。");
                return sb.ToString();
            }

            // L 板所在的转角提供孔位。直板跨缝安装在主墙的对侧墙面。
            private int? AddPairedPlates(EbWallPanel w1, EbWallPanel w2, DbPt[] seamEnds, DbPt seamCenter, DbPt along,
                List<EbWallPanel> branches, List<EbLShapedPlate> lPlates, List<EbWallHole> holes,
                List<EbStraightPlate> existing, View view, Dictionary<View, List<EbStraightPlate>> pending,
                double height, double thickness, double grooveExtension, double grooveDepth)
            {
                double half = w1.Thickness / 2.0;
                double end1 = Project(seamEnds[0], seamCenter, along);
                double end2 = Project(seamEnds[1], seamCenter, along);
                bool firstOnLeft = w1.ConPts.Take(2).Sum(p => Project(p, seamCenter, along)) <
                    w2.ConPts.Take(2).Sum(p => Project(p, seamCenter, along));
                EbWallPanel leftWall = firstOnLeft ? w1 : w2;
                EbWallPanel rightWall = firstOnLeft ? w2 : w1;
                if (leftWall.ConPts.Take(2).Any(p => Project(p, seamCenter, along) > Math.Min(end1, end2) + 0.5) ||
                    rightWall.ConPts.Take(2).Any(p => Project(p, seamCenter, along) < Math.Max(end1, end2) - 0.5)) return null;

                int added = 0;
                bool matched = false;
                foreach (EbWallPanel branch in branches)
                {
                    DbPt axis = GetLineIntersection(w1.ConPts[0], w1.ConPts[1], branch.ConPts[0], branch.ConPts[1]);
                    if (axis == null || GMath.Distance2D(axis, seamCenter) > GMath.Distance2D(seamEnds[0], seamEnds[1]) / 2 + branch.Thickness / 2 + FaceTolerance ||
                        PointToLineSegmentDistance(axis, branch.ConPts[0], branch.ConPts[1]) > half + 50.0) continue;

                    double seamOffset = Project(seamCenter, axis, along);
                    int? result = AddTeeFacePlates(leftWall, rightWall, branch, axis, along, GetOppositeFaceNormal(branch, axis, along),
                        seamOffset + Math.Min(end1, end2), seamOffset + Math.Max(end1, end2), branches, lPlates,
                        holes, existing, view, pending, height, thickness, grooveExtension, grooveDepth);
                    matched |= result.HasValue;
                    added += result ?? 0;
                }
                return matched ? (int?)added : null;
            }

            private int? AddTeeFacePlates(EbWallPanel leftWall, EbWallPanel rightWall, EbWallPanel branch,
                DbPt axis, DbPt along, DbPt outward, double gapStart, double gapEnd,
                List<EbWallPanel> faceWalls, List<EbLShapedPlate> lPlates, List<EbWallHole> holes,
                List<EbStraightPlate> existing, View view, Dictionary<View, List<EbStraightPlate>> pending,
                double height, double thickness, double grooveExtension, double grooveDepth)
            {
                bool continuous = leftWall == rightWall;
                double half = (leftWall.Thickness + rightWall.Thickness) / 4.0;
                double branchHalf = branch.Thickness / 2.0;
                var leftLegs = FindPairedLegs(lPlates, leftWall, axis, along, outward, half, branchHalf, -1);
                var rightLegs = FindPairedLegs(lPlates, rightWall, axis, along, outward, half, branchHalf, 1);
                if (leftLegs.Count == 0 || rightLegs.Count == 0) return null;
                // A cross can have a joint between the face and each branch. The angle legs
                // on the "open" side already carry the bolts, even if the wall misses the face.
                var opposite = new DbPt(-outward.X, -outward.Y, 0);
                var backLeft = FindPairedLegs(lPlates, leftWall, axis, along, opposite, half, branchHalf, -1);
                var backRight = FindPairedLegs(lPlates, rightWall, axis, along, opposite, half, branchHalf, 1);

                double branchFront = Math.Max(Project(branch.ConPts[0], axis, outward), Project(branch.ConPts[1], axis, outward));
                double secondGapStart = 0, secondGapEnd = 0;
                if (!continuous && branchFront >= half - 0.5 && gapStart < branchHalf && gapEnd > -branchHalf)
                {
                    secondGapStart = Math.Max(gapStart, branchHalf);
                    secondGapEnd = gapEnd;
                    gapEnd = Math.Min(gapEnd, -branchHalf);
                }
                double bottom = Math.Max(leftWall.BotBaseElev, rightWall.BotBaseElev);
                double top = Math.Min(EffectiveTop(leftWall), EffectiveTop(rightWall));
                var pairedRight = new HashSet<EbLShapedPlate>();
                int added = 0;
                foreach (var left in leftLegs.OrderBy(l => l.Plate.ConPts[0].Z))
                {
                    double leftZ = left.Plate.ConPts[0].Z;
                    double leftQuarter = left.Plate.PlateHeight / 4.0;
                    double diameter = left.Plate.BoltDiameter;
                    var right = rightLegs.Where(r => !pairedRight.Contains(r.Plate) && Math.Abs(r.Plate.BoltDiameter - diameter) <= 0.01 &&
                            Math.Max(leftZ + leftQuarter, r.Plate.ConPts[0].Z + r.Plate.PlateHeight / 4.0) -
                            Math.Min(leftZ - leftQuarter, r.Plate.ConPts[0].Z - r.Plate.PlateHeight / 4.0) + diameter < height)
                        .OrderBy(r => Math.Abs(r.Plate.ConPts[0].Z - leftZ)).FirstOrDefault();
                    if (right.Plate == null) continue;
                    pairedRight.Add(right.Plate);
                    double rightZ = right.Plate.ConPts[0].Z;
                    double rightQuarter = right.Plate.PlateHeight / 4.0;
                    double z = (Math.Min(leftZ - leftQuarter, rightZ - rightQuarter) + Math.Max(leftZ + leftQuarter, rightZ + rightQuarter)) / 2.0;
                    if (backLeft.Any(l => Math.Abs(l.Plate.ConPts[0].Z - z) < (l.Plate.PlateHeight + height) / 2) ||
                        backRight.Any(r => Math.Abs(r.Plate.ConPts[0].Z - z) < (r.Plate.PlateHeight + height) / 2)) continue;
                    if (z - height / 2 < bottom || z + height / 2 > top ||
                        OverlapsOpening(holes, axis, along, outward, half, left.Edge, right.Edge, z, height) ||
                        FaceIsBlocked(faceWalls, axis, along, outward, half, left.Edge, right.Edge, z, height)) continue;

                    DbPt center = new DbPt(axis.X + outward.X * half, axis.Y + outward.Y * half, z);
                    if (existing.Any(p => GMath.Distance2D(p.ConPts[0], center) <= FaceTolerance &&
                        Math.Abs(p.ConPts[0].Z - z) <= 0.01 && Project(p.ConPts[2], p.ConPts[0], outward) < 0)) continue;

                    var plate = new EbStraightPlate(center, new DbPt(center.X + along.X, center.Y + along.Y, z),
                        new DbPt(center.X - outward.X, center.Y - outward.Y, z), doc.IsPreview)
                    {
                        IsInitializing = true,
                        LeftW = -left.Edge, RightW = right.Edge, LeftBolt = -left.Bolt, RightBolt = right.Bolt,
                        PlateHeight = height, PlateThickness = thickness, BoltDiameter = diameter,
                        GrooveExtension = grooveExtension, GrooveDepth = grooveDepth,
                        GapStart = gapStart, GapEnd = gapEnd, SecondGapStart = secondGapStart, SecondGapEnd = secondGapEnd,
                        CustomZOffsets = new List<double> { leftZ - leftQuarter - z, leftZ + leftQuarter - z },
                        CustomRightZOffsets = new List<double> { rightZ - rightQuarter - z, rightZ + rightQuarter - z },
                        ThroughWallThickness = Math.Max(leftWall.Thickness, rightWall.Thickness),
                        IsContinuousWallBackingPlate = continuous,
                        LayoutSourceWallUid = continuous ? "" : leftWall.UniqueId,
                        LayoutUpperWallUid = continuous ? "" : rightWall.UniqueId
                    };
                    plate.IsInitializing = false;
                    AnalysisIfcExporter.RequirePairs(new DbElement[] { plate, left.Plate, right.Plate }, plate);
                    string[] owners = continuous ? new[] { leftWall.UniqueId } : branchFront >= half - grooveDepth
                        ? new[] { leftWall.UniqueId, rightWall.UniqueId, branch.UniqueId }
                        : new[] { leftWall.UniqueId, rightWall.UniqueId };
                    if (doc.IsPreview) doc.RecordNodeOwners(plate, owners);
                    else CompleteConnectionOwnership.Stamp(plate, owners);
                    if (!pending.TryGetValue(view, out var plates)) pending.Add(view, plates = new List<EbStraightPlate>());
                    plates.Add(plate);
                    existing.Add(plate);
                    added++;
                }
                return added;
            }

            private static DbPt GetOppositeFaceNormal(EbWallPanel branch, DbPt axis, DbPt along)
            {
                DbPt normal = new DbPt(-along.Y, along.X, 0);
                double start = Project(branch.ConPts[0], axis, normal), end = Project(branch.ConPts[1], axis, normal);
                double side = Math.Abs(start) > Math.Abs(end) ? start : end;
                return side > 0 ? new DbPt(-normal.X, -normal.Y, 0) : normal;
            }

            private List<(EbLShapedPlate Plate, double Edge, double Bolt)> FindPairedLegs(List<EbLShapedPlate> plates,
                EbWallPanel wall, DbPt axis, DbPt along, DbPt openNormal, double half, double branchHalf, int side)
            {
                var result = new List<(EbLShapedPlate, double, double)>();
                double start = Project(wall.ConPts[0], axis, along);
                double end = Project(wall.ConPts[1], axis, along);
                foreach (EbLShapedPlate plate in plates)
                {
                    DbPt corner = plate.ConPts[0];
                    double cornerAlong = Project(corner, axis, along);
                    if (Math.Abs(cornerAlong - side * branchHalf) > FaceTolerance ||
                        Math.Abs(Project(corner, axis, openNormal) + half) > FaceTolerance) continue;
                    for (int leg = 1; leg <= 2; leg++)
                    {
                        int directionIndex = 2 * leg - 1;
                        DbPt legDir = GetDir(corner, plate.ConPts[directionIndex]);
                        DbPt legNorm = GetDir(corner, plate.ConPts[directionIndex + 1]);
                        double alignment = legDir.X * along.X + legDir.Y * along.Y;
                        if (alignment * side < 0.9999 || legNorm.X * openNormal.X + legNorm.Y * openNormal.Y < 0.9999) continue;
                        double edge = cornerAlong + plate.GetLegEndDistance(leg) * alignment;
                        double bolt = edge - EbLShapedPlate.BoltEndDistance * alignment;
                        double radius = plate.BoltDiameter / 2.0;
                        if (bolt * side <= 0 || bolt - radius < Math.Min(start, end) || bolt + radius > Math.Max(start, end)) continue;
                        result.Add((plate, edge, bolt));
                    }
                }
                return result;
            }

            private bool FaceIsBlocked(List<EbWallPanel> branches, DbPt axis, DbPt along, DbPt outward, double half,
                double leftEdge, double rightEdge, double z, double height)
            {
                DbPt face = new DbPt(axis.X + outward.X * half, axis.Y + outward.Y * half, 0);
                DbPt faceEnd = new DbPt(face.X + along.X, face.Y + along.Y, 0);
                foreach (EbWallPanel branch in branches)
                {
                    if (z + height / 2 <= branch.BotBaseElev || z - height / 2 >= EffectiveTop(branch)) continue;
                    double start = Project(branch.ConPts[0], face, outward);
                    double end = Project(branch.ConPts[1], face, outward);
                    if (Math.Max(start, end) <= 0.5 || Math.Min(start, end) > FaceTolerance) continue;
                    DbPt intersection = GetLineIntersection(face, faceEnd, branch.ConPts[0], branch.ConPts[1]);
                    if (intersection == null) continue;
                    double station = Project(intersection, axis, along);
                    if (station + branch.Thickness / 2 > leftEdge && station - branch.Thickness / 2 < rightEdge) return true;
                }
                return false;
            }

            private static double Project(DbPt point, DbPt origin, DbPt direction)
            { return (point.X - origin.X) * direction.X + (point.Y - origin.Y) * direction.Y; }

            private static double EffectiveTop(EbWallPanel wall)
            { return wall.TopBaseElev - (wall.HasNotch ? wall.LapDepth : 0); }

            private static EbWallHole FindSeamHole(List<EbWallHole> holes, DbPt origin, double bottom)
            {
                foreach (var hole in holes)
                {
                    DbPt start = hole.ConPts[0], end = hole.ConPts[1];
                    if (Math.Abs(start.Z - bottom) > 500.0) continue;
                    DbPt center = new DbPt((start.X + end.X) / 2.0, (start.Y + end.Y) / 2.0, 0);
                    if (GMath.Distance2D(origin, start) < 20.0 || GMath.Distance2D(origin, end) < 20.0 ||
                        GMath.Distance2D(origin, center) < hole.OpeningWidth / 2.0 + 20.0) return hole;
                }
                return null;
            }

            private static bool OverlapsOpening(List<EbWallHole> holes, DbPt axis, DbPt along, DbPt normal,
                double half, double leftEdge, double rightEdge, double z, double height)
            {
                foreach (EbWallHole hole in holes)
                {
                    DbPt start = hole.ConPts[0], end = hole.ConPts[1];
                    double openingBottom = start.Z + hole.SillHeight;
                    if (z + height / 2 <= openingBottom || z - height / 2 >= openingBottom + hole.OpeningHeight) continue;
                    double startAlong = Project(start, axis, along), endAlong = Project(end, axis, along);
                    double startNormal = Project(start, axis, normal), endNormal = Project(end, axis, normal);
                    if (Math.Abs(startAlong - endAlong) <= Math.Abs(startNormal - endNormal) ||
                        Math.Max(Math.Abs(startNormal), Math.Abs(endNormal)) > half + FaceTolerance) continue;
                    if (Math.Max(startAlong, endAlong) > leftEdge && Math.Min(startAlong, endAlong) < rightEdge) return true;
                }
                return false;
            }

            // 核心算法：公式驱动
            private DbPt GetDir(DbPt p1, DbPt p2) { double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy); return len == 0 ? new DbPt(1, 0, 0) : new DbPt(dx / len, dy / len, 0); }
            private double DistanceToInfiniteLine(DbPt pt, DbPt p1, DbPt p2) { double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy); if (len < 0.0001) return GMath.Distance2D(pt, p1); return Math.Abs(dx * (pt.Y - p1.Y) - dy * (pt.X - p1.X)) / len; }
            private double PointToLineSegmentDistance(DbPt pt, DbPt p1, DbPt p2) { double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y)); if (l2 == 0) return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y))); double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2)); DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z); return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y))); }
        }
    }
}
