using EBAPI.Core;
using EBAPI.Elements;
using EBAPI.Enums;
using EBCore;
using GuiDB;
using GuiFunction;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "02-04. 建筑骨架一体化生成")]
    public class Cmd_02_04_BuildingSkeleton : IExternalCommand
    {
        private const double MAX_DIST_TO_AXIS = 1500.0;
        private const double WALL_THICKNESS = 200.0;
        private const double LAP_DEPTH = 150.0;
        private const double SEARCH_RADIUS = 3000.0;
        private const string AXIS_LAYER_NAME = "S-AXIS";

        private class HNode { public DbPt Pt; public List<HEdge> Edges = new List<HEdge>(); }
        private class HEdge { public HNode From, To; public EbWallPanel Wall; public double Angle; public HEdge Twin; }

        // ================================================================
        //  主入口：统一 UI → 一次拾点 → 内存接力三步生成
        // ================================================================
        public Result Execute(ExternalCommandData commandData)
        {
            UserInterface ui = commandData.UI;
            Document doc = commandData.Document;

            // —— 解析当前操作的楼层视图 ——
            View targetFloorView = null;
            if (doc.ActiveView2D != null && doc.ActiveView2D.VSort == ViewSort.FloorView)
                targetFloorView = doc.ActiveView2D;
            if (targetFloorView == null)
            {
                ui.WriteCmdLine("请转到楼层平面视图使用此功能。", null, null, true);
                return Result.Cancelled;
            }

            // —— 读取楼层标高 ——
            double floorBotElev, floorTopElev;
            try
            {
                floorBotElev = targetFloorView.BotLevel;
                floorTopElev = targetFloorView.TopLevel;
                if (double.IsNaN(floorBotElev) || double.IsInfinity(floorBotElev) ||
                    double.IsNaN(floorTopElev) || double.IsInfinity(floorTopElev) || floorTopElev <= floorBotElev)
                    throw new InvalidOperationException("楼层上下标高应为有效数值，且上标高高于下标高。");
            }
            catch (Exception ex)
            {
                ui.WriteCmdLine("请先核定当前楼层标高：" + ex.Message, null, null, true);
                return Result.Cancelled;
            }

            // —— 判断是否为首层 ——
            double lowestElev = double.MaxValue;
            var allFloors = doc.GetViews(ViewFilter.FloorView);
            if (allFloors != null)
            {
                foreach (var fv in allFloors)
                {
                    try { View v = doc.GetViewByUniqueId(fv.UniqueId); if (v != null && v.BotLevel < lowestElev) lowestElev = v.BotLevel; }
                    catch { }
                }
            }
            if (lowestElev == double.MaxValue) lowestElev = floorBotElev;
            bool isGroundFloor = Math.Abs(floorBotElev - lowestElev) < 500.0;

            // —— 上层模式：跳过轴网提取，直接进入墙线/门窗提取 ——
            PlugIn_BuildingSkeleton.UpperFloorMode = !isGroundFloor;

            // —— 打开统一 UI ——
            PlugIn_BuildingSkeleton.ConvertedAxisLines.Clear();
            PlugIn_BuildingSkeleton.ConvertedWallLines.Clear();
            PlugIn_BuildingSkeleton.ExtractedTexts.Clear();
            PlugIn_BuildingSkeleton.ExtractedDoorGraphics.Clear();
            PlugIn_BuildingSkeleton.ExtractedWindowGraphics.Clear();
            PlugIn_BuildingSkeleton.PtBase = new DbPt(0, 0);
            PlugIn_BuildingSkeleton.UserSillHeight = 900.0;
            PlugIn_BuildingSkeleton.IfCanceled = true;

            ui.RunInMainThread(() =>
            {
                try { var dlg = new PlugIn_BuildingSkeleton(commandData); ui.ShowWindow(dlg, true); }
                catch (Exception ex) { ui.WriteCmdLine($"窗口打开失败: {ex.Message}", null, null, true); }
            });

            // 恢复标志
            PlugIn_BuildingSkeleton.UpperFloorMode = false;

            if (PlugIn_BuildingSkeleton.IfCanceled) { ui.WriteCmdLine("已取消，退出。", null, null, false); return Result.Succeeded; }

            // —— 从 UI 内存中提取数据 ——
            List<DbLine> wallLineData = new List<DbLine>(PlugIn_BuildingSkeleton.ConvertedWallLines);
            List<DbElement> textData = new List<DbElement>(PlugIn_BuildingSkeleton.ExtractedTexts);
            List<DbElement> doorGfxData = new List<DbElement>(PlugIn_BuildingSkeleton.ExtractedDoorGraphics);
            List<DbElement> winGfxData = new List<DbElement>(PlugIn_BuildingSkeleton.ExtractedWindowGraphics);
            double sillHeight = PlugIn_BuildingSkeleton.UserSillHeight;

            // —— 只拾取一次点，计算全局偏移 ——
            ui.WriteCmdLine("请拾取轴网交点作为放置基准：", null, null, false);
            DbPt insertPt = ui.PickPoint("拾取轴网交点：", out string _);
            if (insertPt == null) return Result.Cancelled;

            DbPt uiBase = PlugIn_BuildingSkeleton.PtBase;
            double shiftX = insertPt.X - uiBase.X;
            double shiftY = insertPt.Y - uiBase.Y;

            // ================================================================
            //  事务安全：try-catch-finally 防止死锁
            // ================================================================
            using (new Transaction("建筑骨架一体化生成"))
            {
                try
                {
                    TransManager.TransClose = true;

                    // Step 1: 轴网 —— 首层提取+DWG生成，上层读取已有轴网
                    List<MyDemoAxis> generatedAxes;
                    if (isGroundFloor)
                    {
                        List<MyDemoAxis> axisData = new List<MyDemoAxis>();
                        foreach (DbElement e in PlugIn_BuildingSkeleton.ConvertedAxisLines)
                            if (e is MyDemoAxis ax) axisData.Add(ax);
                        generatedAxes = GenerateAxes(doc, ui, axisData, shiftX, shiftY, allFloors);
                    }
                    else
                    {
                        // 上层：读取当前视图已有轴网
                        generatedAxes = new List<MyDemoAxis>();
                        foreach (DbElement ele in doc.GetElements(targetFloorView))
                            if (ele is MyDemoAxis ax && ax.ConPts != null && ax.ConPts.Count >= 2)
                                generatedAxes.Add(ax);
                    }

                    // Step 2: 墙板生成（首层照旧；上层对齐已有轴网交点）
                    List<EbWallPanel> generatedWalls = null;
                    if (wallLineData.Count > 0 && generatedAxes.Count > 0)
                    {
                        generatedWalls = GenerateWallPanels(
                            doc, ui, targetFloorView,
                            wallLineData, generatedAxes,
                            shiftX, shiftY,
                            floorBotElev, floorTopElev, isGroundFloor);
                    }

                    // Step 3: 门窗生成 → 接收 generatedWalls（内存接力）
                    if (textData.Count > 0 && generatedWalls != null && generatedWalls.Count > 0)
                    {
                        GenerateOpenings(
                            doc, ui, targetFloorView,
                            generatedWalls,
                            textData, doorGfxData, winGfxData,
                            shiftX, shiftY,
                            floorBotElev, sillHeight);
                    }

                    ui.RedrawAllViews();
                    int wc = generatedWalls?.Count ?? 0;
                    string msg = isGroundFloor
                        ? $"完成！轴网 {generatedAxes.Count} 根，墙板 {wc} 块，门窗已处理。"
                        : $"完成！复用已有轴网 {generatedAxes.Count} 根，墙板 {wc} 块，门窗已处理。";
                    ui.WriteCmdLine(msg, null, null, false);
                }
                catch (Exception ex)
                {
                    ui.WriteCmdLine($"一体化生成报错: {ex.Message}", null, null, true);
                }
                finally
                {
                    TransManager.TransClose = false;
                }
            }
            return Result.Succeeded;
        }

        // ================================================================
        //  Step 1: 轴网生成（内存接力：返回 generatedAxes）
        // ================================================================
        private List<MyDemoAxis> GenerateAxes(
            Document doc, UserInterface ui,
            List<MyDemoAxis> axisLines, double shiftX, double shiftY,
            List<ViewElement> allFloors)
        {
            int axisLayerId = GetOrCreateAxisLayer(doc);
            List<MyDemoAxis> generated = new List<MyDemoAxis>();

            if (allFloors == null || allFloors.Count == 0)
            {
                foreach (MyDemoAxis ax in axisLines)
                {
                    MyDemoAxis copy = (MyDemoAxis)ax.EleCopy(true);
                    copy.EleMove(shiftX, shiftY);
                    copy.LayerId = axisLayerId;
                    generated.Add(copy);
                }
                doc.AddElements(generated.Cast<DbElement>().ToList());
            }
            else
            {
                bool isFirstBatch = true;
                foreach (var fv in allFloors)
                {
                    View targetView = doc.GetViewByUniqueId(fv.UniqueId);
                    if (targetView == null) continue;
                    List<DbElement> batch = new List<DbElement>();
                    foreach (MyDemoAxis ax in axisLines)
                    {
                        MyDemoAxis copy = (MyDemoAxis)ax.EleCopy(true);
                        copy.EleMove(shiftX, shiftY);
                        copy.LayerId = axisLayerId;
                        batch.Add(copy);
                        if (isFirstBatch) generated.Add(copy);
                    }
                    doc.AddElements(batch, targetView);
                    isFirstBatch = false;
                }
            }
            return generated;
        }

        private int GetOrCreateAxisLayer(Document doc)
        {
            int id = doc.GetLayer(AXIS_LAYER_NAME).LayerId;
            if (id == 0)
            {
                Layer layer = new Layer(AXIS_LAYER_NAME, 7, 0, 0, LayerType.CurProject);
                id = doc.AddLayer(layer);
            }
            return id;
        }

        // ================================================================
        //  Step 2: 墙板生成（内存接力：接收 generatedAxes，返回 generatedWalls）
        // ================================================================
        private List<EbWallPanel> GenerateWallPanels(
            Document doc, UserInterface ui, View targetFloorView,
            List<DbLine> cadLinesTemp, List<MyDemoAxis> generatedAxes,
            double shiftX, double shiftY,
            double floorBotElev, double floorTopElev, bool isGroundFloor)
        {
            // 提取轴网线段（从内存中的 generatedAxes 提取，绝不扫视图）
            List<DbLine> rawAxisLines = new List<DbLine>();
            foreach (MyDemoAxis ax in generatedAxes)
            {
                if (ax.ConPts.Count >= 2)
                    rawAxisLines.Add(new DbLine(
                        new DbPt(ax.ConPts[0].X, ax.ConPts[0].Y),
                        new DbPt(ax.ConPts[1].X, ax.ConPts[1].Y)));
            }
            if (rawAxisLines.Count == 0) return null;

            // 计算轴网交点
            List<DbPt> axisNodes = new List<DbPt>();
            for (int i = 0; i < rawAxisLines.Count; i++)
                for (int j = i + 1; j < rawAxisLines.Count; j++)
                {
                    DbPt inter = GetIntersection(rawAxisLines[i].PtSt, rawAxisLines[i].PtEnd,
                                                   rawAxisLines[j].PtSt, rawAxisLines[j].PtEnd);
                    if (inter != null) axisNodes.Add(inter);
                }

            // 平移 CAD 墙线
            List<DbLine> cadLines = new List<DbLine>();
            foreach (var line in cadLinesTemp)
                cadLines.Add(new DbLine(
                    new DbPt(line.PtSt.X + shiftX, line.PtSt.Y + shiftY),
                    new DbPt(line.PtEnd.X + shiftX, line.PtEnd.Y + shiftY)));

            // 沿轴网投影生成墙板
            List<EbWallPanel> rawPanels = new List<EbWallPanel>();
            foreach (var axisLine in rawAxisLines)
            {
                DbPt p1 = axisLine.PtSt, p2 = axisLine.PtEnd;
                double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
                double axisLen = Math.Sqrt(dx * dx + dy * dy);
                if (axisLen < 1.0) continue;
                DbPt dir = new DbPt(dx / axisLen, dy / axisLen, 0);

                List<Tuple<double, double>> projectedSegments = new List<Tuple<double, double>>();
                foreach (var line in cadLines)
                {
                    if (PointToLineDistance(line.PtSt, p1, p2) > MAX_DIST_TO_AXIS) continue;
                    double proj1 = ProjectPoint(line.PtSt, p1, dir);
                    double proj2 = ProjectPoint(line.PtEnd, p1, dir);
                    projectedSegments.Add(new Tuple<double, double>(
                        Math.Min(proj1, proj2), Math.Max(proj1, proj2)));
                }
                if (projectedSegments.Count == 0) continue;
                projectedSegments = projectedSegments.OrderBy(s => s.Item1).ToList();

                List<Tuple<double, double>> mergedSegments = new List<Tuple<double, double>>();
                var cur = projectedSegments[0];
                for (int i = 1; i < projectedSegments.Count; i++)
                {
                    if (projectedSegments[i].Item1 <= cur.Item2 + 5000.0)
                        cur = new Tuple<double, double>(cur.Item1, Math.Max(cur.Item2, projectedSegments[i].Item2));
                    else { mergedSegments.Add(cur); cur = projectedSegments[i]; }
                }
                mergedSegments.Add(cur);

                List<Tuple<double, double>> splitSegments = new List<Tuple<double, double>>();
                foreach (var seg in mergedSegments)
                {
                    List<double> breaks = new List<double> { seg.Item1, seg.Item2 };
                    foreach (var node in axisNodes)
                    {
                        if (PointToLineDistance(node, p1, p2) < 1.0)
                        {
                            double nodeProj = ProjectPoint(node, p1, dir);
                            if (nodeProj > seg.Item1 + 1.0 && nodeProj < seg.Item2 - 1.0)
                                breaks.Add(nodeProj);
                        }
                    }
                    breaks = breaks.Distinct().ToList(); breaks.Sort();
                    for (int i = 0; i < breaks.Count - 1; i++)
                        splitSegments.Add(new Tuple<double, double>(breaks[i], breaks[i + 1]));
                }

                foreach (var seg in splitSegments)
                {
                    if (seg.Item2 - seg.Item1 < 10.0) continue;
                    DbPt stPt = new DbPt(p1.X + dir.X * seg.Item1, p1.Y + dir.Y * seg.Item1, floorBotElev);
                    DbPt endPt = new DbPt(p1.X + dir.X * seg.Item2, p1.Y + dir.Y * seg.Item2, floorBotElev);

                    EbWallPanel panel = new EbWallPanel(stPt, endPt, floorBotElev, floorTopElev, false)
                    {
                        Thickness = WALL_THICKNESS, IsPrefab = true,
                        MaterialStrength = ConcreteStrength.C40,
                        WallCategory = WallCategoryType.剪力墙, SeismicGrade = 3,
                        LapDepth = LAP_DEPTH,
                        HasRabbet = true, RabbetTopWidth = 50, RabbetBottomWidth = 30, RabbetDepth = 30,
                        HasBottomRabbet = !isGroundFloor,
                        BottomRabbetTopWidth = 50, BottomRabbetBottomWidth = 30, BottomRabbetDepth = 30
                    };
                    rawPanels.Add(panel);
                }
            }
            if (rawPanels.Count == 0) return null;

            // 端点吸附（并查集）：300mm 内的墙板端点归组取平均，保证图连通
            {
                int n = rawPanels.Count;
                var pts = new DbPt[n * 2]; // [i*2]=start, [i*2+1]=end
                for (int i = 0; i < n; i++) { pts[i * 2] = rawPanels[i].ConPts[0]; pts[i * 2 + 1] = rawPanels[i].ConPts[1]; }

                var parent = new int[n * 2];
                for (int i = 0; i < parent.Length; i++) parent[i] = i;
                int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }

                for (int i = 0; i < n * 2; i++)
                    for (int j = i + 1; j < n * 2; j++)
                        if (GMath.Distance2D(pts[i], pts[j]) < 300.0)
                            { int ri = Find(i), rj = Find(j); if (ri != rj) parent[rj] = ri; }

                var groups = new Dictionary<int, List<int>>();
                for (int i = 0; i < n * 2; i++) { int r = Find(i); if (!groups.ContainsKey(r)) groups[r] = new List<int>(); groups[r].Add(i); }

                foreach (var g in groups.Values)
                {
                    if (g.Count < 2) continue;
                    double ax = 0, ay = 0;
                    foreach (int idx in g) { ax += pts[idx].X; ay += pts[idx].Y; }
                    DbPt snap = new DbPt(ax / g.Count, ay / g.Count, pts[0].Z);
                    foreach (int idx in g) { int wi = idx / 2; if (idx % 2 == 0) rawPanels[wi].ConPts[0] = snap; else rawPanels[wi].ConPts[1] = snap; }
                }

                foreach (var w in rawPanels) { w.ConPts[2] = GMath.GetMidPt(w.ConPts[0], w.ConPts[1]); w.ConPts[2].PtType = 3; }
            }

            // —— 图论：半企口 + 榫槽方向 ——
            List<HNode> nodes = new List<HNode>();
            HNode GetOrAddNode(DbPt p)
            {
                foreach (var n in nodes) if (GMath.Distance2D(n.Pt, p) < 10.0) return n;
                var nd = new HNode { Pt = p }; nodes.Add(nd); return nd;
            }
            List<HEdge> allEdges = new List<HEdge>();
            foreach (EbWallPanel wall in rawPanels)
            {
                HNode n1 = GetOrAddNode(wall.ConPts[0]), n2 = GetOrAddNode(wall.ConPts[1]);
                HEdge e1 = new HEdge { From = n1, To = n2, Wall = wall };
                HEdge e2 = new HEdge { From = n2, To = n1, Wall = wall };
                e1.Twin = e2; e2.Twin = e1;
                e1.Angle = Math.Atan2(n2.Pt.Y - n1.Pt.Y, n2.Pt.X - n1.Pt.X);
                e2.Angle = Math.Atan2(n1.Pt.Y - n2.Pt.Y, n1.Pt.X - n2.Pt.X);
                n1.Edges.Add(e1); n2.Edges.Add(e2);
                allEdges.Add(e1); allEdges.Add(e2);
            }
            foreach (var n in nodes) n.Edges.Sort((a, b) => a.Angle.CompareTo(b.Angle));

            List<List<HNode>> components = new List<List<HNode>>();
            HashSet<HNode> visitedN = new HashSet<HNode>();
            foreach (var n in nodes)
            {
                if (!visitedN.Contains(n))
                {
                    var comp = new List<HNode>();
                    var q = new Queue<HNode>(); q.Enqueue(n); visitedN.Add(n);
                    while (q.Count > 0) { var c = q.Dequeue(); comp.Add(c); foreach (var e in c.Edges) if (!visitedN.Contains(e.To)) { visitedN.Add(e.To); q.Enqueue(e.To); } }
                    components.Add(comp);
                }
            }
            // 诊断：连通分量数
            ui.WriteCmdLine($"[图论诊断] 节点{ nodes.Count}个 连通分量{ components.Count}个 墙板{ rawPanels.Count}块", null, null, false);
            for (int ci = 0; ci < Math.Min(components.Count, 5); ci++)
                ui.WriteCmdLine($"  分量{ci}: {components[ci].Count}节点, 代表位置({components[ci][0].Pt.X:F0},{components[ci][0].Pt.Y:F0})", null, null, false);

            Dictionary<EbWallPanel, int> visitCount = new Dictionary<EbWallPanel, int>();
            foreach (var comp in components)
            {
                HNode startNode = comp.OrderBy(nn => nn.Pt.X).ThenBy(nn => nn.Pt.Y).First();
                HEdge startEdge = startNode.Edges.First(), curr = startEdge;
                HashSet<HEdge> localVisited = new HashSet<HEdge>();
                do
                {
                    if (!localVisited.Add(curr)) break;
                    if (!visitCount.ContainsKey(curr.Wall)) visitCount[curr.Wall] = 0;
                    visitCount[curr.Wall]++;
                    bool sameDir = (Math.Abs(curr.From.Pt.X - curr.Wall.ConPts[0].X) < 1.0 && Math.Abs(curr.From.Pt.Y - curr.Wall.ConPts[0].Y) < 1.0);
                    curr.Wall.NotchSide = sameDir ? NotchSideType.左侧 : NotchSideType.右侧; // 逆时针遍历→建筑内部在右侧→sameDir时企口在左
                    HNode nextNode = curr.To;
                    int twinIdx = nextNode.Edges.IndexOf(curr.Twin);
                    int nextIdx = (twinIdx + 1) % nextNode.Edges.Count;  // 逆时针=外轮廓
                    curr = nextNode.Edges[nextIdx];
                } while (curr != startEdge);
            }
            foreach (EbWallPanel wall in rawPanels)
            {
                if (visitCount.ContainsKey(wall)) { wall.TopBaseElev = floorTopElev; wall.HasNotch = true; wall.HasRabbet = true; wall.HasBottomRabbet = !isGroundFloor; }
                else { wall.TopBaseElev = floorTopElev - LAP_DEPTH; wall.HasNotch = false; wall.HasRabbet = false; wall.HasBottomRabbet = false; }
            }
            int extW = visitCount.Count;
            int intW = rawPanels.Count - extW;
            ui.WriteCmdLine($"[内外墙] 外墙{extW}块 内墙{intW}块 (遍历了{components.Count}个分量的外边界)", null, null, false);

            List<EbWallPanel> validPanels = new List<EbWallPanel>();
            foreach (EbWallPanel wall in rawPanels) if (wall.WallLength >= 300.0) validPanels.Add(wall);

            // —— 内退让防重叠 ——
            foreach (EbWallPanel wall in validPanels)
            {
                DbPt p0 = wall.ConPts[0], p1 = wall.ConPts[1];
                double dx = p1.X - p0.X, dy = p1.Y - p0.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1.0) continue;
                DbPt dir = new DbPt(dx / len, dy / len, 0);
                bool extP0 = false, extP1 = false;
                foreach (EbWallPanel other in validPanels)
                {
                    if (other == wall) continue;
                    if (PointToLineDistance(p0, other.ConPts[0], other.ConPts[1]) < 1.0) extP0 = true;
                    if (PointToLineDistance(p1, other.ConPts[0], other.ConPts[1]) < 1.0) extP1 = true;
                }
                // 端点有邻墙相交时，向外延伸半墙厚，确保包角完整无缺口
                if (extP0) wall.ConPts[0] = new DbPt(p0.X - dir.X * (WALL_THICKNESS / 2.0), p0.Y - dir.Y * (WALL_THICKNESS / 2.0), p0.Z);
                if (extP1) wall.ConPts[1] = new DbPt(p1.X + dir.X * (WALL_THICKNESS / 2.0), p1.Y + dir.Y * (WALL_THICKNESS / 2.0), p1.Z);
                wall.ConPts[2] = GMath.GetMidPt(wall.ConPts[0], wall.ConPts[1]);
                wall.ConPts[2].PtType = 3;
            }

            // 写入文档
            if (validPanels.Count > 0)
            {
                doc.AddElements(validPanels.Cast<DbElement>().ToList(), targetFloorView);
                // 分两步避免 EleCut 内部枚举 doc.GetElements 时集合被修改
                for (int i = 0; i < validPanels.Count; i++)
                {
                    try { validPanels[i].Activate(); } catch { }
                }
                for (int i = 0; i < validPanels.Count; i++)
                {
                    try { validPanels[i].ElePreCut(); } catch { }
                }
                for (int i = 0; i < validPanels.Count; i++)
                {
                    try { validPanels[i].CalSolid(); } catch { }
                }
                for (int i = 0; i < validPanels.Count; i++)
                {
                    try { validPanels[i].EleCut(); } catch { }
                }
            }
            return validPanels;
        }

        // ================================================================
        //  Step 3: 门窗生成（内存接力：接收 generatedWalls）
        // ================================================================
        private void GenerateOpenings(
            Document doc, UserInterface ui, View targetFloorView,
            List<EbWallPanel> existingWalls,
            List<DbElement> texts, List<DbElement> doorGraphics, List<DbElement> windowGraphics,
            double shiftX, double shiftY,
            double floorBotElev, double sillHeight)
        {
            int holeCount = 0;
            List<DbElement> finalHoles = new List<DbElement>();

            foreach (DbElement txtEle in texts)
            {
                string markStr = txtEle.Texts[0].TextStr.ToUpper().Replace(" ", "").Replace("-", "");
                var match = System.Text.RegularExpressions.Regex.Match(markStr, @"([A-Z]+)(\d{4})");
                if (!match.Success) continue;

                string sizeStr = match.Groups[2].Value;
                double width = double.Parse(sizeStr.Substring(0, 2)) * 100.0;
                double height = double.Parse(sizeStr.Substring(2, 2)) * 100.0;

                DbPt txtPt = new DbPt(
                    (txtEle.EleArea.MinX + txtEle.EleArea.MaxX) / 2.0 + shiftX,
                    (txtEle.EleArea.MinY + txtEle.EleArea.MaxY) / 2.0 + shiftY, floorBotElev);

                // 判断门/窗
                double minDoorDist = double.MaxValue;
                foreach (var dg in doorGraphics)
                {
                    double cX = (dg.EleArea.MinX + dg.EleArea.MaxX) / 2.0 + shiftX;
                    double cY = (dg.EleArea.MinY + dg.EleArea.MaxY) / 2.0 + shiftY;
                    double d = Math.Sqrt(((cX - txtPt.X) * (cX - txtPt.X)) + ((cY - txtPt.Y) * (cY - txtPt.Y)));
                    if (d < minDoorDist) minDoorDist = d;
                }
                double minWinDist = double.MaxValue;
                foreach (var wg in windowGraphics)
                {
                    double cX = (wg.EleArea.MinX + wg.EleArea.MaxX) / 2.0 + shiftX;
                    double cY = (wg.EleArea.MinY + wg.EleArea.MaxY) / 2.0 + shiftY;
                    double d = Math.Sqrt(((cX - txtPt.X) * (cX - txtPt.X)) + ((cY - txtPt.Y) * (cY - txtPt.Y)));
                    if (d < minWinDist) minWinDist = d;
                }
                bool isDoor = true;
                if (minDoorDist < minWinDist && minDoorDist < SEARCH_RADIUS) isDoor = true;
                else if (minWinDist < minDoorDist && minWinDist < SEARCH_RADIUS) isDoor = false;
                else if (markStr.Contains("C") || markStr.Contains("M")) isDoor = markStr.Contains("M");

                // 找最近墙板（从内存列表找，不扫视图）
                EbWallPanel closestWall = null;
                double minWallDist = SEARCH_RADIUS;
                DbPt projCenter = null, wallDir = null;
                double wallThick = 200.0;

                foreach (EbWallPanel wall in existingWalls)
                {
                    DbPt wSt = wall.ConPts[0], wEd = wall.ConPts[1];
                    double dx = wEd.X - wSt.X, dy = wEd.Y - wSt.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 1.0) continue;
                    double dist = PointToLineDistance(txtPt, wSt, wEd);
                    if (dist < minWallDist)
                    {
                        minWallDist = dist; closestWall = wall;
                        wallDir = new DbPt(dx / len, dy / len, 0);
                        wallThick = wall.Thickness;
                        double t = ((txtPt.X - wSt.X) * dx + (txtPt.Y - wSt.Y) * dy) / (len * len);
                        projCenter = new DbPt(wSt.X + t * dx, wSt.Y + t * dy, floorBotElev);
                    }
                }

                if (closestWall != null && projCenter != null && wallDir != null)
                {
                    DbPt opSt = new DbPt(projCenter.X - wallDir.X * (width / 2.0), projCenter.Y - wallDir.Y * (width / 2.0), floorBotElev);
                    DbPt opEd = new DbPt(projCenter.X + wallDir.X * (width / 2.0), projCenter.Y + wallDir.Y * (width / 2.0), floorBotElev);

                    EbWallHole hole = new EbWallHole(opSt, opEd, floorBotElev)
                    {
                        IsDoor = isDoor, OpeningWidth = width, OpeningHeight = height,
                        SillHeight = isDoor ? 0.0 : sillHeight, WallThickness = wallThick
                    };
                    hole.Activate(); hole.CalSolid();
                    finalHoles.Add(hole); holeCount++;
                }
            }

            if (finalHoles.Count > 0)
            {
                doc.AddElements(finalHoles, targetFloorView);

                // Copy-Replace：确保洞口与墙板的关联关系被正确注册到文档，保存后可恢复
                List<DbElement> regeneratedWalls = new List<DbElement>();
                List<DbElement> oldWallsToRemove = new List<DbElement>();

                foreach (EbWallPanel wall in existingWalls)
                {
                    EbWallPanel newWall = (EbWallPanel)wall.EleCopy(false);
                    regeneratedWalls.Add(newWall);
                    oldWallsToRemove.Add(wall);
                }

                // 先加入文档，确保 GetDocument() 可用，CalSolid 才能扫描到洞口
                doc.AddElements(regeneratedWalls, targetFloorView);
                doc.RemoveElements(oldWallsToRemove);

                // 加入文档后再做切割处理
                foreach (DbElement ele in regeneratedWalls)
                {
                    if (ele is EbWallPanel w)
                    {
                        w.CalSolid();
                    }
                }
            }
        }

        // ================================================================
        //  几何工具（内联，不依赖外部 GeometryHelper）
        // ================================================================
        private static double PointToLineDistance(DbPt pt, DbPt lineSt, DbPt lineEnd)
        {
            double A = pt.X - lineSt.X, B = pt.Y - lineSt.Y;
            double C = lineEnd.X - lineSt.X, D = lineEnd.Y - lineSt.Y;
            double len_sq = C * C + D * D;
            if (len_sq == 0) return Math.Sqrt(((pt.X - lineSt.X) * (pt.X - lineSt.X)) + ((pt.Y - lineSt.Y) * (pt.Y - lineSt.Y)));
            double param = ((pt.X - lineSt.X) * C + (pt.Y - lineSt.Y) * D) / len_sq;
            double xx, yy;
            if (param < 0) { xx = lineSt.X; yy = lineSt.Y; }
            else if (param > 1) { xx = lineEnd.X; yy = lineEnd.Y; }
            else { xx = lineSt.X + param * C; yy = lineSt.Y + param * D; }
            return Math.Sqrt(((pt.X - xx) * (pt.X - xx)) + ((pt.Y - yy) * (pt.Y - yy)));
        }

        private static double ProjectPoint(DbPt pt, DbPt origin, DbPt dir)
        {
            return (pt.X - origin.X) * dir.X + (pt.Y - origin.Y) * dir.Y;
        }

        private static DbPt GetIntersection(DbPt p1, DbPt p2, DbPt p3, DbPt p4)
        {
            double a1 = p2.Y - p1.Y, b1 = p1.X - p2.X, c1 = a1 * p1.X + b1 * p1.Y;
            double a2 = p4.Y - p3.Y, b2 = p3.X - p4.X, c2 = a2 * p3.X + b2 * p3.Y;
            double det = a1 * b2 - a2 * b1;
            if (Math.Abs(det) < 0.001) return null;
            double x = (b2 * c1 - b1 * c2) / det, y = (a1 * c2 - a2 * c1) / det;
            return new DbPt(x, y, p1.Z);
        }
    }

    [CommandType("Complex", "07. 扫描数据对比")]
    public class Cmd_07_ScanCompare : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            commandData.UI.RunInMainThread(() =>
            {
                try
                {
                    var window=PlugIn_ScanCompare._inst;
                    if(window!=null && !window.IsDocument(commandData.Document))
                    { window.Close();window=null; }
                    if(window==null)new PlugIn_ScanCompare(commandData).Show();
                    else
                    {
                        if(window.WindowState==System.Windows.WindowState.Minimized)window.WindowState=System.Windows.WindowState.Normal;
                        window.Activate();
                    }
                }
                catch(Exception error){System.Windows.MessageBox.Show(error.GetBaseException().Message,"扫描对比");}
            });
            return Result.Succeeded;
        }
    }
}
