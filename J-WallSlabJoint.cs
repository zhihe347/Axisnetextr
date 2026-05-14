using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "10. 墙-楼板-墙连接节点")]
    public class Cmd_10_WallSlabJoint : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            if (PlugIn_WallSlabJoint._inst != null) { PlugIn_WallSlabJoint._inst.Activate(); return Result.Succeeded; }
            commandData.UI.RunInMainThread(() => { try { new PlugIn_WallSlabJoint(commandData).Show(); } catch { } });
            return Result.Succeeded;
        }

        public class WallSlabEngine
        {
            private Document doc;
            private UserInterface ui;
            public WallSlabEngine(Document document, UserInterface userInterface) { doc = document; ui = userInterface; }

            private void RegisterTempCutter(DbElement ele)
            {
                EbWallPanel.CommandTempCutters.Add(ele);
                EbSlab.CommandTempCutters.Add(ele);
            }

            public string ExecuteLayout(double strW, double strH, double lW, double leg, double thick, double boltD, double edge, double gE, double gD, double holeD)
            {
                try
                {
                    EbWallPanel.CommandTempCutters.Clear();
                    EbSlab.CommandTempCutters.Clear();

                    Dictionary<string, EbWallPanel> walls = new Dictionary<string, EbWallPanel>();
                    Dictionary<string, EbSlab> slabs = new Dictionary<string, EbSlab>();
                    Dictionary<string, View> vMap = new Dictionary<string, View>();

                    Action<View> scan = (v) => {
                        if (v == null) return;
                        foreach (DbElement ele in doc.GetElements(v))
                        {
                            if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) { walls[wp.UniqueId] = wp; vMap[wp.UniqueId] = v; }
                            if (ele.GetType().Name == "EbSlab" && ele is EbSlab sl && sl.ConPts.Count >= 4) slabs[sl.UniqueId] = sl;
                        }
                    };

                    scan(doc.ActiveView2D);
                    var views = doc.GetViews(ViewFilter.FloorView);
                    if (views != null) foreach (var v in views) scan(doc.GetViewByUniqueId(v.UniqueId));

                    if (walls.Count < 1 || slabs.Count < 1) return "⚠️ 扫描完毕：未找到有效墙板或楼板。";

                    int count = 0; HashSet<string> done = new HashSet<string>();
                    HashSet<string> affectedWalls = new HashSet<string>();
                    HashSet<string> affectedSlabs = new HashSet<string>();

                    foreach (var lowWall in walls.Values)
                    {
                        DbPt L1 = lowWall.ConPts[0]; DbPt L2 = lowWall.ConPts[lowWall.ConPts.Count - 2];
                        double wLen = GMath.Distance2D(L1, L2);
                        if (wLen < 1.0) continue;

                        DbPt dirW = GetDir(L1, L2);
                        DbPt normLeft = new DbPt(-dirW.Y, dirW.X, 0);
                        DbPt nInner = (lowWall.NotchSide == NotchSideType.左侧) ? normLeft : new DbPt(-normLeft.X, -normLeft.Y, 0);
                        DbPt nOuter = new DbPt(-nInner.X, -nInner.Y, 0);

                        List<EbSlab> nearSlabs = slabs.Values.Where(s => Math.Abs(s.Elevation - lowWall.TopBaseElev) < 150.0).ToList();
                        if (nearSlabs.Count == 0) continue;

                        EbWallPanel upWall = null;
                        foreach (var w in walls.Values)
                        {
                            if (w == lowWall || Math.Abs(w.BotBaseElev - lowWall.TopBaseElev) > 150.0) continue;
                            DbPt U1 = w.ConPts[0]; DbPt U2 = w.ConPts[w.ConPts.Count - 2];
                            if (GMath.Distance2D(U1, U2) < 1.0) continue;
                            DbPt dirU = GetDir(U1, U2);
                            if (Math.Abs(dirW.X * dirU.X + dirW.Y * dirU.Y) < 0.95) continue;
                            double latDist = Math.Abs((U1.X - L1.X) * normLeft.X + (U1.Y - L1.Y) * normLeft.Y);
                            if (latDist > 200.0) continue;

                            double projU1 = (U1.X - L1.X) * dirW.X + (U1.Y - L1.Y) * dirW.Y;
                            double projU2 = (U2.X - L1.X) * dirW.X + (U2.Y - L1.Y) * dirW.Y;
                            if (Math.Min(wLen, Math.Max(projU1, projU2)) - Math.Max(0, Math.Min(projU1, projU2)) > 100.0) { upWall = w; break; }
                        }

                        double boltStep = strW * 0.6;
                        double minEndWall = Math.Ceiling((165.0 + boltStep / 2.0) / 10.0) * 10.0;
                        double minEndSlab = Math.Ceiling((150.0 + boltStep / 2.0) / 10.0) * 10.0;
                        double minEnd = Math.Max(minEndWall, minEndSlab);

                        List<Tuple<double, double>> validSegs = new List<Tuple<double, double>> { new Tuple<double, double>(0, wLen) };
                        List<Tuple<double, double>> exclusionZones = new List<Tuple<double, double>>();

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
                                    if (proj > 10 && proj < wLen - 10)
                                    {
                                        exclusionZones.Add(new Tuple<double, double>(proj - minEndSlab, proj + minEndSlab));
                                    }
                                }
                            }
                        }

                        foreach (var ex in exclusionZones)
                        {
                            double exSt = ex.Item1;
                            double exEd = ex.Item2;
                            List<Tuple<double, double>> nextSegs = new List<Tuple<double, double>>();
                            foreach (var seg in validSegs)
                            {
                                if (exEd <= seg.Item1 || exSt >= seg.Item2) nextSegs.Add(seg);
                                else
                                {
                                    if (exSt > seg.Item1) nextSegs.Add(new Tuple<double, double>(seg.Item1, exSt));
                                    if (exEd < seg.Item2) nextSegs.Add(new Tuple<double, double>(exEd, seg.Item2));
                                }
                            }
                            validSegs = nextSegs;
                        }

                        List<double> offsets = new List<double>();
                        foreach (var seg in validSegs)
                        {
                            double segSt = seg.Item1;
                            double segEd = seg.Item2;
                            double segLen = segEd - segSt;

                            if (segLen < strW) continue;

                            if (segLen <= 2 * minEnd)
                            {
                                offsets.Add(segSt + segLen / 2.0);
                            }
                            else
                            {
                                double availLen = segLen - 2 * minEnd;
                                int n = 1;
                                if (availLen > 1500.0) n = (int)Math.Ceiling(availLen / 1500.0);
                                double step = availLen / n;
                                for (int k = 0; k <= n; k++)
                                {
                                    offsets.Add(segSt + minEnd + k * step);
                                }
                            }
                        }

                        foreach (double off in offsets)
                        {
                            if (off < 50 || off > wLen - 50) continue;

                            DbPt pWallC = new DbPt(L1.X + dirW.X * off, L1.Y + dirW.Y * off, 0);

                            // =========================================================================
                            // 🚀 核心修复：执行精准探针扫描，传入墙厚，彻底解决“十字交接外侧溢出”的幽灵Bug
                            // =========================================================================
                            EbSlab slabInner = GetSlabAt(nearSlabs, pWallC, nInner, lowWall.Thickness);
                            EbSlab slabOuter = GetSlabAt(nearSlabs, pWallC, nOuter, lowWall.Thickness);

                            if (slabInner == null && slabOuter == null) continue;

                            EbSlab refSlab = slabInner ?? slabOuter;
                            string key = $"{Math.Round(pWallC.X, 0)}_{Math.Round(pWallC.Y, 0)}_{Math.Round(refSlab.Elevation, 0)}";
                            if (done.Contains(key)) continue; done.Add(key);

                            double sT = refSlab.Thickness;
                            double elev = refSlab.Elevation;
                            DbPt pInner = new DbPt(pWallC.X + nInner.X * (lowWall.Thickness / 2.0), pWallC.Y + nInner.Y * (lowWall.Thickness / 2.0), 0);
                            DbPt pOuter = new DbPt(pWallC.X + nOuter.X * (lowWall.Thickness / 2.0), pWallC.Y + nOuter.Y * (lowWall.Thickness / 2.0), 0);
                            View targetV = vMap[lowWall.UniqueId];

                            affectedWalls.Add(lowWall.UniqueId);
                            if (upWall != null) affectedWalls.Add(upWall.UniqueId);
                            if (slabInner != null) affectedSlabs.Add(slabInner.UniqueId);
                            if (slabOuter != null) affectedSlabs.Add(slabOuter.UniqueId);

                            if (slabInner != null)
                            {
                                if (upWall != null) AddL(targetV, pInner, dirW, nOuter, nInner, elev, sT, lW, leg, thick, boltD, gE, gD, holeD);
                                else AddBottomLAndTopPad(targetV, pInner, dirW, nOuter, nInner, elev, sT, lW, leg, thick, boltD, edge, gE, gD, holeD);
                            }
                            else
                            {
                                if (upWall != null) AddLongStraightPlate(targetV, pInner, dirW, nOuter, elev, sT, strW, strH, thick, boltD, edge, lW, leg);
                                else AddVerticalPad(targetV, pInner, dirW, nOuter, elev, sT, lW, leg, thick, boltD, edge);
                            }

                            if (slabOuter != null)
                            {
                                if (upWall != null) AddL(targetV, pOuter, dirW, nInner, nOuter, elev, sT, lW, leg, thick, boltD, gE, gD, holeD);
                                else AddBottomLAndTopPad(targetV, pOuter, dirW, nInner, nOuter, elev, sT, lW, leg, thick, boltD, edge, gE, gD, holeD);
                            }
                            else
                            {
                                if (upWall != null) AddLongStraightPlate(targetV, pOuter, dirW, nInner, elev, sT, strW, strH, thick, boltD, edge, lW, leg);
                                else AddVerticalPad(targetV, pOuter, dirW, nInner, elev, sT, lW, leg, thick, boltD, edge);
                            }

                            count++;
                        }
                    }

                    foreach (var id in affectedWalls)
                    {
                        if (walls.TryGetValue(id, out var w))
                        {
                            w.Activate(); w.CalSolid(); w.EleCut();
                            w.ProLoaded();
                        }
                    }
                    foreach (var id in affectedSlabs)
                    {
                        if (slabs.TryGetValue(id, out var s))
                        {
                            s.Activate(); s.CalSolid();
                            s.ProLoaded();
                            try
                            {
                                var mModify = doc.GetType().GetMethod("ModifyElement");
                                if (mModify != null) mModify.Invoke(doc, new object[] { s });
                            }
                            catch { }
                        }
                    }

                    return $"✅ 极速布置完成！探针雷达完美规避十字路口误判，共生成 {count} 处合规节点。";
                }
                catch (Exception ex) { return $"❌ 排布引擎崩溃:\n{ex.Message}\n堆栈:\n{ex.StackTrace}"; }
                finally
                {
                    EbWallPanel.CommandTempCutters.Clear();
                    EbSlab.CommandTempCutters.Clear();
                }
            }

            private void AddL(View v, DbPt p, DbPt dW, DbPt nO, DbPt nI, double elev, double sT, double w, double l, double t, double b, double gE, double gD, double h)
            {
                EbVerticalLPlate up = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev), new DbPt(p.X + dW.X, p.Y + dW.Y, elev), new DbPt(p.X + nO.X, p.Y + nO.Y, elev), new DbPt(p.X, p.Y, elev - 1));
                up.IsInitializing = true;
                up.PlateWidth = w; up.WallLegLength = l; up.SlabLegLength = l; up.PlateThickness = t; up.BoltDiameter = b; up.GrooveExt = gE; up.GrooveDepth = gD; up.BoltHoleDepth = h;
                up.IsInitializing = false;
                up.Activate(); up.CalSolid();
                doc.AddElement(up, v);
                RegisterTempCutter(up);

                EbVerticalLPlate low = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nO.X, p.Y + nO.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1));
                low.IsInitializing = true;
                low.PlateWidth = w; low.WallLegLength = l; low.SlabLegLength = l; low.PlateThickness = t; low.BoltDiameter = b; low.GrooveExt = gE; low.GrooveDepth = gD; low.BoltHoleDepth = h;
                low.IsInitializing = false;
                low.Activate(); low.CalSolid();
                doc.AddElement(low, v);
                RegisterTempCutter(low);
            }

            private void AddBottomLAndTopPad(View v, DbPt p, DbPt dW, DbPt nIntoWall, DbPt nIntoRoom, double elev, double sT, double w, double l, double t, double b, double edge, double gE, double gD, double h)
            {
                EbVerticalLPlate lpB = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev - sT), new DbPt(p.X + dW.X, p.Y + dW.Y, elev - sT), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, elev - sT), new DbPt(p.X, p.Y, elev - sT + 1));
                lpB.IsInitializing = true; lpB.PlateWidth = w; lpB.WallLegLength = l; lpB.SlabLegLength = l; lpB.PlateThickness = t; lpB.BoltDiameter = b; lpB.GrooveExt = gE; lpB.GrooveDepth = gD; lpB.BoltHoleDepth = h; lpB.IsInitializing = false;
                lpB.Activate(); lpB.CalSolid(); doc.AddElement(lpB, v); RegisterTempCutter(lpB);

                DbPt topPadCenter = new DbPt(p.X + nIntoRoom.X * (l / 2.0), p.Y + nIntoRoom.Y * (l / 2.0), elev);
                EbVerticalLPlate topPad = new EbVerticalLPlate(new DbPt(p.X, p.Y, elev), new DbPt(p.X + dW.X, p.Y + dW.Y, elev), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, elev), new DbPt(p.X, p.Y, elev - 1));
                topPad.IsInitializing = true; topPad.IsFlatPad = true;
                topPad.PlateWidth = w; topPad.SlabLegLength = l; topPad.PlateThickness = t; topPad.BoltDiameter = b; topPad.GrooveExt = gE; topPad.GrooveDepth = gD; topPad.BoltHoleDepth = h;
                topPad.IsInitializing = false;
                topPad.Activate(); topPad.CalSolid(); doc.AddElement(topPad, v); RegisterTempCutter(topPad);
            }

            private void AddLongStraightPlate(View v, DbPt p, DbPt dW, DbPt nIntoWall, double elev, double sT, double strW, double strH, double thick, double boltD, double edge, double lW, double leg)
            {
                double totalH = 2 * strH + sT + 20.0;
                double outerCenterZ = elev - sT / 2.0;
                List<double> preciseZOffs = new List<double> { (elev + edge) - outerCenterZ, (elev + leg - edge) - outerCenterZ, (elev - sT - edge) - outerCenterZ, (elev - sT - leg + edge) - outerCenterZ };
                EbStraightPlate sp = new EbStraightPlate(new DbPt(p.X, p.Y, outerCenterZ), new DbPt(p.X + dW.X, p.Y + dW.Y, 0), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, 0))
                { PlateWidth = strW, PlateHeight = totalH, PlateThickness = thick, BoltDiameter = boltD, LeftBolt = strW / 2.0 - edge, RightBolt = strW / 2.0 - edge, CustomZOffsets = preciseZOffs };

                sp.Activate(); sp.CalSolid();
                sp.Lines.Clear(); sp.Circles.Clear();

                doc.AddElement(sp, v); RegisterTempCutter(sp);
            }

            private void AddVerticalPad(View v, DbPt p, DbPt dW, DbPt nIntoWall, double elev, double sT, double w, double leg, double thick, double boltD, double edge)
            {
                EbStraightPlate spO = new EbStraightPlate(new DbPt(p.X, p.Y, elev - sT - leg / 2.0), new DbPt(p.X + dW.X, p.Y + dW.Y, 0), new DbPt(p.X + nIntoWall.X, p.Y + nIntoWall.Y, 0))
                { PlateWidth = w, PlateHeight = leg + 40, PlateThickness = thick, BoltDiameter = boltD, LeftBolt = w / 2.0 - edge, RightBolt = w / 2.0 - edge, CustomZOffsets = new List<double> { -(leg / 2.0 - edge), leg / 2.0 - edge } };

                spO.Activate(); spO.CalSolid();
                spO.Lines.Clear(); spO.Circles.Clear();

                doc.AddElement(spO, v); RegisterTempCutter(spO);
            }

            // ==========================================
            // 🚀 核心探针算法：替换原有的模糊大圆检测，彻底阻断十字交接误判
            // ==========================================
            private EbSlab GetSlabAt(List<EbSlab> slabs, DbPt pWallC, DbPt nIntoRoom, double wallThick)
            {
                // 发射两根探针：一根紧贴表面 (10mm)，一根深入房间内部 (150mm)，防止带缝搭接或齐平搭接漏判
                double[] testDists = { wallThick / 2.0 + 10.0, wallThick / 2.0 + 150.0 };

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
                    double l2 = Math.Pow(p1.X - p2.X, 2) + Math.Pow(p1.Y - p2.Y, 2);
                    double dist = 0;
                    if (l2 == 0) dist = Math.Sqrt(Math.Pow(pt.X - p1.X, 2) + Math.Pow(pt.Y - p1.Y, 2));
                    else
                    {
                        double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                        DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                        dist = Math.Sqrt(Math.Pow(pt.X - proj.X, 2) + Math.Pow(pt.Y - proj.Y, 2));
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
                    double l2 = Math.Pow(p1.X - p2.X, 2) + Math.Pow(p1.Y - p2.Y, 2);
                    if (l2 == 0) { minDist = Math.Min(minDist, Math.Sqrt(Math.Pow(pt.X - p1.X, 2) + Math.Pow(pt.Y - p1.Y, 2))); continue; }
                    double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                    DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                    minDist = Math.Min(minDist, Math.Sqrt(Math.Pow(pt.X - proj.X, 2) + Math.Pow(pt.Y - proj.Y, 2)));
                }
                return minDist;
            }
        }
    }
}