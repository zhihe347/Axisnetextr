using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GuiDB;

namespace Axisnetextr
{
    // Columns are numbered across the sheet. Rows are lettered upwards, using
    // the same set of labels on aligned storeys (GB/T 50001-2017, 8.0.1-4).
    internal static class ArrangementGrid
    {
        internal const string Letters = "ABCDEFGHJKLMNPQRSTUVWXY";
        private static string LegacyRowName(int number)
        {
            string word = "";
            while (number > 0) { number--; word=(char)('A'+number%26)+word; number/=26; }
            return word;
        }

        internal static string RowName(int number)
        {
            string word = "";
            while (number > 0)
            {
                number--;
                word = Letters[number % Letters.Length] + word;
                number /= Letters.Length;
            }
            return word;
        }

        internal sealed class Line
        {
            public MyDemoAxis Axis;
            public List<double[]> Sources = new List<double[]>();
            public string LegacyName;
        }

        internal sealed class Change
        {
            public readonly List<MyDemoAxis> Add = new List<MyDemoAxis>();
            public readonly List<MyDemoAxis> Remove = new List<MyDemoAxis>();
            public int Count, Retained;
        }

        // Resolve close circles as a block, keeping their centre of gravity over
        // the source stations. Only leaders move. Their order cannot reverse.
        internal static double LabelShift(double[] neighbours, double scale)
        {
            if (neighbours == null || neighbours.Length < 2) return 0;
            double pitch = 10 * scale;
            var means = new List<double>();
            var sizes = new List<int>();
            for (int k = 0; k < neighbours.Length; k++)
            {
                means.Add(neighbours[k] - k * pitch);
                sizes.Add(1);
                while (means.Count > 1)
                {
                    int i = means.Count-2;
                    if (means[i] <= means[i+1]) break;
                    int n = sizes[i]+sizes[i+1];
                    means[i] = (means[i]*sizes[i]+means[i+1]*sizes[i+1])/n;
                    sizes[i] = n;
                    means.RemoveAt(i+1);
                    sizes.RemoveAt(i+1);
                }
            }
            int pos = Array.FindIndex(neighbours, v => Math.Abs(v) < 1e-6);
            if (pos < 0) return 0;
            int end = 0;
            for (int i=0; i<sizes.Count; i++)
                if (pos < (end += sizes[i])) return means[i] + pos * pitch;
            return 0;
        }

        internal static List<Line> Draft(ArchitecturalProject p, ArrangementScheme s, ArrangementFloor floor)
        {
            var labels = ArrangementEngine.AxisLabels(p,s);
            var result = new List<Line>();
            var spans = p.Items.Where(a=>a.SourceId==floor.SourceId && a.Kind=="轴网" && !a.Excluded)
                .Select(a=>new {a.Id,a.Label, Points=ArchitecturalWorkflow.Points(a.Coordinates)})
                .Where(a=>a.Points.Length==4 && a.Points.All(StructuralLayoutWorkflow.Finite))
                .Select(a=> new {a.Id,a.Label, G=new[]{a.Points[0]+floor.OffsetX,a.Points[1]+floor.OffsetY,
                    a.Points[2]+floor.OffsetX,a.Points[3]+floor.OffsetY}}).ToList();
            if (spans.Count == 0) return result;
            var xs = new List<double>();
            var ys = new List<double>();
            foreach (var m in s.Members.Where(x=>x.FloorId==floor.SourceId && x.Included && (x.Kind=="wall" || x.Kind=="slab")))
            {
                var g = ArrangementEngine.Geometry(s,m);
                if (g.Length<4 || g.Any(c=>!StructuralLayoutWorkflow.Finite(c))) continue;
                double half = m.Kind=="wall" ? (m.Thickness??0)/2 : 0;
                for (int i=0; i+1<g.Length; i+=2)
                {
                    xs.Add(g[i]-half); xs.Add(g[i]+half);
                    ys.Add(g[i+1]-half); ys.Add(g[i+1]+half);
                }
            }
            foreach (var a in spans)
            {
                if (Math.Abs(a.G[0]-a.G[2])<=1 && Math.Abs(a.G[1]-a.G[3])>1) xs.Add(a.G[0]);
                if (Math.Abs(a.G[1]-a.G[3])<=1 && Math.Abs(a.G[0]-a.G[2])>1) ys.Add(a.G[1]);
            }
            double z = floor.Bottom ?? 0;
            foreach (bool vertical in new[] {true,false})
            {
                int k=vertical ? 0 : 1;
                var rows=spans.Where(a=>labels.ContainsKey(a.Id) && Math.Abs(a.G[k]-a.G[k+2])<=1 &&
                        Math.Abs(a.G[1-k]-a.G[3-k])>1)
                    .GroupBy(a=>labels[a.Id])
                    .Select(group=>new {Name=group.Key, Station=group.Average(a=>(a.G[k]+a.G[k+2])/2),
                        Segments=group.Select(a=>a.G).ToList()})
                    .OrderBy(r=>r.Station).ToList();
                foreach(var row in rows)
                {
                    var bounds=vertical?ys:xs;
                    if(bounds.Count<2 || bounds.Max()-bounds.Min()<=1)
                        bounds=row.Segments.SelectMany(g=>new[]{g[1-k],g[3-k]}).ToList();
                    DbPt Point(double t) => vertical ? new DbPt(row.Station,t,z) : new DbPt(t,row.Station,z);
                    string key=floor.SourceId+(vertical?"/X/":"/Y/")+row.Station.ToString("0.###",CultureInfo.InvariantCulture);
                    var axis = new MyDemoAxis(Point(bounds.Min()),Point(bounds.Max()),row.Name);
                    axis.SetGrid(key,rows.Select(other=>other.Station-row.Station).ToArray(),vertical);
                    result.Add(new Line{ Axis=axis, Sources=row.Segments, LegacyName=vertical ? row.Name : LegacyRowName(row.Name.Aggregate(0,(v,ch)=>v*Letters.Length+Letters.IndexOf(ch)+1)) });
                }
            }
            // An oblique grid cannot be rationalised as an orthogonal station.
            // Preserve its endpoints and original designation.
            foreach (var a in spans.Where(a=>Math.Abs(a.G[0]-a.G[2])>1 && Math.Abs(a.G[1]-a.G[3])>1))
                result.Add(new Line{ Axis=new MyDemoAxis(new DbPt(a.G[0],a.G[1],z),
                    new DbPt(a.G[2],a.G[3],z),a.Label),Sources=new List<double[]>{a.G},LegacyName=a.Label });
            return result;
        }

        private static bool Matches(MyDemoAxis a, double[] g)
        {
            if(a.ConPts.Count<2 || a.IsArc) return false;
            bool At(int i,int j) => Math.Abs(a.ConPts[i].X-g[j])<0.01 && Math.Abs(a.ConPts[i].Y-g[j+1])<0.01;
            return (At(0,0) && At(1,2)) || (At(0,2) && At(1,0));
        }

        internal static Change Reconcile(List<Line> plan, IEnumerable<MyDemoAxis> existing)
        {
            var diff=new Change { Count=plan.Count };
            var axes=existing.ToList();
            foreach (var row in plan)
            {
                var a=row.Axis;
                var full=new[]{a.ConPts[0].X,a.ConPts[0].Y,a.ConPts[1].X,a.ConPts[1].Y};
                var candidates=axes.Where(x=>!diff.Remove.Contains(x) &&
                    ((!string.IsNullOrEmpty(a.GridKey) && x.GridKey==a.GridKey) || Matches(x,full) ||
                    row.Sources.Any(g=>Matches(x,g)))).ToList();
                var manual=candidates.FirstOrDefault(x=>x.UserEdited || (string.IsNullOrEmpty(x.GridKey) &&
                    !(x.LegacyDefaults && (x.AxisName==row.LegacyName || x.AxisName==a.AxisName) && row.Sources.Any(g=>Matches(x,g)))));
                if (manual!=null)
                {
                    // An independently edited grid in this location has priority.
                    diff.Retained++;
                    continue;
                }
                var same=candidates.FirstOrDefault(x=>Matches(x,full) && x.SameGrid(a));
                if(same==null)diff.Add.Add(a);
                diff.Remove.AddRange(candidates.Where(x=>x!=same));
            }
            return diff;
        }
    }
}
