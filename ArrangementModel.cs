using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Axisnetextr
{
    // Independent design data: never mutate the reviewed architectural evidence.
    public sealed class ArrangementFloor
    {
        public string SourceId { get; set; }
        public string Name { get; set; }
        public string ViewId { get; set; }
        public double? Bottom { get; set; }
        public double? Top { get; set; }
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
    }
    public sealed class ArrangementHostFloor
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public double Bottom { get; set; }
        public double Top { get; set; }
    }
    public sealed class ArrangementFloorSync
    {
        public string SourceId { get; set; }
        public string ExistingId { get; set; }
        public string Name { get; set; }
        public int Bottom { get; set; }
        public int Top { get; set; }
    }
    public sealed class ArrangementMember
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public List<string> SourceIds { get; set; } = new List<string>();
        public string FloorId { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; } // wall or slab
        // Local to this wall in this scheme. Original DWG and architectural ids stay unchanged.
        [Newtonsoft.Json.JsonProperty(NullValueHandling=Newtonsoft.Json.NullValueHandling.Ignore)]
        public Dictionary<string,double[]> OpeningOffsets { get; set; }
        public string Coordinates { get; set; }
        public bool Included { get; set; } = true;
        public bool Locked { get; set; }
        public double? Thickness { get; set; }
        public string Material { get; set; }
        public int? SeismicGrade { get; set; }
        public string Direction { get; set; }
        public string CantileverRootEdge { get; set; }
        internal string CantileverDirection
        {
            get
            {
                switch(CantileverRootEdge)
                {
                    case "XMin": case "XMax": return "X";
                    case "YMin": case "YMax": return "Y";
                    default: return null;
                }
            }
        }
        public bool Reviewed { get; set; }
        public string Note { get; set; }
        public string StructuralRole { get; set; } = "Bearing";
        public bool DirectionLocked { get; set; }
        public double? RequiredBearing { get; set; }
        public string ConnectionType { get; set; } = "Unknown";
        public string InstallationSupport { get; set; } = "Unknown";
        public string ConnectionBasis { get; set; }
        public bool BearingReviewed { get; set; }
        public string BoundaryRole {get;set;}="LayoutRegion";
        public double LevelOffset {get;set;}
        public string UseCategory {get;set;}
        public double? SuperimposedDeadLoad {get;set;}
        public double? LiveLoad {get;set;}
        public string LoadBasis {get;set;}
        public bool LoadsReviewed {get;set;}
        public bool HasNotch { get; set; }
        public double LapWidth { get; set; } = 50;
        public double LapDepth { get; set; } = 30;
        public bool HasParapetWall { get; set; }
        public double ParapetWallHeight { get; set; } = 600;
        public bool HasRabbet { get; set; }
        public double RabbetTopWidth { get; set; } = 50;
        public double RabbetBottomWidth { get; set; } = 30;
        public double RabbetDepth { get; set; } = 30;
        public override string ToString() { return (Included ? "● " : "○ ") + Name; }
    }
    public sealed class ArrangementScheme
    {
        public string StructuralSystem {get;set;}="WallPanel";
        public string SystemBasis {get;set;}
        public bool IntegralWallPanels { get; set; } = true;
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Name { get; set; }
        public string InputStamp { get; set; }
        public List<ArrangementInputSnapshot> InputSnapshot {get;set;}=new List<ArrangementInputSnapshot>();
        public string ConfirmedStamp { get; set; }
        public List<ArrangementFloor> Floors { get; set; } = new List<ArrangementFloor>();
        public List<ArrangementMember> Members { get; set; } = new List<ArrangementMember>();
        public string EngineeringNote { get; set; }
        public string FoundationNote { get; set; }
        public string DiaphragmNote { get; set; }
        public string AdjustmentNote { get; set; }
        public bool AdjustmentsAccepted { get; set; }
        public double? TransportWidthLimit { get; set; }
        public double? TransportMassLimitKg { get; set; }
        public double? DensityKgM3 { get; set; }
        public override string ToString() { return Name; }
    }
    public sealed class ArrangementBinding
    {
        public string NativeId { get; set; }
        public string MemberId { get; set; }
        public string SourceId { get; set; }
    }
    public sealed class ArrangementViewState
    {
        public string SchemeId {get;set;}
        public string FloorId {get;set;}
        public string MemberId {get;set;}
        public double Scale {get;set;}
        public double X {get;set;}
        public double Y {get;set;}
    }
    public sealed class ArrangementWorkspace
    {
        public ArrangementViewState Session {get;set;}
        public int Version { get; set; } = 1;
        public List<ArrangementScheme> Schemes { get; set; } = new List<ArrangementScheme>();
        public string SelectedId { get; set; }
        public string BuiltSchemeId { get; set; }
        public string BuiltStamp { get; set; }
        public string ModelStamp { get; set; }
        public List<ArrangementBinding> Bindings { get; set; } = new List<ArrangementBinding>();
    }
    public sealed class ArrangementIssue
    {
        public string MemberId { get; set; }
        public string FloorId { get; set; }
        public string Message { get; set; }
        public bool Blocking { get; set; } = true;
        public override string ToString() { return (Blocking ? "需处理 · " : "提示 · ") + Message; }
    }
    public sealed class ArrangementSupport
    {
        public string SlabId { get; set; }
        public string Direction { get; set; }
        public bool Complete { get; set; }
        public bool CandidateComplete { get; set; }
        public List<BearingEdge> Edges {get;set;}=new List<BearingEdge>();
        public List<string> PendingOpeningIds { get; set; } = new List<string>();
        public List<string> WallIds { get; set; } = new List<string>();
        public List<double[]> MissingEdges { get; set; } = new List<double[]>();
    }
    public static partial class ArrangementEngine
    {
        // Empty values preserve existing fields. Locked objects are always excluded.
        public static int ApplyParameters(IEnumerable<ArrangementMember> members, double? wall, double? slab, string material, int? grade, bool overwrite)
        {
            if(new[]{wall,slab}.Any(x=>x.HasValue&&(!StructuralLayoutWorkflow.Finite(x.Value)||x.Value<=0)))throw new InvalidOperationException("厚度必须为正的有限数值。");
            if(grade.HasValue&&(grade<1||grade>4))throw new InvalidOperationException("抗震等级须为 1–4。");
            int changed=0;
            foreach(var m in members.Where(x=>!x.Locked))
            {
                bool dirty=false;var t=m.Kind=="wall"?wall:slab;
                if(t.HasValue&&(overwrite||!m.Thickness.HasValue)&&m.Thickness!=t){m.Thickness=t;dirty=true;}
                if(!string.IsNullOrWhiteSpace(material)&&(overwrite||string.IsNullOrWhiteSpace(m.Material))&&m.Material!=material){m.Material=material;dirty=true;}
                if(m.Kind=="wall"&&grade.HasValue&&(overwrite||!m.SeismicGrade.HasValue)&&m.SeismicGrade!=grade){m.SeismicGrade=grade;dirty=true;}
                if(dirty){m.Reviewed=false;m.BearingReviewed=false;changed++;}
            }
            return changed;
        }
        // Batch edits must invalidate both the edited wall and its dependent slabs.
        public static int ApplyParameters(ArrangementScheme scheme, IEnumerable<ArrangementMember> members, double? wall, double? slab, string material, int? grade, bool overwrite)
        {
            var targets=members.ToList();
            var before=targets.ToDictionary(m=>m.Id,m=>Pack(m.Thickness,m.Material,m.SeismicGrade));
            var neighbours=targets.Where(m=>m.Kind=="wall").ToDictionary(m=>m.Id,m=>AdjacentSlabs(scheme,m).ToList());
            int changed=ApplyParameters(targets,wall,slab,material,grade,overwrite);
            foreach(var m in targets.Where(m=>before[m.Id]!=Pack(m.Thickness,m.Material,m.SeismicGrade)))
            {
                if(m.Kind=="slab")m.LoadsReviewed=false;
                if(m.Kind!="wall")continue;
                foreach(var dependent in neighbours[m.Id].Concat(AdjacentSlabs(scheme,m)).Distinct())
                {dependent.Reviewed=false;dependent.BearingReviewed=false;}
            }
            if(changed>0)scheme.ConfirmedStamp=null;
            return changed;
        }
        public const double Tolerance = 1.0;
        public static List<ArrangementFloorSync> PlanFloorSync(ArrangementScheme s,IEnumerable<ArrangementHostFloor> input)
        {
            var hosts=input.ToList();var plan=new List<ArrangementFloorSync>();var usedIds=new HashSet<string>();var names=new HashSet<string>(hosts.Select(h=>h.Name));
            if(s.Floors.Select(f=>f.SourceId).Distinct().Count()!=s.Floors.Count)throw new InvalidOperationException("方案楼层标识重复。");
            var mapped=s.Floors.Where(f=>!string.IsNullOrEmpty(f.ViewId)).Select(f=>f.ViewId).ToList();if(mapped.Distinct().Count()!=mapped.Count)throw new InvalidOperationException("不同方案楼层不能映射到同一个宿主楼层，请在统一设计条件中重新选择。");
            foreach(var f in s.Floors)
            {
                if(string.IsNullOrWhiteSpace(f.Name)||!f.Bottom.HasValue||!f.Top.HasValue||!StructuralLayoutWorkflow.Finite(f.Bottom.Value)||!StructuralLayoutWorkflow.Finite(f.Top.Value)||f.Top<=f.Bottom||f.Bottom.Value!=Math.Truncate(f.Bottom.Value)||f.Top.Value!=Math.Truncate(f.Top.Value)||f.Bottom<int.MinValue||f.Top>int.MaxValue)throw new InvalidOperationException(f.Name+"：宿主楼层需要整数毫米标高，且顶标高大于底标高。");
                Func<ArrangementHostFloor,bool> matches=h=>h.Bottom==f.Bottom.Value&&h.Top==f.Top.Value&&!usedIds.Contains(h.Id);
                string generated=f.Name+" · 结构 ["+f.Bottom.Value.ToString("0",CultureInfo.InvariantCulture)+","+f.Top.Value.ToString("0",CultureInfo.InvariantCulture)+"]";
                var host=hosts.FirstOrDefault(h=>h.Id==f.ViewId&&matches(h))??hosts.FirstOrDefault(h=>matches(h)&&(h.Name==f.Name||h.Name==generated));
                string name=host?.Name??(names.Contains(f.Name)?generated:f.Name);
                if(host==null){string basis=name;int suffix=2;while(names.Contains(name))name=basis+" ("+(suffix++)+")";names.Add(name);}else usedIds.Add(host.Id);
                plan.Add(new ArrangementFloorSync{SourceId=f.SourceId,ExistingId=host?.Id,Name=name,Bottom=(int)f.Bottom.Value,Top=(int)f.Top.Value});
            }
            return plan;
        }
        public static int ApplyFloorSync(ArrangementScheme s,List<ArrangementFloorSync> plan,Func<ArrangementFloorSync,ArrangementHostFloor> create,Action<ArrangementHostFloor> remove)
        {
            var created=new List<ArrangementHostFloor>();var mappings=new Dictionary<string,string>();
            try
            {
                foreach(var row in plan)
                {
                    string id=row.ExistingId;
                    if(id==null){var host=create(row);if(host==null)throw new InvalidOperationException(row.Name+"：宿主未返回新楼层。");created.Add(host);if(string.IsNullOrEmpty(host.Id)||host.Bottom!=row.Bottom||host.Top!=row.Top)throw new InvalidOperationException(row.Name+"：宿主楼层标高回读不一致。");id=host.Id;}
                    if(mappings.Values.Contains(id))throw new InvalidOperationException("同步结果中存在重复宿主楼层。");mappings.Add(row.SourceId,id);
                }
                if(s.Floors.Any(f=>!mappings.ContainsKey(f.SourceId)))throw new InvalidOperationException("同步计划缺少方案楼层。");
            }
            catch(Exception error)
            {
                var failures=new List<string>();foreach(var host in created.AsEnumerable().Reverse())try{remove(host);}catch(Exception rollback){failures.Add(host.Name+"："+rollback.Message);}
                if(failures.Count>0)throw new InvalidOperationException(error.Message+"；回退未完成："+string.Join("；",failures),error);throw;
            }
            bool changed=s.Floors.Any(f=>f.ViewId!=mappings[f.SourceId]);foreach(var f in s.Floors)f.ViewId=mappings[f.SourceId];if(changed)s.ConfirmedStamp=null;return created.Count;
        }
        private static string Pack(params object[] values)
        { return string.Concat(values.Select(v => { string t=Convert.ToString(v,CultureInfo.InvariantCulture)??"";return t.Length+":"+t; })); }
        public static string Stamp(ArrangementScheme s)
        {
            var rows=new List<LayoutInputElement>{new LayoutInputElement{Id="scheme",Content=Pack("wall-footprint-bearing-v4-corner",s.IntegralWallPanels,s.StructuralSystem,s.SystemBasis,s.Id,s.InputStamp,s.EngineeringNote,s.FoundationNote,s.DiaphragmNote,s.AdjustmentNote,s.AdjustmentsAccepted,s.TransportWidthLimit,s.TransportMassLimitKg,s.DensityKgM3)}};
            foreach(var member in s.Members.Where(m=>m.OpeningOffsets!=null))
                foreach(var edit in member.OpeningOffsets.OrderBy(x=>x.Key,StringComparer.Ordinal))
                    rows.Add(new LayoutInputElement{Id="aperture:"+member.Id+":"+edit.Key,
                        Content=edit.Value==null?"":string.Join(",",edit.Value.Select(d=>d.ToString("R",CultureInfo.InvariantCulture)))});
            rows.AddRange(s.Floors.Select(f=>new LayoutInputElement{Id="floor:"+f.SourceId,Content=Pack(f.Name,f.ViewId,f.Bottom,f.Top,f.OffsetX,f.OffsetY)}));
            rows.AddRange(s.Members.Select(m=>new LayoutInputElement{Id="member:"+m.Id,Content=Pack(m.FloorId,m.Kind,m.Coordinates,m.Included,m.Locked,m.Thickness,m.Material,m.SeismicGrade,m.Direction,m.Reviewed,m.Note,m.StructuralRole,m.DirectionLocked,m.RequiredBearing,m.ConnectionType,m.InstallationSupport,m.ConnectionBasis,m.BearingReviewed,m.BoundaryRole,m.LevelOffset,m.UseCategory,m.SuperimposedDeadLoad,m.LiveLoad,m.LoadBasis,m.LoadsReviewed,m.HasNotch,m.LapWidth,m.LapDepth,m.HasParapetWall,m.ParapetWallHeight,m.HasRabbet,m.RabbetTopWidth,m.RabbetBottomWidth,m.RabbetDepth,Pack(m.SourceIds.Cast<object>().ToArray()))+(string.IsNullOrEmpty(m.CantileverRootEdge)?"":Pack(m.CantileverRootEdge))}));
            return StructuralLayoutWorkflow.InputFingerprint(rows);
        }
        public static ArrangementScheme Create(ArchitecturalProject p,string name)
        {
            if(!ArchitecturalWorkflow.ArchitectureCurrent(p))throw new InvalidOperationException("请先完成建筑图纸处理并确认建筑信息。");
            var s=new ArrangementScheme{Name=name,InputStamp=ArchitecturalWorkflow.Stamp(p),InputSnapshot=Snapshot(p)};
            s.Floors=p.Sources.Where(f=>f.DrawingRole=="平面").Select(f=>new ArrangementFloor{SourceId=f.Id,Name=f.FloorName,Bottom=f.Bottom,Top=f.Top}).ToList();
            foreach(var a in p.Items.Where(a=>!a.Excluded&&(a.Kind=="墙体"||IsArea(a.Kind))))
                s.Members.Add(new ArrangementMember{SourceIds=new List<string>{a.Id},FloorId=a.SourceId,Name=string.IsNullOrWhiteSpace(a.Label)?a.Kind:a.Label,Kind=a.Kind=="墙体"?"wall":"slab",Coordinates=a.Coordinates});
            ResolveWallJunctions(s);PrepareSlabs(p,s);
            ProposeDirections(p,s,false);
            // Import prior reviewed choices only when their architectural input is still current.
            // New design parameters and the native model require a fresh confirmation.
            if(p.CandidateInputStamp==s.InputStamp)
                foreach(var m in s.Members)
                {
                    var old=p.Choices.FirstOrDefault(c=>c.ItemId==m.SourceIds[0]);if(old==null)continue;
                    m.Included=old.Role!="排除"&&old.Role!="非承重墙";m.Note=old.ReviewNote;
                    if(m.Kind=="slab"&&(old.Direction=="X"||old.Direction=="Y"))m.Direction=old.Direction;
                }
            return s;
        }
        public static bool IsArea(string kind) { return kind=="楼板区域"||kind=="屋面区域"||kind=="平台区域"; }
        public static double[] Geometry(ArrangementScheme s,ArrangementMember m)
        {
            var g=ArchitecturalWorkflow.Points(m.Coordinates);var f=s.Floors.Single(x=>x.SourceId==m.FloorId);
            if(m.Kind=="slab")g=NormalizeBoundary(g);
            for(int i=0;i<g.Length;i+=2){g[i]+=f.OffsetX;g[i+1]+=f.OffsetY;}return g;
        }
        // Fill the missing outer quarter at a true L endpoint. Keep source axes intact.
        // Horizontal panels own the corner extension; perpendicular panels are not also extended.
        public static double[] PanelGeometry(ArrangementScheme s,ArrangementMember m)
        {
            var g=Geometry(s,m);
            if(m.Kind!="wall"||!m.Included||m.Locked||!(m.Thickness>0)||g.Length!=4||Math.Abs(g[1]-g[3])>Tolerance)return g;
            foreach(int endpoint in new[]{0,2})
            {
                double x=g[endpoint],y=g[endpoint+1];
                var neighbours=s.Members.Where(w=>w!=m&&w.Included&&w.Kind=="wall"&&w.FloorId==m.FloorId&&w.Thickness>0)
                    .Select(w=>new{Wall=w,G=Geometry(s,w)}).Where(w=>w.G.Length==4&&Enumerable.Range(0,2).Any(k=>Math.Abs(w.G[k*2]-x)<=Tolerance&&Math.Abs(w.G[k*2+1]-y)<=Tolerance)).ToList();
                if(neighbours.Count!=1)continue;
                var other=neighbours[0];if(Math.Abs(other.G[0]-other.G[2])>Tolerance)continue;
                g[endpoint]+=Math.Sign(g[endpoint]-g[2-endpoint])*other.Wall.Thickness.Value/2;
            }
            return g;
        }
        public static bool Rectangle(double[] g)
        {
            g=NormalizeBoundary(g);
            if(g.Length!=8)return false;
            var xs=g.Where((v,i)=>i%2==0).Distinct().ToArray();var ys=g.Where((v,i)=>i%2==1).Distinct().ToArray();
            return xs.Length==2&&ys.Length==2&&xs.Max()-xs.Min()>Tolerance&&ys.Max()-ys.Min()>Tolerance&&Enumerable.Range(0,4).Select(i=>Pack(g[2*i],g[2*i+1])).Distinct().Count()==4&&
                Enumerable.Range(0,4).All(i=>(g[2*i]==g[2*((i+1)%4)])!=(g[2*i+1]==g[2*((i+1)%4)+1]));
        }
        internal static IEnumerable<ArrangementMember> LayoutMembers(ArchitecturalProject project,ArrangementScheme scheme)
        {
            return scheme.Members.Where(member=>!CollapsedPartition(project,member));
        }
        private static bool CollapsedPartition(ArchitecturalProject project,ArrangementMember member)
        {
            if(member.Kind!="slab"||member.SourceIds.Count!=1)return false;
            double[] region;
            try{region=ArchitecturalWorkflow.Points(member.Coordinates);}
            catch(InvalidOperationException){return false;}
            if(region.Length!=8||Enumerable.Range(0,4).Any(i=>region[2*i]!=region[2*((i+1)%4)]&&
                region[2*i+1]!=region[2*((i+1)%4)+1]))return false;
            double width=CoordinateRange(region,0),height=CoordinateRange(region,1);
            if((width>Tolerance)==(height>Tolerance))return false;
            var source=project.Items.FirstOrDefault(item=>item.Id==member.SourceIds[0]&&item.SourceId==member.FloorId&&!item.Excluded&&IsArea(item.Kind));
            if(source==null||source.Coordinates==member.Coordinates)return false;
            double[] original;
            try{original=ArchitecturalWorkflow.Points(source.Coordinates);}
            catch(InvalidOperationException){return false;}
            return original.Length>=6&&CoordinateRange(original,0)>Tolerance&&CoordinateRange(original,1)>Tolerance;
        }
        private static double CoordinateRange(double[] coordinates,int axis)
        {
            var values=coordinates.Where((value,index)=>index%2==axis);
            return values.Max()-values.Min();
        }
        // Normalize representation and sub-millimetre drafting noise, without fitting an arbitrary shape to its bounding box.
        public static double[] NormalizeBoundary(double[] input)
        {
            if(input==null||input.Length%2!=0||input.Length<6||input.Any(v=>!StructuralLayoutWorkflow.Finite(v)))return input??new double[0];
            var g=(double[])input.Clone();
            for(int axis=0;axis<2;axis++)
            {
                var sorted=Enumerable.Range(0,g.Length/2).Select(i=>2*i+axis).OrderBy(i=>g[i]).ToList();
                for(int i=0;i<sorted.Count;){int end=i+1;while(end<sorted.Count&&g[sorted[end]]-g[sorted[i]]<=Tolerance)end++;double value=sorted.Skip(i).Take(end-i).Average(k=>g[k]);for(int k=i;k<end;k++)g[sorted[k]]=value;i=end;}
            }
            var points=Enumerable.Range(0,g.Length/2).Select(i=>new[]{g[2*i],g[2*i+1]}).ToList();
            if(points.Count>1&&points[0].SequenceEqual(points.Last()))points.RemoveAt(points.Count-1);
            bool changed=true;while(changed&&points.Count>3){changed=false;for(int i=0;i<points.Count;i++){var a=points[(i+points.Count-1)%points.Count];var b=points[i];var c=points[(i+1)%points.Count];if((a[0]==b[0]&&b[0]==c[0]&&b[1]>=Math.Min(a[1],c[1])&&b[1]<=Math.Max(a[1],c[1]))||(a[1]==b[1]&&b[1]==c[1]&&b[0]>=Math.Min(a[0],c[0])&&b[0]<=Math.Max(a[0],c[0]))){points.RemoveAt(i);changed=true;break;}}}
            return points.SelectMany(v=>v).ToArray();
        }
        public static string BoundaryProblem(double[] input)
        {
            var g=NormalizeBoundary(input);int n=g.Length/2;
            if(g.Any(v=>!StructuralLayoutWorkflow.Finite(v)))return "边界包含非有限坐标。";
            if(n<3||g.Length%2!=0||CoordinateRange(g,0)<=Tolerance||CoordinateRange(g,1)<=Tolerance)
                return "楼板边界没有可建模的面积。";
            for(int i=0;i<n;i++){int j=(i+1)%n;if((g[2*i]==g[2*j])==(g[2*i+1]==g[2*j+1]))return "包含斜边或零长边；当前板块生成仅支持正交边界。";}
            for(int i=0;i<n;i++)for(int j=i+1;j<n;j++)
            {
                if(j==i+1||(i==0&&j==n-1))continue;int a=(i+1)%n,b=(j+1)%n;
                if(Math.Max(Math.Min(g[2*i],g[2*a]),Math.Min(g[2*j],g[2*b]))<=Math.Min(Math.Max(g[2*i],g[2*a]),Math.Max(g[2*j],g[2*b]))&&Math.Max(Math.Min(g[2*i+1],g[2*a+1]),Math.Min(g[2*j+1],g[2*b+1]))<=Math.Min(Math.Max(g[2*i+1],g[2*a+1]),Math.Max(g[2*j+1],g[2*b+1])))return "边界自交或重复经过同一位置，请在建筑底图修正轮廓。";
            }
            return null;
        }
        private static bool InsideBoundary(double[] g,double x,double y)
        {bool inside=false;int n=g.Length/2;for(int i=0,j=n-1;i<n;j=i++){double ax=g[2*i],ay=g[2*i+1],bx=g[2*j],by=g[2*j+1];if((ay>y)!=(by>y)&&x<(bx-ax)*(y-ay)/(by-ay)+ax)inside=!inside;}return inside;}
        private static double[] PartitionAxis(double[] outline,IEnumerable<double[]> holes,IEnumerable<double[]> walls,int axis)
        {
            var slab=outline.Where((value,index)=>index%2==axis).ToArray();
            double lo=slab.Min(),hi=slab.Max();
            var grid=slab.Concat(holes.SelectMany(hole=>hole.Where((value,index)=>index%2==axis)))
                .Concat(walls.SelectMany(wall=>new[]{wall[axis],wall[axis+2]}))
                .Where(value=>value>lo+Tolerance&&value<hi-Tolerance).OrderBy(value=>value);
            var coordinates=new List<double>{lo};
            foreach(double value in grid)
                if(value-coordinates[coordinates.Count-1]>Tolerance)coordinates.Add(value);
            coordinates.Add(hi);
            return coordinates.ToArray();
        }
        public static int PrepareSlabs(ArchitecturalProject p,ArrangementScheme s)
        {
            int changed=0;
            foreach(var m in LayoutMembers(p,s).Where(m=>m.Kind=="slab"&&m.Included&&!m.Locked).ToList())
            {
                var raw=ArchitecturalWorkflow.Points(m.Coordinates);var g=NormalizeBoundary(raw);if(BoundaryProblem(g)!=null)continue;
                var holes=p.Items.Where(a=>a.SourceId==m.FloorId&&!a.Excluded&&a.Kind=="楼板洞口").Select(a=>NormalizeBoundary(ArchitecturalWorkflow.Points(a.Coordinates))).ToList();
                if(holes.Any(h=>BoundaryProblem(h)!=null))continue;
                var walls=s.Members.Where(w=>w.FloorId==m.FloorId&&w.Kind=="wall"&&w.Included).Select(w=>ArchitecturalWorkflow.Points(w.Coordinates)).Where(w=>w.Length==4).ToList();
                var xs=PartitionAxis(g,holes,walls,0);
                var ys=PartitionAxis(g,holes,walls,1);
                Func<int,int,bool> verticalBarrier=(x,y)=>walls.Any(w=>Math.Abs(w[0]-w[2])<=Tolerance&&Math.Abs(w[0]-xs[x])<=Tolerance&&Math.Min(w[1],w[3])<ys[y+1]-Tolerance&&Math.Max(w[1],w[3])>ys[y]+Tolerance);
                Func<int,int,bool> horizontalBarrier=(x,y)=>walls.Any(w=>Math.Abs(w[1]-w[3])<=Tolerance&&Math.Abs(w[1]-ys[y])<=Tolerance&&Math.Min(w[0],w[2])<xs[x+1]-Tolerance&&Math.Max(w[0],w[2])>xs[x]+Tolerance);
                if((long)xs.Length*ys.Length>40000)continue;
                var cells=new bool[xs.Length-1,ys.Length-1];
                for(int x=0;x<xs.Length-1;x++)for(int y=0;y<ys.Length-1;y++){double cx=(xs[x]+xs[x+1])/2,cy=(ys[y]+ys[y+1])/2;cells[x,y]=InsideBoundary(g,cx,cy)&&!holes.Any(h=>InsideBoundary(h,cx,cy));}
                var rectangles=new List<string>();
                for(int y=0;y<ys.Length-1;y++)for(int x=0;x<xs.Length-1;x++)if(cells[x,y])
                {int right=x+1,top=y+1;while(right<xs.Length-1&&cells[right,y]&&!verticalBarrier(right,y))right++;while(top<ys.Length-1&&Enumerable.Range(x,right-x).All(k=>cells[k,top]&&!horizontalBarrier(k,top))&&Enumerable.Range(x+1,right-x-1).All(k=>!verticalBarrier(k,top)))top++;for(int i=x;i<right;i++)for(int j=y;j<top;j++)cells[i,j]=false;rectangles.Add(RectText(xs[x],ys[y],xs[right],ys[top]));}
                if(rectangles.Count==0)continue;
                if(rectangles.Count==1&&ArchitecturalWorkflow.Points(rectangles[0]).SequenceEqual(raw))continue;
                string originalName=m.Name;
                var roots=rectangles.Select(rectangle=>RootOnSubregion(m,g,rectangle)).ToArray();
                m.Coordinates=rectangles[0];m.CantileverRootEdge=roots[0];m.Reviewed=false;m.BearingReviewed=false;m.BoundaryRole="LayoutRegion";if(!m.DirectionLocked)m.Direction=m.CantileverDirection;
                for(int i=1;i<rectangles.Count;i++)s.Members.Add(new ArrangementMember{FloorId=m.FloorId,SourceIds=m.SourceIds.ToList(),Kind="slab",Name=originalName+" · 分区 "+(i+1),Coordinates=rectangles[i],Thickness=m.Thickness,Material=m.Material,Note=m.Note,Direction=m.DirectionLocked?m.Direction:roots[i]?.Substring(0,1),DirectionLocked=m.DirectionLocked,CantileverRootEdge=roots[i],RequiredBearing=m.RequiredBearing,ConnectionType=m.ConnectionType,ConnectionBasis=m.ConnectionBasis,InstallationSupport=m.InstallationSupport,LevelOffset=m.LevelOffset,UseCategory=m.UseCategory,SuperimposedDeadLoad=m.SuperimposedDeadLoad,LiveLoad=m.LiveLoad,LoadBasis=m.LoadBasis,LoadsReviewed=m.LoadsReviewed,Included=m.Included});
                changed++;
            }
            if(changed>0){s.ConfirmedStamp=null;s.AdjustmentsAccepted=false;s.AdjustmentNote=(s.AdjustmentNote??"")+"\n自动整理 "+changed+" 个板区：消除闭合冗余点及 1 mm 内坐标噪声，正交轮廓按实体区域分区并扣除已知洞口；分区线不代表支承。";}
            return changed;
        }
        // Union of actual solid intervals; gaps are never bridged implicitly.
        public static bool Covers(IEnumerable<double[]> intervals,double a,double b)
        {
            double end=a;
            foreach(var v in intervals.OrderBy(v=>v[0])){if(v[1]<end)continue;if(v[0]>end+Tolerance)return false;end=Math.Max(end,v[1]);if(end>=b-Tolerance)return true;}
            return false;
        }
        public static List<ArchitecturalItem> Openings(ArchitecturalProject p,ArrangementMember w)
        {
            if(!w.Included)return new List<ArchitecturalItem>();
            var holes=p.Items.Where(a=>!a.Excluded&&a.SourceId==w.FloorId&&a.Kind=="门窗洞口"&&w.SourceIds.Contains(a.ParentId));
            return holes.Select(o=>w.OpeningOffsets!=null && w.OpeningOffsets.TryGetValue(o.Id,out var delta)
                ?o.AtOffset(delta):o).ToList();
        }
        public static List<ArchitecturalItem> VisibleOpenings(ArchitecturalProject p,ArrangementScheme s,string floorId)
        {return s.Members.Where(w=>w.Kind=="wall"&&w.FloorId==floorId&&w.Included).SelectMany(w=>Openings(p,w)).GroupBy(a=>a.Id).Select(g=>g.First()).ToList();}
        public static int ResolveWallJunctions(ArrangementScheme s)
        {
            var walls=s.Members.Where(w=>w.Kind=="wall"&&w.Included&&w.Thickness>0).Select(w=>new{Wall=w,G=Geometry(s,w)}).Where(w=>w.G.Length==4&&(Math.Abs(w.G[0]-w.G[2])<=Tolerance||Math.Abs(w.G[1]-w.G[3])<=Tolerance)).ToList();
            var updates=new Dictionary<ArrangementMember,double[]>();
            foreach(var item in walls.Where(w=>!w.Wall.Locked))
            {
                var g=(double[])item.G.Clone();int axis=Math.Abs(g[2]-g[0])>=Math.Abs(g[3]-g[1])?0:1,normal=1-axis;
                for(int endpoint=0;endpoint<2;endpoint++)
                {
                    double at=g[2*endpoint+axis],opposite=item.G[2*(1-endpoint)+axis];var targets=new List<double>();
                    foreach(var other in walls.Where(w=>w.Wall!=item.Wall&&w.Wall.FloorId==item.Wall.FloorId))
                    {
                        var z=other.G;if(Math.Abs(z[axis]-z[axis+2])>Tolerance)continue;double target=(z[axis]+z[axis+2])/2;
                        if((at-opposite)*(target-at)<=0||Math.Abs(Math.Abs(target-at)-other.Wall.Thickness.Value/2)>Tolerance)continue;
                        double lo=Math.Min(z[normal],z[normal+2]),hi=Math.Max(z[normal],z[normal+2]),cross=g[normal];
                        bool meets=cross>=lo-Tolerance&&cross<=hi+Tolerance||Math.Abs(lo-cross-item.Wall.Thickness.Value/2)<=Tolerance||Math.Abs(cross-hi-item.Wall.Thickness.Value/2)<=Tolerance;
                        if(meets)targets.Add(target);
                    }
                    if(targets.Count>0&&targets.Max()-targets.Min()<=Tolerance)g[2*endpoint+axis]=targets.Average();
                }
                if(!g.SequenceEqual(item.G)){var floor=s.Floors.Single(f=>f.SourceId==item.Wall.FloorId);for(int i=0;i<g.Length;i+=2){g[i]-=floor.OffsetX;g[i+1]-=floor.OffsetY;}updates[item.Wall]=g;}
            }
            foreach(var update in updates){update.Key.Coordinates=string.Join(",",update.Value.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));update.Key.Reviewed=false;}
            if(updates.Count>0){s.ConfirmedStamp=null;s.AdjustmentsAccepted=false;s.AdjustmentNote=(s.AdjustmentNote??"")+"\n已对齐 "+updates.Count+" 面墙的交接端点：仅处理恰好停在相交墙面上的正交墙端，延伸量为相交墙半厚；保留建筑原图。";}
            return updates.Count;
        }
        private static IEnumerable<double[]> SolidIntervals(ArchitecturalProject p,ArrangementScheme s,ArrangementMember w,int along,double? bearingLevel=null,bool allowPending=false)
        {
            var g=Geometry(s,w);double lo=Math.Min(g[along],g[along+2]),hi=Math.Max(g[along],g[along+2]);
            var result=new List<double[]>{new[]{lo,hi}};var f=s.Floors.Single(x=>x.SourceId==w.FloorId);
            if(bearingLevel.HasValue&&(!f.Bottom.HasValue||!f.Top.HasValue||bearingLevel<f.Bottom-Tolerance||bearingLevel>f.Top+Tolerance))return new List<double[]>();
            // The project uses integral precast wall panels: test concrete at the bearing elevation, not the plan opening projection.
            foreach(var o in Openings(p,w))
            {
                var z=ArchitecturalWorkflow.Points(o.Coordinates);double offset=along==0?f.OffsetX:f.OffsetY;
                double? sill=ArchitecturalTopology.OpeningSill(o),level=bearingLevel??f.Top;
                if(s.IntegralWallPanels&&allowPending&&(!o.Height.HasValue||!sill.HasValue))continue;
                if(s.IntegralWallPanels&&f.Bottom.HasValue&&level.HasValue&&o.Height.HasValue&&sill.HasValue&&StructuralLayoutWorkflow.Finite(o.Height.Value)&&StructuralLayoutWorkflow.Finite(sill.Value)&&o.Height>0&&sill>=0&&f.Bottom.Value+sill.Value+o.Height.Value<level.Value-Tolerance)continue;
                double a=Math.Min(z[along],z[along+2])+offset,b=Math.Max(z[along],z[along+2])+offset;
                var next=new List<double[]>();foreach(var r in result){if(b<=r[0]||a>=r[1])next.Add(r);else{if(a>r[0])next.Add(new[]{r[0],a});if(b<r[1])next.Add(new[]{b,r[1]});}}result=next;
            }
            return result;
        }
        public static ArrangementSupport Supports(ArchitecturalProject p,ArrangementScheme s,ArrangementMember slab,string direction)
        {
            var answer=new ArrangementSupport{SlabId=slab.Id,Direction=direction};var g=Geometry(s,slab);
            if(!Rectangle(g)||(direction!="X"&&direction!="Y"))return answer;
            bool cantilever=!string.IsNullOrEmpty(slab.CantileverRootEdge);
            int n=direction=="X"?0:1,a=1-n;double lo=g.Where((v,i)=>i%2==n).Min(),hi=g.Where((v,i)=>i%2==n).Max();
            double start=g.Where((v,i)=>i%2==a).Min(),end=g.Where((v,i)=>i%2==a).Max();
            foreach(double edge in new[]{lo,hi})
            {
                var intervals=new List<double[]>();
                var detail=new BearingEdge{Name=direction+(edge==lo?" 起边":" 终边"),Length=end-start,Coordinates=n==0?new[]{edge,start,edge,end}:new[]{start,edge,end,edge}};answer.Edges.Add(detail);
                detail.IsCantileverRoot=cantilever&&slab.CantileverRootEdge==direction+(edge==lo?"Min":"Max");
                detail.IsCantileverFreeEdge=cantilever&&slab.CantileverDirection==direction&&!detail.IsCantileverRoot;
                bool needsBearing=!cantilever||detail.IsCantileverRoot;
                detail.RequiredForDirection=needsBearing&&direction==slab.Direction;
                foreach(var w in s.Members.Where(w=>LoadBearing(w)&&w.FloorId==slab.FloorId).OrderBy(w=>{var line=Geometry(s,w);return line.Length==4&&Math.Abs(line[n]-line[n+2])<=Tolerance?0:1;}))
                {
                    var z=Geometry(s,w);double half=(w.Thickness??0)/2;if(z.Length!=4)continue;
                    bool parallel=Math.Abs(z[n]-z[n+2])<=Tolerance,perpendicular=Math.Abs(z[a]-z[a+2])<=Tolerance;
                    if(!parallel&&!perpendicular)continue;
                    if(parallel&&(Math.Abs(z[n]-edge)>half+Tolerance||Math.Abs(z[n+2]-edge)>half+Tolerance))continue;
                    if(!parallel&&(half<=0||edge<Math.Min(z[n],z[n+2])-Tolerance||edge>Math.Max(z[n],z[n+2])+Tolerance))continue;
                    var floor=s.Floors.Single(f=>f.SourceId==w.FloorId);
                    var solid=SolidIntervals(p,s,w,parallel?a:n,floor.Top+slab.LevelOffset-(slab.Thickness??0),true).ToList();
                    var spans=(parallel?solid:solid.Any(r=>edge>=r[0]-Tolerance&&edge<=r[1]+Tolerance)?new List<double[]>{new[]{z[a]-half,z[a]+half}}:new List<double[]>()).Where(r=>r[1]>start&&r[0]<end).ToList();
                    if(needsBearing&&s.IntegralWallPanels)foreach(var o in Openings(p,w).Where(o=>!o.Height.HasValue||!ArchitecturalTopology.OpeningSill(o).HasValue))
                    {var openingGeometry=ArchitecturalWorkflow.Points(o.Coordinates);int axis=parallel?a:n;double offset=axis==0?floor.OffsetX:floor.OffsetY;double low=Math.Min(openingGeometry[axis],openingGeometry[axis+2])+offset,high=Math.Max(openingGeometry[axis],openingGeometry[axis+2])+offset;if(spans.Count>0&&(parallel?low<end&&high>start:edge>=low-Tolerance&&edge<=high+Tolerance))answer.PendingOpeningIds.Add(o.Id);}
                    foreach(var span in spans)detail.Spans.Add(new BearingSpan{Start=Math.Max(start,span[0]),End=Math.Min(end,span[1]),WallId=w.Id,ContactWidth=w.Thickness.HasValue?(double?)Math.Max(0,Math.Min(hi,parallel?z[n]+half:Math.Max(z[n],z[n+2]))-Math.Max(lo,parallel?z[n]-half:Math.Min(z[n],z[n+2]))):null});
                    if(needsBearing&&spans.Count>0){if(spans.Any(span=>!Covers(intervals,Math.Max(start,span[0]),Math.Min(end,span[1]))))answer.WallIds.Add(w.Id);intervals.AddRange(spans);}
                }
                FinishEdge(detail,start,end);
                if(!needsBearing)continue;
                double covered=start;foreach(var span in intervals.OrderBy(r=>r[0])){if(span[1]<=covered)continue;if(span[0]>covered+Tolerance){double stop=Math.Min(end,span[0]);if(stop>covered)answer.MissingEdges.Add(n==0?new[]{edge,covered,edge,stop}:new[]{covered,edge,stop,edge});}covered=Math.Max(covered,span[1]);if(covered>=end-Tolerance)break;}
                if(covered<end-Tolerance)answer.MissingEdges.Add(n==0?new[]{edge,covered,edge,end}:new[]{covered,edge,end,edge});
            }
            answer.WallIds=answer.WallIds.Distinct().ToList();answer.PendingOpeningIds=answer.PendingOpeningIds.Distinct().ToList();answer.CandidateComplete=(!cantilever||answer.Edges.Any(e=>e.IsCantileverRoot))&&answer.MissingEdges.Count==0;answer.Complete=answer.CandidateComplete&&answer.PendingOpeningIds.Count==0;return answer;
        }
        private static string RecommendedDirection(ArchitecturalProject p,ArrangementScheme s,ArrangementMember slab,double[] geometry,bool alternate)
        {
            if(!Rectangle(geometry))return null;
            if(slab.CantileverDirection!=null)return slab.CantileverDirection;
            // Resolve the direction from known support conditions before comparing spans.
            // A missing opening elevation is pending evidence, not a physical gap.
            int Rank(ArrangementSupport support)
            {
                if(!support.CandidateComplete)return 0;
                // RequiredForDirection refers to the saved span. Score both candidates
                // using their own bearing edges, including when there is no saved span.
                var edges=support.Edges.Where(e=>!e.IsCantileverFreeEdge).ToList();
                if(edges.Any(e=>e.Length-e.CoveredLength>1e-6))return 1;
                if(edges.Any(e=>e.WidthKnown && e.MinimumContactWidth.HasValue &&
                    (e.MinimumContactWidth<=0 || e.MinimumContactWidth+1e-6<slab.RequiredBearing)))return 1;
                if(!support.Complete || edges.Any(e=>!e.WidthKnown || !e.MinimumContactWidth.HasValue))return 2;
                return 3;
            }
            int x=Rank(Supports(p,s,slab,"X")),y=Rank(Supports(p,s,slab,"Y"));
            if(x==0 && y==0)return null;
            if(slab.BearingReviewed && ((slab.Direction=="X" && x>0)||(slab.Direction=="Y" && y>0)))return slab.Direction;
            if(x!=y)return x>y?"X":"Y";
            double dx=geometry.Where((v,i)=>i%2==0).Max()-geometry.Where((v,i)=>i%2==0).Min();
            double dy=geometry.Where((v,i)=>i%2==1).Max()-geometry.Where((v,i)=>i%2==1).Min();
            return (dx<=dy)^alternate?"X":"Y";
        }
        public static int RefreshAutomaticDirections(ArchitecturalProject p,ArrangementScheme s)
        {
            int changed=0;
            foreach(var m in LayoutMembers(p,s).Where(m=>m.Kind=="slab"&&!m.Locked&&!m.DirectionLocked))
            {
                double[] g;try{g=Geometry(s,m);}catch(InvalidOperationException){continue;}
                string next=RecommendedDirection(p,s,m,g,false);
                if(next==m.Direction)continue;
                m.Direction=next;m.Reviewed=false;m.BearingReviewed=false;m.LoadsReviewed=false;changed++;
            }
            if(changed>0)s.ConfirmedStamp=null;
            return changed;
        }
        public static void ProposeDirections(ArchitecturalProject p,ArrangementScheme s,bool alternate)
        {
            foreach(var m in LayoutMembers(p,s).Where(m=>m.Kind=="slab"&&!m.Locked&&!m.DirectionLocked))
            {
                var g=Geometry(s,m);if(!Rectangle(g)){m.Direction=null;continue;}
                string previousDirection=m.Direction;m.Direction=RecommendedDirection(p,s,m,g,alternate);m.Reviewed=false;if(previousDirection!=m.Direction)m.BearingReviewed=m.LoadsReviewed=false;
            }
            s.ConfirmedStamp=null;
        }
        private static bool OnLine(double[] line,double[] other)
        {
            double dx=line[2]-line[0],dy=line[3]-line[1],len=Math.Sqrt(dx*dx+dy*dy);if(len<=Tolerance)return false;
            return Enumerable.Range(0,other.Length/2).All(i=>Math.Abs((other[2*i]-line[0])*dy-(other[2*i+1]-line[1])*dx)/len<=Tolerance);
        }
        public static List<ArrangementIssue> Check(ArchitecturalProject p,ArrangementScheme s,bool ready=false)
        {
            var issues=new List<ArrangementIssue>();Action<string,ArrangementMember> fail=(message,m)=>issues.Add(new ArrangementIssue{Message=message,MemberId=m?.Id,FloorId=m?.FloorId});
            if(s==null||s.Floors==null||s.Members==null){fail("方案格式无效。",null);return issues;}
            if(!ArchitecturalWorkflow.ArchitectureCurrent(p)||s.InputStamp!=ArchitecturalWorkflow.Stamp(p))fail("建筑输入已变化，请重新生成候选或核对来源。",null);
            if(s.Floors.Any(f=>f==null)||s.Members.Any(m=>m==null||m.SourceIds==null)||s.Floors.Select(f=>f.SourceId).Distinct().Count()!=s.Floors.Count||s.Members.Select(m=>m.Id).Distinct().Count()!=s.Members.Count){fail("方案存在空对象或重复标识。",null);return issues;}
            if(s.StructuralSystem!="WallPanel")fail("当前自动布置仅支持墙板承重体系；待定或其他体系不能沿用本引擎的支承结论。",null);
            var expected=p.Items.Where(a=>!a.Excluded&&(a.Kind=="墙体"||IsArea(a.Kind))).Select(a=>a.Id);
            if(new[]{s.TransportWidthLimit,s.TransportMassLimitKg,s.DensityKgM3}.Any(v=>v.HasValue&&(!StructuralLayoutWorkflow.Finite(v.Value)||v<=0)))fail("运输宽度、吊装重量和密度必须为正的有限数值。",null);
            if(expected.Except(s.Members.SelectMany(m=>m.SourceIds)).Any())fail("方案遗漏建筑墙或板区，排除对象也必须保留记录。",null);
            foreach(var f in s.Floors)
            {
                if(!p.Sources.Any(a=>a.Id==f.SourceId&&a.DrawingRole=="平面"))fail(f.Name+"：平面来源无效。",null);
                if(!StructuralLayoutWorkflow.Finite(f.OffsetX)||!StructuralLayoutWorkflow.Finite(f.OffsetY))fail(f.Name+"：楼层偏移无效。",null);
                if(!f.Bottom.HasValue||!f.Top.HasValue||!StructuralLayoutWorkflow.Finite(f.Bottom.Value)||!StructuralLayoutWorkflow.Finite(f.Top.Value)||f.Top<=f.Bottom)issues.Add(new ArrangementIssue{FloorId=f.SourceId,Message=f.Name+"：请填写有效底、顶标高。"});
            }
            bool geometryInvalid=false;
            var members=LayoutMembers(p,s).ToList();
            foreach(var m in members)
            {
                if(!s.Floors.Any(f=>f.SourceId==m.FloorId)||m.SourceIds.Count==0||m.SourceIds.Any(id=>!p.Items.Any(a=>a.Id==id&&a.SourceId==m.FloorId&&!a.Excluded&&(m.Kind=="wall"?a.Kind=="墙体":IsArea(a.Kind))))) {fail(m.Name+"：建筑来源或楼层无效。",m);geometryInvalid=true;continue;}
                try{var g=Geometry(s,m);if(m.Kind!="wall"&&m.Kind!="slab"){fail(m.Name+"：构件类别无效。",m);geometryInvalid=true;}else if(m.Included&&m.Kind=="wall"&&(g.Length!=4||Math.Abs(g[0]-g[2])+Math.Abs(g[1]-g[3])<=Tolerance)){fail(m.Name+"：墙体需要两个不同端点。",m);geometryInvalid=true;}else if(m.Included&&m.Kind=="slab"&&!Rectangle(g)){fail(m.Name+"："+(BoundaryProblem(g)??"正交轮廓尚未分区；点击“生成布置”自动整理，锁定对象需先解锁。"),m);geometryInvalid=true;}}
                catch(Exception){fail(m.Name+"：坐标格式无效。",m);geometryInvalid=true;}
                if(m.OpeningOffsets?.Count>0)
                {
                    bool invalid=m.Kind!="wall" || m.OpeningOffsets.Any(v=>v.Value==null || v.Value.Length!=2 ||
                        !v.Value.All(StructuralLayoutWorkflow.Finite) || !p.Items.Any(a=>a.Id==v.Key&&
                        a.Kind=="门窗洞口"&&a.SourceId==m.FloorId&&!a.Excluded&&m.SourceIds.Contains(a.ParentId)));
                    if(invalid){fail(m.Name+"：洞口位置与当前墙体不匹配。",m);return issues;}
                }
                if(ready&&(!m.Reviewed||string.IsNullOrWhiteSpace(m.Note)))fail(m.Name+"：请确认对象并填写依据。",m);
                if(m.Kind=="wall"&&m.Included&&m.StructuralRole!="Bearing")fail(m.Name+"：非承重或待判定墙不能作为结构支承；请核定角色或排除。",m);
                if(!m.Included)continue;
                if(m.Kind=="slab")issues.AddRange(SlabDesignIssues(s,m));
                if(!m.Thickness.HasValue||!StructuralLayoutWorkflow.Finite(m.Thickness.Value)||m.Thickness<=0)fail(m.Name+"：结构厚度未核定。",m);
                if(string.IsNullOrWhiteSpace(m.Material))fail(m.Name+"：材料等级未核定。",m);
                if(m.Kind=="wall"&&(!m.SeismicGrade.HasValue||m.SeismicGrade<1||m.SeismicGrade>4))fail(m.Name+"：抗震等级须显式填写 1–4。",m);
                if(m.Kind=="wall")
                {
                    var sizes=new[]{m.LapWidth,m.LapDepth,m.ParapetWallHeight,m.RabbetTopWidth,m.RabbetBottomWidth,m.RabbetDepth};
                    if(sizes.Any(v=>!StructuralLayoutWorkflow.Finite(v)||v<=0))fail(m.Name+"：墙板构造尺寸必须为正的有限数值。",m);
                    if(m.HasParapetWall&&m.HasRabbet)fail(m.Name+"：女儿墙与顶部企口不能同时启用。",m);
                    if(m.Thickness.HasValue&&((m.HasNotch&&m.LapWidth>=m.Thickness)||(m.HasRabbet&&Math.Max(m.RabbetTopWidth,m.RabbetBottomWidth)>=m.Thickness)))fail(m.Name+"：凹槽宽度须小于墙厚。",m);
                }
            }
            if(geometryInvalid)return issues;
            foreach(var slab in members.Where(m=>m.Kind=="slab"&&m.Included))
            {
                issues.AddRange(BearingIssues(p,s,slab));
                var support=Supports(p,s,slab,slab.Direction);
                if(!support.CandidateComplete)fail(slab.Name+"："+(slab.CantileverDirection!=null?"悬挑根边支承存在缺口，请查看图上红线。":slab.Direction!="X"&&slab.Direction!="Y"?"X、Y 方向均未找到完整支承。若为悬挑板，请在右侧指定根边。":"所选 "+slab.Direction+" 方向存在支承缺口，请查看图上红线。")+(s.IntegralWallPanels?"检查墙是否保留、洞顶是否低于板底；有编号和无编号洞口均按整体预制墙板处理。":"当前未采用整体墙板支承，洞口投影不计入支承。"),slab);
                else if(support.PendingOpeningIds.Count>0)issues.Add(new ArrangementIssue{MemberId=slab.Id,FloorId=slab.FloorId,Blocking=false,Message=slab.Name+"：整体墙板支承路线已匹配，待补洞口尺寸："+string.Join("、",support.PendingOpeningIds.Select(id=>p.Items.First(o=>o.Id==id).Label))+"。无需重画板区；尺寸补全后才能确认建模。"});
                var g=Geometry(s,slab);var f=s.Floors.Single(a=>a.SourceId==slab.FloorId);
                foreach(var o in p.Items.Where(a=>a.SourceId==slab.FloorId&&!a.Excluded&&a.Kind=="楼板洞口"))
                {var z=ArchitecturalWorkflow.Points(o.Coordinates);if(z.Where((v,i)=>i%2==0).Max()+f.OffsetX>g.Where((v,i)=>i%2==0).Min()&&z.Where((v,i)=>i%2==0).Min()+f.OffsetX<g.Where((v,i)=>i%2==0).Max()&&z.Where((v,i)=>i%2==1).Max()+f.OffsetY>g.Where((v,i)=>i%2==1).Min()&&z.Where((v,i)=>i%2==1).Min()+f.OffsetY<g.Where((v,i)=>i%2==1).Max())fail(slab.Name+"：与楼板洞口范围相交，请将板区拆成不跨洞口的矩形区域。",slab);}
            }
            foreach(var wall in s.Members.Where(m=>m.Kind=="wall"&&m.Included))
            {
                var f=s.Floors.Single(x=>x.SourceId==wall.FloorId);var g=Geometry(s,wall);
                if(wall.OpeningOffsets?.Count>0)
                {
                    int along=Math.Abs(g[2]-g[0])>=Math.Abs(g[3]-g[1])?0:1;
                    var holes=Openings(p,wall).Select(o=>ArchitecturalWorkflow.Points(o.Coordinates))
                        .OrderBy(q=>Math.Min(q[along],q[along+2])).ToList();
                    for(int i=1;i<holes.Count;i++)
                        if(Math.Min(holes[i][along],holes[i][along+2])<Math.Max(holes[i-1][along],holes[i-1][along+2])-1e-6)
                            fail(wall.Name+"：调整后的洞口相互重叠。",wall);
                }
                foreach(var o in Openings(p,wall))
                {
                    var z=ArchitecturalWorkflow.Points(o.Coordinates);for(int i=0;i<z.Length;i+=2){z[i]+=f.OffsetX;z[i+1]+=f.OffsetY;}
                    int a=Math.Abs(g[2]-g[0])>=Math.Abs(g[3]-g[1])?0:1;
                    if(!OnLine(g,z)||z.Where((v,i)=>i%2==a).Min()<Math.Min(g[a],g[a+2])-Tolerance||z.Where((v,i)=>i%2==a).Max()>Math.Max(g[a],g[a+2])+Tolerance)fail(wall.Name+"：关联洞口不在逻辑墙范围内。",wall);
                    var sill=ArchitecturalTopology.OpeningSill(o);if(!o.Height.HasValue||!sill.HasValue||!StructuralLayoutWorkflow.Finite(o.Height.Value)||!StructuralLayoutWorkflow.Finite(sill.Value)||o.Height<=0||sill<0||!f.Top.HasValue||!f.Bottom.HasValue||o.Height+sill>f.Top-f.Bottom)fail(wall.Name+" / "+o.Label+(ArchitecturalTopology.IsDoor(o)?"：门洞高度或洞底偏移无效，或洞顶超过层高；宽度取平面实测。":"：洞口高度、窗台或层高关系未核定。"),wall);
                }
            }
            var slabs=members.Where(m=>m.Kind=="slab"&&m.Included).ToList();
            var walls=s.Members.Where(m=>m.Kind=="wall"&&m.Included).ToList();
            for(int i=0;i<walls.Count;i++)for(int j=i+1;j<walls.Count;j++)if(walls[i].FloorId==walls[j].FloorId)
            {
                var a=Geometry(s,walls[i]);var b=Geometry(s,walls[j]);int along=Math.Abs(a[2]-a[0])>=Math.Abs(a[3]-a[1])?0:1;
                if(OnLine(a,b)&&Math.Min(Math.Max(a[along],a[along+2]),Math.Max(b[along],b[along+2]))-Math.Max(Math.Min(a[along],a[along+2]),Math.Min(b[along],b[along+2]))>Tolerance)fail(walls[i].Name+"：与 "+walls[j].Name+" 存在重复墙段。",walls[i]);
            }
            for(int i=0;i<slabs.Count;i++)for(int j=i+1;j<slabs.Count;j++)if(slabs[i].FloorId==slabs[j].FloorId){var a=Geometry(s,slabs[i]);var b=Geometry(s,slabs[j]);if(Enumerable.Range(0,2).All(k=>Math.Min(a.Where((v,n)=>n%2==k).Max(),b.Where((v,n)=>n%2==k).Max())-Math.Max(a.Where((v,n)=>n%2==k).Min(),b.Where((v,n)=>n%2==k).Min())>Tolerance))fail(slabs[i].Name+"：与 "+slabs[j].Name+" 重叠。",slabs[i]);}
            if(!s.Members.Any(m=>m.Included&&m.Kind=="wall"))fail("至少需选择一面结构墙。",null);
            if(ready)
            {
                bool adjusted=s.Floors.Any(f=>f.OffsetX!=0||f.OffsetY!=0)||members.Any(m=>m.OpeningOffsets?.Count>0)||members.Any(m=>m.SourceIds.Count>1||m.Coordinates!=p.Items.First(a=>a.Id==m.SourceIds[0]).Coordinates);
                if(adjusted&&(!s.AdjustmentsAccepted||string.IsNullOrWhiteSpace(s.AdjustmentNote)))fail("存在几何调整或板区拆分，请核对调整记录并明确接受。",null);
            }
            return issues;
        }
        public static void Confirm(ArchitecturalProject p,ArrangementScheme s)
        {s.ConfirmedStamp=null;var e=Check(p,s,true);if(e.Any(x=>x.Blocking))throw new InvalidOperationException(string.Join("\n",e.Where(x=>x.Blocking)));s.ConfirmedStamp=Stamp(s);}
        private static string RootOnSubregion(ArrangementMember slab,double[] original,string region)
        {
            if(slab.CantileverDirection==null)return null;
            int axis=slab.CantileverDirection=="X"?0:1;
            var oldValues=original.Where((value,index)=>index%2==axis);
            var newValues=ArchitecturalWorkflow.Points(region).Where((value,index)=>index%2==axis);
            bool upper=slab.CantileverRootEdge.EndsWith("Max",StringComparison.Ordinal);
            double shift=upper?oldValues.Max()-newValues.Max():oldValues.Min()-newValues.Min();
            return Math.Abs(shift)<=Tolerance?slab.CantileverRootEdge:null;
        }
        public static ArrangementMember SplitSlab(ArrangementScheme s,ArrangementMember m,double coordinate,bool cutX)
        {
            var g=ArchitecturalWorkflow.Points(m.Coordinates);if(m.Locked||m.Kind!="slab"||!Rectangle(g))throw new InvalidOperationException("请选择未锁定的矩形板区。");
            double x0=g.Where((v,i)=>i%2==0).Min(),x1=g.Where((v,i)=>i%2==0).Max(),y0=g.Where((v,i)=>i%2==1).Min(),y1=g.Where((v,i)=>i%2==1).Max();
            if(!StructuralLayoutWorkflow.Finite(coordinate)||coordinate<=(cutX?x0:y0)+Tolerance||coordinate>=(cutX?x1:y1)-Tolerance)throw new InvalidOperationException("切分位置必须在板区内部。");
            var child=new ArrangementMember{FloorId=m.FloorId,Name=m.Name+" B",Kind="slab",SourceIds=m.SourceIds.ToList(),Thickness=m.Thickness,Material=m.Material,Direction=m.Direction,DirectionLocked=m.DirectionLocked,RequiredBearing=m.RequiredBearing,ConnectionType=m.ConnectionType,ConnectionBasis=m.ConnectionBasis,InstallationSupport=m.InstallationSupport,LevelOffset=m.LevelOffset,UseCategory=m.UseCategory,SuperimposedDeadLoad=m.SuperimposedDeadLoad,LiveLoad=m.LiveLoad,LoadBasis=m.LoadBasis,LoadsReviewed=m.LoadsReviewed,Included=m.Included};
            child.Coordinates=RectText(cutX?coordinate:x0,cutX?y0:coordinate,x1,y1);
            var remaining=RectText(x0,y0,cutX?coordinate:x1,cutX?y1:coordinate);
            child.CantileverRootEdge=RootOnSubregion(m,g,child.Coordinates);
            m.CantileverRootEdge=RootOnSubregion(m,g,remaining);
            m.Coordinates=remaining;m.Reviewed=false;m.BearingReviewed=false;m.BoundaryRole="LayoutRegion";s.Members.Add(child);
            s.AdjustmentNote=(string.IsNullOrWhiteSpace(s.AdjustmentNote)?"":s.AdjustmentNote+"\n")+
                m.Name+" 在 "+(cutX?"X":"Y")+" = "+coordinate.ToString("0.###",CultureInfo.InvariantCulture)+" mm 处分区。";
            s.ConfirmedStamp=null;s.AdjustmentsAccepted=false;return child;
        }
        public static void MergeWalls(ArchitecturalProject p,ArrangementScheme s,List<ArrangementMember> members)
        {
            if(members.Count<2||members.Any(m=>m.Kind!="wall"||m.Locked)||members.Select(m=>m.FloorId).Distinct().Count()!=1)
                throw new InvalidOperationException("请多选同层、未锁定的墙体。");
            var first=members[0];var g=ArchitecturalWorkflow.Points(first.Coordinates);
            if(g.Length!=4||members.Any(m=>!OnLine(g,ArchitecturalWorkflow.Points(m.Coordinates))))throw new InvalidOperationException("逻辑墙只能合并共线墙段。");
            if(members.Any(m=>m.Thickness!=first.Thickness||m.Material!=first.Material||m.StructuralRole!=first.StructuralRole||m.Included!=first.Included||m.SeismicGrade!=first.SeismicGrade))throw new InvalidOperationException("合并前请统一厚度、材料、抗震等级及纳入状态。");
            int a=Math.Abs(g[2]-g[0])>=Math.Abs(g[3]-g[1])?0:1;
            var ranges=members.Select(m=>ArchitecturalWorkflow.Points(m.Coordinates)).Select(z=>new[]{Math.Min(z[a],z[a+2]),Math.Max(z[a],z[a+2])}).ToList();
            double lo=ranges.Min(z=>z[0]),hi=ranges.Max(z=>z[1]);
            foreach(var opening in members.SelectMany(m=>Openings(p,m)).GroupBy(o=>o.Id).Select(x=>x.First()))
            {var z=ArchitecturalWorkflow.Points(opening.Coordinates);if(!OnLine(g,z))throw new InvalidOperationException("关联洞口偏离墙线，不能合并。");ranges.Add(new[]{Math.Min(z[a],z[a+2]),Math.Max(z[a],z[a+2])});}
            if(!Covers(ranges,lo,hi))throw new InvalidOperationException("墙段之间有未关联洞口的空缺，不能自动补墙。请先核对建筑墙与洞口关系。");
            double ratio0=(lo-g[a])/(g[a+2]-g[a]),ratio1=(hi-g[a])/(g[a+2]-g[a]);
            first.Coordinates=string.Join(",",new[]{g[0]+ratio0*(g[2]-g[0]),g[1]+ratio0*(g[3]-g[1]),g[0]+ratio1*(g[2]-g[0]),g[1]+ratio1*(g[3]-g[1])}.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));
            first.SourceIds=members.SelectMany(m=>m.SourceIds).Distinct().ToList();first.Name+=" · 逻辑墙";first.Reviewed=false;
            var openings=members.Where(m=>m.OpeningOffsets!=null).SelectMany(m=>m.OpeningOffsets).ToList();
            if(openings.Count>0)first.OpeningOffsets=openings.ToDictionary(x=>x.Key,x=>x.Value);
            foreach(var m in members.Skip(1))s.Members.Remove(m);s.ConfirmedStamp=null;s.AdjustmentsAccepted=false;
        }
        public static Dictionary<string,string> AxisLabels(ArchitecturalProject project,ArrangementScheme scheme)
        {
            var result=new Dictionary<string,string>();
            var axes=project.Items.Where(a=>a.Kind=="轴网"&&!a.Excluded&&scheme.Floors.Any(f=>f.SourceId==a.SourceId))
                .Select(a=>new {Item=a,G=ArchitecturalWorkflow.Points(a.Coordinates),Floor=scheme.Floors.Single(f=>f.SourceId==a.SourceId)}).Where(a=>a.G.Length==4).ToList();
            foreach(bool vertical in new[]{true,false})
            {
                var rows=axes.Where(a=>vertical?Math.Abs(a.G[2]-a.G[0])<=1:Math.Abs(a.G[3]-a.G[1])<=1)
                    .Select(a=>new {a.Item,Value=vertical?(a.G[0]+a.G[2])/2+a.Floor.OffsetX:(a.G[1]+a.G[3])/2+a.Floor.OffsetY})
                    .OrderBy(a=>a.Value).ToList();
                double previous=double.NaN;int number=0;
                foreach(var row in rows)
                {
                    if(double.IsNaN(previous)||row.Value-previous>1){number++;previous=row.Value;}
                    string label=ArrangementGrid.RowName(number);
                    result[row.Item.Id]=vertical?number.ToString(CultureInfo.InvariantCulture):label;
                }
            }
            return result;
        }

        public static bool SplitAlongFirstEdge(double x0,double y0,double x1,double y1,string spanDirection,bool legacy)
        {
            if(string.IsNullOrEmpty(spanDirection))return legacy;
            if(spanDirection!="X"&&spanDirection!="Y")throw new InvalidOperationException("楼板布置方向无效，请重新确认结构方案。");
            double dx=Math.Abs(x1-x0),dy=Math.Abs(y1-y0);
            if(dx>Tolerance&&dy>Tolerance)throw new InvalidOperationException("已确认方向的楼板必须是正交板区。");
            return spanDirection=="X"?dy>dx:dx>dy;
        }
        public static int ProposeReducedWalls(ArchitecturalProject p,ArrangementScheme s)
        {
            if(Check(p,s).Any(e=>e.Blocking))throw new InvalidOperationException("请先补齐参数并解决当前几何问题，再生成减墙候选。");
            int removed=0;
            foreach(var wall in s.Members.Where(m=>m.Kind=="wall"&&m.Included&&!m.Locked).OrderByDescending(m=>Geometry(s,m).Length).ThenBy(m=>m.Id,StringComparer.Ordinal).ToList())
            {
                // Preserve walls referenced by slab support and retain both plan directions.
                if(s.Members.Where(m=>m.Kind=="slab"&&m.Included).Any(m=>Supports(p,s,m,m.Direction).WallIds.Contains(wall.Id)))continue;
                var g=Geometry(s,wall);bool horizontal=Math.Abs(g[2]-g[0])>=Math.Abs(g[3]-g[1]);
                if(!s.Members.Any(w=>w.Id!=wall.Id&&w.FloorId==wall.FloorId&&w.Kind=="wall"&&w.Included&&(Math.Abs(Geometry(s,w)[2]-Geometry(s,w)[0])>=Math.Abs(Geometry(s,w)[3]-Geometry(s,w)[1]))==horizontal))continue;
                wall.Included=false;
                if(Check(p,s).Any(e=>e.Blocking))wall.Included=true;
                else{wall.Reviewed=false;wall.Note="减墙几何候选：当前板区支承和跨层覆盖未新增缺口；仍需整体抗侧力、荷载及连接评价。";removed++;}
            }
            s.ConfirmedStamp=null;return removed;
        }
        public static string FabricationEstimate(ArrangementScheme s)
        {
            if(!s.TransportWidthLimit.HasValue||!s.TransportMassLimitKg.HasValue||!s.DensityKgM3.HasValue||s.TransportWidthLimit<=0||s.TransportMassLimitKg<=0||s.DensityKgM3<=0)return "装配预估待输入运输宽度、吊装重量与材料密度。";
            double maxMass=0;int count=0;var specs=new HashSet<string>();
            foreach(var m in s.Members.Where(m=>m.Included))
            {
                if(!m.Thickness.HasValue||m.Thickness<=0)return "装配预估待补结构厚度。";
                var g=Geometry(s,m);var f=s.Floors.Single(x=>x.SourceId==m.FloorId);double length,other;
                if(m.Kind=="wall"){if(!f.Top.HasValue||!f.Bottom.HasValue)return "装配预估待补层高。";length=Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2));other=f.Top.Value-f.Bottom.Value;}
                else{if(!Rectangle(g)||(m.Direction!="X"&&m.Direction!="Y"))return "装配预估待确定板区及方向。";double dx=g.Where((v,i)=>i%2==0).Max()-g.Where((v,i)=>i%2==0).Min(),dy=g.Where((v,i)=>i%2==1).Max()-g.Where((v,i)=>i%2==1).Min();length=m.Direction=="X"?dy:dx;other=m.Direction=="X"?dx:dy;}
                double massWidth=s.TransportMassLimitKg.Value*1e9/(other*m.Thickness.Value*s.DensityKgM3.Value);double limit=Math.Min(s.TransportWidthLimit.Value,massWidth);
                double pieces=Math.Ceiling(length/limit);if(!StructuralLayoutWorkflow.Finite(pieces)||pieces>100000||pieces<1)return "装配参数不合理，无法生成预估。";
                int n=(int)pieces;count+=n;double width=length/n;maxMass=Math.Max(maxMass,width*other*m.Thickness.Value*s.DensityKgM3.Value/1e9);specs.Add(Pack(m.Kind,Math.Round(width,1),Math.Round(other,1),m.Thickness));
            }
            return "理想均分预估："+count+" 块 / "+specs.Count+" 种规格 / 最大毛重 "+maxMass.ToString("0",CultureInfo.InvariantCulture)+" kg。未扣洞口，未考虑最小板宽、接缝与连接禁区；正式划分可能不同。";
        }
        public static string RectText(double x0,double y0,double x1,double y1)
        {return string.Join(",",new[]{x0,y0,x1,y0,x1,y1,x0,y1}.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));}
        public static string Summary(ArchitecturalProject p,ArrangementScheme s)
        {
            var errors=Check(p,s);double volume=0;bool complete=true;
            foreach(var m in s.Members.Where(m=>m.Included))try{var g=Geometry(s,m);var f=s.Floors.Single(x=>x.SourceId==m.FloorId);if(!m.Thickness.HasValue||(m.Kind=="wall"&&(!f.Bottom.HasValue||!f.Top.HasValue))){complete=false;continue;}volume+=(m.Kind=="wall"?Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2))*(f.Top.Value-f.Bottom.Value):(g.Where((v,i)=>i%2==0).Max()-g.Where((v,i)=>i%2==0).Min())*(g.Where((v,i)=>i%2==1).Max()-g.Where((v,i)=>i%2==1).Min()))*m.Thickness.Value/1e9;}catch{complete=false;}
            return s.Name+" · 墙 "+s.Members.Count(m=>m.Included&&m.Kind=="wall")+" · 板区 "+s.Members.Count(m=>m.Included&&m.Kind=="slab")+" · 待处理 "+errors.Count+" · 毛体积 "+(complete?volume.ToString("0.00",CultureInfo.InvariantCulture)+" m³（未扣洞口）":"参数未齐")+" · 未执行结构验算";
        }
    }
}
