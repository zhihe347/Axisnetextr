using System;
using System.Collections.Generic;
using System.Linq;
using EBAPI.Core;
using EBCore;
using GuiDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed partial class LayoutFeedbackSource
    {
        internal const string PendingBearing = "跨向调整，支承待核";
        public ArchitecturalProject Project { get; private set; }
        public ArrangementScheme Scheme { get; private set; }
        public bool Live { get; private set; }
        public string Fingerprint { get; private set; }
        public string Blocked { get; private set; }
        public List<PartitionConflict> Conflicts { get; private set; }
        internal JObject Snapshot;
        private readonly Dictionary<string,string> members = new Dictionary<string,string>();
        private readonly Dictionary<string,string> native = new Dictionary<string,string>();

        public static LayoutFeedbackSource Read(ArchitecturalProject project, JObject source, JObject report)
        {
            var inputs = source["source_elements"].ToObject<List<LayoutInputElement>>();
            var item = new LayoutFeedbackSource { Snapshot = source, Fingerprint = StructuralLayoutWorkflow.InputFingerprint(inputs) };
            if ((string)source["source_fingerprint"] != item.Fingerprint)
                throw new InvalidOperationException("划分输入与模型不一致，请重新读取。");
            item.Conflicts = PartitionDiagnostics.Read(report,item.Fingerprint);
            var workspace = project?.Structure;
            var built = PhaseTwoSourceCapture.MatchingBuiltScheme(workspace,inputs)
                ?? MatchingReviewSource(workspace,inputs,item.Fingerprint);
            if (built != null)
            {
                item.Project = project;
                item.Scheme = built;
                foreach (var entry in workspace.Bindings)
                {
                    item.members[entry.NativeId] = entry.MemberId;
                    if (inputs.Any(e => e.Id == entry.NativeId && e.Kind != "opening"))
                        item.native[entry.MemberId] = entry.NativeId;
                }
                if (workspace.SelectedId != built.Id) item.Blocked = "当前选中方案与模型来源不同，请切换至已建方案。";
            }
            else
            {
                item.Live = true;
                var floors = inputs.GroupBy(x => x.FloorId).Select(g => {
                    var head = g.First();
                    var levels = JObject.Parse(head.Content);
                    return new ArrangementFloor { SourceId = head.FloorId, Name = head.FloorName,
                        Bottom = (double?)levels["bottom"], Top = (double?)levels["top"] };
                }).ToList();
                PhaseTwoSourceCapture.TryBuildCapturedScheme(floors,workspace,inputs,out var liveProject,out var liveScheme,true);
                item.Project = liveProject;
                item.Scheme = liveScheme;
                item.Scheme.Name = "当前模型";
                // Temporary plan references follow the drawing from top to bottom,
                // left to right. Keep native identifiers in the bindings and tooltips.
                foreach (var group in liveScheme.Members.GroupBy(m=>new {m.FloorId,m.Kind}))
                {
                    int index=0;
                    var ordered=group.Select(m=>new { m,g=ArrangementEngine.Geometry(liveScheme,m) })
                        .OrderByDescending(v=>v.g.Where((x,i)=>i%2==1).Max())
                        .ThenBy(v=>v.g.Where((x,i)=>i%2==0).Min()).ThenBy(v=>v.m.Id,StringComparer.Ordinal);
                    foreach(var v in ordered)
                    {
                        index++;
                        if(string.IsNullOrWhiteSpace(v.m.Name)) v.m.Name=(v.m.Kind=="wall"?"墙 ":"板区 ")+index.ToString("00");
                    }
                }
                foreach (var e in inputs)
                {
                    item.native[e.Id] = item.members[e.Id] = e.Id;
                    if (e.Kind != "opening" || liveProject.Items.Any(o => o.Id == e.Id)) continue;
                    item.Conflicts.Add(new PartitionConflict { ElementId = e.Id, Floor = e.FloorName,
                        Reason = "洞口归属待核", Detail = "未能唯一确定宿主墙，涉及的板区保留原跨向。" });
                    var opening=e.Geometry;
                    var margin=liveScheme.Members.Where(m=>m.FloorId==e.FloorId && m.Kind=="wall")
                        .Select(w=>(w.Thickness??0)/2).DefaultIfEmpty().Max()+ArrangementEngine.Tolerance;
                    foreach (var slab in liveScheme.Members.Where(m => m.FloorId == e.FloorId && m.Kind == "slab"))
                    {
                        var xy=ArrangementEngine.Geometry(liveScheme,slab);
                        bool Overlaps(int axis)
                        {
                            var coords=xy.Where((v,i)=>i%2==axis);
                            return Math.Max(opening[axis],opening[axis+3])+margin>=coords.Min() &&
                                Math.Min(opening[axis],opening[axis+3])-margin<=coords.Max();
                        }
                        if(opening==null || opening.Length<6 || (Overlaps(0)&&Overlaps(1)))slab.Locked=true;
                    }
                }
                if (workspace?.Bindings?.Count > 0)
                    item.Blocked = "模型与原方案已不一致。请先在结构布置中核对来源。";
            }
            if (inputs.Any(e => e.Kind != "opening" && IsPartitioned(PhaseTwoSourceCapture.ParseScalar(e.Content))))
                item.Blocked = "该模型已有划分成果。请在划分前的原模型上调整布置。";
            return item;
        }
        // Earlier workbenches could overwrite the active member's review on
        // close. Only recognize that exact round-trip on a throwaway copy.
        // The stored scheme remains unconfirmed. Built-model write gates still apply.
        private static ArrangementScheme MatchingReviewSource(ArrangementWorkspace workspace,
            List<LayoutInputElement> inputs,string fingerprint)
        {
            if (workspace?.Bindings==null || workspace.Schemes==null || workspace.ModelStamp!=fingerprint ||
                workspace.Bindings.Count!=inputs.Count || string.IsNullOrEmpty(workspace.BuiltStamp) ||
                !new HashSet<string>(workspace.Bindings.Select(b=>b.NativeId)).SetEquals(inputs.Select(e=>e.Id)))return null;
            var original=workspace.Schemes.FirstOrDefault(s=>s.Id==workspace.BuiltSchemeId);
            if(original==null || original.ConfirmedStamp!=null)return null;
            var prior=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(original));
            var stale=prior.Members.Where(m=>!m.Reviewed && string.IsNullOrWhiteSpace(m.Note)).ToList();
            if(stale.Count!=1)return null;
            stale[0].Reviewed=true;
            stale[0].Note="随方案确认生成模型。";
            return ArrangementEngine.Stamp(prior)==workspace.BuiltStamp ? original : null;
        }

        private static bool IsPartitioned(JObject scalar) =>
            new [] {"SlicingSchemeId", "ParentElementUid", "SegmentId"}.Any(k => !string.IsNullOrWhiteSpace((string)scalar[k]));

        public LayoutAssessment Analyze(FeedbackLimits limits) =>
            ArrangementFeedback.Analyze(Project,Scheme,limits,Conflicts,members,Live);

        internal static void UpdateSpan(LayoutInputElement element,string direction)
        {
            var content = JObject.Parse(element.Content);
            var fields = PhaseTwoSourceCapture.ParseScalar(element.Content);
            fields["LayoutSpanDirection"] = direction;
            fields["SlicingReviewStatus"] = PendingBearing;
            content["scalar"] = new JObject(fields.Properties().OrderBy(x => x.Name,StringComparer.Ordinal)).ToString(Formatting.None);
            element.Content = content.ToString(Formatting.None);
        }

        // Simulate a change on a fresh copy. Rebuild both support representations,
        // including secondary contacts. Never transplant old checked support flags.
        public JObject Trial(LayoutAssessment assessment, IEnumerable<LayoutChange> selected)
        {
            var choices = selected.ToList();
            if (choices.Count == 0 || choices.Any(c => c.Kind != "direction"))
                throw new InvalidOperationException("板区分合或墙体变更需在结构布置中生成新方案。");
            if (assessment.SchemeStamp != ArrangementEngine.Stamp(Scheme))
                throw new InvalidOperationException("研判期间原布置发生变化。");
            var next = assessment.Preview(choices);
            var trial = (JObject)Snapshot.DeepClone();
            var list = trial["source_elements"].ToObject<List<LayoutInputElement>>();
            var profile = new SlicingCostProfile { WallSlabInstallationGapMm = (decimal)assessment.Limits.InstallationGap };
            var support = trial["slab_support_snapshots"] as JObject ?? new JObject();
            var contacts = trial["actual_support_edge_snapshots"] as JObject ?? new JObject();
            string Native(string id) => native.TryGetValue(id,out string result) ? result : null;
            foreach (var option in choices)
            {
                string id = Native(option.MemberId);
                var element = list.Single(x => x.Id == id && x.Kind == "slab");
                var slab = next.Members.Single(x => x.Id == option.MemberId);
                if (!ArrangementFeedback.CheckSpan(Project,next,slab,slab.Direction,assessment.Limits).Ok)
                    throw new InvalidOperationException(option.Member + " 的支承条件已变更。");
                UpdateSpan(element,slab.Direction);
                var span = ArrangementEngine.Supports(Project,next,slab,slab.Direction);
                var rows = PhaseTwoModelAdapter.SupportSnapshot(slab,span,profile);
                rows["source_member_id"] = slab.Id;
                rows["slab_id"] = id;
                foreach (JObject segment in (JArray)rows["support_segments"])
                    segment["wall_id"] = Native((string)segment["wall_id"]);
                support[id] = rows;
                contacts[id] = new JObject { ["slab_id"] = id, ["source_member_id"] = slab.Id,
                    ["span_direction"] = slab.Direction, ["bearing_reviewed"] = false,
                    ["edges"] = CompleteConstraintSourceCapture.CaptureEdges(ArrangementEngine.InspectEdges(Project,next,slab),slab,profile,Live,Native) };
            }
            trial["source_elements"] = JArray.FromObject(list);
            trial["slab_support_snapshots"] = support;
            trial["actual_support_edge_snapshots"] = contacts;
            trial["source_fingerprint"] = StructuralLayoutWorkflow.InputFingerprint(list);
            trial["input_token"] = "layout-trial:" + (string)trial["source_fingerprint"];
            trial["existing_structure"] = JValue.CreateNull();
            trial.Remove("complete_support_context_recovery");
            trial.Remove("support_context_recovery");
            return trial;
        }

        internal void ApplyLive(Document doc, LayoutAssessment assessment, List<LayoutChange> choices, string testedFingerprint, Action publish)
        {
            if (!Live || Blocked != null) throw new InvalidOperationException(Blocked ?? "请在布置方案中调整。");
            var trial = Trial(assessment,choices);
            if (string.IsNullOrEmpty(testedFingerprint) || testedFingerprint != (string)trial["source_fingerprint"])
                throw new InvalidOperationException("选项已改变，请重新试排。");
            StructuralLayoutHost.RequireSlicingInputUnchanged(doc,true,(string)Snapshot["input_token"]);
            var directions = choices.ToDictionary(c => c.MemberId,c => c.Direction);
            var targets = ArrangementModelHost.Floors(doc).SelectMany(v => doc.GetElements(v)).OfType<EbSlab>()
                .Where(s => directions.ContainsKey(s.UniqueId)).GroupBy(s => s.UniqueId).Select(g => g.First()).ToList();
            if (targets.Count != directions.Count) throw new InvalidOperationException("楼板已变化，请重新研判。");
            var ids = new HashSet<string>(trial["source_elements"].Select(e => (string)e["Id"]));
            string ReadBack()
            {
                var captured = StructuralLayoutHost.Capture(doc).ToList();
                if (!ids.SetEquals(captured.Select(e=>e.Id))) return null;
                return StructuralLayoutWorkflow.InputFingerprint(captured);
            }
            if (ReadBack() != Fingerprint) throw new InvalidOperationException("模型或构件范围已变化，请重新研判。");
            using (new Transaction("调整楼板跨向"))
            {
                bool previous = TransManager.TransClose;
                TransManager.TransClose = true;
                try
                {
                    ChangeDirections(targets,directions,Fingerprint,testedFingerprint,s=>s.Activate(),ReadBack,publish);
                }
                finally { TransManager.TransClose = previous; }
            }
            StructuralLayoutHost.Invalidate(doc);
        }

        internal static void ChangeDirections(List<EbSlab> targets,Dictionary<string,string> directions,
            string original,string expected,Action<EbSlab> activate,Func<string> readBack,Action publish)
        {
            if (targets.Count == 0 || targets.Count != directions.Count ||
                !new HashSet<string>(targets.Select(s=>s.UniqueId)).SetEquals(directions.Keys) ||
                directions.Values.Any(d=>d!="X" && d!="Y") || string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(original))
                throw new InvalidOperationException("本次跨向调整的构件或方向不完整。");
            var before = targets.Select(s => new { Slab = s, s.LayoutSpanDirection, s.SlicingReviewStatus }).ToList();
            try
            {
                foreach (var slab in targets)
                {
                    slab.LayoutSpanDirection = directions[slab.UniqueId];
                    slab.SlicingReviewStatus = PendingBearing;
                    activate(slab);
                }
                if (readBack() != expected) throw new InvalidOperationException("模型回读与试排输入不一致。");
                // Finish materialising the reviewed rows inside the same edit. No
                // solver or background task is started while the transaction is open.
                publish?.Invoke();
            }
            catch (Exception failure)
            {
                var errors = new List<Exception>();
                foreach (var row in before)
                {
                    try
                    {
                        row.Slab.LayoutSpanDirection = row.LayoutSpanDirection;
                        row.Slab.SlicingReviewStatus = row.SlicingReviewStatus;
                    }
                    catch (Exception ex) { errors.Add(ex); }
                }
                foreach (var row in before)
                    try { activate(row.Slab); } catch (Exception ex) { errors.Add(ex); }
                try
                {
                    if (readBack()!=original) errors.Add(new InvalidOperationException("回读与修改前不同。"));
                }
                catch (Exception ex) { errors.Add(ex); }
                if (errors.Count>0)
                    throw new AggregateException("跨向未能完整恢复，请核对相关楼板。",new[]{failure}.Concat(errors));
                throw new InvalidOperationException(failure.Message+" 已恢复原跨向和支承复核状态。",failure);
            }
        }
    }
}
