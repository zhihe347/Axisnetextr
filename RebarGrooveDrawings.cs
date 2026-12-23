using System;
using System.Collections.Generic;
using System.Linq;
using GuiDB;
using EB3DDB;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // Every connector puts the shallow recess first; later solids are bolt drills.
        // Read the exact cutter mesh, including corner compensation and actual orientation.
        public static List<double[]> CaptureGrooveTriangles(DbElement element)
        {
            if(element is EbLShapedPlate corner)
            {
                double height=corner.PlateHeight+2*(corner.GrooveExtension+corner.GrooveAxialOvercutMm);
                return ExtrudedGroove(corner.GetCutPts2D(corner.ConPts[0].Z-height/2),height);
            }
            List<Solid> cuts;
            if(element is EbStraightPlate a)cuts=a.GetDrawingCutSolids3D();
            else if(element is EbLShapedPlate b)cuts=b.GetCutSolids3D();
            else if(element is EbSlabPlate c)cuts=c.GetDrawingCutSolids3D();
            else if(element is EbVerticalLPlate d)cuts=d.GetDrawingCutSolids3D();
            else if(element is EbCoverPlate e)cuts=e.GetDrawingCutSolids3D();
            else return new List<double[]>();
            var result=new List<double[]>();var mesh=cuts.FirstOrDefault();
            if(mesh==null)return result;
            // EasyBIM interleaves position/normal; the rendering mesh negates model Y.
            for(int i=0;i+2<mesh.indexF.Length;i+=3)
            {
                var tri=new List<double>();
                for(int j=0;j<3;j++){var v=mesh.verticesF[2*mesh.indexF[i+j]];tri.AddRange(new[]{v.X,-v.Y,v.Z});}
                result.Add(tri.ToArray());
            }
            return result;
        }
        // Concave corner profiles may have no render index buffer until host tessellation.
        // Triangulate their existing cutter profile without changing its dimensions.
        private static List<double[]> ExtrudedGroove(List<DbPt> profile,double height)
        {
            var result=new List<double[]>();var polygon=profile.Select(v=>new[]{v.X,v.Y}).ToList();
            if(polygon.Count<3)return result;
            var order=Enumerable.Range(0,polygon.Count).ToList();if(Area2(polygon)<0)order.Reverse();
            Action<int,int,int,double> add=(a,b,c,z)=>result.Add(new[]{profile[a].X,profile[a].Y,z,profile[b].X,profile[b].Y,z,profile[c].X,profile[c].Y,z});
            Func<double[],double[],double[],double> cross=(a,b,c)=>(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]);
            double bottom=profile[0].Z;
            while(order.Count>2)
            {
                bool found=false;
                for(int i=0;i<order.Count;i++)
                {
                    int a=order[(i+order.Count-1)%order.Count],b=order[i],c=order[(i+1)%order.Count];
                    if(cross(polygon[a],polygon[b],polygon[c])<=0.0001)continue;
                    if(order.Any(k=>k!=a&&k!=b&&k!=c&&cross(polygon[a],polygon[b],polygon[k])>=0&&cross(polygon[b],polygon[c],polygon[k])>=0&&cross(polygon[c],polygon[a],polygon[k])>=0))continue;
                    add(a,b,c,bottom);add(a,b,c,bottom+height);order.RemoveAt(i);found=true;break;
                }
                if(!found)throw new InvalidOperationException("转角连接凹槽轮廓无效，无法生成定位图。");
            }
            for(int i=0;i<profile.Count;i++)
            {
                var a=profile[i];var b=profile[(i+1)%profile.Count];
                result.Add(new[]{a.X,a.Y,bottom,b.X,b.Y,bottom,b.X,b.Y,bottom+height});
                result.Add(new[]{a.X,a.Y,bottom,b.X,b.Y,bottom+height,a.X,a.Y,bottom+height});
            }
            return result;
        }
        public sealed class GrooveRegion
        {
            public string ConnectionUid,Face;
            public double Depth;
            public List<double[]> Points=new List<double[]>();
        }
        private static bool SameGroovePoint(double[] a,double[] b)
        {return Math.Abs(a[0]-b[0])<0.02&&Math.Abs(a[1]-b[1])<0.02;}
        private static double Area2(List<double[]> p)
        {return Enumerable.Range(0,p.Count).Sum(i=>p[i][0]*p[(i+1)%p.Count][1]-p[(i+1)%p.Count][0]*p[i][1]);}
        private static List<double[]> SimplifyGroove(List<double[]> p)
        {
            bool changed=true;
            while(changed&&p.Count>3)
            {
                changed=false;
                for(int i=0;i<p.Count;i++)
                {
                    var a=p[(i+p.Count-1)%p.Count];var b=p[i];var c=p[(i+1)%p.Count];
                    double cross=(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]);
                    double length=Math.Sqrt(Math.Pow(c[0]-a[0],2)+Math.Pow(c[1]-a[1],2));
                    if(Math.Abs(cross)<=0.005*Math.Max(1,length)){p.RemoveAt(i);changed=true;break;}
                }
            }
            return p;
        }
        private static double[] GrooveLocal(RebarMember m,double[] point)
        {
            var q=LocalPoint(m,point);double baseZ;
            if(grooveBaseCache==null||!grooveBaseCache.TryGetValue(m,out baseZ))
            {
                var parameters=string.IsNullOrWhiteSpace(m.DetailParameters)?new JObject():JObject.Parse(m.DetailParameters);
                baseZ=(double?)parameters[m.Kind=="wall"?"BotBaseElev":"Elevation"]??m.Geometry[2];
                if(grooveBaseCache!=null)grooveBaseCache[m]=baseZ;
            }
            q[2]=point[2]-baseZ;return q;
        }
        private static List<double[]> ClipGroove(List<double[]> polygon,List<double[]> boundary)
        {
            if(Area2(boundary)<0)boundary=boundary.AsEnumerable().Reverse().ToList();
            for(int i=0;i<boundary.Count&&polygon.Count>0;i++)
            {
                var a=boundary[i];var b=boundary[(i+1)%boundary.Count];
                Func<double[],double> side=q=>(b[0]-a[0])*(q[1]-a[1])-(b[1]-a[1])*(q[0]-a[0]);
                var output=new List<double[]>();var previous=polygon.Last();double before=side(previous);
                foreach(var current in polygon)
                {
                    double now=side(current);
                    if((now>=0)!=(before>=0)){double t=before/(before-now);output.Add(new[]{previous[0]+t*(current[0]-previous[0]),previous[1]+t*(current[1]-previous[1])});}
                    if(now>=0)output.Add(current);previous=current;before=now;
                }
                polygon=output;
            }
            return polygon;
        }
        [ThreadStatic] private static Dictionary<Tuple<RebarMember,RebarConnection>,List<GrooveRegion>> grooveBuildCache;
        [ThreadStatic] private static Dictionary<RebarMember,double> grooveBaseCache;
        public static List<GrooveRegion> GrooveRegions(RebarMember m,RebarConnection c)
        {
            var key=Tuple.Create(m,c);List<GrooveRegion> result;
            if(grooveBuildCache!=null&&grooveBuildCache.TryGetValue(key,out result))return result;
            result=ComputeGrooveRegions(m,c);if(grooveBuildCache!=null)grooveBuildCache[key]=result;return result;
        }
        private static List<GrooveRegion> ComputeGrooveRegions(RebarMember m,RebarConnection c)
        {
            var result=new List<GrooveRegion>();if(c.GrooveTriangles==null||c.GrooveTriangles.Count==0)return result;
            bool wall=m.Kind=="wall";double sign=1;
            var boundary=new List<double[]>{new[]{0.0,0.0},new[]{m.Width,0.0},new[]{m.Width,m.Height},new[]{0.0,m.Height}};
            if(!wall)
            {
                var shape=Enumerable.Range(0,4).Select(i=>LocalPoint(m,new[]{m.Geometry[3*i],m.Geometry[3*i+1],m.Geometry[3*i+2]})).ToList();
                sign=shape.Sum(v=>v[1])<0?-1:1;boundary=shape.Select(q=>new[]{q[0],sign*q[1]}).ToList();
            }
            var triangles=c.GrooveTriangles.Select(t=>Enumerable.Range(0,3).Select(i=>GrooveLocal(m,new[]{t[i*3],t[i*3+1],t[i*3+2]})).ToArray()).ToList();
            var vertices=triangles.SelectMany(v=>v).ToList();
            // Reject non-overlapping cutters before expensive loop stitching and clipping.
            if(vertices.Max(v=>v[0]) < -0.02 || vertices.Min(v=>v[0]) > m.Width+0.02)return result;
            if(wall && (vertices.Max(v=>v[2]) < -0.02 || vertices.Min(v=>v[2]) > m.Height+0.02 || vertices.Min(v=>v[1])>m.Thickness/2+0.02 || vertices.Max(v=>v[1])< -m.Thickness/2-0.02))return result;
            for(int face=0;face<2;face++)
            {
                // Sample just inside the concrete to avoid a coplanar cutter cap.
                double plane=wall?(face==0?m.Thickness/2-0.001:-m.Thickness/2+0.001):(face==0?-0.001:-m.Thickness+0.001);
                int axis=wall?1:2;var segments=new List<Tuple<double[],double[]>>();
                foreach(var triangle in triangles)
                {
                    var hits=new List<double[]>();
                    for(int i=0;i<3;i++)
                    {
                        var a=triangle[i];var b=triangle[(i+1)%3];double da=a[axis]-plane,db=b[axis]-plane;
                        if((da>0)==(db>0))continue;double t=da/(da-db);
                        double xx=a[0]+t*(b[0]-a[0]),yy=wall?a[2]+t*(b[2]-a[2]):sign*(a[1]+t*(b[1]-a[1]));
                        var q=new[]{xx,yy};if(!hits.Any(v=>SameGroovePoint(v,q)))hits.Add(q);
                    }
                    if(hits.Count==2&&!SameGroovePoint(hits[0],hits[1]))segments.Add(Tuple.Create(hits[0],hits[1]));
                }
                while(segments.Count>0)
                {
                    var loop=new List<double[]>{segments[0].Item1,segments[0].Item2};segments.RemoveAt(0);
                    while(!SameGroovePoint(loop[0],loop.Last()))
                    {
                        int ix=segments.FindIndex(v=>SameGroovePoint(v.Item1,loop.Last())||SameGroovePoint(v.Item2,loop.Last()));
                        if(ix<0)break;var seg=segments[ix];loop.Add(SameGroovePoint(seg.Item1,loop.Last())?seg.Item2:seg.Item1);segments.RemoveAt(ix);
                    }
                    if(!SameGroovePoint(loop[0],loop.Last()))throw new InvalidOperationException("凹槽轮廓未闭合："+c.Uid);
                    loop.RemoveAt(loop.Count-1);loop=SimplifyGroove(ClipGroove(loop,boundary));
                    if(loop.Count<3||Math.Abs(Area2(loop))<1)continue;
                    double depth=(double?)JObject.Parse(c.Parameters)["GrooveDepth"]??0;
                    result.Add(new GrooveRegion{ConnectionUid=c.Uid,Face=wall?(face==0?"面 A":"面 B"):(face==0?"顶面":"底面"),Depth=depth,Points=loop});
                }
            }
            return result;
        }
        private static void DrawMemberGrooves(Sheet sheet,RebarProject p,RebarMember m,Dictionary<string,string> codes)
        {
            // Actual intersection, rather than centre proximity, assigns a shared recess to each panel.
            var regions=p.Model.Connections.Where(c=>c.FloorId==m.FloorId||(string.IsNullOrEmpty(c.FloorId)&&c.Floor==m.Floor)).SelectMany(c=>GrooveRegions(m,c)).ToList();
            int f=0;
            foreach(var face in regions.GroupBy(r=>r.Face))
            {
                double x=f*(m.Width+2200),y=-m.Height-4800;DrawPanelFace(sheet,m,x,y,false);
                ViewTitle(sheet,x,y-900,face.Key+" 凹槽定位图",m.Width);
                var xs=new List<double>{0,m.Width};var ys=new List<double>{0,m.Height};int label=0;
                foreach(var region in face)
                {
                    string prior=sheet.LineRole;sheet.LineRole="凹槽";
                    for(int i=0;i<region.Points.Count;i++){var a=region.Points[i];var b=region.Points[(i+1)%region.Points.Count];sheet.Line(x+a[0],y+a[1],x+b[0],y+b[1]);}
                    sheet.LineRole=prior;
                    double left=region.Points.Min(v=>v[0]),right=region.Points.Max(v=>v[0]),bottom=region.Points.Min(v=>v[1]),top=region.Points.Max(v=>v[1]);
                    xs.Add(left);xs.Add(right);ys.Add(bottom);ys.Add(top);
                    double tx=x+m.Width+350,ty=y+m.Height-label*240;
                    sheet.Line(x+(left+right)/2,y+(bottom+top)/2,tx-60,ty);
                    sheet.Text(tx,ty,codes[region.ConnectionUid]+" 槽 "+N(right-left)+"×"+N(top-bottom)+" 深"+N(region.Depth),65);label++;
                }
                var xx=xs.Select(v=>Math.Round(v,2)).Distinct().OrderBy(v=>v).ToArray();var yy=ys.Select(v=>Math.Round(v,2)).Distinct().OrderBy(v=>v).ToArray();
                for(int i=1;i<xx.Length;i++)sheet.Dimension(x+xx[i-1],y,x+xx[i],y,-230);
                for(int i=1;i<yy.Length;i++)sheet.Dimension(x,y+yy[i-1],x,y+yy[i],-300,true);
                sheet.Dimension(x,y,x+m.Width,y,-540);sheet.Dimension(x,y,x,y+m.Height,-650,true);f++;
            }
        }
    }
}
