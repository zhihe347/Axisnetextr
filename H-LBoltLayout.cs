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
    [CommandType("Complex", "07. 竖缝—L型钢板")]
    public class Cmd_08_LBoltLayout : IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        {
            ConnectionLayoutWindow.Open(data, 0);
            return Result.Succeeded;
        }

        public class LBoltEngine
        {
            private ConnectionModelAccess doc;
            public LBoltEngine(ConnectionModelAccess model) { doc = model; }
            public LBoltEngine(Document d) { doc = new ConnectionModelAccess(d); }

            public string ExecuteLayout(double baseLeg, double pH, double pT, double bD, double gExt, double gDepth)
            {
                doc.RequireNodeParameters("L",baseLeg,pH,pT,bD,gExt,gDepth);
                Dictionary<string, EbWallPanel> globalWalls = new Dictionary<string, EbWallPanel>();
                Dictionary<string, View> wallViews = new Dictionary<string, View>();

                Action<View> ExtractData = (v) => {
                    if (v == null) return;
                    foreach (DbElement ele in doc.GetElements(v))
                        if (ele is EbWallPanel wp && wp.ConPts.Count >= 2) { globalWalls[wp.UniqueId] = wp; wallViews[wp.UniqueId] = v; }
                };
                ExtractData(doc.ActiveView2D);
                var fv = doc.GetViews(ViewFilter.FloorView);
                if (fv != null) foreach (var v in fv) ExtractData(doc.GetViewByUniqueId(v.UniqueId));

                List<EbWallPanel> allWalls = globalWalls.Values.ToList();
                int count = 0;

                HashSet<string> processedCorners = new HashSet<string>();
                HashSet<string> processedNodes = new HashSet<string>();

                for (int i = 0; i < allWalls.Count; i++)
                {
                    for (int j = i + 1; j < allWalls.Count; j++)
                    {
                        EbWallPanel w1 = allWalls[i]; EbWallPanel w2 = allWalls[j];
                        if (Math.Abs(w1.BotBaseElev - w2.BotBaseElev) > 100.0) continue;

                        DbPt intersection = GetLineIntersection(w1.ConPts[0], w1.ConPts[1], w2.ConPts[0], w2.ConPts[1]);
                        if (intersection == null) continue;

                        if (DistanceToLineSegment(intersection, w1.ConPts[0], w1.ConPts[1]) > 400 ||
                            DistanceToLineSegment(intersection, w2.ConPts[0], w2.ConPts[1]) > 400) continue;

                        List<Tuple<DbPt, double, double>> rays1 = new List<Tuple<DbPt, double, double>>();
                        if (GMath.Distance2D(intersection, w1.ConPts[0]) > w1.Thickness * 0.6)
                        {
                            DbPt dir = GetDir(intersection, w1.ConPts[0]);
                            double dist = (w1.ConPts[1].X - intersection.X) * dir.X + (w1.ConPts[1].Y - intersection.Y) * dir.Y;
                            rays1.Add(Tuple.Create(dir, dist, w1.Thickness));
                        }
                        if (GMath.Distance2D(intersection, w1.ConPts[1]) > w1.Thickness * 0.6)
                        {
                            DbPt dir = GetDir(intersection, w1.ConPts[1]);
                            double dist = (w1.ConPts[0].X - intersection.X) * dir.X + (w1.ConPts[0].Y - intersection.Y) * dir.Y;
                            rays1.Add(Tuple.Create(dir, dist, w1.Thickness));
                        }

                        List<Tuple<DbPt, double, double>> rays2 = new List<Tuple<DbPt, double, double>>();
                        if (GMath.Distance2D(intersection, w2.ConPts[0]) > w2.Thickness * 0.6)
                        {
                            DbPt dir = GetDir(intersection, w2.ConPts[0]);
                            double dist = (w2.ConPts[1].X - intersection.X) * dir.X + (w2.ConPts[1].Y - intersection.Y) * dir.Y;
                            rays2.Add(Tuple.Create(dir, dist, w2.Thickness));
                        }
                        if (GMath.Distance2D(intersection, w2.ConPts[1]) > w2.Thickness * 0.6)
                        {
                            DbPt dir = GetDir(intersection, w2.ConPts[1]);
                            double dist = (w2.ConPts[0].X - intersection.X) * dir.X + (w2.ConPts[0].Y - intersection.Y) * dir.Y;
                            rays2.Add(Tuple.Create(dir, dist, w2.Thickness));
                        }

                        if (rays1.Count == 0 || rays2.Count == 0) continue;

                        View targetV = wallViews[w1.UniqueId];

                        // =====================================================================
                        // 核心修改：强制对齐机制，采用“木桶效应”截取拐角两侧的最短有效高度
                        // =====================================================================
                        double effTop1 = w1.TopBaseElev - (w1.HasNotch ? w1.LapDepth : 0);
                        double effTop2 = w2.TopBaseElev - (w2.HasNotch ? w2.LapDepth : 0);
                        double effTop = Math.Min(effTop1, effTop2);
                        double effBot = Math.Max(w1.BotBaseElev, w2.BotBaseElev);

                        // 基于真实有效的高度，统一生成内外侧钢板均遵守的 Z 坐标高度阵列
                        List<double> zs = new List<double> { effBot + (effTop - effBot) / 3.0, effBot + (effTop - effBot) * 2.0 / 3.0 };
                        // =====================================================================

                        double baseElevLayer = Math.Round(w1.BotBaseElev / 100.0);
                        double t1 = w1.Thickness; double t2 = w2.Thickness;

                        // ============================================
                        // 1. 生成内角板
                        // ============================================
                        foreach (var R1 in rays1)
                        {
                            foreach (var R2 in rays2)
                            {
                                DbPt r1 = R1.Item1; double dist1 = R1.Item2;
                                DbPt r2 = R2.Item1; double dist2 = R2.Item2;

                                if (Math.Abs(r1.X * r2.X + r1.Y * r2.Y) > 0.2) continue;

                                foreach (double z in zs)
                                {
                                    string cKey = $"{Math.Round(intersection.X / 20)}_{Math.Round(intersection.Y / 20)}_{baseElevLayer}_{Math.Round(Math.Min(r1.X, r2.X), 1)}_{Math.Round(Math.Max(r1.X, r2.X), 1)}_{Math.Round(Math.Min(r1.Y, r2.Y), 1)}_{Math.Round(Math.Max(r1.Y, r2.Y), 1)}_{Math.Round(z, 0)}";
                                    if (processedCorners.Contains(cKey)) continue;
                                    processedCorners.Add(cKey);

                                    DbPt C_in = new DbPt(intersection.X + r1.X * (t2 / 2) + r2.X * (t1 / 2), intersection.Y + r1.Y * (t2 / 2) + r2.Y * (t1 / 2), z);

                                    double gap1_start_in = 0;
                                    double gap1_end_in = 0;
                                    if (rays1.Count == 1)
                                    {
                                        gap1_end_in = dist1 - t2 / 2.0;
                                        if (gap1_end_in < 0) gap1_end_in = 0;
                                    }

                                    double gap2_start_in = 0;
                                    double gap2_end_in = 0;
                                    if (rays2.Count == 1)
                                    {
                                        gap2_end_in = dist2 - t1 / 2.0;
                                        if (gap2_end_in < 0) gap2_end_in = 0;
                                    }

                                    AddPlate(targetV, C_in, r1, r2, baseLeg, baseLeg, 0, 0, gap1_start_in, gap1_end_in, gap2_start_in, gap2_end_in, z, pH, pT, bD, gExt, gDepth, true, w1.UniqueId, w2.UniqueId);
                                    count++;
                                }
                            }
                        }

                        // ============================================
                        // 2. 生成外包角板
                        // ============================================
                        string nodeKey = $"{Math.Round(intersection.X / 20)}_{Math.Round(intersection.Y / 20)}_{baseElevLayer}";
                        if (!processedNodes.Contains(nodeKey))
                        {
                            processedNodes.Add(nodeKey);

                            List<Tuple<DbPt, double, double>> uniqueRays = new List<Tuple<DbPt, double, double>>();
                            foreach (var w in allWalls)
                            {
                                if (Math.Abs(w.BotBaseElev - w1.BotBaseElev) > 100.0) continue;
                                if (DistanceToLineSegment(intersection, w.ConPts[0], w.ConPts[1]) < 400)
                                {
                                    if (GMath.Distance2D(intersection, w.ConPts[0]) > w.Thickness * 0.6)
                                    {
                                        DbPt dir = GetDir(intersection, w.ConPts[0]);
                                        if (!uniqueRays.Any(ur => Math.Abs(ur.Item1.X - dir.X) < 0.1 && Math.Abs(ur.Item1.Y - dir.Y) < 0.1))
                                        {
                                            double dist = (w.ConPts[1].X - intersection.X) * dir.X + (w.ConPts[1].Y - intersection.Y) * dir.Y;
                                            uniqueRays.Add(Tuple.Create(dir, dist, w.Thickness));
                                        }
                                    }
                                    if (GMath.Distance2D(intersection, w.ConPts[1]) > w.Thickness * 0.6)
                                    {
                                        DbPt dir = GetDir(intersection, w.ConPts[1]);
                                        if (!uniqueRays.Any(ur => Math.Abs(ur.Item1.X - dir.X) < 0.1 && Math.Abs(ur.Item1.Y - dir.Y) < 0.1))
                                        {
                                            double dist = (w.ConPts[0].X - intersection.X) * dir.X + (w.ConPts[0].Y - intersection.Y) * dir.Y;
                                            uniqueRays.Add(Tuple.Create(dir, dist, w.Thickness));
                                        }
                                    }
                                }
                            }

                            if (uniqueRays.Count == 2 && Math.Abs(uniqueRays[0].Item1.X * uniqueRays[1].Item1.X + uniqueRays[0].Item1.Y * uniqueRays[1].Item1.Y) <= 0.2)
                            {
                                var R1 = uniqueRays[0]; var R2 = uniqueRays[1];
                                DbPt r1 = R1.Item1; double dist1 = R1.Item2;
                                DbPt r2 = R2.Item1; double dist2 = R2.Item2;

                                double t_r1 = (Math.Abs(r1.X * rays1[0].Item1.X + r1.Y * rays1[0].Item1.Y) > 0.8) ? t1 : t2;
                                double t_r2 = (t_r1 == t1) ? t2 : t1;

                                foreach (double z in zs)
                                {
                                    DbPt C_out = new DbPt(intersection.X - r1.X * (t_r2 / 2) - r2.X * (t_r1 / 2), intersection.Y - r1.Y * (t_r2 / 2) - r2.Y * (t_r1 / 2), z);

                                    double gap1_start_out = t_r2;
                                    double gap1_end_out = dist1 + t_r2 / 2.0;
                                    if (gap1_end_out < gap1_start_out) gap1_end_out = gap1_start_out;

                                    double gap2_start_out = t_r1;
                                    double gap2_end_out = dist2 + t_r1 / 2.0;
                                    if (gap2_end_out < gap2_start_out) gap2_end_out = gap2_start_out;

                                    // 基于双侧凹槽容差补偿计算延长长度
                                    // 因为内外板均落在凹槽面，空间距离被两端凹槽吃掉
                                    // 延长量严格等于 = 墙面厚度 - 2 * 凹槽深度
                                    double off1_out = t_r2 - 2 * gDepth;
                                    double off2_out = t_r1 - 2 * gDepth;

                                    double L1_out = baseLeg + off1_out;
                                    double L2_out = baseLeg + off2_out;

                                    AddPlate(targetV, C_out, r1, r2, L1_out, L2_out, off1_out, off2_out, gap1_start_out, gap1_end_out, gap2_start_out, gap2_end_out, z, pH, pT, bD, gExt, gDepth, false, w1.UniqueId, w2.UniqueId);
                                    count++;
                                }
                            }
                        }
                    }
                }

                if (count > 0) foreach (EbWallPanel w in allWalls) { if (!doc.IsPreview) w.Activate(); if (!doc.IsPreview) w.ElePreCut(); if (!doc.IsPreview) w.EleCut(); if (!doc.IsPreview) w.CalSolid(); }
                return $"✅ 完成！在全楼层 {count} 组节点成功排布！";
            }

            private void AddPlate(View v, DbPt c, DbPt d1, DbPt d2, double l1, double l2, double off1, double off2, double gap1S, double gap1E, double gap2S, double gap2E, double z, double pH, double pT, double bD, double gE, double gD, bool isIn, params string[] owners)
            {
                DbPt n1 = isIn ? new DbPt(-d2.X, -d2.Y, 0) : new DbPt(d2.X, d2.Y, 0);
                DbPt n2 = isIn ? new DbPt(-d1.X, -d1.Y, 0) : new DbPt(d1.X, d1.Y, 0);
                DbPt ptC = new DbPt(c.X, c.Y, z);
                var p = new EbLShapedPlate(ptC, new DbPt(ptC.X + d1.X, ptC.Y + d1.Y, z), new DbPt(ptC.X + n1.X, ptC.Y + n1.Y, z), new DbPt(ptC.X + d2.X, ptC.Y + d2.Y, z), new DbPt(ptC.X + n2.X, ptC.Y + n2.Y, z), doc.IsPreview);
                p.IsInitializing = true;
                p.Leg1Length = l1; p.Leg2Length = l2; p.CornerOffset1 = off1; p.CornerOffset2 = off2; p.Gap1Start = gap1S; p.Gap1End = gap1E; p.Gap2Start = gap2S; p.Gap2End = gap2E; p.PlateHeight = pH; p.PlateThickness = pT; p.BoltDiameter = bD; p.GrooveExtension = gE; p.GrooveDepth = gD;
                p.IsInitializing = false;

                if (!doc.IsPreview) p.Activate(); if (!doc.IsPreview) p.CalSolid();
                doc.RecordNodeOwners(p, owners);
                doc.AddElement(p, v);
            }

            private DbPt GetLineIntersection(DbPt a1, DbPt a2, DbPt b1, DbPt b2)
            {
                double d = (b2.Y - b1.Y) * (a2.X - a1.X) - (b2.X - b1.X) * (a2.Y - a1.Y);
                if (Math.Abs(d) < 0.001) return null;
                double ua = ((b2.X - b1.X) * (a1.Y - b1.Y) - (b2.Y - b1.Y) * (a1.X - b1.X)) / d;
                return new DbPt(a1.X + ua * (a2.X - a1.X), a1.Y + ua * (a2.Y - a1.Y), a1.Z);
            }

            private double DistanceToLineSegment(DbPt pt, DbPt p1, DbPt p2)
            {
                double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y));
                if (l2 == 0) return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y)));
                double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
                DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), 0);
                return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y)));
            }

            private DbPt GetDir(DbPt p1, DbPt p2) { double dx = p2.X - p1.X, dy = p2.Y - p1.Y, l = Math.Sqrt(dx * dx + dy * dy); return l == 0 ? new DbPt(1, 0, 0) : new DbPt(dx / l, dy / l, 0); }
        }
    }
}