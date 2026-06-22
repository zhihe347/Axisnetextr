using EBAPI.Core;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;

namespace Axisnetextr
{
    public static class WallStateExtractor
    {
        // 核心切分精度：每 10mm 作为一个矩阵特征点
        public const double RESOLUTION = 10.0;

        /// <summary>
        /// 提取单面墙的多维状态矩阵 (针对螺栓连接预制墙板体系)
        /// </summary>
        public static WallStateData ExtractStateMatrix(EbWallPanel targetWall, List<EbWallPanel> allFloorWalls, List<EbWallHole> allFloorHoles, double noiseLengthOffset = 0.0)
        {
            double baseLength = targetWall.WallLength;
            if (baseLength < 500) baseLength = 500; // 防御性底线

            double finalLength = baseLength + noiseLengthOffset;
            int pixelCount = (int)Math.Ceiling(finalLength / RESOLUTION);

            WallStateData stateData = new WallStateData
            {
                wall_id = targetWall.UniqueId,
                total_length = finalLength,
                resolution = RESOLUTION,
                channel_geometry = new int[pixelCount],
                channel_holes = new int[pixelCount],
                channel_nodes = new int[pixelCount],
                channel_mechanics = new int[pixelCount]
            };

            DbPt startPt = targetWall.ConPts[0];
            DbPt endPt = targetWall.ConPts[1];
            DbPt wDir = GetDir(startPt, endPt);

            // ==========================================
            // 通道 1：基础几何形状 (填充 1)
            // ==========================================
            for (int i = 0; i < pixelCount; i++) { stateData.channel_geometry[i] = 1; }

            // ==========================================
            // 通道 2 & 通道 4：物理空洞 (-1) 与 应力集中区 (-2)
            // ==========================================
            double holeThreshold = 1200.0;
            foreach (var hole in allFloorHoles)
            {
                if (hole.OpeningWidth < holeThreshold) continue;
                if (targetWall.EleArea.IfCross(hole.EleArea))
                {
                    DbPt holeMid = new DbPt((hole.ConPts[0].X + hole.ConPts[1].X) / 2.0, (hole.ConPts[0].Y + hole.ConPts[1].Y) / 2.0, hole.ConPts[0].Z);
                    double holeProj = ProjectLength(startPt, wDir, holeMid);

                    // 1. 物理空洞区 (大部分区域绝对无法切分，标记 -1)
                    double hStart = holeProj - (hole.OpeningWidth / 2.0);
                    double hEnd = holeProj + (hole.OpeningWidth / 2.0);
                    double hCenter = holeProj; // 🌟 锁定门窗正中线

                    int hStartIndex = Math.Max(0, (int)(hStart / RESOLUTION));
                    int hEndIndex = Math.Min(pixelCount - 1, (int)(hEnd / RESOLUTION));
                    int hCenterIndex = Math.Min(pixelCount - 1, Math.Max(0, (int)(hCenter / RESOLUTION)));

                    // 先把整个门窗区域铺满地雷 (-1)
                    for (int i = hStartIndex; i <= hEndIndex; i++) { stateData.channel_holes[i] = -1; }

                    // 🌟 然后在正中心开辟一条安全且鼓励切分的黄金通道 (标记为 3)
                    // 为了容差，可以允许中线左右各 10mm (即 1 个像素) 的偏差
                    stateData.channel_holes[hCenterIndex] = 3;
                    if (hCenterIndex > 0) stateData.channel_holes[hCenterIndex - 1] = 3;
                    if (hCenterIndex < pixelCount - 1) stateData.channel_holes[hCenterIndex + 1] = 3;

                    // 2. 角部应力集中与吊钉干涉区 (基于 45° 扩散经验值，暂定两侧各扩宽 400mm，标记 -2)
                    double stressZoneWidth = 400.0;
                    double leftStressStart = hStart - stressZoneWidth;
                    double rightStressEnd = hEnd + stressZoneWidth;

                    int leftStressIdxStart = Math.Max(0, (int)(leftStressStart / RESOLUTION));
                    int rightStressIdxEnd = Math.Min(pixelCount - 1, (int)(rightStressEnd / RESOLUTION));

                    // 标记左侧应力区
                    for (int i = leftStressIdxStart; i < hStartIndex; i++) { stateData.channel_mechanics[i] = -2; }
                    // 标记右侧应力区
                    for (int i = hEndIndex + 1; i <= rightStressIdxEnd; i++) { stateData.channel_mechanics[i] = -2; }
                }
            }

            // ==========================================
            // 通道 3：T/L节点拓扑平齐约束 (强制连接区设为 2)
            // ==========================================
            foreach (var otherWall in allFloorWalls)
            {
                if (otherWall.UniqueId == targetWall.UniqueId) continue;

                DbPt oStart = otherWall.ConPts[0];
                DbPt oEnd = otherWall.ConPts[1];
                DbPt oDir = GetDir(oStart, oEnd);

                // 检测正交相交 (T/L 节点)
                if (Math.Abs(wDir.X * oDir.X + wDir.Y * oDir.Y) < 0.2)
                {
                    DbPt inter = GetIntersection(startPt, endPt, oStart, oEnd);
                    if (inter != null)
                    {
                        double proj = ProjectLength(startPt, wDir, inter);
                        if (proj >= -100.0 && proj <= finalLength + 100.0)
                        {
                            // 构造平齐交接区，确保直板与 L 型板螺栓孔绝对重叠
                            double alignStart = proj - (otherWall.Thickness / 2.0) - 100.0;
                            double alignEnd = proj + (otherWall.Thickness / 2.0) + 100.0;

                            int startIndex = Math.Max(0, (int)(alignStart / RESOLUTION));
                            int endIndex = Math.Min(pixelCount - 1, (int)(alignEnd / RESOLUTION));

                            for (int i = startIndex; i <= endIndex; i++) { stateData.channel_nodes[i] = 2; }
                        }
                    }
                }
            }

            return stateData;
        }

        // --- 核心辅助几何算法，确保无引用报错 ---
        private static DbPt GetDir(DbPt p1, DbPt p2)
        {
            double dx = p2.X - p1.X; double dy = p2.Y - p1.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len == 0) return new DbPt(1, 0, 0);
            return new DbPt(dx / len, dy / len, 0);
        }

        private static double ProjectLength(DbPt startPt, DbPt dir, DbPt targetPt)
        {
            return (targetPt.X - startPt.X) * dir.X + (targetPt.Y - startPt.Y) * dir.Y;
        }

        private static DbPt GetIntersection(DbPt p1, DbPt p2, DbPt p3, DbPt p4)
        {
            double a1 = p2.Y - p1.Y; double b1 = p1.X - p2.X; double c1 = a1 * p1.X + b1 * p1.Y;
            double a2 = p4.Y - p3.Y; double b2 = p3.X - p4.X; double c2 = a2 * p3.X + b2 * p3.Y;
            double det = a1 * b2 - a2 * b1;
            if (Math.Abs(det) < 0.001) return null;
            return new DbPt((b2 * c1 - b1 * c2) / det, (a1 * c2 - a2 * c1) / det, p1.Z);
        }
    }
}