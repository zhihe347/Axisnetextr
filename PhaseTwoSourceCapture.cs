using System;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using EBAPI.Core;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>Actual project source capture; reuses existing input selection,
    /// scalar capture and fingerprint logic. No model writes or node freezing.</summary>
    public static class PhaseTwoSourceCapture
    {
        private static string PackCoords(IEnumerable<double> values)
        {
            return string.Join(",", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
        }

        internal static JObject ParseScalar(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return new JObject();
            var outer = JObject.Parse(content);
            var scalarText = (string)outer["scalar"];
            return string.IsNullOrWhiteSpace(scalarText) ? new JObject() : JObject.Parse(scalarText);
        }

        private static string FindHostWallId(LayoutInputElement opening, IEnumerable<LayoutInputElement> floorWalls)
        {
            var og = opening.Geometry;
            if (og == null || og.Length < 6) return null;
            const double tol=5.0;
            if(Math.Abs(og[3]-og[0])+Math.Abs(og[4]-og[1])<1e-6)return null;
            string match=null;
            foreach(var wall in floorWalls)
            {
                var g=wall.Geometry;
                if(g==null||g.Length<6)continue;
                double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy);
                if(len<=1e-6)continue;
                bool OnAxis(int i)
                {
                    double x=og[i]-g[0],y=og[i+1]-g[1];
                    double along=(x*dx+y*dy)/len;
                    return along>=-tol && along<=len+tol && Math.Abs(x*dy-y*dx)/len<=tol;
                }
                if(!OnAxis(0)||!OnAxis(3))continue;
                // An intersection at the midpoint does not define a host.
                if(match!=null && match!=wall.Id)return null;
                match=wall.Id;
            }
            return match;
        }

        /// <summary>Builds a live in-memory scheme from the current Document elements when the
        /// model was edited after BuiltScheme generation, keeping slab support capture working.</summary>
        internal static bool TryBuildLiveScheme(
            Document document,
            ArrangementWorkspace workspace,
            IList<LayoutInputElement> inputs,
            out ArchitecturalProject liveProject,
            out ArrangementScheme liveScheme)
        {
            var floors = ArrangementModelHost.Floors(document).Select(v => new ArrangementFloor {
                SourceId = v.UniqueId, Name = v.ViewName, Bottom = v.BotLevel, Top = v.TopLevel });
            return TryBuildCapturedScheme(floors,workspace,inputs,out liveProject,out liveScheme,false);
        }

        internal static bool TryBuildCapturedScheme(IEnumerable<ArrangementFloor> floors, ArrangementWorkspace workspace,
            IList<LayoutInputElement> inputs, out ArchitecturalProject liveProject, out ArrangementScheme liveScheme, bool feedback)
        {
            liveProject = new ArchitecturalProject { Sources = new List<DrawingSource>(), Items = new List<ArchitecturalItem>() };
            liveScheme = new ArrangementScheme { Id = "live", IntegralWallPanels = true, Floors = new List<ArrangementFloor>(), Members = new List<ArrangementMember>() };
            var usedFloors = new HashSet<string>(inputs.Select(x => x.FloorId).Where(x => !string.IsNullOrEmpty(x)));
            var floorById = new Dictionary<string, ArrangementFloor>();
            foreach (var v in floors)
            {
                if (!usedFloors.Contains(v.SourceId)) continue;
                liveProject.Sources.Add(new DrawingSource { Id = v.SourceId, FloorName = v.Name, Bottom = v.Bottom, Top = v.Top });
                liveScheme.Floors.Add(v);
                floorById[v.SourceId] = v;
            }
            if (floorById.Count == 0) return false;

            var priorMembers = new Dictionary<string, ArrangementMember>();
            if (workspace?.Schemes != null)
            {
                foreach (var scheme in workspace.Schemes.OrderByDescending(s => s.Id == workspace.BuiltSchemeId))
                    foreach (var m in scheme.Members ?? Enumerable.Empty<ArrangementMember>())
                        if (!string.IsNullOrEmpty(m.Id) && !priorMembers.ContainsKey(m.Id))
                            priorMembers[m.Id] = m;
            }
            var bindingMemberByNative = new Dictionary<string, string>();
            if (workspace?.Bindings != null)
            {
                foreach (var b in workspace.Bindings)
                    if (!string.IsNullOrEmpty(b.NativeId) && !string.IsNullOrEmpty(b.MemberId) && !bindingMemberByNative.ContainsKey(b.NativeId))
                        bindingMemberByNative[b.NativeId] = b.MemberId;
            }

            var wallsByFloor = inputs.Where(e => e.Kind == "wall").GroupBy(e => e.FloorId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var e in inputs)
            {
                if (!floorById.TryGetValue(e.FloorId, out var floor)) continue;
                var sc = ParseScalar(e.Content);
                if (e.Kind == "wall" && e.Geometry != null && e.Geometry.Length >= 6)
                {
                    liveScheme.Members.Add(new ArrangementMember
                    {
                        Id = e.Id, FloorId = e.FloorId, Kind = "wall", Included = true, StructuralRole = "Bearing",
                        Thickness = (double?)sc["Thickness"],
                        Coordinates = PackCoords(new[] { e.Geometry[0], e.Geometry[1], e.Geometry[3], e.Geometry[4] }),
                        SourceIds = new List<string> { e.Id }
                    });
                }
                else if (e.Kind == "slab" && e.Geometry != null && e.Geometry.Length >= 6)
                {
                    ArrangementMember prior = null;
                    var memberId = (string)sc["ArrangementMemberId"];
                    if (!string.IsNullOrEmpty(memberId)) priorMembers.TryGetValue(memberId, out prior);
                    if (prior == null && bindingMemberByNative.TryGetValue(e.Id, out var boundId)) priorMembers.TryGetValue(boundId, out prior);
                    var dir = (string)sc["LayoutSpanDirection"] ?? prior?.Direction;
                    if (string.IsNullOrEmpty(dir) && !feedback) continue;
                    var xy = new List<double>();
                    int vertexCount = e.Geometry.Length >= 15 ? (e.Geometry.Length / 3) - 1 : e.Geometry.Length / 3;
                    for (int k = 0; k < vertexCount; k++) { xy.Add(e.Geometry[3 * k]); xy.Add(e.Geometry[3 * k + 1]); }
                    double floorTop = floor.Top ?? 0;
                    double elev = (double?)sc["Elevation"] ?? floorTop;
                    liveScheme.Members.Add(new ArrangementMember
                    {
                        Id = e.Id, FloorId = e.FloorId, Kind = "slab", Included = true,
                        Thickness = (double?)sc["Thickness"] ?? prior?.Thickness,
                        LevelOffset = elev - floorTop,
                        Direction = dir,
                        Name = prior?.Name,
                        DirectionLocked = prior?.DirectionLocked == true,
                        Locked = prior?.Locked == true || !string.IsNullOrEmpty((string)sc["SlicingSchemeId"]) ||
                            !string.IsNullOrEmpty((string)sc["ParentElementUid"]) || !string.IsNullOrEmpty((string)sc["SegmentId"]),
                        BearingReviewed = (string)sc["SlicingReviewStatus"] != LayoutFeedbackSource.PendingBearing &&
                            (prior != null ? prior.BearingReviewed && prior.Direction == dir : !feedback && !string.IsNullOrEmpty((string)sc["ArrangementMemberId"])),
                        CantileverRootEdge = (string)sc["CantileverRootEdge"] ?? prior?.CantileverRootEdge,
                        RequiredBearing = prior?.RequiredBearing,
                        Coordinates = PackCoords(xy),
                        SourceIds = new List<string> { e.Id }
                    });
                }
                else if (e.Kind == "opening" && e.Geometry != null && e.Geometry.Length >= 6)
                {
                    var hostId = wallsByFloor.TryGetValue(e.FloorId, out var fw) ? FindHostWallId(e, fw) : null;
                    if (string.IsNullOrEmpty(hostId)) continue;
                    double? height = (double?)sc["OpeningHeight"];
                    double? sill = (double?)sc["SillHeight"] ?? (double?)sc["OpeningBaseOffset"];
                    if (!sill.HasValue && (bool?)sc["IsDoor"] == true) sill = 0.0;
                    liveProject.Items.Add(new ArchitecturalItem
                    {
                        Id = e.Id, SourceId = e.FloorId, ParentId = hostId, Kind = "门窗洞口",
                        Coordinates = PackCoords(new[] { e.Geometry[0], e.Geometry[1], e.Geometry[3], e.Geometry[4] }),
                        Height = height, Sill = sill, Excluded = false
                    });
                }
            }
            return liveScheme.Members.Any(m => m.Kind == "slab");
        }

        internal static ArrangementScheme MatchingBuiltScheme(ArrangementWorkspace workspace,IEnumerable<LayoutInputElement> inputs)
        {
            if(workspace?.Bindings==null||workspace.Bindings.Count==0||string.IsNullOrEmpty(workspace.ModelStamp))return null;
            var ids=new HashSet<string>(workspace.Bindings.Select(b=>b.NativeId));
            var captured=inputs.ToList();
            if(captured.Count!=ids.Count||!ids.SetEquals(captured.Select(e=>e.Id))||
                StructuralLayoutWorkflow.InputFingerprint(captured)!=workspace.ModelStamp)return null;
            return workspace.Schemes.FirstOrDefault(s=>s.Id==workspace.BuiltSchemeId&&ArrangementEngine.Stamp(s)==workspace.BuiltStamp);
        }
        public static JObject Inspect(Document document,SlicingCostProfile profile)
        {
            if(document==null||profile==null)throw new ArgumentNullException();
            var inputs=StructuralLayoutHost.Capture(document);
            return new JObject{
                ["schema"]="easybim-phase-two-source-audit-v1",["read_only"]=true,
                ["source_fingerprint"]=StructuralLayoutWorkflow.InputFingerprint(inputs),
                ["source_elements"]=JArray.FromObject(inputs),["project_conditions"]=JObject.FromObject(profile),
                ["missing_project_conditions"]=JArray.FromObject(profile.PhaseTwoMissingInputs()),
                ["counts"]=new JObject{["walls"]=inputs.Count(x=>x.Kind=="wall"),
                    ["slabs"]=inputs.Count(x=>x.Kind=="slab"),["openings"]=inputs.Count(x=>x.Kind=="opening")},
                ["input_selection_confirmed"]=false,["engineering_status"]="not_checked",["deployment_ready"]=false};
        }

        public static JObject Capture(Document document,bool directExistingModel,SlicingCostProfile profile)
            =>Capture(document,directExistingModel,profile,false);

        internal static JObject Capture(Document document,bool directExistingModel,SlicingCostProfile profile,bool allowEngineeringPending)
        {
            if(document==null||profile==null)throw new ArgumentNullException();
            HashSet<string> ids;string token,reason;
            if(!StructuralLayoutHost.TryGetSlicingInput(document,directExistingModel,out ids,out token,out reason))
                throw new InvalidOperationException(reason);
            var inputs=StructuralLayoutHost.Capture(document).Where(x=>ids.Contains(x.Id)).ToList();
            var sourceWallIds=new HashSet<string>(inputs.Where(x=>x.Kind=="wall").Select(x=>x.Id));
            var architecture=ArchitecturalWorkflowHost.Current(document);
            var supports=new JObject();
            string supportIssue=null;
            try
            {
            var workspace=architecture.Structure;
            var built=MatchingBuiltScheme(workspace,inputs);
            bool isLive=false;
            var supportArchitecture=architecture;
            var supportScheme=built;
            if(supportScheme==null&&TryBuildLiveScheme(document,workspace,inputs,out var liveProject,out var liveScheme))
            {
                supportArchitecture=liveProject;
                supportScheme=liveScheme;
                isLive=true;
            }
            if(supportScheme!=null)
                foreach(var slab in supportScheme.Members.Where(m=>m.Kind=="slab"&&m.Included))
                {
                    string nativeSlabId=isLive?slab.Id:workspace.Bindings.FirstOrDefault(b=>b.MemberId==slab.Id)?.NativeId;
                    if(string.IsNullOrEmpty(nativeSlabId)||!ids.Contains(nativeSlabId))continue;
                    var existing=ArrangementEngine.Supports(supportArchitecture,supportScheme,slab,slab.Direction);
                    var support=PhaseTwoModelAdapter.SupportSnapshot(slab,existing,profile);
                    support["source_member_id"]=slab.Id;support["slab_id"]=nativeSlabId;
                    foreach(JObject segment in (JArray)support["support_segments"])
                    {
                        string rawWallId=(string)segment["wall_id"];
                        string nativeWallId=isLive
                            ?(sourceWallIds.Contains(rawWallId)?rawWallId:null)
                            :workspace.Bindings.FirstOrDefault(b=>b.MemberId==rawWallId&&sourceWallIds.Contains(b.NativeId))?.NativeId;
                        segment["wall_id"]=nativeWallId==null?JValue.CreateNull():(JToken)nativeWallId;
                    }
                    supports[nativeSlabId]=support;
                }
            }
            catch(Exception error) when(allowEngineeringPending&&CompleteConstraintSourceCapture.IsPendingInputError(error))
            {
                supportIssue=error.Message;
            }
            var snapshot=new JObject{
                ["schema"]="easybim-phase-two-source-v1",["read_only"]=true,
                ["input_token"]=token,["source_fingerprint"]=StructuralLayoutWorkflow.InputFingerprint(inputs),
                ["source_elements"]=JArray.FromObject(inputs),
                ["existing_structure"]=architecture.Structure==null?JValue.CreateNull():JToken.FromObject(architecture.Structure),
                ["slab_support_snapshots"]=supports,
                ["project_conditions"]=JObject.FromObject(profile),
                ["missing_project_conditions"]=JArray.FromObject(profile.PhaseTwoMissingInputs()),
                ["counts"]=new JObject{
                    ["walls"]=inputs.Count(x=>x.Kind=="wall"),["slabs"]=inputs.Count(x=>x.Kind=="slab"),
                    ["openings"]=inputs.Count(x=>x.Kind=="opening")},
                ["engineering_status"]="not_checked",["deployment_ready"]=false};
            if(supportIssue!=null)CompleteConstraintSourceCapture.AddPendingInput(snapshot,"slab_support_snapshots",supportIssue);
            StructuralLayoutHost.RequireSlicingInputUnchanged(document,directExistingModel,token);
            return snapshot;
        }
    }
}
