using System;
using System.Collections.Generic;
using System.Linq;
namespace Axisnetextr
{
    public static class PlanRegionRecognition
    {
        private sealed class Node {public double X,Y;public List<int> Neighbours=new List<int>();}
        private static double Cross(double x,double y,double a,double b){return x*b-y*a;}
        public static double Area(double[] points){double a=0;for(int i=0;i<points.Length;i+=2){int j=(i+2)%points.Length;a+=points[i]*points[j+1]-points[j]*points[i+1];}return a/2;}
        public static bool Contains(double[] points,double x,double y)
        {bool inside=false;for(int i=0,j=points.Length-2;i<points.Length;j=i,i+=2)if((points[i+1]>y)!=(points[j+1]>y)&&x<(points[j]-points[i])*(y-points[i+1])/(points[j+1]-points[i+1])+points[i])inside=!inside;return inside;}
        public static List<double[]> Faces(IEnumerable<DrawingStroke> input)
        {
            var lines=input.Where(l=>new[]{l.X1,l.Y1,l.X2,l.Y2}.All(StructuralLayoutWorkflow.Finite)&&Math.Abs(l.X2-l.X1)+Math.Abs(l.Y2-l.Y1)>0.01).ToList();
            if(lines.Count>3000)throw new InvalidOperationException("闭合区域搜索线段较多，请先缩小楼层范围或选择围边对象。");
            var cuts=lines.Select(l=>new List<double>{0,1}).ToList();
            for(int i=0;i<lines.Count;i++)for(int j=i+1;j<lines.Count;j++)
            {
                var a=lines[i];var b=lines[j];double dx=a.X2-a.X1,dy=a.Y2-a.Y1,ex=b.X2-b.X1,ey=b.Y2-b.Y1,den=Cross(dx,dy,ex,ey);
                if(Math.Abs(den)>1e-9){double t=Cross(b.X1-a.X1,b.Y1-a.Y1,ex,ey)/den,u=Cross(b.X1-a.X1,b.Y1-a.Y1,dx,dy)/den;if(t>=-1e-9&&t<=1+1e-9&&u>=-1e-9&&u<=1+1e-9){cuts[i].Add(Math.Max(0,Math.Min(1,t)));cuts[j].Add(Math.Max(0,Math.Min(1,u)));}}
                else if(Math.Abs(Cross(b.X1-a.X1,b.Y1-a.Y1,dx,dy))<.01)
                {
                    double aa=dx*dx+dy*dy,bb=ex*ex+ey*ey;
                    foreach(var q in new[]{new[]{b.X1,b.Y1},new[]{b.X2,b.Y2}}){double t=((q[0]-a.X1)*dx+(q[1]-a.Y1)*dy)/aa;if(t>0&&t<1)cuts[i].Add(t);}
                    foreach(var q in new[]{new[]{a.X1,a.Y1},new[]{a.X2,a.Y2}}){double u=((q[0]-b.X1)*ex+(q[1]-b.Y1)*ey)/bb;if(u>0&&u<1)cuts[j].Add(u);}
                }
            }
            var nodes=new List<Node>();Func<double,double,int> node=(x,y)=>{int k=nodes.FindIndex(n=>Math.Abs(n.X-x)<.01&&Math.Abs(n.Y-y)<.01);if(k>=0)return k;nodes.Add(new Node{X=x,Y=y});return nodes.Count-1;};
            for(int i=0;i<lines.Count;i++){var line=lines[i];var c=cuts[i].Distinct().OrderBy(t=>t).ToList();for(int j=1;j<c.Count;j++){int a=node(line.X1+(line.X2-line.X1)*c[j-1],line.Y1+(line.Y2-line.Y1)*c[j-1]),b=node(line.X1+(line.X2-line.X1)*c[j],line.Y1+(line.Y2-line.Y1)*c[j]);if(a==b)continue;if(!nodes[a].Neighbours.Contains(b))nodes[a].Neighbours.Add(b);if(!nodes[b].Neighbours.Contains(a))nodes[b].Neighbours.Add(a);}}
            bool prune=true;while(prune){prune=false;for(int i=0;i<nodes.Count;i++)if(nodes[i].Neighbours.Count==1){int j=nodes[i].Neighbours[0];nodes[j].Neighbours.Remove(i);nodes[i].Neighbours.Clear();prune=true;}}
            foreach(var n in nodes)n.Neighbours=n.Neighbours.OrderBy(k=>Math.Atan2(nodes[k].Y-n.Y,nodes[k].X-n.X)).ToList();
            var used=new HashSet<string>();var faces=new List<double[]>();
            for(int i=0;i<nodes.Count;i++)foreach(int j in nodes[i].Neighbours)
            {
                if(used.Contains(i+":"+j))continue;int a=i,b=j;var path=new List<int>();bool closed=false;
                for(int steps=0;steps<nodes.Count*4+4;steps++)
                {
                    if(used.Contains(a+":"+b))break;used.Add(a+":"+b);path.Add(a);var neighbours=nodes[b].Neighbours;int k=neighbours.IndexOf(a);if(k<0)break;int c=neighbours[(k+neighbours.Count-1)%neighbours.Count];a=b;b=c;if(a==i&&b==j){closed=true;break;}
                }
                if(closed&&path.Count>=3&&path.Distinct().Count()==path.Count){var polygon=path.SelectMany(k=>new[]{nodes[k].X,nodes[k].Y}).ToArray();if(Area(polygon)>1)faces.Add(polygon);}
            }
            return faces;
        }
        public static double[] Pick(IEnumerable<DrawingStroke> lines,double x,double y)
        {return Faces(lines).Where(f=>Contains(f,x,y)).OrderBy(f=>Area(f)).FirstOrDefault();}
    }
    public sealed class DrawingQualityIssue
    {
        public string Message {get;set;}
        public bool HasLocation {get;set;}
        public double X {get;set;}
        public double Y {get;set;}
        public override string ToString(){return Message;}
    }
    public static class DrawingQuality
    {
        public static bool Intersects(DrawingImportProblem issue,double[] scope)
        {
            var r=issue.Bounds;if(r==null||r.Length!=4||!r.All(StructuralLayoutWorkflow.Finite)||r[2]<=r[0]||r[3]<=r[1])return true;
            return r[2]>=scope[0]&&r[0]<=scope[2]&&r[3]>=scope[1]&&r[1]<=scope[3];
        }
        public static List<DrawingQualityIssue> Inspect(DrawingSheet sheet)
        {
            var result=(sheet.ImportProblems??new List<DrawingImportProblem>()).Select(x=>new DrawingQualityIssue{Message="导入 · "+x.Layer+"："+x.Message,X=x.X,Y=x.Y,HasLocation=x.HasLocation}).ToList();var seen=new HashSet<string>();
            foreach(var l in sheet.Lines)
            {
                if(!new[]{l.X1,l.Y1,l.X2,l.Y2}.All(StructuralLayoutWorkflow.Finite)){result.Add(new DrawingQualityIssue{Message="非有限坐标线段，需检查原图导出。"});continue;}
                double length=Math.Sqrt((l.X1-l.X2)*(l.X1-l.X2)+(l.Y1-l.Y2)*(l.Y1-l.Y2));
                string a=Math.Round(l.X1,3)+","+Math.Round(l.Y1,3),b=Math.Round(l.X2,3)+","+Math.Round(l.Y2,3);string key=l.Layer+"|"+(string.CompareOrdinal(a,b)<0?a+"|"+b:b+"|"+a);
                if(!seen.Add(key))result.Add(new DrawingQualityIssue{HasLocation=true,X=l.X1,Y=l.Y1,Message="同图层重复线；识别时可去重，原图保留。"});
                if(length<1)result.Add(new DrawingQualityIssue{HasLocation=true,X=l.X1,Y=l.Y1,Message="短于 1 图纸单位的碎线；请结合单位核对，未自动删除。"});
            }
            if(sheet.Labels.Count==0)result.Add(new DrawingQualityIssue{Message="没有可读取文字；无法从文字提取门窗编号和标高。"});
            if(!sheet.Lines.Any(l=>DrawingPrecision.AxisLayer(l.Layer)))result.Add(new DrawingQualityIssue{Message="未找到标准轴网图层，可点选轴线校准自定义来源。"});
            if(!sheet.Lines.Any(l=>DrawingPrecision.WallLayer(l.Layer)))result.Add(new DrawingQualityIssue{Message="未找到标准墙线图层，可点选墙边校准自定义来源。"});
            return result;
        }
    }
}
