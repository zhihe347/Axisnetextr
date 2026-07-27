using EBAPI.Core;
using EBAPI.Elements;
using GuiDB;
using GuiFunction;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    /// <summary>
    /// DWG 通用几何特征分类器 —— 不依赖图层名称，不限元素类型。
    /// 通过分析线段的几何特征（长度、平行度、间距、位置）自动识别轴网/墙体/门窗。
    /// </summary>
    public static class DwgAutoClassifier
    {
        // —— 参数阈值 ——
        private const double AXIS_SPAN_RATIO = 0.55;       // 轴网线至少跨越图纸范围的 55%
        private const double AXIS_ANGLE_TOLERANCE = 6.0;    // 轴网正交容差（度）
        private const double WALL_MIN_THICK = 50.0;         // 墙体最小厚度 mm
        private const double WALL_MAX_THICK = 500.0;        // 墙体最大厚度 mm
        private const double WALL_PARALLEL_TOL = 4.0;       // 平行判断容差（度）
        private const double WALL_MIN_OVERLAP = 0.40;       // 双线墙最小投影重叠率
        private const double WALL_MIN_LENGTH = 800.0;       // 单线墙最小长度 mm
        private const double WALL_MERGE_GAP = 4000.0;       // 共线墙段合并间距 mm（仅用于可能的后续用途）
        private const double AXIS_MERGE_DIST = 15.0;        // 轴网线合并间距 mm
        private const double OPENING_MIN_LEN = 500.0;       // 门窗最小宽度 mm
        private const double OPENING_MAX_LEN = 3600.0;      // 门窗最大宽度 mm
        private const double OPENING_WALL_DIST = 600.0;     // 门窗文字离墙最大距离 mm

        // ================================================================
        //  1. 通用线段提取 —— 处理所有元素类型
        // ================================================================
        public static List<DbLine> ExtractAllLines(List<DbElement> elements)
        {
            var allLines = new List<DbLine>();
            if (elements == null) return allLines;

            foreach (DbElement ele in elements)
            {
                if (ele is ElementBlock block)
                {
                    ExtractBlockLines(block, allLines);
                }
                else if (ele is Dimension)
                {
                    continue; // 尺寸标注不产生墙体几何
                }
                else if (ele.Lines != null && ele.Lines.Count > 0)
                {
                    foreach (DbLine dl in ele.Lines)
                    {
                        if (dl.PtSt == null || dl.PtEnd == null) continue;
                        double len = Math.Abs(dl.PtEnd.X - dl.PtSt.X) + Math.Abs(dl.PtEnd.Y - dl.PtSt.Y);
                        if (len > 1.0)
                            allLines.Add(new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy()));
                    }
                }
            }
            return allLines;
        }

        private static void ExtractBlockLines(ElementBlock block, List<DbLine> output)
        {
            double offX = 0, offY = 0;
            if (block._solid2D != null)
            {
                offX = block._solid2D.minX;
                offY = block._solid2D.minY;
            }

            List<DbElement> subElements;
            try { subElements = GFunc.GetElesinBlock(block); }
            catch { return; }

            if (subElements == null) return;

            foreach (var sub in subElements)
            {
                if (sub is ElementBlock nestedBlock)
                {
                    ExtractBlockLines(nestedBlock, output);
                }
                else if (sub.Lines != null && sub.Lines.Count > 0)
                {
                    foreach (DbLine dl in sub.Lines)
                    {
                        if (dl.PtSt == null || dl.PtEnd == null) continue;
                        double len = Math.Abs(dl.PtEnd.X - dl.PtSt.X) + Math.Abs(dl.PtEnd.Y - dl.PtSt.Y);
                        if (len < 1.0) continue;

                        DbLine nd = new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy());
                        nd.PtSt.MoveSelf(offX, offY);
                        nd.PtEnd.MoveSelf(offX, offY);
                        output.Add(nd);
                    }
                }
            }
        }

        // ================================================================
        //  2. 计算线段集合的包围盒
        // ================================================================
        public static void ComputeExtent(List<DbLine> lines,
            out double minX, out double maxX, out double minY, out double maxY)
        {
            minX = minY = double.MaxValue;
            maxX = maxY = double.MinValue;

            foreach (DbLine dl in lines)
            {
                minX = Math.Min(minX, Math.Min(dl.PtSt.X, dl.PtEnd.X));
                maxX = Math.Max(maxX, Math.Max(dl.PtSt.X, dl.PtEnd.X));
                minY = Math.Min(minY, Math.Min(dl.PtSt.Y, dl.PtEnd.Y));
                maxY = Math.Max(maxY, Math.Max(dl.PtSt.Y, dl.PtEnd.Y));
            }
        }

        // ================================================================
        //  3. 轴网检测 —— 跨越图纸大部分范围的长线
        // ================================================================
        public static List<DbLine> ClassifyAxes(List<DbLine> allLines,
            double extentX, double extentY)
        {
            var axisCandidates = new List<DbLine>();
            double spanThresholdX = extentX * AXIS_SPAN_RATIO;
            double spanThresholdY = extentY * AXIS_SPAN_RATIO;

            foreach (DbLine dl in allLines)
            {
                double dx = Math.Abs(dl.PtEnd.X - dl.PtSt.X);
                double dy = Math.Abs(dl.PtEnd.Y - dl.PtSt.Y);
                double len = Math.Sqrt(dx * dx + dy * dy);

                // 必须是接近水平或接近竖直的线
                bool isHorizontal = dy < dx;
                double angleFromAxis;

                if (isHorizontal)
                {
                    // 水平线：Y 方向跨度应很小
                    angleFromAxis = Math.Abs(Math.Atan2(dy, dx) * 180.0 / Math.PI);
                    if (angleFromAxis > AXIS_ANGLE_TOLERANCE && angleFromAxis < 180.0 - AXIS_ANGLE_TOLERANCE)
                        continue;
                    // 必须跨越图纸宽度的 55% 以上
                    if (dx < spanThresholdX) continue;
                }
                else
                {
                    // 竖直线：X 方向跨度应很小
                    angleFromAxis = Math.Abs(Math.Atan2(dx, dy) * 180.0 / Math.PI);
                    if (angleFromAxis > AXIS_ANGLE_TOLERANCE && angleFromAxis < 180.0 - AXIS_ANGLE_TOLERANCE)
                        continue;
                    // 必须跨越图纸高度的 55% 以上
                    if (dy < spanThresholdY) continue;
                }

                axisCandidates.Add(dl);
            }

            // 合并极近的平行轴网线（间距 < AXIS_MERGE_DIST 取平均位置）
            return MergeNearbyAxes(axisCandidates, extentX, extentY);
        }

        private static List<DbLine> MergeNearbyAxes(List<DbLine> rawAxes,
            double extentX, double extentY)
        {
            if (rawAxes.Count <= 1) return rawAxes;

            // 分为水平组和竖直组
            var hLines = new List<DbLine>();
            var vLines = new List<DbLine>();

            foreach (DbLine dl in rawAxes)
            {
                double dx = Math.Abs(dl.PtEnd.X - dl.PtSt.X);
                double dy = Math.Abs(dl.PtEnd.Y - dl.PtSt.Y);
                if (dx > dy) hLines.Add(dl);
                else vLines.Add(dl);
            }

            // 水平线按 Y 坐标排序后合并
            hLines = hLines.OrderBy(l => (l.PtSt.Y + l.PtEnd.Y) / 2.0).ToList();
            var mergedH = new List<DbLine>();
            foreach (DbLine hl in hLines)
            {
                double y = (hl.PtSt.Y + hl.PtEnd.Y) / 2.0;
                if (mergedH.Count == 0)
                {
                    mergedH.Add(hl);
                    continue;
                }
                double lastY = (mergedH.Last().PtSt.Y + mergedH.Last().PtEnd.Y) / 2.0;
                if (Math.Abs(y - lastY) < AXIS_MERGE_DIST)
                {
                    // 合并到已存在的线上，取平均 Y，跨度取最大
                    double avgY = (y + lastY) / 2.0;
                    double minX = Math.Min(hl.PtSt.X, Math.Min(hl.PtEnd.X,
                        Math.Min(mergedH.Last().PtSt.X, mergedH.Last().PtEnd.X)));
                    double maxX = Math.Max(hl.PtSt.X, Math.Max(hl.PtEnd.X,
                        Math.Max(mergedH.Last().PtSt.X, mergedH.Last().PtEnd.X)));
                    mergedH[mergedH.Count - 1] = new DbLine(
                        new DbPt(minX, avgY), new DbPt(maxX, avgY));
                }
                else
                {
                    mergedH.Add(hl);
                }
            }

            // 竖直线按 X 坐标排序后合并
            vLines = vLines.OrderBy(l => (l.PtSt.X + l.PtEnd.X) / 2.0).ToList();
            var mergedV = new List<DbLine>();
            foreach (DbLine vl in vLines)
            {
                double x = (vl.PtSt.X + vl.PtEnd.X) / 2.0;
                if (mergedV.Count == 0)
                {
                    mergedV.Add(vl);
                    continue;
                }
                double lastX = (mergedV.Last().PtSt.X + mergedV.Last().PtEnd.X) / 2.0;
                if (Math.Abs(x - lastX) < AXIS_MERGE_DIST)
                {
                    double avgX = (x + lastX) / 2.0;
                    double minY = Math.Min(vl.PtSt.Y, Math.Min(vl.PtEnd.Y,
                        Math.Min(mergedV.Last().PtSt.Y, mergedV.Last().PtEnd.Y)));
                    double maxY = Math.Max(vl.PtSt.Y, Math.Max(vl.PtEnd.Y,
                        Math.Max(mergedV.Last().PtSt.Y, mergedV.Last().PtEnd.Y)));
                    mergedV[mergedV.Count - 1] = new DbLine(
                        new DbPt(avgX, minY), new DbPt(avgX, maxY));
                }
                else
                {
                    mergedV.Add(vl);
                }
            }

            var result = new List<DbLine>();
            result.AddRange(mergedH);
            result.AddRange(mergedV);
            return result;
        }

        // ================================================================
        //  4. 墙体中心线提取 —— 双线墙 → 中心线，单线墙直接保留
        // ================================================================
        public static List<DbLine> ExtractWallCenterlines(List<DbLine> allLines,
            List<DbLine> axisLines)
        {
            // 排除轴网线
            var remaining = ExcludeAxisLines(allLines, axisLines);
            if (remaining.Count == 0) return new List<DbLine>();

            var paired = new HashSet<int>();
            var wallCenterlines = new List<DbLine>();

            // —— Pass 1: 双线墙检测 ——
            for (int i = 0; i < remaining.Count; i++)
            {
                if (paired.Contains(i)) continue;

                double iLen = LineLength(remaining[i]);
                double iAngle = LineAngle(remaining[i]);

                for (int j = i + 1; j < remaining.Count; j++)
                {
                    if (paired.Contains(j)) continue;

                    double jLen = LineLength(remaining[j]);
                    double jAngle = LineAngle(remaining[j]);

                    // 平行判断（考虑反向 = 180°）
                    double angleDiff = Math.Abs(iAngle - jAngle);
                    if (angleDiff > 180.0) angleDiff = 360.0 - angleDiff;
                    if (angleDiff > WALL_PARALLEL_TOL && Math.Abs(angleDiff - 180.0) > WALL_PARALLEL_TOL)
                        continue;

                    // 间距判断
                    double dist = PerpendicularDistance(remaining[i], remaining[j]);
                    if (dist < WALL_MIN_THICK || dist > WALL_MAX_THICK)
                        continue;

                    // 投影重叠率
                    double overlap = ProjectionOverlap(remaining[i], remaining[j]);
                    double maxLen = Math.Max(iLen, jLen);
                    if (overlap / maxLen < WALL_MIN_OVERLAP)
                        continue;

                    // 找到双线墙 → 创建中心线
                    var centerline = ComputeCenterline(remaining[i], remaining[j]);
                    if (centerline != null)
                    {
                        wallCenterlines.Add(centerline);
                        paired.Add(i);
                        paired.Add(j);
                        break;
                    }
                }
            }

            // —— Pass 2: 单线墙检测 ——
            for (int i = 0; i < remaining.Count; i++)
            {
                if (paired.Contains(i)) continue;
                if (LineLength(remaining[i]) >= WALL_MIN_LENGTH)
                {
                    wallCenterlines.Add(remaining[i]);
                }
            }

            // 端点吸附：200mm内的墙端点拉到一起，保证半边图连通
            SnapWallEndpoints(wallCenterlines, 200.0);

            return wallCenterlines;
        }

        /// <summary>将200mm范围内的墙端点吸附到同一点，确保图论法内外墙判断的图连通</summary>
        private static void SnapWallEndpoints(List<DbLine> walls, double snapDist)
        {
            // 收集所有端点（带索引和起/终标记）
            var endpoints = new List<Tuple<int, bool, DbPt>>(); // wallIndex, isStart, point
            for (int i = 0; i < walls.Count; i++)
            {
                endpoints.Add(new Tuple<int, bool, DbPt>(i, true, walls[i].PtSt));
                endpoints.Add(new Tuple<int, bool, DbPt>(i, false, walls[i].PtEnd));
            }

            // 并查集：合并距离<snapDist的端点
            var parent = new int[endpoints.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;

            for (int i = 0; i < endpoints.Count; i++)
            {
                for (int j = i + 1; j < endpoints.Count; j++)
                {
                    double dx = endpoints[i].Item3.X - endpoints[j].Item3.X;
                    double dy = endpoints[i].Item3.Y - endpoints[j].Item3.Y;
                    if (Math.Abs(dx) + Math.Abs(dy) < snapDist) // 曼哈顿距离快速判断
                    {
                        double dist = Math.Sqrt(dx * dx + dy * dy);
                        if (dist < snapDist)
                        {
                            int rootI = FindRoot(parent, i);
                            int rootJ = FindRoot(parent, j);
                            if (rootI != rootJ) parent[rootJ] = rootI;
                        }
                    }
                }
            }

            // 每组取平均位置
            var groups = new Dictionary<int, List<int>>();
            for (int i = 0; i < endpoints.Count; i++)
            {
                int root = FindRoot(parent, i);
                if (!groups.ContainsKey(root)) groups[root] = new List<int>();
                groups[root].Add(i);
            }

            foreach (var g in groups.Values)
            {
                if (g.Count < 2) continue; // 孤立端点不处理
                double avgX = g.Average(idx => endpoints[idx].Item3.X);
                double avgY = g.Average(idx => endpoints[idx].Item3.Y);
                DbPt snapped = new DbPt(avgX, avgY, 0);

                foreach (int idx in g)
                {
                    int wallIdx = endpoints[idx].Item1;
                    bool isStart = endpoints[idx].Item2;
                    if (isStart) walls[wallIdx].PtSt = snapped;
                    else walls[wallIdx].PtEnd = snapped;
                }
            }
        }

        private static int FindRoot(int[] parent, int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }

        /// <summary>排除与轴网线重合或极近的线段</summary>
        private static List<DbLine> ExcludeAxisLines(List<DbLine> allLines, List<DbLine> axisLines)
        {
            if (axisLines == null || axisLines.Count == 0) return allLines;

            var result = new List<DbLine>();
            foreach (DbLine dl in allLines)
            {
                bool isAxis = false;
                foreach (DbLine ax in axisLines)
                {
                    double distToAxis = PointToLineDist(
                        new DbPt((dl.PtSt.X + dl.PtEnd.X) / 2.0, (dl.PtSt.Y + dl.PtEnd.Y) / 2.0, 0),
                        ax.PtSt, ax.PtEnd);

                    if (distToAxis < AXIS_MERGE_DIST * 3)
                    {
                        double dlAngle = LineAngle(dl);
                        double axAngle = LineAngle(ax);
                        double angDiff = Math.Abs(dlAngle - axAngle);
                        if (angDiff > 180.0) angDiff = 360.0 - angDiff;

                        if (angDiff < AXIS_ANGLE_TOLERANCE || Math.Abs(angDiff - 180.0) < AXIS_ANGLE_TOLERANCE)
                        {
                            isAxis = true;
                            break;
                        }
                    }
                }
                if (!isAxis) result.Add(dl);
            }
            return result;
        }

        /// <summary>双线墙 → 取中点连线作为中心线</summary>
        private static DbLine ComputeCenterline(DbLine a, DbLine b)
        {
            double aLen = LineLength(a);
            double bLen = LineLength(b);

            // 投影 a 的起终点到 b 所在直线 → 找重合区间
            DbPt aDir = NormalizedDir(a);
            DbPt bDir = NormalizedDir(b);

            // 取 a 的中点 → 计算 a 到 b 的偏移方向
            DbPt aMid = new DbPt((a.PtSt.X + a.PtEnd.X) / 2.0, (a.PtSt.Y + a.PtEnd.Y) / 2.0, 0);
            DbPt bMid = new DbPt((b.PtSt.X + b.PtEnd.X) / 2.0, (b.PtSt.Y + b.PtEnd.Y) / 2.0, 0);

            // a 和 b 的方向应该一致 (dot > 0)，否则翻转 b
            double dot = aDir.X * bDir.X + aDir.Y * bDir.Y;
            if (dot < 0) bDir = new DbPt(-bDir.X, -bDir.Y, 0);

            // 沿 a 方向，计算 a 和 b 的起终点投影
            double aStProj = ProjectOnAxis(a.PtSt, a.PtSt, aDir);
            double aEdProj = ProjectOnAxis(a.PtEnd, a.PtSt, aDir);
            double bStProj = ProjectOnAxis(b.PtSt, a.PtSt, aDir);
            double bEdProj = ProjectOnAxis(b.PtEnd, a.PtSt, aDir);

            if (aStProj > aEdProj) { double t = aStProj; aStProj = aEdProj; aEdProj = t; }
            if (bStProj > bEdProj) { double t = bStProj; bStProj = bEdProj; bEdProj = t; }

            double overlapSt = Math.Max(aStProj, bStProj);
            double overlapEd = Math.Min(aEdProj, bEdProj);
            if (overlapEd - overlapSt < WALL_MIN_LENGTH / 2.0) return null;

            // 中心线 = 重合区间中点连线（沿 aDir 方向，偏移取 a 和 b 的中点）
            DbPt cSt = new DbPt(
                a.PtSt.X + aDir.X * overlapSt + (bMid.X - aMid.X) / 2.0,
                a.PtSt.Y + aDir.Y * overlapSt + (bMid.Y - aMid.Y) / 2.0, 0);
            DbPt cEd = new DbPt(
                a.PtSt.X + aDir.X * overlapEd + (bMid.X - aMid.X) / 2.0,
                a.PtSt.Y + aDir.Y * overlapEd + (bMid.Y - aMid.Y) / 2.0, 0);

            return new DbLine(cSt, cEd);
        }

        /// <summary>合并共线且间距 < WALL_MERGE_GAP 的墙段</summary>
        private static List<DbLine> MergeCollinearWalls(List<DbLine> walls)
        {
            if (walls.Count <= 1) return walls;

            var merged = new List<DbLine>();
            var used = new HashSet<int>();

            for (int i = 0; i < walls.Count; i++)
            {
                if (used.Contains(i)) continue;

                DbLine baseLine = walls[i];
                double baseAngle = LineAngle(baseLine);
                DbPt baseDir = NormalizedDir(baseLine);

                // 收集与 baseLine 共线且相邻的墙段
                var group = new List<DbLine> { baseLine };
                used.Add(i);

                for (int j = i + 1; j < walls.Count; j++)
                {
                    if (used.Contains(j)) continue;

                    double jAngle = LineAngle(walls[j]);
                    double angDiff = Math.Abs(baseAngle - jAngle);
                    if (angDiff > 180.0) angDiff = 360.0 - angDiff;
                    if (angDiff > WALL_PARALLEL_TOL && Math.Abs(angDiff - 180.0) > WALL_PARALLEL_TOL)
                        continue;

                    // 同一直线上的距离
                    double jDist = PointToLineDist(
                        new DbPt((walls[j].PtSt.X + walls[j].PtEnd.X) / 2.0,
                                 (walls[j].PtSt.Y + walls[j].PtEnd.Y) / 2.0, 0),
                        baseLine.PtSt, baseLine.PtEnd);

                    if (jDist < WALL_MAX_THICK)
                    {
                        // 检查端点间距
                        double gap = SegmentGap(baseLine, walls[j]);
                        if (gap < WALL_MERGE_GAP)
                        {
                            group.Add(walls[j]);
                            used.Add(j);
                        }
                    }
                }

                // 合并 group → 取所有端点的最远投影
                if (group.Count == 1)
                {
                    merged.Add(baseLine);
                }
                else
                {
                    double minProj = double.MaxValue, maxProj = double.MinValue;
                    DbPt refPt = baseLine.PtSt;
                    DbPt refDir = baseDir;

                    foreach (DbLine gl in group)
                    {
                        double p1 = ProjectOnAxis(gl.PtSt, refPt, refDir);
                        double p2 = ProjectOnAxis(gl.PtEnd, refPt, refDir);
                        minProj = Math.Min(minProj, Math.Min(p1, p2));
                        maxProj = Math.Max(maxProj, Math.Max(p1, p2));
                    }

                    DbPt mergedSt = new DbPt(refPt.X + refDir.X * minProj, refPt.Y + refDir.Y * minProj, 0);
                    DbPt mergedEd = new DbPt(refPt.X + refDir.X * maxProj, refPt.Y + refDir.Y * maxProj, 0);
                    merged.Add(new DbLine(mergedSt, mergedEd));
                }
            }

            return merged;
        }

        // ================================================================
        //  5. 门窗图形识别 —— 用图形精确定位 + 文字匹配
        // ================================================================
        public class DetectedOpening
        {
            public DbElement TextElement;
            public string MarkText;
            public double Width, Height;
            public bool IsDoor;
            public DbPt OnWallPoint;        // 精确位置（优先图形，否则文字投影）
            public DbLine NearestWall;
        }

        /// <summary>从所有线段中找门窗图形：短线段与墙体垂直相交</summary>
        public static List<DetectedOpening> DetectOpenings(
            List<DbElement> allElements,
            List<DbLine> allRawLines,
            List<DbLine> wallCenterlines,
            double shiftX, double shiftY)
        {
            var results = new List<DetectedOpening>();
            if (wallCenterlines == null || wallCenterlines.Count == 0) return results;

            // ── 先收集短垂直线段（门窗图形特征）──
            var shortSegments = new List<DbLine>();
            foreach (DbLine dl in allRawLines)
            {
                double len = LineLength(dl);
                if (len >= OPENING_MIN_LEN && len <= OPENING_MAX_LEN)
                    shortSegments.Add(dl);
            }

            // ── 遍历文字标签 ──
            foreach (DbElement ele in allElements)
            {
                if (ele.Texts == null || ele.Texts.Count == 0) continue;
                string rawText = ele.Texts[0].TextStr;
                if (string.IsNullOrWhiteSpace(rawText)) continue;

                string normalized = rawText.ToUpper().Replace(" ", "").Replace("-", "")
                    .Replace("（", "(").Replace("）", ")");
                var match = System.Text.RegularExpressions.Regex.Match(normalized, @"([A-Z]+)(\d{4})");
                if (!match.Success) continue;

                string prefix = match.Groups[1].Value;
                string sizeStr = match.Groups[2].Value;
                double width = double.Parse(sizeStr.Substring(0, 2)) * 100.0;
                double height = double.Parse(sizeStr.Substring(2, 2)) * 100.0;

                bool isDoor = prefix.Contains("M") || prefix.Contains("FM") || prefix.Contains("TLM")
                           || (!prefix.Contains("C") && !prefix.Contains("TC") && !prefix.Contains("BYC"));

                DbPt txtCenter = new DbPt(
                    (ele.EleArea.MinX + ele.EleArea.MaxX) / 2.0,
                    (ele.EleArea.MinY + ele.EleArea.MaxY) / 2.0, 0);

                // 找最近墙体
                DbLine nearestWall = null;
                double minDist = OPENING_WALL_DIST;
                foreach (DbLine wl in wallCenterlines)
                {
                    double dist = PointToLineDist(txtCenter, wl.PtSt, wl.PtEnd);
                    if (dist < minDist) { minDist = dist; nearestWall = wl; }
                }
                if (nearestWall == null) continue;

                // ── 在文字附近找门窗图形来精确定位 ──
                DbPt precisePt = FindOpeningGraphics(txtCenter, nearestWall, shortSegments, width);

                if (precisePt == null)
                {
                    // 无图形 → 用文字投影
                    double t = ProjectOnAxis(txtCenter, nearestWall.PtSt, NormalizedDir(nearestWall));
                    double wLen = LineLength(nearestWall);
                    t = Math.Max(0, Math.Min(wLen, t));
                    DbPt dir = NormalizedDir(nearestWall);
                    precisePt = new DbPt(nearestWall.PtSt.X + dir.X * t,
                                          nearestWall.PtSt.Y + dir.Y * t, 0);
                }

                results.Add(new DetectedOpening
                {
                    TextElement = ele, MarkText = match.Value,
                    Width = width, Height = height, IsDoor = isDoor,
                    OnWallPoint = precisePt, NearestWall = nearestWall
                });
            }

            return results;
        }

        /// <summary>在文字附近沿墙搜索门窗图形，返回精确位置</summary>
        private static DbPt FindOpeningGraphics(DbPt txtCenter, DbLine wall,
            List<DbLine> shortSegments, double openingWidth)
        {
            DbPt wallDir = NormalizedDir(wall);
            double wallLen = LineLength(wall);
            double txtProj = ProjectOnAxis(txtCenter, wall.PtSt, wallDir);
            double searchHalf = Math.Max(openingWidth, 1200.0);

            double bestScore = 0;
            DbPt bestPt = null;

            foreach (DbLine seg in shortSegments)
            {
                // 图形线与墙体应接近垂直
                double segAngle = LineAngle(seg);
                double wallAngle = LineAngle(wall);
                double angDiff = Math.Abs(segAngle - wallAngle);
                if (angDiff > 180.0) angDiff = 360.0 - angDiff;
                if (angDiff < 60.0 || angDiff > 120.0) continue; // 非垂直，跳过

                // 图形线中点应靠近墙体
                DbPt segMid = new DbPt((seg.PtSt.X + seg.PtEnd.X) / 2.0,
                                        (seg.PtSt.Y + seg.PtEnd.Y) / 2.0, 0);
                double distToWall = PointToLineDist(segMid, wall.PtSt, wall.PtEnd);
                if (distToWall > 300.0) continue;

                // 在文字搜索范围内
                double segProj = ProjectOnAxis(segMid, wall.PtSt, wallDir);
                if (Math.Abs(segProj - txtProj) > searchHalf) continue;

                // 评分：越靠近文字投影，分数越高
                double score = searchHalf - Math.Abs(segProj - txtProj);
                if (score > bestScore) { bestScore = score; bestPt = segMid; }
            }

            if (bestPt != null)
            {
                // 投影到墙上得到精确位置
                double t = ProjectOnAxis(bestPt, wall.PtSt, wallDir);
                t = Math.Max(0, Math.Min(wallLen, t));
                return new DbPt(wall.PtSt.X + wallDir.X * t, wall.PtSt.Y + wallDir.Y * t, 0);
            }
            return null;
        }

        // ================================================================
        //  6. 内外墙判断 —— 垂线扫描法
        // ================================================================
        public static HashSet<int> ClassifyExteriorWalls(List<DbLine> wallLines)
        {
            var exteriorIndices = new HashSet<int>();
            if (wallLines == null || wallLines.Count < 3) return exteriorIndices;

            // 构建端点邻接表
            var endpointConnections = new Dictionary<int, List<int>>();
            for (int i = 0; i < wallLines.Count; i++)
            {
                endpointConnections[i] = new List<int>();
                DbPt stI = wallLines[i].PtSt;
                DbPt edI = wallLines[i].PtEnd;

                for (int j = 0; j < wallLines.Count; j++)
                {
                    if (i == j) continue;
                    double dSS = GMath.Distance2D(stI, wallLines[j].PtSt);
                    double dSE = GMath.Distance2D(stI, wallLines[j].PtEnd);
                    double dES = GMath.Distance2D(edI, wallLines[j].PtSt);
                    double dEE = GMath.Distance2D(edI, wallLines[j].PtEnd);
                    double minD = Math.Min(Math.Min(dSS, dSE), Math.Min(dES, dEE));
                    if (minD < 300.0) endpointConnections[i].Add(j);
                }
            }

            // 垂线扫描：每隔 1m 向两侧发垂线，看是否碰到其他墙
            for (int i = 0; i < wallLines.Count; i++)
            {
                DbLine wl = wallLines[i];
                DbPt dir = NormalizedDir(wl);
                DbPt normal = new DbPt(-dir.Y, dir.X, 0); // 法向量
                double len = LineLength(wl);

                int exposedCount = 0;
                int totalSamples = 0;
                double step = 1000.0; // 每1米采样
                for (double d = step; d < len - step; d += step)
                {
                    totalSamples++;
                    // 向两侧发垂线
                    DbPt samplePt = new DbPt(wl.PtSt.X + dir.X * d, wl.PtSt.Y + dir.Y * d, 0);

                    bool hitLeft = false, hitRight = false;
                    for (int j = 0; j < wallLines.Count; j++)
                    {
                        if (i == j) continue;
                        // +法向侧
                        if (!hitLeft && RayHitsWall(samplePt, normal, wallLines[j], 3000.0))
                            hitLeft = true;
                        // -法向侧
                        DbPt negNormal = new DbPt(-normal.X, -normal.Y, 0);
                        if (!hitRight && RayHitsWall(samplePt, negNormal, wallLines[j], 3000.0))
                            hitRight = true;

                        if (hitLeft && hitRight) break;
                    }

                    if (!hitLeft || !hitRight) exposedCount++;
                    if (totalSamples >= 4) break; // 采样4个点足够
                }

                // 端点暴露也是外墙特征
                int connectedEndpoints = endpointConnections[i].Count;
                if (connectedEndpoints < 2) exposedCount++;

                // >50% 采样点一侧无遮挡 → 外墙
                if (totalSamples > 0 && (double)exposedCount / totalSamples > 0.4)
                    exteriorIndices.Add(i);
            }

            return exteriorIndices;
        }

        private static bool RayHitsWall(DbPt origin, DbPt direction, DbLine wall, double maxDist)
        {
            double dx = wall.PtEnd.X - wall.PtSt.X;
            double dy = wall.PtEnd.Y - wall.PtSt.Y;
            double det = -direction.X * dy + direction.Y * dx;
            if (Math.Abs(det) < 0.0001) return false; // 平行

            double t = (-(wall.PtSt.X - origin.X) * dy + (wall.PtSt.Y - origin.Y) * dx) / det;
            if (t < 1.0 || t > maxDist) return false; // 射线命中的距离范围

            double u = (direction.X * (wall.PtSt.Y - origin.Y) - direction.Y * (wall.PtSt.X - origin.X)) / det;
            return u >= 0.0 && u <= 1.0;
        }

        // ================================================================
        //  6. 从轴网线段生成 MyDemoAxis
        // ================================================================
        public static List<DbElement> GenerateAxesFromLines(List<DbLine> axisLines)
        {
            var result = new List<DbElement>();
            if (axisLines == null || axisLines.Count == 0) return result;

            // 分为水平和竖直
            var hLines = new List<DbLine>();
            var vLines = new List<DbLine>();

            foreach (DbLine dl in axisLines)
            {
                double dx = Math.Abs(dl.PtEnd.X - dl.PtSt.X);
                double dy = Math.Abs(dl.PtEnd.Y - dl.PtSt.Y);
                if (dx > dy) hLines.Add(dl);
                else vLines.Add(dl);
            }

            hLines = hLines.OrderBy(l => (l.PtSt.Y + l.PtEnd.Y) / 2.0).ToList();
            vLines = vLines.OrderBy(l => (l.PtSt.X + l.PtEnd.X) / 2.0).ToList();

            int vi = 1;
            foreach (DbLine vl in vLines)
            {
                MyDemoAxis ax = new MyDemoAxis(vl.PtSt, vl.PtEnd, vi.ToString());
                ax.Activate();
                result.Add(ax);
                vi++;
            }

            string[] letters = { "A","B","C","D","E","F","G","H","J","K","L","M","N",
                                 "P","Q","R","S","T","U","V","W","X","Y","AA","BB","CC",
                                 "DD","EE","FF","GG" };
            int hi = 0;
            foreach (DbLine hl in hLines)
            {
                string label = hi < letters.Length ? letters[hi] : "H" + hi;
                MyDemoAxis ax = new MyDemoAxis(hl.PtSt, hl.PtEnd, label);
                ax.Activate();
                result.Add(ax);
                hi++;
            }

            return result;
        }

        // ================================================================
        //  几何工具函数
        // ================================================================
        public static double LineLength(DbLine line)
        {
            double dx = line.PtEnd.X - line.PtSt.X;
            double dy = line.PtEnd.Y - line.PtSt.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public static double LineAngle(DbLine line)
        {
            double dx = line.PtEnd.X - line.PtSt.X;
            double dy = line.PtEnd.Y - line.PtSt.Y;
            double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            if (angle < 0) angle += 360.0;
            return angle;
        }

        public static DbPt NormalizedDir(DbLine line)
        {
            double len = LineLength(line);
            if (len < 1.0) return new DbPt(1, 0, 0);
            return new DbPt(
                (line.PtEnd.X - line.PtSt.X) / len,
                (line.PtEnd.Y - line.PtSt.Y) / len, 0);
        }

        /// <summary>两线段之间的垂直距离（取四条端点到对方线的距离的平均）</summary>
        public static double PerpendicularDistance(DbLine a, DbLine b)
        {
            double d1 = PointToLineDist(a.PtSt, b.PtSt, b.PtEnd);
            double d2 = PointToLineDist(a.PtEnd, b.PtSt, b.PtEnd);
            double d3 = PointToLineDist(b.PtSt, a.PtSt, a.PtEnd);
            double d4 = PointToLineDist(b.PtEnd, a.PtSt, a.PtEnd);
            return (d1 + d2 + d3 + d4) / 4.0;
        }

        /// <summary>两线段沿方向向量的投影重叠长度</summary>
        public static double ProjectionOverlap(DbLine a, DbLine b)
        {
            DbPt dir = NormalizedDir(a); // 以 a 的方向为基准

            double a1 = ProjectOnAxis(a.PtSt, a.PtSt, dir);
            double a2 = ProjectOnAxis(a.PtEnd, a.PtSt, dir);
            double b1 = ProjectOnAxis(b.PtSt, a.PtSt, dir);
            double b2 = ProjectOnAxis(b.PtEnd, a.PtSt, dir);

            if (a1 > a2) { double t = a1; a1 = a2; a2 = t; }
            if (b1 > b2) { double t = b1; b1 = b2; b2 = t; }

            double overlap = Math.Min(a2, b2) - Math.Max(a1, b1);
            return Math.Max(0, overlap);
        }

        public static double ProjectOnAxis(DbPt pt, DbPt origin, DbPt dir)
        {
            return (pt.X - origin.X) * dir.X + (pt.Y - origin.Y) * dir.Y;
        }

        public static double PointToLineDist(DbPt pt, DbPt lineSt, DbPt lineEnd)
        {
            double A = pt.X - lineSt.X;
            double B = pt.Y - lineSt.Y;
            double C = lineEnd.X - lineSt.X;
            double D = lineEnd.Y - lineSt.Y;
            double lenSq = C * C + D * D;
            if (lenSq < 1.0)
                return Math.Sqrt(A * A + B * B);

            double param = Math.Max(0, Math.Min(1, (A * C + B * D) / lenSq));
            double xx = lineSt.X + param * C;
            double yy = lineSt.Y + param * D;
            return Math.Sqrt((pt.X - xx) * (pt.X - xx) + (pt.Y - yy) * (pt.Y - yy));
        }

        /// <summary>两共线线段之间的最近端点距离</summary>
        public static double SegmentGap(DbLine a, DbLine b)
        {
            double d1 = Math.Sqrt((a.PtSt.X - b.PtSt.X) * (a.PtSt.X - b.PtSt.X) + (a.PtSt.Y - b.PtSt.Y) * (a.PtSt.Y - b.PtSt.Y));
            double d2 = Math.Sqrt((a.PtSt.X - b.PtEnd.X) * (a.PtSt.X - b.PtEnd.X) + (a.PtSt.Y - b.PtEnd.Y) * (a.PtSt.Y - b.PtEnd.Y));
            double d3 = Math.Sqrt((a.PtEnd.X - b.PtSt.X) * (a.PtEnd.X - b.PtSt.X) + (a.PtEnd.Y - b.PtSt.Y) * (a.PtEnd.Y - b.PtSt.Y));
            double d4 = Math.Sqrt((a.PtEnd.X - b.PtEnd.X) * (a.PtEnd.X - b.PtEnd.X) + (a.PtEnd.Y - b.PtEnd.Y) * (a.PtEnd.Y - b.PtEnd.Y));
            return Math.Min(Math.Min(d1, d2), Math.Min(d3, d4));
        }
    }
}
