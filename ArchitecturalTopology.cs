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
        private static Match Mark(string text)
        {return Regex.Match((text??"").ToUpperInvariant().Replace(" ",""),@"(?<![A-Z0-9])(?:TLM|BYC|FM|TC|M|C)[-－]?(\d{2})['’]?(\d{2})(?!\d)");}
        private static bool DoorLabel(string text)
        {
            string t=(text??"").Trim().ToUpperInvariant().Replace(" ","");
            return Regex.IsMatch(t,@"^(?:FM|M|JM|DM|HM|GM|防火门|甲级门|乙级门|丙级门)[-－]?",RegexOptions.IgnoreCase);
        }
        private static string OpeningTypeForLabel(string text){return DoorLabel(text)?"Door":"Window";}
        public static List<ArchitecturalItem> Reconstruct(DrawingSource source,IEnumerable<ArchitecturalItem> input,IEnumerable<DrawingLabel> labels,IEnumerable<DrawingStroke> wallEdges=null)
        {
            var walls=input.ToList();var result=walls.ToList();var sourceLabels=labels.ToList();
            var edges=(wallEdges??Enumerable.Empty<DrawingStroke>()).Select(e=>new[]{e.X1-source.BaseX.Value,e.Y1-source.BaseY.Value,e.X2-source.BaseX.Value,e.Y2-source.BaseY.Value}).ToList();
            var marks=sourceLabels.Where(l=>Mark(l.Text).Success).Select(l=>new DrawingLabel{X=l.X-source.BaseX.Value,Y=l.Y-source.BaseY.Value,Text=l.Text}).ToList();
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
                foreach(var label in marks)
                {
                    var m=Mark(label.Text);double width=int.Parse(m.Groups[1].Value)*100;
                    double pos=h?label.X:label.Y,perp=h?label.Y:label.X;
                    if(width>0&&Math.Abs(width-(start-end))<=Math.Max(50,width*.05)+1&&pos>=end-Math.Min(300,width*.25)&&pos<=start+Math.Min(300,width*.25)&&Math.Abs(perp-g[n])<=Math.Max(600,a.Thickness.Value*2))gap.Labels.Add(label);
                }
                if(gap.Labels.Count>0)gaps.Add(gap);
                else if(start-end>=300&&start-end<=4000&&a.Kind=="墙体"&&next.Item.Kind=="墙体")
                {
                    // Both jamb caps must close the wall thickness. Mere collinearity is not evidence of an opening.
                    Func<double,bool> cap=at=>CoversJamb(edges,along,n,at,gap.P,a.Thickness.Value);
                    bool conflicting=marks.Any(l=>{double v=h?l.X:l.Y,q=h?l.Y:l.X;return v>=end-100&&v<=start+100&&Math.Abs(q-gap.P)<=600;});
                    bool obstructed=eligible.Any(w=>w!=a&&w!=next.Item&&Horizontal(G(w))!=h&&G(w)[along]>end+1&&G(w)[along]<start-1&&Math.Min(G(w)[n],G(w)[n+2])<=gap.P+a.Thickness.Value/2&&Math.Max(G(w)[n],G(w)[n+2])>=gap.P-a.Thickness.Value/2);
                    if(cap(end)&&cap(start)&&!conflicting&&!obstructed)unnumbered.Add(gap);
                }
            }
            var accepted=gaps.Where(g=>g.Labels.Count==1&&gaps.Count(other=>other.Labels.Contains(g.Labels[0]))==1).ToList();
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
            foreach(var label in sourceLabels.Where(l=>Regex.IsMatch((l.Text??"").Trim(),@"^(?:TLM|BYC|FM|TC|M|C)[-－]?\d{1,3}$",RegexOptions.IgnoreCase)))
            {
                double x=label.X-source.BaseX.Value,y=label.Y-source.BaseY.Value;
                result.Add(new ArchitecturalItem{SourceId=source.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(source),Kind="门窗洞口",Label=label.Text,OpeningType=OpeningTypeForLabel(label.Text),Sill=DoorLabel(label.Text)?0:(double?)null,Coordinates=Line(true,y,x-100,x+100),RecognitionIssue="门窗编号不完整，请核对原图或门窗表；标记线不代表洞宽。",Evidence="保留原图不完整编号，未推定尺寸及所属墙。"});
            }
            RepairJunctions(result);
            return result;
        }
        public static int RecoverOpenings(DrawingSource source,List<ArchitecturalItem> items,DrawingSheet sheet)
        {
            if(sheet==null||sheet.FileHash!=source.FileHash)throw new InvalidOperationException("请先打开与本层记录一致的原图。");
            var r=source.Scope;
            var edges=sheet.Lines.Where(l=>(string.IsNullOrEmpty(source.WallLayer)?DrawingPrecision.WallLayer(l.Layer):l.Layer==source.WallLayer)&&l.X1>=r[0]&&l.X1<=r[2]&&l.X2>=r[0]&&l.X2<=r[2]&&l.Y1>=r[1]&&l.Y1<=r[3]&&l.Y2>=r[1]&&l.Y2<=r[3]).ToList();
            var traces=DrawingPrecision.Walls(edges).Select(t=>new ArchitecturalItem{SourceId=source.Id,Kind=t.NeedsReview?"待核墙线":"墙体",Thickness=t.Thickness,Coordinates=string.Join(",",new[]{t.Line.X1-source.BaseX.Value,t.Line.Y1-source.BaseY.Value,t.Line.X2-source.BaseX.Value,t.Line.Y2-source.BaseY.Value}.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)))}).ToList();
            var found=Reconstruct(source,traces,sheet.Labels.Where(l=>l.X>=r[0]&&l.X<=r[2]&&l.Y>=r[1]&&l.Y<=r[3]),edges);
            int count=0;
            foreach(var opening in found.Where(o=>o.Kind=="门窗洞口"&&!NeedsAttention(o)))
            {
                var g=G(opening);int axis=Horizontal(g)?0:1,n=1-axis;double lo=Math.Min(g[axis],g[axis+2]),hi=Math.Max(g[axis],g[axis+2]);
                // Existing (including excluded) openings take precedence over a new recognition pass.
                if(items.Where(o=>o.SourceId==source.Id&&o.Kind=="门窗洞口").Any(o=>{var z=G(o);return z.Length==4&&Math.Abs(z[n]-g[n])<=1&&Math.Abs(z[n+2]-g[n])<=1&&Math.Min(hi,Math.Max(z[axis],z[axis+2]))-Math.Max(lo,Math.Min(z[axis],z[axis+2]))>1;}))continue;
                var parents=items.Where(w=>w.SourceId==source.Id&&w.Kind=="墙体"&&!w.Excluded).Where(w=>{var z=G(w);return z.Length==4&&Math.Abs(z[n]-g[n])<=1&&Math.Abs(z[n+2]-g[n])<=1&&Math.Min(z[axis],z[axis+2])<=lo+1&&Math.Max(z[axis],z[axis+2])>=hi-1;}).ToList();
                if(parents.Count==0){try{AttachDoor(source,items,opening);count++;}catch(InvalidOperationException){}continue;}
                if(parents.Count!=1)continue;
                opening.ParentId=parents[0].Id;opening.Reviewed=false;items.Add(opening);count++;
            }
            return count;
        }
        public static void AttachDoor(DrawingSource source,List<ArchitecturalItem> items,ArchitecturalItem door)
        {
            var g=G(door);if(g.Length!=4)throw new InvalidOperationException("门洞需要两个端点。");
            bool h=Horizontal(g);int a=h?0:1,n=1-a;if(!h&&Math.Abs(g[0]-g[2])>1)throw new InvalidOperationException("请沿正交墙中心线点选门洞两端。");
            double lo=Math.Min(g[a],g[a+2]),hi=Math.Max(g[a],g[a+2]);if(hi-lo<=1)throw new InvalidOperationException("门洞宽度必须大于零。");
            var walls=items.Where(w=>w.SourceId==source.Id&&!w.Excluded&&(w.Kind=="墙体"||w.Kind=="待核墙线")&&w.Thickness>0).Where(w=>{var z=G(w);return z.Length==4&&Math.Abs(z[n]-g[n])<=1&&Math.Abs(z[n+2]-g[n])<=1;}).ToList();
            var full=walls.Where(w=>{var z=G(w);return Math.Min(z[a],z[a+2])<=lo+1&&Math.Max(z[a],z[a+2])>=hi-1;}).ToList();
            ArchitecturalItem parent;
            if(full.Count==1)parent=full[0];
            else
            {
                var left=walls.Where(w=>Math.Abs(Math.Max(G(w)[a],G(w)[a+2])-lo)<=1).ToList();
                var right=walls.Where(w=>Math.Abs(Math.Min(G(w)[a],G(w)[a+2])-hi)<=1).ToList();
                if(full.Count!=0||left.Count!=1||right.Count!=1||Math.Abs(left[0].Thickness.Value-right[0].Thickness.Value)>1)throw new InvalidOperationException("未找到唯一所属墙或同厚的两侧墙段，请沿墙中心线准确点选洞口端点。");
                parent=left[0];var other=right[0];
                parent.SolidSegments=(parent.SolidSegments?.Count>0?parent.SolidSegments:new List<string>{parent.Coordinates}).Concat(other.SolidSegments?.Count>0?other.SolidSegments:new List<string>{other.Coordinates}).ToList();
                parent.Coordinates=Line(h,g[n],Math.Min(G(parent)[a],G(parent)[a+2]),Math.Max(G(other)[a],G(other)[a+2]));parent.Kind="墙体";parent.Reviewed=false;
                foreach(var opening in items.Where(o=>o.SourceId==source.Id&&o.ParentId==other.Id))opening.ParentId=parent.Id;
                items.Remove(other);
            }
            door.ParentId=parent.Id;door.SourceId=source.Id;door.SourceRevision=ArchitecturalWorkflow.SourceRevision(source);door.Kind="门窗洞口";door.OpeningType="Door";door.Sill=0;door.Reviewed=false;
            if(!items.Contains(door))items.Add(door);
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
        public static bool IsDoor(ArchitecturalItem item)
        {
            if(item.Kind!="门窗洞口")return false;
            if(!string.IsNullOrWhiteSpace(item.OpeningType))return string.Equals(item.OpeningType,"Door",StringComparison.OrdinalIgnoreCase);
            return DoorLabel(item.Label)||Regex.IsMatch((item.Label??"").Trim(),@"^无编号\s*(?:开口|门洞|洞口)(?:\s|\d|[（(\-－：:]|$)");
        }
        public static double? OpeningSill(ArchitecturalItem item){return IsDoor(item)?0:item.Sill;}
        public static bool NeedsAttention(ArchitecturalItem item)
        {return !item.Excluded&&(item.Kind=="待核墙线"||!string.IsNullOrWhiteSpace(item.RecognitionIssue)||(item.Kind=="门窗洞口"&&string.IsNullOrWhiteSpace(item.ParentId)));}
        public static List<string> ReviewFloor(ArchitecturalProject p,DrawingSource source)
        {
            var errors=ArchitecturalWorkflow.Validate(p);var list=p.Items.Where(x=>x.SourceId==source.Id).ToList();
            var blocked=list.Where(x=>!ArchitecturalWorkflow.ExcludedWithWall(p,x)&&NeedsAttention(x)).ToList();
            var concrete=errors.Where(e=>list.Any(x=>e.StartsWith(x.Id+"："))&&!e.Contains("待核对")).ToList();
            if(blocked.Count>0||concrete.Count>0)return blocked.Select(x=>(x.Label??x.Kind)+"："+(x.RecognitionIssue??"类别或所属墙待核对")).Concat(concrete).Distinct().ToList();
            foreach(var x in list){x.Reviewed=true;if(string.IsNullOrWhiteSpace(x.Evidence))x.Evidence="用户对照原图完成整层核对。";}
            source.InventoryReviewed=true;source.Evidence+="\n用户对照原图整层核对了墙、门窗、板区及遗漏。";p.ArchitectureStamp=null;p.ArrangementStamp=null;return new List<string>();
        }
    }
}
