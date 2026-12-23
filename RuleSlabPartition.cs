using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    // Local slab layout for the rule mode. Prescribed and service-solved cuts
    // are read as supplied by their own solvers.
    internal static class RuleSlabPartition
    {
        private const double Epsilon = 1e-6;
        internal sealed class WallSeam
        {
            internal string Floor;
            internal double X,Y,DirX,DirY,Thickness;
        }

        // Both bearing sides run in the direction of partition. A wall on an
        // unrelated storey or a parallel interior wall is not a reference edge.
        internal static List<double> Projections(string floor, double[] edges, IEnumerable<WallSeam> seams, double tolerance)
        {
            double dx=edges[2]-edges[0], dy=edges[3]-edges[1];
            double length=Math.Sqrt(dx*dx+dy*dy);
            var result=new List<double>();
            if(length<=Epsilon || string.IsNullOrEmpty(floor))return result;
            double ux=dx/length, uy=dy/length;
            foreach(var seam in seams)
            {
                if(seam.Floor!=floor || !(seam.Thickness>0))continue;
                double norm=Math.Sqrt(seam.DirX*seam.DirX+seam.DirY*seam.DirY);
                if(!(norm>Epsilon) || Math.Abs(ux*seam.DirY-uy*seam.DirX)*length>tolerance*norm)continue;
                for(int k=0;k<=4;k+=4)
                {
                    double vx=edges[k+2]-edges[k],vy=edges[k+3]-edges[k+1];
                    double side=Math.Sqrt(vx*vx+vy*vy);
                    if(side<=Epsilon || Math.Abs(vx*uy-vy*ux)>tolerance)continue;
                    double x=seam.X-edges[k],y=seam.Y-edges[k+1];
                    if(Math.Abs(x*vy-y*vx)>side*(seam.Thickness/2+tolerance))continue;
                    double distance=(x*vx+y*vy)/(side*side)*length;
                    if(distance<=tolerance || distance>=length-tolerance)continue;
                    result.Add(distance);
                    break;
                }
            }
            return result;
        }

        private sealed class Path
        {
            internal int Previous,Count,Hits;
            internal double SquaredWidths;
        }

        // Nodes are available wall seam stations, arcs are equally divided
        // runs between two chosen stations. Accounting for both half joints
        // makes the length of each arc independent of other path choices.
        internal static List<double> Solve(double length, double minimum, double maximum, double joint, IEnumerable<double> projections)
        {
            if(!(length>0 && minimum>0 && maximum>=minimum && joint>=0) ||
                !StructuralLayoutWorkflow.Finite(length+minimum+maximum+joint))
                throw new ArgumentException("板长、板宽或拼缝尺寸无效。");
            var stations=new List<double>{0};
            var weight=new List<int>{0};
            foreach(double x in projections.Where(x=>x>Epsilon && x<length-Epsilon).OrderBy(x=>x))
            {
                if(x-stations.Last()>Epsilon){stations.Add(x);weight.Add(1);}
                else weight[weight.Count-1]++;
            }
            stations.Add(length);weight.Add(0);
            int last=stations.Count-1;
            var best=new Path[stations.Count];
            best[0]=new Path();
            for(int end=1;end<=last;end++)
            for(int start=0;start<end;start++)
            {
                var prefix=best[start];
                if(prefix==null)continue;
                double usable=stations[end]-stations[start]-(start==0?0:joint/2)-(end==last?0:joint/2);
                if(usable+Epsilon<minimum)continue;
                double required=Math.Ceiling((usable+joint-Epsilon)/(maximum+joint));
                if(required>int.MaxValue-prefix.Count)continue;
                int pieces=Math.Max(1,(int)required);
                double width=(usable-(pieces-1)*joint)/pieces;
                if(width+Epsilon<minimum || width>maximum+Epsilon)continue;
                int count=prefix.Count+pieces,hits=prefix.Hits+weight[end];
                double squares=prefix.SquaredWidths+pieces*width*width;
                var old=best[end];
                if(old!=null && (old.Count<count || (old.Count==count &&
                    (old.Hits>hits || old.Hits==hits && old.SquaredWidths<=squares+Epsilon))))continue;
                best[end]=new Path{Previous=start,Count=count,Hits=hits,SquaredWidths=squares};
            }
            if(best[last]==null)
                throw new InvalidOperationException("分格长度 "+length.ToString("0.##")+" mm，拼缝 "+joint.ToString("0.##")+
                    " mm，无法排出净宽 "+minimum+"–"+maximum+" mm 的楼板。请在布置研判中检查跨向和支承边。");
            var cuts=new List<double>();
            for(int end=last;end>0;)
            {
                int start=best[end].Previous,n=best[end].Count-best[start].Count;
                double left=stations[start]+(start==0?0:joint/2);
                double right=stations[end]-(end==last?0:joint/2);
                double step=(right-left+joint)/n;
                cuts.Add(stations[end]);
                for(int i=n-1;i>0;i--)cuts.Add(left+i*step-joint/2);
                end=start;
            }
            cuts.Add(0);
            cuts.Reverse();
            return cuts;
        }

        internal static double PieceWidth(IList<double> cuts,int index,double gap)
        {
            double width=cuts[index+1]-cuts[index]-(index>0?gap/2:0)-(index<cuts.Count-2?gap/2:0);
            if(!StructuralLayoutWorkflow.Finite(width)||width<=0)
                throw new InvalidOperationException("拼缝宽度超过板件可用尺寸。");
            return width;
        }
    }
}
