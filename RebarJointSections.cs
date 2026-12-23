using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        // Horizontal and vertical slices come from the same captured solids as the
        // member views. The crop shows context, never infers a structural connection.
        private sealed class SectionSource
        {
            internal double[] Min, Max;
            internal List<double[]> Faces;
            internal static SectionSource From(List<double[]> faces)
            {
                if(faces==null || faces.Count==0) return null;
                var source=new SectionSource { Faces=faces, Min=new[]{double.MaxValue,double.MaxValue,double.MaxValue},
                    Max=new[]{double.MinValue,double.MinValue,double.MinValue} };
                foreach(var face in faces)
                {
                    if(face==null || face.Length!=9) return null;
                    for(int i=0;i<9;i++)
                    {
                        double v=face[i];
                        if(!RebarWorkflow.Finite(v)) return null;
                        int k=i%3;
                        if(v<source.Min[k])source.Min[k]=v;
                        if(v>source.Max[k])source.Max[k]=v;
                    }
                }
                for(int k=0;k<3;k++)if(source.Max[k]-source.Min[k]<0.001)return null;
                return source;
            }
        }

        private sealed class JointSection
        {
            internal string Code,PlateCode,Floor,FloorId,Uid;
            internal int LongAxis;
            internal double[] Size;
            internal List<double[]> Plan=new List<double[]>(),Vertical=new List<double[]>();
        }

        // Clip section lines to a local viewing area without closing the crop with
        // artificial edges. Coordinate 4 identifies the plate (1) or concrete (0).
        private static void SliceJoint(SectionSource source,double[] origin,int a,int b,int normal,
            double halfWidth,double halfHeight,bool plate,List<double[]> output)
        {
            if(origin[normal]<source.Min[normal]||origin[normal]>=source.Max[normal])return;
            var perimeter=plate ? null : new List<double[]>();
            foreach(var face in source.Faces)
            {
                double offset=origin[normal];
                if((face[normal]>offset)==(face[3+normal]>offset) && (face[normal]>offset)==(face[6+normal]>offset))continue;
                var line=new double[5];
                int n=0;
                for(int i=0;i<9;i+=3)
                {
                    int j=(i+3)%9;
                    double u=face[i+normal]-offset,v=face[j+normal]-offset;
                    if((u>0)==(v>0))continue;
                    double t=u/(u-v);
                    line[n++]=face[i+a]-origin[a]+t*(face[j+a]-face[i+a]);
                    line[n++]=face[i+b]-origin[b]+t*(face[j+b]-face[i+b]);
                }
                if(n!=4)continue;
                perimeter?.Add((double[])line.Clone());
                double start=0,end=1;
                for(int k=0;k<2;k++)
                {
                    double bound=k==0?halfWidth:halfHeight;
                    double delta=line[k+2]-line[k];
                    if(Math.Abs(delta)<1e-8){if(Math.Abs(line[k])>bound)end=-1;continue;}
                    double left=(-bound-line[k])/delta,right=(bound-line[k])/delta;
                    start=Math.Max(start,Math.Min(left,right));end=Math.Min(end,Math.Max(left,right));
                }
                if(start>=end)continue;
                for(int k=0;k<2;k++)
                {
                    double delta=line[k+2]-line[k];
                    double initial=line[k];
                    line[k]=initial+start*delta;
                    line[k+2]=initial+end*delta;
                }
                if(Math.Abs(line[0]-line[2])+Math.Abs(line[1]-line[3])<.01)continue;
                if(line[0]>line[2]||(line[0]==line[2]&&line[1]>line[3]))
                {double x=line[0],y=line[1]; line[0]=line[2];line[1]=line[3];line[2]=x;line[3]=y;}
                line[4]=plate?1:0;
                output.Add(line);
            }
            // Intersect hatch lines with the uncut boundary so an edge cropped by
            // the frame does not create a false solid. Skip any open scanline.
            if (perimeter==null||perimeter.Count<3) return;
            double pitch=Math.Max(47,(halfWidth+halfHeight)/24);
            for (double k=-halfWidth-halfHeight+pitch*.37;k<halfWidth+halfHeight;k+=pitch)
            {
                var hits=new List<double>();
                foreach (var edge in perimeter)
                {
                    double d0=edge[1]-edge[0]-k,d1=edge[3]-edge[2]-k;
                    if((d0>0)!=(d1>0))hits.Add(edge[0]+(edge[2]-edge[0])*d0/(d0-d1));
                }
                if(hits.Count%2!=0)continue;
                hits.Sort();
                for (int i=0;i<hits.Count;i+=2)
                {
                    double lo=Math.Max(hits[i],Math.Max(-halfWidth,-halfHeight-k));
                    double hi=Math.Min(hits[i+1],Math.Min(halfWidth,halfHeight-k));
                    if(hi-lo>1)output.Add(new[]{lo,lo+k,hi,hi+k,-1.0});
                }
            }
        }

        private static List<JointSection> JointSections(RebarProject project,Dictionary<string,string> plates)
        {
            var result=new List<JointSection>();
            if(!project.Model.Connections.Any(v=>v.SurfaceTriangles?.Count>0))return result;
            var sources=project.Model.Members.GroupBy(m=>m.FloorId).Select(g=>new {
                Id=g.Key,Name=g.First().Floor,
                Parts=g.Select(m=>SectionSource.From(m.SurfaceTriangles)).Where(t=>t!=null).ToList()
            }).ToList();
            foreach(var c in project.Model.Connections.OrderBy(v=>v.Uid,StringComparer.Ordinal))
            {
                var plate=SectionSource.From(c.SurfaceTriangles);
                if(plate==null)continue;
                var floor=sources.FirstOrDefault(f=>string.IsNullOrEmpty(c.FloorId)?f.Name==c.Floor:f.Id==c.FloorId);
                if(floor==null || floor.Parts.Count==0)continue;
                var size=Enumerable.Range(0,3).Select(i=>plate.Max[i]-plate.Min[i]).ToArray();
                var center=Enumerable.Range(0,3).Select(i=>(plate.Min[i]+plate.Max[i])/2).ToArray();
                double radius=Math.Max(250,size.Max()*.5+150);
                // A vertical plate should be seen edge-on in the vertical section.
                int axis=size[2]<Math.Min(size[0],size[1]) ? (size[0]>=size[1]?0:1) : (size[0]<size[1]?0:1);
                var node=new JointSection {PlateCode=plates[c.Uid],LongAxis=axis,Size=size,Floor=floor.Name,FloorId=floor.Id,Uid=c.Uid};
                void Cut(SectionSource part,bool isPlate)
                {
                    SliceJoint(part,center,0,1,2,radius,radius,isPlate,node.Plan);
                    SliceJoint(part,center,axis,2,1-axis,radius,radius,isPlate,node.Vertical);
                }
                Cut(plate,true);
                foreach(var part in floor.Parts)
                {
                    if(Enumerable.Range(0,3).Any(i=>part.Max[i]<center[i]-radius || part.Min[i]>center[i]+radius))continue;
                    Cut(part,false);
                }
                MergeSection(node.Plan);
                MergeSection(node.Vertical);
                // Partial or empty cuts are not a substitute for a node drawing.
                if(!node.Plan.Any(l=>l[4]==1)||!node.Vertical.Any(l=>l[4]==1)||
                    !node.Plan.Concat(node.Vertical).Any(l=>l[4]==0))continue;
                string Key(IEnumerable<double[]> lines)=>string.Join("|",lines.Select(PointKey).Distinct().OrderBy(v=>v,StringComparer.Ordinal));
                node.Code=TypeCode(project,RebarWorkflow.Hash(node.PlateCode+"/"+axis+"/"+PointKey(size)+"/"+Key(node.Plan)+"/"+Key(node.Vertical)),"JD");
                result.Add(node);
            }
            return result;
        }

        private static void DrawNode(Sheet detail,List<JointSection> group,int total)
        {
            var node=group.First();
            var sheet=new Sheet{FloorId=detail.FloorId,Title=detail.Title,PlotScale=10};
            double u=sheet.PlotScale,r=Math.Max(250,node.Size.Max()*.5+150);
            double advance=2*r+48*u;
            void View(List<double[]> lines,double x,string label)
            {
                foreach(var line in lines.OrderBy(l=>l[4]))
                {
                    sheet.LineRole=line[4]>0?"钢板":line[4]<0?"剖面填充":"剖切";
                    sheet.Line(x+line[0],line[1],x+line[2],line[3]);
                }
                sheet.LineRole="图框";
                sheet.Rect(x-r,-r,2*r,2*r);
                sheet.Text(x-r,r+6*u,label,3.2*u);
                var edges=lines.Where(l=>l[4]>0).ToList();
                double left=edges.Min(l=>Math.Min(l[0],l[2])),right=edges.Max(l=>Math.Max(l[0],l[2]));
                double bottom=edges.Min(l=>Math.Min(l[1],l[3])),top=edges.Max(l=>Math.Max(l[1],l[3]));
                if(right-left>=10*u)sheet.Dimension(x+left,bottom,x+right,bottom,-(bottom+r+8*u));
                if(top-bottom>=10*u)sheet.Dimension(x+left,bottom,x+left,top,-(left+r+8*u),true);
                if(Math.Min(right-left,top-bottom)<10*u)
                {
                    double px=x+(left+right)*.5,py=(top+bottom)*.5;
                    double endX=x+r*.33,endY=r*.72;
                    sheet.LineRole="平面引线";
                    sheet.Line(px,py,endX,endY);
                    sheet.Line(endX,endY,x+r*.91,endY);
                    sheet.Text(endX,endY+2*u,node.PlateCode,2.65*u);
                }
            }
            View(node.Plan,0,"水平剖面  X-Y");
            View(node.Vertical,advance,node.LongAxis==0?"竖向剖面  X-Z":"竖向剖面  Y-Z");
            sheet.Text(-r,r+17*u,node.Code+"    "+node.PlateCode+"    连接节点剖面",4*u);
            sheet.Text(-r,-r-19*u,"剖切位置为钢板包围盒中心。尺寸为剖面内钢板投影，孔位见 "+node.PlateCode+"。",2.7*u);
            var page=new DrawingPage { Code=node.Code,Title="节点剖面",State="构造待核",
                Floor=string.Join("、",group.Select(q=>q.Floor).Distinct()),Quantity=group.Count,Total=total,
                Specification="钢板 "+node.PlateCode, TargetIds=group.Select(q=>q.Uid).ToArray() };
            FinishDetail(sheet,0,page);
            detail.BeginBlock();
            AppendScaledDetail(detail,sheet);
        }
    }
}
