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
    [CommandType("Complex", "10. 墙板板—三维协同连接节点")]
    public class Cmd_10_WallSlabJoint : IExternalCommand
    {
        
        public Result Execute(ExternalCommandData commandData)
        {
            if (PlugIn_WallSlabJoint._inst != null)
            {
                PlugIn_WallSlabJoint._inst.Activate();
                return Result.Succeeded;
            }

            commandData.UI.RunInMainThread(() =>
            {
                try
                {
                    new PlugIn_WallSlabJoint(commandData).Show();
                }
                catch { }
            });

            return Result.Succeeded;
        }

        public class WallSlabEngine
        {
            private Document doc;
            private UserInterface ui;

            public WallSlabEngine(Document document, UserInterface userInterface) { doc = document; ui = userInterface; }

            public string ExecuteLayout(double strPlateW, double strPlateH, double LPlateW, double legLen, double thick, double boltDia, double edgeDist, double gExt, double gDepth, double holeDepth)
            {
                Dictionary<string, EbWallPanel> globalWalls = new Dictionary<string, EbWallPanel>();
                Dictionary<string, EbSlab> globalSlabs = new Dictionary<string, EbSlab>();
                Dictionary<string, View> viewMap = new Dictionary<string, View>();

                // 1. 全局数据收集
                Action<View> ExtractData = (v) => {
                    if (v == null) return;
                    foreach (DbElement ele in doc.GetElements(v))
                    {
                        if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) { globalWalls[wp.UniqueId] = wp; viewMap[wp.UniqueId] = v; }
                        if (ele is EbSlab sl && sl.ConPts.Count >= 4) { globalSlabs[sl.UniqueId] = sl; }
                    }
                };
                ExtractData(doc.ActiveView2D);
                var floorViews = doc.GetViews(ViewFilter.FloorView);
                if (floorViews != null) foreach (var fvEle in floorViews) ExtractData(doc.GetViewByUniqueId(fvEle.UniqueId));

                List<EbWallPanel> allWalls = globalWalls.Values.ToList();
                List<EbSlab> allSlabs = globalSlabs.Values.ToList();

                if (allWalls.Count < 2 || allSlabs.Count < 1) return "【警告】未捕捉到足够的墙体和楼板，无法形成夹心节点！";

                int jointCount = 0;
                Dictionary<View, List<DbElement>> platesToAddByView = new Dictionary<View, List<DbElement>>();
                HashSet<string> processedJoints = new HashSet<string>();

                // 2. 核心寻边算法：找“上墙”与“下墙”
                for (int i = 0; i < allWalls.Count; i++)
                {
                    for (int j = 0; j < allWalls.Count; j++)
                    {
                        if (i == j) continue;
                        EbWallPanel lowerWall = allWalls[i];
                        EbWallPanel upperWall = allWalls[j];

                        // 高度逻辑过滤：下墙的顶部必须与上墙的底部接近（容差允许一层楼板厚度，通常100~300mm内）
                        double zDiff = upperWall.BotBaseElev - lowerWall.TopBaseElev;
                        if (zDiff < -50.0 || zDiff > 400.0) continue;

                        DbPt L1 = lowerWall.ConPts[0]; DbPt L2 = lowerWall.ConPts[lowerWall.ConPts.Count - 2];
                        DbPt U1 = upperWall.ConPts[0]; DbPt U2 = upperWall.ConPts[upperWall.ConPts.Count - 2];

                        DbPt dirL = GetDir(L1, L2); DbPt dirU = GetDir(U1, U2);

                        // 过滤非平行墙板
                        if (Math.Abs(dirL.X * dirU.X + dirL.Y * dirU.Y) < 0.98) continue;

                        // 判断 XY 投影面共线且距离相近
                        DbPt crossL = new DbPt(-dirL.Y, dirL.X, 0);
                        double lateralDist = Math.Abs((U1.X - L1.X) * crossL.X + (U1.Y - L1.Y) * crossL.Y);
                        if (lateralDist > 100.0) continue; // 墙面中心线错开太多则不是同一垂直面

                        // 三元素共线裁切（一维标量投影）获取真实重叠缝隙
                        double projL1 = 0;
                        double projL2 = (L2.X - L1.X) * dirL.X + (L2.Y - L1.Y) * dirL.Y;
                        double projU1 = (U1.X - L1.X) * dirL.X + (U1.Y - L1.Y) * dirL.Y;
                        double projU2 = (U2.X - L1.X) * dirL.X + (U2.Y - L1.Y) * dirL.Y;

                        double minU = Math.Min(projU1, projU2); double maxU = Math.Max(projU1, projU2);
                        double minL = Math.Min(projL1, projL2); double maxL = Math.Max(projL1, projL2);

                        double overlapStart = Math.Max(minL, minU);
                        double overlapEnd = Math.Min(maxL, maxU);
                        double overlapLen = overlapEnd - overlapStart;

                        if (overlapLen < 300.0) continue; // 重叠长度过短，无法打钢板

                        // 3. 寻找夹在中间的“楼板”
                        EbSlab targetSlab = null;
                        DbPt seamMid = new DbPt(L1.X + dirL.X * (overlapStart + overlapLen / 2), L1.Y + dirL.Y * (overlapStart + overlapLen / 2), lowerWall.TopBaseElev);

                        foreach (var slab in allSlabs)
                        {
                            // 楼板标高必须在上下墙交界处
                            if (slab.Elevation < lowerWall.TopBaseElev - 100 || slab.Elevation > upperWall.BotBaseElev + 100) continue;

                            // 粗略判断中心点是否在楼板范围内 (简化判断，实际可引入精细射线法)
                            if (DistanceToPolygon(seamMid, slab.ConPts) < lowerWall.Thickness + 100.0)
                            {
                                targetSlab = slab; break;
                            }
                        }

                        if (targetSlab == null) continue; // 没有楼板夹心，直接跳过不使用该新型节点

                        // ==========================================================
                        // 防重入：XYZ真三维去重，彻底根除首层遮蔽Bug
                        // ==========================================================
                        string jointKey = $"{Math.Round(seamMid.X, 0)}_{Math.Round(seamMid.Y, 0)}_{Math.Round(targetSlab.Elevation, 0)}";
                        if (processedJoints.Contains(jointKey)) continue;
                        processedJoints.Add(jointKey);

                        // 4. 内外侧面判定与法线求导
                        // 墙板的正法线
                        DbPt normBase = new DbPt(-dirL.Y, dirL.X, 0);

                        DbPt normOuter; // 指向外面的法线
                        DbPt normInner; // 指向里面的法线

                        // 如果 NotchSide 是右侧，代表凹槽（楼板搭接处）在右边，右边就是内侧
                        if (lowerWall.NotchSide == NotchSideType.右侧)
                        {
                            normInner = new DbPt(normBase.X, normBase.Y, 0);
                            normOuter = new DbPt(-normBase.X, -normBase.Y, 0);
                        }
                        else
                        {
                            normInner = new DbPt(-normBase.X, -normBase.Y, 0);
                            normOuter = new DbPt(normBase.X, normBase.Y, 0);
                        }

                        double T = lowerWall.Thickness;

                        // 计算内外侧实际绝对坐标基准线
                        DbPt outerBaseSt = new DbPt(L1.X + normOuter.X * (T / 2), L1.Y + normOuter.Y * (T / 2), 0);
                        DbPt innerBaseSt = new DbPt(L1.X + normInner.X * (T / 2), L1.Y + normInner.Y * (T / 2), 0);

                        // 5. Z标高绝对对齐
                        double slabTopZ = targetSlab.Elevation;
                        double slabBotZ = targetSlab.Elevation - targetSlab.Thickness;

                        // 外直钢板中心Z (夹在上下墙之间缝隙中心)
                        double outerCenterZ = (slabTopZ + slabBotZ) / 2.0;

                        // 6. 纵向节点数量与间距计算 (黄金避让法则)
                        List<double> layoutOffsets = new List<double>();
                        double minEndDist = 200.0; // 离墙端起码200，保证安全

                        if (overlapLen < minEndDist * 2 + 100)
                        {
                            layoutOffsets.Add(overlapLen / 2.0); // 缝太短只居中放一个
                        }
                        else
                        {
                            double innerSpace = overlapLen - 2 * minEndDist;
                            if (innerSpace <= 1200.0)
                            {
                                layoutOffsets.Add(minEndDist);
                                layoutOffsets.Add(overlapLen - minEndDist);
                            }
                            else
                            {
                                int count = (int)Math.Ceiling(innerSpace / 1200.0);
                                double step = innerSpace / count;
                                for (int k = 0; k <= count; k++) layoutOffsets.Add(minEndDist + k * step);
                            }
                        }

                        View v = viewMap[lowerWall.UniqueId];
                        if (!platesToAddByView.ContainsKey(v)) platesToAddByView[v] = new List<DbElement>();

                        // 7. 实体阵列生成
                        foreach (double off in layoutOffsets)
                        {
                            double localProj = overlapStart + off;

                            // (A) 外部直钢板：贴在外侧面，向内部打孔
                            DbPt outerC = new DbPt(outerBaseSt.X + dirL.X * localProj, outerBaseSt.Y + dirL.Y * localProj, outerCenterZ);
                            DbPt oDir = new DbPt(outerC.X + dirL.X, outerC.Y + dirL.Y, outerC.Z);
                            DbPt oNorm = new DbPt(outerC.X + normInner.X, outerC.Y + normInner.Y, outerC.Z); // 向内打孔

                            EbStraightPlate outerPlate = new EbStraightPlate(outerC, oDir, oNorm)
                            {
                                PlateWidth = strPlateW,
                                PlateHeight = strPlateH,
                                PlateThickness = thick,
                                BoltSpacing = strPlateW * 0.6,
                                BoltDiameter = boltDia,
                                GrooveDepth = gDepth,
                                GrooveExtension = gExt
                            };
                            platesToAddByView[v].Add(outerPlate);

                            // (B) 内部上层 L板：贴在内侧面顶，向墙内(外侧)及板内(下方)打孔
                            DbPt innerTopC = new DbPt(innerBaseSt.X + dirL.X * localProj, innerBaseSt.Y + dirL.Y * localProj, slabTopZ);
                            DbPt iDir = new DbPt(innerTopC.X + dirL.X, innerTopC.Y + dirL.Y, innerTopC.Z);
                            DbPt inWallNorm = new DbPt(innerTopC.X + normOuter.X, innerTopC.Y + normOuter.Y, innerTopC.Z); // 向外打孔(入墙)
                            DbPt inSlabDown = new DbPt(innerTopC.X, innerTopC.Y, innerTopC.Z - 1); // 垂直向下(入板)

                            EbVerticalLPlate innerTopL = new EbVerticalLPlate(innerTopC, iDir, inWallNorm, inSlabDown)
                            {
                                PlateWidth = LPlateW,
                                WallLegLength = legLen,
                                SlabLegLength = legLen,
                                PlateThickness = thick,
                                BoltDiameter = boltDia,
                                EdgeDist = edgeDist,
                                BoltHoleDepth = holeDepth,
                                GrooveDepth = gDepth,
                                GrooveExt = gExt
                            };
                            platesToAddByView[v].Add(innerTopL);

                            // (C) 内部下层 L板：贴在内侧面底，向墙内(外侧)及板内(上方)打孔
                            DbPt innerBotC = new DbPt(innerBaseSt.X + dirL.X * localProj, innerBaseSt.Y + dirL.Y * localProj, slabBotZ);
                            DbPt ibDir = new DbPt(innerBotC.X + dirL.X, innerBotC.Y + dirL.Y, innerBotC.Z);
                            DbPt ibWallNorm = new DbPt(innerBotC.X + normOuter.X, innerBotC.Y + normOuter.Y, innerBotC.Z); // 向外打孔
                            DbPt inSlabUp = new DbPt(innerBotC.X, innerBotC.Y, innerBotC.Z + 1); // 垂直向上(入板)

                            EbVerticalLPlate innerBotL = new EbVerticalLPlate(innerBotC, ibDir, ibWallNorm, inSlabUp)
                            {
                                PlateWidth = LPlateW,
                                WallLegLength = legLen,
                                SlabLegLength = legLen,
                                PlateThickness = thick,
                                BoltDiameter = boltDia,
                                EdgeDist = edgeDist,
                                BoltHoleDepth = holeDepth,
                                GrooveDepth = gDepth,
                                GrooveExt = gExt
                            };
                            platesToAddByView[v].Add(innerBotL);

                            jointCount++;
                        }
                    }
                }

                // 8. 写入文档与扣减触发
                foreach (var kvp in platesToAddByView)
                {
                    foreach (var p in kvp.Value)
                    {
                        p.Activate();
                        if (p is EbStraightPlate sp) sp.CalSolid();
                        if (p is EbVerticalLPlate lp) lp.CalSolid();
                    }
                    doc.AddElements(kvp.Value, kvp.Key);
                }

                if (jointCount > 0)
                {
                    // 强力触发墙板和楼板环境刷新
                    foreach (var w in allWalls) { w.Activate(); w.ElePreCut(); w.EleCut(); w.CalSolid(); }
                    foreach (var s in allSlabs)
                    {
                        s.Activate(); s.CalSolid();
                        var method = s.GetType().GetMethod("ApplySlabPlateCut");
                        if (method != null) method.Invoke(s, null);
                    }
                }

                return $"✅ 完成组装！成功在全楼层扫描并排布了 {jointCount} 组【三维夹心墙板节点】(每组含1个直板+2个立向L板)。";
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
                    if (l2 == 0)
                    {
                        minDist = Math.Min(minDist, Math.Sqrt(Math.Pow(pt.X - p1.X, 2) + Math.Pow(pt.Y - p1.Y, 2)));
                        continue;
                    }
                    double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                    DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
                    minDist = Math.Min(minDist, Math.Sqrt(Math.Pow(pt.X - proj.X, 2) + Math.Pow(pt.Y - proj.Y, 2)));
                }
                return minDist;
            }
        }
    }
}