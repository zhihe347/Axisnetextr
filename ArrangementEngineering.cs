using System;
using System.Collections.Generic;
using System.Linq;
namespace Axisnetextr
{
    public sealed class ArrangementStageStatus
    {
        public string Stage {get;set;}
        public string Status {get;set;}
        public string Detail {get;set;}
    }
    public sealed class VerticalPathRow
    {
        public string MemberId {get;set;}
        public string FloorId {get;set;}
        public string Floor {get;set;}
        public string Member {get;set;}
        public string Supports {get;set;}
        public string Status {get;set;}
        public string Detail {get;set;}
    }
    public sealed class BearingSpan
    {
        public double Start {get;set;}
        public double End {get;set;}
        public double? ContactWidth {get;set;}
        public string WallId {get;set;}
    }
    public sealed class BearingEdge
    {
        public bool RequiredForDirection {get;set;}
        public bool IsCantileverRoot {get;set;}
        public bool IsCantileverFreeEdge {get;set;}
        public string Role {get{return IsCantileverRoot?"悬挑根边":IsCantileverFreeEdge?"悬挑自由边":RequiredForDirection?"当前跨向支承边":"其他边几何接触";}}
        public string Name {get;set;}
        public double[] Coordinates {get;set;}
        public List<BearingSpan> Spans {get;set;}=new List<BearingSpan>();
        public double Length {get;set;}
        public double CoveredLength {get;set;}
        public double? MinimumContactWidth {get;set;}
        public bool WidthKnown {get;set;}
        public string WidthStatus {get{return WidthKnown?"已取得":"待补";}}
    }
    public sealed class ArrangementInputSnapshot
    {
        public string Coordinates {get;set;}
        public string Id {get;set;}
        public string ParentId {get;set;}
        public string SourceId {get;set;}
        public string Name {get;set;}
        public string Kind {get;set;}
        public string Geometry {get;set;}
        public string Parameters {get;set;}
        public string Metadata {get;set;}
    }
    public sealed class ArrangementInputChange
    {
        public string Id {get;set;}
        public string Name {get;set;}
        public string Type {get;set;}
        public bool CanRefresh {get;set;}
        public List<string> AffectedIds {get;set;}=new List<string>();
        public override string ToString(){return Type+" · "+Name+" · 影响 "+AffectedIds.Count+" 个方案对象";}
    }
    public static partial class ArrangementEngine
    {
        public static List<ArrangementStageStatus> Stages(ArchitecturalProject p,ArrangementScheme s)
        {
            var issues=Check(p,s);var slabs=LayoutMembers(p,s).Where(m=>m.Kind=="slab"&&m.Included).ToList();
            Func<ArrangementMember,bool> bearingReady=m=>{try{return m.BearingReviewed&&BearingIssues(p,s,m).Count==0;}catch{return false;}};
            int geometry=issues.Count(x=>x.Blocking),physical=slabs.Count(m=>m.BoundaryRole!="PhysicalComponent"),bearing=slabs.Count(m=>!bearingReady(m)),loads=slabs.Count(m=>!m.LoadsReviewed||SlabDesignIssues(s,m).Count>0);
            return new List<ArrangementStageStatus>{
                new ArrangementStageStatus{Stage="建筑输入",Status=ArchitecturalWorkflow.ArchitectureCurrent(p)?"记录已核对":"待核对",Detail="楼层、来源与建筑要素的当前版本"},
                new ArrangementStageStatus{Stage="几何与建模参数",Status=geometry==0?"未发现阻断项":"需处理",Detail=geometry+" 项阻断、"+issues.Count(x=>!x.Blocking)+" 项提示"},
                new ArrangementStageStatus{Stage="实际板边界",Status=slabs.Count>0&&physical==0?"已标记核定":"待核定",Detail=physical+" 个板区仍采用参考边界"},
                new ArrangementStageStatus{Stage="支承与安装构造输入",Status=slabs.Count>0&&bearing==0?"输入已核对":"待核对",Detail=bearing+" 个板区待核对；不代表承载验算通过"},
                new ArrangementStageStatus{Stage="用途与荷载输入",Status=slabs.Count>0&&loads==0?"输入已核对":"待核对",Detail=loads+" 个板区待补；尚未写入计算工况"},
                new ArrangementStageStatus{Stage="结构与连接验算",Status="未接收计算结果",Detail="荷载组合、刚度、连接、施工阶段及承载结果需下游核验"},
                new ArrangementStageStatus{Stage="配筋、生产与安装",Status="未接收验收结果",Detail="仅有运输吊装预估时，不标记生产或安装完成"}};
        }
        public static List<VerticalPathRow> VerticalPaths(ArchitecturalProject p,ArrangementScheme s)
        {
            var result=new List<VerticalPathRow>();
            foreach(var m in LayoutMembers(p,s).Where(m=>LoadBearing(m)||(m.Included&&m.Kind=="slab")))
            {
                var f=s.Floors.FirstOrDefault(x=>x.SourceId==m.FloorId);if(f==null)continue;var row=new VerticalPathRow{MemberId=m.Id,FloorId=m.FloorId,Floor=f.Name,Member=m.Name};result.Add(row);
                if(m.Kind=="slab"){var support=Supports(p,s,m,m.Direction);row.Supports=string.Join("、",s.Members.Where(w=>support.WallIds.Contains(w.Id)).Select(w=>w.Name));row.Status=support.Complete?"同层几何路线完整":support.CandidateComplete?"待补洞口尺寸":"存在几何缺口";row.Detail=(m.CantileverDirection==null?"板":"悬挑根边")+" → 同层承重墙；未验证节点承载。";continue;}
                if(!f.Bottom.HasValue){row.Status="楼层标高待补";continue;}
                if(!s.Floors.Any(x=>x.Bottom<f.Bottom)){row.Status=string.IsNullOrWhiteSpace(s.FoundationNote)?"基础边界待核定":"已记录基础依据";row.Supports="基础/底部边界";row.Detail=s.FoundationNote??"尚未建立基础传力验证。";continue;}
                var lower=s.Floors.Where(x=>x.Bottom<f.Bottom&&x.Top.HasValue&&x.Top<=f.Bottom+Tolerance).OrderByDescending(x=>x.Top).FirstOrDefault();
                if(lower==null){row.Status="未匹配下层";row.Detail="存在重叠楼层或缺少对应下层，需核对来源与标高。";continue;}
                var g=Geometry(s,m);if(g.Length!=4){row.Status="墙几何无效";continue;}int axis=Math.Abs(g[2]-g[0])>=Math.Abs(g[3]-g[1])?0:1;
                var walls=s.Members.Where(w=>LoadBearing(w)&&s.Floors.Any(x=>x.SourceId==w.FloorId&&x.Bottom<f.Bottom&&x.Top.HasValue&&Math.Abs(x.Top.Value-lower.Top.Value)<=Tolerance)&&OnLine(g,Geometry(s,w))).ToList();
                var intervals=walls.SelectMany(w=>SolidIntervals(p,s,w,axis,null,false)).ToList();row.Supports=string.Join("、",walls.Select(w=>s.Floors.First(x=>x.SourceId==w.FloorId).Name+" / "+w.Name));
                bool complete=Covers(intervals,Math.Min(g[axis],g[axis+2]),Math.Max(g[axis],g[axis+2]));row.Status=complete?"上下层投影匹配":"需核对转换或错位";
                row.Detail=complete?"楼层间标高差 "+(f.Bottom.Value-lower.Top.Value).ToString("0.##")+" mm。":"该墙已纳入布置，传力方式待结构设计确定。";
            }return result.OrderBy(x=>s.Floors.First(f=>f.SourceId==x.FloorId).Bottom).ThenBy(x=>x.Member).ToList();
        }
        public static bool LoadBearing(ArrangementMember wall){return wall.Kind=="wall"&&wall.Included&&wall.StructuralRole=="Bearing";}
        public static IEnumerable<ArrangementMember> AdjacentSlabs(ArrangementScheme s,ArrangementMember wall)
        {
            var w=Geometry(s,wall);if(w.Length!=4)yield break;double pad=(wall.Thickness??0)/2+Tolerance;
            foreach(var slab in s.Members.Where(m=>m.Kind=="slab"&&m.FloorId==wall.FloorId))
            {var g=Geometry(s,slab);if(g.Length<6)continue;if(g.Where((v,j)=>j%2==0).Min()<=Math.Max(w[0],w[2])+pad&&g.Where((v,j)=>j%2==0).Max()>=Math.Min(w[0],w[2])-pad&&g.Where((v,j)=>j%2==1).Min()<=Math.Max(w[1],w[3])+pad&&g.Where((v,j)=>j%2==1).Max()>=Math.Min(w[1],w[3])-pad)yield return slab;}
        }
        public static void SetWallRole(ArchitecturalProject p,ArrangementScheme s,ArrangementMember wall,string role)
        {
            if(wall.Kind!="wall"||!new[]{"Bearing","NonBearing","Unknown"}.Contains(role))throw new InvalidOperationException("墙体结构角色无效。");
            if(wall.Locked&&wall.StructuralRole!=role)throw new InvalidOperationException("请先解除对象锁定再修改结构角色。");
            if(wall.StructuralRole==role)return;
            var affected=AdjacentSlabs(s,wall).ToList();
            wall.StructuralRole=role;wall.Reviewed=false;if(role=="NonBearing")wall.Included=false;
            affected.AddRange(s.Members.Where(m=>m.Kind=="slab"&&m.FloorId==wall.FloorId&&new[]{"X","Y"}.Any(d=>Supports(p,s,m,d).WallIds.Contains(wall.Id))));
            foreach(var m in affected.Distinct()){m.Reviewed=false;m.BearingReviewed=false;}s.ConfirmedStamp=null;
        }
        private static void FinishEdge(BearingEdge edge,double start,double end)
        {
            var cuts=edge.Spans.SelectMany(x=>new[]{Math.Max(start,x.Start),Math.Min(end,x.End)}).Concat(new[]{start,end}).Where(x=>x>=start&&x<=end).Distinct().OrderBy(x=>x).ToList();
            double minimum=double.PositiveInfinity;edge.WidthKnown=true;
            for(int i=1;i<cuts.Count;i++)
            {
                double a=cuts[i-1],b=cuts[i];if(b-a<=1e-8)continue;
                var candidates=edge.Spans.Where(x=>x.Start<=a+1e-8&&x.End>=b-1e-8).ToList();
                if(candidates.Count==0){edge.WidthKnown=false;continue;}
                edge.CoveredLength+=b-a;var known=candidates.Where(x=>x.ContactWidth.HasValue).ToList();
                if(known.Count==0)edge.WidthKnown=false;else minimum=Math.Min(minimum,known.Max(x=>x.ContactWidth.Value));
            }
            edge.MinimumContactWidth=double.IsPositiveInfinity(minimum)?(double?)null:minimum;
        }
        private static bool SlabBottomBelowFloor(ArrangementScheme scheme,ArrangementMember slab,double thickness)
        {
            var floor=scheme.Floors.FirstOrDefault(f=>f.SourceId==slab.FloorId);
            return floor?.Bottom!=null&&floor.Top.HasValue&&floor.Top.Value+slab.LevelOffset-thickness<=floor.Bottom.Value;
        }
        internal static void ValidateSlabThickness(ArrangementScheme scheme,ArrangementMember slab,double thickness)
        {
            if(!StructuralLayoutWorkflow.Finite(thickness)||thickness<=0)throw new InvalidOperationException("板厚须为正的有限数值。");
            if(SlabBottomBelowFloor(scheme,slab,thickness))throw new InvalidOperationException(slab.Name+"：板底须高于本层底标高，请调整板厚或板顶偏移。");
        }
        internal static int SetSlabThickness(ArrangementScheme scheme,IEnumerable<ArrangementMember> selection,double thickness)
        {
            var slabs=selection.Distinct().ToList();
            if(slabs.Count==0||slabs.Any(slab=>!scheme.Members.Contains(slab)||slab.Kind!="slab"))
                throw new InvalidOperationException("请选中要设置厚度的板区。");
            foreach(var slab in slabs)
            {
                if(slab.Locked)throw new InvalidOperationException(slab.Name+" 已锁定，请先解锁。");
                ValidateSlabThickness(scheme,slab,thickness);
            }
            return ApplyParameters(scheme,slabs,null,thickness,null,null,true);
        }
        public static List<ArrangementIssue> SlabDesignIssues(ArrangementScheme scheme,ArrangementMember slab)
        {
            var result=new List<ArrangementIssue>();Action<string> add=message=>result.Add(new ArrangementIssue{FloorId=slab.FloorId,MemberId=slab.Id,Message=slab.Name+"："+message});
            if(!StructuralLayoutWorkflow.Finite(slab.LevelOffset))add("板顶相对本层结构顶标高的偏移无效。");
            else if(slab.Thickness.HasValue&&SlabBottomBelowFloor(scheme,slab,slab.Thickness.Value))add("板底不高于本层底标高，请检查局部降板和板厚。");
            if(!new[]{"LayoutRegion","PhysicalComponent"}.Contains(slab.BoundaryRole))add("板边界类型无效。");
            if(!string.IsNullOrEmpty(slab.CantileverRootEdge)&&slab.CantileverDirection==null)add("悬挑根边无效，请重新选择。");
            if(new[]{slab.SuperimposedDeadLoad,slab.LiveLoad}.Any(v=>v.HasValue&&(!StructuralLayoutWorkflow.Finite(v.Value)||v<0)))add("附加恒载、活载须为非负有限数值，未知请留空。");
            if(slab.LoadsReviewed&&(!slab.SuperimposedDeadLoad.HasValue||!slab.LiveLoad.HasValue||string.IsNullOrWhiteSpace(slab.UseCategory)||string.IsNullOrWhiteSpace(slab.LoadBasis)))add("荷载输入核对缺少用途、数值或依据。");
            return result;
        }
        public static double SlabTop(ArrangementScheme s,ArrangementMember slab)
        {
            var f=s.Floors.Single(x=>x.SourceId==slab.FloorId);
            if(!f.Top.HasValue||!StructuralLayoutWorkflow.Finite(f.Top.Value)||!StructuralLayoutWorkflow.Finite(slab.LevelOffset))throw new InvalidOperationException("板顶标高未核定。");
            return f.Top.Value+slab.LevelOffset;
        }
        public static List<BearingEdge> InspectEdges(ArchitecturalProject p,ArrangementScheme s,ArrangementMember slab)
        {
            return new[]{"X","Y"}.SelectMany(direction=>Supports(p,s,slab,direction).Edges).ToList();
        }
        public static List<ArrangementIssue> BearingIssues(ArchitecturalProject p,ArrangementScheme s,ArrangementMember slab)
        {
            var result=new List<ArrangementIssue>();var r=Supports(p,s,slab,slab.Direction);
            Action<string,bool> add=(msg,block)=>result.Add(new ArrangementIssue{FloorId=slab.FloorId,MemberId=slab.Id,Message=slab.Name+"："+msg,Blocking=block});
            if(slab.RequiredBearing.HasValue&&(!StructuralLayoutWorkflow.Finite(slab.RequiredBearing.Value)||slab.RequiredBearing<=0))add("要求搁置长度须为正的有限数值。",true);
            if(slab.RequiredBearing>0&&r.CandidateComplete)foreach(var edge in r.Edges.Where(e=>e.RequiredForDirection))
            {
                if(!edge.WidthKnown)add(edge.Name+"：墙厚或接触信息不完整，无法核对搁置长度。",true);
                else if(edge.MinimumContactWidth+1e-6<slab.RequiredBearing)add(edge.Name+"：最小有效搁置 "+edge.MinimumContactWidth.Value.ToString("0.##")+" mm，小于要求 "+slab.RequiredBearing.Value.ToString("0.##")+" mm。",true);
            }
            // Geometry checks remain usable for old projects. This is a separate construction
            // readiness flag, never a substitute for structural analysis or a hidden fixed support.
            if(slab.BearingReviewed&&slab.BoundaryRole!="PhysicalComponent")add("当前仍为板区参考边界，请先核定实际构件边界再确认搁置构造。",true);
            if(slab.BearingReviewed&&!r.Complete)add("几何支承不完整或洞口尺寸未核定，不能确认支承构造。",true);
            if(slab.BearingReviewed&&slab.CantileverDirection!=null&&slab.ConnectionType=="Simple")add("请为悬挑根边核定可传弯矩的连接条件。",true);
            if(slab.BearingReviewed&&(!slab.RequiredBearing.HasValue||string.IsNullOrWhiteSpace(slab.ConnectionBasis)||!new[]{"Simple","Continuous","Elastic","Custom"}.Contains(slab.ConnectionType)||!new[]{"TemporaryRequired","NoTemporaryRequired"}.Contains(slab.InstallationSupport)))add("支承构造核对缺少搁置要求、连接依据或安装阶段条件。",true);
            return result;
        }
        public static string BearingStatus(ArchitecturalProject p,ArrangementScheme s,ArrangementMember slab)
        {
            var r=Supports(p,s,slab,slab.Direction);
            return (!r.CandidateComplete?"几何缺口":!r.Complete?"待补洞口尺寸":"几何匹配")+" / "+(slab.BearingReviewed&&BearingIssues(p,s,slab).Count==0?"构造已核对":"构造待核对")+" / 承载与连接验算未执行";
        }
        public static string DirectionReason(ArchitecturalProject p,ArrangementScheme s,ArrangementMember slab)
        {
            var g=Geometry(s,slab);if(!Rectangle(g))return "当前自动跨向仅支持正交矩形；保留原轮廓，未推定特殊板跨向。";
            if(slab.CantileverDirection!=null)
            {
                var support=Supports(p,s,slab,slab.CantileverDirection);
                var root=support.Edges.Single(e=>e.IsCantileverRoot);
                return "悬挑根边："+root.Name+"。"+(!support.CandidateComplete?"根边存在支承缺口。":support.Complete?"根边几何支承完整。":"根边待补洞口尺寸。")+"悬挑方向由根边指向自由边。";
            }
            bool x=Supports(p,s,slab,"X").CandidateComplete,y=Supports(p,s,slab,"Y").CandidateComplete;
            return "X："+(x?"支承路线完整":"存在缺口")+"；Y："+(y?"支承路线完整":"存在缺口")+"。"+(slab.DirectionLocked?"用户已锁定跨向，自动推荐不改写。":x&&y?"两向均有几何支承，当前按短跨给出几何建议；尚未按荷载和板型优化。":"按具有完整路线的方向给出建议。无完整路线时保留未定。");
        }
        public static List<ArrangementInputSnapshot> Snapshot(ArchitecturalProject p)
        {
            var result=p.Sources.Select(f=>new ArrangementInputSnapshot{Id="floor:"+f.Id,SourceId=f.Id,Kind="floor",Name=f.FloorName,Geometry=Pack(f.Path,f.FileHash,f.BaseX,f.BaseY,Pack((f.Scope??new double[0]).Cast<object>().ToArray()),f.AxisLayer,f.WallLayer,f.Bottom,f.Top,f.MillimetresPerUnit,f.CalibrationIdentity),Parameters="",Metadata=f.FloorName}).ToList();
            result.AddRange(p.Items.Select(a=>new ArrangementInputSnapshot{Id=a.Id,SourceId=a.SourceId,ParentId=a.ParentId,Kind=a.Kind,Name=a.Label,Coordinates=a.Coordinates,Geometry=Pack(a.SourceId,a.Kind,a.Coordinates,a.ParentId,a.Excluded,Pack((a.SolidSegments??new List<string>()).Cast<object>().ToArray())),Parameters=Pack(a.Height,a.Sill,a.Thickness,a.OpeningType,a.OpeningBaseOffset),Metadata=Pack(a.Label,a.Evidence)}));return result;
        }
        public static List<ArrangementInputChange> InputChanges(ArchitecturalProject p,ArrangementScheme s)
        {
            var old=s.InputSnapshot??new List<ArrangementInputSnapshot>();var now=Snapshot(p);var result=new List<ArrangementInputChange>();
            foreach(var id in old.Select(x=>x.Id).Union(now.Select(x=>x.Id)))
            {
                var a=old.FirstOrDefault(x=>x.Id==id);var b=now.FirstOrDefault(x=>x.Id==id);
                string type=a==null?"新增":b==null?"删除":a.Geometry!=b.Geometry?"位置或边界变化":a.Parameters!=b.Parameters?"尺寸变化":a.Metadata!=b.Metadata?"说明或名称变化":null;if(type==null)continue;
                var item=b??a;
                if(item.Kind=="空间"&&type=="说明或名称变化")type="用途或说明变化";
                var c=new ArrangementInputChange{Id=id,Name=item.Name??item.Kind,Type=type,CanRefresh=a!=null&&b!=null&&a.Geometry==b.Geometry};
                c.AffectedIds=s.Members.Where(m=>m.SourceIds.Contains(id)||m.SourceIds.Contains(a?.ParentId)||m.SourceIds.Contains(b?.ParentId)||(item.Kind=="floor"&&m.FloorId==item.SourceId)).Select(m=>m.Id).ToList();
                var walls=s.Members.Where(m=>c.AffectedIds.Contains(m.Id)&&m.Kind=="wall").ToList();c.AffectedIds.AddRange(walls.SelectMany(w=>AdjacentSlabs(s,w)).Select(m=>m.Id));
                if(new[]{"楼板洞口","空间","楼梯"}.Contains(item.Kind))c.AffectedIds.AddRange(s.Members.Where(m=>m.FloorId==item.SourceId&&m.Kind=="slab").Select(m=>m.Id));
                c.AffectedIds=c.AffectedIds.Distinct().ToList();result.Add(c);
            }return result;
        }
        public static int RefreshInputGeometry(ArchitecturalProject p,ArrangementScheme s)
        {
            if(!ArchitecturalWorkflow.ArchitectureCurrent(p))throw new InvalidOperationException("请先完成新版本建筑输入核对。");
            if(s.InputSnapshot==null||s.InputSnapshot.Count==0)throw new InvalidOperationException("没有旧来源快照，不能判断手工修改，请保留原方案并新建候选。");
            var changes=InputChanges(p,s);var affected=new HashSet<string>(changes.Where(c=>c.Type!="说明或名称变化").SelectMany(c=>c.AffectedIds));var remove=new List<ArrangementMember>();var update=new List<Tuple<ArrangementMember,string>>();var add=new List<ArrangementMember>();
            if(s.Members.Any(m=>m.OpeningOffsets?.Count>0 && affected.Contains(m.Id)))
                throw new InvalidOperationException("来源变更涉及已调整的洞口，请在原方案中核对位置。");
            foreach(var c in changes.Where(x=>!x.CanRefresh))
            {
                var old=s.InputSnapshot.FirstOrDefault(x=>x.Id==c.Id);var item=p.Items.FirstOrDefault(x=>x.Id==c.Id);
                if((old!=null&&old.Kind=="floor")||c.Id.StartsWith("floor:",StringComparison.Ordinal))throw new InvalidOperationException("楼层、坐标基准或图纸版本发生变化，需先人工核对整体映射；未修改方案。");
                var linked=s.Members.Where(m=>m.SourceIds.Contains(c.Id)).ToList();
                if(old!=null&&item!=null&&(old.SourceId!=item.SourceId||old.Kind!=item.Kind))throw new InvalidOperationException("对象跨层或改变类别，不能直接关联更新："+c.Name);
                if(linked.Any(m=>m.Locked||m.SourceIds.Count!=1||old==null||old.Coordinates==null||m.Coordinates!=old.Coordinates))throw new InvalidOperationException("存在锁定、合并、分区或人工几何修改："+c.Name+"。未覆盖任何对象，请保留当前方案并单独核对冲突。");
                if(item==null||item.Excluded){remove.AddRange(linked);continue;}
                if(item.Kind=="墙体"||IsArea(item.Kind))
                {
                    if(linked.Count==0)add.Add(new ArrangementMember{SourceIds=new List<string>{item.Id},FloorId=item.SourceId,Name=item.Label??item.Kind,Kind=item.Kind=="墙体"?"wall":"slab",Coordinates=item.Coordinates});
                    else foreach(var m in linked){update.Add(Tuple.Create(m,item.Coordinates));if(m.Kind=="wall")foreach(var slab in AdjacentSlabs(s,m))affected.Add(slab.Id);}
                }
                // Apertures and source annotations are read from architectural evidence by
                // the support engine; they have no independent structural member to replace.
            }
            foreach(var m in s.Members)Geometry(s,m);var nextSnapshot=Snapshot(p);var nextStamp=ArchitecturalWorkflow.Stamp(p);
            // All conflicts have been checked before this first mutation.
            foreach(var m in remove)s.Members.Remove(m);
            foreach(var row in update){row.Item1.Coordinates=row.Item2;row.Item1.Reviewed=false;row.Item1.BearingReviewed=false;if(row.Item1.Kind=="wall")foreach(var slab in AdjacentSlabs(s,row.Item1))affected.Add(slab.Id);else row.Item1.BoundaryRole="LayoutRegion";}
            s.Members.AddRange(add);foreach(var wall in add.Where(m=>m.Kind=="wall"))foreach(var slab in AdjacentSlabs(s,wall))affected.Add(slab.Id);
            foreach(var m in s.Members.Where(m=>affected.Contains(m.Id))){m.Reviewed=false;m.BearingReviewed=false;if(m.Kind=="slab")m.LoadsReviewed=false;}
            if(remove.Count+update.Count+add.Count>0)s.AdjustmentsAccepted=false;
            s.InputSnapshot=nextSnapshot;s.InputStamp=nextStamp;s.ConfirmedStamp=null;return changes.Count;
        }
        public static int RefreshInputParameters(ArchitecturalProject p,ArrangementScheme s)
        {
            if(!ArchitecturalWorkflow.ArchitectureCurrent(p))throw new InvalidOperationException("请先完成修改后的建筑信息核对。");
            if(s.InputSnapshot==null||s.InputSnapshot.Count==0)throw new InvalidOperationException("旧方案没有来源快照，无法证明哪些内容未变；请保留旧方案并生成新候选。");
            var changes=InputChanges(p,s);if(changes.Any(c=>!c.CanRefresh))throw new InvalidOperationException("存在新增、删除、图纸版本或几何变化，请先处理这些差异；未改写现有方案。");
            foreach(var c in changes.Where(c=>c.Type!="说明或名称变化"))foreach(var m in s.Members.Where(m=>c.AffectedIds.Contains(m.Id))){m.Reviewed=false;m.BearingReviewed=false;if(m.Kind=="slab")m.LoadsReviewed=false;}
            s.InputSnapshot=Snapshot(p);s.InputStamp=ArchitecturalWorkflow.Stamp(p);s.ConfirmedStamp=null;return changes.Count;
        }
    }
}
