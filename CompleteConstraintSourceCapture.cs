using System;
using System.Collections.Generic;
using System.Linq;
using EBAPI.Core;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;

namespace Axisnetextr
{
    /// <summary>Read-only source for the complete workflow. The installed
    /// workbench remains on its existing entry until full integration passes.</summary>
    public static class CompleteConstraintSourceCapture
    {
        private static string EdgeFingerprint(JObject edge)
        {
            var copy=(JObject)edge.DeepClone();copy.Remove("auxiliary_support_design_status");copy.Remove("auxiliary_support_review_basis");copy.Remove("auxiliary_support_review_fingerprint");
            // JSON integer 5 and decimal 5.0 represent the same captured value.
            // Normalize numerical token types without rounding the double.
            foreach(var value in copy.Descendants().OfType<JValue>().Where(v=>v.Type==JTokenType.Integer||v.Type==JTokenType.Float).ToList())
                value.Replace(new JValue(((double)value).ToString("R",CultureInfo.InvariantCulture)));
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(copy.ToString(Formatting.None)))).Replace("-","");
        }
        public static List<CompleteAuxiliaryEdgeReview> SynchronizeAuxiliaryReviews(SlicingCostProfile profile,JObject source)
        {
            if(profile.Complete==null)profile.Complete=new CompleteProjectConditions();
            if(profile.Complete.AuxiliaryEdgeReviews==null)profile.Complete.AuxiliaryEdgeReviews=new List<CompleteAuxiliaryEdgeReview>();
            var rows=profile.Complete.AuxiliaryEdgeReviews;var current=new List<CompleteAuxiliaryEdgeReview>();string fingerprint=(string)source["source_fingerprint"];
            foreach(var slab in ((JObject)source["actual_support_edge_snapshots"]).Properties())
                foreach(JObject edge in (JArray)slab.Value["edges"])
                {
                    if((bool?)edge["required_for_span_direction"]!=false||(string)edge["source_role"]=="悬挑自由边"||!((JArray)edge["segments"]).Any())continue;
                    string id=(string)edge["edge_id"],hash=(string)edge["auxiliary_support_review_fingerprint"]??EdgeFingerprint(edge);
                    if(!rows.Any(r=>r.SlabId==slab.Name&&r.EdgeId==id&&r.SourceFingerprint==fingerprint&&r.EdgeFingerprint==hash))
                        rows.Add(new CompleteAuxiliaryEdgeReview{SlabId=slab.Name,EdgeId=id,SourceFingerprint=fingerprint,EdgeFingerprint=hash});
                    var matches=rows.Where(r=>r.SlabId==slab.Name&&r.EdgeId==id&&r.SourceFingerprint==fingerprint&&r.EdgeFingerprint==hash).ToList();
                    foreach(var review in matches){review.EdgeName=(string)edge["name"];review.Coordinates=edge["coordinates_xy_mm"]?.ToString(Formatting.None);review.WallIds=string.Join(", ",((JArray)edge["segments"]).Select(s=>(string)s["wall_id"]).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct());}
                    current.AddRange(matches);
                }
            return current;
        }
        public static void ApplyAuxiliaryReviews(SlicingCostProfile profile,string fingerprint,string slabId,JArray edges)
        {
            foreach(JObject edge in edges)
            {
                if((bool?)edge["required_for_span_direction"]!=false)continue;
                if((string)edge["source_role"]=="悬挑自由边")
                {
                    edge["auxiliary_support_design_status"]="confirmed_contact_only";
                    edge["auxiliary_support_review_basis"]="源楼板已指定悬挑根边，此边为自由边。";
                    continue;
                }
                string hash=EdgeFingerprint(edge);
                edge["auxiliary_support_review_fingerprint"]=hash;
                var matches=(profile.Complete?.AuxiliaryEdgeReviews??new List<CompleteAuxiliaryEdgeReview>()).Where(r=>r.SlabId==slabId&&r.EdgeId==(string)edge["edge_id"]&&r.SourceFingerprint==fingerprint&&r.EdgeFingerprint==hash&&!string.IsNullOrWhiteSpace(r.Basis)&&(r.Decision=="auxiliary"||r.Decision=="contact_only")).ToList();
                if(matches.Count!=1)continue;
                edge["auxiliary_support_design_status"]=matches[0].Decision=="auxiliary"?"confirmed_auxiliary_support":"confirmed_contact_only";
                edge["auxiliary_support_review_basis"]=matches[0].Basis;
                if(matches[0].Decision=="auxiliary")foreach(JObject segment in (JArray)edge["segments"])
                    if(!string.IsNullOrWhiteSpace((string)segment["wall_id"]))segment["relation_status"]="confirmed";
            }
        }
        internal static bool IsPendingInputError(Exception error)=>error is InvalidOperationException||error is ArgumentException||
            error is FormatException||error is JsonException||error is System.IO.IOException;

        internal static void AddPendingInput(JObject source,string field,string message)
        {
            if(!(source["engineering_capture_issues"] is JArray issues))
                source["engineering_capture_issues"]=issues=new JArray();
            issues.Add(new JObject{["field"]=field,["message"]=message});
        }

        public static JObject Capture(Document document,bool directExistingModel,SlicingCostProfile profile)
            =>Capture(document,directExistingModel,profile,false);

        internal static JObject Capture(Document document,bool directExistingModel,SlicingCostProfile profile,bool allowEngineeringPending)
        {
            var source=PhaseTwoSourceCapture.Capture(document,directExistingModel,profile,allowEngineeringPending);
            source["native_opening_vertical_cut_allowance_mm"]=EbWallHole.VerticalCutAllowanceMm;
            var inputs=(JArray)source["source_elements"];
            var ids=new HashSet<string>(inputs.Select(x=>(string)x["Id"]));
            var floorById=inputs.ToDictionary(x=>(string)x["Id"],x=>(string)x["FloorId"]);
            var walls=ArrangementModelHost.Floors(document).SelectMany(v=>document.GetElements(v))
                .OfType<EbWallPanel>().Where(w=>ids.Contains(w.UniqueId))
                .GroupBy(w=>w.UniqueId).Select(g=>g.First()).ToList();
            var contactSnapshots=new JObject();
            try
            {
            var stacks=Cmd_06_ModularSlicing.ModularSlicingPipeline.ReadExistingWallStacks(walls);
            source["wall_stack_memberships"]=new JArray(stacks.Select(stack=>new JObject{
                ["stack_id"]=stack.StackId,
                ["recognizer_source"]="existing ModularSlicingPipeline.BuildWallStacks; membership only; no old cutpoint or modulus policy",
                ["members"]=new JArray(stack.PhysicalWalls.Select(w=>new JObject{
                    ["source_id"]=w.UniqueId,["floor_id"]=floorById[w.UniqueId],
                    ["bottom_elevation_mm"]=w.BotBaseElev,["top_elevation_mm"]=w.TopBaseElev}))}));
            var project=ArchitecturalWorkflowHost.Current(document);
            var workspace=project.Structure;
            var capturedInputs=inputs.ToObject<LayoutInputElement[]>();
            var built=PhaseTwoSourceCapture.MatchingBuiltScheme(workspace,capturedInputs);
            bool isLive=false;
            var supportProject=project;
            var supportScheme=built;
            if(supportScheme==null&&PhaseTwoSourceCapture.TryBuildLiveScheme(document,workspace,capturedInputs,out var liveProject,out var liveScheme))
            {
                supportProject=liveProject;
                supportScheme=liveScheme;
                isLive=true;
            }
            if(supportScheme!=null)
            {
                var wallIds=new HashSet<string>(walls.Select(w=>w.UniqueId));
                foreach(var slab in supportScheme.Members.Where(m=>m.Kind=="slab"&&m.Included))
                {
                    string nativeSlabId=isLive?slab.Id:workspace.Bindings.FirstOrDefault(b=>b.MemberId==slab.Id&&ids.Contains(b.NativeId))?.NativeId;
                    if(string.IsNullOrEmpty(nativeSlabId))continue;
                    var edgeRows = CaptureEdges(ArrangementEngine.InspectEdges(supportProject,supportScheme,slab), slab, profile, isLive,
                        id => isLive ? (wallIds.Contains(id) ? id : null) :
                        workspace.Bindings.FirstOrDefault(b => b.MemberId == id && wallIds.Contains(b.NativeId))?.NativeId);
                    ApplyAuxiliaryReviews(profile,(string)source["source_fingerprint"],nativeSlabId,edgeRows);
                    contactSnapshots[nativeSlabId]=new JObject{
                        ["slab_id"]=nativeSlabId,["source_member_id"]=slab.Id,
                        ["span_direction"]=slab.Direction,["bearing_reviewed"]=slab.BearingReviewed,["edges"]=edgeRows};
                }
            }
            }
            catch(Exception error) when(allowEngineeringPending&&IsPendingInputError(error))
            {
                AddPendingInput(source,"actual_support_edge_snapshots",error.Message);
            }
            source["actual_support_edge_snapshots"]=contactSnapshots;
            source["complete_workflow_source_capture"]=true;
            source["lifting_point_basis_status"]="not_supplied_by_project";
            StructuralLayoutHost.RequireSlicingInputUnchanged(document,directExistingModel,(string)source["input_token"]);
            return source;
        }

        internal static JArray CaptureEdges(IEnumerable<BearingEdge> edges, ArrangementMember slab, SlicingCostProfile profile,
            bool isLive, Func<string,string> nativeWall)
        {
            var edgeRows=new JArray();
            foreach(var edge in edges)
            {
                var spans=new JArray();
                foreach(var span in edge.Spans)
                {
                    string nativeWallId=nativeWall(span.WallId);
                    spans.Add(new JObject{
                        ["source_member_id"]=span.WallId,
                        ["wall_id"]=nativeWallId!=null?(JToken)new JValue(nativeWallId):JValue.CreateNull(),
                        ["effective_interval_mm"]=new JArray(span.Start,span.End),
                        ["bearing_before_gap_mm"]=span.ContactWidth.HasValue?(JToken)new JValue(span.ContactWidth.Value):JValue.CreateNull(),
                        ["installation_gap_mm"]=profile.WallSlabInstallationGapMm.HasValue?(JToken)new JValue(profile.WallSlabInstallationGapMm.Value):JValue.CreateNull(),
                        ["gap_already_deducted"]=false,
                        ["source_relation_status"]=slab.BearingReviewed?"confirmed":"candidate",
                        ["relation_status"]=slab.BearingReviewed?"confirmed":"candidate"});
                }
                edgeRows.Add(new JObject{
                    ["edge_id"]=slab.Id+":"+edge.Name,["name"]=edge.Name,
                    ["coordinates_xy_mm"]=new JArray(edge.Coordinates),
                    ["required_for_span_direction"]=edge.RequiredForDirection,
                    ["source_role"]=edge.Role,
                    // Other edges are geometric contacts. Do not silently
                    // promote them to confirmed auxiliary bearing edges.
                    ["auxiliary_support_design_status"]=edge.RequiredForDirection?"not_applicable":"not_classified_by_source",
                    ["source_basis"]=isLive?"live Document geometry and ArrangementEngine.InspectEdges":"existing ArrangementEngine.InspectEdges and BearingSpan.ContactWidth",
                    ["segments"]=spans});
            }
            return edgeRows;
        }

        internal static JObject WallConstruction(EbWallPanel wall)
        {
            return JObject.FromObject(new {wall.TopBaseElev,wall.NotchSide,wall.HasNotch,wall.LapWidth,wall.LapDepth,
                wall.HasParapetWall,wall.ParapetWallHeight,wall.HasRabbet,wall.RabbetTopWidth,wall.RabbetBottomWidth,wall.RabbetDepth,
                wall.HasBottomRabbet,wall.BottomRabbetTopWidth,wall.BottomRabbetBottomWidth,wall.BottomRabbetDepth});
        }
    }

    public partial class Cmd_06_ModularSlicing
    {
        public partial class ModularSlicingPipeline
        {
            /// <summary>Reuse the established stack recognizer without running
            /// old cut generation, optimization, construction or model writes.</summary>
            public static List<WallStack> ReadExistingWallStacks(List<EbWallPanel> walls)
            {
                if(walls==null)throw new ArgumentNullException(nameof(walls));
                return new ModularSlicingPipeline(null,null,null,null).BuildWallStacks(walls);
            }

            internal static JObject ReadWallConstruction(List<EbWallPanel> walls,double lapWidth,double lapDepth,
                double parapetHeight,List<SlicingFloorConstruction> floors,out JObject sections,out JArray issues,
                out JArray exteriorWallIds,IReadOnlyList<EbSlab> slabs=null,IReadOnlyList<string> missingInputs=null)
            {
                var result=new JObject();sections=new JObject();issues=new JArray();exteriorWallIds=new JArray();
                if(walls.Count==0)return result;
                var pipeline=new ModularSlicingPipeline(null,null,null,null){ConstructionLapWidthMm=lapWidth,
                    ConstructionLapDepthMm=lapDepth,ConstructionParapetHeightMm=parapetHeight,FloorConstruction=floors};
                pipeline.ResolveLayoutAxes(walls);
                pipeline.roofContextWalls=walls;
                var outer=pipeline.DetectOuterWalls(walls);
                exteriorWallIds=new JArray(outer.OrderBy(id=>id,StringComparer.Ordinal));
                if(missingInputs?.Count>0)
                {
                    foreach(var wall in walls)
                        issues.Add(new JObject{["element_id"]=wall.UniqueId,["reason"]="wall_construction_requires_review",
                            ["fields"]=new JArray(missingInputs),["message"]="缺少有效墙顶构造尺寸："+string.Join("、",missingInputs)});
                    return result;
                }
                var elevations=new List<double>();
                foreach(var wall in walls)
                {
                    double elevation=Math.Round(wall.BotBaseElev);
                    if(!elevations.Any(e=>Math.Abs(e-elevation)<500))elevations.Add(elevation);
                }
                elevations.Sort();
                foreach(double elevation in elevations)
                {
                    var floorWalls=walls.Where(w=>Math.Abs(w.BotBaseElev-elevation)<500).ToList();
                    foreach(var wall in floorWalls)
                    {
                        try
                        {
                            var construction=pipeline.ReadWallConstruction(wall,floorWalls,walls,outer.Contains(wall.UniqueId),
                                Math.Abs(wall.BotBaseElev-elevations[0])<1,slabs,out JArray ranges);
                            result[wall.UniqueId]=construction;
                            if(ranges!=null)sections[wall.UniqueId]=ranges;
                        }
                        catch(InvalidOperationException error)
                        {issues.Add(new JObject{["element_id"]=wall.UniqueId,["reason"]="wall_construction_requires_review",["message"]=error.Message});}
                    }
                }
                return result;
            }

            private static List<(double U,double V)> ClipPolygonBand(List<(double U,double V)> poly,bool keepAbove,double bound)
            {
                if(poly.Count==0)return poly;
                var output=new List<(double U,double V)>();
                bool Inside(double v)=>keepAbove?v>=bound:v<=bound;
                for(int i=0;i<poly.Count;i++)
                {
                    var cur=poly[i];var prev=poly[(i+poly.Count-1)%poly.Count];
                    bool curIn=Inside(cur.V),prevIn=Inside(prev.V);
                    if(curIn!=prevIn)
                    {
                        double t=(bound-prev.V)/(cur.V-prev.V);
                        output.Add((prev.U+t*(cur.U-prev.U),bound));
                    }
                    if(curIn)output.Add(cur);
                }
                return output;
            }

            private static List<(double Start,double End)> MergeIntervals(IEnumerable<(double Start,double End)> raw)
            {
                var merged=new List<(double Start,double End)>();
                foreach(var r in raw.Where(x=>x.End-x.Start>10).OrderBy(x=>x.Start))
                {
                    if(merged.Count>0&&r.Start<=merged[merged.Count-1].End+10)
                        merged[merged.Count-1]=(merged[merged.Count-1].Start,Math.Max(merged[merged.Count-1].End,r.End));
                    else merged.Add(r);
                }
                return merged;
            }

            private static List<(double Start,double End)> SlabCoverage(EbWallPanel wall,GuiDB.DbPt start,GuiDB.DbPt axis,double length,
                bool hasRightInward,IReadOnlyList<EbSlab> slabs,bool isRoof)
            {
                if(slabs==null||slabs.Count==0)return new List<(double,double)>{(0,length)};
                var floorSlabs=slabs.Where(s=>s!=null&&s.ConPts!=null&&s.ConPts.Count>=4&&Math.Abs(s.Elevation-wall.TopBaseElev)<500).ToList();
                if(floorSlabs.Count==0)
                    return isRoof?new List<(double,double)>{(0,length)}:new List<(double,double)>();
                double inX=hasRightInward?axis.Y:-axis.Y,inY=hasRightInward?-axis.X:axis.X;
                double vMin=wall.Thickness/2.0+10.0,vMax=wall.Thickness/2.0+200.0,edgeSnap=wall.Thickness/2.0+20.0;
                double Clamp(double value)=>Math.Max(0,Math.Min(length,value));
                var raw=new List<(double Start,double End)>();
                foreach(var slab in floorSlabs)
                {
                    var poly=new List<(double U,double V)>(4);
                    for(int i=0;i<4;i++)
                    {
                        double px=slab.ConPts[i].X-start.X,py=slab.ConPts[i].Y-start.Y;
                        poly.Add((px*axis.X+py*axis.Y,px*inX+py*inY));
                    }
                    poly=ClipPolygonBand(poly,true,vMin);
                    poly=ClipPolygonBand(poly,false,vMax);
                    if(poly.Count<2)continue;
                    double uMin=poly.Min(p=>p.U),uMax=poly.Max(p=>p.U);
                    double lo=uMin<=edgeSnap?0:Clamp(uMin),hi=uMax>=length-edgeSnap?length:Clamp(uMax);
                    if(hi-lo>10)raw.Add((lo,hi));
                }
                return MergeIntervals(raw);
            }

            private JObject ReadWallConstruction(EbWallPanel wall,List<EbWallPanel> floorWalls,List<EbWallPanel> walls,
                bool isOuter,bool ground,IReadOnlyList<EbSlab> slabs,out JArray sections)
            {
                sections=null;
                var coverage=UpperCoverage(wall,walls);
                var constructed=ConstructionFor(wall,floorWalls,isOuter,ground,coverage.Count==0);
                var baseProfile=CompleteConstraintSourceCapture.WallConstruction(constructed);
                if(!isOuter)return baseProfile;
                // Use stations in the captured native ConPts frame, which
                // can extend past the node-adjusted recognition axis.
                var start=wall.ConPts[0];var end=wall.ConPts[1];
                var axis=GetDir(start,end);
                double dx=end.X-start.X,dy=end.Y-start.Y,length=Math.Sqrt(dx*dx+dy*dy);
                var offset=ProjectLength(start,axis,GetAxisStart(wall));
                var axisLength=ProjectLength(start,axis,GetAxisEnd(wall))-offset;
                double edgeSnap=wall.Thickness/2.0+20.0;
                double ClampStation(double value)=>Math.Max(0,Math.Min(length,value));
                // The raw end beyond a resolved junction belongs to the last
                // recognized section. It is not a separate roof strip.
                var upperIntervals=coverage.Select(r=>(
                    Start:(r.Item1<=10||r.Item1+offset<=edgeSnap)?0:ClampStation(r.Item1+offset),
                    End:(r.Item2>=axisLength-10||r.Item2+offset>=length-edgeSnap)?length:ClampStation(r.Item2+offset))).ToList();
                var rightIntervals=SlabCoverage(wall,start,axis,length,true,slabs,coverage.Count==0);
                var leftIntervals=SlabCoverage(wall,start,axis,length,false,slabs,coverage.Count==0);
                var internalCuts=upperIntervals.SelectMany(r=>new[]{r.Start,r.End})
                    .Concat(rightIntervals.SelectMany(r=>new[]{r.Start,r.End}))
                    .Concat(leftIntervals.SelectMany(r=>new[]{r.Start,r.End}))
                    .Where(v=>v>10&&v<length-10);
                var cuts=new[]{0.0,length}.Concat(internalCuts).Distinct().OrderBy(v=>v).ToList();
                var ranges=new List<(double Start,double End,bool Roof,bool RightSlab,bool LeftSlab)>();
                for(int i=0;i<cuts.Count-1;i++)
                {
                    double lo=cuts[i],hi=cuts[i+1];
                    bool segRoof=!upperIntervals.Any(r=>Math.Min(hi,r.End)-Math.Max(lo,r.Start)>10);
                    bool segRight=rightIntervals.Any(r=>Math.Min(hi,r.End)-Math.Max(lo,r.Start)>10);
                    bool segLeft=leftIntervals.Any(r=>Math.Min(hi,r.End)-Math.Max(lo,r.Start)>10);
                    if(ranges.Count>0&&ranges.Last().Roof==segRoof&&ranges.Last().RightSlab==segRight&&ranges.Last().LeftSlab==segLeft)
                        ranges[ranges.Count-1]=(ranges.Last().Start,hi,segRoof,segRight,segLeft);
                    else ranges.Add((lo,hi,segRoof,segRight,segLeft));
                }
                JObject ProfileFor(bool segRoof,bool segRight,bool segLeft)
                {
                    if(segRight&&segLeft)
                        return CompleteConstraintSourceCapture.WallConstruction(ConstructionFor(wall,floorWalls,false,ground,segRoof));
                    var built=ConstructionFor(wall,floorWalls,true,ground,segRoof);
                    if(!segRight&&!segLeft)built.HasNotch=false;
                    else if(segRight)built.NotchSide=NotchSideType.右侧;
                    else built.NotchSide=NotchSideType.左侧;
                    return CompleteConstraintSourceCapture.WallConstruction(built);
                }
                var profileMap=new Dictionary<(bool,bool,bool),JObject>();
                JObject GetProfile(bool segRoof,bool segRight,bool segLeft)
                {
                    var key=(segRoof,segRight,segLeft);
                    if(!profileMap.TryGetValue(key,out var cached))
                        profileMap[key]=cached=ProfileFor(segRoof,segRight,segLeft);
                    return cached;
                }
                if(ranges.Count==0)return baseProfile;
                if(ranges.Count==1)return GetProfile(ranges[0].Roof,ranges[0].RightSlab,ranges[0].LeftSlab);
                if(ranges.Count>1)
                {
                    sections=new JArray(ranges.Select(r=>new JObject{["start_mm"]=r.Start,["end_mm"]=r.End,
                        ["construction"]=GetProfile(r.Roof,r.RightSlab,r.LeftSlab).DeepClone()}));
                    return baseProfile;
                }
                return GetProfile(ranges[0].Roof,ranges[0].RightSlab,ranges[0].LeftSlab);
            }
        }
    }
}
