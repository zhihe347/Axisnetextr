using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    internal sealed class PlacementTarget
    {
        public string Id {get;set;}
        public int[] Vertices {get;set;}
    }

    internal sealed class PlacementEdit
    {
        public string Kind {get;set;}
        public string Id {get;set;}
        public string Host {get;set;}
        public string Floor {get;set;}
        public double Dx {get;set;}
        public double Dy {get;set;}
        public double Minimum {get;set;}
        public double Before {get;set;}
        public double After {get;set;}
        public double Width {get;set;}
        public bool Coupled {get;set;}
        public double[][] Panels {get;set;}
        public double[] Axis {get;set;}
        public double Left {get;set;}
        public double Right {get;set;}
        public double Length {get;set;}
        public List<PlacementTarget> Targets {get;set;}
        [JsonIgnore] public string Name {get;set;}
        [JsonIgnore] public string LinkedNames {get;set;}
        [JsonIgnore] public string Wall {get;set;}
        [JsonIgnore] public double[] Old {get;set;}
        private double suggestedX, suggestedY, suggestedAfter;
        internal void KeepSuggestion()
        {
            suggestedX=Dx;
            suggestedY=Dy;
            suggestedAfter=After;
        }
        internal int MainAxis => Math.Abs(suggestedX)>=Math.Abs(suggestedY)?0:1;
        internal string AxisName => MainAxis==0?"X":"Y";
        internal double Delta => MainAxis==0?Dx:Dy;
        internal double Suggested => MainAxis==0?suggestedX:suggestedY;
        internal bool Manual => Math.Abs(Delta-Suggested)>1e-7;
        internal string PointLabel => Kind=="opening"?"洞口中心":Kind=="junction"?"墙轴线":"墙端";
        internal string InputLabel => Kind=="opening"?"洞口平移":Kind=="junction"?"交点平移":"墙端移动";
        internal string SuggestedText => DeltaText(suggestedX,suggestedY);
        internal void Restore()
        {
            Dx=suggestedX;Dy=suggestedY;After=suggestedAfter;
        }

        // A single scalar moves the original targets along the proposed line.
        // Neither the host wall nor the set of coupled vertices can be edited here.
        internal string SetValue(double mm, bool asCoordinate)
        {
            // Normalise imported sub-micron residue before a trial is fingerprinted.
            double delta=Math.Round(asCoordinate?mm-Coordinate:mm,6,MidpointRounding.AwayFromZero);
            if (!StructuralLayoutWorkflow.Finite(delta))return "请输入有效的毫米数。";
            if (Math.Abs(delta)<1e-7)return "不移动此项时，请取消左侧勾选。";
            if (Math.Abs(delta-Suggested)<1e-7){Restore();return null;}
            double factor=delta/Suggested;
            double x=suggestedX*factor, y=suggestedY*factor;
            double after=Before+(suggestedAfter-Before)*factor;
            if (!StructuralLayoutWorkflow.Finite(x+y+after))return "输入超出可用范围。";
            if (Kind=="opening")
            {
                double along=x*Axis[0]+y*Axis[1];
                double l=Left+along, r=Right+along;
                if(l < -1e-5 || r>Length+1e-5)return "洞口越过墙端，请调整位置。";
                after=Panels.Max(panel=>Math.Min(l-panel[0],panel[1]-r));
            }
            else if (after<=1e-5)return Kind=="wall_end"?"墙端越过相邻节点。":"调整后两条墙线交叉。";
            Dx=x;Dy=y;After=after;
            return null;
        }
        internal void ValidateInput()
        {
            if (!StructuralLayoutWorkflow.Finite(Dx+Dy) || Math.Abs(Delta)<1e-7 ||
                Math.Abs(Dx*suggestedY-Dy*suggestedX)>1e-6*Math.Max(1,Math.Abs(Delta)))
                throw new InvalidOperationException("调整方向与原构件不符。");
            if (Manual)
            {
                string error=SetValue(Delta,false);
                if(error!=null)throw new InvalidOperationException(error);
            }
        }
        [JsonIgnore] public string Subject => Kind=="opening"?Name+" · "+Wall:Name;
        [JsonIgnore] public string Movement => DeltaText(Dx,Dy);
        [JsonIgnore] public string Description => Kind=="wall_end"?"端板宽度":
            Kind=="junction"?"内墙交点":Coupled?"相交墙联动":"洞边净距";
        [JsonIgnore] public string Position => AxisName+" = "+N(Coordinate)+" → "+N(Coordinate+Delta)+" mm";
        [JsonIgnore] internal double Coordinate
        {
            get
            {
                int i=MainAxis;
                return Kind=="wall_end"?Old[3*Targets[0].Vertices[0]+i]:(Old[i]+Old[i+3])/2;
            }
        }
        internal static string N(double n)=>n.ToString("0.##",CultureInfo.InvariantCulture);
        internal static string DeltaText(double x,double y)
        {
            string AxisValue(string axis,double d) => axis+(d<0?" −":" +")+N(Math.Abs(d));
            return string.Join("，",new []{Math.Abs(x)>1e-6?AxisValue("X",x):null,Math.Abs(y)>1e-6?AxisValue("Y",y):null}
                .Where(k=>k!=null))+" mm";
        }
        internal string Distance => (Kind=="opening"?"按原建议板边量取的净距":Kind=="wall_end"?"端板可用宽度":"节点间可用宽度")
            +" "+N(Before)+" → "+N(After)+" mm，要求 "+N(Minimum)+" mm";
    }

    internal sealed class PlacementShortage
    {
        public string Id {get;set;}
        public double Before {get;set;}
        public double Minimum {get;set;}
    }

    internal sealed class PlacementResult
    {
        public string Status {get;set;}
        public string Reason {get;set;}
        public List<string[]> Problems {get;set;}
        public List<string[]> Remaining {get;set;}
        public List<PlacementShortage> Shortages {get;set;}
        [JsonIgnore] internal string Unresolved {get;set;}
        public List<PlacementEdit> Edits {get;set;}=new List<PlacementEdit>();
        internal string Explanation
        {
            get
            {
                if(Status=="search_incomplete")return "搜索时间已到，尚未得到完整建议。";
                if(Status=="compatible")return "各墙可以分缝，相交墙的节点分法一致。";
                if(Status=="local")return Remaining?.Count>0?"仍有 "+Remaining.Count+" 组墙段无法分缝。":"单墙可分缝，相交墙的节点方案尚不一致。";
                if(Reason=="no_blocked_wall")return "当前加权条件下各墙均有分缝路径，请检查板区、估价和跨层条件。";
                if(Reason=="incomplete"||Reason=="source")return "无法完整读取墙段或洞口归属，请核对划分范围。";
                return "当前墙长、节点和锁定范围内未找到可复核的移动方案。";
            }
        }
    }

    internal sealed class PlacementTrial
    {
        public ArrangementScheme Draft;
        public string SpanChanges;
        public JObject Source;
        public string Fingerprint => (string)Source["source_fingerprint"];
    }

    public sealed partial class LayoutFeedbackSource
    {
        internal string PlacementMember(string id) => id!=null && members.TryGetValue(id,out var key)?key:null;
        internal string PlacementNative(string id) => id!=null && native.TryGetValue(id,out var key)?key:null;
        internal string OpeningKey(string id) => Live?id:Project.Structure.Bindings.Single(b=>b.NativeId==id).SourceId;
    }

    internal sealed class PlacementReview
    {
        private readonly LayoutFeedbackSource model;
        private readonly JObject snapshot;
        private readonly Dictionary<string,LayoutInputElement> elements;
        private readonly string stamp;
        private readonly string architecture;
        private readonly string bindings;
        private readonly HashSet<string> locked=new HashSet<string>();
        private readonly bool weighted;
        internal int WallRemainderLimit { get; set; }=4;
        private readonly bool waiveHeight;
        private PlacementResult latest;

        internal PlacementReview(LayoutFeedbackSource input,bool isWeighted,bool skipHeight)
        {
            model=input;
            snapshot=(JObject)input.Snapshot.DeepClone();
            elements=snapshot["source_elements"].ToObject<List<LayoutInputElement>>().ToDictionary(v=>v.Id);
            stamp=ArrangementEngine.Stamp(model.Scheme);
            architecture=ArchitecturalWorkflow.Stamp(model.Project);
            bindings=MappingState();
            weighted=isWeighted;waiveHeight=skipHeight;
            foreach(var m in input.Scheme.Members.Where(x=>x.Locked || x.CantileverDirection!=null || x.DirectionLocked || !x.Included))
            {
                var key=model.PlacementNative(m.Id);
                if(key!=null)locked.Add(key);
            }
            foreach(var el in elements.Values)
            {
                var fields=PhaseTwoSourceCapture.ParseScalar(el.Content);
                if((bool?)fields["Locked"]==true || (bool?)fields["IsLocked"]==true ||
                    new[]{"SlicingSchemeId","ParentElementUid","SegmentId"}.Any(k=>!string.IsNullOrWhiteSpace((string)fields[k])))locked.Add(el.Id);
            }
        }

        private string MappingState()
        {
            if(model.Live)return "";
            var ws=model.Project.Structure;
            return JsonConvert.SerializeObject(new{ws.ModelStamp,ws.BuiltStamp,ws.BuiltSchemeId,ws.SelectedId,ws.Bindings});
        }
        internal void CheckSource()
        {
            if(stamp!=ArrangementEngine.Stamp(model.Scheme) || architecture!=ArchitecturalWorkflow.Stamp(model.Project) ||
                bindings!=MappingState() || (!model.Live && !model.Project.Structure.Schemes.Contains(model.Scheme)))
                throw new InvalidOperationException("布置或门窗信息已改变，请重新计算。");
        }

        internal JObject Request(bool allowStructure) => new JObject {
            ["locked_ids"]=JArray.FromObject(locked.OrderBy(id=>id,StringComparer.Ordinal)),
            ["allow_structure"]=allowStructure
        };

        internal PlacementResult FromPartition(JObject raw)
        {
            if(raw==null || (string)raw["source_fingerprint"]!=model.Fingerprint ||
                (bool?)raw["allow_structure"]!=true || (bool?)raw["height_waived"]!=waiveHeight ||
                (int?)raw["wall_exception_limit"]!=WallRemainderLimit ||
                !(raw["locked_ids"] is JArray ids) || !locked.SetEquals(ids.Values<string>()))return null;
            return Read(raw);
        }

        internal async Task<PlacementResult> Search(string serviceRoot,string output,bool allowStructure,
            CancellationToken cancel,Action<string> progress)
        {
            latest=null;
            CheckSource();
            string services=CompleteConstraintRunner.ResolveServices(serviceRoot,out bool development);
            string python=CompleteConstraintRunner.FindPython(services,development);
            var copy=(JObject)snapshot.DeepClone();
            copy["junction_height_check_waived"]=waiveHeight && weighted;
            var controls=Request(allowStructure);
            var result=await CompleteConstraintRunner.RunWithBackgroundGatewayAsync(python,services,output,copy,
                new JObject{["coordinate_tolerance_mm"]=1e-6,["area_tolerance_mm2"]=1e-6,["wall_exception_limit"]=WallRemainderLimit},controls,"opening_review",90,
                (request,token)=>throw new InvalidOperationException("调整建议不调用模型写入。"),cancel,progress);
            cancel.ThrowIfCancellationRequested();
            return Read(result["result"] as JObject);
        }

        internal PlacementResult Read(JObject raw)
        {
            CheckSource();
            if((string)raw?["source_fingerprint"]!=model.Fingerprint || (bool?)raw?["automatic_model_writeback"]!=false)
                throw new InvalidOperationException("建议与当前模型不对应，请重新计算。");
            var plan=raw.ToObject<PlacementResult>();
            var unique=new HashSet<string>();
            foreach(var e in plan.Edits)
            {
                if(!unique.Add(e.Id) || !elements.TryGetValue(e.Id,out var target) || target.Geometry==null ||
                    target.Geometry.Length!=9 || !StructuralLayoutWorkflow.Finite(e.Dx+e.Dy+e.Minimum+e.After) ||
                    Math.Abs(e.Dx)+Math.Abs(e.Dy)<1e-6 || e.Minimum<=0 || e.After+1e-6<e.Minimum ||
                    e.Targets==null || e.Targets.Count==0 || e.Targets[0].Id!=e.Id ||
                    !new[]{"opening","wall_end","junction"}.Contains(e.Kind))
                    throw new InvalidOperationException("移动量或目标不完整。");
                var wall=Member(model.Scheme,e.Host??e.Id);
                if(wall.Kind!="wall" || wall.Locked)throw new InvalidOperationException("关联墙已锁定或不在本层。");
                e.Old=target.Geometry.ToArray();
                e.KeepSuggestion();
                e.Wall=wall.Name;
                if(e.Kind=="opening")
                {
                    var aperture=Hole(wall,e.Id);
                    if(target.Kind!="opening" || e.Targets.Count!=1 || !e.Targets[0].Vertices.SequenceEqual(new[]{0,1}) ||
                       !Along(target.Geometry,e.Dx,e.Dy) || e.Panels==null || e.Panels.Length==0 || e.Axis?.Length!=2 || e.Panels.Any(b=>b?.Length!=2))
                        throw new InvalidOperationException("洞口仅能沿原墙平移。");
                    e.Name=string.IsNullOrWhiteSpace(aperture.Label)?
                        ((bool?)PhaseTwoSourceCapture.ParseScalar(target.Content)["IsDoor"]==true?"门洞":"窗洞")+" "+PlacementEdit.N(e.Width):aperture.Label;
                }
                else
                {
                    if(target.Kind!="wall" || (e.Kind=="wall_end" && (e.Targets.Count!=1 ||
                        e.Targets[0].Vertices.Length!=1 || !Along(target.Geometry,e.Dx,e.Dy))))
                        throw new InvalidOperationException("墙端调整方向不符。");
                    e.Name=wall.Name+(e.Kind=="junction"?" · 交点":" · 墙端");
                }
                foreach(var t in e.Targets)
                {
                    if(!elements.TryGetValue(t.Id,out var el)||locked.Contains(t.Id)||el.FloorId!=target.FloorId||
                       t.Vertices==null||t.Vertices.Length==0||t.Vertices.Distinct().Count()!=t.Vertices.Length||
                       t.Vertices.Any(i=>i<0||i>=el.Geometry.Length/3-1)||
                       (e.Kind!="opening" && el.Kind!="wall" && el.Kind!="slab"))
                        throw new InvalidOperationException("联动范围包含锁定、跨层或缺失构件。");
                }
            }
            string WallName(string id)=>model.Scheme.Members.FirstOrDefault(x=>x.Id==model.PlacementMember(id))?.Name;
            foreach(var e in plan.Edits.Where(e=>e.Kind=="junction"))
                e.LinkedNames=string.Join("、",e.Targets.Skip(1).Select(t=>WallName(t.Id)).Where(n=>!string.IsNullOrWhiteSpace(n)));
            if(plan.Remaining!=null && plan.Remaining.Count>0)
            {
                var lines=new List<string>();
                foreach(var group in plan.Remaining)
                {
                    var names=string.Join("、",group.Select(WallName).Where(n=>!string.IsNullOrWhiteSpace(n)));
                    if(names.Length==0)continue;
                    var end=plan.Shortages?.FirstOrDefault(s=>group.Contains(s.Id));
                    lines.Add(end==null?names:names+" 端板可用 "+PlacementEdit.N(end.Before)+" mm，需 "+
                        PlacementEdit.N(end.Minimum)+" mm，还差 "+PlacementEdit.N(end.Minimum-end.Before)+" mm");
                }
                if(lines.Count>0)plan.Unresolved="未解决  "+string.Join("。",lines)+"。";
            }
            latest=plan;
            return plan;
        }
        private static bool Along(double[] g,double x,double y) =>
            Math.Abs((g[3]-g[0])*y-(g[4]-g[1])*x)<=1e-6*Math.Max(1,Math.Abs(x)+Math.Abs(y));

        private ArrangementMember Member(ArrangementScheme scheme,string native)
        {
            var m=scheme.Members.SingleOrDefault(x=>x.Id==model.PlacementMember(native));
            if(m==null || !m.Included)throw new InvalidOperationException("找不到对应墙段或板区，请重新读取。");
            return m;
        }
        private ArchitecturalItem Hole(ArrangementMember wall,string native)
        {
            var id=model.OpeningKey(native);
            return ArrangementEngine.Openings(model.Project,wall).SingleOrDefault(o=>o.Id==id)
                ?? throw new InvalidOperationException("洞口未唯一关联到宿主墙。");
        }
        private static string Coords(IEnumerable<double> points) =>
            string.Join(",",points.Select(x=>x.ToString("R",CultureInfo.InvariantCulture)));

        private static void CheckPosition(double[] xy,double[] g)
        {
            if(g.Length!=3*(xy.Length/2+1) || xy.Length%2!=0 ||
                xy.Where((x,i)=>!StructuralLayoutWorkflow.Finite(x)||Math.Abs(x-g[3*(i/2)+i%2])>1e-5).Any())
                throw new InvalidOperationException("方案坐标与模型不一致，请核对原布置。");
        }
        private static void Translate(LayoutInputElement element,PlacementTarget t,PlacementEdit edit,JObject copy)
        {
            var g=element.Geometry;
            double u=g[3]-g[0],v=g[4]-g[1],oldLength=Math.Sqrt(u*u+v*v);
            foreach(var i in t.Vertices){g[3*i]+=edit.Dx;g[3*i+1]+=edit.Dy;}
            int count=g.Length/3-1;
            if(element.Kind=="wall" && (u*(g[3]-g[0])+v*(g[4]-g[1])<=1e-6 || oldLength<=1e-6))
                throw new InvalidOperationException("墙端不能越过另一端。");
            for(int axis=0;axis<2;axis++)g[3*count+axis]=Enumerable.Range(0,count).Average(i=>g[i*3+axis]);
            if(element.Kind!="wall" || t.Vertices.Length!=1 || !(copy["wall_construction_sections"]?[element.Id] is JArray sections))return;
            if(edit.Kind!="wall_end")throw new InvalidOperationException("分段构造墙须先核对节点位置。");
            double length=(edit.Dx*u+edit.Dy*v)/oldLength*(t.Vertices[0]==0?-1:1);
            if (sections.Count==0)throw new InvalidOperationException("墙端缺少构造分段。");
            if(t.Vertices[0]==0)
                for(int j=0;j<sections.Count;j++)
                {
                    if(j>0)sections[j]["start_mm"]=(double)sections[j]["start_mm"]+length;
                    sections[j]["end_mm"]=(double)sections[j]["end_mm"]+length;
                }
            else sections.Last["end_mm"]=(double)sections.Last["end_mm"]+length;
            if (sections.Any(part=>(double)part["end_mm"] <= (double)part["start_mm"]+1e-6))
                throw new InvalidOperationException("墙端越过构造分段边界。");
        }
        private static void RequireOriginal(List<PlacementEdit> selection,PlacementResult result)
        {
            if(selection==null || selection.Count==0 || result==null ||
               selection.Any(o=>!result.Edits.Contains(o)) || selection.Distinct().Count()!=selection.Count)
                throw new InvalidOperationException("请先选取本次计算中的调整项。");
        }

        internal PlacementTrial Trial(List<PlacementEdit> selected)
        {
            CheckSource();
            RequireOriginal(selected,latest);
            var next=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(model.Scheme));
            var copy=(JObject)snapshot.DeepClone();
            var list=copy["source_elements"].ToObject<List<LayoutInputElement>>();
            var lookup=list.ToDictionary(e=>e.Id);
            var touched=new HashSet<string>();
            var changed=new HashSet<string>();
            var affectedSlabs=new HashSet<string>();
            foreach(var edit in selected)
            {
                edit.ValidateInput();
                foreach(var t in edit.Targets)
                {
                    if(!touched.Add(t.Id)||locked.Contains(t.Id))throw new InvalidOperationException("同一构件存在冲突或已锁定。");
                    var el=lookup[t.Id];
                    var m=Member(next,el.Kind=="opening"?edit.Host:t.Id);
                    var floor=next.Floors.Single(f=>f.SourceId==m.FloorId);
                    if(m.Locked||m.CantileverDirection!=null)throw new InvalidOperationException("锁定构件及悬挑根边保持原位。");
                    changed.Add(m.FloorId);
                    if(el.Kind=="opening")
                    {
                        var hole=Hole(m,t.Id);
                        var xy=ArchitecturalWorkflow.Points(hole.Coordinates);
                        CheckPosition(xy.Select((v,i)=>v+(i%2==0?floor.OffsetX:floor.OffsetY)).ToArray(),el.Geometry);
                        if(m.OpeningOffsets==null)m.OpeningOffsets=new Dictionary<string,double[]>();
                        if(!m.OpeningOffsets.TryGetValue(hole.Id,out var prior))prior=new[]{0d,0d};
                        m.OpeningOffsets[hole.Id]=new[]{prior[0]+edit.Dx,prior[1]+edit.Dy};
                    }
                    else
                    {
                        CheckPosition(model.Live?ArrangementEngine.Geometry(model.Scheme,Member(model.Scheme,t.Id)):
                            ArrangementEngine.PanelGeometry(model.Scheme,Member(model.Scheme,t.Id)),el.Geometry);
                        var points=ArchitecturalWorkflow.Points(m.Coordinates);
                        var priorPoints=(double[])points.Clone();
                        foreach(var i in t.Vertices){points[2*i]+=edit.Dx;points[2*i+1]+=edit.Dy;}
                        if(el.Kind=="slab" && (!ArrangementEngine.Rectangle(points) ||
                            Enumerable.Range(0,points.Length/2).Any(k=>{
                                int a=2*k,b=(a+2)%points.Length;
                                return (points[b]-points[a])*(priorPoints[b]-priorPoints[a])+
                                    (points[b+1]-points[a+1])*(priorPoints[b+1]-priorPoints[a+1])<=0;
                            })))throw new InvalidOperationException("调整将破坏板区边界。");
                        m.Coordinates=Coords(points);
                        if(m.Kind=="slab")m.LoadsReviewed=false;
                    }
                    if(m.Kind=="wall")
                    {
                        var original=model.Scheme.Members.Single(w=>w.Id==m.Id);
                        affectedSlabs.UnionWith(ArrangementEngine.AdjacentSlabs(model.Scheme,original).Select(s=>s.Id));
                        affectedSlabs.UnionWith(ArrangementEngine.AdjacentSlabs(next,m).Select(s=>s.Id));
                    }
                    m.Reviewed=m.BearingReviewed=false;
                    Translate(el,t,edit,copy);
                }
            }
            // The editor automatically updates unlocked spans. Resolve them on
            // this exact copy before calculating contacts and the trial signature.
            var spanChanges=new List<string>();
            if(!model.Live && ArrangementEngine.RefreshAutomaticDirections(model.Project,next)>0)
            {
                var oldSpans=model.Scheme.Members.Where(s=>s.Kind=="slab").ToDictionary(s=>s.Id,s=>s.Direction);
                foreach(var slab in next.Members.Where(s=>s.Kind=="slab" && s.Included && oldSpans[s.Id]!=s.Direction))
                    changed.Add(slab.FloorId);
            }
            // Recompute supports using the adjusted openings and both adjacent slab
            // boundaries. Do not carry the old bearing review across the change.
            var supports=copy["slab_support_snapshots"] as JObject ?? new JObject();
            var contacts=copy["actual_support_edge_snapshots"] as JObject ?? new JObject();
            var profile=copy["project_conditions"].ToObject<SlicingCostProfile>();
            if(weighted)profile.WallSlabInstallationGapMm=(profile.RankedConstruction??new RankedSlicingConstruction()).WallSlabInstallationGapMm;
            foreach(var m in next.Members.Where(m=>m.Included && changed.Contains(m.FloorId)))
            {
                string id=model.PlacementNative(m.Id);
                if(id==null || !lookup.TryGetValue(id,out var el))throw new InvalidOperationException("当前选区缺少联动构件。");
                if(m.Kind=="wall")
                {
                    CheckPosition(model.Live?ArrangementEngine.Geometry(next,m):ArrangementEngine.PanelGeometry(next,m),el.Geometry);
                    continue;
                }
                if(m.Kind!="slab")continue;
                var previous=model.Scheme.Members.Single(row=>row.Id==m.Id).Direction;
                if(m.Direction!=previous)
                {
                    if(m.Direction!="X" && m.Direction!="Y")
                        throw new InvalidOperationException(m.Name+" 调整后无法确定跨向。");
                    LayoutFeedbackSource.UpdateSpan(el,m.Direction);
                    spanChanges.Add(m.Name+" "+previous+" → "+m.Direction);
                }
                var span=ArrangementEngine.Supports(model.Project,next,m,m.Direction);
                if(!span.CandidateComplete||span.PendingOpeningIds.Count!=0)
                    throw new InvalidOperationException(m.Name+" 调整后支承不完整，请保留这一处墙体。");
                if(affectedSlabs.Contains(m.Id))m.BearingReviewed=false;
                string Native(string mid)=>model.PlacementNative(mid)??throw new InvalidOperationException("支承墙不在当前选区内。");
                var rows=PhaseTwoModelAdapter.SupportSnapshot(m,span,profile);
                rows["source_member_id"]=m.Id;rows["slab_id"]=id;
                foreach(JObject segment in (JArray)rows["support_segments"])
                    segment["wall_id"]=Native((string)segment["wall_id"]);
                supports[id]=rows;
                contacts[id]=new JObject{["slab_id"]=id,["source_member_id"]=m.Id,["span_direction"]=m.Direction,["bearing_reviewed"]=m.BearingReviewed,
                    ["edges"]=CompleteConstraintSourceCapture.CaptureEdges(ArrangementEngine.InspectEdges(model.Project,next,m),m,profile,model.Live,Native)};
            }
            next.Id=Guid.NewGuid().ToString();
            next.Name=model.Scheme.Name+" · 分缝调整";
            next.ConfirmedStamp=null;next.AdjustmentsAccepted=false;
            next.AdjustmentNote=(next.AdjustmentNote??"")+"\n"+string.Join("\n",selected.Select(e=>e.Subject+"  "+e.Movement+(e.Manual?"（手动，原建议 "+e.SuggestedText+"）":"")));
            string changes=spanChanges.Count>0?"跨向调整  "+string.Join("、",spanChanges):"";
            if(changes.Length>0)next.AdjustmentNote+="\n"+changes;
            if(!model.Live)
            {
                var issues=ArrangementEngine.Check(model.Project,next).Where(i=>i.Blocking).ToList();
                if(issues.Count>0)throw new InvalidOperationException(issues[0].Message);
            }
            copy["slab_support_snapshots"]=supports;copy["actual_support_edge_snapshots"]=contacts;
            copy["source_elements"]=JArray.FromObject(list);
            copy["source_fingerprint"]=StructuralLayoutWorkflow.InputFingerprint(list);
            copy["input_token"]="layout-trial:"+(string)copy["source_fingerprint"];
            copy["existing_structure"]=JValue.CreateNull();
            copy.Remove("complete_support_context_recovery");copy.Remove("support_context_recovery");
            return new PlacementTrial{Draft=next,Source=copy,SpanChanges=changes};
        }
    }
}
