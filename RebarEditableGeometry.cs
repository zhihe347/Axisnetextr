using GuiDB;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // 所有图元保留原图层、颜色及独立编辑能力。连续轮廓使用 EasyBIM 的零宽多段线。
        // 只沿度数为 2 的端点延续，不穿越分叉，不跨图号，不合并尺寸、引线、钢筋、剖面填充。
        private sealed class ContourVertex
        {
            internal double X, Y;
            internal readonly List<ContourEdge> Edges = new List<ContourEdge>(2);
        }

        private sealed class ContourEdge
        {
            internal Primitive Item;
            internal ContourVertex A, B;
            internal bool Used;
        }

        private static bool Chainable(Primitive p) => p.Kind == "line" &&
            (p.Role == "轮廓" || p.Role == "钢板" || p.Role == "凹槽" || p.Role == "图框" || p.Role == "剖切");

        private static void NativeAttributes(DbElement element, Primitive p, string floor,
            Dictionary<string, int> layers, int hiddenStyle)
        {
            if (p.Hidden) element.StyleIndex = hiddenStyle;
            if (layers != null) element.LayerId = layers[p.Role];
            element.ColorIndex = RoleColor(p.Role);
            element.CustomParam = DrawingTag + floor + ":" + p.Role;
        }

        private static DbElement ConvertPrimitive(Sheet sheet, Primitive p, double dx, double dy, double scale,
            int viewScale, Dictionary<string,int> layers, int hiddenStyle)
        {
            if (!RebarWorkflow.Finite(p.X) || !RebarWorkflow.Finite(p.Y) || !RebarWorkflow.Finite(p.X2) ||
                !RebarWorkflow.Finite(p.Y2) || !RebarWorkflow.Finite(p.Size) || !RebarWorkflow.Finite(p.Angle))
                throw new InvalidOperationException("图纸坐标无效");
            var point = new DbPt(p.X*scale + dx, p.Y*scale + dy);
            DbElement element;
            if (p.Kind == "line") element = new GuiDB.Line(point, new DbPt(p.X2*scale + dx, p.Y2*scale + dy));
            else if (p.Kind == "circle") element = new GuiDB.Circle(point, p.Size*scale);
            else element = new GuiDB.Text(p.Text, point, p.Angle)
                { ViewSc = viewScale, Height = NativeTextHeight(p.Size*scale,viewScale), WidthSc = 1 };
            NativeAttributes(element, p, sheet.FloorId, layers, hiddenStyle);
            return element;
        }

        internal static List<DbElement> ToEditable(Sheet sheet, double dx, double dy, int viewScale,
            Dictionary<string,int> layers, int hiddenStyle, Action<int, int> report)
        {
            double scale = sheet.AtModelCoordinates ? 1 : viewScale / sheet.PlotScale;
            var result = new List<DbElement>();
            int count = 0;
            void Track(int n)
            {
                int before = count;
                count += n;
                if (count / 1024 != before / 1024 || count == sheet.Items.Count) report?.Invoke(count, sheet.Items.Count);
            }
            void Single(Primitive p)
            {
                result.Add(ConvertPrimitive(sheet, p, dx, dy, scale, viewScale, layers, hiddenStyle));
                Track(1);
            }
            var chains = new List<Primitive>();
            foreach (var p in sheet.Items)
            {
                if (!sheet.AtModelCoordinates && Chainable(p)) chains.Add(p);
                else Single(p);
            }
            foreach (var group in chains.GroupBy(p => (p.DrawingCode, p.Role, p.Hidden)))
            {
                var vertices = new Dictionary<(long,long), ContourVertex>();
                ContourVertex Vertex(double x, double y)
                {
                    if (!RebarWorkflow.Finite(x) || !RebarWorkflow.Finite(y))
                        throw new InvalidOperationException("图纸轮廓坐标无效");
                    var key = ((long)Math.Round(x*1e7), (long)Math.Round(y*1e7));
                    if (!vertices.TryGetValue(key, out var v)) vertices[key] = v = new ContourVertex { X = x, Y = y };
                    return v;
                }
                foreach (var item in group)
                {
                    var a = Vertex(item.X, item.Y);
                    var b = Vertex(item.X2, item.Y2);
                    if (a == b) { Single(item); continue; }
                    var edge = new ContourEdge { A = a, B = b, Item = item };
                    a.Edges.Add(edge);
                    b.Edges.Add(edge);
                }

                void Walk(ContourVertex start, ContourEdge first)
                {
                    var items = new List<Primitive>();
                    var points = new List<DbPt>();
                    DbPt Point(ContourVertex v) => new DbPt(v.X*scale + dx, v.Y*scale + dy);
                    points.Add(Point(start));
                    var current = start;
                    var edge = first;
                    while (!edge.Used)
                    {
                        edge.Used = true;
                        items.Add(edge.Item);
                        current = edge.A == current ? edge.B : edge.A;
                        if (current == start) break;
                        points.Add(Point(current));
                        if (current.Edges.Count != 2 || items.Count >= 256) break;
                        edge = current.Edges[0].Used ? current.Edges[1] : current.Edges[0];
                    }
                    if (points.Count >= 3)
                    {
                        var prototype = first.Item;
                        var polyline = new GuiDB.Polyline(points, 0, current == start, layers?[prototype.Role] ?? 0);
                        NativeAttributes(polyline, prototype, sheet.FloorId, layers, hiddenStyle);
                        polyline.Activate();
                        // 老版 SDK 对极短段可能自动简化。逐段回读控制点，不能以图元个数代替覆盖检查。
                        bool valid = polyline.Lines.Count == items.Count && polyline.EleArea != null && polyline.EleArea.IsValid;
                        bool Same(DbPt a, DbPt b) => Math.Abs(a.X-b.X) < 1e-5 && Math.Abs(a.Y-b.Y) < 1e-5;
                        for (int k = 0; k < items.Count && valid; k++)
                        {
                            var line = polyline.Lines[k];
                            valid = Same(points[k], line.PtSt) && Same(points[(k+1)%points.Count], line.PtEnd) &&
                                (!prototype.Hidden || line.StyleIndex == hiddenStyle);
                        }
                        if (valid)
                        {
                            result.Add(polyline);
                            Track(items.Count);
                            return;
                        }
                    }
                    foreach (var item in items) Single(item);
                }

                foreach (var v in vertices.Values)
                    if (v.Edges.Count != 2)
                        foreach (var edge in v.Edges)
                            if (!edge.Used) Walk(v, edge);
                foreach (var v in vertices.Values)
                    foreach (var edge in v.Edges)
                        if (!edge.Used) Walk(v, edge);
            }
            if (count != sheet.Items.Count) throw new InvalidOperationException(sheet.Title + " 的图元转换不完整。");
            return result;
        }
    }
}
