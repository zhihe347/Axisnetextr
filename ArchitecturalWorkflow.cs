using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Axisnetextr
{
    public sealed class DrawingStroke
    {
        public string Layer { get; set; }
        public double X1 { get; set; } public double Y1 { get; set; }
        public double X2 { get; set; } public double Y2 { get; set; }
    }
    public sealed class DrawingLabel
    {
        public double X { get; set; } public double Y { get; set; }
        public string Text { get; set; }
        public double Height { get; set; }
        public double Width { get; set; }
    }
    public sealed class DrawingImportProblem
    {
        public double[] Bounds {get;set;}
        public string Layer {get;set;}
        public string Message {get;set;}
        public double X {get;set;}
        public double Y {get;set;}
        public bool HasLocation {get;set;}
        public bool BlocksRecognition {get;set;}
    }
    public sealed class DrawingSheet
    {
        public List<DrawingImportProblem> ImportProblems {get;set;}=new List<DrawingImportProblem>();
        public List<DrawingImportProblem> OriginalImportProblems {get;set;}
        public double UnitScale {get;set;}=1;
        public double RotationDegrees {get;set;}
        public double CalibrationOriginX {get;set;}
        public double CalibrationOriginY {get;set;}
        public List<DrawingStroke> OriginalLines {get;set;}
        public List<DrawingLabel> OriginalLabels {get;set;}
        public string Discipline {get;set;}="待核定";
        public string DrawingRole {get;set;}="参考图";
        public string RevisionLabel {get;set;}
        public string Path { get; set; } public string FileHash { get; set; }
        public bool MillimetresConfirmed { get; set; }
        public List<DrawingStroke> Lines { get; set; } = new List<DrawingStroke>();
        public List<DrawingLabel> Labels { get; set; } = new List<DrawingLabel>();
    }
    public sealed class FloorInventoryEntry
    {
        public string Category { get; set; }
        public string State { get; set; } = "待核对";
        public string Note { get; set; }
    }
    public sealed class DrawingSource
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Path { get; set; }
        public string FileHash { get; set; }
        public string FloorName { get; set; }
        public string DrawingRole { get; set; } = "平面";
        public double? MillimetresPerUnit { get; set; }
        public double? Bottom { get; set; }
        public double? Top { get; set; }
        public double? BaseX { get; set; }
        public double? BaseY { get; set; }
        public double[] Scope { get; set; } = new double[0];
        public string AxisLayer { get; set; }
        public string WallLayer { get; set; }
        public string SelectionIds { get; set; }
        public string CalibrationIdentity {get;set;}
        public bool MappingReviewed { get; set; }
        public bool InventoryReviewed { get; set; }
        public List<FloorInventoryEntry> Inventory { get; set; } = new List<FloorInventoryEntry>();
        public string Evidence { get; set; }
    }
    public sealed class ArchitecturalItem
    {
        internal ArchitecturalItem AtOffset(double[] offset)
        {
            if(offset==null||offset.Length!=2||!offset.All(StructuralLayoutWorkflow.Finite))
                throw new InvalidOperationException("洞口偏移无效。");
            var points=ArchitecturalWorkflow.Points(Coordinates);
            var moved=(ArchitecturalItem)MemberwiseClone();
            moved.Coordinates=string.Join(",",points.Select((n,i)=>(n+offset[i%2]).ToString("R",CultureInfo.InvariantCulture)));
            return moved;
        }
        public string OpeningType { get; set; }
        public List<string> SolidSegments { get; set; } = new List<string>();
        public string RecognitionIssue { get; set; }
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string SourceId { get; set; }
        public string SourceRevision { get; set; }
        public string Kind { get; set; } = "墙体";
        // Local millimetres relative to the reviewed drawing base. XY pairs, no implicit Z.
        public string Coordinates { get; set; }
        public string Label { get; set; }
        public string Evidence { get; set; }
        public string ParentId { get; set; }
        public double? Height { get; set; }
        public double? Sill { get; set; }
        public double OpeningBaseOffset {get;set;}
        public double? Thickness { get; set; }
        public bool Reviewed { get; set; }
        public bool Excluded { get; set; }
    }
    public sealed class ArrangementChoice
    {
        public string ItemId { get; set; }
        public string Role { get; set; }
        public string Direction { get; set; }
        public string SupportIds { get; set; }
        public string Basis { get; set; }
        public string ReviewNote { get; set; }
        public bool Accepted { get; set; }
    }
    public sealed class ArchitecturalProject
    {
        public ArrangementWorkspace Structure { get; set; } = new ArrangementWorkspace();
        public int Version { get; set; } = 1;
        public DrawingSource WizardDraft { get; set; }
        public DrawingInteractionState WizardSession {get;set;}
        public List<DrawingSheet> Drawings { get; set; } = new List<DrawingSheet>();
        public List<DrawingSource> Sources { get; set; } = new List<DrawingSource>();
        public List<ArchitecturalItem> Items { get; set; } = new List<ArchitecturalItem>();
        public List<ArrangementChoice> Choices { get; set; } = new List<ArrangementChoice>();
        public string ArchitectureStamp { get; set; }
        public string CandidateInputStamp { get; set; }
        public string ArrangementStamp { get; set; }
        public string EngineeringReview { get; set; }
    }
    public static class ArchitecturalWorkflow
    {
        public static readonly string[] InventoryCategories = { "墙体与墙体交接", "门窗及无编号洞口", "板区与楼板洞口", "楼梯、屋面与平台", "空间用途与设备位置", "标高差异与特殊构造", "净空与不可调整区域" };
        public static bool InventoryComplete(IEnumerable<FloorInventoryEntry> entries)
        {
            var rows = (entries ?? Enumerable.Empty<FloorInventoryEntry>()).ToList();
            return rows.Count == InventoryCategories.Length && InventoryCategories.All(c => rows.Count(x => x != null && x.Category == c && (x.State == "已核对" || x.State == "不适用") && !string.IsNullOrWhiteSpace(x.Note)) == 1);
        }
        public static readonly string[] Kinds = { "轴网", "墙体", "待核墙线", "门窗洞口", "楼板区域", "楼板洞口", "空间", "楼梯", "屋面区域", "平台区域", "辅助区域" };
        private static string Fields(params object[] values)
        {
            return string.Concat(values.Select(v => { var x=Convert.ToString(v,CultureInfo.InvariantCulture)??"";return x.Length+":"+x; }));
        }
        public static string SourceRevision(DrawingSource s)
        {
            return Fields(s.Id,s.Path,s.FileHash,s.FloorName,s.DrawingRole,s.MillimetresPerUnit,s.Bottom,s.Top,s.BaseX,s.BaseY,s.SelectionIds,s.AxisLayer,s.WallLayer,Fields((s.Scope??new double[0]).Cast<object>().ToArray()))+(string.IsNullOrEmpty(s.CalibrationIdentity)?"":Fields("calibration",s.CalibrationIdentity));
        }
        public static string Stamp(ArchitecturalProject p, bool choices=false)
        {
            var list=new List<LayoutInputElement>();
            foreach(var s in p.Sources) list.Add(new LayoutInputElement {Id="source:"+s.Id,Content=Fields(SourceRevision(s),s.MappingReviewed,s.InventoryReviewed,s.Evidence)});
            foreach(var s in p.Sources.Where(s=>s.Inventory!=null&&s.Inventory.Count>0))
                list.Add(new LayoutInputElement {Id="inventory:"+s.Id,Content=Fields(s.Inventory.Select(x=>x==null?"":Fields(x.Category,x.State,x.Note)).Cast<object>().ToArray())});
            foreach(var x in p.Items) list.Add(new LayoutInputElement {Id="item:"+x.Id,Content=Fields(x.SourceId,x.SourceRevision,x.Kind,x.Coordinates,x.Label,x.Evidence,x.ParentId,x.Height,x.Sill,x.Thickness,x.Reviewed,x.Excluded)});
            foreach(var x in p.Items.Where(x=>!string.IsNullOrWhiteSpace(x.RecognitionIssue)||(x.SolidSegments!=null&&x.SolidSegments.Count>0)))list.Add(new LayoutInputElement{Id="topology:"+x.Id,Content=Fields(x.RecognitionIssue,Fields((x.SolidSegments??new List<string>()).Cast<object>().ToArray()))});
            foreach(var x in p.Items.Where(x=>!string.IsNullOrEmpty(x.OpeningType)))list.Add(new LayoutInputElement{Id="opening-type:"+x.Id,Content=x.OpeningType});
            foreach(var x in p.Items.Where(x=>x.OpeningBaseOffset!=0))list.Add(new LayoutInputElement{Id="opening-base:"+x.Id,Content=Fields(x.OpeningBaseOffset)});
            if(choices)
            {
                list.Add(new LayoutInputElement {Id="review",Content=p.EngineeringReview});
                foreach(var x in p.Choices) list.Add(new LayoutInputElement {Id="choice:"+x.ItemId,Content=Fields(x.Role,x.Direction,x.SupportIds,x.Basis,x.ReviewNote,x.Accepted)});
            }
            return StructuralLayoutWorkflow.InputFingerprint(list);
        }
        public static double[] Points(string text)
        {
            var tokens=(text??"").Split(new[]{',',';',' ','\r','\n','，','；'},StringSplitOptions.RemoveEmptyEntries);
            var result=new List<double>();
            foreach(var token in tokens)
            {
                double n;
                if(!double.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!StructuralLayoutWorkflow.Finite(n))
                    throw new InvalidOperationException("坐标必须为有限数值，使用 x,y;x,y 格式。");
                result.Add(n);
            }
            if(result.Count%2!=0) throw new InvalidOperationException("坐标必须成对。");
            return result.ToArray();
        }
        public static bool ValidScope(double[] r)
        {return r==null||r.Length==0||(r.Length==4&&r.All(StructuralLayoutWorkflow.Finite)&&r[0]<r[2]&&r[1]<r[3]);}
        public static bool ExcludedWithWall(ArchitecturalProject p,ArchitecturalItem item)
        {return item.Kind=="门窗洞口"&&p.Items.Any(w=>w.Id==item.ParentId&&w.SourceId==item.SourceId&&w.Kind=="墙体"&&w.Excluded);}
        public static List<string> Validate(ArchitecturalProject p)
        {
            var e=new List<string>();
            if(p==null||p.Version!=1||p.Sources==null||p.Items==null||p.Choices==null)
                return new List<string>{"建筑项目信息格式无效。"};
            if(p.Sources.Count==0) e.Add("尚未登记图纸。");
            if(p.Sources.Any(s=>s==null||string.IsNullOrWhiteSpace(s.Id))||p.Items.Any(x=>x==null||string.IsNullOrWhiteSpace(x.Id)))
                return new List<string>{"数据行或标识缺失。"};
            if(p.Sources.Select(s=>s.Id).Distinct().Count()!=p.Sources.Count||p.Items.Select(x=>x.Id).Distinct().Count()!=p.Items.Count)
                return new List<string>{"图纸或要素标识重复。"};
            foreach(var s in p.Sources)
            {
                if(!ValidScope(s.Scope))e.Add(s.FloorName+"：楼层范围无效，请重新框选。");
                if(string.IsNullOrWhiteSpace(s.Path)||string.IsNullOrWhiteSpace(s.FileHash)||string.IsNullOrWhiteSpace(s.FloorName)||
                    !s.MappingReviewed||string.IsNullOrWhiteSpace(s.Evidence)) e.Add(s.FloorName+"：图纸来源、楼层对应及依据待核定。");
                if(!s.MillimetresPerUnit.HasValue||!StructuralLayoutWorkflow.Finite(s.MillimetresPerUnit.Value)||s.MillimetresPerUnit<=0)
                    e.Add(s.FloorName+"：图纸单位待核定。");
                if(!new[]{"平面","立面","剖面","详图","门窗表"}.Contains(s.DrawingRole))e.Add(s.FloorName+"：图纸角色无效。");
                foreach(var z in new[]{s.Bottom,s.Top})
                    if(z.HasValue&&!StructuralLayoutWorkflow.Finite(z.Value))e.Add(s.FloorName+"：已填写标高必须是有限数值。");
                if(s.Bottom.HasValue&&s.Top.HasValue&&s.Top<=s.Bottom)e.Add(s.FloorName+"：结构顶标高须高于底标高。");
                if(s.DrawingRole!="平面") continue;
                if(!s.BaseX.HasValue||!s.BaseY.HasValue||!StructuralLayoutWorkflow.Finite(s.BaseX.Value)||!StructuralLayoutWorkflow.Finite(s.BaseY.Value))
                    e.Add(s.FloorName+"：平面对齐基点待核定。");
                if(!s.InventoryReviewed) e.Add(s.FloorName+"：墙、洞口、板区、空间、楼梯与屋面适用性和遗漏情况尚未核对。");
                if(!p.Items.Any(x=>x.SourceId==s.Id&&!x.Excluded)) e.Add(s.FloorName+"：没有建筑要素。");
            }
            foreach(var x in p.Items)
            {
                if(ExcludedWithWall(p,x))continue;
                var s=p.Sources.FirstOrDefault(t=>t.Id==x.SourceId);
                if(s==null) {e.Add(x.Id+"：缺少关联图纸。");continue;}
                if(x.SourceRevision!=SourceRevision(s)) e.Add(x.Id+"：图纸或坐标对应已变更，须重新提取/核对来源。");
                if(!x.Reviewed||string.IsNullOrWhiteSpace(x.Evidence)) e.Add(x.Id+"：建筑信息或排除依据待核对。");
                if(!Kinds.Contains(x.Kind)) e.Add(x.Id+"：未知要素类别。");
                if(x.Excluded) continue;
                if(!string.IsNullOrWhiteSpace(x.RecognitionIssue))e.Add(x.Id+"：识别疑点待核对。"+x.RecognitionIssue);
                if(x.Kind=="待核墙线")e.Add(x.Id+"：请对照原图核定。确认是墙时可保留为墙体，确认是辅助线时可排除。");
                if(s.DrawingRole!="平面")e.Add(x.Id+"：建筑几何须归属于平面来源；其他图纸作为核对依据。");
                try
                {
                    var g=Points(x.Coordinates);
                    int min=(x.Kind=="墙体"||x.Kind=="待核墙线"||x.Kind=="轴网"||x.Kind=="门窗洞口")?4:6;
                    if(g.Length<min) e.Add(x.Id+"：几何信息不足。");
                    if(min==4&&g.Length!=4) e.Add(x.Id+"：线状要素须提供两个端点。");
                    if(min==4&&g.Length==4&&g[0]==g[2]&&g[1]==g[3]) e.Add(x.Id+"：端点重合。");
                }
                catch(Exception ex) {e.Add(x.Id+"："+ex.Message);}
                foreach(var n in new[]{x.Height,x.Sill,x.Thickness,(double?)x.OpeningBaseOffset})
                    if(n.HasValue&&!StructuralLayoutWorkflow.Finite(n.Value)) e.Add(x.Id+"：尺寸不是有限数值。");
                if((x.Height.HasValue&&x.Height<=0)||(x.Thickness.HasValue&&x.Thickness<=0)||(x.Sill.HasValue&&x.Sill<0)||x.OpeningBaseOffset<0)
                    e.Add(x.Id+"：已填写的尺寸无效。");
                if(x.Kind=="门窗洞口")
                {
                    var issue=ArchitecturalTopology.OpeningHostIssue(x,p.Items);
                    if(issue!=null)e.Add(x.Id+"："+issue);
                }
            }
            return e;
        }
        public static void ConfirmArchitecture(ArchitecturalProject p)
        {
            p.ArchitectureStamp=null;p.ArrangementStamp=null;
            var errors=Validate(p);if(errors.Count>0)throw new InvalidOperationException(string.Join("\n",errors));
            p.ArchitectureStamp=Stamp(p);
        }
        public static bool ArchitectureCurrent(ArchitecturalProject p)
        { return Validate(p).Count==0 && !string.IsNullOrEmpty(p.ArchitectureStamp)&&p.ArchitectureStamp==Stamp(p); }
        private static bool Area(ArchitecturalItem x)
        {return x.Kind=="楼板区域"||x.Kind=="屋面区域"||x.Kind=="平台区域";}
        private static bool Rect(double[] g)
        {
            if(g.Length!=8)return false;
            var xs=g.Where((v,i)=>i%2==0).Distinct().ToArray();
            var ys=g.Where((v,i)=>i%2==1).Distinct().ToArray();
            if(xs.Length!=2||ys.Length!=2)return false;
            if(Enumerable.Range(0,4).Select(i=>Fields(g[i*2],g[i*2+1])).Distinct().Count()!=4)return false;
            return Enumerable.Range(0,4).All(i=> (g[i*2]==g[((i+1)%4)*2]) != (g[i*2+1]==g[((i+1)%4)*2+1]));
        }
        // Pure geometric edge coverage, tolerance in millimetres; not a capacity check.
        public static List<string> Supports(ArchitecturalProject p, ArchitecturalItem slab,string direction)
        {
            var g=Points(slab.Coordinates);
            if(!Rect(g)||(direction!="X"&&direction!="Y"))return new List<string>();
            int normal=direction=="X"?0:1, along=1-normal;
            var lo=g.Where((v,i)=>i%2==normal).Min();var hi=g.Where((v,i)=>i%2==normal).Max();
            var a=g.Where((v,i)=>i%2==along).Min();var b=g.Where((v,i)=>i%2==along).Max();
            var result=new List<string>();
            foreach(var edge in new[]{lo,hi})
            {
                var wall=p.Items.Where(w=>w.Kind=="墙体"&&!w.Excluded&&w.SourceId==slab.SourceId).OrderBy(w=>w.Id,StringComparer.Ordinal).FirstOrDefault(w=>{
                    var z=Points(w.Coordinates);
                    return z.Length==4&&Math.Abs(z[normal]-edge)<=1&&Math.Abs(z[normal+2]-edge)<=1&&
                        Math.Min(z[along],z[along+2])<=a+1&&Math.Max(z[along],z[along+2])>=b-1;
                });
                if(wall==null)return new List<string>();
                result.Add(wall.Id);
            }
            return result.Distinct().Count()==2?result:new List<string>();
        }
        public static void Generate(ArchitecturalProject p)
        {
            if(!ArchitectureCurrent(p))throw new InvalidOperationException("请先完成建筑信息核对；输入变化后须重新确认。");
            var next=new List<ArrangementChoice>();
            foreach(var x in p.Items.Where(x=>!x.Excluded&&(x.Kind=="墙体"||Area(x))))
            {
                var c=new ArrangementChoice{ItemId=x.Id,Accepted=false};
                if(x.Kind=="墙体")
                {
                    c.Role="承重墙候选";c.Direction="待核";c.Basis="来源为已核对的建筑墙；尚未证明承重适用性。须核定上下连续性、洞口上部、基础及连接。";
                }
                else
                {
                    c.Role="结构板区候选";
                    var sx=Supports(p,x,"X");var sy=Supports(p,x,"Y");var g=Points(x.Coordinates);
                    if(sx.Count==2&&sy.Count==2)
                    {
                        double dx=g.Where((v,i)=>i%2==0).Max()-g.Where((v,i)=>i%2==0).Min();
                        double dy=g.Where((v,i)=>i%2==1).Max()-g.Where((v,i)=>i%2==1).Min();
                        c.Direction=dx<=dy?"X":"Y";
                    }
                    else c.Direction=sx.Count==2?"X":sy.Count==2?"Y":"待定";
                    c.SupportIds=string.Join(";",c.Direction=="X"?sx:sy);
                    c.Basis=c.Direction=="待定"?"未找到两条完整对边的墙线覆盖，须人工调整板区或补充方案。":
                        "两条对边存在同层墙线覆盖；两个方向均可匹配时优先较短几何跨距。须核定标高、洞口、承载力及连接。";
                    if(p.Items.Any(o=>o.SourceId==x.SourceId&&o.Kind=="楼板洞口"&&!o.Excluded))
                        c.Basis+=" 本层有楼板洞口，本建议未扣除洞口影响，必须专项复核。";
                }
                next.Add(c);
            }
            foreach(var c in next.Where(c=>c.Role=="承重墙候选"))
            {
                int count=next.Count(a=>(a.SupportIds??"").Split(';').Contains(c.ItemId));
                c.Basis+=count>0?" 已被 "+count+" 个板区几何支承建议引用。":" 尚未关联到板区几何支承；不能据此自动判为非承重墙。";
                var wall=p.Items.First(x=>x.Id==c.ItemId);
                int openings=p.Items.Count(x=>!x.Excluded&&x.Kind=="门窗洞口"&&x.ParentId==wall.Id);
                if(openings>0)c.Basis+=" 含 "+openings+" 个关联洞口，墙线上存在开口须复核。";
            }
            p.Choices=next;p.CandidateInputStamp=Stamp(p);p.ArrangementStamp=null;
        }
        public static List<string> ValidateArrangement(ArchitecturalProject p)
        {
            var e=Validate(p);if(e.Count>0)return e;
            if(!ArchitectureCurrent(p)||p.CandidateInputStamp!=Stamp(p))e.Add("候选方案所依据的建筑输入已失效。");
            if(p.Choices.Any(c=>c==null)||p.Choices.Select(c=>c.ItemId).Distinct().Count()!=p.Choices.Count)
                return new List<string>{"候选方案标识无效或重复。"};
            var expected=p.Items.Where(x=>!x.Excluded&&(x.Kind=="墙体"||Area(x))).Select(x=>x.Id).OrderBy(x=>x);
            if(!expected.SequenceEqual(p.Choices.Select(c=>c.ItemId).OrderBy(x=>x)))e.Add("候选方案未完整覆盖建筑墙与板区。");
            foreach(var c in p.Choices)
            {
                var item=p.Items.FirstOrDefault(x=>x.Id==c.ItemId);
                if(item==null){e.Add("候选对象不存在："+c.ItemId);continue;}
                if(!c.Accepted||string.IsNullOrWhiteSpace(c.ReviewNote))e.Add(c.ItemId+"：方案决定及依据待确认。");
                var roles=item.Kind=="墙体"?new[]{"承重墙候选","非承重墙","排除"}:new[]{"结构板区候选","排除"};
                if(!roles.Contains(c.Role))e.Add(c.ItemId+"：方案角色无效。");
                if(c.Role=="排除"||c.Role=="非承重墙")continue;
                if(Area(item))
                {
                    var supports=Supports(p,item,c.Direction);
                    var ids=(c.SupportIds??"").Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries);
                    if(supports.Count!=2||!supports.OrderBy(x=>x).SequenceEqual(ids.OrderBy(x=>x)))
                        e.Add(c.ItemId+"：当前方向与几何支承不匹配；本轮仅支持正交矩形板区的完整对边墙线。");
                    if(ids.Any(id=>!p.Choices.Any(w=>w.ItemId==id&&w.Role=="承重墙候选"&&w.Accepted)))
                        e.Add(c.ItemId+"：支承墙未纳入并确认。");
                }
            }
            if(!p.Choices.Any(c=>c.Role=="承重墙候选"))e.Add("尚未选择承重墙候选。");
            if(string.IsNullOrWhiteSpace(p.EngineeringReview))e.Add("须填写跨层传力、洞口、支承、基础与连接的方案核对记录。");
            return e;
        }
        public static void ConfirmArrangement(ArchitecturalProject p)
        {
            p.ArrangementStamp=null;
            var e=ValidateArrangement(p);if(e.Count>0)throw new InvalidOperationException(string.Join("\n",e));
            p.ArrangementStamp=Stamp(p,true);
        }
    }
}
