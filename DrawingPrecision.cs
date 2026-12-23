using System;
using System.Collections.Generic;
using System.Linq;
namespace Axisnetextr
{
    public sealed class PrecisionPoint
    { public double X,Y;public string Kind;public double Distance;public List<string> Sources=new List<string>(); }
    public sealed class WallTrace
    { public DrawingStroke Line;public double Thickness;public bool NeedsReview;public string Issue; }
    public static class DrawingPrecision
    {
        public static List<PrecisionPoint> SnapCandidates(IEnumerable<DrawingStroke> lines,double x,double y,double radius,bool intersections,bool endpoints)
        {
            var near=lines.Where(l=>l!=null&&new[]{l.X1,l.Y1,l.X2,l.Y2}.All(StructuralLayoutWorkflow.Finite)&&Distance(x,y,l)<=radius).ToList();
            var result=new List<PrecisionPoint>();
            Action<double,double,string,IEnumerable<string>> add=(px,py,kind,sources)=>{
                double d=D(x,y,px,py);if(d>radius)return;
                var point=result.FirstOrDefault(p=>D(px,py,p.X,p.Y)<0.001);if(point==null){point=new PrecisionPoint{X=px,Y=py,Distance=d,Kind=kind};result.Add(point);}point.Sources=point.Sources.Concat(sources.Select(v=>string.IsNullOrWhiteSpace(v)?"未命名图层":v)).Distinct().ToList();
            };
            if(intersections)for(int i=0;i<near.Count;i++)for(int j=i+1;j<near.Count;j++)
            {
                var a=near[i];var b=near[j];double dx=a.X2-a.X1,dy=a.Y2-a.Y1,ex=b.X2-b.X1,ey=b.Y2-b.Y1,den=dx*ey-dy*ex;
                if(Math.Abs(den)<=1e-12*Math.Sqrt((dx*dx+dy*dy)*(ex*ex+ey*ey)))continue;
                double t=((b.X1-a.X1)*ey-(b.Y1-a.Y1)*ex)/den,u=((b.X1-a.X1)*dy-(b.Y1-a.Y1)*dx)/den;
                if(t>=-1e-10&&t<=1+1e-10&&u>=-1e-10&&u<=1+1e-10)add(a.X1+t*dx,a.Y1+t*dy,"交点",new[]{a.Layer,b.Layer});
            }
            if(endpoints)foreach(var l in near){add(l.X1,l.Y1,"端点",new[]{l.Layer});add(l.X2,l.Y2,"端点",new[]{l.Layer});}
            return result.OrderBy(p=>p.Distance).ThenBy(p=>p.X).ThenBy(p=>p.Y).ToList();
        }
        private static double D(double x,double y,double a,double b){return Math.Sqrt((x-a)*(x-a)+(y-b)*(y-b));}
        public static double Distance(double x,double y,DrawingStroke l)
        {
            double dx=l.X2-l.X1,dy=l.Y2-l.Y1,den=dx*dx+dy*dy;
            double t=den==0?0:Math.Max(0,Math.Min(1,((x-l.X1)*dx+(y-l.Y1)*dy)/den));
            return D(x,y,l.X1+t*dx,l.Y1+t*dy);
        }
        public static PrecisionPoint Snap(IEnumerable<DrawingStroke> lines,double x,double y,double radius,bool intersections,bool endpoints)
        {
            var near=lines.Where(l=>l!=null&&new[]{l.X1,l.Y1,l.X2,l.Y2}.All(StructuralLayoutWorkflow.Finite)&&
                Math.Min(l.X1,l.X2)<=x+radius&&Math.Max(l.X1,l.X2)>=x-radius&&
                Math.Min(l.Y1,l.Y2)<=y+radius&&Math.Max(l.Y1,l.Y2)>=y-radius&&Distance(x,y,l)<=radius).ToList();
            PrecisionPoint bestIntersection=null,bestEndpoint=null;
            if(intersections)
                for(int i=0;i<near.Count;i++)for(int j=i+1;j<near.Count;j++)
                {
                    var a=near[i];var b=near[j];double dx=a.X2-a.X1,dy=a.Y2-a.Y1,ex=b.X2-b.X1,ey=b.Y2-b.Y1;
                    double den=dx*ey-dy*ex;
                    if(Math.Abs(den)<=1e-12*Math.Sqrt((dx*dx+dy*dy)*(ex*ex+ey*ey)))continue;
                    double t=((b.X1-a.X1)*ey-(b.Y1-a.Y1)*ex)/den,u=((b.X1-a.X1)*dy-(b.Y1-a.Y1)*dx)/den;
                    if(t<-1e-10||t>1+1e-10||u<-1e-10||u>1+1e-10)continue;
                    double px=a.X1+t*dx,py=a.Y1+t*dy,d=D(x,y,px,py);
                    if(d<=radius&&(bestIntersection==null||d<bestIntersection.Distance))
                        bestIntersection=new PrecisionPoint{X=px,Y=py,Distance=d,Kind="交点"};
                }
            if(endpoints)
                foreach(var l in near)foreach(var p in new[]{new[]{l.X1,l.Y1},new[]{l.X2,l.Y2}})
                {
                    double d=D(x,y,p[0],p[1]);
                    if(d<=radius&&(bestEndpoint==null||d<bestEndpoint.Distance))
                        bestEndpoint=new PrecisionPoint{X=p[0],Y=p[1],Distance=d,Kind="端点"};
                }
            // Explicit intersection priority inside the capture aperture.
            return bestIntersection??bestEndpoint;
        }
        public static string LayerSuffix(string layer)
        {var s=(layer??"").ToUpperInvariant();return s.Split(new[]{'$','|'}).Last();}
        public static bool AxisLayer(string layer){return new[]{"A-GRID","S-AXIS","AXIS","轴网"}.Contains(LayerSuffix(layer));}
        public static bool WallLayer(string layer){return new[]{"A-WALL","WALL","墙体","墙线"}.Contains(LayerSuffix(layer));}
        private sealed class Ortho
        {public bool H;public double P,A,B;}
        private static Ortho Orthogonal(DrawingStroke l)
        {
            if(Math.Abs(l.Y2-l.Y1)<=0.01&&Math.Abs(l.X2-l.X1)>=1)
                return new Ortho{H=true,P=(l.Y1+l.Y2)/2,A=Math.Min(l.X1,l.X2),B=Math.Max(l.X1,l.X2)};
            if(Math.Abs(l.X2-l.X1)<=0.01&&Math.Abs(l.Y2-l.Y1)>=1)
                return new Ortho{H=false,P=(l.X1+l.X2)/2,A=Math.Min(l.Y1,l.Y2),B=Math.Max(l.Y1,l.Y2)};
            return null;
        }
        private static DrawingStroke Line(bool h,double p,double a,double b)
        {return h?new DrawingStroke{X1=a,Y1=p,X2=b,Y2=p}:new DrawingStroke{X1=p,Y1=a,X2=p,Y2=b};}
        public static List<DrawingStroke> Axes(IEnumerable<DrawingStroke> lines)
        {
            var o=lines.Select(Orthogonal).Where(x=>x!=null&&x.B-x.A>=500).ToList();
            var output=new List<DrawingStroke>();
            foreach(var group in o.GroupBy(x=>new{ x.H, P=Math.Round(x.P,2)}))
            {
                // Keep disjoint pieces disjoint; only coalesce overlapping collinear lines.
                double a=double.NaN,b=double.NaN;
                foreach(var l in group.OrderBy(x=>x.A))
                {
                    if(double.IsNaN(a)){a=l.A;b=l.B;}
                    else if(l.A<=b+0.01)b=Math.Max(b,l.B);
                    else{output.Add(Line(group.Key.H,group.First().P,a,b));a=l.A;b=l.B;}
                }
                output.Add(Line(group.Key.H,group.First().P,a,b));
            }
            return output;
        }
        public static List<WallTrace> Walls(IEnumerable<DrawingStroke> lines)
        {
            var o=lines.Select(Orthogonal).Where(x=>x!=null&&x.B-x.A>=50)
                .GroupBy(x=>new{x.H,P=Math.Round(x.P,2),A=Math.Round(x.A,2),B=Math.Round(x.B,2)}).Select(g=>g.First()).ToList();
            var results=new List<WallTrace>();
            for(int i=0;i<o.Count;i++)for(int j=i+1;j<o.Count;j++)
            {
                var x=o[i];var y=o[j];if(x.H!=y.H)continue;
                double thick=Math.Abs(x.P-y.P),a=Math.Max(x.A,y.A),b=Math.Min(x.B,y.B);
                if(thick<50||thick>500||b-a<50)continue;
                double lo=Math.Min(x.P,y.P),hi=Math.Max(x.P,y.P);
                // An intervening parallel edge makes this pair ambiguous.
                if(o.Any(z=>z.H==x.H&&z.P>lo+0.01&&z.P<hi-0.01&&Math.Min(z.B,b)-Math.Max(z.A,a)>=50))continue;
                results.Add(new WallTrace{Line=Line(x.H,(x.P+y.P)/2,a,b),Thickness=thick});
            }
            var merged=new List<WallTrace>();
            foreach(var group in results.GroupBy(x=>{
                var z=Orthogonal(x.Line);
                return new {z.H,P=Math.Round(z.P,2),T=Math.Round(x.Thickness,2)};
            }))
            {
                var intervals=group.Select(x=>Orthogonal(x.Line)).OrderBy(x=>x.A).ToList();
                double a=intervals[0].A,b=intervals[0].B,p=intervals[0].P;
                foreach(var z in intervals.Skip(1))
                {
                    if(z.A<=b+0.01)b=Math.Max(b,z.B);
                    else{merged.Add(new WallTrace{Line=Line(group.Key.H,p,a,b),Thickness=group.Key.T});a=z.A;b=z.B;}
                }
                merged.Add(new WallTrace{Line=Line(group.Key.H,p,a,b),Thickness=group.Key.T});
            }
            foreach(var x in merged)
            {
                var z=Orthogonal(x.Line);
                bool recurrent=merged.Count(t=>Math.Abs(t.Thickness-x.Thickness)<0.01)>=2;
                bool shorterThanThickness=z.B-z.A<=x.Thickness+0.01;
                x.NeedsReview=shorterThanThickness||(!recurrent&&z.B-z.A<1000);
                x.Issue=shorterThanThickness?"此段长度不大于墙厚，请对照原图辨认短墙或端部封口。":
                    x.NeedsReview?"短段的双线间距较少见，请对照原图核定类别。":"双边线几何候选，仍须对照原图核对。";
            }
            return merged;
        }
    }
}
