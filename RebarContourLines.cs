using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // 同一角色、同一视图内合并共线段，保留断口，重叠部分实线优先。
        private sealed class ContourLines
        {
            private sealed class LineGroup
            {
                public bool Swap;
                public double Slope, Offset;
                public readonly List<(double at, int visible, int hidden)> Events = new List<(double,int,int)>();
            }

            private readonly Dictionary<(bool,long,long), LineGroup> groups =
                new Dictionary<(bool,long,long), LineGroup>();

            internal void Add(double ax, double ay, double bx, double by, bool hidden = false)
            {
                bool swap = Math.Abs(by-ay) > Math.Abs(bx-ax);
                if (swap) { (ax, ay) = (ay, ax); (bx, by) = (by, bx); }
                if (Math.Abs(bx-ax) < .00001) return;
                double slope = (by-ay)/(bx-ax), offset = ay-slope*ax;
                var key = (swap, (long)Math.Round(slope * 1e8), (long)Math.Round(offset * 1e4));
                if (!groups.TryGetValue(key, out var line))
                    groups[key] = line = new LineGroup { Swap = swap, Slope = slope, Offset = offset };
                line.Events.Add((Math.Min(ax, bx), hidden ? 0 : 1, hidden ? 1 : 0));
                line.Events.Add((Math.Max(ax, bx), hidden ? 0 : -1, hidden ? -1 : 0));
            }

            internal List<Primitive> Lines(string role)
            {
                var result = new List<Primitive>();
                foreach (var line in groups.Values)
                {
                    var events = line.Events;
                    if (events.Count > 2) events.Sort();
                    int visible = 0, hidden = 0, style = 0;
                    double from = 0;
                    for (int i = 0; i < events.Count;)
                    {
                        double at = events[i].at;
                        do
                        {
                            visible += events[i].visible;
                            hidden += events[i].hidden;
                            i++;
                        } while (i < events.Count && events[i].at-at < 1e-5);
                        int next = visible > 0 ? 1 : hidden > 0 ? 2 : 0;
                        if (style == next) continue;
                        if (style != 0 && at-from > .00001)
                        {
                            double a = line.Offset + from*line.Slope, b = line.Offset + at*line.Slope;
                            result.Add(new Primitive { Kind = "line", Role = role, Hidden = style == 2,
                                X = line.Swap ? a : from, Y = line.Swap ? from : a,
                                X2 = line.Swap ? b : at, Y2 = line.Swap ? at : b });
                        }
                        style = next;
                        from = at;
                    }
                }
                return result;
            }

            // 只替换已经核实孔壁、十六段闭合且线型一致的孔环，剖断孔及局部遮挡保留原线段。
            private static void RestoreBores(List<Primitive> lines, List<Bore> holes, string role)
            {
                if (holes == null || holes.Count == 0 || lines.Count < 16) return;
                var byCenter = new Dictionary<(long,long), List<Primitive>>();
                (long,long) Grid(double x, double y) => ((long)Math.Round(x * 100), (long)Math.Round(y * 100));
                foreach (var line in lines)
                {
                    var key = Grid((line.X+line.X2)/2, (line.Y+line.Y2)/2);
                    if (!byCenter.TryGetValue(key, out var group)) byCenter[key] = group = new List<Primitive>();
                    group.Add(line);
                }
                var replaced = new HashSet<Primitive>();
                foreach (var hole in holes)
                {
                    var ring = new List<Primitive>(16);
                    double ax = hole.X + hole.Radius, ay = hole.Y;
                    for (int i = 1; i <= 16; i++)
                    {
                        double angle = i * Math.PI / 8;
                        double bx = hole.X + hole.Radius * Math.Cos(angle), by = hole.Y + hole.Radius * Math.Sin(angle);
                        var key = Grid((ax+bx)/2, (ay+by)/2);
                        Primitive found = null;
                        bool Near(double x, double y, double u, double v) => Math.Abs(x-u) < .003 && Math.Abs(y-v) < .003;
                        for (long x = key.Item1 - 1; x <= key.Item1 + 1 && found == null; x++)
                            for (long y = key.Item2 - 1; y <= key.Item2 + 1 && found == null; y++)
                                if (byCenter.TryGetValue((x,y), out var options))
                                    foreach (var p in options)
                                    {
                                        if (replaced.Contains(p) || (i > 1 && p.Hidden != ring[0].Hidden)) continue;
                                        if ((Near(p.X,p.Y,ax,ay) && Near(p.X2,p.Y2,bx,by)) ||
                                            (Near(p.X,p.Y,bx,by) && Near(p.X2,p.Y2,ax,ay))) { found = p; break; }
                                    }
                        if (found == null) break;
                        ring.Add(found);
                        ax = bx; ay = by;
                    }
                    if (ring.Count != 16) continue;
                    replaced.UnionWith(ring);
                    lines.Add(new Primitive { Kind = "circle", Role = role, X = hole.X, Y = hole.Y,
                        Size = 2*hole.Radius, Hidden = ring[0].Hidden });
                }
                if (replaced.Count > 0) lines.RemoveAll(replaced.Contains);
            }

            internal void Emit(Sheet sheet, double x, double y, List<Bore> holes = null)
            {
                var lines = Lines(sheet.LineRole);
                RestoreBores(lines, holes, sheet.LineRole);
                foreach (var line in lines)
                {
                    line.X += x; line.Y += y;
                    if (line.Kind == "line") { line.X2 += x; line.Y2 += y; }
                    sheet.Items.Add(line);
                }
            }
        }

        private static void MergeSection(List<double[]> lines)
        {
            var compact = new List<double[]>();
            foreach (var group in lines.GroupBy(l => l[4]))
            {
                var strokes = new ContourLines();
                foreach (var l in group) strokes.Add(l[0], l[1], l[2], l[3]);
                foreach (var l in strokes.Lines(null))
                {
                    bool forward = l.X < l.X2 || (l.X == l.X2 && l.Y <= l.Y2);
                    compact.Add(forward ? new[] { l.X, l.Y, l.X2, l.Y2, group.Key }
                        : new[] { l.X2, l.Y2, l.X, l.Y, group.Key });
                }
            }
            lines.Clear();
            lines.AddRange(compact);
        }
    }
}
