using EBAPI.Core;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;

namespace Axisnetextr
{
    public static class BEVExtractor
    {
        public const double RESOLUTION = 100.0;
        public const double Y_HALF_RANGE = 2000.0;
        public const int DEPTH_PIXELS = 40;
        public const double HOLE_EXPAND = 400.0;
        public const double JOINT_RADIUS = 200.0;
        public const double SEAM_TOLERANCE = 100.0;

        /// <summary>
        /// 局部带状鸟瞰图 (Local Strip BEV) 栅格化引擎。
        /// 以 wallAxis 起点为原点，wallAxis 方向为 X 轴，法向为 Y 轴，
        /// 对周围几何体进行 4 通道采样，生成扁平化矩阵。
        /// </summary>
        public static void GenerateLocalBEV(
            DbPt axisStart,
            DbPt axisEnd,
            List<EbWallPanel> localWalls,
            List<EbWallHole> localHoles,
            List<DbPt> jointNodes,
            List<double> globalSeams,
            out List<int> shape,
            out List<int> flatMatrix)
        {
            double axisLen = GMath.Distance2D(axisStart, axisEnd);
            if (axisLen < 1.0)
            {
                shape = new List<int> { 1, DEPTH_PIXELS, 4 };
                flatMatrix = new List<int>();
                for (int i = 0; i < DEPTH_PIXELS * 4; i++) flatMatrix.Add(0);
                return;
            }

            DbPt xDir = new DbPt(
                (axisEnd.X - axisStart.X) / axisLen,
                (axisEnd.Y - axisStart.Y) / axisLen, 0);
            DbPt yDir = new DbPt(-xDir.Y, xDir.X, 0);

            int W = Math.Max(1, (int)Math.Ceiling(axisLen / RESOLUTION));
            int D = DEPTH_PIXELS;
            int C = 4;

            shape = new List<int> { W, D, C };
            flatMatrix = new List<int>(W * D * C);

            // 预计算墙体几何数据
            var wallGeoms = new List<WallGeom>();
            foreach (var w in localWalls)
            {
                if (w.ConPts == null || w.ConPts.Count < 2) continue;
                DbPt wSt = w.ConPts[0];
                DbPt wEd = w.ConPts[1];
                double wLen = GMath.Distance2D(wSt, wEd);
                if (wLen < 1.0) continue;
                wallGeoms.Add(new WallGeom
                {
                    st = wSt,
                    ed = wEd,
                    dir = new DbPt((wEd.X - wSt.X) / wLen, (wEd.Y - wSt.Y) / wLen, 0),
                    perp = new DbPt(-(wEd.Y - wSt.Y) / wLen, (wEd.X - wSt.X) / wLen, 0),
                    len = wLen,
                    halfT = w.Thickness / 2.0
                });
            }

            // 预计算洞口禁切区几何数据
            var holeZones = new List<HoleZone>();
            foreach (var h in localHoles)
            {
                if (h.ConPts == null || h.ConPts.Count < 2) continue;
                DbPt hSt = h.ConPts[0];
                DbPt hEd = h.ConPts[1];
                double holeLen = GMath.Distance2D(hSt, hEd);
                if (holeLen < 1.0) continue;
                double hHalfW = h.OpeningWidth / 2.0 + HOLE_EXPAND;
                double hHalfT = h.WallThickness / 2.0 + HOLE_EXPAND;
                DbPt hMid = new DbPt((hSt.X + hEd.X) / 2.0, (hSt.Y + hEd.Y) / 2.0, 0);
                DbPt hDir = new DbPt((hEd.X - hSt.X) / holeLen, (hEd.Y - hSt.Y) / holeLen, 0);
                DbPt hPerp = new DbPt(-hDir.Y, hDir.X, 0);
                holeZones.Add(new HoleZone
                {
                    center = hMid,
                    dir = hDir,
                    perp = hPerp,
                    halfW = hHalfW,
                    halfT = hHalfT
                });
            }

            double halfDepth = D / 2.0;

            // ========================================================
            // 🌟 核心修复：交换了 px 和 py 的循环顺序
            // 确保生成的扁平数组顺序与 shape = {W, D, C} 完美对应
            // ========================================================
            for (int px = 0; px < W; px++)
            {
                for (int py = 0; py < D; py++)
                {
                    double localX = (px + 0.5) * RESOLUTION;
                    double localY = (py - halfDepth + 0.5) * RESOLUTION;

                    double worldX = axisStart.X + xDir.X * localX + yDir.X * localY;
                    double worldY = axisStart.Y + xDir.Y * localX + yDir.Y * localY;
                    DbPt worldPt = new DbPt(worldX, worldY, 0);

                    // 通道 0：墙体足迹
                    int ch0 = 0;
                    foreach (var wg in wallGeoms)
                    {
                        double proj = (worldPt.X - wg.st.X) * wg.dir.X + (worldPt.Y - wg.st.Y) * wg.dir.Y;
                        double perpDist = Math.Abs((worldPt.X - wg.st.X) * wg.perp.X + (worldPt.Y - wg.st.Y) * wg.perp.Y);
                        if (proj >= 0 && proj <= wg.len && perpDist <= wg.halfT) { ch0 = 1; break; }
                    }

                    // 通道 1：洞口禁切区（洞口轮廓外扩 400mm）
                    int ch1 = 0;
                    foreach (var hz in holeZones)
                    {
                        double dx = worldPt.X - hz.center.X;
                        double dy = worldPt.Y - hz.center.Y;
                        double projAlong = Math.Abs(dx * hz.dir.X + dy * hz.dir.Y);
                        double projPerp = Math.Abs(dx * hz.perp.X + dy * hz.perp.Y);
                        if (projAlong <= hz.halfW && projPerp <= hz.halfT) { ch1 = 1; break; }
                    }

                    // 通道 2：节点（距离 < 200mm）
                    int ch2 = 0;
                    foreach (var jn in jointNodes)
                    {
                        if (GMath.Distance2D(worldPt, jn) < JOINT_RADIUS) { ch2 = 1; break; }
                    }

                    // 通道 3：楼板拼缝（投影 X 坐标 < 100mm）
                    int ch3 = 0;
                    foreach (double seam in globalSeams)
                    {
                        if (Math.Abs(localX - seam) < SEAM_TOLERANCE) { ch3 = 1; break; }
                    }

                    flatMatrix.Add(ch0 * 255);
                    flatMatrix.Add(ch1 * 255);
                    flatMatrix.Add(ch2 * 255);
                    flatMatrix.Add(ch3 * 255);
                }
            }
        }

        private struct WallGeom
        {
            public DbPt st, ed, dir, perp;
            public double len, halfT;
        }

        private struct HoleZone
        {
            public DbPt center, dir, perp;
            public double halfW, halfT;
        }
    }
}