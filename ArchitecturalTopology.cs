using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Axisnetextr
{
    // A logical wall may contain openings; solid wall traces remain source evidence.
    public static class ArchitecturalTopology
    {
        private sealed class Gap
        {
            public ArchitecturalItem A,B;
            public bool H;
            public double P,Lo,Hi;
            public List<DrawingLabel> Labels=new List<DrawingLabel>();
        }
        private static bool Horizontal(double[] g){return Math.Abs(g[3]-g[1])<=1;}
        private static double[] G(ArchitecturalItem w){return ArchitecturalWorkflow.Points(w.Coordinates);}
        private static string Line(bool h,double p,double a,double b)
        {return string.Join(",",(h?new[]{a,p,b,p}:new[]{p,a,p,b}).Select(n=>n.ToString("R",CultureInfo.InvariantCulture)));}
        private const string DoorPrefixes = "BLM|DYM|TLM|DK|FM|JM|DM|HM|GM|M";
        private const string OpeningPrefixes = DoorPrefixes + "|BYC|TC|C";
        private static string NormalizeMark(string text)
        {return Regex.Replace((text??string.Empty).ToUpperInvariant(), @"\s+", "");}
        private static Match Mark(string text)
        {return Regex.Match(NormalizeMark(text), @"(?<![A-Z0-9])(?:" + OpeningPrefixes + @")[-－]?(\d{2})['’]?(\d{2})(?!\d)");}
        private static bool DoorLabel(string text)
        {
            return Regex.IsMatch(NormalizeMark(text), @"^(?:(?:" + DoorPrefixes + @")(?![A-Z])|防火门|甲级门|乙级门|丙级门)");
        }
        private static string OpeningTypeForLabel(string text){return DoorLabel(text)?"Door":"Window";}
        public static List<ArchitecturalItem> Reconstruct(DrawingSource source,IEnumerable<ArchitecturalItem> input,IEnumerable<DrawingLabel> labels,IEnumerable<DrawingStroke> wallEdges=null)
        {
            var walls=input.ToList();var result=walls.ToList();var sourceLabels=labels.ToList();
            var edges=(wallEdges??Enumerable.Empty<DrawingStroke>()).Select(e=>new[]{e.X1-source.BaseX.Value,e.Y1-source.BaseY.Value,e.X2-source.BaseX.Value,e.Y2-source.BaseY.Value}).ToList();
            var marks=sourceLabels.Where(l=>Mark(l.Text).Success).Select(l=>new DrawingLabel{X=l.X-source.BaseX.Value,Y=l.Y-source.BaseY.Value,Text=l.Text}).ToList();
            var incompleteMarks=sourceLabels.Where(l=>Regex.IsMatch(NormalizeMark(l.Text), @"^(?:" + OpeningPrefixes + @")[-－]?\d{1,3}$")).ToList();
            var eligible=walls.Where(w=>(w.Kind=="墙体"||w.Kind=="待核墙线")&&w.Thickness.HasValue&&G(w).Length==4).ToList();
            var gaps=new List<Gap>();
            var junctions=new List<Gap>();
            var unnumbered=new List<Gap>();
            foreach(var a in eligible)
            {
                var g=G(a);bool h=Horizontal(g);if(!h&&Math.Abs(g[2]-g[0])>1)continue;int along=h?0:1,n=1-along;double end=Math.Max(g[along],g[along+2]);
                var next=eligible.Where(b=>b!=a&&Math.Abs(b.Thickness.Value-a.Thickness.Value)<=1).Select(b=>new{Item=b,Points=G(b)})
                    .Where(b=>Math.Abs(b.Points[n]-g[n])<=1&&Math.Abs(b.Points[n+2]-g[n])<=1&&Math.Min(b.Points[along],b.Points[along+2])>end+1)
                    .OrderBy(b=>Math.Min(b.Points[along],b.Points[along+2])).FirstOrDefault();
                if(next==null)continue;double start=Math.Min(next.Points[along],next.Points[along+2]);
                var gap=new Gap{A=a,B=next.Item,H=h,P=g[n],Lo=end,Hi=start};
                var crossings=eligible.Where(w=>w!=a&&w!=next.Item&&w.Kind=="墙体").Where(w=>{
                    var z=G(w);if(Horizontal(z)==h)return false;double c=z[along];
                    return Math.Abs(c-(start+end)/2)<=1&&Math.Abs((start-end)-w.Thickness.Value)<=1&&Math.Min(z[n],z[n+2])-a.Thickness.Value/2<=g[n]+1&&Math.Max(z[n],z[n+2])+a.Thickness.Value/2>=g[n]-1;
                }).ToList();
                if(crossings.Count==1){junctions.Add(gap);continue;}
                Func<double,bool> cap=at=>CoversJamb(edges,along,n,at,gap.P,a.Thickness.Value);
                var leftFace=JunctionJamb(eligible,along,gap.P,a.Thickness.Value,end,1);
                var rightFace=JunctionJamb(eligible,along,gap.P,a.Thickness.Value,start,-1);
                if(leftFace.HasValue&&cap(leftFace.Value))gap.Lo=leftFace.Value;
                if(rightFace.HasValue&&cap(rightFace.Value))gap.Hi=rightFace.Value;
                if(gap.Hi-gap.Lo<=HostTolerance||CrossesGap(eligible,a,next.Item,h,gap.P,gap.Lo,gap.Hi))continue;
                foreach(var label in marks)
                {
                    var m=Mark(label.Text);double width=int.Parse(m.Groups[1].Value)*100;
                    double pos=h?label.X:label.Y,perp=h?label.Y:label.X;
                    if(width>0&&Math.Abs(width-(gap.Hi-gap.Lo))<=Math.Max(50,width*.05)+1&&pos>=gap.Lo-Math.Min(300,width*.25)&&pos<=gap.Hi+Math.Min(300,width*.25)&&Math.Abs(perp-g[n])<=Math.Max(600,a.Thickness.Value*2))gap.Labels.Add(label);
                }
                if(gap.Labels.Count>0)gaps.Add(gap);
                else if(gap.Hi-gap.Lo>=300&&gap.Hi-gap.Lo<=4000&&a.Kind=="墙体"&&next.Item.Kind=="墙体")
                {
                    // Both jamb caps must close the wall thickness. Mere collinearity is not evidence of an opening.
                    if(cap(gap.Lo)&&cap(gap.Hi))unnumbered.Add(gap);
                }
            }
            var accepted=gaps.Where(g=>g.Labels.Count==1&&gaps.Count(other=>other.Labels.Contains(g.Labels[0]))==1).ToList();
            // Resolve unique numbered gaps before testing nearby labels for conflicts.
            // A label assigned to a different opening must not suppress an unnumbered gap.
            var assignedMarks=new HashSet<DrawingLabel>(accepted.Select(g=>g.Labels[0]));
            unnumbered.RemoveAll(g=>marks.Any(l=>!assignedMarks.Contains(l)&&
                (g.H?l.X:l.Y)>=g.Lo-100&&(g.H?l.X:l.Y)<=g.Hi+100&&Math.Abs((g.H?l.Y:l.X)-g.P)<=600));
            unnumbered.RemoveAll(g=>incompleteMarks.Any(l=>{
                double x=l.X-source.BaseX.Value,y=l.Y-source.BaseY.Value;
                return (g.H?x:y)>=g.Lo-100&&(g.H?x:y)<=g.Hi+100&&Math.Abs((g.H?y:x)-g.P)<=600;
            }));
            var parents=eligible.ToDictionary(w=>w.Id,w=>w.Id);Func<string,string> root=null;root=id=>parents[id]==id?id:root(parents[id]);
            foreach(var gap in accepted.Concat(unnumbered).Concat(junctions))parents[root(gap.B.Id)]=root(gap.A.Id);
            var parentObjects=new Dictionary<string,ArchitecturalItem>();
            foreach(var group in eligible.GroupBy(w=>root(w.Id)).ToList())
            {
                var parts=group.ToList();var w=parts[0];
                if(parts.Count>1)
                {
                    var g=G(w);bool h=Horizontal(g);int a=h?0:1;double lo=parts.Min(p=>Math.Min(G(p)[a],G(p)[a+2])),hi=parts.Max(p=>Math.Max(G(p)[a],G(p)[a+2]));
                    w.SolidSegments=parts.SelectMany(p=>p.SolidSegments!=null&&p.SolidSegments.Count>0?p.SolidSegments:new List<string>{p.Coordinates}).ToList();
                    w.Coordinates=Line(h,g[1-a],lo,hi);w.Kind="墙体";w.Evidence+="；按同厚共线墙段、唯一门窗编号或相交墙实体覆盖重建逻辑墙，原实体墙段另存。";
                    foreach(var part in parts.Skip(1))result.Remove(part);
                }
                foreach(var part in parts)parentObjects[part.Id]=w;
            }
            foreach(var gap in accepted)
            {
                var label=gap.Labels[0];var m=Mark(label.Text);var parent=parentObjects[gap.A.Id];
                result.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(source),Kind="门窗洞口",Label=m.Value,OpeningType=OpeningTypeForLabel(m.Value),Sill=DoorLabel(m.Value)?0:(double?)null,Coordinates=Line(gap.H,gap.P,gap.Lo,gap.Hi),ParentId=parent.Id,Height=int.Parse(m.Groups[2].Value)*100,RecognitionIssue="",Evidence="开口两侧同厚共线墙段＋唯一门窗编号；洞宽按墙端点实测，洞高由编号推测，随本层统一核对。"});
            }
            var used=new HashSet<DrawingLabel>(accepted.Select(g=>g.Labels[0]));
            foreach(var gap in unnumbered)
                result.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(source),Kind="门窗洞口",Label="无编号门洞 "+(unnumbered.IndexOf(gap)+1),Coordinates=Line(gap.H,gap.P,gap.Lo,gap.Hi),ParentId=parentObjects[gap.A.Id].Id,OpeningType="Door",Sill=0,Evidence="同厚共线墙段及两端贯穿墙厚的封口线；按本项目规则识别为门洞，洞宽实测，洞底为本层底标高，仅洞高待填写。"});
            foreach(var label in marks.Where(l=>!used.Contains(l)))
            {
                var mark=Mark(label.Text);double width=int.Parse(mark.Groups[1].Value)*100;if(width<=0)continue;
                var candidates=result.Where(w=>w.Kind=="墙体").Select(w=>new{Wall=w,Points=G(w)}).Where(w=>w.Points.Length==4).Select(w=>new{w.Wall,w.Points,H=Horizontal(w.Points)})
                    .Where(w=>w.H||Math.Abs(w.Points[2]-w.Points[0])<=1)
                    .Where(w=>{int a=w.H?0:1;double v=w.H?label.X:label.Y,n=w.H?label.Y:label.X;return Math.Abs(n-w.Points[1-a])<=600&&v-width/2>=Math.Min(w.Points[a],w.Points[a+2])-1&&v+width/2<=Math.Max(w.Points[a],w.Points[a+2])+1;}).ToList();
                // A text-only location is a visible exception, never an automatic correction.
                if(candidates.Count==1)
                {
                    var c=candidates[0];double pos=c.H?label.X:label.Y;
                    result.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(source),Kind="门窗洞口",Label=mark.Value,OpeningType=OpeningTypeForLabel(mark.Value),Sill=DoorLabel(mark.Value)?0:(double?)null,Coordinates=Line(c.H,c.Points[c.H?1:0],pos-width/2,pos+width/2),ParentId=c.Wall.Id,Height=int.Parse(mark.Groups[2].Value)*100,RecognitionIssue="洞口位置仅有文字投影依据，请在图上核对位置。",Evidence="唯一候选墙已关联；未取得明确的开口端点，位置仍待核。"});
                }
                else
                {
                    // Keep the unresolved label visible; do not silently drop it.
                    result.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(source),Kind="门窗洞口",Label=mark.Value,OpeningType=OpeningTypeForLabel(mark.Value),Sill=DoorLabel(mark.Value)?0:(double?)null,Coordinates=Line(true,label.Y,label.X-width/2,label.X+width/2),Height=int.Parse(mark.Groups[2].Value)*100,RecognitionIssue="门窗所属墙不唯一或未找到，请定位核对。",Evidence="门窗编号存在，尚未确定所属墙；虚线仅为待定位标记。"});
                }
            }
            foreach(var label in incompleteMarks)
            {
                double x=label.X-source.BaseX.Value,y=label.Y-source.BaseY.Value;
                result.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(source),Kind="门窗洞口",Label=label.Text,OpeningType=OpeningTypeForLabel(label.Text),Sill=DoorLabel(label.Text)?0:(double?)null,Coordinates=Line(true,y,x-100,x+100),RecognitionIssue="门窗编号不完整，请核对原图或门窗表；标记线不代表洞宽。",Evidence="保留原图不完整编号，未推定尺寸及所属墙。"});
            }
            RepairJunctions(result);
            result.RemoveAll(JunctionFragments(result).Contains);
            return result;
        }
        public static int RecoverOpenings(DrawingSource source,List<ArchitecturalItem> items,DrawingSheet sheet)
        {
            if(sheet==null||sheet.FileHash!=source.FileHash)throw new InvalidOperationException("请先打开与本层记录一致的原图。");
            var r=source.Scope;
            var edges=sheet.Lines.Where(l=>(string.IsNullOrEmpty(source.WallLayer)?DrawingPrecision.WallLayer(l.Layer):string.Equals(l.Layer,source.WallLayer,StringComparison.OrdinalIgnoreCase))&&l.X1>=r[0]&&l.X1<=r[2]&&l.X2>=r[0]&&l.X2<=r[2]&&l.Y1>=r[1]&&l.Y1<=r[3]&&l.Y2>=r[1]&&l.Y2<=r[3]).ToList();
            var traces=DrawingPrecision.Walls(edges).Select(t=>new ArchitecturalItem{SourceId=source.Id,Kind=t.NeedsReview?"待核墙线":"墙体",Thickness=t.Thickness,Coordinates=string.Join(",",new[]{t.Line.X1-source.BaseX.Value,t.Line.Y1-source.BaseY.Value,t.Line.X2-source.BaseX.Value,t.Line.Y2-source.BaseY.Value}.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)))}).ToList();
            var found=Reconstruct(source,traces,sheet.Labels.Where(l=>l.X>=r[0]&&l.X<=r[2]&&l.Y>=r[1]&&l.Y<=r[3]),edges);
            int count=0;
            foreach(var opening in found.Where(o=>o.Kind=="门窗洞口"))
            {
                bool pending=NeedsAttention(opening);
                var g=G(opening);int axis=Horizontal(g)?0:1,n=1-axis;double lo=Math.Min(g[axis],g[axis+2]),hi=Math.Max(g[axis],g[axis+2]);
                // Existing (including excluded) openings take precedence over a new recognition pass.
                var existing=items.Where(o=>o.SourceId==source.Id&&o.Kind=="门窗洞口"&&(!pending||NormalizeMark(o.Label)==NormalizeMark(opening.Label))).Where(o=>{
                    var z=Segment(o);
                    return z!=null&&Math.Abs(z[n]-g[n])<=HostTolerance&&Math.Abs(z[n+2]-g[n])<=HostTolerance&&
                        Math.Min(hi,Math.Max(z[axis],z[axis+2]))-Math.Max(lo,Math.Min(z[axis],z[axis+2]))>HostTolerance;
                }).ToList();
                if(existing.Count>0)
                {
                    var match=existing.Count==1?existing[0]:null;
                    if(match!=null&&!match.Excluded&&!pending&&IsDoor(opening)&&
                        (match.Label??"").StartsWith("无编号门洞 ")&&IsDoor(match)&&Mark(opening.Label).Success&&
                        TryProjectOpening(Segment(match),g,HostTolerance,out _)&&TryProjectOpening(g,Segment(match),HostTolerance,out _))
                    {
                        match.Label=opening.Label;match.Height=match.Height??opening.Height;match.Reviewed=false;
                        match.Evidence+="；从原图补认门洞编号，已有尺寸予以保留。";count++;
                    }
                    continue;
                }
                if((opening.Label??"").StartsWith("无编号门洞")){int number=1;while(items.Any(o=>o.SourceId==source.Id&&o.Label=="无编号门洞 "+number))number++;opening.Label="无编号门洞 "+number;}
                var parents=items.Where(w=>IsHostWall(w,source.Id)&&TryProjectOpening(g,Segment(w),HostTolerance,out _)).ToList();
                opening.ParentId=null;
                if(parents.Count==1)opening.ParentId=parents[0].Id;
                else if(!pending&&parents.Count==0)TryAttachOpening(items,source.Id,opening,opening.Coordinates,null,true,false);
                if(opening.ParentId==null&&string.IsNullOrWhiteSpace(opening.RecognitionIssue))
                    opening.RecognitionIssue="补查发现洞口，当前楼层未找到唯一所属墙，请核对。";
                opening.Reviewed=false;items.Add(opening);count++;
            }
            return count;
        }
        public static void AttachDoor(DrawingSource source,List<ArchitecturalItem> items,ArchitecturalItem door)
        {
            if(!TryAttachOpening(items, source.Id, door, door.Coordinates, null, true))
                throw new InvalidOperationException("未找到唯一的所属墙或可合并的同厚墙段。请沿墙中心线点选洞口两端，或核对两侧墙段。");
            door.SourceId=source.Id;door.SourceRevision=ArchitecturalWorkflow.SourceRevision(source);
            door.Kind="门窗洞口";door.OpeningType="Door";door.Sill=0;
            if(!items.Contains(door))items.Add(door);
        }

        public static void RedrawOpening(List<ArchitecturalItem> items, ArchitecturalItem opening, string coordinates)
        {
            if(TryAttachOpening(items, opening.SourceId, opening, coordinates, null, false))return;
            opening.Coordinates=coordinates;
            opening.ParentId=null;
            opening.Reviewed=false;
        }

        public static bool SetOpeningWall(List<ArchitecturalItem> items, ArchitecturalItem opening, ArchitecturalItem wall)
        {
            return wall!=null&&TryAttachOpening(items, opening.SourceId, opening, opening.Coordinates, wall, false);
        }

        private const double HostTolerance = 1;

        private static bool IsHostWall(ArchitecturalItem wall, string sourceId)
        {return wall.SourceId==sourceId&&wall.Kind=="墙体"&&!wall.Excluded;}

        private static double[] Segment(ArchitecturalItem item)
        {
            try{var points=G(item);return points.Length==4?points:null;}
            catch(InvalidOperationException){return null;}
        }

        private static bool TryProjectOpening(double[] opening, double[] wall, double offsetLimit, out double[] aligned)
        {
            aligned=null;
            if(opening==null||wall==null||!StructuralLayoutWorkflow.Finite(offsetLimit))return false;
            double dx=wall[2]-wall[0],dy=wall[3]-wall[1];
            double length=Math.Sqrt(dx*dx+dy*dy);
            if(length<=HostTolerance)return false;
            double ux=dx/length,uy=dy/length;
            double x0=opening[0]-wall[0],y0=opening[1]-wall[1];
            double x1=opening[2]-wall[0],y1=opening[3]-wall[1];
            double s0=x0*ux+y0*uy,s1=x1*ux+y1*uy;
            double n0=y0*ux-x0*uy,n1=y1*ux-x1*uy;
            double span=Math.Abs(s1-s0);
            if(span<=HostTolerance||Math.Min(s0,s1)<-HostTolerance||Math.Max(s0,s1)>length+HostTolerance||
                Math.Max(Math.Abs(n0),Math.Abs(n1))>offsetLimit||Math.Abs(n0-n1)>Math.Max(HostTolerance,span*.04))return false;
            aligned=new[]{wall[0]+s0*ux,wall[1]+s0*uy,wall[0]+s1*ux,wall[1]+s1*uy};
            return true;
        }

        public static string OpeningHostIssue(ArchitecturalItem opening, IEnumerable<ArchitecturalItem> items)
        {
            var walls=items.Where(w=>IsHostWall(w, opening.SourceId));
            var parent=walls.FirstOrDefault(w=>w.Id==opening.ParentId);
            if(parent==null)return "洞口所属建筑墙尚未关联。";
            var geometry=Segment(opening);
            if(TryProjectOpening(geometry, Segment(parent), HostTolerance, out _))return null;
            // Older projects may link the opening to one jamb of a uniquely matching split wall.
            var pairs=SplitHosts(walls.ToList(),geometry, false);
            if(pairs.Count==1&&(pairs[0].Wall==parent||pairs[0].Other==parent))return null;
            return "洞口方向、位置或长度与所属墙不符，请重画洞口或重新点选所属墙。";
        }

        private sealed class OpeningHost
        {
            public ArchitecturalItem Wall,Other;
            public double[] Aligned,WallGeometry;
        }

        private static bool TryAttachOpening(List<ArchitecturalItem> items, string sourceId, ArchitecturalItem opening,
            string coordinates, ArchitecturalItem selectedWall, bool includePendingJambs, bool allowOffset=true)
        {
            var geometry=ArchitecturalWorkflow.Points(coordinates);
            if(geometry.Length!=4)return false;
            var walls=items.Where(w=>IsHostWall(w,sourceId)).ToList();
            var fits=new List<OpeningHost>();
            foreach(var wall in walls)
            {
                var segment=Segment(wall);
                double offset=allowOffset?Math.Max(HostTolerance,wall.Thickness.GetValueOrDefault()/2):HostTolerance;
                if(TryProjectOpening(geometry,segment,offset,out var aligned))
                    fits.Add(new OpeningHost{Wall=wall,Aligned=aligned,WallGeometry=segment});
            }
            var onAxis=fits.Where(f=>TryProjectOpening(geometry,f.WallGeometry,HostTolerance,out _)).ToList();
            if(onAxis.Count==0)
            {
                if(includePendingJambs)walls.AddRange(items.Where(w=>w.SourceId==sourceId&&w.Kind=="待核墙线"&&!w.Excluded));
                var split=SplitHosts(walls.Where(w=>w.Thickness>0).ToList(),geometry,allowOffset);
                fits.AddRange(split);
                onAxis.AddRange(split.Where(f=>TryProjectOpening(geometry,f.WallGeometry,HostTolerance,out _)));
            }
            if(onAxis.Count>0)fits=onAxis;
            if(selectedWall!=null)fits=fits.Where(f=>f.Wall==selectedWall||f.Other==selectedWall).ToList();
            else if(onAxis.Count>1&&!string.IsNullOrEmpty(opening.ParentId))
            {
                var current=onAxis.Where(f=>f.Wall.Id==opening.ParentId||f.Other?.Id==opening.ParentId).ToList();
                if(current.Count==1)fits=current;
            }
            if(fits.Count!=1)return false;
            var fit=fits[0];
            var parent=fit.Wall;
            if(fit.Other!=null)
            {
                var other=fit.Other;
                parent.SolidSegments=(parent.SolidSegments?.Count>0?parent.SolidSegments:new List<string>{parent.Coordinates})
                    .Concat(other.SolidSegments?.Count>0?other.SolidSegments:new List<string>{other.Coordinates}).ToList();
                parent.Coordinates=Coordinates(fit.WallGeometry);parent.Kind="墙体";parent.Reviewed=false;
                foreach(var dependent in items.Where(o=>o.SourceId==sourceId&&o.ParentId==other.Id))
                {dependent.ParentId=parent.Id;dependent.Reviewed=false;}
                items.Remove(other);
            }
            opening.Coordinates=Coordinates(fit.Aligned);opening.ParentId=parent.Id;opening.Reviewed=false;
            return true;
        }

        private static string Coordinates(IEnumerable<double> geometry)
        {return string.Join(",",geometry.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));}

        private static List<OpeningHost> SplitHosts(List<ArchitecturalItem> walls, double[] geometry, bool allowOffset)
        {
            var fits=new List<OpeningHost>();
            if(geometry==null)return fits;
            bool h=Math.Abs(geometry[2]-geometry[0])>=Math.Abs(geometry[3]-geometry[1]);
            int a=h?0:1,n=1-a;
            double lo=Math.Min(geometry[a],geometry[a+2]),hi=Math.Max(geometry[a],geometry[a+2]);
            var runs=walls.Select(w=>new{Wall=w,Points=Segment(w)})
                .Where(w=>w.Points!=null&&Math.Abs(w.Points[n]-w.Points[n+2])<=HostTolerance)
                .Select(w=>new{w.Wall,Centre=w.Points[n],Lo=Math.Min(w.Points[a],w.Points[a+2]),Hi=Math.Max(w.Points[a],w.Points[a+2])})
                .Where(w=>w.Hi-w.Lo>HostTolerance).ToList();
            var left=runs.Where(w=>Math.Abs(w.Hi-lo)<=HostTolerance||
                (w.Wall.Thickness>0&&Math.Abs(JunctionJamb(walls,a,w.Centre,w.Wall.Thickness.Value,w.Hi,1).GetValueOrDefault(double.NaN)-lo)<=HostTolerance)).ToList();
            var right=runs.Where(w=>Math.Abs(w.Lo-hi)<=HostTolerance||
                (w.Wall.Thickness>0&&Math.Abs(JunctionJamb(walls,a,w.Centre,w.Wall.Thickness.Value,w.Lo,-1).GetValueOrDefault(double.NaN)-hi)<=HostTolerance)).ToList();
            foreach(var first in left)foreach(var second in right)
            {
                var firstThickness=first.Wall.Thickness;var secondThickness=second.Wall.Thickness;
                bool sameThickness=firstThickness.HasValue&&secondThickness.HasValue?
                    firstThickness>0&&secondThickness>0&&Math.Abs(firstThickness.Value-secondThickness.Value)<=HostTolerance:
                    !allowOffset&&!firstThickness.HasValue&&!secondThickness.HasValue;
                if(first.Wall==second.Wall||second.Lo-first.Hi<=HostTolerance||
                    Math.Abs(first.Centre-second.Centre)>HostTolerance||!sameThickness)continue;
                var line=h?new[]{first.Lo,first.Centre,second.Hi,first.Centre}:new[]{first.Centre,first.Lo,first.Centre,second.Hi};
                double offset=allowOffset?Math.Max(HostTolerance,firstThickness.GetValueOrDefault()/2):HostTolerance;
                if(TryProjectOpening(geometry,line,offset,out var aligned)&&!CrossesGap(walls,first.Wall,second.Wall,h,first.Centre,lo,hi))
                    fits.Add(new OpeningHost{Wall=first.Wall,Other=second.Wall,WallGeometry=line,Aligned=aligned});
            }
            return fits;
        }

        private static double? JunctionJamb(IEnumerable<ArchitecturalItem> walls,int along,double centre,double thickness,double end,int intoGap)
        {
            int normal=1-along;
            var faces=new List<double>();
            foreach(var wall in walls.Where(w=>w.Kind=="墙体"&&!w.Excluded&&w.Thickness>0))
            {
                var g=Segment(wall);
                if(g==null||Math.Abs(g[along]-g[along+2])>HostTolerance||
                    Math.Abs(g[normal]-g[normal+2])<=wall.Thickness+HostTolerance)continue;
                double half=wall.Thickness.Value/2,axis=(g[along]+g[along+2])/2;
                if(Math.Abs(end-axis)>HostTolerance&&Math.Abs(end-(axis-intoGap*half))>HostTolerance)continue;
                if(Math.Min(g[normal],g[normal+2])>centre+thickness/2+HostTolerance||
                    Math.Max(g[normal],g[normal+2])<centre-thickness/2-HostTolerance)continue;
                faces.Add(axis+intoGap*half);
            }
            return faces.Count>0&&faces.Max()-faces.Min()<=HostTolerance?(double?)faces.Average():null;
        }

        private static bool CrossesGap(IEnumerable<ArchitecturalItem> walls, ArchitecturalItem first, ArchitecturalItem second,
            bool horizontal, double centre, double lo, double hi)
        {
            int a=horizontal?0:1,n=1-a;
            double half=first.Thickness.GetValueOrDefault()/2;
            return walls.Where(w=>w!=first&&w!=second).Select(Segment).Any(g=>g!=null&&
                Math.Abs(g[a]-g[a+2])<=HostTolerance&&g[a]>lo+HostTolerance&&g[a]<hi-HostTolerance&&
                Math.Min(g[n],g[n+2])<=centre+half&&Math.Max(g[n],g[n+2])>=centre-half);
        }
        private static bool CoversJamb(IEnumerable<double[]> edges,int along,int normal,double at,double centre,double thickness)
        {
            double lo=centre-thickness/2,hi=centre+thickness/2,covered=lo;
            var segments=edges.Where(e=>Math.Abs(e[along]-at)<=1&&Math.Abs(e[along+2]-at)<=1)
                .Select(e=>new[]{Math.Min(e[normal],e[normal+2]),Math.Max(e[normal],e[normal+2])})
                .Where(e=>e[0]>=lo-1&&e[1]<=hi+1).OrderBy(e=>e[0]);
            foreach(var e in segments){if(e[0]>covered+1)return false;covered=Math.Max(covered,e[1]);if(covered>=hi-1)return true;}
            return false;
        }
        public static int RepairJunctions(IEnumerable<ArchitecturalItem> input)
        {
            var items=input.ToList();var scheme=new ArrangementScheme();
            foreach(var floor in items.Select(x=>x.SourceId).Distinct())scheme.Floors.Add(new ArrangementFloor{SourceId=floor});
            foreach(var wall in items.Where(w=>w.Kind=="墙体"&&!w.Excluded&&w.Thickness>0))
                scheme.Members.Add(new ArrangementMember{Id=wall.Id,SourceIds=new List<string>{wall.Id},FloorId=wall.SourceId,Kind="wall",Thickness=wall.Thickness,Coordinates=wall.Coordinates});
            ArrangementEngine.ResolveWallJunctions(scheme);
            var changes=new Dictionary<ArchitecturalItem,string>();
            foreach(var member in scheme.Members)
            {
                var wall=items.First(w=>w.Id==member.Id);if(wall.Coordinates==member.Coordinates)continue;
                var old=G(wall);var updated=ArchitecturalWorkflow.Points(member.Coordinates);int along=Horizontal(old)?0:1,normal=1-along;
                for(int endpoint=0;endpoint<2;endpoint++)
                {
                    double lo=Math.Min(old[2*endpoint+along],updated[2*endpoint+along]),hi=Math.Max(old[2*endpoint+along],updated[2*endpoint+along]);if(hi-lo<=1)continue;
                    // Never add junction material across a known opening, including an opening in the crossing wall.
                    bool openingConflict=items.Where(o=>o.SourceId==wall.SourceId&&o.Kind=="门窗洞口"&&!o.Excluded).Any(o=>
                    {
                        var parent=items.FirstOrDefault(w=>w.Id==o.ParentId&&w.SourceId==o.SourceId);if(parent==null||!parent.Thickness.HasValue)return false;
                        var z=G(o);if(z.Length!=4)return false;int axis=Horizontal(z)?0:1;double half=parent.Thickness.Value/2;
                        double[] min={Math.Min(z[0],z[2]),Math.Min(z[1],z[3])},max={Math.Max(z[0],z[2]),Math.Max(z[1],z[3])};min[1-axis]-=half;max[1-axis]+=half;
                        return Math.Min(hi,max[along])-Math.Max(lo,min[along])>1&&Math.Min(old[normal]+wall.Thickness.Value/2,max[normal])-Math.Max(old[normal]-wall.Thickness.Value/2,min[normal])>1;
                    });
                    if(openingConflict)updated[2*endpoint+along]=old[2*endpoint+along];
                }
                if(updated.SequenceEqual(old))continue;
                changes[wall]=string.Join(",",updated.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));
            }
            foreach(var change in changes)
            {
                var wall=change.Key;
                if(wall.SolidSegments==null||wall.SolidSegments.Count==0)wall.SolidSegments=new List<string>{wall.Coordinates};
                wall.Coordinates=change.Value;wall.Reviewed=false;
                wall.Evidence=(wall.Evidence??"")+"；建筑交接补齐：按相交墙半厚将墙面端点延至唯一轴线交点，原墙段保留。";
            }
            return changes.Count;
        }

        public static int RemoveRecognizedJunctionFragments(IEnumerable<ArchitecturalItem> input)
        {
            var fragments=JunctionFragments(input);
            foreach(var fragment in fragments)
            {
                fragment.Excluded=true;
                fragment.Reviewed=true;
                fragment.RecognitionIssue=null;
                fragment.Evidence=(fragment.Evidence??"")+"；交接封口已由相接墙体覆盖。";
            }
            return fragments.Count;
        }

        private static HashSet<ArchitecturalItem> JunctionFragments(IEnumerable<ArchitecturalItem> input)
        {
            var items=input.Where(x=>!x.Excluded).ToList();
            var openings=items.Where(x=>x.Kind=="门窗洞口"&&x.ParentId!=null)
                .ToLookup(x=>x.ParentId);
            var traces=items.Where(x=>(x.Kind=="墙体"||x.Kind=="待核墙线")&&x.Thickness>0)
                .Select(w=>new{Wall=w,G=Segment(w)}).Where(w=>w.G!=null)
                .Select(w=>new{w.Wall,w.G,Axis=Horizontal(w.G)?0:1})
                .Where(w=>Math.Abs(w.G[1-w.Axis]-w.G[3-w.Axis])<=HostTolerance)
                .Select(w=>new{
                    w.Wall,w.Axis,Centre=(w.G[1-w.Axis]+w.G[3-w.Axis])/2,
                    Lo=Math.Min(w.G[w.Axis],w.G[w.Axis+2]),Hi=Math.Max(w.G[w.Axis],w.G[w.Axis+2]),
                    Half=w.Wall.Thickness.Value/2
                }).ToList();
            var mainWalls=traces.Where(w=>w.Wall.Kind=="墙体"&&w.Hi-w.Lo>2*w.Half+HostTolerance).ToList();
            var fragments=new HashSet<ArchitecturalItem>();
            foreach(var shortWall in traces.Where(w=>w.Hi-w.Lo<=2*w.Half+HostTolerance&&
                (w.Wall.Kind=="待核墙线"||(w.Wall.Evidence??"").Contains("双边线重合区段中心线"))&&
                !(w.Wall.SolidSegments?.Count>0)&&!openings.Contains(w.Wall.Id)))
            {
                foreach(var host in mainWalls.Where(w=>w.Wall.SourceId==shortWall.Wall.SourceId&&w.Axis!=shortWall.Axis&&
                    w.Centre-w.Half<=shortWall.Lo+HostTolerance&&w.Centre+w.Half>=shortWall.Hi-HostTolerance))
                {
                    double start=shortWall.Centre-shortWall.Half,end=shortWall.Centre+shortWall.Half;
                    if(IntersectsOpening(openings[host.Wall.Id],host.Axis,start,end))continue;
                    bool CoveredEnd(double target,double at,bool low)
                    {
                        if(low?target>=at-HostTolerance:target<=at+HostTolerance)return true;
                        return mainWalls.Any(branch=>branch.Wall.SourceId==host.Wall.SourceId&&branch.Axis!=host.Axis&&
                            Math.Abs(branch.Centre-at)<=branch.Half+HostTolerance&&
                            (low?branch.Centre-branch.Half<=target+HostTolerance:branch.Centre+branch.Half>=target-HostTolerance)&&
                            branch.Lo<=host.Centre+host.Half+HostTolerance&&branch.Hi>=host.Centre-host.Half-HostTolerance&&
                            !IntersectsOpening(openings[branch.Wall.Id],branch.Axis,host.Centre-host.Half,host.Centre+host.Half));
                    }
                    if(CoveredEnd(start,host.Lo,true)&&CoveredEnd(end,host.Hi,false))
                    {
                        fragments.Add(shortWall.Wall);
                        break;
                    }
                }
            }
            return fragments;
        }

        private static bool IntersectsOpening(IEnumerable<ArchitecturalItem> openings,int axis,double lo,double hi)
        {
            return openings.Select(Segment).Where(g=>g!=null&&Math.Abs(g[1-axis]-g[3-axis])<=HostTolerance)
                .Any(g=>Math.Min(hi,Math.Max(g[axis],g[axis+2]))-Math.Max(lo,Math.Min(g[axis],g[axis+2]))>HostTolerance);
        }
        public static bool IsDoor(ArchitecturalItem item)
        {
            if(item.Kind!="门窗洞口")return false;
            if(!string.IsNullOrWhiteSpace(item.OpeningType))return string.Equals(item.OpeningType,"Door",StringComparison.OrdinalIgnoreCase);
            return DoorLabel(item.Label)||Regex.IsMatch((item.Label??"").Trim(),@"^无编号\s*(?:开口|门洞|洞口)(?:\s|\d|[（(\-－：:]|$)");
        }
        public static double? OpeningSill(ArchitecturalItem item){return IsDoor(item)?item.OpeningBaseOffset:item.Sill;}
        public static bool NeedsAttention(ArchitecturalItem item)
        {return !item.Excluded&&(item.Kind=="待核墙线"||!string.IsNullOrWhiteSpace(item.RecognitionIssue)||(item.Kind=="门窗洞口"&&string.IsNullOrWhiteSpace(item.ParentId)));}
        public static bool NeedsAttention(ArchitecturalItem item, IEnumerable<ArchitecturalItem> items)
        {return NeedsAttention(item)||(!item.Excluded&&item.Kind=="门窗洞口"&&OpeningHostIssue(item,items)!=null);}
        public static List<string> ReviewFloor(ArchitecturalProject p,DrawingSource source)
        {
            var errors=ArchitecturalWorkflow.Validate(p);var list=p.Items.Where(x=>x.SourceId==source.Id).ToList();
            var blocked=list.Where(x=>!ArchitecturalWorkflow.ExcludedWithWall(p,x)&&NeedsAttention(x)).ToList();
            var concrete=errors.Where(e=>list.Any(x=>e.StartsWith(x.Id+"："))&&!e.Contains("待核对")).ToList();
            if(blocked.Count>0||concrete.Count>0)return blocked.Select(x=>(x.Label??x.Kind)+"："+(x.RecognitionIssue??"类别或所属墙待核对")).Concat(concrete).Distinct().ToList();
            foreach(var x in list){x.Reviewed=true;if(string.IsNullOrWhiteSpace(x.Evidence))x.Evidence="随本层识别结果进入结构布置。";}
            source.InventoryReviewed=true;p.ArchitectureStamp=null;p.ArrangementStamp=null;return new List<string>();
        }
    }
}
