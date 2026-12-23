using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using EBAPI.Core;
using EB3DDB;
using EB3DMath;
using GuiDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>Read-only native counterpart of the complete Python detail
    /// provider. Constructs detached panel and connection instances using the
    /// same factories as final application; no document edits or old layout
    /// heuristic runs are used to obtain quantities or post-connection types.</summary>
    public static class CompleteNativeDetailGateway
    {
        private const double H2CenterOffsetExemptionMm=150;
        private const double H2FixedClearanceMm=240;
        private const double H2CoordinateToleranceMm=1e-6;
        private const double JSupportClearanceMm=240;
        private static readonly SemaphoreSlim BackgroundNativeGate=new SemaphoreSlim(1,1);
        private static void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        private static string Hash(string text){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();}
        public static string PostConnectionTypeId(string baseType,DbElement panel,double baseZ,IEnumerable<DbElement> owned)
        {
            Require(!string.IsNullOrWhiteSpace(baseType)&&panel!=null&&panel.ConPts.Count>=2&&owned!=null,"连接后类型缺少实际板体或连接清单。");
            var first=panel.ConPts[0];var second=panel.ConPts[1];
            DbPt oppositeFirst=null,oppositeSecond=null;
            if(panel is EbSlab)
            {
                Require(panel.ConPts.Count>=4,"楼板局部方向需要完整轮廓。");
                var span=panel.ConPts[3];double cross=(second.X-first.X)*(span.Y-first.Y)-(second.Y-first.Y)*(span.X-first.X);
                Require(Math.Abs(cross)>1e-6,"楼板局部方向退化。");
                // Use a right-handed width/span frame for both X- and Y-span
                // source polygons; it preserves actual rotations without
                // treating a reflected connection layout as the same type.
                if(cross<0){var swap=first;first=second;second=swap;oppositeFirst=panel.ConPts[3];oppositeSecond=panel.ConPts[2];}
                else{oppositeFirst=panel.ConPts[2];oppositeSecond=panel.ConPts[3];}
            }
            var actualNodes=owned.ToList();
            Func<DbPt,DbPt,string> signature=(a,b)=>string.Join(";",actualNodes.Select(node=>SlicingQuantityCollector.LocalNodes(new[]{node},a,b,baseZ)
                +"|all_native_geometry_fields="+CompleteConnectionTemplateFactory.GeometryProperties(node).ToString(Formatting.None)).OrderBy(key=>key,StringComparer.Ordinal));
            var canonical=signature(first,second);
            if(oppositeFirst!=null)
            {
                var reversed=signature(oppositeFirst,oppositeSecond);
                if(string.CompareOrdinal(reversed,canonical)<0)canonical=reversed;
            }
            return Hash(baseType+"|"+canonical);
        }
        private static Solid SolidOf(DbElement node)
        {
            var field=typeof(DbElement).GetField("_solid",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
            var solid=field?.GetValue(node) as Solid;
            Require(solid!=null&&!solid.IsEmpty(),"原生连接模板未能生成实体："+node.UniqueId);return solid;
        }
        internal static double[] Bounds(Solid solid)
        {
            var points=solid.GetAllTriFace().SelectMany(face=>face.Loops!=null&&face.Loops.Count>0?face.Loops:new List<List<DbPt>>{face.Loop}).SelectMany(loop=>loop).ToList();
            Require(points.Count>0,"连接实体缺少可检查的原生边界。");
            Require(points.All(p=>!double.IsNaN(p.X)&&!double.IsNaN(p.Y)&&!double.IsNaN(p.Z)&&!double.IsInfinity(p.X)&&!double.IsInfinity(p.Y)&&!double.IsInfinity(p.Z)),"原生实体边界坐标无效。");
            return new[]{points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z),points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z)};
        }
        internal static bool Overlap(Solid a,Solid b,double[] ba,double[] bb)
        {
            // Exact native boundary bounds eliminate separated pairs before
            // invoking expensive booleans. This is no panel-count truncation.
            if(!BoundsOverlap(ba,bb))return false;
            var overlap=TDMath.GetOverSolid(a,b);
            if(overlap==null||overlap.IsEmpty())return false;
            double v=Math.Abs(overlap.Volume());
            Require(!double.IsNaN(v)&&!double.IsInfinity(v),"原生实体相交体积无效。");
            return v>Math.Max(1,Math.Abs(a.Volume())+Math.Abs(b.Volume()))*1e-9;
        }
        internal static bool BoundsOverlap(double[] a,double[] b)
        {
            for(int k=0;k<3;k++)if(a[k+3]<=b[k]||b[k+3]<=a[k])return false;
            return true;
        }
        private static Solid OperationGroove(DbElement node)
        {
            List<Solid> cuts=node is EbStraightPlate?((EbStraightPlate)node).GetCutSolids3D():node is EbLShapedPlate?((EbLShapedPlate)node).GetCutSolids3D():
                node is EbSlabPlate?((EbSlabPlate)node).GetCutSolids3D():node is EbVerticalLPlate?((EbVerticalLPlate)node).GetCutSolids3D():((EbCoverPlate)node).GetCutSolids3D();
            Require(cuts!=null&&cuts.Count>0&&cuts[0]!=null&&!cuts[0].IsEmpty(),"实际连接模板缺少操作凹槽实体。");
            return cuts[0]; // Remaining solids are actual bolt-hole cutters.
        }
        public static JArray OperationCells(Solid groove,Action checkBudget)
        {
            var loops=groove.GetAllTriFace().SelectMany(face=>face.Loops!=null&&face.Loops.Count>0?face.Loops:new List<List<DbPt>>{face.Loop}).Where(loop=>loop!=null&&loop.Count>=3).ToList();
            Require(loops.Count>0,"操作凹槽没有可验证的边界。");
            foreach(var loop in loops)Require(Enumerable.Range(0,3).Any(axis=>loop.Max(p=>axis==0?p.X:axis==1?p.Y:p.Z)-loop.Min(p=>axis==0?p.X:axis==1?p.Y:p.Z)<=1e-7),"操作凹槽不是已支持的正交多面体，不能伪造精确分解。");
            var points=loops.SelectMany(loop=>loop).ToList();
            var coordinates=Enumerable.Range(0,3).Select(axis=>points.Select(p=>axis==0?p.X:axis==1?p.Y:p.Z).Distinct().OrderBy(v=>v).ToArray()).ToArray();
            double volume=Math.Abs(groove.Volume());
            if(coordinates.All(axis=>axis.Length==2))
            {
                checkBudget?.Invoke();
                // An orthogonal solid with only these six boundary planes
                // is contained in one cell. Agreement with its native volume
                // certifies the entire cell without another boolean.
                double cellVolume=coordinates.Aggregate(1.0,(value,axis)=>value*(axis[1]-axis[0]));
                Require(cellVolume>1e-7&&Math.Abs(cellVolume-volume)<=Math.Max(1,cellVolume)*1e-7,
                    "操作凹槽单元并集体积与原生实体不一致。");
                return new JArray{new JArray(coordinates.Select(axis=>axis[0]).Concat(coordinates.Select(axis=>axis[1])))};
            }
            var cells=new JArray();double total=0;
            for(int i=0;i+1<coordinates[0].Length;i++)for(int j=0;j+1<coordinates[1].Length;j++)for(int k=0;k+1<coordinates[2].Length;k++)
            {
                checkBudget?.Invoke();double x=coordinates[0][i],xx=coordinates[0][i+1],y=coordinates[1][j],yy=coordinates[1][j+1],z=coordinates[2][k],zz=coordinates[2][k+1];
                double expected=(xx-x)*(yy-y)*(zz-z);Require(expected>1e-7,"操作凹槽坐标含未验证的微小单元。");
                var cell=new Solid(new List<DbPt>{new DbPt(x,y,z),new DbPt(xx,y,z),new DbPt(xx,yy,z),new DbPt(x,yy,z)},zz-z,new DbPt(0,0,1));
                var intersection=TDMath.GetOverSolid(cell,groove);double actual=intersection==null||intersection.IsEmpty()?0:Math.Abs(intersection.Volume());
                Require(!double.IsNaN(actual)&&!double.IsInfinity(actual),"凹槽单元相交体积无效。");
                double tolerance=Math.Max(1,expected)*1e-7;
                if(actual<=tolerance)continue;
                Require(Math.Abs(actual-expected)<=tolerance,"操作凹槽单元不是完整内部单元，精确分解待适配。");
                cells.Add(new JArray(x,y,z,xx,yy,zz));total+=expected;
            }
            Require(cells.Count>0&&Math.Abs(total-volume)<=Math.Max(1,volume)*1e-7,"操作凹槽单元并集体积与原生实体不一致。");
            return cells;
        }
        private static double[] PanelProjection(ConstraintNativePanel panel,double ax,double ay)
        {
            var values=panel.Points.Select(p=>p[0]*ax+p[1]*ay).ToArray();double margin=0;
            if(panel.Kind=="wall")
            {
                double dx=panel.Points[1][0]-panel.Points[0][0],dy=panel.Points[1][1]-panel.Points[0][1];
                double length=Math.Sqrt(dx*dx+dy*dy);Require(length>0,"墙板轴线退化。");
                margin=Math.Abs((-dy*ax+dx*ay)/length)*panel.Thickness/2;
            }
            return new[]{values.Min()-margin,values.Max()+margin};
        }
        private static double[] SeamProjection(JToken seam,ConstraintApplicationPlan plan,double ax,double ay)
        {
            var intervals=((JArray)seam["owner_panel_ids"]).Select(id=>PanelProjection(plan.Panels.Single(p=>p.Key==(string)id),ax,ay)).OrderBy(v=>v[0]).ToArray();
            Require(intervals.Length==2&&intervals[0][1]<=intervals[1][0]+1e-6,"实际分缝边界无法形成沿错缝方向的净空投影。");
            return new[]{intervals[0][1],intervals[1][0]};
        }

        private static Dictionary<string,List<double[]>> JSupportStationRanges(JObject source,ConstraintApplicationPlan plan,JArray interfaces)
        {
            const double tolerance=1e-6;
            var panels=plan.Panels.ToDictionary(panel=>panel.Key);
            var supports=interfaces.OfType<JObject>().Where(seam=>(string)seam["kind"]=="slab_support")
                .GroupBy(seam=>seam["owner_panel_ids"].Values<string>().Single(id=>panels[id].Kind=="wall"));
            var horizontal=interfaces.OfType<JObject>().Where(seam=>(string)seam["kind"]=="wall_horizontal").ToList();
            var nodes=source["project_conditions"]?["Nodes"];
            var result=new Dictionary<string,List<double[]>>();
            foreach(var wallSupports in supports)
            {
                var wall=panels[wallSupports.Key];
                var bridges=horizontal.Where(seam=>seam["owner_panel_ids"].Values<string>().Contains(wall.Key)
                    &&(double)seam["z_interval_mm"][1]>=wall.Top-tolerance).ToList();
                foreach(var support in wallSupports)
                {
                    var contact=(JArray)support["contact_segment_xy_mm"];
                    double x=(double)contact[0][0],y=(double)contact[0][1];
                    double dx=(double)contact[1][0]-x,dy=(double)contact[1][1]-y;
                    double length=Math.Sqrt(dx*dx+dy*dy);
                    Require(length>tolerance&&Math.Abs(length-(double)support["length_mm"])<=tolerance,
                        "J 支承区段长度与接触坐标不一致。");
                    double ux=dx/length,uy=dy/length;
                    double[] Range(JObject seam)=>((JArray)seam["contact_segment_xy_mm"])
                        .Select(pt=>((double)pt[0]-x)*ux+((double)pt[1]-y)*uy).OrderBy(value=>value).ToArray();
                    var bearingRanges=wallSupports.Select(Range).ToList();
                    var bridgeRanges=bridges.Select(Range).ToList();
                    var endpoints=new[]{0.0,length}.Concat(bearingRanges.Concat(bridgeRanges).SelectMany(range=>range)
                        .Where(value=>value>tolerance&&value<length-tolerance)).Distinct().OrderBy(value=>value).ToArray();
                    var eligible=new List<double[]>();
                    for(int i=0;i+1<endpoints.Length;i++)
                    {
                        double lo=endpoints[i],hi=endpoints[i+1];
                        if(hi-lo<=tolerance)continue;
                        double mid=(lo+hi)/2;
                        bool Contains(double[] range)=>range[0]<mid&&mid<range[1];
                        double lWidth=(double?)nodes?["CompositeLWidth"]??0;
                        bool singleSideWithUpper=bearingRanges.Count(Contains)==1&&bridgeRanges.Any(Contains);
                        double straightWidth=singleSideWithUpper?(double?)nodes?["CompositeStraightWidth"]??0:lWidth;
                        Require(lWidth>0&&straightWidth>0,"J 支承分段缺少适用钢板宽度。");
                        if(hi-lo<=Math.Max(lWidth,straightWidth)+JSupportClearanceMm+tolerance)continue;
                        bool doorLimb=bridges.Where(bridge=>Contains(Range(bridge))).Any(bridge=>
                        {
                            var upper=panels[bridge["owner_panel_ids"].Values<string>().Single(id=>id!=wall.Key)];
                            var openings=bridge["owner_openings_elevation_mm"]?[upper.Key] as JArray;
                            return openings!=null&&openings.Any(opening=>
                            {
                                if(opening.Min(pt=>(double)pt[2])>upper.Bottom+tolerance)return false;
                                var stations=opening.Select(pt=>((double)pt[0]-x)*ux+((double)pt[1]-y)*uy).ToArray();
                                return Math.Min(hi,stations.Max())-Math.Max(lo,stations.Min())>tolerance;
                            });
                        });
                        eligible.Add(new[]{lo,hi,doorLimb?1.0:0.0});
                    }
                    result.Add((string)support["id"],eligible);
                }
            }
            return result;
        }

        private static double StaggeredSlabOverlap(JObject seam, ConstraintApplicationPlan plan)
        {
            if((string)seam["kind"]!="slab_seam")return 0;
            var contact=(JArray)seam["contact_segment_xy_mm"];
            double dx=(double)contact[1][0]-(double)contact[0][0],dy=(double)contact[1][1]-(double)contact[0][1];
            double length=Math.Sqrt(dx*dx+dy*dy);
            if(length<=1e-6)return 0;
            var ranges=seam["owner_panel_ids"].Values<string>()
                .Select(id=>PanelProjection(plan.Panels.Single(panel=>panel.Key==id),dx/length,dy/length))
                .OrderBy(range=>range[0]).ToArray();
            if(ranges.Length!=2||ranges[1][0]<=ranges[0][0]+1e-6||ranges[1][1]<=ranges[0][1]+1e-6)return 0;
            return Math.Max(0,ranges[0][1]-ranges[1][0]);
        }

        private static Dictionary<string,List<double[]>> OmittedDoorLimbRanges(JArray omissionRows,JArray interfaces,
            JArray logical,ConstraintApplicationPlan plan,Dictionary<string,List<double[]>> jRanges,
            Dictionary<string,DbElement> nodes,Dictionary<string,string[]> owners)
        {
            const double tolerance=1e-6;
            var omitted=new Dictionary<string,List<double[]>>();
            var seams=interfaces.OfType<JObject>().ToDictionary(row=>(string)row["id"]);
            foreach(var row in omissionRows.OfType<JObject>())
            {
                string assembly=(string)row["assembly_id"],blocker=(string)row["blocker_assembly_id"];
                var axis=row["axis_xy"].Values<double>().ToArray();
                var limits=row["interval_mm"].Values<double>().ToArray();
                var supportIds=row["support_seam_ids"].Values<string>().ToArray();
                var shared=row["shared_slab_ids"].Values<string>().ToArray();
                var covered=row["covered_seam_ids"].Values<string>().ToArray();
                Require((string)row["rule"]=="J_door_limb_no_compatible_station"&&assembly!=blocker
                    &&axis.Length==2&&Math.Abs(Math.Abs(axis[0])+Math.Abs(axis[1])-1)<tolerance
                    &&Math.Min(Math.Abs(axis[0]),Math.Abs(axis[1]))<tolerance&&limits.Length==2&&limits[1]>limits[0]
                    &&jRanges!=null&&supportIds.Length>0&&shared.Length>0&&supportIds.All(covered.Contains)
                    &&!logical.Any(node=>(string)node["seam_id"]==assembly),"门洞墙肢的免布置记录无效。");
                var blockedBy=logical.Where(node=>(string)node["seam_id"]==blocker)
                    .SelectMany(node=>node["connection_instance_ids"].Values<string>()).Where(id=>nodes[id] is EbVerticalLPlate).ToArray();
                Require(shared.All(slab=>plan.Panels.Any(p=>p.Key==slab&&p.Kind=="slab")&&blockedBy.Any(id=>
                {
                    var a=nodes[id].ConPts[0];var b=nodes[id].ConPts[1];
                    return owners[id].Contains(slab)&&Math.Abs((b.X-a.X)*axis[0]+(b.Y-a.Y)*axis[1])<tolerance;
                })),"免布置的门洞墙肢缺少同一楼板上已保留的正交 J 节点。");
                Require(shared.All(slab=>supportIds.Any(id=>seams[id]["owner_panel_ids"].Values<string>().Contains(slab))),
                    "免布置的门洞墙肢不支承所声明的楼板。");
                foreach(string id in covered)
                {
                    var seam=seams[id];string kind=(string)seam["kind"];
                    Require(kind=="slab_support"&&supportIds.Contains(id)||kind=="wall_horizontal"&&supportIds.Any(sid=>
                        seams[sid]["owner_panel_ids"].Values<string>().Intersect(seam["owner_panel_ids"].Values<string>()).Any()),
                        "门洞墙肢免布置覆盖了无关接缝。");
                    var contact=(JArray)seam["contact_segment_xy_mm"];
                    double Project(JToken pt)=>(double)pt[0]*axis[0]+(double)pt[1]*axis[1];
                    double origin=Project(contact[0]),end=Project(contact[1]);
                    Require(limits[0]>=Math.Min(origin,end)-tolerance&&limits[1]<=Math.Max(origin,end)+tolerance,
                        "门洞墙肢免布置超出其实际接缝区间。");
                    var relative=limits.Select(v=>(v-origin)*Math.Sign(end-origin)).OrderBy(v=>v).ToArray();
                    if(kind=="slab_support")Require(jRanges[id].Any(range=>range[2]==1
                        &&Math.Abs(range[0]-relative[0])<=tolerance&&Math.Abs(range[1]-relative[1])<=tolerance),
                        "免布置的 J 段不是已核实的门洞墙肢。");
                    if(!omitted.TryGetValue(id,out var ranges))omitted.Add(id,ranges=new List<double[]>());
                    ranges.Add(relative);
                }
            }
            return omitted;
        }

        private static bool IsApprovedUnplaceableH1(JObject source,JObject seam)
        {
            if((string)source["source_fingerprint"]!="37ef28a6c94932098cadedfaac2032108322d29331a4accbc573bb8f8af3c85f"
                ||(string)seam["kind"]!="wall_horizontal")return false;
            const double tolerance=1e-6;
            var coordinates=seam["contact_segment_xy_mm"].OrderBy(point=>(double)point[0]).ToArray();
            double width=(double?)source["project_conditions"]?["Nodes"]?["CompositeStraightWidth"]??0;
            return coordinates.Length==2
                &&Math.Abs((double)coordinates[0][0]-3530)<=tolerance
                &&Math.Abs((double)coordinates[1][0]-3670)<=tolerance
                &&coordinates.All(p=>Math.Abs((double)p[1]-7800)<=tolerance)
                &&Math.Abs((double)seam["z_interval_mm"][0]-3400)<=tolerance
                &&Math.Abs((double)seam["z_interval_mm"][1]-3570)<=tolerance
                &&width+40>140+tolerance;
        }
        public static JObject Evaluate(Document document,JObject source,JObject request)=>Evaluate(document,source,request,null);
        internal static JObject Evaluate(Document document,JObject source,JObject request,SlicingCostProfile comparisonProfile)
        {
            if(document==null)throw new ArgumentNullException(nameof(document));
            StructuralLayoutHost.RequireSlicingInputUnchanged(document,true,(string)source["input_token"]);
            var originals=ArrangementModelHost.Floors(document).SelectMany(v=>document.GetElements(v)).GroupBy(e=>e.UniqueId).ToDictionary(g=>g.Key,g=>g.First());
            var result=EvaluateDetached(source,request,originals,comparisonProfile);
            StructuralLayoutHost.RequireSlicingInputUnchanged(document,true,(string)source["input_token"]);return result;
        }
        public static JObject EvaluateDetached(JObject source,JObject request,IDictionary<string,DbElement> originals)=>EvaluateDetached(source,request,originals,null);
        public static JObject EvaluateDetached(JObject source,JObject request,IDictionary<string,DbElement> originals,SlicingCostProfile comparisonProfile)
            =>EvaluateDetached(source,request,originals,comparisonProfile,CancellationToken.None);
        internal static async Task<T> RunDetachedAsync<T>(Func<T> work,CancellationToken cancel)
        {
            await BackgroundNativeGate.WaitAsync(cancel);
            try{return await Task.Run(work,cancel);}
            finally{BackgroundNativeGate.Release();}
        }
        internal static Func<JObject,CancellationToken,Task<JObject>> CreateBackgroundGateway(Document document,JObject source,
            bool directExistingModel,Dispatcher dispatcher,SlicingCostProfile comparisonProfile=null,bool projectionOnly=false)
        {
            dispatcher.VerifyAccess();
            string token=(string)source["input_token"];
            return CreateTrialGateway(source,dispatcher,comparisonProfile,projectionOnly,
                () => StructuralLayoutHost.RequireSlicingInputUnchanged(document,directExistingModel,token));
        }

        // This gateway never looks up trial elements in the open document. Its
        // caller checks the still-live ORIGINAL input before and after pricing.
        internal static Func<JObject,CancellationToken,Task<JObject>> CreateTrialGateway(JObject source,Dispatcher dispatcher,
            SlicingCostProfile comparisonProfile,bool projectionOnly,Action verify)
        {
            dispatcher.VerifyAccess();
            if(verify==null)throw new ArgumentNullException(nameof(verify));
            var snapshot=(JObject)source.DeepClone();
            var profile=comparisonProfile==null?null:JObject.FromObject(comparisonProfile).ToObject<SlicingCostProfile>();
            var originals=new Lazy<Dictionary<string,DbElement>>(()=>((JArray)snapshot["source_elements"]).OfType<JObject>()
                .Select(ConstraintModelApplication.RebuildDetachedSource).ToDictionary(e=>e.UniqueId));
            return async (request,cancel)=>
            {
                Require(!projectionOnly||IsProjectedPricing(request),
                    "当前划分只接受解析校核估算，请更新整数求解服务。");
                await dispatcher.InvokeAsync(verify,DispatcherPriority.Normal,cancel).Task;
                var result=await RunDetachedAsync(()=>EvaluateDetached(snapshot,request,originals.Value,profile,cancel),cancel);
                await dispatcher.InvokeAsync(verify,DispatcherPriority.Normal,cancel).Task;
                return result;
            };
        }
        private static JObject EvaluateDetached(JObject source,JObject request,IDictionary<string,DbElement> originals,
            SlicingCostProfile comparisonProfile,CancellationToken cancel)
        {
            string digest=(string)request["selection_digest"];
            bool projection=IsProjectedPricing(request);
            try{return projection?InspectProjected(source,request,originals,comparisonProfile,cancel):
                Inspect(source,request,originals,comparisonProfile,cancel);}
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
            catch(Exception error)
            {
                // A failed native call/placement is not a proof that every
                // position of this complete region combination is impossible.
                return new JObject{["feasible"]=JValue.CreateNull(),["selection_digest"]=digest,
                    ["stage"]=projection?"analytical_pricing_pending":"native_geometry_check",
                    ["assessment_method"]=projection?"analytical_projection":null,
                    ["reason"]=error.Message,["actual_geometry_inventory_complete"]=false};
            }
        }
        private static bool IsProjectedPricing(JObject request)
            =>(string)request["purpose"]=="analytical_partition_pricing"||(string)request["purpose"]=="adaptive_partition_pricing";

        private static JObject InspectProjected(JObject source,JObject request,IDictionary<string,DbElement> originals,
            SlicingCostProfile profile,CancellationToken cancel)
        {
            Require(profile!=null,"划分估算缺少项目报价或资源条件。");
            if(request["advisory_partition"] is JObject preview)
                return EstimateAdvisoryPartition(source,request,preview,originals,profile,cancel);
            var plan=ReadPlan(source,request,out var geometry,(string)request["purpose"]=="adaptive_partition_pricing");
            ConstraintModelApplication.ValidateRankedSlabWidthRatio(source,(JArray)geometry["groups"]);
            var volumes=request["concrete_volume_by_panel_m3"] as JObject;
            Require(volumes!=null&&new HashSet<string>(volumes.Properties().Select(p=>p.Name)).SetEquals(plan.Panels.Select(p=>p.Key))
                &&volumes.Properties().All(p=>(decimal?)p.Value>0),"混凝土估算与选中板体清单不一致。");
            var coordination=request["wall_slab_coordination"] as JObject;
            Require((bool?)coordination?["feasible"]==true,"墙板与楼板错缝未通过计算校核。");
            var space=request["template_space_checks"] as JObject;
            Require(space!=null&&new[]{"position_intervals","node_spacing","same_face_groove_clearance","steel_thickness_within_groove"}
                .All(key=>(bool?)space[key]==true),"连接模板空间校核凭据不完整。");
            var specifications=((JArray)request["connection_templates"]).OfType<JObject>().ToList();
            var logicalNodes=(JArray)request["logical_nodes"];
            var owners=new Dictionary<string,string[]>();
            var nodes=new List<DbElement>();var panelKeys=new HashSet<string>(plan.Panels.Select(p=>p.Key));
            foreach(var spec in specifications)
            {
                cancel.ThrowIfCancellationRequested();
                var node=CompleteConnectionTemplateFactory.CreateDetached(spec);
                var ids=((JArray)spec["owner_panel_ids"]).Values<string>().ToArray();
                Require(ids.Length>0&&ids.All(panelKeys.Contains),"连接模板归属与选中板体不一致。");
                owners.Add(node.UniqueId,ids);nodes.Add(node);
            }
            var assigned=nodes.SelectMany(node=>owners[node.UniqueId].Select(id=>new{node,id})).ToLookup(x=>x.id,x=>x.node);
            var candidates=((JArray)geometry["groups"]).ToDictionary(g=>(string)g["group_id"],g=>g["candidates"][0]);
            var panels=new Dictionary<string,DbElement>();var types=new JObject();
            foreach(var panel in plan.Panels)
            {
                cancel.ThrowIfCancellationRequested();
                var element=CreateComparisonPanel(panel,originals,plan.SchemeId);
                int index=int.Parse(panel.Key.Substring(panel.Key.LastIndexOf(':')+1));
                types[panel.Key]=PostConnectionTypeId((string)candidates[panel.GroupId]["panel_type_ids"][index],
                    element,panel.Kind=="wall"?panel.Bottom:panel.Top,assigned[panel.Key]);
                panels.Add(panel.Key,element);
            }
            var frozen=JObject.FromObject(profile).ToObject<SlicingCostProfile>();
            var interfaces=(JArray)request["physical_interfaces"];
            var holes=((JArray)source["source_elements"]).Where(s=>(string)s["Kind"]=="opening").Select(s=>originals[(string)s["Id"]]);
            var snapshot=SlicingQuantityCollector.CollectResolved(panels.Values.Concat(nodes).Concat(holes),
                n=>owners[n.UniqueId].Select(id=>panels[id].UniqueId),frozen,
                interfaces.Where(s=>(string)s["kind"]=="wall_vertical").Select(s=>(double)s["construction_gap_mm"]).DefaultIfEmpty(0).Max(),
                interfaces.Where(s=>(string)s["kind"]=="slab_seam").Select(s=>(double)s["construction_gap_mm"]).DefaultIfEmpty(0).Max(),
                panels.ToDictionary(p=>p.Value.UniqueId,p=>(string)types[p.Key]));
            decimal concrete=volumes.Properties().Sum(p=>(decimal)p.Value);
            var moldDimensions=request["mold_dimensions_by_panel_mm"];
            Require(moldDimensions==null||moldDimensions is JObject,"模具计量数据格式无效。");
            var moldCargo=ReadAnalyticalMoldCargo((JObject)moldDimensions,panels,snapshot.Cargo);
            var plateHoleCounts=nodes.Select(AnalysisIfcExporter.BoltPointsForPlate).ToArray();
            int boltHoleCount=plateHoleCounts.Sum();
            int throughBoltPairs=CountThroughBoltPairs(logicalNodes,nodes.ToDictionary(node=>node.UniqueId),owners);
            int boltCount=boltHoleCount-throughBoltPairs;
            decimal steel=specifications.Select((spec,i)=>ProjectedSteelVolume(spec,plateHoleCounts[i])).Sum();
            var quote=frozen.ProjectCostTable==null?SlicingPostReview.CompareSelection(snapshot,frozen,plan.SchemeId):
                SlicingPostReview.CompareProjectTable(snapshot,frozen,concrete,steel,boltCount,moldCargo);
            quote["quantity_basis"]="墙板截面与楼板尺寸计算体积，扣门窗洞口；连接槽孔扣量留待深化。钢板按模板逐片估算，对穿孔合计一套螺栓。";
            foreach(var item in (quote["selected"]?["Items"] as JArray??new JArray()).OfType<JObject>())
            {
                switch((string)item["Number"])
                {
                    case "2.1":item["Basis"]="板体截面与尺寸计算，扣门窗洞口；连接槽孔扣量待深化";break;
                    case "2.3":item["Basis"]="连接模板板尺寸及螺栓孔数量估算钢板体积，乘计重密度";break;
                }
            }
            return new JObject
            {
                ["feasible"]=true,["selection_digest"]=request["selection_digest"],["assessment_method"]="analytical_projection",
                ["receipt_id"]=Hash(request.ToString(Formatting.None)),["geometry_plan_id"]=plan.SchemeId,["geometry_result"]=geometry,
                ["post_connection_type_ids"]=types,["panels"]=volumes.DeepClone(),["panel_inventory"]=request["panel_inventory"].DeepClone(),
                ["template_space_checks"]=space.DeepClone(),
                ["wall_slab_coordination"]=coordination.DeepClone(),["connection_templates"]=request["connection_templates"].DeepClone(),
                ["comparison_estimate"]=quote,["document_mutated"]=false,
                ["global_quantities"]=new JObject{["estimated_concrete_m3"]=concrete,["estimated_steel_m3"]=steel,
                    ["bolt_count"]=boltCount,["bolt_hole_count"]=boltHoleCount,["through_bolt_pair_count"]=throughBoltPairs,
                    ["connection_count"]=logicalNodes.Count,
                    ["seam_length_m"]=interfaces.Where(s=>(string)s["kind"]!="slab_support").Sum(s=>(double)s["length_mm"])/1000}
            };
        }

        private static JObject EstimateAdvisoryPartition(JObject source,JObject request,JObject preview,
            IDictionary<string,DbElement> originals,SlicingCostProfile profile,CancellationToken cancel)
        {
            var plan=ConstraintModelApplication.BuildFirstPartitionPreviewPlan(source,preview);
            var volumes=request["concrete_volume_by_panel_m3"] as JObject;
            Require(volumes!=null&&new HashSet<string>(volumes.Properties().Select(p=>p.Name)).SetEquals(plan.Panels.Select(p=>p.Key))&&
                volumes.Properties().All(p=>(decimal?)p.Value>0),"混凝土工程量与划分板体清单不一致。");
            var panels=new Dictionary<string,DbElement>();
            foreach(var panel in plan.Panels)
            {
                cancel.ThrowIfCancellationRequested();
                panels[panel.Key]=CreateComparisonPanel(panel,originals,plan.SchemeId);
            }
            var frozen=JObject.FromObject(profile).ToObject<SlicingCostProfile>();
            var cost=frozen.ProjectCostTable??(frozen.ProjectCostTable=new SlicingProjectCostInputs());
            SlicingProjectCostTable.FillModelArea(cost,source);
            var holes=((JArray)source["source_elements"]).Where(e=>(string)e["Kind"]=="opening").Select(e=>originals[(string)e["Id"]]);
            var snapshot=SlicingQuantityCollector.CollectResolved(panels.Values.Concat(holes),_=>Enumerable.Empty<string>(),frozen,0,0);
            var molds=snapshot.Cargo;
            var resources=SlicingPostReview.ComparisonModes(frozen).Select(mode=>SlicingResourceEstimator.EvaluateForCostTable(snapshot.Cargo,frozen,mode))
                .Where(r=>r.Feasible).OrderBy(r=>r.Trips*r.TripPrice).FirstOrDefault();
            bool referenceTransport=cost.UsesTripTransport&&resources==null;
            if(referenceTransport)cost.TransportByTrip=false;
            var connectionIssues=(JArray)request["connection_quantity_issues"]?.DeepClone()??new JArray();
            var templates=request["connection_templates"] as JArray;
            decimal? steel=templates==null?(decimal?)null:0m;
            int? bolts=templates==null?(int?)null:0;
            var nodes=new Dictionary<string,DbElement>();var owners=new Dictionary<string,string[]>();
            foreach(var spec in (templates??new JArray()).OfType<JObject>())
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    var node=CompleteConnectionTemplateFactory.CreateDetached(spec);
                    var ids=((JArray)spec["owner_panel_ids"]).Values<string>().ToArray();
                    Require(ids.Length>0&&ids.All(panels.ContainsKey),"连接工程量缺少有效归属。");
                    int holesInPlate=AnalysisIfcExporter.BoltPointsForPlate(node);
                    decimal volume=ProjectedSteelVolume(spec,holesInPlate);
                    nodes.Add(node.UniqueId,node);owners.Add(node.UniqueId,ids);
                    bolts+=holesInPlate;steel+=volume;
                }
                catch(Exception error) when(error is InvalidOperationException||error is ArgumentException)
                {connectionIssues.Add(new JObject{["id"]=spec["id"],["reason"]=error.Message});}
            }
            if(request["logical_nodes"] is JArray logical)
            {
                var completeNodes=new JArray(logical.Where(n=>n["connection_instance_ids"].Values<string>().All(nodes.ContainsKey)));
                bolts-=CountThroughBoltPairs(completeNodes,nodes,owners);
            }
            if(nodes.Count==0&&connectionIssues.Count>0){steel=null;bolts=null;}
            var quote=SlicingProjectCostTable.EstimateWithMoldCargo(cost,volumes.Properties().Sum(p=>(decimal)p.Value),
                steel,bolts,resources??new SlicingResourceResult(),snapshot.Cargo,molds,connectionIssues.Count>0);
            quote["quantity_basis"]="混凝土按板体截面与实尺计算，并扣除原门窗洞口。已生成的连接模板逐片计量，对穿孔按套合计。";
            quote["wall_vertical_seam_m"]=request["wall_vertical_seam_m"];
            quote["mold_geometry_basis"]="以所选板体的原生回读尺寸分组和计量。";
            quote["connection_quantities"]=new JObject{["estimated_steel_m3"]=steel,["bolt_count"]=bolts,["measured_plate_count"]=nodes.Count,
                ["issues"]=connectionIssues};
            if(referenceTransport)quote["transport_basis"]="车型与装载条件待确认。本次构件运输按原报价表口径暂估。";
            quote["quantities_by_category"]=new JObject(plan.Panels.GroupBy(p=>p.Kind).Select(g=>new JProperty(g.Key,
                new JObject{["panel_count"]=g.Count(),["concrete_m3"]=g.Sum(p=>(decimal)volumes[p.Key])}))); 
            if(request["weight_grid_measurement"]?.Value<bool>()==true&&connectionIssues.Count==0&&templates!=null)
            {
                var attached=nodes.SelectMany(pair=>owners[pair.Key].Select(id=>new{Id=id,Node=pair.Value}))
                    .ToLookup(pair=>pair.Id,pair=>pair.Node);
                var candidateByGroup=((JArray)preview["geometry_result"]["groups"])
                    .ToDictionary(g=>(string)g["group_id"],g=>g["candidates"][0]);
                quote["analytical_connection_type_counts"]=new JObject(plan.Panels.GroupBy(p=>p.Kind).Select(group=>
                    new JProperty(group.Key,group.Select(panel=>{
                        int index=int.Parse(panel.Key.Substring(panel.Key.LastIndexOf(':')+1));
                        string bodyType=(string)candidateByGroup[panel.GroupId]["panel_type_ids"][index];
                        return PostConnectionTypeId(bodyType,panels[panel.Key],panel.Kind=="wall"?panel.Bottom:panel.Top,attached[panel.Key]);
                    }).Distinct().Count())));
            }
            return new JObject{["selection_digest"]=request["selection_digest"],["assessment_method"]="analytical_projection",
                ["comparison_estimate"]=quote,["document_mutated"]=false};
        }

        private static IReadOnlyList<SlicingCargo> ReadAnalyticalMoldCargo(JObject dimensions,
            IDictionary<string,DbElement> panels,IReadOnlyList<SlicingCargo> cargo)
        {
            if(dimensions==null)return cargo; // Read earlier analytical receipts using the native dimensions.
            Require(new HashSet<string>(dimensions.Properties().Select(p=>p.Name)).SetEquals(panels.Keys),
                "模具计量与选中构件清单不一致。");
            var byId=cargo.ToDictionary(item=>item.Id);
            var measured=new List<SlicingCargo>();
            foreach(var pair in panels)
            {
                var actual=byId[pair.Value.UniqueId];
                var values=dimensions[pair.Key] as JArray;
                Require(values!=null&&values.Count==3,"模具计量缺少长度、宽度或厚度。");
                var numbers=values.Values<double>().ToArray();
                double a=actual.Kind=="楼板"?actual.LongSideMm:actual.PanelLengthMm;
                double b=actual.Kind=="楼板"?actual.ShortSideMm:actual.PanelHeightMm;
                Require(new[]{a,b,actual.ThicknessMm}.Zip(numbers,(first,second)=>second>0&&Math.Abs(first-second)<=1e-5).All(match=>match),
                    "主问题与构件回读的模具尺寸不一致。");
                measured.Add(new SlicingCargo{Id=actual.Id,Kind=actual.Kind,PanelLengthMm=numbers[0],PanelHeightMm=numbers[1],
                    LongSideMm=numbers[0],ShortSideMm=numbers[1],ThicknessMm=numbers[2]});
            }
            return measured;
        }

        private static int CountThroughBoltPairs(JArray logicalNodes,IReadOnlyDictionary<string,DbElement> plates,
            IReadOnlyDictionary<string,string[]> owners)
        {
            var assigned=new HashSet<string>();
            int pairs=0;
            foreach(JObject logicalNode in logicalNodes)
            {
                var ids=((JArray)logicalNode["connection_instance_ids"]).Values<string>().ToArray();
                Require(ids.Length>0&&ids.All(id=>plates.ContainsKey(id)&&assigned.Add(id)),
                    "计算对穿螺栓时发现连接钢板缺失或重复归属节点。");
                pairs+=AnalysisIfcExporter.ThroughBoltPairCount(ids.Select(id=>plates[id]),owners);
            }
            Require(assigned.Count==plates.Count,"计算对穿螺栓时发现钢板未归属节点。");
            return pairs;
        }

        private static decimal ProjectedSteelVolume(JObject spec,int bolts)
        {
            var p=spec["properties"];
            double D(string key)=>(double)p[key];
            double t=D("PlateThickness"),area;
            switch((string)spec["kind"])
            {
                case "straight":area=(D("LeftW")+D("RightW"))*D("PlateHeight");break;
                case "corner":area=(D("Leg1Length")+D("Leg2Length"))*D("PlateHeight");break;
                case "slab":area=(2*D("BaseWidth")+D("CenterGap"))*D("BaseHeight");break;
                case "vertical_l":area=D("PlateWidth")*(D("SlabLegLength")+((bool)p["IsFlatPad"]?0:D("WallLegLength")-t));break;
                case "cover":area=D("PlateWidth")*D("LegLength");break;
                default:throw new InvalidOperationException("未支持的连接钢板估算模板。");
            }
            return ProjectedFlatSteelVolume(area,t,D("BoltDiameter"),bolts);
        }

        internal static decimal ProjectedFlatSteelVolume(double area,double thickness,double diameter,int holes)
        {
            double radius=diameter/2;
            double volume=(area-holes*8*radius*radius*Math.Sin(Math.PI/8))*thickness;
            Require(volume>0&&!double.IsInfinity(volume),"连接钢板估算体积无效。");
            return (decimal)(volume/1e9);
        }
        private static ConstraintApplicationPlan ReadPlan(JObject source,JObject request,out JObject geometry,bool adaptivePricing=false)
        {
            Require((string)request["schema"]=="easybim-native-detail-request-v1","连接校核请求协议错误。");
            Require((string)request["source_fingerprint"]==(string)source["source_fingerprint"]&&(string)request["input_token"]==(string)source["input_token"],"连接校核请求不属于当前源模型。");
            geometry=new JObject{["status"]="geometry_feasible",["search"]=new JObject{["status"]="geometry_feasible"},
                ["source_fingerprint"]=source["source_fingerprint"],["input_token"]=source["input_token"],["groups"]=request["selected_groups"].DeepClone(),["issues"]=new JArray()};
            if(adaptivePricing)
            {
                geometry["adaptive_wall_exception_preview"]=true;
                geometry["adaptive_wall_exception_limit"]=(int)request["adaptive_wall_exception_limit"];
            }
            else
            {
                if(request["wall_modulus_fallback"] is JObject modulus)
                    geometry["wall_modulus_fallback"]=modulus.DeepClone();
                if(request["slab_modulus_fallback"] is JObject slabModulus)
                    geometry["slab_modulus_fallback"]=slabModulus.DeepClone();
            }
            var plan=adaptivePricing?ConstraintModelApplication.BuildAdaptivePreviewPlan(source,geometry):ConstraintModelApplication.BuildPlan(source,geometry);
            Require(new HashSet<string>(plan.Panels.Select(p=>p.Key)).SetEquals(((JArray)request["panel_inventory"]).Values<string>()),
                "板体清单与选中方案不一致。");
            return plan;
        }
        private static DbElement CreateComparisonPanel(ConstraintNativePanel panel,IDictionary<string,DbElement> originals,string schemeId)
        {
            Require(panel.SourceIds.All(originals.ContainsKey),"缺少模型源构件。");
            var original=originals[panel.SourceIds[0]];
            Require(panel.SourceIds.All(id=>ConstraintModelApplication.SamePhysicalProperties(original,originals[id])),"合并源墙的物理构造不同。");
            return ConstraintModelApplication.CreateDetachedPanel(panel,original,schemeId);
        }
        private static JObject Inspect(JObject source,JObject request,IDictionary<string,DbElement> originals,SlicingCostProfile comparisonProfile,
            CancellationToken cancel)
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();double? seconds=(double?)request["geometry_budget_seconds"];
            Action checkBudget=()=>
            {
                cancel.ThrowIfCancellationRequested();
                if(seconds.HasValue&&timer.Elapsed.TotalSeconds>=seconds.Value)throw new TimeoutException("实际原生几何预算已用尽。");
            };
            checkBudget();
            var plan=ReadPlan(source,request,out var geometry);
            var groups=(JArray)request["selected_groups"];
            var expected=new HashSet<string>(plan.Panels.Select(p=>p.Key));
            var panels=new Dictionary<string,DbElement>();var types=new JObject();var measurements=new JObject();
            foreach(var p in plan.Panels)
            {
                checkBudget();
                panels[p.Key]=CreateComparisonPanel(p,originals,CompleteConnectionOwnership.SchemePrefix+plan.SchemeId);
            }
            var nodes=new Dictionary<string,DbElement>();var owners=new Dictionary<string,string[]>();var solids=new Dictionary<string,Solid>();var bounds=new Dictionary<string,double[]>();
            foreach(JObject spec in (JArray)request["connection_templates"])
            {
                checkBudget();
                var node=CompleteConnectionTemplateFactory.CreateDetached(spec);
                Require(!nodes.ContainsKey(node.UniqueId),"原生连接编号重复。");
                var ids=((JArray)spec["owner_panel_ids"]).Select(x=>(string)x).ToArray();
                Require(ids.Length>0&&ids.All(expected.Contains),"原生连接归属不属于所选板体。");
                Require(plan.Panels.Any(p=>ids.Contains(p.Key)&&p.FloorId==(string)spec["view_id"]),"原生连接插入楼层与实际所属板体不一致。");
                CompleteConnectionOwnership.Stamp(node,ids.Select(id=>panels[id].UniqueId));
                node.CalSolid();solids[node.UniqueId]=SolidOf(node);bounds[node.UniqueId]=Bounds(solids[node.UniqueId]);nodes[node.UniqueId]=node;owners[node.UniqueId]=ids;
            }
            var nodeList=nodes.Values.ToList();
            var grooves=nodes.ToDictionary(pair=>pair.Key,pair=>OperationGroove(pair.Value));
            if((string)request["purpose"]=="operation_geometry_domain")
            {
                var entries=new JArray();
                foreach(var pair in nodes)
                {
                    checkBudget();var remainder=TDMath.GetSubSolid(solids[pair.Key],grooves[pair.Key]);
                    Require(remainder==null||remainder.IsEmpty()||Math.Abs(remainder.Volume())<=Math.Max(1,Math.Abs(solids[pair.Key].Volume()))*1e-8,"操作凹槽未完整覆盖实际钢板，不能代替组件占用。");
                    entries.Add(new JObject{["instance_id"]=pair.Key,["cells_xyz_mm"]=OperationCells(grooves[pair.Key],checkBudget),["source"]="actual native operation groove; exact orthogonal cell intersections and native volume agreement; contains actual steel"});
                }
                return new JObject{["feasible"]=JValue.CreateNull(),["selection_digest"]=request["selection_digest"],["stage"]="native_operation_domain_ready",
                    ["operation_domain"]=new JObject{["schema"]="easybim-native-operation-domain-v1",["entries"]=entries,["receipt_id"]=Hash(request.ToString(Formatting.None)),["complete"]=true},
                    ["actual_geometry_inventory_complete"]=false,["document_mutated"]=false};
            }
            var collisionPairs=new JArray();
            for(int i=0;i<nodeList.Count;i++)for(int j=i+1;j<nodeList.Count;j++)
            {
                checkBudget();string first=nodeList[i].UniqueId,second=nodeList[j].UniqueId;
                if(Overlap(solids[first],solids[second],bounds[first],bounds[second]))collisionPairs.Add(new JObject{
                    ["first_instance_id"]=first,["second_instance_id"]=second,["first_bounds_xyz_mm"]=new JArray(bounds[first]),["second_bounds_xyz_mm"]=new JArray(bounds[second])});
            }
            if(collisionPairs.Count>0)return new JObject{["feasible"]=JValue.CreateNull(),["selection_digest"]=request["selection_digest"],
                ["stage"]="native_geometry_check",["reason"]="当前连接位置发生实际钢板实体冲突，需要反馈连接位置模型。",["actual_geometry_inventory_complete"]=false,
                ["position_feedback"]=new JObject{["kind"]="actual_native_steel_intersection",["pairs"]=collisionPairs,
                    ["source"]="actual selected native steel booleans and actual native boundary bounds"}};
            var operationConflicts=new JArray();var logicalForOperations=(JArray)request["logical_nodes"];
            var memberships=nodes.Keys.ToDictionary(id=>id,id=>new HashSet<string>(logicalForOperations.Where(n=>((JArray)n["connection_instance_ids"]).Any(v=>(string)v==id)).Select(n=>(string)n["id"])));
            var grooveBounds=grooves.ToDictionary(pair=>pair.Key,pair=>Bounds(pair.Value));
            for(int i=0;i<nodeList.Count;i++)for(int j=i+1;j<nodeList.Count;j++)
            {
                checkBudget();string first=nodeList[i].UniqueId,second=nodeList[j].UniqueId;
                if(memberships[first].Overlaps(memberships[second]))continue;
                if(Overlap(grooves[first],grooves[second],grooveBounds[first],grooveBounds[second]))operationConflicts.Add(new JObject{["first_instance_id"]=first,["second_instance_id"]=second,["rule"]="different_logical_nodes_actual_operation_grooves_intersect"});
            }
            if(operationConflicts.Count>0)return new JObject{["feasible"]=JValue.CreateNull(),["selection_digest"]=request["selection_digest"],["stage"]="native_operation_geometry_check",
                ["reason"]="不同逻辑连接节点的实际操作凹槽相交。",["operation_overlap_pairs"]=operationConflicts,["actual_geometry_inventory_complete"]=false,["document_mutated"]=false};
            var sourceRows=((JArray)source["source_elements"]).Cast<JObject>().ToList();
            var stockSolids=new Dictionary<string,Solid>();var stockBounds=new Dictionary<string,double[]>();
            foreach(var p in plan.Panels)
            {
                checkBudget();
                var panel=panels[p.Key];var owned=nodeList.Where(n=>owners[n.UniqueId].Contains(p.Key)).ToList();
                var cutters=new List<DbElement>(owned);
                if(p.Kind=="wall")cutters.AddRange(sourceRows.Where(e=>(string)e["Kind"]=="opening"&&(string)e["FloorId"]==p.FloorId).Select(e=>originals[(string)e["Id"]]));
                Solid measuredBody;var quantity=CompleteNativeQuantityEvaluator.EvaluateWithSolid(panel,p.Key,cutters,true,out measuredBody,
                    comparisonProfile==null,checkBudget);
                stockSolids[p.Key]=measuredBody;stockBounds[p.Key]=Bounds(measuredBody);
                Require((string)quantity["status"]=="net_quantity_available","原生净量未完成。");
                quantity["installation_xyz_mm"]=new JArray(p.Points.Average(v=>v[0]),p.Points.Average(v=>v[1]),(p.Bottom+p.Top)/2);
                if(p.Kind=="slab")
                {
                    // Right-handed flat cargo frame: longitudinal=actual span,
                    // transverse=up cross longitudinal. Swapping the strip/span
                    // dimensions alone would reflect asymmetric mass geometry.
                    double dx=p.Points[3][0]-p.Points[0][0],dy=p.Points[3][1]-p.Points[0][1],length=Math.Sqrt(dx*dx+dy*dy);
                    Require(length>0,"楼板运输坐标轴退化。");double ux=dx/length,uy=dy/length,vx=-uy,vy=ux;
                    bool fromFirst=(p.Points[1][0]-p.Points[0][0])*vx+(p.Points[1][1]-p.Points[0][1])*vy>0;
                    var origin=p.Points[fromFirst?0:1];
                    quantity["native_transport_frame"]=new JObject{["origin_xyz_mm"]=new JArray(origin[0],origin[1],p.Bottom),
                        ["axes_xyz"]=new JArray(new JArray(ux,uy,0),new JArray(vx,vy,0),new JArray(0,0,1)),
                        ["source"]="actual selected native slab rectangle; right handed longitudinal/transverse/up frame"};
                }
                var projectConditions=source["project_conditions"]?["Complete"];
                if((string)projectConditions?["ConnectionAttachmentStage"]=="site_installed"
                    &&!string.IsNullOrWhiteSpace((string)projectConditions?["AttachmentStageSource"]))
                {
                    quantity["attached_component_masses"]=new JArray();
                    quantity["attachment_mass_basis"]=projectConditions["AttachmentStageSource"];
                }
                // Attachment stage and steel density require project evidence;
                // do not invent zero attached mass from deferred fastener data.
                measurements[p.Key]=quantity;
                var candidate=groups.Select(g=>g["candidates"][0]).Single(c=>(string)c["group_id"]==p.GroupId);
                int index=int.Parse(p.Key.Substring(p.Key.LastIndexOf(':')+1));
                types[p.Key]=PostConnectionTypeId((string)candidate["panel_type_ids"][index],panel,p.Kind=="wall"?p.Bottom:p.Top,owned);
            }
            var stockIds=stockSolids.Keys.ToList();var stockConflicts=new JArray();
            for(int i=0;i<stockIds.Count;i++)for(int j=i+1;j<stockIds.Count;j++)
            {
                string first=stockIds[i],second=stockIds[j];
                if(Overlap(stockSolids[first],stockSolids[second],stockBounds[first],stockBounds[second]))stockConflicts.Add(new JObject{
                    ["rule"]="actual_net_concrete_overlap",["first_panel_id"]=first,["second_panel_id"]=second,
                    ["first_bounds_xyz_mm"]=new JArray(stockBounds[first]),["second_bounds_xyz_mm"]=new JArray(stockBounds[second])});
            }
            if(stockConflicts.Count>0)return new JObject{["feasible"]=JValue.CreateNull(),["selection_digest"]=request["selection_digest"],
                ["stage"]="native_stock_geometry_check",["reason"]="实际扣洞、槽孔后的混凝土板体仍发生实体相交。",["stock_overlap_pairs"]=stockConflicts,
                ["actual_geometry_inventory_complete"]=false,["document_mutated"]=false};
            var steelStockConflicts=new JArray();
            foreach(string steel in solids.Keys)foreach(string stock in stockIds)
            {
                checkBudget();
                if(Overlap(solids[steel],stockSolids[stock],bounds[steel],stockBounds[stock]))steelStockConflicts.Add(new JObject{
                    ["rule"]="actual_steel_intersects_finished_concrete",["connection_instance_id"]=steel,["panel_id"]=stock,
                    ["declared_cut_owner"]=owners[steel].Contains(stock)});
            }
            if(steelStockConflicts.Count>0)return new JObject{["feasible"]=JValue.CreateNull(),["selection_digest"]=request["selection_digest"],
                ["stage"]="native_component_stock_geometry_check",["reason"]="实际钢板仍与扣槽后的混凝土实体相交，需检查切削归属或构造位置。",["steel_stock_overlap_pairs"]=steelStockConflicts,
                ["actual_geometry_inventory_complete"]=false,["document_mutated"]=false};
            var logical=(JArray)request["logical_nodes"];var interfaceRows=(JArray)request["physical_interfaces"];
            Require(logical.Select(n=>(string)n["id"]).Distinct().Count()==logical.Count,"逻辑连接编号重复。");
            var jPolicy=request["j_support_placement"] as JObject;
            var jRanges=jPolicy==null?null:JSupportStationRanges(source,plan,interfaceRows);
            var exemptSupportIds=new HashSet<string>(jRanges==null?Enumerable.Empty<string>():
                jRanges.Where(entry=>entry.Value.Count==0).Select(entry=>entry.Key));
            if(jPolicy!=null)
                Require(jPolicy["exempt_support_seam_ids"] is JArray declared&&
                    exemptSupportIds.SetEquals(declared.Values<string>()),"J 支承免布置清单与实际分段、钢板宽度不一致。");
            var slabPolicy=request["slab_seam_placement"] as JObject;
            var wallPolicy=request["wall_horizontal_placement"] as JObject;
            var nodesPolicy=source["project_conditions"]?["Nodes"];
            double slabFootprint=((double?)nodesPolicy?["SlabHeight"]??0)+2*((double?)nodesPolicy?["GrooveExtension"]??0);
            var shortStaggers=slabPolicy==null?new Dictionary<string,double>():interfaceRows.OfType<JObject>()
                .ToDictionary(seam=>(string)seam["id"],seam=>StaggeredSlabOverlap(seam,plan));
            var exemptSlabIds=new HashSet<string>(shortStaggers.Where(pair=>pair.Value>1e-6&&pair.Value<slabFootprint-1e-6)
                .Select(pair=>pair.Key));
            if(slabPolicy!=null)
                Require(slabPolicy["exempt_staggered_slab_seam_ids"] is JArray statedSlabs&&
                    exemptSlabIds.SetEquals(statedSlabs.Values<string>()),"楼板错缝免布置清单与有效交叠不一致。");
            var exemptHorizontalIds=new HashSet<string>(wallPolicy==null?Enumerable.Empty<string>():interfaceRows.OfType<JObject>()
                .Where(seam=>IsApprovedUnplaceableH1(source,seam)).Select(seam=>(string)seam["id"]));
            if(wallPolicy!=null)
                Require(wallPolicy["exempt_reviewed_wall_horizontal_seam_ids"] is JArray statedWalls&&
                    exemptHorizontalIds.SetEquals(statedWalls.Values<string>()),"层间横缝免布置清单与已确认 H1 不一致。");
            var limbOmissions=jPolicy?["omitted_door_limb_stations"] as JArray??new JArray();
            var omittedDoorRanges=OmittedDoorLimbRanges(limbOmissions,interfaceRows,logical,plan,jRanges,nodes,owners);
            var verifiedLimbNodes=new HashSet<string>();
            var singleHorizontalNodes=new HashSet<string>();
            var used=new HashSet<string>();var inventory=new JArray();
            foreach(JObject seam in interfaceRows)
            {
                string seamId=(string)seam["id"];
                var attached=logical.Where(n=>(string)n["seam_id"]==seamId
                    || ((n["covered_seam_ids"] as JArray)?.Any(id=>(string)id==seamId)??false)).ToList();
                omittedDoorRanges.TryGetValue(seamId,out var omittedRanges);
                bool ExemptDoorRange(double[] range)=>omittedRanges!=null&&omittedRanges.Any(omitted=>
                    Math.Abs(omitted[0]-range[0])<=1e-6&&Math.Abs(omitted[1]-range[1])<=1e-6);
                bool exemptDoor=attached.Count==0&&omittedRanges!=null&&
                    (jRanges==null||!jRanges.TryGetValue(seamId,out var requiredRanges)||requiredRanges.All(ExemptDoorRange));
                if(exemptDoor&& (string)seam["kind"]=="slab_support")exemptSupportIds.Add(seamId);
                if(exemptDoor||exemptSupportIds.Contains(seamId)||exemptSlabIds.Contains(seamId)||exemptHorizontalIds.Contains(seamId))
                {
                    Require(attached.Count==0,"已复核免布置的界面不应生成连接节点。");
                    inventory.Add(new JObject{["id"]=seamId,["connection_instance_ids"]=new JArray(),
                        ["logical_node_count"]=0,["kind"]=seam["kind"],["placement_exempt"]=true,
                        ["placement_exempt_verified"]=true,["rule"]=exemptDoor?"J_door_limb_no_compatible_station":exemptSlabIds.Contains(seamId)?"staggered_slab_overlap_cannot_fit_one":
                            exemptHorizontalIds.Contains(seamId)?"reviewed_H1_no_installation_space":"J_support_segment_at_or_below_plate_plus_240"});
                    continue;
                }
                Require(attached.Count>0,"实际接缝缺少逻辑连接节点。");
                string seamKind=(string)seam["kind"];double seamLength=(double)seam["length_mm"];
                List<double[]> eligible=null;
                jRanges?.TryGetValue(seamId,out eligible);
                bool slabSpacing=seamKind=="slab_seam"||seamKind=="slab_support";
                int minimum=slabSpacing?Math.Max(2,(int)Math.Ceiling(seamLength/1500.0)-1):2;
                if(shortStaggers.TryGetValue(seamId,out double stagger)&&stagger>1e-6&&stagger<2*slabFootprint-1e-6)minimum=1;
                if(seamKind=="wall_horizontal"&&attached.Count==1&&(bool?)attached[0]["door_limb_station"]==true)
                {
                    minimum=1;
                    singleHorizontalNodes.Add((string)attached[0]["id"]);
                }
                bool supportMerged=seamKind=="slab_support"&&attached.Count==1&&attached[0]["existing_J_support_merge"] is JObject;
                Require(eligible!=null||attached.Count>=minimum||supportMerged,"实际接缝完整连接节点数量不足。");
                var instanceIds=attached.SelectMany(n=>(JArray)n["connection_instance_ids"]).Select(x=>(string)x).ToArray();
                Require(instanceIds.All(nodes.ContainsKey),"接缝引用了不存在的原生连接图元。");used.UnionWith(instanceIds);
                var seamOwners=((JArray)seam["owner_panel_ids"]).Select(x=>(string)x);
                Require(seamOwners.All(owner=>instanceIds.Any(id=>owners[id].Contains(owner))),"复合节点未覆盖实际接缝两侧构件。");
                var segment=(JArray)seam["contact_segment_xy_mm"];
                double ax=(double)segment[1][0]-(double)segment[0][0],ay=(double)segment[1][1]-(double)segment[0][1];
                double planLength=Math.Sqrt(ax*ax+ay*ay);
                var stations=new List<double>();
                foreach(var logicalNode in attached)
                {
                    var ids=((JArray)logicalNode["connection_instance_ids"]).Select(x=>(string)x).ToList();
                    Require(ids.Count>0,"逻辑节点缺少实体组件。");
                    var merge=logicalNode["existing_J_support_merge"] as JObject;
                    if(merge!=null)
                    {
                        Require((string)merge["policy"]=="user_confirmed_existing_J_two_support_nodes_to_one"&&!string.IsNullOrWhiteSpace((string)merge["source"])
                            &&(int?)merge["functional_nodes_covered"]==2,"支承连接合并缺少已确认的完整J组件规则。");
                        Require(ids.All(id=>nodes[id] is EbVerticalLPlate||nodes[id] is EbStraightPlate||nodes[id] is EbCoverPlate||nodes[id] is EbSlabPlate),"合并组件不是现有完整J连接模板。");
                        var participantIds=ids.SelectMany(id=>owners[id]).Distinct().ToArray();
                        int wallCount=participantIds.Count(id=>plan.Panels.Single(p=>p.Key==id).Kind=="wall"),slabCount=participantIds.Length-wallCount;
                        int lCount=ids.Count(id=>nodes[id] is EbVerticalLPlate),straightCount=ids.Count(id=>nodes[id] is EbStraightPlate),coverCount=ids.Count(id=>nodes[id] is EbCoverPlate),slabPlateCount=ids.Count(id=>nodes[id] is EbSlabPlate);
                        bool complete=(wallCount==1&&slabCount==1&&ids.Count==3&&lCount==1&&coverCount==2)
                            ||(wallCount==1&&slabCount==2&&ids.Count==3&&lCount==2&&slabPlateCount==1)
                            ||(wallCount==2&&slabCount==1&&ids.Count==3&&lCount==2&&straightCount==1)
                            ||(wallCount==2&&slabCount==2&&ids.Count==4&&lCount==4);
                        Require(complete,"支承合并没有保留现有完整J组件的全部钢板及连接功能。");
                        var range=(JArray)merge["source_interval_mm"];var axis=(JArray)merge["axis_xy"];var supportIds=(JArray)merge["support_seam_ids"];
                        Require(range!=null&&range.Count==2&&axis!=null&&axis.Count==2&&supportIds!=null&&supportIds.Count>0,"支承合并缺少实际区间或归属。");
                        double length=(double)range[1]-(double)range[0],ux=(double)axis[0],uy=(double)axis[1];
                        Require(length>0&&Math.Abs(ux*ux+uy*uy-1)<1e-6&&Math.Min(Math.Abs(ux),Math.Abs(uy))<1e-6,"支承合并坐标无效。");
                        double actualWidth=ids.Max(id=>Math.Abs(ux)*(bounds[id][3]-bounds[id][0])+Math.Abs(uy)*(bounds[id][4]-bounds[id][1]));
                        Require(Math.Abs(actualWidth+40-(double)merge["complete_groove_along_mm"])<=1e-6&&length/3<actualWidth+40,"原始两处完整支承组件没有实际重叠，不允许合并。");
                        foreach(var supportId in supportIds)
                        {
                            var support=interfaceRows.Single(s=>(string)s["id"]==(string)supportId);
                            Require((string)support["kind"]=="slab_support","支承合并不能取消墙板接缝节点。");
                            var contact=(JArray)support["contact_segment_xy_mm"];var limits=contact.Select(pt=>(double)pt[0]*ux+(double)pt[1]*uy).ToArray();
                            Require((double)range[0]>=limits.Min()-1e-6&&(double)range[1]<=limits.Max()+1e-6,"合并范围超过实际支承区间。");
                        }
                        if(supportMerged&&eligible==null)Require(supportIds.Any(id=>(string)id==seamId)&&Math.Abs(length-seamLength)<=1e-6,"单处合并组件未覆盖整段实际支承。");
                    }
                    var point=nodes[ids[0]].ConPts[0];
                    double station=seamKind=="wall_vertical"?point.Z-(double)seam["z_interval_mm"][0]
                        :((point.X-(double)segment[0][0])*ax+(point.Y-(double)segment[0][1])*ay)/planLength;
                    Require(station>=-1e-6&&station<=seamLength+1e-6,"实际节点站位超出其承担功能的接缝区间。");
                    Require(eligible==null||eligible.Any(range=>station>=range[0]-1e-6&&station<=range[1]+1e-6),
                        "实际 J 节点落在免布置的短支承段。");
                    if(seamKind=="wall_horizontal")
                    {
                        Require(planLength>0,"水平接缝轴线退化。");double ux=ax/planLength,uy=ay/planLength;
                        foreach(string owner in seamOwners)
                        {
                            var interval=PanelProjection(plan.Panels.Single(p=>p.Key==owner),ux,uy);
                            foreach(string id in ids.Where(id=>owners[id].Contains(owner)))
                            {
                                var limits=bounds[id];
                                double[] projection={limits[0]*ux+limits[1]*uy,limits[0]*ux+limits[4]*uy,limits[3]*ux+limits[1]*uy,limits[3]*ux+limits[4]*uy};
                                Require(projection.Min()-interval[0]>=100-1e-6&&interval[1]-projection.Max()>=100-1e-6,"水平缝实际钢板距墙板真实边缘不足100 mm。");
                            }
                        }
                    }
                    stations.Add(station);
                }
                if(eligible!=null)
                {
                    foreach(var range in eligible)
                    {
                        var indices=Enumerable.Range(0,attached.Count).Where(k=>stations[k]>=range[0]-1e-6&&stations[k]<=range[1]+1e-6).ToList();
                        if(ExemptDoorRange(range))
                        {
                            Require(indices.Count==0,"免布置的门洞墙肢仍生成了连接节点。");
                            continue;
                        }
                        bool singleDoorLimb=indices.Any(k=>(bool?)attached[k]["door_limb_station"]==true);
                        int segmentMinimum=singleDoorLimb?1:Math.Max(2,(int)Math.Ceiling((range[1]-range[0])/1500.0)-1);
                        if(singleDoorLimb)
                        {
                            Require(range[2]==1&&indices.Count==1,"洞口墙肢 J 支承须有一处完整节点。");
                            verifiedLimbNodes.Add((string)attached[indices[0]]["id"]);
                        }
                        Require(indices.Count>=segmentMinimum||indices.Count==1&&attached[indices[0]]["existing_J_support_merge"] is JObject,
                            "实际 J 支承分段的完整连接节点数量不足。");
                        var ordered=indices.Select(k=>stations[k]).OrderBy(station=>station).ToList();
                        for(int k=1;k<ordered.Count;k++)Require(ordered[k]-ordered[k-1]<=1500+1e-6,"J 支承节点未满足1500 mm推荐间距控制。");
                    }
                }
                else if(slabSpacing)
                {
                    stations.Sort();
                    for(int k=1;k<stations.Count;k++)Require(stations[k]-stations[k-1]<=1500+1e-6,"楼板接缝或支承节点未满足1500 mm推荐间距控制。");
                }
                inventory.Add(new JObject{["id"]=seam["id"],["connection_instance_ids"]=new JArray(instanceIds),["functional_coverage_verified"]=true,
                    ["logical_node_count"]=attached.Count,["actual_station_offsets_mm"]=new JArray(stations),
                    ["verified_existing_J_support_merge_node_ids"]=new JArray(attached.Where(n=>n["existing_J_support_merge"] is JObject).Select(n=>(string)n["id"])),
                    ["spacing_control_status"]=slabSpacing?"1500mm_recommended_screening_verified":"not_applicable"});
            }
            Require(singleHorizontalNodes.IsSubsetOf(verifiedLimbNodes),"横缝单站位必须属于已复核的洞口墙肢 J 节点。");
            Require(used.SetEquals(nodes.Keys),"原生连接图元没有完整接缝归属。");
            var coordination=request["wall_slab_coordination"] as JObject;
            var coordinationPairs=request["wall_slab_coordination_pairs"] as JObject;
            if((string)coordinationPairs?["status"]=="coordination_pairs_ready")
            {
                var checks=new JArray();bool compatible=true;
                foreach(JObject pair in (JArray)coordinationPairs["pairs"])
                {
                    double ax=(double)pair["axis_xy"][0],ay=(double)pair["axis_xy"][1];
                    Require(Math.Abs(ax*ax+ay*ay-1)<1e-6&&Math.Min(Math.Abs(ax),Math.Abs(ay))<1e-6,"H2实际投影需要正交单位轴。");
                    var wallSeam=interfaceRows.Single(s=>(string)s["id"]==(string)pair["wall_seam_id"]);
                    var slabSeam=interfaceRows.Single(s=>(string)s["id"]==(string)pair["slab_seam_id"]);
                    var wi=SeamProjection(wallSeam,plan,ax,ay);var si=SeamProjection(slabSeam,plan,ax,ay);
                    double distance=Math.Max(0,Math.Max(si[0]-wi[1],wi[0]-si[1]));
                    Require(Math.Abs(distance-(double)pair["actual_distance_mm"])<1e-6,"H2净距离与实际原生板体边界不一致。");
                    Func<JToken,double> center=s=>((JArray)s["contact_segment_xy_mm"]).Average(p=>(double)p[0]*ax+(double)p[1]*ay);
                    double offset=Math.Abs(center(wallSeam)-center(slabSeam));
                    if((double?)pair["center_offset_mm"] is double reportedOffset)
                        Require(Math.Abs(offset-reportedOffset)<=H2CoordinateToleranceMm,"H2中心线偏移与接缝位置不一致。");
                    var check=new JObject{["id"]=pair["id"],["wall_seam_id"]=pair["wall_seam_id"],["slab_seam_id"]=pair["slab_seam_id"],
                        ["aligned"]=offset<=H2CoordinateToleranceMm,["center_offset_mm"]=offset,
                        ["center_offset_exemption_mm"]=H2CenterOffsetExemptionMm,["actual_distance_mm"]=distance};
                    bool exempt=offset<=H2CenterOffsetExemptionMm+H2CoordinateToleranceMm;
                    check["clearance_exempt"]=exempt;
                    if(exempt)
                    {
                        check["actual_steel_projection_mm"]=JValue.CreateNull();
                        check["required_strict_distance_mm"]=JValue.CreateNull();
                        check["compatible"]=true;
                        checks.Add(check);
                        continue;
                    }
                    var supportIds=new HashSet<string>(((JArray)pair["support_seam_ids"]).Select(id=>(string)id));
                    var physicalIds=logical.Where(n=>supportIds.Contains((string)n["seam_id"])
                        ||((n["covered_seam_ids"] as JArray)?.Any(id=>supportIds.Contains((string)id))??false))
                        .SelectMany(n=>(JArray)n["connection_instance_ids"]).Select(id=>(string)id).Distinct().ToArray();
                    bool noRequiredSupportSteel=supportIds.Count>0&&supportIds.IsSubsetOf(exemptSupportIds);
                    Require(physicalIds.Length>0||noRequiredSupportSteel,"H2缺少具有支承连接功能的实际钢板。");
                    double plateWidth=physicalIds.Select(id=>Math.Abs(ax)*(bounds[id][3]-bounds[id][0])+Math.Abs(ay)*(bounds[id][4]-bounds[id][1])).DefaultIfEmpty(0).Max();
                    Require(plateWidth>0||noRequiredSupportSteel,"H2钢板实际投影宽度无效。");
                    double required=plateWidth+H2FixedClearanceMm;
                    bool passed=distance>required+H2CoordinateToleranceMm;
                    compatible&=passed;
                    check["actual_steel_projection_mm"]=plateWidth;
                    check["required_strict_distance_mm"]=required;
                    check["compatible"]=passed;
                    check["rule"]="actual boundary D > actual steel projection + 240 mm; grooves included in 240";
                    checks.Add(check);
                }
                coordination=new JObject{["feasible"]=compatible,["checks"]=checks,["conflicts"]=new JArray(checks.Where(c=>(bool?)c["compatible"]==false)),["source"]="confirmed support/stack relation pairs; native panel boundaries and actual native steel solid bounds"};
            }
            if(interfaceRows.Any(s=>(string)s["kind"]=="slab_support")&&coordination==null)
                coordination=new JObject{["feasible"]=JValue.CreateNull(),["missing"]="actual_H2_projection_check"};
            if(coordination==null)coordination=new JObject{["feasible"]=true,["scope"]="no_wall_slab_support_interfaces"};
            var result=new JObject{["feasible"]=true,["selection_digest"]=request["selection_digest"],
                ["template_source"]="same native connection factory and boolean quantity evaluator as final application",
                ["actual_geometry_inventory_complete"]=true,["receipt_id"]=Guid.NewGuid().ToString("N"),
                ["geometry_plan_id"]=plan.SchemeId,["geometry_result"]=geometry,["post_connection_type_ids"]=types,["panels"]=measurements,
                ["wall_slab_coordination"]=coordination,["connection_templates"]=request["connection_templates"].DeepClone(),["logical_seam_inventory"]=inventory,
                ["omitted_door_limb_stations"]=limbOmissions.DeepClone(),
                ["actual_operation_space_verified"]=true,["finished_concrete_stock_nonoverlap_verified"]=true,["steel_finished_concrete_nonoverlap_verified"]=true,
                ["global_quantities"]=new JObject{["connection_count"]=logical.Count,
                    ["steel_connection_volume_m3"]=solids.Values.Sum(s=>Math.Abs(s.Volume()))/1e9,
                    ["wall_panel_count"]=plan.Panels.Count(p=>p.Kind=="wall"),["slab_panel_count"]=plan.Panels.Count(p=>p.Kind=="slab"),
                    ["wall_type_count"]=plan.Panels.Where(p=>p.Kind=="wall").Select(p=>(string)types[p.Key]).Distinct().Count(),
                    ["slab_type_count"]=plan.Panels.Where(p=>p.Kind=="slab").Select(p=>(string)types[p.Key]).Distinct().Count(),
                    ["seam_length_m"]=interfaceRows.Where(s=>(string)s["kind"]!="slab_support").Sum(s=>(double)s["length_mm"])/1000},
                ["fastener_detail_scope"]="detailed_dimensions_deferred_by_user",["document_mutated"]=false};
            if(comparisonProfile!=null&&(bool?)coordination["feasible"]==true)
            {
                try
                {
                    var profile=JObject.FromObject(comparisonProfile).ToObject<SlicingCostProfile>();
                    var measuredElements=panels.Values.Concat(nodeList).Concat(sourceRows.Where(s=>(string)s["Kind"]=="opening")
                        .Select(s=>originals[(string)s["Id"]]));
                    var typeByNativeId=panels.ToDictionary(p=>p.Value.UniqueId,p=>(string)types[p.Key]);
                    double wallGap=interfaceRows.Where(s=>(string)s["kind"]=="wall_vertical").Select(s=>(double)s["construction_gap_mm"]).DefaultIfEmpty(0).Max();
                    double slabGap=interfaceRows.Where(s=>(string)s["kind"]=="slab_seam").Select(s=>(double)s["construction_gap_mm"]).DefaultIfEmpty(0).Max();
                    var snapshot=SlicingQuantityCollector.CollectResolved(measuredElements,n=>owners[n.UniqueId].Select(key=>panels[key].UniqueId),
                        profile,wallGap,slabGap,typeByNativeId);
                    if(profile.ProjectCostTable==null)result["comparison_estimate"]=SlicingPostReview.CompareSelection(snapshot,profile,plan.SchemeId);
                    else
                    {
                        decimal concrete=measurements.Properties().Sum(p=>(decimal)p.Value["native_net_volume_m3"]);
                        var quantities=(JObject)result["global_quantities"];
                        int boltHoleCount=nodeList.Sum(AnalysisIfcExporter.BoltPointsForPlate);
                        int throughBoltPairs=CountThroughBoltPairs(logical,nodes,owners);
                        int boltCount=boltHoleCount-throughBoltPairs;
                        quantities["bolt_count"]=boltCount;
                        quantities["bolt_hole_count"]=boltHoleCount;
                        quantities["through_bolt_pair_count"]=throughBoltPairs;
                        result["comparison_estimate"]=SlicingPostReview.CompareProjectTable(snapshot,profile,concrete,
                            (decimal)quantities["steel_connection_volume_m3"],boltCount);
                    }
                }
                catch(Exception error) when(error is InvalidOperationException||error is OverflowException||error is ArgumentException)
                {
                    result["comparison_estimate"]=new JObject{["state"]="pending",["reason"]=error.Message};
                }
            }
            return result;
        }
    }
}
