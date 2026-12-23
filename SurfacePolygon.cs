using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Media3D;

namespace Axisnetextr
{
    // Project onto the dominant plane, without assuming horizontal floor plates.
    internal static class SurfacePolygon
    {
        private static int Plane(IList<Point3D> p)
        {
            if(p==null||p.Count<3)throw new InvalidDataException("曲面边界缺少顶点。");
            Vector3D normal=new Vector3D();
            for(int i=2;i<p.Count;i++)normal+=Vector3D.CrossProduct(p[i-1]-p[0],p[i]-p[0]);
            if(!(normal.LengthSquared>0))throw new InvalidDataException("面边界退化或自交。");
            return Math.Abs(normal.Z)>=Math.Max(Math.Abs(normal.X),Math.Abs(normal.Y)) ? 2 :
                Math.Abs(normal.X)>Math.Abs(normal.Y)?0:1;
        }
        private static double U(Point3D p,int plane)=>plane==0?p.Y:p.X;
        private static double V(Point3D p,int plane)=>plane==2?p.Y:p.Z;

        // Scan faces keep their own vertex indices, so only measured vertices
        // participate in the report. Ear clipping also handles concave OBJ faces.
        internal static List<int> Triangulate(IList<Point3D> p)
        {
            int plane=Plane(p);
            double Cross(int i,int j,int k)=>
                (U(p[j],plane)-U(p[i],plane))*(V(p[k],plane)-V(p[i],plane))-
                (V(p[j],plane)-V(p[i],plane))*(U(p[k],plane)-U(p[i],plane));
            double area=0;
            for(int i=2;i<p.Count;i++)area+=Cross(0,i-1,i);
            var order=Enumerable.Range(0,p.Count).ToList();
            if(area<0)order.Reverse();
            var result=new List<int>();
            while(order.Count>2)
            {
                bool cut=false;
                for(int j=0;j<order.Count;j++)
                {
                    int a=order[(j+order.Count-1)%order.Count],b=order[j],c=order[(j+1)%order.Count];
                    double turn=Cross(a,b,c);
                    if(turn<0)continue;
                    if(turn>0)
                    {
                        if(order.Any(k=>k!=a&&k!=b&&k!=c&&Cross(a,b,k)>=0&&Cross(b,c,k)>=0&&Cross(c,a,k)>=0))continue;
                        result.Add(a);result.Add(b);result.Add(c);
                    }
                    order.RemoveAt(j);cut=true;break;
                }
                if(!cut)throw new InvalidDataException("无法剖分面边界，请检查重合点或交叉边。");
            }
            if(result.Count==0)throw new InvalidDataException("面边界没有有效面积。");
            return result;
        }

        // The reference surface may have several openings. Split into strips
        // at all vertex abscissas; alternate inside/outside across sorted edges.
        // Interpolate in 3D to preserve the face plane and opening jambs.
        internal static void Append(List<List<Point3D>> loops,List<float> xyz,List<int> indices)
        {
            if(loops==null||loops.Count==0||loops.Any(r=>r==null||r.Count<3))
                throw new InvalidDataException("实体面边界不完整。");
            int plane=Plane(loops[0]);
            int start=indices.Count;
            void Vertex(Point3D p)
            {
                indices.Add(xyz.Count/3);
                xyz.Add((float)p.X);xyz.Add((float)p.Y);xyz.Add((float)p.Z);
            }
            void Triangle(Point3D a,Point3D b,Point3D c)
            {
                if(Vector3D.CrossProduct(b-a,c-a).LengthSquared<=0)return;
                Vertex(a);Vertex(b);Vertex(c);
            }
            if(loops.Count==1&&loops[0].Count==3)
            {
                Triangle(loops[0][0],loops[0][1],loops[0][2]);return;
            }
            var cuts=loops.SelectMany(r=>r).Select(p=>U(p,plane)).Distinct().OrderBy(t=>t).ToArray();
            var edges=new List<(Point3D A,Point3D B,double Lo,double Hi)>();
            foreach(var ring in loops)
            for(int i=0;i<ring.Count;i++)
            {
                var a=ring[i];var b=ring[(i+1)%ring.Count];
                double la=U(a,plane),lb=U(b,plane);
                if(la<lb)edges.Add((a,b,la,lb));
                else if(lb<la)edges.Add((b,a,lb,la));
            }
            for(int k=1;k<cuts.Length;k++)
            {
                double lo=cuts[k-1],hi=cuts[k];
                var hits=new List<(double V,Point3D L,Point3D R)>();
                foreach(var e in edges)
                {
                    if(e.Lo>lo||e.Hi<hi)continue;
                    var d=e.B-e.A;
                    var l=e.Lo==lo?e.A:e.A+d*((lo-e.Lo)/(e.Hi-e.Lo));
                    var r=e.Hi==hi?e.B:e.A+d*((hi-e.Lo)/(e.Hi-e.Lo));
                    hits.Add(((V(l,plane)+V(r,plane))/2,l,r));
                }
                if(hits.Count%2!=0)throw new InvalidDataException("存在未闭合的实体面。");
                hits.Sort((a,b)=>a.V.CompareTo(b.V));
                for(int i=1;i<hits.Count;i+=2)
                {
                    var a=hits[i-1];var b=hits[i];
                    Triangle(a.L,a.R,b.R);Triangle(a.L,b.R,b.L);
                }
            }
            if(indices.Count==start)throw new InvalidDataException("实体面没有有效面积。");
        }
    }
}
