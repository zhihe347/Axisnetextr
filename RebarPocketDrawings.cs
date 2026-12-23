using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // A blind pocket can exist in the finished concrete even when there is no
        // linked connector. Work in the same local coordinates as the three views.
        // A rectangular floor alone cannot distinguish a pocket from a stepped face.
        internal static List<GrooveRegion> NativePockets(RebarMember member,List<double[][]> mesh,List<GrooveRegion> annotated)
        {
            const double eps = 0.001;
            double thickness=member.Thickness;
            var result=new List<GrooveRegion>();
            var flats=mesh.Where(tri=>tri[0][2]>eps && tri[0][2]<thickness-eps &&
                tri.All(q=>Math.Abs(q[2]-tri[0][2])<=eps))
                .GroupBy(tri=>Math.Round(tri.Average(q=>q[2]),3));
            foreach(var level in flats)
            foreach(var patch in SurfacePatches(level.ToList()))
            {
                var pts=patch.SelectMany(t=>t).ToList();
                double x0=pts.Min(q=>q[0]),x1=pts.Max(q=>q[0]),y0=pts.Min(q=>q[1]),y1=pts.Max(q=>q[1]);
                if(x0<=eps || y0<=eps || x1>=member.Width-eps || y1>=member.Height-eps)continue;
                double width=x1-x0,height=y1-y0,z=level.Key;
                if(width<=eps || height<=eps)continue;
                double area=width*height;
                if(!SameArea(patch.Sum(t=>Math.Abs(Area2(t.ToList()))/2),area))continue;
                var footprint=PocketBox(x0,y0,x1,y1);
                bool OpenFrom(double face)
                {
                    // An exterior skin, inclined filler or second ledge inside the
                    // pocket disqualifies this simple rectangular dimension rule.
                    double lo=Math.Min(face,z),hi=Math.Max(face,z);
                    foreach(var triangle in mesh)
                    {
                        if(triangle.All(q=>q[2]<=lo+eps) && face!=lo ||
                            triangle.All(q=>q[2]>=hi-eps) && face!=hi)continue;
                        if(triangle.All(q=>q[2]<lo-eps) || triangle.All(q=>q[2]>hi+eps))continue;
                        if(triangle.All(q=>Math.Abs(q[2]-z)<eps))continue;
                        if(Math.Abs(Area2(triangle.ToList()))<=eps*eps)continue;
                        var clipped=ClipGroove(triangle.ToList(),footprint);
                        if(clipped.Count>=3 && Math.Abs(Area2(clipped))>eps*eps)return false;
                    }
                    // Require four complete side faces extending to the same skin.
                    bool Side(int axis,double at,double start,double end)
                    {
                        var box=PocketBox(start,lo,end,hi);
                        double covered=0;
                        foreach(var triangle in mesh.Where(t=>t.All(q=>Math.Abs(q[axis]-at)<=eps)))
                        {
                            var projected=triangle.Select(q=>new[]{q[1-axis],q[2]}).ToList();
                            var clipped=ClipGroove(projected,box);
                            if(clipped.Count>=3) covered+=Math.Abs(Area2(clipped))/2;
                        }
                        return SameArea(covered,(end-start)*(hi-lo));
                    }
                    return Side(0,x0,y0,y1) && Side(0,x1,y0,y1) && Side(1,y0,x0,x1) && Side(1,y1,x0,x1);
                }
                bool front=OpenFrom(0),back=OpenFrom(thickness);
                if(front==back)continue;
                string faceName=member.Kind=="wall" ? (front?"面 A":"面 B") : (front?"顶面":"底面");
                if(annotated.Any(r=>r.Face==faceName && r.Points.Count>=3 &&
                    Math.Abs(Area2(ClipGroove(r.Points,footprint)))>eps*eps))continue;
                result.Add(new GrooveRegion { Face=faceName, Depth=front?z:thickness-z, Points=footprint });
            }
            return result.OrderBy(p=>p.Face,StringComparer.Ordinal).ThenBy(p=>p.Points[0][1])
                .ThenBy(p=>p.Points[0][0]).ToList();
        }

        private static bool SameArea(double actual,double expected) =>
            Math.Abs(actual-expected)<=Math.Max(1e-5,expected*1e-7);

        private static List<double[]> PocketBox(double x0,double y0,double x1,double y1) =>
            new List<double[]>{new[]{x0,y0},new[]{x1,y0},new[]{x1,y1},new[]{x0,y1}};

        private static IEnumerable<List<double[][]>> SurfacePatches(List<double[][]> faces)
        {
            var atPoint=Enumerable.Range(0,faces.Count).SelectMany(i=>faces[i].Select(v=>new{i,key=PointKey(v)}))
                .ToLookup(a=>a.key,a=>a.i);
            var used=new HashSet<int>();
            for(int start=0;start<faces.Count;start++)
            {
                if(!used.Add(start))continue;
                var stack=new Stack<int>();
                var patch=new List<double[][]>();
                stack.Push(start);
                while(stack.Count>0)
                {
                    var face=faces[stack.Pop()];
                    patch.Add(face);
                    foreach(var pt in face)
                        foreach(int j in atPoint[PointKey(pt)]) if(used.Add(j))stack.Push(j);
                }
                yield return patch;
            }
        }

        private static void DrawPocketSchedule(Sheet sheet,RebarMember member,List<GrooveRegion> pockets,GrooveRegion cut)
        {
            if(pockets.Count==0)return;
            double x=member.Width+1320,y=-1470;
            const double rowHeight=155;
            var widths=new[]{390.0,435,390,390,380,440,440};
            double total=widths.Sum();
            sheet.Text(x,y+95,"矩形凹槽    主视图左下角定位    mm",75);
            string old=sheet.LineRole;
            sheet.LineRole="凹槽";
            void Row(int row,params string[] values)
            {
                double at=x,top=y-row*rowHeight;
                for(int i=0;i<values.Length;i++)
                {
                    sheet.Text(at+42,top-rowHeight+45,values[i],62.5);
                    at+=widths[i];
                }
                sheet.Line(x,top,x+total,top);
            }
            Row(0,"编号","开口面","宽","高","深","左距","底距");
            int index=0;
            foreach(var pocket in pockets)
            {
                var lo=pocket.Points[0];var hi=pocket.Points[2];
                double w=hi[0]-lo[0],h=hi[1]-lo[1];
                string id="槽"+(++index);
                Row(index,id,pocket.Face,N(w),N(h),N(pocket.Depth),N(lo[0]),N(lo[1]));
                if(w>=225 && h>=140)sheet.Text((lo[0]+hi[0])/2-55,(lo[1]+hi[1])/2-30,id,62.5);
            }
            double bottom=y-(index+1)*rowHeight;
            sheet.Line(x,bottom,x+total,bottom);
            sheet.Line(x,bottom,x,y);
            foreach(double width in widths){x+=width;sheet.Line(x,bottom,x,y);}
            sheet.LineRole=old;
            if(cut==null)return;
            double start=member.Width+2*member.Thickness+3000;
            bool near=cut.Face=="面 A" || cut.Face=="顶面";
            double end=start+member.Thickness,atZ=near?start+cut.Depth:end-cut.Depth;
            sheet.Dimension(start,member.Height,atZ,member.Height,250);
            sheet.Dimension(atZ,member.Height,end,member.Height,250);
        }
    }
}
