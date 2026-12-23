using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media.Media3D;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // Match the 0.001 mm precision used by LocalPoint and the projected linework.
        // Each planar face is represented by the endpoints of its boundary runs.
        // Coplanar diagonals occur twice. Midpoints on a split straight edge also
        // occur twice for that direction, regardless of triangle order or winding.
        private static string SurfaceKey(List<double[]> mesh, RebarMember member = null)
        {
            if (mesh == null || mesh.Count == 0) return "";
            double baseZ = member == null ? 0 : member.Geometry[2] - GrooveLocal(member, member.Geometry)[2];
            var origin = member == null ? new Vector3D() : new Vector3D(member.Geometry[0], member.Geometry[1], baseZ);
            var axis = member == null ? new Vector3D(1, 0, 0) :
                new Vector3D(member.Geometry[3] - origin.X, member.Geometry[4] - origin.Y, 0);
            axis.Normalize();
            var boundary = new HashSet<string>(StringComparer.Ordinal);
            var areas = new Dictionary<string, double>(StringComparer.Ordinal);
            string Number(double value, int digits)
            {
                double rounded = Math.Round(value, digits);
                return rounded == 0 ? "0" : rounded.ToString("R", CultureInfo.InvariantCulture);
            }
            Vector3D Point(double[] t, int i)
            {
                // Keep full precision until the edge direction is known. Rounding a
                // subdivision point first can split one straight edge into two slopes.
                var v = new Vector3D(t[i], t[i + 1], t[i + 2]) - origin;
                return new Vector3D(v.X * axis.X + v.Y * axis.Y, v.Y * axis.X - v.X * axis.Y, v.Z);
            }
            string Coordinates(Vector3D v, int digits)
            {
                return Number(v.X, digits) + "," + Number(v.Y, digits) + "," + Number(v.Z, digits);
            }
            Vector3D Canonical(Vector3D v)
            {
                v.Normalize();
                double sign = Math.Abs(v.X) > 1e-9 ? v.X : Math.Abs(v.Y) > 1e-9 ? v.Y : v.Z;
                return sign < 0 ? -v : v;
            }
            void Toggle(string key)
            {
                if (!boundary.Add(key)) boundary.Remove(key);
            }
            void AddEdge(string plane, Vector3D a, Vector3D b)
            {
                var direction = Coordinates(Canonical(b - a), 9);
                var key = plane + "|" + direction + "|";
                Toggle(key + Coordinates(a, 3));
                Toggle(key + Coordinates(b, 3));
            }
            foreach (var t in mesh)
            {
                if (t == null || t.Length != 9 || t.Any(v => !RebarWorkflow.Finite(v)))
                    throw new InvalidOperationException("构件表面数据不完整，请刷新模型。" + member?.Name);
                var a = Point(t, 0);
                var b = Point(t, 3);
                var c = Point(t, 6);
                var cross = Vector3D.CrossProduct(b - a, c - a);
                if (cross.LengthSquared < 1e-16) continue;
                var normal = Canonical(cross);
                var plane = Coordinates(normal, 9) + ":" + Number(Vector3D.DotProduct(normal, a), 3);
                areas.TryGetValue(plane, out double area);
                areas[plane] = area + cross.Length * 0.5;
                AddEdge(plane, a, b);
                AddEdge(plane, b, c);
                AddEdge(plane, c, a);
            }
            if (areas.Count == 0) throw new InvalidOperationException("构件表面全部退化，无法判定型号。" + member?.Name);
            var faces = areas.Select(kv => kv.Key + "=" + Number(kv.Value, 3));
            return RebarWorkflow.Hash(string.Join("\n", faces.Concat(boundary).OrderBy(x => x, StringComparer.Ordinal)));
        }

        private static string WithSurface(string original, RebarMember member)
        {
            var signature = SurfaceKey(member.SurfaceTriangles, member);
            return RebarWorkflow.Hash("member-surface-v1|" + original + "|" + signature);
        }

        private static Dictionary<string,string> AssignMemberMarks(RebarProject project)
        {
            var marks = new Dictionary<string,string>(StringComparer.Ordinal);
            var rows = project.Model.Members.Select(m =>
            {
                string key = MemberParametersKey(project, m);
                return new { m.Uid, Prefix = RebarWorkflow.MemberPrefix(m), Original = key, Key = WithSurface(key, m) };
            }).ToList();
            if (project.DrawingTypeNumbers == null) project.DrawingTypeNumbers = new Dictionary<string,string>();
            var registry = project.DrawingTypeNumbers;
            // Only migrate legacy numbers when there is one unambiguous successor.
            // An old number shared by different solids is retired, never reassigned
            // to whichever wall happened to be read first.
            foreach (var group in rows.GroupBy(r => r.Prefix + r.Original))
            {
                var variants = group.GroupBy(r => r.Key).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
                var first = group.First();
                if (variants.Count == 1 && first.Key != first.Original &&
                    registry.TryGetValue(group.Key, out string old) && !registry.ContainsKey(first.Prefix + first.Key))
                {
                    registry.Remove(group.Key);
                    registry[first.Prefix + first.Key] = old;
                }
                else if (variants.Count > 1 && registry.TryGetValue(group.Key, out string ambiguous))
                {
                    registry.Remove(group.Key);
                    registry["retired:" + group.Key + ":" + ambiguous] = ambiguous;
                }
            }
            foreach (var row in rows.OrderBy(v => v.Prefix, StringComparer.Ordinal)
                                    .ThenBy(v => v.Original, StringComparer.Ordinal).ThenBy(v => v.Key, StringComparer.Ordinal))
                marks.Add(row.Uid, TypeCode(project, row.Key, row.Prefix));
            return marks;
        }

        // 相同网格逐坐标核对即可。顶点顺序或剖分变化时，仍比较实际共面边界和面积。
        private static bool SameSurface(List<double[]> a, List<double[]> b, RebarMember left = null, RebarMember right = null)
        {
            if (a != null && b != null && a.Count == b.Count)
            {
                bool equal = true;
                for (int i = 0; i < a.Count && equal; i++)
                {
                    var p = a[i]; var q = b[i];
                    if (p == null || q == null || p.Length != 9 || q.Length != 9) { equal = false; break; }
                    for (int j = 0; j < 9; j++)
                        if (!RebarWorkflow.Finite(p[j]) || p[j] != q[j]) { equal = false; break; }
                }
                if (equal && (left == null || (left.Geometry.SequenceEqual(right.Geometry) && left.DetailParameters == right.DetailParameters)))
                    return true;
            }
            return SurfaceKey(a, left) == SurfaceKey(b, right);
        }

        // Drawings also depend on native boolean cuts. A physical edit need not
        // change control points or the fingerprint used for rebar calculations.
        internal static bool SameDrawingModel(RebarModelSnapshot expected, RebarModelSnapshot actual)
        {
            if (expected == null || actual == null || actual.Fingerprint != expected.Fingerprint ||
                actual.Members.Count != expected.Members.Count || actual.Connections.Count != expected.Connections.Count)
                return false;
            var members = actual.Members.ToDictionary(m => m.Uid);
            foreach (var m in expected.Members)
                if (!members.TryGetValue(m.Uid, out var other) ||
                    !SameSurface(m.SurfaceTriangles, other.SurfaceTriangles, m, other)) return false;
            var connections = actual.Connections.ToDictionary(c => c.Uid);
            foreach (var c in expected.Connections)
                if (!connections.TryGetValue(c.Uid, out var current) ||
                    !SameSurface(c.SurfaceTriangles, current.SurfaceTriangles) ||
                    !SameSurface(c.GrooveTriangles, current.GrooveTriangles)) return false;
            return true;
        }
    }
}
