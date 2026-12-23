using System;
using System.Collections.Generic;
using System.Linq;
using EB3DDB;
using GuiDB;

namespace Axisnetextr
{
    public sealed partial class AnalysisIfcExporter
    {
        private sealed class BoreCut
        {
            internal DbElement Plate;
            internal List<Solid> Cuts;
            internal int Index, Matches;
            internal BoltRecord Bolt;
            internal double Diameter, Offset, Depth;
            internal string Assembly;
            internal BoreCut Partner;
        }

        // A second subtraction on coincident polygonal cylinders can erase lateral
        // facets in the native kernel. Keep both pockets, but drill a proven pair once.
        internal static void MergeThroughCuts(DbElement panel, List<Tuple<DbElement,List<Solid>>> plan)
        {
            double thickness = panel is EbWallPanel wall ? wall.Thickness : ((EbSlab)panel).Thickness;
            var holes = new List<BoreCut>();
            foreach (var entry in plan)
            {
                var part = entry.Item1;
                var cuts = entry.Item2;
                if (part is EbWallHole || cuts.Count == 0) continue;
                var bolts = GetBoltRecords(part).ToArray();
                // The plate templates emit the pocket followed by their holes, in
                // the same column and row order as GetBoltRecords.
                if (cuts.Count != bolts.Length+1) continue;
                string assembly = (part as EbCoverPlate)?.LayoutAssemblyId ??
                    (part as EbVerticalLPlate)?.LayoutAssemblyId ??
                    (part as EbSlabPlate)?.LayoutAssemblyId ??
                    (part as EbStraightPlate)?.LayoutAssemblyId ?? "";
                double diameter = GetDouble(part, "BoltDiameter", 0);
                double offset = GetDouble(part, "GrooveDepth", 0) - GetDouble(part, "PlateThickness", 0)/2;
                double reach = Reach(part);
                for (int i=0; i<bolts.Length; i++)
                {
                    var bolt = bolts[i];
                    if ((panel is EbSlab) != (Math.Abs(bolt.Axis.Z) > .999999)) continue;
                    var current = new BoreCut
                    {
                        Plate=part, Cuts=cuts, Index=i+1, Bolt=bolt, Diameter=diameter,
                        Assembly=assembly, Offset=offset, Depth=reach
                    };
                    foreach (var other in holes)
                    {
                        if (other.Plate == part || other.Diameter != diameter || other.Assembly != assembly ||
                            !OppositeHoles(other.Bolt,bolt)) continue;
                        double span = Length(Sub(bolt.Position,other.Bolt.Position));
                        // Never bridge parallel walls/floors or deepen two short blind holes.
                        if (span + offset + other.Offset > thickness+.01 ||
                            span > reach + other.Depth + .001) continue;
                        other.Matches++;
                        current.Matches++;
                        other.Partner = current;
                        current.Partner = other;
                    }
                    holes.Add(current);
                }
            }

            var removed = new HashSet<Solid>();
            foreach (var first in holes)
            {
                var second = first.Partner;
                if (first.Matches != 1 || second.Matches != 1 || removed.Contains(first.Cuts[first.Index])) continue;
                var n = first.Bolt.Axis;
                P u = Math.Abs(n.Z) > .999999
                    ? UnitXY(Dir(first.Plate.ConPts[0],first.Plate.ConPts[1]))
                    : new P(-n.Y,n.X,0);
                var v = Unit(Cross(n,u));
                const double lead = 1.0;
                var start = Sub(first.Bolt.Position, Mul(n,first.Offset+lead));
                var end = Add(second.Bolt.Position, Mul(n,second.Offset+lead));
                var ring = new List<DbPt>(16);
                for (int k=0;k<16;k++)
                {
                    double angle = k*Math.PI/8;
                    var direction = Add(Mul(u,Math.Cos(angle)),Mul(v,Math.Sin(angle)));
                    var point = Add(start,Mul(direction,first.Diameter/2));
                    ring.Add(new DbPt(point.X,point.Y,point.Z));
                }
                first.Cuts[first.Index] = new Solid(ring,Dot(Sub(end,start),n),new DbPt(n.X,n.Y,n.Z));
                removed.Add(second.Cuts[second.Index]);
            }
            foreach (var entry in plan) entry.Item2.RemoveAll(removed.Contains);
        }
    }
}
