using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // 每个构件只提取一次特征边。视图间共用三维几何，不把不同构件的投影状态放到静态缓存中。
        private sealed class ProjectionModel
        {
            internal readonly List<double[][]> Triangles;
            internal readonly List<ProjectEdge> Edges = new List<ProjectEdge>();
            internal readonly List<Bore> Holes;
            private static (long, long, long) Key(double[] p)
                => ((long)Math.Round(p[0] * 1000), (long)Math.Round(p[1] * 1000), (long)Math.Round(p[2] * 1000));

            internal ProjectionModel(List<double[][]> triangles)
            {
                Triangles = triangles;
                Holes = NativeBores(triangles);
                var map = new Dictionary<((long,long,long), (long,long,long)), ProjectEdge>();
                foreach (var triangle in triangles)
                {
                    var normal = SurfaceNormal(triangle);
                    var ka = Key(triangle[2]);
                    for (int i = 0; i < 3; i++)
                    {
                        var kb = Key(triangle[i]);
                        var key = ka.CompareTo(kb) < 0 ? (ka, kb) : (kb, ka);
                        if (!map.TryGetValue(key, out var edge))
                        {
                            edge = new ProjectEdge { A = triangle[(i + 2) % 3], B = triangle[i] };
                            map.Add(key, edge);
                        }
                        edge.Normals.Add(normal);
                        ka = kb;
                    }
                }
                foreach (var edge in map.Values)
                {
                    if (edge.Normals.Count == 2)
                    {
                        var a = edge.Normals[0]; var b = edge.Normals[1];
                        if (Math.Abs(a[0]*b[0] + a[1]*b[1] + a[2]*b[2]) > .99999) continue;
                    }
                    Edges.Add(edge);
                }
            }
        }

        // 一个三角面最多遮住一条直线的一个区间。沿边的重心坐标和深度差均为一次函数。
        private sealed class ProjectedFace
        {
            internal double MinX, MinY, MaxX, MaxY, MinDepth;
            internal int Seen;
            private double x, y, z, ux, uy, vx, vy, dzU, dzV;

            internal static ProjectedFace Create(double[] a, double[] b, double[] c)
            {
                double bx = b[0] - a[0], by = b[1] - a[1], cx = c[0] - a[0], cy = c[1] - a[1];
                double area = Cross2(bx, by, cx, cy);
                if (Math.Abs(area) < 1e-8) return null;
                return new ProjectedFace
                {
                    MinX = Math.Min(a[0], Math.Min(b[0], c[0])), MaxX = Math.Max(a[0], Math.Max(b[0], c[0])),
                    MinY = Math.Min(a[1], Math.Min(b[1], c[1])), MaxY = Math.Max(a[1], Math.Max(b[1], c[1])),
                    MinDepth = Math.Min(a[2], Math.Min(b[2], c[2])),
                    x = a[0], y = a[1], z = a[2], ux = cy/area, uy = -cx/area, vx = -by/area, vy = bx/area,
                    dzU = b[2] - a[2], dzV = c[2] - a[2]
                };
            }

            private static bool Clip(double at, double rate, ref double lo, ref double hi)
            {
                if (Math.Abs(rate) < 1e-12) return at >= -1e-9;
                double t = -at / rate;
                if (rate > 0) lo = Math.Max(lo, t); else hi = Math.Min(hi, t);
                return hi > lo;
            }

            internal bool Cover(double[] a, double dx, double dy, double dz, List<(double lo, double hi)> intervals)
            {
                double lo = 0, hi = 1;
                double u = (a[0] - x)*ux + (a[1] - y)*uy, du = dx*ux + dy*uy;
                if (!Clip(u, du, ref lo, ref hi)) return false;
                double v = (a[0] - x)*vx + (a[1] - y)*vy, dv = dx*vx + dy*vy;
                if (!Clip(v, dv, ref lo, ref hi) || !Clip(1-u-v, -du-dv, ref lo, ref hi)) return false;
                double depth = a[2] - z - .02 - u*dzU - v*dzV;
                double slope = dz - du*dzU - dv*dzV;
                if (Math.Max(depth + slope*lo, depth + slope*hi) <= 0 || !Clip(depth, slope, ref lo, ref hi)) return false;
                intervals.Add((lo, hi));
                return lo <= 0 && hi >= 1;
            }
        }

        private sealed class ProjectionIndex
        {
            private readonly List<ProjectedFace>[] cells;
            private readonly double x0, y0, sx, sy;
            private readonly int nx, ny;
            private int serial;
            private int X(double x) => Math.Max(0, Math.Min(nx-1, (int)((x-x0)*sx)));
            private int Y(double y) => Math.Max(0, Math.Min(ny-1, (int)((y-y0)*sy)));

            internal ProjectionIndex(ProjectionModel model, int view)
            {
                var faces = new List<ProjectedFace>(model.Triangles.Count);
                foreach (var tri in model.Triangles)
                {
                    var face = ProjectedFace.Create(ProjectPoint(tri[0], view), ProjectPoint(tri[1], view), ProjectPoint(tri[2], view));
                    if (face != null) faces.Add(face);
                }
                if (faces.Count == 0) return;
                x0 = faces.Min(f => f.MinX); y0 = faces.Min(f => f.MinY);
                double w = Math.Max(.01, faces.Max(f => f.MaxX)-x0), h = Math.Max(.01, faces.Max(f => f.MaxY)-y0);
                double size = Math.Sqrt(w*h / faces.Count);
                nx = (int)Math.Max(1, Math.Min(96, w/size)); ny = (int)Math.Max(1, Math.Min(96, h/size));
                sx = nx/w; sy = ny/h;
                cells = new List<ProjectedFace>[nx*ny];
                foreach (var f in faces)
                {
                    int right = X(f.MaxX), top = Y(f.MaxY);
                    for (int j = Y(f.MinY); j <= top; j++)
                        for (int i = X(f.MinX); i <= right; i++)
                        {
                            int k = j*nx+i;
                            if (cells[k] == null) cells[k] = new List<ProjectedFace>();
                            cells[k].Add(f);
                        }
                }
            }

            internal void Covered(double[] a, double[] b, List<(double lo, double hi)> intervals)
            {
                if (cells == null) return;
                double minX = Math.Min(a[0], b[0]), maxX = Math.Max(a[0], b[0]);
                double minY = Math.Min(a[1], b[1]), maxY = Math.Max(a[1], b[1]);
                double depth = Math.Max(a[2], b[2]) - .02;
                int right = X(maxX), top = Y(maxY);
                serial++;
                for (int j = Y(minY); j <= top; j++)
                    for (int i = X(minX); i <= right; i++)
                    {
                        var list = cells[j*nx+i];
                        if (list == null) continue;
                        foreach (var f in list)
                        {
                            if (f.Seen == serial) continue;
                            f.Seen = serial;
                            if (f.MinDepth >= depth || f.MaxX < minX || f.MinX > maxX || f.MaxY < minY || f.MinY > maxY) continue;
                            if (f.Cover(a, b[0]-a[0], b[1]-a[1], b[2]-a[2], intervals)) return;
                        }
                    }
            }
        }

        private static void ProjectModel(Sheet sheet, ProjectionModel model, int view, double x, double y, bool forceHidden = false)
        {
            var index = forceHidden ? null : new ProjectionIndex(model, view);
            var strokes = new ContourLines();
            var intervals = new List<(double lo, double hi)>();
            foreach (var edge in model.Edges)
            {
                var a = ProjectPoint(edge.A, view); var b = ProjectPoint(edge.B, view);
                double dx = b[0]-a[0], dy = b[1]-a[1];
                if (dx*dx + dy*dy < .0001 || InsideBore(edge, model.Holes, view)) continue;
                intervals.Clear();
                if (forceHidden) intervals.Add((0, 1)); else index.Covered(a, b, intervals);
                if (intervals.Count > 1) intervals.Sort();
                double cursor = 0;
                foreach (var range in intervals)
                {
                    if (range.hi <= cursor) continue;
                    if (range.lo > cursor)
                        strokes.Add(a[0] + dx*cursor, a[1] + dy*cursor, a[0] + dx*range.lo, a[1] + dy*range.lo, false);
                    double t = Math.Max(cursor, range.lo);
                    strokes.Add(a[0] + dx*t, a[1] + dy*t, a[0] + dx*range.hi, a[1] + dy*range.hi, true);
                    cursor = range.hi;
                    if (cursor >= 1) break;
                }
                if (cursor < 1) strokes.Add(a[0]+dx*cursor, a[1]+dy*cursor, b[0], b[1], false);
            }
            strokes.Emit(sheet, x, y, view == 0 ? model.Holes : null);
        }
    }
}
