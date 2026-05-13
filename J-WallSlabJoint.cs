using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "10. 墙-楼板-墙三维联合节点")]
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

            public string ExecuteLayout(double strW, double strH, double lW, double leg, double thick, double boltD, double edge, double gE, double gD, double holeD)
            {
                Dictionary<string, EbWallPanel> walls = new Dictionary<string, EbWallPanel>();
                Dictionary<string, EbSlab> slabs = new Dictionary<string, EbSlab>();
                Dictionary<string, View> vMap = new Dictionary<string, View>();

                // 1. 全球建模环境扫描
                Action<View> extract = (v) => {
                    if (v == null) return;
                    foreach (DbElement ele in doc.GetElements(v))
                    {
                        if (ele is EbWallPanel wp) { walls[wp.UniqueId] = wp; vMap[wp.UniqueId] = v; }
                        if (ele.GetType().Name == "EbSlab" && ele is EbSlab sl) slabs[sl.UniqueId] = sl;
                    }
                };
                extract(doc.ActiveView2D);
                var fv = doc.GetViews(ViewFilter.FloorView);
                if (fv != null) foreach (var f in fv) extract(doc.GetViewByUniqueId(f.UniqueId));

                int count = 0;
                HashSet<string> processed = new HashSet<string>();

                // 2. 遍历下墙寻找节点
                foreach (var lowWall in walls.Values)
                {
                    DbPt L1 = lowWall.ConPts[0]; DbPt L2 = lowWall.ConPts[lowWall.ConPts.Count - 2];
                    double wallLen = GMath.Distance2D(L1, L2);
                    DbPt dirW = new DbPt((L2.X - L1.X) / wallLen, (L2.Y - L1.Y) / wallLen, 0);
                    DbPt normBase = new DbPt(-dirW.Y, dirW.X, 0);

                    // 确定内外侧
                    // normBase 是 (-dy, dx)，代表墙板前进方向的“左手侧”
                    // 如果内侧在左边 (NotchSide == 左侧)，则 nInner = normBase
                    // 如果内侧在右边 (NotchSide == 右侧)，则 nInner = -normBase (取反)
                    DbPt nInner = (lowWall.NotchSide == NotchSideType.左侧) ? normBase : new DbPt(-normBase.X, -normBase.Y, 0);
                    DbPt nOuter = new DbPt(-nInner.X, -nInner.Y, 0);

                    // 寻找搭接在此墙上的楼板
                    foreach (var slab in slabs.Values)
                    {
                        if (Math.Abs(slab.Elevation - lowWall.TopBaseElev) > 100.0) continue;

                        // 寻找是否存在上墙
                        EbWallPanel upWall = walls.Values.FirstOrDefault(w => w != lowWall && Math.Abs(w.BotBaseElev - slab.Elevation) < 100.0 && GMath.Distance2D(L1, w.ConPts[0]) < 200.0);

                        // 3. 计算排布起止点 (基于165/150规范严控)
                        double boltSpace = strW * 0.6;
                        double minEnd = Math.Ceiling(Math.Max(165.0 + boltSpace / 2.0, 150.0 + boltSpace / 2.0) / 10.0) * 10.0;

                        List<double> offsets = new List<double>();
                        double availLen = wallLen - 2 * minEnd;
                        if (availLen < 100) offsets.Add(wallLen / 2.0);
                        else
                        {
                            int n = (int)Math.Ceiling(availLen / 1200.0);
                            double step = availLen / n;
                            for (int k = 0; k <= n; k++) offsets.Add(minEnd + k * step);
                        }

                        View targetV = vMap[lowWall.UniqueId];
                        foreach (double off in offsets)
                        {
                            string key = $"{Math.Round(L1.X + dirW.X * off, 0)}_{Math.Round(L1.Y + dirW.Y * off, 0)}_{Math.Round(slab.Elevation, 0)}";
                            if (processed.Contains(key)) continue;
                            processed.Add(key);

                            double sT = slab.Thickness;
                            DbPt basePtInner = new DbPt(L1.X + dirW.X * off + nInner.X * (lowWall.Thickness / 2.0), L1.Y + dirW.Y * off + nInner.Y * (lowWall.Thickness / 2.0), 0);
                            DbPt basePtOuter = new DbPt(L1.X + dirW.X * off + nOuter.X * (lowWall.Thickness / 2.0), L1.Y + dirW.Y * off + nOuter.Y * (lowWall.Thickness / 2.0), 0);

                            if (upWall != null)
                            {
                                // --- 场景 A：标准三明治 (上下墙+板) ---
                                // 外直板高度 = 上下锚固 + 板厚 + 施工间隙(20)
                                double totalH = 2 * strH + sT + 20.0;
                                EbStraightPlate sp = new EbStraightPlate(new DbPt(basePtOuter.X, basePtOuter.Y, slab.Elevation - sT / 2.0),
                                    new DbPt(basePtOuter.X + dirW.X, basePtOuter.Y + dirW.Y, 0), new DbPt(basePtOuter.X + nInner.X, basePtOuter.Y + nInner.Y, 0))
                                { PlateWidth = strW, PlateHeight = totalH, PlateThickness = thick, BoltDiameter = boltD };
                                doc.AddElement(sp, targetV);

                                // 内上下L板
                                EbVerticalLPlate lpUp = new EbVerticalLPlate(new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation),
                                    new DbPt(basePtInner.X + dirW.X, basePtInner.Y + dirW.Y, slab.Elevation),
                                    new DbPt(basePtInner.X + nOuter.X, basePtInner.Y + nOuter.Y, slab.Elevation), new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation - 1))
                                { PlateWidth = lW, WallLegLength = leg, SlabLegLength = leg, PlateThickness = thick, BoltDiameter = boltD, BoltHoleDepth = holeD };
                                doc.AddElement(lpUp, targetV);

                                EbVerticalLPlate lpLow = new EbVerticalLPlate(new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation - sT),
                                    new DbPt(basePtInner.X + dirW.X, basePtInner.Y + dirW.Y, slab.Elevation - sT),
                                    new DbPt(basePtInner.X + nOuter.X, basePtInner.Y + nOuter.Y, slab.Elevation - sT), new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation - sT + 1))
                                { PlateWidth = lW, WallLegLength = leg, SlabLegLength = leg, PlateThickness = thick, BoltDiameter = boltD, BoltHoleDepth = holeD };
                                doc.AddElement(lpLow, targetV);
                            }
                            else
                            {
                                // --- 场景 B：顶层/边跨 (下墙+板) ---
                                // 1. 内侧底 L板
                                EbVerticalLPlate lpRoof = new EbVerticalLPlate(new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation - sT),
                                    new DbPt(basePtInner.X + dirW.X, basePtInner.Y + dirW.Y, slab.Elevation - sT),
                                    new DbPt(basePtInner.X + nOuter.X, basePtInner.Y + nOuter.Y, slab.Elevation - sT), new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation - sT + 1))
                                { PlateWidth = lW, WallLegLength = leg, SlabLegLength = leg, PlateThickness = thick, BoltDiameter = boltD };
                                doc.AddElement(lpRoof, targetV);

                                // 2. 外侧竖放垫板 (直钢板)
                                EbStraightPlate spOuterPad = new EbStraightPlate(new DbPt(basePtOuter.X, basePtOuter.Y, slab.Elevation - sT - leg / 2),
                                    new DbPt(basePtOuter.X + dirW.X, basePtOuter.Y + dirW.Y, 0), new DbPt(basePtOuter.X + nInner.X, basePtOuter.Y + nInner.Y, 0))
                                { PlateWidth = lW, PlateHeight = leg + 40, PlateThickness = thick, BoltDiameter = boltD };
                                doc.AddElement(spOuterPad, targetV);

                                // 3. 楼板顶平放垫板 (利用直钢板旋转法向实现)
                                EbStraightPlate spTopPad = new EbStraightPlate(new DbPt(basePtInner.X - nInner.X * (leg / 2.0), basePtInner.Y - nInner.Y * (leg / 2.0), slab.Elevation),
                                    new DbPt(basePtInner.X + dirW.X, basePtInner.Y + dirW.Y, slab.Elevation), new DbPt(basePtInner.X, basePtInner.Y, slab.Elevation - 1))
                                { PlateWidth = lW, PlateHeight = leg + 40, PlateThickness = thick, BoltDiameter = boltD };
                                doc.AddElement(spTopPad, targetV);
                            }
                            count++;
                        }
                    }
                }

                // 强制全局刷新与扣减
                foreach (var w in walls.Values) { w.Activate(); w.ElePreCut(); w.EleCut(); w.CalSolid(); }
                foreach (var s in slabs.Values) { s.Activate(); s.CalSolid(); var m = s.GetType().GetMethod("ApplySlabPlateCut"); if (m != null) m.Invoke(s, null); }

                return $"✅ 智排完成！成功布置 {count} 组全楼层三维协同节点。";
            }
        }
    }
}