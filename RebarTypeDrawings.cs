using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        private static JObject PhysicalParameters(string json)
        {
            var result=new JObject();if(string.IsNullOrWhiteSpace(json))return result;
            foreach(var p in JObject.Parse(json).Properties().OrderBy(v=>v.Name,StringComparer.Ordinal))
            {
                string k=p.Name;
                if(k.Contains("Uid")||k.Contains("Signature")||k.Contains("Fingerprint")||k.Contains("Scheme")||k.Contains("AssemblyId")||k.Contains("Source")||k=="ArrangementMemberId"||k=="SegmentId"||k=="SlicingReviewStatus"||k=="Version"||k=="IsInitializing"||k=="LightweightMode"||k=="Suppress2D"||k=="Elevation"||k=="TopBaseElev"||k=="BotBaseElev"||k=="WallHeight"||k=="HideHatch"||k=="ForceHiddenLine"||k=="Transparency")continue;
                result[k]=p.Value.DeepClone();
            }
            return result;
        }
        private static double[] LocalPoint(RebarMember m,double[] point)
        {
            var g=m.Geometry;double dx=g[3]-g[0],dy=g[4]-g[1],length=Math.Sqrt(dx*dx+dy*dy);if(length<0.001)throw new InvalidOperationException("构件定位轴线无效："+m.Name);
            double px=point[0]-g[0],py=point[1]-g[1];
            return new[]{Math.Round((px*dx+py*dy)/length,3),Math.Round((-px*dy+py*dx)/length,3),Math.Round(point[2]-g[2],3)};
        }
        private static List<RebarConnection> MemberConnections(RebarProject p,RebarMember m)
        {
            return p.Model.Connections.Where(c=>(c.FloorId==m.FloorId||(string.IsNullOrEmpty(c.FloorId)&&c.Floor==m.Floor))&&c.Geometry.Length>=3).Where(c=>{
                var q=LocalPoint(m,c.Geometry);
                return m.Kind=="wall"?q[0]>=-250&&q[0]<=m.Width+250&&Math.Abs(q[1])<=m.Thickness/2+250&&q[2]>=-250&&q[2]<=m.Height+1000:
                    q[0]>=-250&&q[0]<=m.Width+250&&q[1]>=-m.Height-250&&q[1]<=m.Height+250&&Math.Abs(q[2])<=m.Thickness+250;
            }).ToList();
        }
        public static string MemberTypeKey(RebarProject p,RebarMember m)
        {
            return WithSurface(MemberParametersKey(p,m),m);
        }
        private static string MemberParametersKey(RebarProject p,RebarMember m)
        {
            if(m.Geometry==null||m.Geometry.Length<(m.Kind=="wall"?6:12)||m.Geometry.Any(v=>!RebarWorkflow.Finite(v))||m.Width<=0||m.Height<=0||m.Thickness<=0)throw new InvalidOperationException("构件几何数据不完整："+m.Name);
            var d=p.Drafts.SingleOrDefault(v=>v.MemberUid==m.Uid);
            var localShape=new List<double[]>();if(m.Kind=="slab")for(int i=0;i<Math.Min(12,m.Geometry.Length);i+=3)localShape.Add(LocalPoint(m,new[]{m.Geometry[i],m.Geometry[i+1],m.Geometry[i+2]}));
            var conn=MemberConnections(p,m).Select(c=>JsonConvert.SerializeObject(new{c.Type,parameters=PhysicalParameters(c.Parameters),point=LocalPoint(m,c.Geometry)})).OrderBy(v=>v,StringComparer.Ordinal);
            return RebarWorkflow.Hash(JsonConvert.SerializeObject(new{m.Kind,m.Width,m.Height,m.Thickness,m.Material,shape=localShape,holes=(m.Openings??new List<double[]>()).OrderBy(v=>v[0]).ThenBy(v=>v[1]),construction=PhysicalParameters(m.DetailParameters),connections=conn,
                grooves=p.Model.Connections.Where(c=>c.FloorId==m.FloorId||(string.IsNullOrEmpty(c.FloorId)&&c.Floor==m.Floor)).SelectMany(c=>GrooveRegions(m,c)).Select(r=>JsonConvert.SerializeObject(new{r.Face,r.Depth,points=r.Points.Select(q=>new[]{Math.Round(q[0],2),Math.Round(q[1],2)}).OrderBy(q=>q[0]).ThenBy(q=>q[1])})).OrderBy(v=>v,StringComparer.Ordinal),
                rebar=d==null?null:new{d.SteelGrade,d.Cover,current=d.ModelFingerprint==p.Model.Fingerprint,groups=d.Groups.OrderBy(v=>v.Face).ThenBy(v=>v.Direction).Select(v=>new{v.Face,v.Direction,v.Diameter,v.Spacing,v.CentreDepth})}}));
        }
        public static string PlateTypeKey(RebarConnection c){return RebarWorkflow.Hash(c.Type+PhysicalParameters(c.Parameters).ToString(Formatting.None));}
        internal static string TypeCode(RebarProject p,string key,string prefix)
        {
            if(p.DrawingTypeNumbers==null)p.DrawingTypeNumbers=new Dictionary<string,string>();string code;
            if(p.DrawingTypeNumbers.TryGetValue(prefix+key,out code))return code;
            int n=1;while(p.DrawingTypeNumbers.Values.Contains(prefix+"-"+n.ToString("D3")))n++;
            code=prefix+"-"+n.ToString("D3");p.DrawingTypeNumbers[prefix+key]=code;return code;
        }
        public static List<Sheet> Build(RebarProject p,string floorName)
        {return BuildWithScales(p,floorName,null);}
        private static List<Sheet> BuildWithScales(RebarProject p,string floorName,Dictionary<string,int> scales)
        {
            var previous=grooveBuildCache;var previousBase=grooveBaseCache;grooveBuildCache=new Dictionary<Tuple<RebarMember,RebarConnection>,List<GrooveRegion>>();grooveBaseCache=new Dictionary<RebarMember,double>();
            try{return BuildCore(p,floorName,scales);}finally{grooveBuildCache=previous;grooveBaseCache=previousBase;}
        }
        private static List<Sheet> BuildCore(RebarProject p,string floorName,Dictionary<string,int> scales)
        {
            foreach(var d in p.Drafts){var m=p.Model.Members.FirstOrDefault(v=>v.Uid==d.MemberUid);if(m!=null)RebarWorkflow.ResolveLayerDepths(p,m,d);}
            var missingGroove=p.Model.Connections.FirstOrDefault(c=>(string.IsNullOrEmpty(floorName)||c.Floor==floorName)&&((double?)JObject.Parse(c.Parameters)["GrooveDepth"]??0)>0&&(c.GrooveTriangles==null||c.GrooveTriangles.Count==0));
            RebarWorkflow.EnsureDisplayNumbers(p);
            if(missingGroove!=null)throw new InvalidOperationException(missingGroove.Number+" 凹槽数据缺失，请刷新模型。");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var members=AssignMemberMarks(p);
            DrawingTiming("构件归类", clock.ElapsedMilliseconds); clock.Restart();
            var plates=p.Model.Connections.ToDictionary(c=>c.Uid,c=>TypeCode(p,PlateTypeKey(c),"GB"));
            var scope=p.Model.Members.Where(m=>string.IsNullOrEmpty(floorName)||m.Floor==floorName).ToList();
            var levelIds=new HashSet<string>(scope.Select(m=>m.FloorId));
            var levelNames=new HashSet<string>(scope.Select(m=>m.Floor));
            var activeConnections=p.Model.Connections.Where(c=>string.IsNullOrEmpty(c.FloorId)?levelNames.Contains(c.Floor):levelIds.Contains(c.FloorId)).ToList();
            var nodeSections=JointSections(p,plates);
            DrawingTiming("节点剖切", clock.ElapsedMilliseconds); clock.Restart();
            var scopedNodes=nodeSections.Where(v=>levelIds.Contains(v.FloorId)).ToLookup(v=>v.Code);
            var allNodes=nodeSections.ToLookup(v=>v.Code);
            var jointLabels=new Dictionary<string,string>(plates);
            foreach(var item in nodeSections)jointLabels[item.Uid]=item.PlateCode+" / "+item.Code;
            var scopedMembers=scope.ToLookup(m=>members[m.Uid]);
            var draftsByMember=p.Drafts.ToLookup(d=>d.MemberUid);
            var scopedPlates=activeConnections.ToLookup(c=>plates[c.Uid]);
            var output=new List<Sheet>();var drawn=new HashSet<string>();
            foreach(var floor in scope.GroupBy(m=>m.FloorId).OrderBy(g=>g.Min(m=>m.Geometry[2])).ThenBy(g=>g.First().Floor,StringComparer.Ordinal))
            {
                var plan=new Sheet{FloorId=floor.Key,Title=floor.First().Floor,AtModelCoordinates=true,PlotScale=scales!=null&&scales.ContainsKey(floor.Key)?scales[floor.Key]:100};
                var detail=new Sheet{FloorId=floor.Key,Title=floor.First().Floor};output.Add(plan);output.Add(detail);
                foreach(var m in floor)
                {
                    string code=members[m.Uid];
                    if(drawn.Add(code))
                    {
                        int first=detail.Items.Count,total=members.Values.Count(v=>v==code);
                        detail.BeginBlock(true);
                        var same=scopedMembers[code].ToList();
                        DrawTypeMember(detail,p,m,code,total,plates);
                        DrawLockNote(detail,first,same,draftsByMember,p.Model.Fingerprint);
                        FinishDetail(detail,first,new DrawingPage { Code=code,Title=m.Kind=="wall"?"墙板详图":"楼板详图",
                            Floor=string.Join("、",same.Select(v=>v.Floor).Distinct()),Quantity=same.Count,Total=total,
                            TargetIds=same.Select(v=>v.Uid).ToArray(),State=DrawingState(p,m),Bars=BarTable(p,m),
                            Specification=m.Material+"  "+m.Dimensions });
                    }
                }
                DrawingTiming("构件三视图及剖面", clock.ElapsedMilliseconds); clock.Restart();
                foreach(var c in p.Model.Connections.Where(c=>c.FloorId==floor.Key||(string.IsNullOrEmpty(c.FloorId)&&c.Floor==floor.First().Floor)))
                {
                    string code=plates[c.Uid];
                    if(drawn.Add(code))
                    {
                        int total=plates.Values.Count(v=>v==code);
                        detail.BeginBlock();
                        var same=scopedPlates[code].ToList();
                        var plate=new Sheet{FloorId=detail.FloorId,Title=detail.Title,PlotScale=5};
                        DrawTypePlate(plate,c,code,same.Count);
                        var parameters=JObject.Parse(c.Parameters);
                        double? thickness=(double?)parameters["PlateThickness"];
                        FinishDetail(plate,0,new DrawingPage {Code=code,Title="钢板详图",
                            Floor=string.Join("、",same.Select(v=>v.Floor).Distinct()),Quantity=same.Count,Total=total,
                            TargetIds=same.Select(v=>v.Uid).ToArray(),State=thickness>0?"孔位待核":"板厚待补",
                            Specification=c.Type+(thickness>0?"  t = "+N(thickness.Value):"")});
                        AppendScaledDetail(detail,plate);
                    }
                }
                foreach(var item in nodeSections.Where(t=>t.FloorId==floor.Key))
                    if(drawn.Add(item.Code))DrawNode(detail,scopedNodes[item.Code].ToList(),allNodes[item.Code].Count());
                DrawingTiming("钢板及连接大样", clock.ElapsedMilliseconds); clock.Restart();
                DrawPlanAnnotations(plan,floor.ToList(),p.Model.Connections.Where(c=>c.FloorId==floor.Key||(string.IsNullOrEmpty(c.FloorId)&&c.Floor==floor.First().Floor)).ToList(),members,jointLabels);
                DrawingTiming("平面标注", clock.ElapsedMilliseconds); clock.Restart();
                detail.ArrangeBlocks();
                int original=plan.Items.Count+detail.Items.Count;
                int removed=plan.RemoveDuplicateLines()+detail.RemoveDuplicateLines();
                DrawingTiming("详图排版及去重", clock.ElapsedMilliseconds); clock.Restart();
                try{System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(),"EasyBIM-drawing-generation.log"),DateTime.Now.ToString("s")+" 楼层 "+plan.Title+" 图元："+original+"，去重："+removed+"，平面："+plan.Items.Count+"，详图："+detail.Items.Count+Environment.NewLine);}catch{}
                if(output.Sum(s=>s.Items.Count)>1000000)throw new InvalidOperationException("本次图纸超过 100 万图元。可按楼层出图，或检查重复几何。");
            }
            return output;
        }
        private sealed class PlanWallLine
        {
            public double U,V,Normal;
            public List<RebarMember> Members=new List<RebarMember>();
        }
        private sealed class PlanLabelLane
        {
            public double X,Y;
            public readonly List<double[]> Leaders=new List<double[]>();
            public readonly List<double[]> Obstacles=new List<double[]>();
        }
        private static bool IntersectsBox(double[] line,double[] box)
        {
            double start=0,end=1;
            for(int i=0;i<2;i++)
            {
                double v=line[i+2]-line[i];
                if(Math.Abs(v)<1e-8){if(line[i]<box[i]||line[i]>box[i+2])return false;continue;}
                double a=(box[i]-line[i])/v,b=(box[i+2]-line[i])/v;
                start=Math.Max(start,Math.Min(a,b));end=Math.Min(end,Math.Max(a,b));
                if(start>end)return false;
            }
            return true;
        }
        private static bool Crossing(double[] a,double[] b)
        {
            double Side(double[] p,double[] q,int i)=>(p[2]-p[0])*(q[i+1]-p[1])-(p[3]-p[1])*(q[i]-p[0]);
            return Side(a,b,0)*Side(a,b,2)<0 && Side(b,a,0)*Side(b,a,2)<0;
        }
        public static void DrawPlanAnnotations(Sheet s,List<RebarMember> members,List<RebarConnection> connections,Dictionary<string,string> codes,Dictionary<string,string> plates)
        {
            if(members.Count==0)return;
            double cx=members.Average(m=>(m.Geometry[0]+m.Geometry[3])/2),cy=members.Average(m=>(m.Geometry[1]+m.Geometry[4])/2);
            var lines=new List<PlanWallLine>();
            foreach(var m in members.Where(m=>m.Kind=="wall"))
            {
                var g=m.Geometry;double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy);if(len<1)continue;
                double u=dx/len,v=dy/len;if(u< -0.00001||(Math.Abs(u)<0.00001&&v<0)){u=-u;v=-v;}
                double normal=-v*g[0]+u*g[1];
                var line=lines.FirstOrDefault(l=>Math.Abs(l.U-u)<0.0001&&Math.Abs(l.V-v)<0.0001&&Math.Abs(l.Normal-normal)<1);
                if(line==null){line=new PlanWallLine{U=u,V=v,Normal=normal};lines.Add(line);}line.Members.Add(m);
            }
            foreach(var line in lines)
            {
                var spans=line.Members.Select(m=>new[]{line.U*m.Geometry[0]+line.V*m.Geometry[1],line.U*m.Geometry[3]+line.V*m.Geometry[4]}).Select(a=>new[]{Math.Min(a[0],a[1]),Math.Max(a[0],a[1])}).ToList();
                var stops=spans.SelectMany(a=>a).OrderBy(a=>a).Aggregate(new List<double>(),(list,a)=>{if(list.Count==0||a-list.Last()>0.1)list.Add(a);return list;});
                double sign=line.Normal>=-line.V*cx+line.U*cy?1:-1;
                double offset=sign*(line.Members.Max(m=>m.Thickness)/2+10*s.PlotScale);bool connected=true;
                for(int i=1;i<stops.Count;i++)
                {
                    double a=stops[i-1],b=stops[i],mid=(a+b)/2;
                    if(!spans.Any(span=>mid>=span[0]&&mid<=span[1])&&b-a>50){connected=false;continue;}
                    s.AlignedDimension(line.U*a-line.V*line.Normal,line.V*a+line.U*line.Normal,line.U*b-line.V*line.Normal,line.V*b+line.U*line.Normal,offset);
                }
                if(connected&&spans.Count>1)s.AlignedDimension(line.U*stops[0]-line.V*line.Normal,line.V*stops[0]+line.U*line.Normal,line.U*stops.Last()-line.V*line.Normal,line.V*stops.Last()+line.U*line.Normal,offset+sign*8*s.PlotScale);
            }
            foreach(var slab in members.Where(m=>m.Kind!="wall"&&m.Geometry.Length>=12))
            {
                var g=slab.Geometry;
                s.AlignedDimension(g[0],g[1],g[3],g[4],-10*s.PlotScale);
                s.AlignedDimension(g[3],g[4],g[6],g[7],-10*s.PlotScale);
            }
            var boxes=new List<double[]>();
            // Reserve dimension text before placing leaders; existing model outlines are untouched.
            foreach(var item in s.Items.Where(i=>i.Kind=="text"))
            {
                var b=InkBounds(item);double pad=s.PlotScale;
                boxes.Add(new[]{b[0]-pad,b[1]-pad,b[2]+pad,b[3]+pad});
            }
            var lane=new PlanLabelLane{
                X=Math.Max(boxes.Count==0?double.MinValue:boxes.Max(b=>b[2]),members.Max(m=>m.Geometry.Where((v,i)=>i%3==0).Max()))+10*s.PlotScale,
                Y=members.Max(m=>m.Geometry.Where((v,i)=>i%3==1).Max())};
            // Dimension extension lines and model edges can cross a long joint
            // label even if neither text box overlaps another.
            lane.Obstacles.AddRange(s.Items.Where(i=>i.Kind=="line" && i.Role=="尺寸")
                .Select(i=>new[]{i.X,i.Y,i.X2,i.Y2}));
            foreach(var member in members)
            {
                var g=member.Geometry;
                int edges=member.Kind=="wall"?1:Math.Min(4,g.Length/3);
                for(int i=0;i<edges;i++)
                {
                    int a=i*3,b=((i+1)%4)*3;
                    if(b+1<g.Length)lane.Obstacles.Add(new[]{g[a],g[a+1],g[b],g[b+1]});
                }
            }
            if(lane.Obstacles.Any())lane.X=Math.Max(lane.X,lane.Obstacles.Max(l=>Math.Max(l[0],l[2]))+4*s.PlotScale);
            foreach(var m in members)
            {
                var g=m.Geometry;double x=(g[0]+g[3])/2,y=(g[1]+g[4])/2,nx=0,ny=1;
                if(m.Kind=="wall")
                {
                    double len=Math.Sqrt(Math.Pow(g[3]-g[0],2)+Math.Pow(g[4]-g[1],2));nx=-(g[4]-g[1])/len;ny=(g[3]-g[0])/len;
                    if(nx*(x-cx)+ny*(y-cy)<0){nx=-nx;ny=-ny;}
                }
                else if(g.Length>=12){x=(g[0]+g[3]+g[6]+g[9])/4;y=(g[1]+g[4]+g[7]+g[10])/4;}
                PlacePlanLabel(s,boxes,lane,x,y,x+nx*(m.Thickness/2+4*s.PlotScale),y+ny*(m.Thickness/2+4*s.PlotScale),codes[m.Uid]);
            }
            // Different elevations at one XY position share a callout only when the plate type matches.
            foreach(var cluster in connections.Where(c=>c.Geometry.Length>=3).GroupBy(c=>plates[c.Uid]+":"+PointKey(new[]{c.Geometry[0],c.Geometry[1]})))
            {
                var c=cluster.First();string label=plates[c.Uid]+(cluster.Count()>1?" ×"+cluster.Count():"");
                PlacePlanLabel(s,boxes,lane,c.Geometry[0],c.Geometry[1],c.Geometry[0]+4*s.PlotScale,c.Geometry[1]+4*s.PlotScale,label);
            }
        }
        private static void PlacePlanLabel(Sheet s,List<double[]> boxes,PlanLabelLane lane,double anchorX,double anchorY,double x,double y,string label)
        {
            double h=2.5*s.PlotScale,w=label.Sum(ch=>ch>127?1.06:.68)*h,pad=s.PlotScale;
            double angle=Math.Atan2(y-anchorY,x-anchorX);
            double start=Math.Max(4*pad,Math.Sqrt((x-anchorX)*(x-anchorX)+(y-anchorY)*(y-anchorY)));
            var offsets=new[]{0,1,-1,2,-2,3,-3,4};
            // Search locally on both sides of the panel, shortest leaders first.
            // Keep existing dimension text clear even where a new leader changes side.
            double[] best=null;double rank=double.PositiveInfinity;
            for(int radius=0;radius<8;radius++)
            {
                double distance=start+radius*5*pad;
                foreach(int turn in offsets)
                {
                    double a=angle+turn*Math.PI/4,dx=Math.Cos(a),dy=Math.Sin(a);
                    double end=anchorX+dx*distance,py=anchorY+dy*distance;
                    bool left=dx< -1e-6;
                    double px=left?end-w:end;
                    var box=new[]{px-pad,py-pad,px+w+pad,py+h+1.8*pad};
                    if(boxes.Any(b=>box[0]<b[2]&&box[2]>b[0]&&box[1]<b[3]&&box[3]>b[1]))continue;
                    var line=new[]{anchorX,anchorY,end,py};
                    if(lane.Leaders.Any(l=>IntersectsBox(l,box)) || lane.Obstacles.Any(l=>IntersectsBox(l,box)))continue;
                    double cost=radius+Math.Abs(turn)*.33;
                    if(cost>=rank)continue;
                    if(boxes.Any(b=>IntersectsBox(line,b)))cost+=30;
                    if(lane.Leaders.Any(l=>Crossing(l,line)))cost+=12;
                    if(lane.Obstacles.Any(l=>Crossing(l,line)))cost+=3;
                    if(cost<rank){rank=cost;best=new[]{px,py,end};}
                }
                if(rank<=radius+1)break;
            }
            if(best!=null)
            {
                double px=best[0],py=best[1],end=best[2];
                boxes.Add(new[]{px-pad,py-pad,px+w+pad,py+h+1.8*pad});
                lane.Leaders.Add(new[]{anchorX,anchorY,end,py});
                string role=s.LineRole;s.LineRole="平面引线";
                s.Line(anchorX,anchorY,end,py);s.Line(px,py,px+w,py);s.LineRole=role;
                s.Text(px,py+pad/2,label,h);s.Items.Last().Role="平面编号";return;
            }
            // Crowding is a layout problem, not a reason to discard the entire drawing.
            // A descending external lane always has a free position below existing boxes.
            double laneY=lane.Y;
            while(true)
            {
                var conflicts=boxes.Where(b=>lane.X-pad<b[2]&&lane.X+w+pad>b[0]&&laneY-pad<b[3]&&laneY+h+1.8*pad>b[1]).ToList();
                if(conflicts.Count==0)break;
                laneY=conflicts.Min(b=>b[1])-h-3*pad;
            }
            lane.Leaders.Add(new[]{anchorX,anchorY,lane.X-2*pad,laneY});
            boxes.Add(new[]{lane.X-pad,laneY-pad,lane.X+w+pad,laneY+h+1.8*pad});lane.Y=laneY-h-3*pad;
            string previous=s.LineRole;s.LineRole="平面引线";
            s.Line(anchorX,anchorY,lane.X-2*pad,laneY);s.Line(lane.X-2*pad,laneY,lane.X+w,laneY);s.LineRole=previous;
            s.Text(lane.X,laneY+pad/2,label,h);s.Items.Last().Role="平面编号";
        }
        private static void ViewTitle(Sheet s,double x,double y,string title,double width)
        {s.Text(x,y,title,100);s.Line(x,y-80,x+Math.Max(600,width),y-80);}
        private static void DrawTypeMember(Sheet s,RebarProject p,RebarMember m,string code,int count,Dictionary<string,string> plateCodes)
        {
            if(m.SurfaceTriangles!=null&&m.SurfaceTriangles.Count>0){DrawProjectedMember(s,p,m,code,count,plateCodes);return;}
            double w=m.Width,h=m.Height;var links=MemberConnections(p,m);
            DrawMemberGrooves(s,p,m,plateCodes);
            s.Text(0,h+1100,code+"  "+m.Material+"  数量 "+count+"（全楼）",130);
            DrawPanelFace(s,m,0,0,true);ViewTitle(s,0,-850,code+(m.Kind=="wall"?" 模板正视图":" 模板平面图"),w);
            foreach(var c in links){var q=LocalPoint(m,c.Geometry);double cy=m.Kind=="wall"?q[2]:Math.Abs(q[1]);s.Rect(q[0]-30,cy-30,60,60);s.Text(q[0]+80,cy+80,plateCodes[c.Uid],60);}
            double sectionX=w+1400;
            if(m.Kind=="wall"&&!string.IsNullOrWhiteSpace(m.DetailParameters))
            {
                var section=new Sheet();DrawConstruction(section,m);
                foreach(var item in section.Items.Where(v=>v.Kind=="line"&&v.Role=="轮廓")){item.X+=sectionX;item.X2+=sectionX;item.Y+=h;item.Y2+=h;s.Items.Add(item);}
            }
            else s.Rect(sectionX,0,m.Thickness,h);
            s.Dimension(sectionX,0,sectionX+m.Thickness,0,-220);ViewTitle(s,sectionX,-850,"厚度及构造截面",m.Thickness+450);
            s.Rect(0,-1800,w,m.Thickness);s.Dimension(0,-1800,w,-1800,-220);ViewTitle(s,0,-2300,"厚度示意",w);
            var d=p.Drafts.SingleOrDefault(v=>v.MemberUid==m.Uid);double rx=w+m.Thickness+3200;
            if(m.Kind=="slab")
            {
                DrawPanelFace(s,m,rx,0,true);
                foreach(var c in links){var q=LocalPoint(m,c.Geometry);s.Rect(rx+q[0]-30,Math.Abs(q[1])-30,60,60);s.Text(rx+q[0]+80,Math.Abs(q[1])+80,plateCodes[c.Uid],60);}
                ViewTitle(s,rx,-850,code+" 连接件布置图",w);rx+=w+1600;
            }
            if(d==null||d.ModelFingerprint!=p.Model.Fingerprint){s.Text(rx,h,d==null?"配筋待补":"配筋草案已过期",90);return;}
            ValidateRebar(d,m);int faceIndex=0;
            foreach(var face in d.Groups.GroupBy(v=>v.Face))
            {
                double x=rx+faceIndex*(w+1600);DrawPanelFace(s,m,x,0,true);
                if(d.Cover.HasValue&&(m.Kind=="wall"||IsRectangularSlab(m)))foreach(var group in face)DrawBars(s,m,group,d.Cover.Value,x,0);
                ViewTitle(s,x,-850,code+" "+face.Key+" 配筋图",w);
                int row=0;foreach(var group in face){int number=faceIndex*2+row;s.Text(x,-1200-row*150,BarMark(number)+" "+group.Direction+" "+d.SteelGrade+" Φ"+N(group.Diameter.Value)+"@"+N(group.Spacing.Value),75);row++;}
                s.Text(x,-1600,d.Cover.HasValue?"保护层 c="+N(d.Cover.Value):"保护层未填写",75);faceIndex++;
            }
            // Only a concise missing-design flag stays on the sheet; operational guidance stays in the workbench.
            s.Text(0,-2800,"锚固、附加筋及预埋件加工参数待设计确认",70);
        }
        private static void DrawTypePlate(Sheet s,RebarConnection c,string code,int count)
        {
            var j=JObject.Parse(c.Parameters);
            s.LineRole="钢板";
            double u=s.PlotScale;
            s.Text(0,17*u,code+"   "+c.Type+"   本次 "+count+" 件",4*u);
            double w=(double?)(j["PlateWidth"]??j["BaseHeight"])??0,h=(double?)(j["PlateHeight"]??j["LegLength"])??0;
            if(j["BaseWidth"]!=null)h=2*(double)j["BaseWidth"]+((double?)j["CenterGap"]??0);
            double a=(double?)(j["Leg1Length"]??j["WallLegLength"])??0,b=(double?)(j["Leg2Length"]??j["SlabLegLength"])??0;
            if(a>0&&b>0)
            {
                w=(double?)(j["PlateWidth"]??j["PlateHeight"])??0;
                bool corner=j["Leg1Length"]!=null;
                s.Text(0,5*u,corner?"第一肢":"墙肢",2.8*u);
                DrawPlate(s,j,0,-a,w,a,corner?"corner":"leg");
                double next=DrawingBounds(s.Items.Skip(1))[2]+32*u;
                s.Text(next,5*u,corner?"第二肢":"板肢",2.8*u);
                DrawPlate(s,j,next,-b,w,b,corner?"corner":"leg");
            }
            else if(w>0&&h>0)DrawPlate(s,j,0,-h,w,h,j["BaseWidth"]!=null?"slab":j["LeftBolt"]!=null?"straight":"cover");
            else s.Text(0,0,"尺寸待补",3*u);
        }
    }
}
