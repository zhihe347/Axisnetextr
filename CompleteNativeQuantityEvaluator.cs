using System;
using System.Collections.Generic;
using System.Linq;
using EB3DDB;
using EB3DMath;
using GuiDB;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>Native exact quantities on detached solids only. Never asks
    /// Document for cutters, never adds preview elements to the user model,
    /// and never swallows a failed boolean into a gross-volume fallback.</summary>
    public static class CompleteNativeQuantityEvaluator
    {
        private static double Volume(Solid solid)
        {
            if(solid==null||solid.IsEmpty())throw new InvalidOperationException("原生实体为空。");
            double v=Math.Abs(solid.Volume());
            if(double.IsNaN(v)||double.IsInfinity(v)||v<=0)throw new InvalidOperationException("原生净体积不是有限正数。");
            return v;
        }
        // The plan symbol can be suppressed. Its 2-D EleArea cannot decide a 3-D cut.
        // Newly added parts can appear in both the command buffer and the document.
        internal static Solid CutModelPanel(DbElement panel, Solid body, IEnumerable<DbElement> elements)
        {
            if (body == null || body.IsEmpty()) return body;
            var stock = CompleteNativeDetailGateway.Bounds(body);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool isWall = panel is EbWallPanel;
            var plan = new List<Tuple<DbElement,List<Solid>>>();
            foreach (var part in elements)
            {
                if (part == null || part.ConPts == null || part.ConPts.Count == 0) continue;
                bool opening = part is EbWallHole;
                if (!(opening || part is EbStraightPlate || part is EbLShapedPlate ||
                    part is EbVerticalLPlate || part is EbCoverPlate || part is EbSlabPlate)) continue;
                if (!isWall && (opening || part is EbLShapedPlate)) continue;
                if (!string.IsNullOrEmpty(part.UniqueId) && !seen.Add(part.UniqueId)) continue;
                if (!CompleteConnectionOwnership.AppliesTo(part, panel)) continue;
                if (isWall && part is EbSlabPlate && CompleteConnectionOwnership.Owners(part) == null) continue;
                if (!opening)
                {
                    var c = part.ConPts[0];
                    double extent = part is EbStraightPlate straight ? Math.Max(straight.LeftW, straight.RightW) + straight.GrooveExtension + straight.PlateHeight :
                        part is EbLShapedPlate corner ? corner.Leg1Length + corner.Leg2Length + corner.GrooveExtension :
                        part is EbVerticalLPlate leg ? leg.SlabLegLength + leg.WallLegLength + leg.PlateWidth + leg.GrooveExt :
                        part is EbCoverPlate cover ? cover.LegLength + cover.PlateWidth + cover.GrooveExt :
                        ((EbSlabPlate)part).BaseWidth + ((EbSlabPlate)part).BaseHeight + ((EbSlabPlate)part).CenterGap;
                    extent += 1000;
                    if (c.X < stock[0]-extent || c.X > stock[3]+extent || c.Y < stock[1]-extent ||
                        c.Y > stock[4]+extent || c.Z < stock[2]-extent || c.Z > stock[5]+extent) continue;
                }
                plan.Add(Tuple.Create(part,Cutters(part,panel).ToList()));
            }
            AnalysisIfcExporter.MergeThroughCuts(panel,plan);
            var pockets = new List<Solid>();
            var bores = new List<Solid>();
            foreach (var entry in plan)
            {
                for (int i = 0; i < entry.Item2.Count; i++)
                {
                    var cutter = entry.Item2[i];
                    if (cutter == null || cutter.IsEmpty() ||
                        !CompleteNativeDetailGateway.BoundsOverlap(stock, CompleteNativeDetailGateway.Bounds(cutter))) continue;
                    if (entry.Item1 is EbWallHole)
                        body = CutOne(body, cutter, panel.UniqueId);
                    else (i == 0 ? pockets : bores).Add(cutter);
                }
            }
            body = CutIndependent(body, pockets, panel.UniqueId);
            return CutIndependent(body, bores, panel.UniqueId);
        }

        private static Solid CutOne(Solid body, Solid cutter, string id)
        {
            var cut = TDMath.GetSubSolid(body, cutter);
            if (cut == null || cut.IsEmpty())
                throw new InvalidOperationException("构件 " + id + " 扣槽或钻孔失败。");
            return cut;
        }

        private static bool Separated(double[] a, double[] b)
        {
            const double tolerance = .01;
            for (int d = 0; d < 3; d++)
                if (a[d + 3] + tolerance < b[d] || b[d + 3] + tolerance < a[d]) return true;
            return false;
        }

        // 仅把互不接触的闭合实体组成一个切削体。相交、相切或重合的刀具分批处理。
        internal static Solid CutIndependent(Solid body, List<Solid> cutters, string id)
        {
            if (cutters.Count == 0) return body;
            var batches = new List<List<Solid>>();
            var bounds = new List<List<double[]>>();
            foreach (var cutter in cutters)
            {
                var box = CompleteNativeDetailGateway.Bounds(cutter);
                int i = bounds.FindIndex(row => row.Count < 96 && row.All(b => Separated(b, box)));
                if (i < 0)
                {
                    i = batches.Count;
                    batches.Add(new List<Solid>());
                    bounds.Add(new List<double[]>());
                }
                batches[i].Add(cutter);
                bounds[i].Add(box);
            }
            foreach (var batch in batches)
            {
                Solid combined = null;
                if (batch.Count > 1)
                {
                    try
                    {
                        double sum = batch.Sum(c => Volume(c));
                        var tool = new Solid(batch.SelectMany(c => c.GetAllTriFace()).ToList());
                        if (Math.Abs(Volume(tool) - sum) < Math.Max(.001, sum * 1e-7))
                        {
                            var updated = TDMath.GetSubSolid(body, tool);
                            double removed = Volume(body) - Volume(updated);
                            if (removed > 0 && removed <= sum + Math.Max(.1, sum * 1e-6)) combined = updated;
                        }
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        System.Diagnostics.Trace.TraceWarning("切削体合并未成功，改为逐一扣除。" + ex.Message);
                    }
                }
                if (combined != null) body = combined;
                else foreach (var cutter in batch) body = CutOne(body, cutter, id);
            }
            return body;
        }

        // 只复用几何完全相同的平移件。缓存不含图元和文档引用，每次返回独立原生实体。
        private sealed class DrillTemplate
        {
            internal long[] Shape;
            internal Solid Body;
            internal double X, Y, Z;
        }
        [ThreadStatic] private static Dictionary<int, DrillTemplate> drillTemplates;

        internal static Solid DrillPlate(Solid body, List<Solid> tools, string id)
        {
            if (tools.Count == 0) return body;
            var origin = body.verticesF[0];
            var shape = new List<long>();
            int hash = 17;
            void Add(long value)
            {
                shape.Add(value);
                hash = unchecked(hash * 31 + value.GetHashCode());
            }
            void Include(Solid solid)
            {
                Add(solid.verticesF.Length);
                for (int i = 0; i < solid.verticesF.Length; i += 2)
                {
                    var v = solid.verticesF[i];
                    Add((long)Math.Round((v.X - origin.X) * 1e7));
                    Add((long)Math.Round((v.Y - origin.Y) * 1e7));
                    Add((long)Math.Round((v.Z - origin.Z) * 1e7));
                }
                Add(solid.indexF.Length);
                foreach (int index in solid.indexF) Add(index);
            }
            Include(body);
            foreach (var tool in tools) Include(tool);
            if (drillTemplates == null) drillTemplates = new Dictionary<int, DrillTemplate>();
            if (drillTemplates.TryGetValue(hash, out var previous) && previous.Shape.SequenceEqual(shape))
            {
                // verticesF 的 Y 与模型坐标相反。
                var copy = previous.Body.Copy();
                copy.MoveSelf(origin.X - previous.X, previous.Y - origin.Y, origin.Z - previous.Z);
                return copy;
            }
            var result = CutIndependent(body, tools, id);
            if (drillTemplates.Count >= 64) drillTemplates.Clear();
            drillTemplates[hash] = new DrillTemplate
            {
                Shape = shape.ToArray(), Body = result.Copy(), X = origin.X, Y = origin.Y, Z = origin.Z
            };
            return result;
        }

        private static IEnumerable<Solid> Cutters(DbElement element, DbElement panel)
        {
            if(element is EbWallHole)return new[]{((EbWallHole)element).GetCutSolid3D()};
            if(element is EbStraightPlate)return ((EbStraightPlate)element).GetCutSolids3D();
            if(element is EbLShapedPlate)return ((EbLShapedPlate)element).GetCutSolids3D();
            if(element is EbSlabPlate plate)
                return panel is EbSlab slab ? plate.CutsIntoSlab(slab.Thickness) : plate.GetCutSolids3D();
            if(element is EbVerticalLPlate)return ((EbVerticalLPlate)element).GetCutSolids3D();
            if(element is EbCoverPlate)return ((EbCoverPlate)element).GetCutSolids3D();
            throw new InvalidOperationException("未适配的原生切削模板："+element.GetType().Name);
        }
        private static JArray GeometricCentroid(Solid solid)
        {
            var faces=solid.GetAllTriFace();
            var loops=faces.SelectMany(face=>face.Loops!=null&&face.Loops.Count>0?face.Loops:new List<List<DbPt>>{face.Loop}).Where(loop=>loop!=null&&loop.Count>=3).ToList();
            if(loops.Count==0)return null;
            var origin=loops[0][0];double signed=0,mx=0,my=0,mz=0;
            foreach(var loop in loops)
            {
                var a=loop[0];double ax=a.X-origin.X,ay=a.Y-origin.Y,az=a.Z-origin.Z;
                for(int k=1;k+1<loop.Count;k++)
                {
                    var b=loop[k];var c=loop[k+1];double bx=b.X-origin.X,by=b.Y-origin.Y,bz=b.Z-origin.Z,cx=c.X-origin.X,cy=c.Y-origin.Y,cz=c.Z-origin.Z;
                    double volume=(ax*(by*cz-bz*cy)+ay*(bz*cx-bx*cz)+az*(bx*cy-by*cx))/6;
                    signed+=volume;mx+=volume*(ax+bx+cx)/4;my+=volume*(ay+by+cy)/4;mz+=volume*(az+bz+cz)/4;
                }
            }
            double actual=Volume(solid);
            if(double.IsNaN(signed)||double.IsInfinity(signed)||Math.Abs(signed)<=0||Math.Abs(Math.Abs(signed)-actual)>Math.Max(1,actual)*1e-6)return null;
            double[] center={origin.X+mx/signed,origin.Y+my/signed,origin.Z+mz/signed};
            return center.All(value=>!double.IsNaN(value)&&!double.IsInfinity(value))?new JArray(center):null;
        }
        private static JArray BooleanCentroid(IEnumerable<Tuple<Solid,Solid,Solid>> operations)
        {
            JArray center=null;
            foreach(var operation in operations)
            {
                if(center==null)center=GeometricCentroid(operation.Item1);
                if(center==null)return null;
                double before=Volume(operation.Item1),after=Volume(operation.Item3),removed=before-after;
                if(Math.Abs(removed)<=Math.Max(1,before)*1e-10)continue;
                var overlap=TDMath.GetOverSolid(operation.Item1,operation.Item2);
                if(overlap==null||overlap.IsEmpty())return null;
                double volume=Volume(overlap);
                if(Math.Abs(volume-removed)>Math.Max(1,before)*1e-6)return null;
                var cutCenter=GeometricCentroid(overlap);if(cutCenter==null)return null;
                center=new JArray(Enumerable.Range(0,3).Select(axis=>(before*(double)center[axis]-removed*(double)cutCenter[axis])/after));
            }
            return center;
        }
        public static JObject Evaluate(DbElement panel,string panelIdentity,IEnumerable<DbElement> selectedCutters,bool inventoryComplete)
        {
            Solid body;return EvaluateWithSolid(panel,panelIdentity,selectedCutters,inventoryComplete,out body);
        }
        public static JObject EvaluateWithSolid(DbElement panel,string panelIdentity,IEnumerable<DbElement> selectedCutters,bool inventoryComplete,out Solid measuredBody)
            =>EvaluateWithSolid(panel,panelIdentity,selectedCutters,inventoryComplete,out measuredBody,true,null);
        internal static JObject EvaluateWithSolid(DbElement panel,string panelIdentity,IEnumerable<DbElement> selectedCutters,
            bool inventoryComplete,out Solid measuredBody,bool recoverCentroid,Action checkBudget)
        {
            measuredBody=null;
            if(!inventoryComplete)return new JObject{["status"]="data_incomplete",["missing"]="complete_selected_native_cut_inventory"};
            if(string.IsNullOrWhiteSpace(panelIdentity)||panel==null||selectedCutters==null)throw new ArgumentNullException();
            var wall=panel as EbWallPanel;var slab=panel as EbSlab;
            Solid body=wall!=null?wall.BuildUncutSolid():slab!=null?slab.BuildUncutSolid():null;
            double uncut=Volume(body);var cutters=selectedCutters.ToList();
            var stockBounds=CompleteNativeDetailGateway.Bounds(body);
            if(cutters.Select(c=>c.UniqueId).Distinct().Count()!=cutters.Count)throw new InvalidOperationException("切削图元编号重复。");
            var evidence=new JArray();var operations=recoverCentroid?new List<Tuple<Solid,Solid,Solid>>():null;
            var plan=new List<Tuple<DbElement,List<Solid>>>();
            foreach(var item in cutters)
            {
                checkBudget?.Invoke();
                plan.Add(Tuple.Create(item,Cutters(item,panel).ToList()));
            }
            AnalysisIfcExporter.MergeThroughCuts(panel,plan);
            foreach(var entry in plan)
            {
                var element=entry.Item1;
                double before=Volume(body);int count=0;
                var adjacentCuts=new List<Solid>();
                foreach(var cutter in entry.Item2)
                {
                    checkBudget?.Invoke();
                    if(cutter==null||cutter.IsEmpty())throw new InvalidOperationException("切削模板生成空实体："+element.UniqueId);
                    count++;
                    if(CompleteNativeDetailGateway.BoundsOverlap(stockBounds,CompleteNativeDetailGateway.Bounds(cutter)))adjacentCuts.Add(cutter);
                }
                if(!recoverCentroid&&adjacentCuts.Count>1)
                {
                    // Combine a node's recess and its bores before cutting the
                    // much larger stock boundary. The native kernel still
                    // determines the union and the exact stock difference.
                    Solid combined=adjacentCuts[0];
                    foreach(var cutter in adjacentCuts.Skip(1))
                    {
                        checkBudget?.Invoke();
                        var union=TDMath.GetAddSolid(combined,cutter);
                        if(union==null||union.IsEmpty()){combined=null;break;}
                        double a=Volume(combined),b=Volume(cutter),v=Volume(union);
                        double tolerance=Math.Max(1,a+b)*1e-8;
                        if(v<Math.Max(a,b)-tolerance||v>a+b+tolerance){combined=null;break;}
                        combined=union;
                    }
                    if(combined!=null)adjacentCuts=new List<Solid>{combined};
                }
                foreach(var cutter in adjacentCuts)
                {
                    checkBudget?.Invoke();
                    var next=TDMath.GetSubSolid(body,cutter);
                    double value=Volume(next);
                    if(value>Volume(body)+Math.Max(1,uncut)*1e-8)throw new InvalidOperationException("切削后实体体积异常增加。");
                    operations?.Add(Tuple.Create(body,cutter,next));body=next;
                }
                if(count==0)throw new InvalidOperationException("切削模板未生成实体："+element.UniqueId);
                evidence.Add(new JObject{["cut_element_id"]=element.UniqueId,["cut_solid_count"]=count,["removed_volume_mm3"]=before-Volume(body)});
            }
            var centroid=GeometricCentroid(body);bool byRemovedVolumes=false;
            if(centroid==null&&recoverCentroid){centroid=BooleanCentroid(operations);byRemovedVolumes=centroid!=null;}
            var result=new JObject{["status"]="net_quantity_available",["panel_id"]=panelIdentity,
                ["native_net_volume_m3"]=Volume(body)/1e9,["native_uncut_volume_m3"]=uncut/1e9,
                ["native_net_volume_source"]="selected native base solid and explicit native detail/opening booleans; Solid.Volume",
                ["cut_inventory_complete"]=true,["cut_evidence"]=evidence,
                ["native_geometric_centroid_xyz_mm"]=centroid==null?JValue.CreateNull():(JToken)centroid,
                ["native_geometric_centroid_status"]=centroid==null?"native_boundary_volume_moment_check_pending":"verified_native_net_geometry_centroid",
                ["native_geometric_centroid_source"]=byRemovedVolumes?"native source boundary first moments minus actual sequential intersection first moments; native subtraction volume identities checked; geometric centroid is not assumed physical mass centroid":"signed tetrahedral first moments of actual native net boundary; native Solid.Volume agreement checked; geometric centroid is not assumed physical mass centroid",
                ["document_mutated"]=false};
            if(wall!=null)
            {
                double dx=wall.ConPts[1].X-wall.ConPts[0].X,dy=wall.ConPts[1].Y-wall.ConPts[0].Y,length=Math.Sqrt(dx*dx+dy*dy);
                if(length<=0)throw new InvalidOperationException("墙板材料坐标轴退化。");
                double ux=dx/length,uy=dy/length,nx=-uy,ny=ux;
                var origin=new[]{wall.ConPts[0].X-nx*wall.Thickness/2,wall.ConPts[0].Y-ny*wall.Thickness/2,wall.BotBaseElev};
                var axes=new[]{new[]{ux,uy,0.0},new[]{0.0,0.0,1.0},new[]{nx,ny,0.0}};
                var points=body.GetAllTriFace().SelectMany(face=>face.Loops!=null&&face.Loops.Count>0?face.Loops:new List<List<DbPt>>{face.Loop}).Where(loop=>loop!=null).SelectMany(loop=>loop).ToList();
                var extents=new JArray();
                foreach(var axis in axes)
                {
                    var values=points.Select(pt=>(pt.X-origin[0])*axis[0]+(pt.Y-origin[1])*axis[1]+(pt.Z-origin[2])*axis[2]).ToList();
                    extents.Add(new JArray(values.Min(),values.Max()));
                }
                result["native_wall_material_frame"]=new JObject{["origin_xyz_mm"]=new JArray(origin),["axes_xyz"]=new JArray(axes.Select(a=>(JToken)new JArray(a))),
                    ["actual_local_bounds_mm"]=extents,["source"]="actual native net wall boundary; source width/up/positive normal material coordinates (left handed)"};
            }
            measuredBody=body;return result;
        }
    }
}
