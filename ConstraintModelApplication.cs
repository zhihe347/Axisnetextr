using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using EBAPI.Core;
using EBCore;
using GuiDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class ConstraintNativePanel
    {
        public string Key,Kind,FloorId,GroupId;
        public string[] SourceIds;
        public double[][] Points;
        public double Bottom,Top,Thickness;
        public JObject WallConstruction;
        public string CantileverRootEdge;
    }
    public sealed class ConstraintApplicationPlan
    {
        public string SchemeId;
        public string[] SourceIds;
        public List<ConstraintNativePanel> Panels=new List<ConstraintNativePanel>();
        public JArray PendingEngineeringIssues=new JArray();
    }
    public interface IConstraintApplyStore
    {
        void VerifyUnchanged();
        void Add(ConstraintNativePanel panel);
        void RemoveSource(string id);
        void RemoveAdded(ConstraintNativePanel panel);
        void RestoreSource(string id);
        void RebuildAndVerify();
    }
    public interface IConstraintConnectionStore
    {
        void AddConnections();
        void RemoveAddedConnections();
        void VerifyConnections();
    }
    public interface IConstraintReceiptStore
    {
        void CommitReceipt();
        void RollbackReceipt();
    }
    /// <summary>Explicit geometry-only writeback. Does not certify engineering.</summary>
    public static class ConstraintModelApplication
    {
        public const string PendingReview="几何划分已应用，待工程校核";
        private const string VerifiedPartitionReview="划分已应用，连接条件已校核，待节点布置";
        private const double Tol=0.000001;
        private static readonly HashSet<string> ApprovedNodeModes=new HashSet<string>(StringComparer.Ordinal)
            {"L1","L2","T1","T2","T3","T4","X1","X2","X3","X4","X5","X6"};
        private static bool IsPendingEngineeringIssue(JToken issue)
        {return (string)issue?["reason"]=="existing_slab_support_relations_missing";}
        public static bool CanApplyGeometryResult(JObject result)
            => (bool?)result?["adaptive_wall_exception_preview"]!=true&&HasCompleteGeometry(result);
        private static bool HasCompleteGeometry(JObject result)
        {
            if(result==null||(string)result["search"]?["status"]!="geometry_feasible")return false;
            string status=(string)result["status"];
            return (status=="geometry_feasible"||status=="model_data_incomplete")
                &&((JArray)result["issues"]??new JArray()).All(IsPendingEngineeringIssue);
        }
        private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
        private static double Number(JToken value)
        {Require(value!=null&&value.Type!=JTokenType.Null,"划分尺寸缺失。");double n=(double)value;Require(!double.IsNaN(n)&&!double.IsInfinity(n),"划分尺寸不是有限数值。");return n;}
        private static double[] Point(double[] t,double x,double y,double z)
        {return new[]{t[0]*x+t[1]*y+t[4],t[2]*x+t[3]*y+t[5],z};}
        internal static bool NonModular(double nominal) => Math.Abs(nominal-Math.Round(nominal/300)*300)>Tol;
        internal static double[] Bounds(JToken geometry)
        {
            Require((string)geometry?["type"]=="Polygon","写回只接受已经验证的矩形板体。");
            var rings=(JArray)geometry["coordinates"];Require(rings.Count==1,"实体外轮廓中不能额外生成洞口；原模型洞口单独保留。");
            var ring=rings[0] as JArray;Require(ring!=null&&ring.Count>=5,"矩形板体边界数据不完整。");
            var vertices=ring.Select(p=>new[]{Number(p[0]),Number(p[1])}).ToList();
            var last=vertices[vertices.Count-1];
            Require(Math.Abs(vertices[0][0]-last[0])<=Tol&&Math.Abs(vertices[0][1]-last[1])<=Tol,"矩形边界未闭合。");
            vertices.RemoveAt(vertices.Count-1);
            bool Between(double first,double middle,double end)=>Math.Min(first,end)+Tol<middle&&middle<Math.Max(first,end)-Tol;
            for(int index=0;vertices.Count>4&&index<vertices.Count;)
            {
                int count=vertices.Count;
                var before=vertices[(index+count-1)%count];var p=vertices[index];var after=vertices[(index+1)%count];
                bool onVertical=Math.Abs(p[0]-before[0])<=Tol&&Math.Abs(p[0]-after[0])<=Tol&&Between(before[1],p[1],after[1]);
                bool onHorizontal=Math.Abs(p[1]-before[1])<=Tol&&Math.Abs(p[1]-after[1])<=Tol&&Between(before[0],p[0],after[0]);
                if(onVertical||onHorizontal){vertices.RemoveAt(index);index=0;}
                else index++;
            }
            Require(vertices.Count==4,"板体边界包含无法合并的边，无法构成矩形。");
            var points=vertices.ToArray();
            var b=new[]{points.Min(p=>p[0]),points.Min(p=>p[1]),points.Max(p=>p[0]),points.Max(p=>p[1])};
            Require(b[2]>b[0]&&b[3]>b[1],"板体尺寸必须大于0。");
            Require(points.All(p=>(Math.Abs(p[0]-b[0])<=Tol||Math.Abs(p[0]-b[2])<=Tol)&&(Math.Abs(p[1]-b[1])<=Tol||Math.Abs(p[1]-b[3])<=Tol)),"板体不是矩形。");
            Require(points.Select(p=>(p[0]-b[0]<=Tol?0:1,p[1]-b[1]<=Tol?0:1)).Distinct().Count()==4,"矩形角点重复。");
            for(int i=0;i<4;i++)Require(Math.Abs(points[i][0]-points[(i+1)%4][0])<=Tol||Math.Abs(points[i][1]-points[(i+1)%4][1])<=Tol,"矩形边界存在对角连接。");
            return b;
        }

        private static JObject WallConstructionForPanel(JObject source,JObject element,string[] ids,
            double[] transform,JToken nominalPanel,JObject dimensions)
        {
            var sections=source["wall_construction_sections"]?[ids[0]] as JArray;
            if(sections==null)return source["wall_construction_overrides"]?[ids[0]] as JObject;
            Require(ids.Length==1,"分段构造墙不能与其他源构件合并写回。");
            var geometry=(JArray)element["Geometry"];
            double sx=Number(geometry[0]),sy=Number(geometry[1]);
            double dx=Number(geometry[3])-sx,dy=Number(geometry[4])-sy;
            double length=Math.Sqrt(dx*dx+dy*dy);
            Require(length>Tol,"分段构造的源墙长度无效。");
            double Station(double[] p)=>((p[0]-sx)*dx+(p[1]-sy)*dy)/length;
            var b=Bounds(nominalPanel);double y=(b[1]+b[3])/2;
            double first=Station(Point(transform,b[0],y,0)),last=Station(Point(transform,b[2],y,0));
            var matches=sections.OfType<JObject>().Where(s=>Math.Min(Math.Max(first,last),Number(s["end_mm"]))-
                Math.Max(Math.Min(first,last),Number(s["start_mm"]))>Tol).ToList();
            Require(matches.Count==1,"墙板跨过了已确认的构造分界。");
            var profile=(JObject)matches[0]["construction"];
            foreach(var property in profile.Properties().Where(p=>p.Name!="TopBaseElev"))
                Require(JToken.DeepEquals(property.Value,dimensions["construction"]?[property.Name]),"墙板构造与源墙分段记录不一致。");
            return profile;
        }

        public static ConstraintApplicationPlan BuildPlan(JObject source,JObject result)=>BuildPlanCore(source,result,false);
        internal static ConstraintApplicationPlan BuildAdaptivePreviewPlan(JObject source,JObject result)=>BuildPlanCore(source,result,true);
        internal static ConstraintApplicationPlan BuildFirstPartitionPreviewPlan(JObject source,JObject preview)
        {
            var geometry=preview?["geometry_result"] as JObject;
            Require((string)preview?["rule"]=="first_geometry_partition"&&(string)preview["status"]=="preview_available"&&
                (bool?)geometry?["first_partition_preview"]==true,
                "几何试排结果不完整。");
            if ((bool?)preview["weight_grid_measurement"]==true &&
                (int?)source["project_conditions"]?["PartitionTargets"]?["WallRemainderLimit"] is int requested)
                Require(requested>=1 && requested<=4 && (int?)geometry["adaptive_wall_exception_limit"]==requested,
                    "这套方案的余尺板上限与当前设置不一致，请重新划分。");
            var adjusted=(JObject)source.DeepClone();
            foreach(JObject issue in preview["construction_pending"] as JArray??new JArray())
            {
                string identity=(string)issue["element_id"];
                (adjusted["wall_construction_overrides"] as JObject)?.Remove(identity);
                (adjusted["wall_construction_sections"] as JObject)?.Remove(identity);
            }
            foreach(JObject change in preview["wall_tail_merges"] as JArray??new JArray())
            {
                string identity=(string)change["source_id"];
                var sections=adjusted["wall_construction_sections"] as JObject;
                Require(sections?[identity]!=null&&JToken.DeepEquals(sections[identity],change["original_sections"]),
                    "墙端试排与源构造记录不一致。");
                if(change["construction_sections"] is JArray replacement)sections[identity]=replacement.DeepClone();
                else sections.Remove(identity);
                adjusted["wall_construction_overrides"][identity]=change["construction_override"].DeepClone();
            }
            var groups=(JArray)geometry["groups"];
            foreach(JObject alignment in preview["construction_transition_alignments"] as JArray??new JArray())
            {
                string wall=(string)alignment["group_id"],node=(string)alignment["node_id"];
                var group=groups.SingleOrDefault(g=>(string)g["group_id"]==wall);
                var candidate=group?["candidates"]?[0];
                var sections=adjusted["wall_construction_sections"]?[wall] as JArray;
                Require(sections!=null&&candidate?["source_ids"] is JArray ids&&ids.Count==1&&(string)ids[0]==wall&&
                    !string.IsNullOrEmpty(node)&&(string)candidate["node_modes"]?[node]==(string)alignment["pattern_id"],
                    "构造分界调整与源墙或选中的节点模式不一致。");
                double original=Number(alignment["source_station_mm"]),aligned=Number(alignment["aligned_station_mm"]);
                var core=alignment["core_interval_mm"] as JArray;
                Require(core?.Count==2&&Number(core[0])<=original+Tol&&original<=Number(core[1])+Tol&&
                    Math.Abs(aligned-original)>Tol&&(Math.Abs(aligned-Number(core[0]))<=Tol||Math.Abs(aligned-Number(core[1]))<=Tol),
                    "构造分界只允许移到对应节点的核心边界。");
                var before=sections.OfType<JObject>().Take(sections.Count-1)
                    .SingleOrDefault(section=>Math.Abs(Number(section["end_mm"])-original)<=Tol);
                var after=before?.Next as JObject;
                bool heightCheckWaived=(bool?)source["junction_height_check_waived"]==true&&
                    (bool?)preview["weight_grid_measurement"]==true&&(bool?)alignment["junction_height_check_waived"]==true;
                Require(after!=null&&Math.Abs(Number(after["start_mm"])-original)<=Tol&&
                    Number(before["start_mm"])+Tol<aligned&&aligned<Number(after["end_mm"])-Tol&&
                    (heightCheckWaived||Math.Abs(Number(before["construction"]["TopBaseElev"])-Number(after["construction"]["TopBaseElev"]))<=Tol),
                    "节点处的两段构造范围或墙身标高不允许调整。");
                Require(candidate["nominal_geometry"]["panels"].Select(Bounds)
                    .Any(bounds=>Math.Abs(bounds[0]-aligned)<=Tol||Math.Abs(bounds[2]-aligned)<=Tol),
                    "构造分界调整位置缺少对应的板边。");
                before["end_mm"]=aligned;
                after["start_mm"]=aligned;
            }
            var plan=BuildPlanCore(adjusted,geometry,true);
            double previewWidth=Number(preview["wall_nominal_width_limit_mm"]);
            Require(previewWidth==3000||previewWidth==3600,"试排的墙板名义宽度上限无效。");
            ValidatePreviewWallRules(groups,previewWidth,true);
            ValidateRankedSlabWidthRatio(source,groups,defaultRatio:1.5);
            var selectedModes=groups.Select(g=>g["candidates"][0]["node_modes"] as JObject)
                .Where(m=>m!=null).SelectMany(m=>m.Properties()).ToLookup(p=>p.Name,p=>(string)p.Value);
            foreach(JObject node in preview["protected_facade_nodes"] as JArray??new JArray())
            {
                var mode=(string)node["pattern_id"];
                var selected=selectedModes[(string)node["node_id"]];
                Require(selected.Any()&&selected.All(p=>p==mode)&&
                    !node["blocked_interior_owner_patterns"].Values<string>().Contains(mode),"内外墙交接模式不满足外墙优先。");
            }
            void AddPending(JToken items,string reason)
            {
                if(items is JArray rows&&rows.Count>0)
                    plan.PendingEngineeringIssues.Add(new JObject{["reason"]=reason,["detail"]=rows.DeepClone()});
            }
            AddPending(preview["construction_pending"],"wall_construction_requires_review");
            AddPending(preview["wall_tail_merges"],"wall_tail_merge_requires_review");
            AddPending(preview["construction_transition_alignments"],"node_construction_alignment_requires_review");
            AddPending(preview["opening_relaxations"],"opening_clearance_requires_review");
            AddPending(preview["opening_width_conflicts"],"opening_width_requires_review");
            AddPending(preview["node_end_relaxations"],"node_end_clearance_requires_review");
            AddPending(preview["wall_relaxations"],"wall_modulus_requires_review");
            AddPending(preview["interfloor_review"]?["conflicts"],"interfloor_seams_require_review");
            AddPending(preview["interfloor_review"]?["missing"],"interfloor_information_pending");
            AddPending(preview["preliminary_conflicts"],"preliminary_engineering_conflict");
            AddPending(preview["pending_preliminary_modules"],"preliminary_modules_pending");
            AddPending(preview["preview_construction_defaults"],"installation_gaps_require_review");
            AddPending(preview["cantilever_host_merges"],"combined_cantilever_root_requires_review");
            AddPending(source["engineering_capture_issues"],"engineering_inputs_require_review");
            return plan;
        }

        private static void ValidatePreviewWallRules(JArray groups,double? widthLimit,bool nonThroughOnly)
        {
            var walls=groups.Select(g=>g["candidates"][0]).Where(c=>(string)c["element_category"]=="wall").ToList();
            if(widthLimit.HasValue)
                Require(walls.SelectMany(w=>w["panel_dimensions"]).All(p=>Number(p["nominal_width_mm"])<=widthLimit.Value+Tol),
                    "方案中有墙板超出指定名义板宽上限。");
            if(nonThroughOnly)
            {
                var modes=walls.SelectMany(w=>((JObject)w["node_modes"]).Properties()).GroupBy(p=>p.Name);
                foreach(var node in modes)
                {
                    var patterns=node.Select(p=>(string)p.Value).Distinct().ToList();
                    Require(patterns.Count==1,"相接墙板的节点模式不一致。");
                    Require(patterns[0]!="T1"&&patterns[0]!="X1"&&patterns[0]!="X2","方案包含贯通节点。");
                }
            }
        }

        internal static JObject ReadImportedFirstPartitionPreview(JObject package,out JObject source)
        {
            Require((string)package?["schema"]=="easybim-first-partition-preview-v1","首个几何试排文件格式不正确。");
            source=package["source_snapshot"]?.DeepClone() as JObject;
            var preview=package["first_partition_preview"]?.DeepClone() as JObject;
            Require(source?["source_elements"] is JArray&&(string)preview?["status"]=="preview_available"&&
                preview?["geometry_result"] is JObject,"文件缺少源模型快照或几何试排结果。");
            string fingerprint=StructuralLayoutWorkflow.InputFingerprint(source["source_elements"].Select(e=>e.ToObject<LayoutInputElement>()));
            Require(fingerprint==(string)source["source_fingerprint"],"试排文件的源模型快照与指纹不一致。");
            return preview;
        }

        internal static ConstraintApplicationPlan PrepareImportedPreview(JObject package,out JObject source,out JObject geometry)
        {
            Require((string)package?["schema"]=="easybim-geometry-writeback-preview-v1","请选择 EasyBIM 几何划分写回文件。");
            source=package["source_snapshot"]?.DeepClone() as JObject;
            geometry=package["geometry_result"]?.DeepClone() as JObject;
            Require(source!=null&&geometry!=null&&source["source_elements"] is JArray,"写回文件缺少模型快照或划分实体。");
            var originals=((JArray)source["source_elements"]).OfType<JObject>().ToDictionary(e=>(string)e["Id"]);
            string fingerprint=StructuralLayoutWorkflow.InputFingerprint(originals.Values.Select(e=>e.ToObject<LayoutInputElement>()));
            Require(fingerprint==(string)source["source_fingerprint"],"写回文件中的源模型快照与指纹不一致。");

            var change=package["wall_tail_merge"] as JObject;
            if(change!=null)
            {
                string wallId=(string)change["wall_id"];
                var map=source["wall_construction_sections"] as JObject;
                var sections=map?[wallId] as JArray;
                Require(originals.TryGetValue(wallId,out var wall)&&(string)wall["Kind"]=="wall"&&sections?.Count==2,
                    "墙端合并记录找不到对应的两段墙顶构造。");
                var wallScalar=ReadScalar(wall);
                double start=Number(sections[1]["start_mm"]),end=Number(sections[1]["end_mm"]);
                Require(start>Tol&&end>start&&end-start<=Number(wallScalar["Thickness"])/2+20+Tol&&
                    JToken.DeepEquals(sections[0]["construction"],source["wall_construction_overrides"]?[wallId]),
                    "墙端合并超出原墙端部范围，或相邻构造记录不一致。");
                geometry["confirmed_wall_tail_merge"]=new JObject{["wall_id"]=wallId,["start_mm"]=start,["end_mm"]=end,
                    ["original_sections"]=sections.DeepClone()};
                map.Remove(wallId);
            }

            var roots=package["confirmed_cantilever_roots"] as JObject??new JObject();
            foreach(var root in roots.Properties())
            {
                var edge=(string)root.Value;
                Require(originals.TryGetValue(root.Name,out var slab)&&(string)slab["Kind"]=="slab"&&
                    (edge=="XMin"||edge=="XMax"||edge=="YMin"||edge=="YMax")&&
                    (string)ReadScalar(slab)["LayoutSpanDirection"]==edge.Substring(0,1),"悬挑根边与源楼板跨向不一致。");
            }
            geometry["confirmed_cantilever_roots"]=roots.DeepClone();
            var rootPolicy=package["cantilever_root_connection_policy"] as JObject??new JObject();
            Require(rootPolicy.Properties().All(p=>roots[p.Name]!=null&&(string)p.Value=="no_added_connection"),
                "悬挑根部连接设置与已确认根边不一致。");
            if(rootPolicy.HasValues)geometry["cantilever_root_connection_policy"]=rootPolicy.DeepClone();
            geometry["imported_wall_exception_limit"]=package["wall_maximum_off_module_panels"]?.DeepClone()??new JValue(1);
            var plan=BuildPlanCore(source,geometry,false,true);
            var groups=(JArray)geometry["groups"];
            double? widthLimit=package["wall_nominal_width_limit_mm"]!=null?(double?)Number(package["wall_nominal_width_limit_mm"]):null;
            ValidatePreviewWallRules(groups,widthLimit,(bool?)package["non_through_junctions_only"]==true);
            ValidateRankedSlabWidthRatio(source,groups);
            ValidateImportedFootprints(originals,groups);
            if(change!=null)plan.PendingEngineeringIssues.Add(new JObject{["reason"]="confirmed_wall_tail_merge",
                ["detail"]=geometry["confirmed_wall_tail_merge"].DeepClone()});
            var unmatched=package["interfloor_review"]?["conflicts"] as JArray;
            if(unmatched?.Count>0)plan.PendingEngineeringIssues.Add(new JObject{["reason"]="interfloor_seams_require_review",["detail"]=unmatched.DeepClone()});
            var pendingRoots=new JObject(roots.Properties().Where(p=>rootPolicy[p.Name]==null).Select(p=>new JProperty(p.Name,p.Value.DeepClone())));
            if(pendingRoots.HasValues)plan.PendingEngineeringIssues.Add(new JObject{["reason"]="cantilever_root_connection_requires_review",["roots"]=pendingRoots});
            var openingReview=package["opening_clearance_review"] as JArray;
            if(openingReview?.Count>0)plan.PendingEngineeringIssues.Add(new JObject{["reason"]="opening_clearance_requires_review",["detail"]=openingReview.DeepClone()});
            var nodeReview=package["node_end_clearance_review"] as JArray;
            if(nodeReview?.Count>0)plan.PendingEngineeringIssues.Add(new JObject{["reason"]="node_end_clearance_requires_review",["detail"]=nodeReview.DeepClone()});
            return plan;
        }

        private static JObject ReadScalar(JObject element)=>JObject.Parse((string)JObject.Parse((string)element["Content"])["scalar"]);

        private static double[] PlanBounds(IEnumerable<double[]> points)
        {
            var rows=points.ToArray();return new[]{rows.Min(p=>p[0]),rows.Min(p=>p[1]),rows.Max(p=>p[0]),rows.Max(p=>p[1])};
        }

        private static double[] SourceFootprint(JObject element)
        {
            var g=((JArray)element["Geometry"]).Select(Number).ToArray();
            if((string)element["Kind"]=="slab")
            {
                var points=Enumerable.Range(0,4).Select(i=>new[]{g[3*i],g[3*i+1]}).ToList();
                var b=PlanBounds(points);
                Require(points.Select(p=>(Math.Abs(p[0]-b[0])<=Tol,Math.Abs(p[1]-b[1])<=Tol)).Distinct().Count()==4&&
                    points.All(p=>(Math.Abs(p[0]-b[0])<=Tol||Math.Abs(p[0]-b[2])<=Tol)&&
                        (Math.Abs(p[1]-b[1])<=Tol||Math.Abs(p[1]-b[3])<=Tol)),"写回预览仅接受正交矩形源楼板。");
                return b;
            }
            double half=Number(ReadScalar(element)["Thickness"])/2;
            if(Math.Abs(g[1]-g[4])<=Tol)return new[]{Math.Min(g[0],g[3]),g[1]-half,Math.Max(g[0],g[3]),g[1]+half};
            Require(Math.Abs(g[0]-g[3])<=Tol,"写回预览仅接受正交源墙。");
            return new[]{g[0]-half,Math.Min(g[1],g[4]),g[0]+half,Math.Max(g[1],g[4])};
        }

        private static void ValidateImportedFootprints(Dictionary<string,JObject> originals,JArray groups)
        {
            var source=originals.Values.Where(e=>(string)e["Kind"]!="opening")
                .GroupBy(e=>(Floor:(string)e["FloorId"],Kind:(string)e["Kind"]))
                .ToDictionary(g=>g.Key,g=>g.Select(SourceFootprint).ToList());
            var nominal=new Dictionary<(string Floor,string Kind),List<double[]>>();
            foreach(JObject group in groups)
            {
                var candidate=(JObject)group["candidates"][0];
                var key=((string)group["floor_id"],(string)candidate["element_category"]);
                if(!nominal.TryGetValue(key,out var panels))nominal.Add(key,panels=new List<double[]>());
                var t=((JArray)group["world_from_local"]).Select(Number).ToArray();
                Require(Math.Min(Math.Abs(t[0]),Math.Abs(t[1]))<=Tol,"写回预览仅接受正交板体坐标。");
                var outlines=(JArray)candidate["nominal_geometry"]["panels"];
                var actual=(JArray)candidate["actual_geometry"]["panels"];
                var dimensions=(JArray)candidate["panel_dimensions"];
                Require(outlines.Count==actual.Count,"名义板体和扣缝板体数量不一致。");
                for(int i=0;i<outlines.Count;i++)
                {
                    var n=Bounds(outlines[i]);var a=Bounds(actual[i]);
                    Require(a[0]>=n[0]-Tol&&a[1]>=n[1]-Tol&&a[2]<=n[2]+Tol&&a[3]<=n[3]+Tol&&
                        Math.Abs(n[2]-n[0]-Number(dimensions[i]["nominal_width_mm"]))<=Tol,
                        "扣缝实体超出名义板体，或名义板宽与实体不一致。");
                    panels.Add(PlanBounds(new[]{Point(t,n[0],n[1],0),Point(t,n[0],n[3],0),Point(t,n[2],n[1],0),Point(t,n[2],n[3],0)}));
                }
            }
            foreach(var pair in source)
            {
                var target=nominal[pair.Key];var all=pair.Value.Concat(target).ToArray();
                var xs=all.SelectMany(b=>new[]{b[0],b[2]}).Distinct().OrderBy(x=>x).ToArray();
                var ys=all.SelectMany(b=>new[]{b[1],b[3]}).Distinct().OrderBy(y=>y).ToArray();
                for(int i=1;i<xs.Length;i++)for(int j=1;j<ys.Length;j++)
                {
                    if(xs[i]-xs[i-1]<=Tol||ys[j]-ys[j-1]<=Tol)continue;
                    double x=(xs[i]+xs[i-1])/2,y=(ys[j]+ys[j-1])/2;
                    bool Covers(double[] b)=>b[0]<x&&x<b[2]&&b[1]<y&&y<b[3];
                    Require(target.Count(Covers)==(pair.Value.Any(Covers)?1:0),"写回方案板体重叠或未完整覆盖源模型平面。");
                }
            }
        }

        private static ConstraintApplicationPlan BuildPlanCore(JObject source,JObject result,bool adaptivePreview,bool importedPreview=false)
        {
            Require(source!=null&&result!=null,"请先生成当前模型的划分结果。");
            Require(adaptivePreview?((bool?)result["adaptive_wall_exception_preview"]==true&&HasCompleteGeometry(result)):
                CanApplyGeometryResult(result),"尚未得到适用的完整划分组合。");
            Require((string)source["source_fingerprint"]==(string)result["source_fingerprint"]&&(string)source["input_token"]==(string)result["input_token"],"划分结果不属于当前模型快照。");
            var elements=((JArray)source["source_elements"]).Cast<JObject>().ToDictionary(e=>(string)e["Id"]);
            var expected=new HashSet<string>(elements.Values.Where(e=>(string)e["Kind"]=="wall"||(string)e["Kind"]=="slab").Select(e=>(string)e["Id"]));
            var used=new HashSet<string>();var groups=new HashSet<string>();var wallExceptions=new Dictionary<string,int>();var plan=new ConstraintApplicationPlan();
            plan.PendingEngineeringIssues=(JArray)((JArray)result["issues"]??new JArray()).DeepClone();
            int previewLimit=importedPreview?(int)result["imported_wall_exception_limit"]:
                adaptivePreview?((int?)result["adaptive_wall_exception_limit"]??2):1;
            bool firstPreview=adaptivePreview&&(bool?)result["first_partition_preview"]==true;
            int maximumPreviewLimit=3;
            if(firstPreview)
            {
                double longest=elements.Values.Where(e=>(string)e["Kind"]=="wall").Select(e=>{
                    var points=(JArray)e["Geometry"];
                    double dx=Number(points[3])-Number(points[0]),dy=Number(points[4])-Number(points[1]);
                    return Math.Sqrt(dx*dx+dy*dy);
                }).DefaultIfEmpty(0).Max();
                maximumPreviewLimit=Math.Max(6,(int)Math.Ceiling(longest/3000)+2);
            }
            Require(previewLimit>=1&&previewLimit<=maximumPreviewLimit,"试排余尺板上限无效。");
            var modulus=adaptivePreview?null:result["wall_modulus_fallback"] as JObject;
            int wallLimit=previewLimit;
            if(modulus!=null)
            {
                wallLimit=(int?)modulus["maximum_per_wall"]??0;
                Require((string)modulus["policy"]=="after_strict_infeasibility"&&(int?)modulus["strict_maximum"]==1&&wallLimit>=2,
                    "缺少原墙板模数无可行组合后的放宽记录。");
            }
            var slabModulus=adaptivePreview?null:result["slab_modulus_fallback"] as JObject;
            int slabLimit=1;
            if(slabModulus!=null)
            {
                slabLimit=(int?)slabModulus["maximum_per_slab"]??0;
                Require((string)slabModulus["policy"]=="after_strict_infeasibility"&&(int?)slabModulus["strict_maximum"]==1&&slabLimit>=2,
                    "缺少原楼板模数无可行组合后的放宽记录。");
            }
            foreach(JObject group in (JArray)result["groups"])
            {
                string gid=(string)group["group_id"];Require(!string.IsNullOrEmpty(gid)&&groups.Add(gid),"划分区域重复或缺少编号。");
                var candidates=(JArray)group["candidates"];Require(candidates.Count==1,"每个区域必须恰好有一个全局选中方案。");var c=(JObject)candidates[0];
                if((!adaptivePreview||firstPreview)&&c["node_modes"] is JObject modes)
                    Require(modes.Properties().All(mode=>mode.Value.Type==JTokenType.String&&ApprovedNodeModes.Contains((string)mode.Value)),
                        "划分包含节点库以外的做法。请按已确认的节点库重新求解。");
                Require((string)c["group_id"]==gid,"候选与区域身份不一致。");
                string kind=(string)c["element_category"],floor=(string)group["floor_id"];
                var ids=((JArray)c["source_ids"]).Select(v=>(string)v).ToArray();Require(ids.Length>0,"缺少源模型构件编号。");
                foreach(string id in ids)Require(expected.Contains(id)&&used.Add(id)&&(string)elements[id]["Kind"]==kind&&(string)elements[id]["FloorId"]==floor,"源构件重复、缺失或楼层类别不一致。");
                var scalar=ReadScalar(elements[ids[0]]);
                var t=((JArray)group["world_from_local"]).Select(Number).ToArray();Require(t.Length==6,"缺少模型坐标变换。");
                Require(Math.Abs(t[0]*t[0]+t[2]*t[2]-1)<=Tol&&Math.Abs(t[1]*t[1]+t[3]*t[3]-1)<=Tol&&Math.Abs(t[0]*t[1]+t[2]*t[3])<=Tol,"板体坐标变换不是正交单位坐标系。");
                var geometry=(JArray)c["actual_geometry"]["panels"];var dims=(JArray)c["panel_dimensions"];
                Require(geometry.Count>0&&geometry.Count==dims.Count&&geometry.Count==(int)c["panel_count"],"板体和尺寸记录数量不一致。");
                int exceptions=0;
                double maxNominalWidth=kind=="wall"?3600:3000;
                for(int i=0;i<geometry.Count;i++)
                {
                    var b=Bounds(geometry[i]);var d=dims[i];double thick=Number(d["type_dimensions_mm"][2]);
                    double minimum=firstPreview||kind=="wall"?600:900;
                    double nominal=Number(d["nominal_width_mm"]);Require(nominal>=minimum-Tol&&nominal<=maxNominalWidth+Tol&&Number(d["actual_width_mm"])<=nominal+Tol,$"名义板宽须为 {minimum:0}～{maxNominalWidth:0} mm。");
                    if(NonModular(nominal))exceptions++;
                    Require(thick>0&&Math.Abs(thick-Number(scalar["Thickness"]))<=Tol,"写回厚度与源模型不一致。");
                    Require(Math.Abs(b[2]-b[0]-Number(d["actual_width_mm"]))<=Tol,"扣缝实体宽度与结果记录不一致。");
                    var p=new ConstraintNativePanel{Key=(string)c["candidate_id"]+":"+i,Kind=kind,FloorId=floor,GroupId=gid,SourceIds=ids,Thickness=thick};
                    if(kind=="wall")
                    {
                        p.WallConstruction=WallConstructionForPanel(source,elements[ids[0]],ids,t,c["nominal_geometry"]["panels"][i],(JObject)d);
                        p.Bottom=Number(scalar["BotBaseElev"]);p.Top=p.Bottom+Number(d["height_mm"]);
                        if((importedPreview||firstPreview)&&p.WallConstruction?["TopBaseElev"]!=null)
                        {
                            double sectionTop=Number(p.WallConstruction["TopBaseElev"]);
                            Require(Math.Abs(sectionTop-p.Top)<=Tol||Math.Abs(p.Top-Number(scalar["TopBaseElev"]))<=Tol,
                                "试排墙板高度与源墙构造不一致。");
                            p.Top=sectionTop;
                        }
                        Require(p.Top>p.Bottom&&Math.Abs(p.Top-Number(p.WallConstruction?["TopBaseElev"]??scalar["TopBaseElev"]))<=Tol&&Math.Abs(b[3]-b[1]-thick)<=Tol,"墙板高度或平面厚度与构造快照不一致。");
                        p.Points=new[]{Point(t,b[0],(b[1]+b[3])/2,p.Bottom),Point(t,b[2],(b[1]+b[3])/2,p.Bottom)};
                    }
                    else
                    {
                        Require(kind=="slab"&&b[3]-b[1]<=9000+Tol&&Math.Abs(b[3]-b[1]-Number(d["actual_length_mm"]))<=Tol,"楼板实际长度不一致或超过9000 mm。");
                        p.Top=Number(scalar["Elevation"]);p.Bottom=p.Top-thick;
                        p.Points=new[]{Point(t,b[0],b[1],p.Top),Point(t,b[2],b[1],p.Top),Point(t,b[2],b[3],p.Top),Point(t,b[0],b[3],p.Top)};
                        if(importedPreview)p.CantileverRootEdge=(string)result["confirmed_cantilever_roots"]?[ids[0]];
                        if(firstPreview)
                        {
                            var root=(string)scalar["CantileverRootEdge"]??(string)source["slab_support_snapshots"]?[ids[0]]?["cantilever_root_edge"];
                            if(!string.IsNullOrEmpty(root))
                            {
                                Require((root=="XMin"||root=="XMax"||root=="YMin"||root=="YMax")&&
                                    (string)scalar["LayoutSpanDirection"]==root.Substring(0,1),"悬挑根边与源楼板跨向不一致。");
                                p.CantileverRootEdge=root;
                            }
                        }
                    }
                    plan.Panels.Add(p);
                }
                Require(exceptions==(int)c["modulus_exception_count"],"名义板宽与模数例外记录不一致。");
                int limit=kind=="wall"?wallLimit:slabLimit;
                Require(exceptions<=limit,kind=="wall"?$"该划分每面连续墙最多允许 {limit} 块非模数板。":
                    (limit==1?"每块源楼板最多允许1块非模数余尺板，其余板的名义宽度须为300 mm的整数倍。请重新划分。":
                    $"该划分每块源楼板最多允许 {limit} 块非模数余尺板。"));
                if(kind=="wall")
                {
                    var scope=c["wall_exception_scope"] as JArray;
                    Require(scope!=null&&scope.Count==3&&(string)scope[0]==floor&&scope.All(v=>v.Type==JTokenType.String&&!string.IsNullOrWhiteSpace((string)v)),"缺少有效的连续墙模数例外统计范围。");
                    string key=scope.ToString(Formatting.None);int previous;wallExceptions.TryGetValue(key,out previous);wallExceptions[key]=previous+exceptions;
                    Require(wallExceptions[key]<=limit,$"同一连续墙跨构造交界的模数例外合计超过 {limit} 块。");
                }
            }
            Require(expected.Count>0&&used.SetEquals(expected),"划分未覆盖全部参与的源墙体和楼板，不能应用局部结果替代整栋模型。");
            if(adaptivePreview&&result["adaptive_wall_exception_limit"]==null)
                Require(wallExceptions.Values.Any(count=>count==2),"放宽预览中没有实际使用第二块余尺板的墙。");
            if(modulus!=null)
            {
                var affected=wallExceptions.Where(item=>item.Value>1).ToDictionary(item=>item.Key,item=>item.Value);
                var listed=modulus["affected_walls"] as JArray;
                Require(affected.Count>0&&listed!=null&&listed.Count==affected.Count&&affected.Values.Max()==wallLimit&&
                    (int?)modulus["extra_panel_count"]==affected.Values.Sum(count=>count-1),
                    "墙板余尺板数量与模数放宽记录不一致。");
                foreach(var row in listed.OfType<JObject>())
                {
                    var scope=row["wall_scope"] as JArray;
                    string key=scope?.ToString(Formatting.None);
                    Require(key!=null&&affected.TryGetValue(key,out int count)&&(int?)row["actual_exception_count"]==count,
                        "连续墙的余尺板数量与模数放宽记录不一致。");
                    affected.Remove(key);
                }
                Require(affected.Count==0,"墙板模数放宽记录缺少连续墙。");
            }
            plan.SourceIds=used.OrderBy(v=>v,StringComparer.Ordinal).ToArray();
            plan.SchemeId=GeometrySchemeId(result);
            return plan;
        }
        internal static string GeometrySchemeId(JObject geometry)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(
                geometry["source_fingerprint"]+geometry.ToString(Formatting.None)))).Replace("-","").ToLowerInvariant();
        }
        public static void ReplaceAtomically(ConstraintApplicationPlan plan,IConstraintApplyStore store)
        {
            store.VerifyUnchanged();var added=new List<ConstraintNativePanel>();var removed=new List<string>();
            try
            {
                foreach(var p in plan.Panels){added.Add(p);store.Add(p);}
                foreach(var id in plan.SourceIds){removed.Add(id);store.RemoveSource(id);}
                var connections=store as IConstraintConnectionStore;
                if(connections!=null)connections.AddConnections();
                store.RebuildAndVerify();
                if(connections!=null)connections.VerifyConnections();
                var receiptStore=store as IConstraintReceiptStore;
                if(receiptStore!=null)receiptStore.CommitReceipt();
            }
            catch(Exception failure)
            {
                var errors=new List<Exception>{failure};
                var receiptStore=store as IConstraintReceiptStore;
                if(receiptStore!=null)try{receiptStore.RollbackReceipt();}catch(Exception e){errors.Add(e);}
                var connections=store as IConstraintConnectionStore;
                if(connections!=null)try{connections.RemoveAddedConnections();}catch(Exception e){errors.Add(e);}
                foreach(var p in added.AsEnumerable().Reverse())try{store.RemoveAdded(p);}catch(Exception e){errors.Add(e);}
                foreach(var id in removed)try{store.RestoreSource(id);}catch(Exception e){errors.Add(e);}
                try{store.VerifyUnchanged();}catch(Exception e){errors.Add(e);}
                if(errors.Count>1){var aggregate=new AggregateException("应用失败且原模型回滚校验存在异常，请勿保存覆盖原工程。",errors);aggregate.Data["rollback_verified"]=false;throw aggregate;}
                failure.Data["rollback_verified"]=true;
                throw;
            }
        }
        public static void VerifyPanelCoordinates(ConstraintNativePanel expected,double[] actual)
        {
            Require(actual!=null&&actual.Length>=expected.Points.Length*3,"新构件模型回读控制点不足："+expected.Key);
            for(int i=0;i<expected.Points.Length;i++)for(int j=0;j<3;j++)
            {
                double value=actual[3*i+j],target=expected.Points[i][j];
                Require(!double.IsNaN(value)&&!double.IsInfinity(value)&&Math.Abs(value-target)<=Tol,
                    "应用后的实体坐标与求解结果不一致。区域 "+expected.GroupId+"，分段 "+expected.Key+"，控制点 "+i+"，"+"XYZ"[j]+"：预期 "+target.ToString("R")+" mm，实际 "+value.ToString("R")+" mm。");
            }
        }
        public static void VerifyNativeNetVolume(string panelId,double expectedCubicMetres,double actualCubicMillimetres)
        {
            Require(!string.IsNullOrWhiteSpace(panelId)&&!double.IsNaN(expectedCubicMetres)&&!double.IsInfinity(expectedCubicMetres)&&expectedCubicMetres>0
                &&!double.IsNaN(actualCubicMillimetres)&&!double.IsInfinity(actualCubicMillimetres)&&actualCubicMillimetres>0,"缺少有效的原生板体净体积："+panelId);
            double expected=expectedCubicMetres*1e9;
            Require(!double.IsInfinity(expected)&&Math.Abs(actualCubicMillimetres-expected)<=Math.Max(1,expected)*1e-6,
                "写回实体净体积与已校核结果不一致，洞口或连接切槽可能未正确生成："+panelId+"；预期 "+expected.ToString("R")+" mm³，实际 "+actualCubicMillimetres.ToString("R")+" mm³。");
        }
        public static void VerifyNativeSolidEquivalent(string panelId,EB3DDB.Solid actual,EB3DDB.Solid expected)
        {
            Require(actual!=null&&!actual.IsEmpty()&&expected!=null&&!expected.IsEmpty(),"板体实体几何缺失："+panelId);
            double av=Math.Abs(actual.Volume()),ev=Math.Abs(expected.Volume());
            VerifyNativeNetVolume(panelId,ev/1e9,av);
            var overlap=EB3DMath.TDMath.GetOverSolid(actual,expected);
            Require(overlap!=null&&!overlap.IsEmpty(),"无法验证写回实体与已校核实体的空间重合："+panelId);
            double ov=Math.Abs(overlap.Volume());double epsilon=Math.Max(1,Math.Max(av,ev))*1e-6;
            Require(!double.IsNaN(ov)&&!double.IsInfinity(ov)&&Math.Abs(av-ov)<=epsilon&&Math.Abs(ev-ov)<=epsilon,
                "写回实体与已校核的洞口或连接槽几何不一致："+panelId);
        }
        public static DbElement CreateDetachedPanel(ConstraintNativePanel p,DbElement native,string schemeId)
        {
            Require(native!=null&&p!=null,"缺少源构件或实体规格。");
            if(p.Kind=="wall")
            {
                var wall=new EbWallPanel(new DbPt(p.Points[0][0],p.Points[0][1],p.Points[0][2]),new DbPt(p.Points[1][0],p.Points[1][1],p.Points[1][2]),p.Bottom,p.Top,false);
                CopyProperties(native,wall);wall.BotBaseElev=p.Bottom;wall.TopBaseElev=p.Top;wall.Thickness=p.Thickness;
                var construction=p.WallConstruction;
                if(construction!=null)
                {
                    wall.NotchSide=(NotchSideType)(int)construction["NotchSide"];
                    wall.HasNotch=(bool)construction["HasNotch"];wall.LapWidth=Number(construction["LapWidth"]);wall.LapDepth=Number(construction["LapDepth"]);
                    wall.HasParapetWall=(bool)construction["HasParapetWall"];wall.ParapetWallHeight=Number(construction["ParapetWallHeight"]);
                    wall.HasRabbet=(bool)construction["HasRabbet"];wall.RabbetTopWidth=Number(construction["RabbetTopWidth"]);
                    wall.RabbetBottomWidth=Number(construction["RabbetBottomWidth"]);wall.RabbetDepth=Number(construction["RabbetDepth"]);
                    wall.HasBottomRabbet=(bool)construction["HasBottomRabbet"];wall.BottomRabbetTopWidth=Number(construction["BottomRabbetTopWidth"]);
                    wall.BottomRabbetBottomWidth=Number(construction["BottomRabbetBottomWidth"]);wall.BottomRabbetDepth=Number(construction["BottomRabbetDepth"]);
                }
                var sourceWall=(EbWallPanel)native;
                double sourceDx=sourceWall.ConPts[1].X-sourceWall.ConPts[0].X,sourceDy=sourceWall.ConPts[1].Y-sourceWall.ConPts[0].Y;
                if(sourceDx*(p.Points[1][0]-p.Points[0][0])+sourceDy*(p.Points[1][1]-p.Points[0][1])<0)
                    wall.NotchSide=wall.NotchSide==NotchSideType.左侧?NotchSideType.右侧:NotchSideType.左侧;
                wall.SlicingSchemeId=schemeId;wall.SlicingReviewStatus=PendingReview;StructuralElementIdentity.StampWall(wall,p.SourceIds[0],p.Key);return wall;
            }
            Require(p.Kind=="slab","不支持的原生构件类型。");
            var slab=new EbSlab{IsInitializing=true};foreach(var v in p.Points)slab.ConPts.Add(new DbPt(v[0],v[1],v[2]));
            slab.ConPts.Add(new DbPt((p.Points[0][0]+p.Points[2][0])/2,(p.Points[0][1]+p.Points[2][1])/2,p.Top){PtType=3});
            CopyProperties(native,slab);slab.Elevation=p.Top;slab.Thickness=p.Thickness;
            if(p.CantileverRootEdge!=null)slab.CantileverRootEdge=p.CantileverRootEdge;
            slab.SlicingSchemeId=schemeId;slab.SlicingReviewStatus=PendingReview;StructuralElementIdentity.StampSlab(slab,p.SourceIds[0],p.Key);slab.IsInitializing=false;return slab;
        }
        private sealed class NativeStore:IConstraintApplyStore,IConstraintConnectionStore,IConstraintReceiptStore
        {
            private static readonly FieldInfo NativeSolidField=typeof(DbElement).GetField("_solid",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
            private readonly Document doc;private readonly JObject source;private readonly ConstraintApplicationPlan plan;private readonly string receiptPath;
            private readonly Dictionary<string,Tuple<DbElement,View>> originals;
            private readonly Dictionary<string,Tuple<DbElement,View>> pending=new Dictionary<string,Tuple<DbElement,View>>();
            private readonly List<Tuple<JObject,DbElement,View>> connectionRows=new List<Tuple<JObject,DbElement,View>>();
            private readonly List<DbElement> addedConnections=new List<DbElement>();
            private readonly JObject fullReceipt;
            private readonly JObject partitionReview;
            private readonly IReadOnlyDictionary<string,EB3DDB.Solid> preparedBodies;
            private readonly Action<string> reportStage;
            private bool receiptCreated;
            public JObject Receipt{get;private set;}
            public NativeStore(Document document,JObject captured,ConstraintApplicationPlan application,string path,JObject connections=null,
                IReadOnlyDictionary<string,EB3DDB.Solid> prepared=null,Action<string> report=null,JObject verifiedPartition=null)
            {
                doc=document;source=captured;plan=application;receiptPath=path;fullReceipt=connections;
                preparedBodies=prepared;reportStage=report;partitionReview=verifiedPartition;
                originals=ArrangementModelHost.Floors(doc).SelectMany(v=>doc.GetElements(v).Select(e=>Tuple.Create(e,v))).GroupBy(r=>r.Item1.UniqueId).ToDictionary(g=>g.Key,g=>g.First());
                VerifyUnchanged();
                foreach(var p in plan.Panels)
                {
                    var native=originals[p.SourceIds[0]].Item1;
                    foreach(string id in p.SourceIds)Require(SamePhysicalProperties(native,originals[id].Item1),"连续墙的源构件物理属性不同，不能从其中一面任意复制："+p.GroupId);
                    DbElement created=CreateDetachedPanel(p,native,fullReceipt==null?plan.SchemeId:CompleteConnectionOwnership.SchemePrefix+plan.SchemeId);
                    if(fullReceipt!=null||partitionReview!=null)
                    {
                        var wall=created as EbWallPanel;var slab=created as EbSlab;
                        string review=fullReceipt!=null?"划分与连接校核已应用":VerifiedPartitionReview;
                        if(wall!=null)wall.SlicingReviewStatus=review;
                        if(slab!=null)slab.SlicingReviewStatus=review;
                    }
                    pending.Add(p.Key,Tuple.Create(created,originals[p.SourceIds[0]].Item2));
                }
                if(fullReceipt!=null)
                    foreach(JObject raw in (JArray)fullReceipt["connection_templates"])
                    {
                        var spec=(JObject)raw.DeepClone();
                        var owners=((JArray)spec["owner_panel_ids"]).Select(x=>(string)x).ToArray();
                        Require(owners.All(pending.ContainsKey),"连接归属不属于最终选中板体。");
                        var views=owners.Select(id=>pending[id].Item2).ToList();
                        Require(views.Any(v=>v.UniqueId==(string)spec["view_id"]),"连接插入楼层与所属板体不一致。");
                        spec["owner_panel_ids"]=new JArray(owners.Select(id=>pending[id].Item1.UniqueId).OrderBy(id=>id,StringComparer.Ordinal));
                        var node=CompleteConnectionTemplateFactory.CreateDetached(spec);
                        CompleteConnectionOwnership.Stamp(node,((JArray)spec["owner_panel_ids"]).Select(x=>(string)x));
                        Require(!originals.ContainsKey(node.UniqueId)&&!pending.Values.Any(r=>r.Item1.UniqueId==node.UniqueId),"连接编号与已有模型实体冲突。");
                        connectionRows.Add(Tuple.Create(spec,node,views.First(v=>v.UniqueId==(string)spec["view_id"])));
                    }
            }
            public void AddConnections()
            {
                reportStage?.Invoke("writing_connections");
                var byView=connectionRows.Select((row,index)=>new{row,index}).GroupBy(item=>item.row.Item3);
                foreach(var batch in byView)
                {
                    var nodes=batch.Select(item=>item.row.Item2).ToList();
                    var indices=batch.Select(item=>item.index+1).ToArray();
                    // AddElements can insert a subset before throwing.
                    addedConnections.AddRange(nodes);
                    MeasureConnectionCall(new JObject
                    {
                        ["view_id"]=batch.Key.UniqueId,["indices"]=new JArray(indices),["count"]=nodes.Count
                    },"AddElements",()=>CompleteConnectionOwnership.DeferCutRefresh(nodes,()=>doc.AddElements(nodes,batch.Key)));
                }
                for(int i=0;i<connectionRows.Count;i++)
                {
                    var row=connectionRows[i];
                    var solid=NativeSolidField?.GetValue(row.Item2) as EB3DDB.Solid;
                    if(solid!=null&&!solid.IsEmpty())continue;
                    MeasureConnectionCall(new JObject
                    {
                        ["index"]=i+1,["connection_id"]=row.Item2.UniqueId,
                        ["kind"]=row.Item1["kind"],["view_id"]=row.Item3.UniqueId
                    },"CalSolid",()=>row.Item2.CalSolid());
                }
            }
            private void MeasureConnectionCall(JObject entry,string operation,Action call)
            {
                string path=Path.ChangeExtension(receiptPath,null)+"-connections.jsonl";
                entry["total"]=connectionRows.Count;
                entry["operation"]=operation;
                void Log(string state,double? elapsed)
                {
                    entry["updated_at"]=DateTimeOffset.Now;
                    entry["state"]=state;
                    entry["elapsed_ms"]=elapsed;
                    try{File.AppendAllText(path,entry.ToString(Formatting.None)+Environment.NewLine,new UTF8Encoding(false));}
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                }
                Log("started",null);
                var timer=Stopwatch.StartNew();
                try{call();}
                catch
                {
                    Log("failed",timer.Elapsed.TotalMilliseconds);
                    throw;
                }
                Log("completed",timer.Elapsed.TotalMilliseconds);
            }
            public void RemoveAddedConnections()
            {
                var errors=new List<Exception>();
                CompleteConnectionOwnership.DeferCutRefresh(addedConnections,()=>{
                    foreach(var e in addedConnections.AsEnumerable().Reverse())try{if(Exists(e.UniqueId))doc.RemoveElement(e);}catch(Exception ex){errors.Add(ex);}
                });
                if(errors.Count>0)throw new AggregateException("连接图元回滚失败。",errors);
                Require(addedConnections.All(e=>!Exists(e.UniqueId)),"连接删除未生效，回滚校验失败。");
                addedConnections.Clear();
            }
            public void VerifyConnections()
            {
                var byView=connectionRows.Select(row=>row.Item3).Distinct()
                    .ToDictionary(view=>view,view=>doc.GetElements(view).ToLookup(e=>e.UniqueId));
                foreach(var row in connectionRows)
                {
                    var actual=byView[row.Item3][row.Item2.UniqueId].SingleOrDefault();
                    Require(actual!=null,"连接图元写回后缺失。");
                    var ownerIds=CompleteConnectionOwnership.Owners(actual);
                    Require(ownerIds!=null&&ownerIds.SetEquals(((JArray)row.Item1["owner_panel_ids"]).Select(x=>(string)x)),"连接切削归属写回不一致。");
                    var readback=CompleteConnectionTemplateFactory.Describe(actual,(string)row.Item1["template_source"],row.Item3.UniqueId,
                        ((JArray)row.Item1["owner_panel_ids"]).Select(x=>(string)x));
                    Require(CompleteConnectionTemplateFactory.Equivalent(row.Item1,readback),"原生连接几何或构造参数与已校核结果不一致。");
                    var solid=NativeSolidField?.GetValue(actual) as EB3DDB.Solid;
                    Require(solid!=null&&!solid.IsEmpty(),"连接三维实体生成失败。");
                }
            }
            private bool Exists(string id){return ArrangementModelHost.Floors(doc).Any(v=>doc.GetElements(v).Any(e=>e.UniqueId==id));}
            public void VerifyUnchanged()
            {
                string token=(string)source["input_token"];
                StructuralLayoutHost.RequireSlicingInputUnchanged(doc,token?.StartsWith("existing-model:",StringComparison.Ordinal)==true,token);
                var ids=new HashSet<string>(((JArray)source["source_elements"]).Select(e=>(string)e["Id"]));
                var current=StructuralLayoutHost.Capture(doc).Where(e=>ids.Contains(e.Id)).ToList();
                Require(current.Count==ids.Count&&StructuralLayoutWorkflow.InputFingerprint(current)==(string)source["source_fingerprint"],"当前模型已变化，请重新读取并计算后再应用。");
                Require(pending.Values.All(r=>!Exists(r.Item1.UniqueId))&&connectionRows.All(r=>!Exists(r.Item2.UniqueId)),"模型中残留本次新增的板体或连接，回滚校验失败。");
            }
            public void Add(ConstraintNativePanel p){var row=pending[p.Key];doc.AddElement(row.Item1,row.Item2);}
            public void RemoveSource(string id){doc.RemoveElement(originals[id].Item1);}
            public void RemoveAdded(ConstraintNativePanel p){var e=pending[p.Key].Item1;if(Exists(e.UniqueId))doc.RemoveElement(e);}
            public void RestoreSource(string id){var row=originals[id];if(!Exists(id))doc.AddElement(row.Item1,row.Item2);}
            public void RebuildAndVerify()
            {
                reportStage?.Invoke("rebuilding_live_solids");
                foreach(var row in pending.Values)row.Item1.Activate();
                foreach(var row in pending.Values){var w=row.Item1 as EbWallPanel;var s=row.Item1 as EbSlab;if(w!=null){w.ElePreCut();w.EleCut();w.CalSolid();}else if(s!=null)s.CalSolid();}
                var captured=StructuralLayoutHost.Capture(doc).ToDictionary(e=>e.Id);
                reportStage?.Invoke("verifying_readback");
                foreach(var p in plan.Panels)
                {
                    var row=pending[p.Key];LayoutInputElement actual;Require(captured.TryGetValue(row.Item1.UniqueId,out actual),"新构件模型回读缺失。");
                    Require(actual.Kind==p.Kind&&actual.FloorId==p.FloorId,"新构件楼层或类别与选中方案不一致："+p.Key);
                    VerifyPanelCoordinates(p,actual.Geometry);
                    if(p.CantileverRootEdge!=null)
                        Require((row.Item1 as EbSlab)?.CantileverRootEdge==p.CantileverRootEdge,"悬挑板根边回读不一致："+p.Key);
                    var solid=NativeSolidField?.GetValue(row.Item1) as EB3DDB.Solid;
                    Require(solid!=null&&!solid.IsEmpty(),"新构件三维实体生成失败，应用已取消："+p.Key);
                    if(fullReceipt!=null)
                    {
                        EB3DDB.Solid expectedSolid;
                        if(preparedBodies!=null)expectedSolid=preparedBodies[p.Key];
                        else
                        {
                            var cutters=connectionRows.Where(r=>((JArray)r.Item1["owner_panel_ids"]).Any(id=>(string)id==row.Item1.UniqueId)).Select(r=>r.Item2).ToList();
                            if(p.Kind=="wall")cutters.AddRange(((JArray)source["source_elements"]).Where(e=>(string)e["Kind"]=="opening"&&(string)e["FloorId"]==p.FloorId).Select(e=>originals[(string)e["Id"]].Item1));
                            var expected=CompleteNativeQuantityEvaluator.EvaluateWithSolid(row.Item1,p.Key,cutters,true,out expectedSolid,false,null);
                            Require((string)expected["status"]=="net_quantity_available","重建原生校核板体失败："+p.Key);
                        }
                        double expectedVolume=Number(fullReceipt["panels"]?[p.Key]?["native_net_volume_m3"]);
                        VerifyNativeNetVolume(p.Key,expectedVolume,Math.Abs(expectedSolid.Volume()));
                        VerifyNativeNetVolume(p.Key,expectedVolume,Math.Abs(solid.Volume()));
                        VerifyNativeSolidEquivalent(p.Key,solid,expectedSolid);
                    }
                }
                Require(plan.SourceIds.All(id=>!captured.ContainsKey(id)),"部分源构件未被替换。");
                var holes=((JArray)source["source_elements"]).Where(e=>(string)e["Kind"]=="opening").Select(e=>e.ToObject<LayoutInputElement>()).ToList();
                Require(holes.All(h=>captured.ContainsKey(h.Id))&&StructuralLayoutWorkflow.InputFingerprint(holes)==StructuralLayoutWorkflow.InputFingerprint(holes.Select(h=>captured[h.Id])),"原始门窗洞口被改变，应用已取消。");
                var receipt=new JObject{["schema"]="easybim-geometry-application-v1",["stage"]="geometry_applied_pending_engineering_review",["engineering_passed"]=false,
                    ["pending_engineering_issues"]=plan.PendingEngineeringIssues.DeepClone(),
                    ["scheme_id"]=plan.SchemeId,["source_fingerprint"]=source["source_fingerprint"],["replaced_source_ids"]=JArray.FromObject(plan.SourceIds),
                    ["preserved_opening_ids"]=JArray.FromObject(holes.Select(h=>h.Id)),["components"]=JArray.FromObject(plan.Panels.Select(p=>new{source_ids=p.SourceIds,native_id=pending[p.Key].Item1.UniqueId,segment_id=p.Key,floor_id=p.FloorId,kind=p.Kind,points=p.Points}))};
                if(plan.Panels.Any(p=>p.CantileverRootEdge!=null))
                    receipt["cantilever_panels"]=JArray.FromObject(plan.Panels.Where(p=>p.CantileverRootEdge!=null)
                        .Select(p=>new{native_id=pending[p.Key].Item1.UniqueId,source_ids=p.SourceIds,root_edge=p.CantileverRootEdge}));
                if(fullReceipt!=null)
                {
                    receipt["schema"]="easybim-complete-application-v1";receipt["stage"]="panels_and_connections_applied";
                    receipt["engineering_passed"]=true;receipt["engineering_receipt"]=fullReceipt.DeepClone();
                    receipt["connection_instances"]=new JArray(connectionRows.Select(r=>r.Item1));
                }
                if(partitionReview!=null)
                {
                    receipt["schema"]="easybim-verified-partition-application-v1";
                    receipt["stage"]="verified_partition_applied";
                    receipt["partition_checks_passed"]=true;
                    receipt["engineering_passed"]=(string)partitionReview["assessment_method"]!="analytical_projection";
                    receipt["connection_layout"]="pending";
                    receipt["connection_instances_written"]=0;
                    receipt["partition_review"]=partitionReview.DeepClone();
                }
                receipt["receipt_path"]=receiptPath;
                Receipt=receipt;
            }
            public void CommitReceipt()
            {
                Require(Receipt!=null,"缺少写回核对结果，不能生成成功凭据。");
                File.WriteAllText(receiptPath+".tmp",Receipt.ToString(),new UTF8Encoding(false));
                File.Move(receiptPath+".tmp",receiptPath);receiptCreated=true;
            }
            public void RollbackReceipt()
            {
                if(File.Exists(receiptPath+".tmp"))File.Delete(receiptPath+".tmp");
                if(receiptCreated&&File.Exists(receiptPath))File.Delete(receiptPath);
                receiptCreated=false;Receipt=null;
            }
        }
        private static IEnumerable<PropertyInfo> Properties(Type type)
        {
            // WallLength/WallHeight are editing commands implemented as
            // setters, not independent material/construction properties.
            // Copying them overwrites the solved control points/elevations.
            return type.GetProperties(BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly)
                .Where(p=>p.Name!="IsInitializing"&&p.Name!="WallLength"&&p.Name!="WallHeight"&&p.CanRead&&p.CanWrite&&p.GetIndexParameters().Length==0
                    &&(p.PropertyType.IsPrimitive||p.PropertyType.IsEnum||p.PropertyType==typeof(string)||p.PropertyType==typeof(decimal)));
        }
        private static void CopyProperties(DbElement from,DbElement to){Require(from.GetType()==to.GetType(),"源构件类别不一致。");foreach(var p in Properties(from.GetType()))p.SetValue(to,p.GetValue(from,null),null);}
        internal static DbElement RebuildDetachedSource(JObject row)
        {
            var kind=(string)row["Kind"];
            DbElement element;
            if(kind=="wall")element=new EbWallPanel();
            else if(kind=="slab")element=new EbSlab{IsInitializing=true};
            else if(kind=="opening")element=new EbWallHole{IsInitializing=true};
            else throw new InvalidOperationException("无法从快照重建构件 "+row["Id"]+"。");
            var scalar=JObject.Parse((string)JObject.Parse((string)row["Content"])["scalar"]);
            foreach(var property in Properties(element.GetType()))
                if(scalar.TryGetValue(property.Name,out var value))property.SetValue(element,value.ToObject(property.PropertyType),null);
            var points=(JArray)row["Geometry"];
            Require(points.Count%3==0&&points.Count>=(kind=="slab"?12:6),"快照构件控制点不足。");
            for(int i=0;i<points.Count;i+=3)
                element.ConPts.Add(new DbPt(Number(points[i]),Number(points[i+1]),Number(points[i+2])));
            element.UniqueId=(string)row["Id"];
            if(element is EbSlab slab)slab.IsInitializing=false;
            if(element is EbWallHole hole)hole.IsInitializing=false;
            return element;
        }
        internal static bool SamePhysicalProperties(DbElement a,DbElement b)
        {
            if(a.GetType()!=b.GetType())return false;
            foreach(var p in Properties(a.GetType()))
            {
                if(p.Name.StartsWith("Slicing")||p.Name.StartsWith("Arrangement")||p.Name=="ArchitecturalSourceIds"||p.Name=="ParentElementUid"||p.Name=="SegmentId"||p.Name=="ContentFingerprint")continue;
                if(a is EbWallPanel&&b is EbWallPanel)
                {
                    var wa=(EbWallPanel)a;var wb=(EbWallPanel)b;
                    if((p.Name=="LapWidth"||p.Name=="LapDepth")&&!wa.HasNotch&&!wb.HasNotch)continue;
                    if(p.Name.StartsWith("Rabbet")&&!wa.HasRabbet&&!wb.HasRabbet)continue;
                    if(p.Name.StartsWith("BottomRabbet")&&!wa.HasBottomRabbet&&!wb.HasBottomRabbet)continue;
                    if(p.Name=="ParapetWallHeight"&&!wa.HasParapetWall&&!wb.HasParapetWall)continue;
                }
                if(a is EbSlab&&b is EbSlab&&(p.Name=="LayoutSpanDirection"||p.Name=="CantileverRootEdge"))continue;
                var x=p.GetValue(a,null);var y=p.GetValue(b,null);
                if(p.Name=="NotchSide"&&a is EbWallPanel&&b is EbWallPanel)
                {
                    var wa=(EbWallPanel)a;var wb=(EbWallPanel)b;
                    if(!wa.HasNotch&&!wa.HasRabbet&&!wa.HasBottomRabbet&&!wb.HasNotch&&!wb.HasRabbet&&!wb.HasBottomRabbet)continue;
                    double dot=(wa.ConPts[1].X-wa.ConPts[0].X)*(wb.ConPts[1].X-wb.ConPts[0].X)+(wa.ConPts[1].Y-wa.ConPts[0].Y)*(wb.ConPts[1].Y-wb.ConPts[0].Y);
                    if(dot<0)y=(NotchSideType)y==NotchSideType.左侧?NotchSideType.右侧:NotchSideType.左侧;
                }
                if(x is double&&y is double){if(Math.Abs((double)x-(double)y)>Tol)return false;}else if(!Equals(x,y))return false;
            }
            return true;
        }
        public static JObject Apply(Document document,JObject source,JObject result,string outputDirectory)
            =>ApplyPanels(document,source,BuildPlan(source,result),outputDirectory,null);

        internal static JObject ApplyImportedPreview(Document document,JObject source,ConstraintApplicationPlan plan,string outputDirectory)
            =>ApplyPanels(document,source,plan,outputDirectory,null);

        internal static JObject ApplyFirstPartitionPreview(Document document,JObject source,JObject preview,string outputDirectory)
        {
            Require(CanApplyFirstPartitionPreview(preview),"试排结果不完整或墙板实体宽不足 600 mm，不能应用板体划分。");
            return ApplyPanels(document,source,BuildFirstPartitionPreviewPlan(source,preview),outputDirectory,null);
        }

        internal static bool CanApplyFirstPartitionPreview(JObject preview)
        {
            if((string)preview?["status"]!="preview_available"||!(preview["geometry_result"]?["groups"] is JArray groups)||groups.Count==0)return false;
            // Net pier shortfalls remain in the geometry application receipt for engineering review.
            return groups.Select(g=>g["candidates"][0]).Where(c=>(string)c["element_category"]=="wall")
                .SelectMany(c=>c["panel_dimensions"]).All(panel=>Number(panel["actual_width_mm"])>=600-Tol);
        }

        internal static JObject ApplyVerifiedPartition(Document document,JObject source,JObject result,JObject engineeringReceipt,string outputDirectory)
        {
            if(engineeringReceipt==null)throw new ArgumentNullException(nameof(engineeringReceipt));
            return ApplyPanels(document,source,BuildPlan(source,result),outputDirectory,engineeringReceipt);
        }

        private static JObject ApplyPanels(Document document,JObject source,ConstraintApplicationPlan plan,string outputDirectory,JObject engineeringReceipt)
        {
            if(document==null)throw new ArgumentNullException(nameof(document));
            Directory.CreateDirectory(outputDirectory);
            string path=Path.Combine(outputDirectory,plan.SchemeId+"-"+Guid.NewGuid().ToString("N")+".json");
            string prefix=Path.ChangeExtension(path,null);
            JObject review=null;
            if(engineeringReceipt!=null)
            {
                if((string)engineeringReceipt["schema"]=="easybim-analytical-partition-receipt-v1")
                    ValidateProjectedReceipt(plan,source,engineeringReceipt);
                else ValidateCompleteReceipt(plan,source,engineeringReceipt);
                var archived=(JObject)engineeringReceipt.DeepClone();
                archived["calculation_trace"]=ArchiveCalculationTrace(archived["calculation_trace"] as JObject,prefix);
                string engineeringPath=prefix+"-engineering.json";
                File.WriteAllText(engineeringPath,archived.ToString(),new UTF8Encoding(false));
                review=new JObject
                {
                    ["engineering_receipt_id"]=archived["receipt_id"],
                    ["engineering_receipt_path"]=engineeringPath,
                    ["planned_connection_count"]=((JArray)archived["connection_templates"]).Count,
                    ["estimated_total_rmb"]=archived["comparison_estimate"]?["total_rmb"],
                    ["assessment_method"]=archived["assessment_method"]??new JValue("native_geometry"),
                    ["calculation_trace"]=archived["calculation_trace"]
                };
            }
            var store=new NativeStore(document,source,plan,path,verifiedPartition:review);
            // A detached recovery snapshot is durable before any native edit.
            File.WriteAllText(prefix+"-source.json",source.ToString(),new UTF8Encoding(false));
            using(new Transaction(review==null?"应用几何划分（待工程校核）":"应用已校核的构件划分"))
            {
                bool previous=TransManager.TransClose;TransManager.TransClose=true;
                try{ReplaceAtomically(plan,store);}finally{TransManager.TransClose=previous;}
            }
            StructuralLayoutHost.Invalidate(document);
            return store.Receipt;
        }
        private static JArray PhysicalGroups(JToken token)
            =>new JArray(token.Cast<JObject>().OrderBy(g=>(string)g["group_id"],StringComparer.Ordinal).Select(g=>new JObject{
                ["group_id"]=g["group_id"],["floor_id"]=g["floor_id"],["world_from_local"]=g["world_from_local"],["candidates"]=g["candidates"]}));

        internal static JObject CreatePartitionReceipt(JObject source,JObject selection)
        {
            var engineering=selection?["engineering"];
            var detail=engineering?["reports"]?["partition_connections"] as JObject;
            if(detail==null)return CreateCompleteReceipt(source,selection);
            Require((bool?)engineering["feasible"]==true&&(bool?)detail["feasible"]==true&&
                (string)engineering["final_partition_detail_receipt"]==(string)detail["receipt_id"],"选中方案缺少通过的划分计算校核凭据。");
            Require(selection["groups"] is JArray&&detail["geometry_result"]?["groups"] is JArray&&
                JToken.DeepEquals(PhysicalGroups(selection["groups"]),PhysicalGroups(detail["geometry_result"]["groups"])),"校核凭据与选中划分不一致。");
            var receipt=(JObject)detail.DeepClone();
            receipt["schema"]="easybim-analytical-partition-receipt-v1";
            var plan=BuildPlan(source,(JObject)receipt["geometry_result"]);
            ValidateProjectedReceipt(plan,source,receipt);
            return receipt;
        }
        private static void ValidateProjectedReceipt(ConstraintApplicationPlan plan,JObject source,JObject receipt)
        {
            ValidateRankedSlabWidthRatio(source,(JArray)receipt["geometry_result"]["groups"]);
            Require((string)receipt["assessment_method"]=="analytical_projection"&&(bool?)receipt["feasible"]==true&&
                (bool?)receipt["wall_slab_coordination"]?["feasible"]==true&&
                new[]{"position_intervals","node_spacing","same_face_groove_clearance","steel_thickness_within_groove"}
                    .All(key=>(bool?)receipt["template_space_checks"]?[key]==true)&&
                (string)receipt["comparison_estimate"]?["state"]=="comparable","选中方案的连接空间或报价未完成划分阶段校核。");
            Require(!string.IsNullOrWhiteSpace((string)receipt["receipt_id"])&&(string)receipt["geometry_plan_id"]==plan.SchemeId&&
                (string)receipt["geometry_result"]?["source_fingerprint"]==(string)source["source_fingerprint"]&&
                (string)receipt["geometry_result"]?["input_token"]==(string)source["input_token"],"划分校核凭据不属于当前源模型。");
            var keys=new HashSet<string>(plan.Panels.Select(p=>p.Key));
            Require(receipt["panel_inventory"] is JArray inventory&&inventory.Count==keys.Count&&keys.SetEquals(inventory.Values<string>())&&
                receipt["panels"] is JObject quantities&&keys.SetEquals(quantities.Properties().Select(p=>p.Name))&&quantities.Properties().All(p=>Number(p.Value)>0)
                &&receipt["connection_templates"] is JArray,"划分校核凭据缺少完整的板体、工程量或连接模板清单。");
        }

        internal static void ValidateRankedSlabWidthRatio(JObject source,JArray groups,double? defaultRatio=null)
        {
            var ratio=(double?)source["project_conditions"]?["RankedConstruction"]?["SlabMaxWidthRatio"]??defaultRatio;
            if(!ratio.HasValue)return;
            Require(ratio.Value>=1&&!double.IsInfinity(ratio.Value),"楼板名义板宽比上限须不小于 1。");
            foreach(var group in groups)
            {
                var candidate=group["candidates"][0];
                if((string)candidate["element_category"]!="slab")continue;
                var widths=candidate["panel_dimensions"].Select(panel=>Number(panel["nominal_width_mm"])).ToArray();
                Require(widths.Max()<=ratio.Value*widths.Min()+Tol,"同一源楼板内的名义板宽比超出项目上限。");
            }
        }
        public static JObject CreateCompleteReceipt(JObject source,JObject selection)
        {
            Require(source!=null&&selection!=null,"缺少源模型或选中方案。");
            var engineering=selection["engineering"] as JObject;var detail=engineering?["reports"]?["native_connections"] as JObject;
            Require((bool?)engineering?["feasible"]==true&&(bool?)detail?["feasible"]==true,"选中方案尚未通过完整工程校核。");
            Require(!string.IsNullOrWhiteSpace((string)detail["receipt_id"])&&(string)engineering["final_native_detail_receipt"]==(string)detail["receipt_id"],"工程结果与原生校核凭据不一致。");
            Require(selection["groups"] is JArray&&detail["geometry_result"]?["groups"] is JArray,"缺少选中划分与原生几何清单。");
            // The master also carries nominal domains and search metadata.
            // Compare the complete physical input shared with the native
            // adapter, independently of list order and master-only metadata.
            Require(JToken.DeepEquals(PhysicalGroups(selection["groups"]),PhysicalGroups(detail["geometry_result"]["groups"])),"原生详图不属于当前选中划分。");
            var receipt=(JObject)detail.DeepClone();receipt["schema"]="easybim-complete-native-detail-receipt-v1";
            receipt["engineering_feasible"]=true;receipt["source_fingerprint"]=source["source_fingerprint"];receipt["input_token"]=source["input_token"];
            Require(detail["panels"] is JObject,"缺少实际板体清单。");
            receipt["panel_inventory"]=new JArray(((JObject)detail["panels"]).Properties().Select(p=>p.Name));
            var plan=BuildPlan(source,(JObject)detail["geometry_result"]);ValidateCompleteReceipt(plan,source,receipt);return receipt;
        }
        private static string FileSha256(string path)
        {using(var sha=SHA256.Create())using(var stream=File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
        private static string BytesSha256(byte[] bytes)
        {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        public static JObject BindCalculationTrace(JObject source,JObject selection,JObject report)
        {
            Require(source!=null&&selection!=null&&report!=null&&(string)report["execution"]=="completed","缺少已完成的求解报告，不能建立计算追溯。");
            string directory=(string)report["run_directory"];Require(!string.IsNullOrWhiteSpace(directory)&&Path.IsPathRooted(directory),"缺少本次求解目录。");
            string inputPath=Path.Combine(directory,"input.json"),resultPath=Path.Combine(directory,"result.json");
            Require(File.Exists(inputPath)&&File.Exists(resultPath),"求解输入或结果文件缺失，无法建立计算追溯。");
            var inputBytes=File.ReadAllBytes(inputPath);var resultBytes=File.ReadAllBytes(resultPath);
            var input=JObject.Parse(Encoding.UTF8.GetString(inputBytes).TrimStart('\uFEFF'));var stored=JObject.Parse(Encoding.UTF8.GetString(resultBytes).TrimStart('\uFEFF'));
            Guid run;Require((string)input["schema"]=="easybim-complete-workflow-request-v1"&&Guid.TryParseExact((string)input["run_id"],"N",out run)
                &&string.Equals(Path.GetFileName(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)),(string)input["run_id"],StringComparison.OrdinalIgnoreCase),"求解目录与输入身份不一致。");
            Require(JToken.DeepEquals(input["source"],source),"求解输入与当前模型快照不一致。");
            Require((string)stored["execution"]=="completed"&&JToken.DeepEquals(stored["result"],report["result"]),"内存报告与持久化计算结果不一致。");
            bool belongs=stored.SelectTokens("$..best").OfType<JObject>().Any(best=>JToken.DeepEquals(best,selection));
            if(!belongs&&((string)stored["result"]?["operation"]=="ranked"||(string)stored["result"]?["operation"]=="ga_ranked")&&stored["result"]?["result"] is JObject ranked)
                belongs=ConstraintOptimizationWorkbench.RankedAlternatives(ranked).Any(candidate=>
                    (bool?)candidate["engineering"]?["feasible"]==true&&JToken.DeepEquals(candidate,selection));
            Require(belongs,"选中方案不属于该计算报告。");
            return new JObject{["schema"]="easybim-calculation-trace-v1",["run_id"]=input["run_id"],["input_path"]=Path.GetFullPath(inputPath),["result_path"]=Path.GetFullPath(resultPath),
                ["input_sha256"]=BytesSha256(inputBytes),["result_sha256"]=BytesSha256(resultBytes)};
        }
        public static JObject ArchiveCalculationTrace(JObject trace,string artifactPrefix)
        {
            Require((string)trace?["schema"]=="easybim-calculation-trace-v1"&&!string.IsNullOrWhiteSpace(artifactPrefix),"缺少有效计算追溯信息。");
            var archived=(JObject)trace.DeepClone();
            var created=new List<string>();
            try
            {
                foreach(string kind in new[]{"input","result"})
                {
                    string source=(string)trace[kind+"_path"],expected=(string)trace[kind+"_sha256"];
                    Require(!string.IsNullOrWhiteSpace(source)&&File.Exists(source)&&FileSha256(source)==expected,"计算"+kind+"文件已变化或缺失，请重新计算。");
                    string target=artifactPrefix+"-calculation-"+kind+".json";
                    using(var destination=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {created.Add(target);using(var original=File.OpenRead(source))original.CopyTo(destination);}
                    Require(FileSha256(target)==expected,"计算"+kind+"档案复制校验失败。");
                    archived[kind+"_original_path"]=source;archived[kind+"_path"]=target;
                }
                return archived;
            }
            catch(Exception failure)
            {
                var errors=new List<Exception>{failure};
                foreach(string path in created.AsEnumerable().Reverse())try{File.Delete(path);}catch(Exception error){errors.Add(error);}
                if(errors.Count>1)throw new AggregateException("计算档案保存失败，且未能清理本次部分档案。",errors);
                throw;
            }
        }
        public static void ValidateCompleteReceipt(ConstraintApplicationPlan plan,JObject source,JObject receipt)
        {
            Require(plan!=null&&source!=null&&receipt!=null,"缺少最终划分或原生连接校核凭据。");
            Require((bool?)receipt["actual_operation_space_verified"]==true&&(bool?)receipt["finished_concrete_stock_nonoverlap_verified"]==true&&(bool?)receipt["steel_finished_concrete_nonoverlap_verified"]==true,
                "缺少操作空间、净混凝土板体或钢板—混凝土实体相交的完整校核凭据。");
            Require(plan.PendingEngineeringIssues.Count==0,"尚有未闭合的工程问题，不能标记完整工程应用。");
            Require((string)receipt["schema"]=="easybim-complete-native-detail-receipt-v1"
                &&(bool?)receipt["engineering_feasible"]==true
                &&(bool?)receipt["actual_geometry_inventory_complete"]==true,"完整工程校核尚未通过。");
            Require((string)receipt["geometry_plan_id"]==plan.SchemeId
                &&(string)receipt["source_fingerprint"]==(string)source["source_fingerprint"]
                &&(string)receipt["input_token"]==(string)source["input_token"],"连接校核不属于本次选中的模型划分。");
            Require(!string.IsNullOrWhiteSpace((string)receipt["receipt_id"]),"缺少原生详图校核凭据编号。");
            var templates=receipt["connection_templates"] as JArray;
            var inventory=receipt["panel_inventory"] as JArray;
            var keys=new HashSet<string>(plan.Panels.Select(p=>p.Key));
            Require(templates!=null&&inventory!=null&&inventory.Count==keys.Count&&keys.SetEquals(inventory.Select(x=>(string)x)),"连接校核未完整覆盖选中板体。");
            var quantities=receipt["panels"] as JObject;
            Require(quantities!=null&&keys.SetEquals(quantities.Properties().Select(p=>p.Name)),"缺少完整的原生板体净量清单。");
            foreach(string key in keys)
            {
                var quantity=quantities[key];
                Require((string)quantity?["status"]=="net_quantity_available"&&(bool?)quantity?["cut_inventory_complete"]==true,"板体净量或切削清单尚未完成："+key);
                double expected=Number(quantity["native_net_volume_m3"]);Require(expected>0,"板体原生净体积无效："+key);
            }
            var nodeIds=new HashSet<string>();
            foreach(JObject spec in templates)
            {
                Require(nodeIds.Add((string)spec["id"]),"连接实体编号重复。");
                var owners=spec["owner_panel_ids"] as JArray;
                Require(owners!=null&&owners.Count>0&&owners.All(id=>keys.Contains((string)id)),"连接包含未选中的构件归属。");
                var created=CompleteConnectionTemplateFactory.CreateDetached(spec);
                if(created is EbStraightPlate||created is EbLShapedPlate)
                    Require((double)created.GetType().GetProperty("GrooveAxialOvercutMm").GetValue(created,null)==0,"完整流程凹槽不得在已校核外扩之外额外延长。");
                var readback=CompleteConnectionTemplateFactory.Describe(created,(string)spec["template_source"],(string)spec["view_id"],owners.Select(x=>(string)x));
                Require(CompleteConnectionTemplateFactory.Equivalent(spec,readback),"原生连接规格不规范或无法无损重建。");
            }
            var seams=receipt["logical_seam_inventory"] as JArray;
            Require(seams!=null,"缺少实际接缝与连接组件的完整对应清单。");
            var covered=new HashSet<string>();var seamIds=new HashSet<string>();
            foreach(JObject seam in seams)
            {
                Require(!string.IsNullOrWhiteSpace((string)seam["id"])&&seamIds.Add((string)seam["id"]),"接缝清单编号缺失或重复。");
                var instances=seam["connection_instance_ids"] as JArray;
                if((bool?)seam["placement_exempt"]==true)
                {
                    string kind=(string)seam["kind"],rule=(string)seam["rule"];
                    bool verifiedExemption=kind=="slab_support"&&rule=="J_support_segment_at_or_below_plate_plus_240"
                        ||kind=="slab_seam"&&rule=="staggered_slab_overlap_cannot_fit_one"
                        ||kind=="wall_horizontal"&&rule=="reviewed_H1_no_installation_space"
                        ||(kind=="slab_support"||kind=="wall_horizontal")&&rule=="J_door_limb_no_compatible_station"
                            &&receipt["omitted_door_limb_stations"] is JArray omitted&&omitted.Any(row=>
                                row["covered_seam_ids"].Values<string>().Contains((string)seam["id"]));
                    Require(verifiedExemption&&(bool?)seam["placement_exempt_verified"]==true
                        &&(int?)seam["logical_node_count"]==0&&instances?.Count==0,
                        "接缝免布置凭据无效。");
                    continue;
                }
                Require(instances!=null&&instances.Count>0&&instances.All(id=>nodeIds.Contains((string)id)),"接缝未绑定到已校核的原生连接实体。");
                Require((bool?)seam["functional_coverage_verified"]==true,"接缝的完整连接功能尚未校核。");
                foreach(string id in instances.Select(x=>(string)x))covered.Add(id);
            }
            Require(covered.SetEquals(nodeIds),"存在不属于实际接缝清单的连接实体。");
        }
        public static JObject ApplyComplete(Document document,JObject source,JObject geometryResult,JObject engineeringReceipt,string outputDirectory)
            =>ApplyComplete(document,source,geometryResult,engineeringReceipt,outputDirectory,null);

        internal static IReadOnlyDictionary<string,EB3DDB.Solid> PrepareCompleteBodies(JObject source,JObject geometry,JObject receipt,
            CancellationToken cancel,IProgress<string> progress)
        {
            var plan=BuildPlan(source,geometry);
            ValidateCompleteReceipt(plan,source,receipt);
            var originals=((JArray)source["source_elements"]).OfType<JObject>()
                .Select(RebuildDetachedSource).ToDictionary(e=>e.UniqueId);
            var openings=((JArray)source["source_elements"]).Where(e=>(string)e["Kind"]=="opening")
                .ToLookup(e=>(string)e["FloorId"],e=>originals[(string)e["Id"]]);
            var cutters=new Dictionary<string,List<DbElement>>();
            foreach(JObject spec in (JArray)receipt["connection_templates"])
            {
                cancel.ThrowIfCancellationRequested();
                var node=CompleteConnectionTemplateFactory.CreateDetached(spec);
                foreach(var owner in ((JArray)spec["owner_panel_ids"]).Values<string>())
                {
                    if(!cutters.TryGetValue(owner,out var list))cutters[owner]=list=new List<DbElement>();
                    list.Add(node);
                }
            }
            var bodies=new Dictionary<string,EB3DDB.Solid>();
            foreach(var p in plan.Panels)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report($"正在后台准备写回校验，第 {bodies.Count+1} 块（共 {plan.Panels.Count} 块）");
                var panel=CreateDetachedPanel(p,originals[p.SourceIds[0]],plan.SchemeId);
                var owned=cutters.TryGetValue(p.Key,out var list)?list:new List<DbElement>();
                var actual=p.Kind=="wall"?owned.Concat(openings[p.FloorId]):owned;
                var measured=CompleteNativeQuantityEvaluator.EvaluateWithSolid(panel,p.Key,actual,true,out var body,false,cancel.ThrowIfCancellationRequested);
                Require((string)measured["status"]=="net_quantity_available","重建原生校核板体失败："+p.Key);
                VerifyNativeNetVolume(p.Key,Number(receipt["panels"]?[p.Key]?["native_net_volume_m3"]),Math.Abs(body.Volume()));
                bodies.Add(p.Key,body);
            }
            return bodies;
        }

        internal static JObject ApplyComplete(Document document,JObject source,JObject geometryResult,JObject engineeringReceipt,string outputDirectory,
            IReadOnlyDictionary<string,EB3DDB.Solid> preparedBodies)
        {
            if(document==null)throw new ArgumentNullException(nameof(document));
            var plan=BuildPlan(source,geometryResult);ValidateCompleteReceipt(plan,source,engineeringReceipt);
            Directory.CreateDirectory(outputDirectory);
            string path=Path.Combine(outputDirectory,plan.SchemeId+"-complete-"+Guid.NewGuid().ToString("N")+".json");
            engineeringReceipt=(JObject)engineeringReceipt.DeepClone();
            engineeringReceipt["calculation_trace"]=ArchiveCalculationTrace(engineeringReceipt["calculation_trace"] as JObject,Path.ChangeExtension(path,null));
            string statusPath=Path.ChangeExtension(path,null)+"-status.json";
            void Stage(string stage,string error=null)
            {
                try{File.WriteAllText(statusPath,new JObject{["stage"]=stage,["updated_at"]=DateTimeOffset.Now,["error"]=error}.ToString(),new UTF8Encoding(false));}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
            var store=new NativeStore(document,source,plan,path,engineeringReceipt,preparedBodies,stage=>Stage(stage));
            File.WriteAllText(Path.ChangeExtension(path,null)+"-source.json",source.ToString(),new UTF8Encoding(false));
            File.WriteAllText(Path.ChangeExtension(path,null)+"-engineering.json",engineeringReceipt.ToString(),new UTF8Encoding(false));
            Stage("writing_panels");
            try
            {
                using(new Transaction("应用完整划分与连接"))
                {
                    bool previous=TransManager.TransClose;TransManager.TransClose=true;
                    try{ReplaceAtomically(plan,store);}finally{TransManager.TransClose=previous;}
                }
            }
            catch(Exception error){Stage(error.Data["rollback_verified"] is bool verified&&verified?"rolled_back":"writeback_failed",error.Message);throw;}
            Stage("applied");
            StructuralLayoutHost.Invalidate(document);return store.Receipt;
        }
    }
}
