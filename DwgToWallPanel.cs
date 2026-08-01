using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "03. 墙板生成")]
    public class Cmd_03_DwgToWallPanel : IExternalCommand
    {
        private const double MAX_DIST_TO_AXIS = 1500.0;
        private const double WALL_THICKNESS = 200.0;
        private const double LAP_DEPTH = 150.0;

        private class HNode
        {
            public DbPt Pt;
            public List<HEdge> Edges = new List<HEdge>();
        }

        private class HEdge
        {
            public HNode From, To;
            public EbWallPanel Wall;
            public double Angle;
            public HEdge Twin;
        }

        public Result Execute(ExternalCommandData commandData)
        {
            UserInterface ui = commandData.UI;
            Document doc = commandData.Document;

            if (PlugIn_Arch_WallPanel._inst != null)
            {
                return Result.Succeeded;
            }

            View targetFloorView = null;
            if (doc.ActiveView2D != null && doc.ActiveView2D.VSort == ViewSort.FloorView)
            {
                targetFloorView = doc.ActiveView2D;
            }
            else
            {
                var floors = doc.GetViews(ViewFilter.FloorView);
                if (floors != null && floors.Count > 0)
                {
                    targetFloorView = doc.GetViewByUniqueId(floors[0].UniqueId);
                }
            }

            if (targetFloorView == null)
            {
                return Result.Cancelled;
            }

            double floorBotElev = 0.0;
            double floorTopElev = 3000.0;

            try
            {
                floorBotElev = targetFloorView.BotLevel;
                floorTopElev = targetFloorView.TopLevel;
                if (floorTopElev <= floorBotElev)
                {
                    floorTopElev = floorBotElev + 3000.0;
                }
            }
            catch
            {
            }

            ui.RunInMainThread(() =>
            {
                try
                {
                    ui.ShowWindow(new PlugIn_Arch_WallPanel(commandData), true);
                }
                catch
                {
                }
            });

            if (PlugIn_Arch_WallPanel.IfCanceled)
            {
                return Result.Succeeded;
            }

            ui.WriteCmdLine("【交互提示】：请拾取轴网交点作为放置基准：", null, null, false);
            DbPt insertPt = ui.PickPoint("拾取轴网交点：", out string userInput);

            if (insertPt == null)
            {
                return Result.Cancelled;
            }

            using (new Transaction("装配式内外墙生成"))
            {
                TransManager.TransClose = true;

                // ==============================================================================
                // 嗅探全楼极低点，判断当前是否为首层！
                // ==============================================================================
                double lowestElev = double.MaxValue;
                var allFloors = doc.GetViews(ViewFilter.FloorView);
                if (allFloors != null && allFloors.Count > 0)
                {
                    foreach (var fv in allFloors)
                    {
                        try
                        {
                            View v = doc.GetViewByUniqueId(fv.UniqueId);
                            if (v != null && v.BotLevel < lowestElev) lowestElev = v.BotLevel;
                        }
                        catch { }
                    }
                }
                if (lowestElev == double.MaxValue) lowestElev = floorBotElev;

                // 判断当前操作楼层是否为底层 (允许 500mm 容差)
                bool isGroundFloor = Math.Abs(floorBotElev - lowestElev) < 500.0;

                List<DbLine> cadLinesTemp = PlugIn_Arch_WallPanel.convertedWallLines;
                if (cadLinesTemp == null || cadLinesTemp.Count == 0)
                {
                    return Result.Cancelled;
                }

                List<DbLine> rawAxisLines = new List<DbLine>();
                foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                {
                    if (ele is MyDemoAxis myAxis && myAxis.ConPts.Count >= 2)
                    {
                        rawAxisLines.Add(new DbLine(myAxis.ConPts[0].EleCopy(), myAxis.ConPts[1].EleCopy()));
                    }
                    else if (ele.GetType().Name.Contains("Axis") && ele.ConPts != null && ele.ConPts.Count >= 2)
                    {
                        rawAxisLines.Add(new DbLine(ele.ConPts[0].EleCopy(), ele.ConPts[1].EleCopy()));
                    }
                }

                if (rawAxisLines.Count == 0)
                {
                    return Result.Cancelled;
                }

                List<DbPt> axisNodes = new List<DbPt>();
                for (int i = 0; i < rawAxisLines.Count; i++)
                {
                    for (int j = i + 1; j < rawAxisLines.Count; j++)
                    {
                        DbPt inter = GetIntersection(rawAxisLines[i].PtSt, rawAxisLines[i].PtEnd, rawAxisLines[j].PtSt, rawAxisLines[j].PtEnd);
                        if (inter != null)
                        {
                            axisNodes.Add(inter);
                        }
                    }
                }

                DbPt uiBase = PlugIn_Arch_WallPanel.ptBase;
                double shiftX = insertPt.X - uiBase.X;
                double shiftY = insertPt.Y - uiBase.Y;

                List<DbLine> cadLines = new List<DbLine>();
                foreach (var line in cadLinesTemp)
                {
                    cadLines.Add(new DbLine(new DbPt(line.PtSt.X + shiftX, line.PtSt.Y + shiftY), new DbPt(line.PtEnd.X + shiftX, line.PtEnd.Y + shiftY)));
                }

                List<EbWallPanel> rawPanels = new List<EbWallPanel>();

                foreach (var axisLine in rawAxisLines)
                {
                    DbPt p1 = axisLine.PtSt;
                    DbPt p2 = axisLine.PtEnd;
                    double dx = p2.X - p1.X;
                    double dy = p2.Y - p1.Y;
                    double axisLen = Math.Sqrt(dx * dx + dy * dy);

                    if (axisLen < 1.0)
                    {
                        continue;
                    }

                    DbPt dir = new DbPt(dx / axisLen, dy / axisLen, 0);

                    List<Tuple<double, double>> projectedSegments = new List<Tuple<double, double>>();
                    foreach (var line in cadLines)
                    {
                        if (PointToLineDistance(line.PtSt, p1, p2) > MAX_DIST_TO_AXIS)
                        {
                            continue;
                        }
                        double proj1 = ProjectPoint(line.PtSt, p1, dir);
                        double proj2 = ProjectPoint(line.PtEnd, p1, dir);
                        projectedSegments.Add(new Tuple<double, double>(Math.Min(proj1, proj2), Math.Max(proj1, proj2)));
                    }

                    if (projectedSegments.Count == 0)
                    {
                        continue;
                    }

                    projectedSegments = projectedSegments.OrderBy(s => s.Item1).ToList();

                    List<Tuple<double, double>> mergedSegments = new List<Tuple<double, double>>();
                    var currentSeg = projectedSegments[0];
                    for (int i = 1; i < projectedSegments.Count; i++)
                    {
                        if (projectedSegments[i].Item1 <= currentSeg.Item2 + 5000.0)
                        {
                            currentSeg = new Tuple<double, double>(currentSeg.Item1, Math.Max(currentSeg.Item2, projectedSegments[i].Item2));
                        }
                        else
                        {
                            mergedSegments.Add(currentSeg);
                            currentSeg = projectedSegments[i];
                        }
                    }
                    mergedSegments.Add(currentSeg);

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
                                {
                                    breaks.Add(nodeProj);
                                }
                            }
                        }

                        breaks = breaks.Distinct().ToList();
                        breaks.Sort();

                        for (int i = 0; i < breaks.Count - 1; i++)
                        {
                            splitSegments.Add(new Tuple<double, double>(breaks[i], breaks[i + 1]));
                        }
                    }

                    foreach (var segment in splitSegments)
                    {
                        double segStart = segment.Item1;
                        double segEnd = segment.Item2;

                        if (segEnd - segStart < 10.0)
                        {
                            continue;
                        }

                        DbPt stPt = new DbPt(p1.X + dir.X * segStart, p1.Y + dir.Y * segStart, floorBotElev);
                        DbPt endPt = new DbPt(p1.X + dir.X * segEnd, p1.Y + dir.Y * segEnd, floorBotElev);

                        EbWallPanel myPanel = new EbWallPanel(stPt, endPt, floorBotElev, floorTopElev, false)
                        {
                            Thickness = WALL_THICKNESS,
                            IsPrefab = true,
                            MaterialStrength = ConcreteStrength.C40,
                            WallCategory = WallCategoryType.剪力墙,
                            SeismicGrade = 3,
                            LapDepth = LAP_DEPTH,

                            // 顶部凹槽默认开启
                            HasRabbet = true,
                            RabbetTopWidth = 50.0,
                            RabbetBottomWidth = 30.0,
                            RabbetDepth = 30.0,

                            //  底部突出互补企口：首层禁用，二层及以上强制开启！
                            HasBottomRabbet = !isGroundFloor,
                            BottomRabbetTopWidth = 50.0,
                            BottomRabbetBottomWidth = 30.0,
                            BottomRabbetDepth = 30.0
                        };
                        rawPanels.Add(myPanel);
                    }
                }

                List<HNode> nodes = new List<HNode>();
                HNode GetOrAddNode(DbPt p)
                {
                    foreach (var n in nodes)
                    {
                        if (GMath.Distance2D(n.Pt, p) < 1.0)
                        {
                            return n;
                        }
                    }
                    var newNode = new HNode { Pt = p };
                    nodes.Add(newNode);
                    return newNode;
                }

                List<HEdge> allEdges = new List<HEdge>();
                foreach (EbWallPanel wall in rawPanels)
                {
                    HNode n1 = GetOrAddNode(wall.ConPts[0]);
                    HNode n2 = GetOrAddNode(wall.ConPts[1]);

                    HEdge e1 = new HEdge { From = n1, To = n2, Wall = wall };
                    HEdge e2 = new HEdge { From = n2, To = n1, Wall = wall };
                    e1.Twin = e2;
                    e2.Twin = e1;

                    e1.Angle = Math.Atan2(n2.Pt.Y - n1.Pt.Y, n2.Pt.X - n1.Pt.X);
                    e2.Angle = Math.Atan2(n1.Pt.Y - n2.Pt.Y, n1.Pt.X - n2.Pt.X);

                    n1.Edges.Add(e1);
                    n2.Edges.Add(e2);
                    allEdges.Add(e1);
                    allEdges.Add(e2);
                }

                foreach (var n in nodes)
                {
                    n.Edges.Sort((a, b) => a.Angle.CompareTo(b.Angle));
                }

                List<List<HNode>> components = new List<List<HNode>>();
                HashSet<HNode> visitedNodes = new HashSet<HNode>();
                foreach (var n in nodes)
                {
                    if (!visitedNodes.Contains(n))
                    {
                        List<HNode> comp = new List<HNode>();
                        Queue<HNode> q = new Queue<HNode>();
                        q.Enqueue(n);
                        visitedNodes.Add(n);

                        while (q.Count > 0)
                        {
                            var curr = q.Dequeue();
                            comp.Add(curr);
                            foreach (var e in curr.Edges)
                            {
                                if (!visitedNodes.Contains(e.To))
                                {
                                    visitedNodes.Add(e.To);
                                    q.Enqueue(e.To);
                                }
                            }
                        }
                        components.Add(comp);
                    }
                }

                Dictionary<EbWallPanel, int> visitCount = new Dictionary<EbWallPanel, int>();

                foreach (var comp in components)
                {
                    HNode startNode = comp.OrderBy(n => n.Pt.X).ThenBy(n => n.Pt.Y).First();
                    HEdge startEdge = startNode.Edges.First();
                    HEdge curr = startEdge;
                    HashSet<HEdge> localVisited = new HashSet<HEdge>();

                    do
                    {
                        if (!localVisited.Add(curr))
                        {
                            break;
                        }

                        if (!visitCount.ContainsKey(curr.Wall))
                        {
                            visitCount[curr.Wall] = 0;
                        }
                        visitCount[curr.Wall]++;

                        bool sameDir = (Math.Abs(curr.From.Pt.X - curr.Wall.ConPts[0].X) < 1.0 && Math.Abs(curr.From.Pt.Y - curr.Wall.ConPts[0].Y) < 1.0);
                        curr.Wall.NotchSide = sameDir ? NotchSideType.左侧 : NotchSideType.右侧;

                        HNode nextNode = curr.To;
                        int twinIdx = nextNode.Edges.IndexOf(curr.Twin);
                        int nextIdx = (twinIdx + 1) % nextNode.Edges.Count;  // 逆时针=外轮廓
                        curr = nextNode.Edges[nextIdx];

                    } while (curr != startEdge);
                }

                foreach (EbWallPanel wall in rawPanels)
                {
                    if (visitCount.ContainsKey(wall))
                    {
                        wall.TopBaseElev = floorTopElev;
                        wall.HasNotch = true;
                        wall.HasRabbet = true;
                        // 首层外围关闭底部企口；二层及以上强制开启！
                        wall.HasBottomRabbet = !isGroundFloor;
                    }
                    else
                    {
                        wall.TopBaseElev = floorTopElev - LAP_DEPTH;
                        wall.HasNotch = false;
                        wall.HasRabbet = false;
                        wall.HasBottomRabbet = false; // 内墙绝不设置防水企口
                    }
                }

                List<EbWallPanel> validPanels = new List<EbWallPanel>();
                int removedCount = 0;

                foreach (EbWallPanel wall in rawPanels)
                {
                    if (wall.WallLength < 300.0)
                    {
                        removedCount++;
                    }
                    else
                    {
                        validPanels.Add(wall);
                    }
                }

                rawPanels = validPanels;

                foreach (EbWallPanel wall in rawPanels)
                {
                    DbPt p0 = wall.ConPts[0];
                    DbPt p1 = wall.ConPts[1];

                    double dx = p1.X - p0.X;
                    double dy = p1.Y - p0.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);

                    if (len < 1.0)
                    {
                        continue;
                    }

                    DbPt dir = new DbPt(dx / len, dy / len, 0);

                    bool extendP0 = false;
                    bool extendP1 = false;

                    foreach (EbWallPanel other in rawPanels)
                    {
                        if (other == wall)
                        {
                            continue;
                        }

                        if (PointToLineDistance(p0, other.ConPts[0], other.ConPts[1]) < 1.0)
                        {
                            extendP0 = true;
                        }

                        if (PointToLineDistance(p1, other.ConPts[0], other.ConPts[1]) < 1.0)
                        {
                            extendP1 = true;
                        }
                    }

                    if (extendP0)
                    {
                        wall.ConPts[0] = new DbPt(p0.X - dir.X * (WALL_THICKNESS / 2.0), p0.Y - dir.Y * (WALL_THICKNESS / 2.0), p0.Z);
                    }

                    if (extendP1)
                    {
                        wall.ConPts[1] = new DbPt(p1.X + dir.X * (WALL_THICKNESS / 2.0), p1.Y + dir.Y * (WALL_THICKNESS / 2.0), p1.Z);
                    }

                    wall.ConPts[2] = GMath.GetMidPt(wall.ConPts[0], wall.ConPts[1]);
                    wall.ConPts[2].PtType = 3;
                }

                if (rawPanels.Count > 0)
                {
                    List<DbElement> elementsToAdd = new List<DbElement>();
                    foreach (EbWallPanel wall in rawPanels)
                    {
                        elementsToAdd.Add(wall);
                    }

                    doc.AddElements(elementsToAdd, targetFloorView);

                    for (int i = 0; i < rawPanels.Count; i++) { try { rawPanels[i].Activate(); } catch { } }
                    for (int i = 0; i < rawPanels.Count; i++) { try { rawPanels[i].ElePreCut(); } catch { } }
                    for (int i = 0; i < rawPanels.Count; i++) { try { rawPanels[i].CalSolid(); } catch { } }
                    for (int i = 0; i < rawPanels.Count; i++) { try { rawPanels[i].EleCut(); } catch { } }
                }

                TransManager.TransClose = false;
                ui.RedrawAllViews();

                int interiorCount = rawPanels.Count(w => !w.HasNotch);
                int exteriorCount = rawPanels.Count - interiorCount;
                ui.WriteCmdLine($"外墙 {exteriorCount} 块，内墙 {interiorCount} 块。", null, null, false);

                return Result.Succeeded;
            }
        }

        private double ProjectPoint(DbPt pt, DbPt origin, DbPt dir)
        {
            return (pt.X - origin.X) * dir.X + (pt.Y - origin.Y) * dir.Y;
        }

        private double PointToLineDistance(DbPt pt, DbPt lineSt, DbPt lineEnd)
        {
            double A = pt.X - lineSt.X;
            double B = pt.Y - lineSt.Y;
            double C = lineEnd.X - lineSt.X;
            double D = lineEnd.Y - lineSt.Y;
            double len_sq = C * C + D * D;

            if (len_sq == 0)
            {
                return Math.Sqrt(((pt.X - lineSt.X) * (pt.X - lineSt.X)) + ((pt.Y - lineSt.Y) * (pt.Y - lineSt.Y)));
            }

            double param = ((pt.X - lineSt.X) * C + (pt.Y - lineSt.Y) * D) / len_sq;
            double xx, yy;

            if (param < 0)
            {
                xx = lineSt.X;
                yy = lineSt.Y;
            }
            else if (param > 1)
            {
                xx = lineEnd.X;
                yy = lineEnd.Y;
            }
            else
            {
                xx = lineSt.X + param * C;
                yy = lineSt.Y + param * D;
            }

            return Math.Sqrt(((pt.X - xx) * (pt.X - xx)) + ((pt.Y - yy) * (pt.Y - yy)));
        }

        private DbPt GetIntersection(DbPt p1, DbPt p2, DbPt p3, DbPt p4)
        {
            double a1 = p2.Y - p1.Y;
            double b1 = p1.X - p2.X;
            double c1 = a1 * p1.X + b1 * p1.Y;

            double a2 = p4.Y - p3.Y;
            double b2 = p3.X - p4.X;
            double c2 = a2 * p3.X + b2 * p3.Y;

            double det = a1 * b2 - a2 * b1;

            if (Math.Abs(det) < 0.001)
            {
                return null;
            }

            double x = (b2 * c1 - b1 * c2) / det;
            double y = (a1 * c2 - a2 * c1) / det;

            return new DbPt(x, y, p1.Z);
        }
    }
}