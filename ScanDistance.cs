using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Axisnetextr
{
    // Distances refer to the supplied meshes, in millimetres. Registration is an
    // input, not an inferred translation. The result is unsigned by construction.
    public static class ScanDistance
    {
        private struct V
        {
            public double X,Y,Z;
            public V(double x,double y,double z){X=x;Y=y;Z=z;}
            public double this[int i]=>i==0?X:i==1?Y:Z;
            public static V operator +(V a,V b)=>new V(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
            public static V operator -(V a,V b)=>new V(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
            public static V operator *(V a,double f)=>new V(a.X*f,a.Y*f,a.Z*f);
            public double Dot(V b)=>X*b.X+Y*b.Y+Z*b.Z;
            public double Squared=>Dot(this);
            public static V Min(V a,V b)=>new V(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z));
            public static V Max(V a,V b)=>new V(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z));
        }

        private sealed class Branch
        {
            internal V Min,Max;
            internal int Start,End;
            internal Branch Left,Right;
            internal double Bound(V p)
            {
                var delta=p-V.Max(Min,V.Min(Max,p));
                return delta.Squared;
            }
        }
        private sealed class Mesh
        {
            private readonly float[] xyz;
            private readonly int[] faces,order;
            private readonly V[] center;
            private readonly Branch tree;
            private readonly CancellationToken cancel;
            private V Vertex(int i)=>new V(xyz[i*3],xyz[i*3+1],xyz[i*3+2]);
            internal Mesh(float[] vertices,int[] triangles,CancellationToken token)
            {
                Validate(vertices,triangles,true);
                xyz=vertices;faces=triangles;cancel=token;
                order=Enumerable.Range(0,faces.Length/3).ToArray();
                center=new V[order.Length];
                for(int i=0;i<order.Length;i++)
                    center[i]=(Vertex(faces[3*i])+Vertex(faces[3*i+1])+Vertex(faces[3*i+2]))*(1.0/3);
                tree=Build(0,order.Length);
            }
            private Branch Build(int lo,int hi)
            {
                cancel.ThrowIfCancellationRequested();
                var node=new Branch { Start=lo,End=hi,Min=Vertex(faces[3*order[lo]]),Max=Vertex(faces[3*order[lo]]) };
                for(int i=lo;i<hi;i++)
                for(int j=0;j<3;j++)
                {
                    var v=Vertex(faces[3*order[i]+j]);
                    node.Min=V.Min(node.Min,v);node.Max=V.Max(node.Max,v);
                }
                if(hi-lo<=10)return node;
                var d=node.Max-node.Min;
                int axis=d.Z>Math.Max(d.X,d.Y)?2:d.Y>d.X?1:0;
                int mid=lo+(hi-lo)/2;
                Array.Sort(order,lo,hi-lo,Comparer<int>.Create((a,b)=>center[a][axis].CompareTo(center[b][axis])));
                node.Left=Build(lo,mid);node.Right=Build(mid,hi);
                return node;
            }
            private static double Segment(V p,V a,V b)
            {
                var v=b-a;
                double t=v.Squared==0?0:Math.Min(1,Math.Max(0,(p-a).Dot(v)/v.Squared));
                return (p-(a+v*t)).Squared;
            }
            private static double Triangle(V p,V a,V b,V c)
            {
                V ab=b-a,ac=c-a,ap=p-a;
                double d1=ab.Dot(ap),d2=ac.Dot(ap);
                if(d1<=0 && d2<=0)return ap.Squared;
                V bp=p-b;
                double d3=ab.Dot(bp),d4=ac.Dot(bp);
                if(d3>=0 && d4<=d3)return bp.Squared;
                double vc=d1*d4-d3*d2;
                if(vc<=0 && d1>=0 && d3<=0 && d1>d3)return (ap-ab*(d1/(d1-d3))).Squared;
                V cp=p-c;
                double d5=ab.Dot(cp),d6=ac.Dot(cp);
                if(d6>=0 && d5<=d6)return cp.Squared;
                double vb=d5*d2-d1*d6;
                if(vb<=0 && d2>=0 && d6<=0 && d2>d6)return (ap-ac*(d2/(d2-d6))).Squared;
                double va=d3*d6-d5*d4;
                if(va<=0 && d4>=d3 && d5>=d6 && d4-d3+d5-d6>0)
                    return (bp-(c-b)*((d4-d3)/(d4-d3+d5-d6))).Squared;
                double sum=va+vb+vc;
                if(!(sum>0))return Math.Min(Segment(p,a,b),Math.Min(Segment(p,a,c),Segment(p,b,c)));
                return (ap-ab*(vb/sum)-ac*(vc/sum)).Squared;
            }
            private double Visit(Branch node,V p,double best)
            {
                if(node.Left==null)
                {
                    for(int i=node.Start;i<node.End && best>0;i++)
                    {
                        int j=order[i]*3;
                        best=Math.Min(best,Triangle(p,Vertex(faces[j]),Vertex(faces[j+1]),Vertex(faces[j+2])));
                    }
                    return best;
                }
                double a=node.Left.Bound(p),b=node.Right.Bound(p);
                if(a<b)
                {
                    if(a<best)best=Visit(node.Left,p,best);
                    if(b<best)best=Visit(node.Right,p,best);
                }
                else
                {
                    if(b<best)best=Visit(node.Right,p,best);
                    if(a<best)best=Visit(node.Left,p,best);
                }
                return best;
            }
            internal double Distance(V point)=>Math.Sqrt(Visit(tree,point,double.PositiveInfinity));
        }
        private static void Validate(float[] xyz,int[] indices,bool faces)
        {
            if(xyz==null || xyz.Length<3 || xyz.Length%3!=0 || xyz.Any(v=>float.IsInfinity(v)||float.IsNaN(v)))
                throw new InvalidDataException("缺少有效的三维坐标。");
            if(indices==null || (faces && indices.Length==0) || indices.Length%3!=0 || indices.Any(i=>i<0 || i>=xyz.Length/3))
                throw new InvalidDataException("三角面为空或顶点编号越界。");
        }
        public static float[] Measure(float[] samples,float[] vertices,int[] triangles,CancellationToken cancel)
        {
            Validate(samples,Array.Empty<int>(),false);
            var mesh=new Mesh(vertices,triangles,cancel);
            var result=new float[samples.Length/3];
            for(int i=0;i<result.Length;i++)
            {
                if((i&255)==0)cancel.ThrowIfCancellationRequested();
                result[i]=(float)mesh.Distance(new V(samples[3*i],samples[3*i+1],samples[3*i+2]));
                if(float.IsInfinity(result[i])||float.IsNaN(result[i]))throw new InvalidDataException("坐标量级异常，请核对扫描单位。");
            }
            return result;
        }
        private static string Encode(Array a)
        {
            var bytes=new byte[Buffer.ByteLength(a)];
            Buffer.BlockCopy(a,0,bytes,0,bytes.Length);
            return Convert.ToBase64String(bytes);
        }
        public static string Report(ScanMeshData scan,ScanMeshData model,double limit,bool yUp,double millimetresPerUnit,
            string template,CancellationToken token)
        {
            if(!(limit>0)||double.IsInfinity(limit)||!(millimetresPerUnit>0)||double.IsInfinity(millimetresPerUnit))
                throw new ArgumentException("色标上限和扫描比例必须为正数。");
            var samples=scan.Vertices.ToArray();
            var faces=scan.Triangles.ToArray();
            Validate(samples,faces,false);
            for(int i=0;i<samples.Length;i+=3)
            {
                double x=samples[i],y=samples[i+1],z=samples[i+2];
                samples[i]=(float)(x*millimetresPerUnit);
                samples[i+1]=(float)((yUp?-z:y)*millimetresPerUnit);
                samples[i+2]=(float)((yUp?y:z)*millimetresPerUnit);
            }
            var vertices=model.Vertices.ToArray();
            var triangles=model.Triangles.ToArray();
            var distances=Measure(samples,vertices,triangles,token);
            token.ThrowIfCancellationRequested();
            var html=new StringBuilder(template);
            if(!template.Contains("{DISTANCES}"))throw new InvalidDataException("扫描报告模板与插件版本不一致。");
            html.Replace("{LIMIT}",limit.ToString("R",CultureInfo.InvariantCulture));
            html.Replace("{SCANAXIS}",yUp?"Y":"Z");
            html.Replace("{UNITFACTOR}",millimetresPerUnit.ToString("R",CultureInfo.InvariantCulture));
            html.Replace("{SCANVERTS}",Encode(samples));html.Replace("{SCANTRIS}",Encode(faces));
            html.Replace("{BIMVERTS}",Encode(vertices));html.Replace("{BIMTRIS}",Encode(triangles));
            html.Replace("{DISTANCES}",Encode(distances));
            return html.ToString();
        }
    }
}
