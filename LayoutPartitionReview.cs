using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using GuiDB;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public partial class PlugIn_SlicingPanel
    {
        // One session per dialog. Nothing in this class is allowed to edit
        // the document. The only link to the live input is verifyOriginal.
        internal sealed class LayoutRunReview
        {
            private readonly string python, services, output;
            private readonly JObject original;
            private readonly SlicingCostProfile profile;
            private readonly bool waiveHeight, directTarget;
            private readonly Dispatcher dispatcher;
            private readonly Action verifyOriginal;
            private JObject previous,reviewedInput;
            private bool previousWeighted;
            private readonly int knownBlockedWalls;
            internal readonly string Operation;
            internal JObject Source { get; private set; }
            internal JObject Report { get; private set; }
            internal SlicingCostProfile Profile { get; private set; }
            internal string Approved { get; private set; }
            internal int BaselineRuns { get; private set; }
            private bool Weighted => UsesPartitionWeights(Operation);

            internal LayoutRunReview(string serviceRoot,string outputFolder,JObject snapshot,JObject priorResult,
                SlicingCostProfile profile,string operation,bool skipHeight,bool live,Dispatcher ui,Action verify)
            {
                services = CompleteConstraintRunner.ResolveServices(serviceRoot,out bool dev);
                python = CompleteConstraintRunner.FindPython(services,dev);
                output = outputFolder;
                dispatcher = ui;
                dispatcher.VerifyAccess();
                verifyOriginal = verify ?? throw new ArgumentNullException(nameof(verify));
                original = (JObject)snapshot.DeepClone();
                this.profile = CopyProfile(profile);
                Operation = operation;
                waiveHeight = skipHeight;
                directTarget = live;
                if (Weighted && MatchesWeightControls(priorResult) &&
                    (string)priorResult["source_fingerprint"]==(string)original["source_fingerprint"] &&
                    (string)priorResult["status"]=="weight_grid_candidate_paths_unavailable")
                    knownBlockedWalls=BlockedWallCount(priorResult,original,operation);
                JObject known = Weighted && MatchesWeightControls(priorResult)
                    ? PrimaryWeighted(priorResult) : priorResult?["first_partition_preview"] as JObject;
                if (Matches(original,known?["geometry_result"]) && (string)known?["status"] == "preview_available")
                {
                    previous = (JObject)known.DeepClone();
                    previousWeighted = (bool?)known["weight_grid_measurement"] == true;
                }
            }

            private static SlicingCostProfile CopyProfile(SlicingCostProfile source) =>
                JObject.FromObject(source).ToObject<SlicingCostProfile>();

            private static bool Matches(JObject source,JToken geometry) =>
                !string.IsNullOrWhiteSpace((string)source["source_fingerprint"]) &&
                !string.IsNullOrWhiteSpace((string)source["input_token"]) &&
                (string)geometry?["source_fingerprint"] == (string)source["source_fingerprint"] &&
                (string)geometry?["input_token"] == (string)source["input_token"];

            private bool MatchesWeightControls(JObject result) =>
                (string)result?["operation"] == "weight_grid" &&
                    ((int?)result["candidate_domain"]?["wall_exception_limit"] ?? (int?)result["wall_exception_limit"] ?? 4)==profile.EffectiveTargets.WallRemainderLimit &&
                (string)result["junction_height_check"] == (waiveHeight ? "waived_for_this_run" : "required") &&
                (Operation == FixedWeightPartition
                ? profile.EffectiveTargets.Matches(result["selected_weights_pct"] as JArray) &&
                  ((int?)result["fixed_scheme_count_requested"]==profile.EffectiveTargets.SchemeCount ||
                            (result["fixed_scheme_count_requested"]==null &&
                             (string)result["status"]=="weight_grid_candidate_paths_unavailable"))
                    : result["selected_weights_pct"] == null);

            private JObject PrimaryWeighted(JObject result)
            {
                var first = (result?["partition_previews"] as JArray)?.OfType<JObject>().FirstOrDefault();
                if ((bool?)first?["weight_grid_measurement"] != true || !(first["weight_grid_metrics"] is JObject) ||
                    !(first["weight_grid_scenarios"] is JArray scenarios) || scenarios.Count == 0) return null;
                if (Operation == FixedWeightPartition && !scenarios.OfType<JObject>().Any(s =>
                    (int?)s["scheme_number"] == 1 && s["weights_pct"] is JArray weights &&
                    profile.EffectiveTargets.Matches(weights))) return null;
                return first;
            }

            // Reuse the old rates and construction settings. Contact approvals
            // are bound to the old model fingerprint, including on other slabs.
            private void Prepare(JObject trial)
            {
                var inputs = trial["source_elements"].ToObject<List<LayoutInputElement>>();
                string fingerprint = StructuralLayoutWorkflow.InputFingerprint(inputs);
                if (fingerprint != (string)trial["source_fingerprint"] ||
                    (string)trial["input_token"] != "layout-trial:" + fingerprint ||
                    !new HashSet<string>(original["source_elements"].Select(e => (string)e["Id"]))
                        .SetEquals(inputs.Select(e => e.Id)))
                    throw new InvalidOperationException("试排的构件范围或布置已经改变。");
                Source = (JObject)trial.DeepClone();
                // Calculate the eventual whole-model identity before solving.
                // Never patch a returned geometry or transplant a pricing receipt.
                if (directTarget) Source["input_token"] = StructuralLayoutHost.ModelToken(fingerprint);
                Profile = CopyProfile(profile);
                Profile.Complete?.AuxiliaryEdgeReviews?.Clear();
                if (IsRankedLike(Operation))
                {
                    if (Profile.ProjectCostTable == null) Profile.ProjectCostTable = new SlicingProjectCostInputs();
                    SlicingProjectCostTable.FillModelArea(Profile.ProjectCostTable,Source);
                }
                Source["project_conditions"] = JObject.FromObject(Profile);
                Source["missing_project_conditions"] = JArray.FromObject(Profile.PhaseTwoMissingInputs());
                foreach (var entry in (Source["actual_support_edge_snapshots"] as JObject ?? new JObject()).Properties())
                {
                    if (!(entry.Value["edges"] is JArray edges)) continue;
                    foreach (var edge in edges.OfType<JObject>().Where(e => (bool?)e["required_for_span_direction"] == false))
                    {
                        edge["auxiliary_support_design_status"] = "not_classified_by_source";
                        edge.Remove("auxiliary_support_review_basis");
                        edge.Remove("auxiliary_support_review_fingerprint");
                        foreach (var segment in (edge["segments"] as JArray ?? new JArray()).OfType<JObject>())
                            segment["relation_status"] = (string)segment["source_relation_status"] ?? "candidate";
                    }
                    CompleteConstraintSourceCapture.ApplyAuxiliaryReviews(Profile,fingerprint,entry.Name,edges);
                }
            }

            internal Task<LayoutTrialResult> Review(JObject trial,CancellationToken cancel,Action<string> progress) =>
                ReviewCore(trial,cancel,progress,false);

            internal Task<LayoutTrialResult> ReviewPlacement(JObject trial,CancellationToken cancel,Action<string> progress) =>
                ReviewCore(trial,cancel,progress,true);

            private async Task<LayoutTrialResult> ReviewCore(JObject trial,CancellationToken cancel,Action<string> progress,bool draftOnly)
            {
                dispatcher.VerifyAccess();
                Approved = null;
                reviewedInput = null;
                Report = null;
                cancel.ThrowIfCancellationRequested();
                verifyOriginal();
                var inputCopy = (JObject)trial.DeepClone();
                Prepare(trial);
                var parameters = PartitionParameters(Source,Operation,Profile,waiveHeight);
                if (draftOnly)
                {
                    if (directTarget || !Weighted) throw new InvalidOperationException("调整试排只用于新建布置方案。");
                    parameters["placement_trial"]=true;
                }
                var gateway = CompleteNativeDetailGateway.CreateTrialGateway(Source,dispatcher,
                    IsRankedLike(Operation) ? Profile : null,IsRankedLike(Operation),verifyOriginal);
                // A failed partition is an observation too. A relaxed rerun of that
                // same model is neither a like-for-like comparison nor a prerequisite.
                if (!draftOnly && previous == null && knownBlockedWalls==0)
                {
                    BaselineRuns++;
                    var geometryParameters = new JObject { ["table_types"] =
                        CompleteProjectAdapter.ProductionTableInputs(profile.Complete ?? new CompleteProjectConditions()) };
                    var baseline = await LayoutTrialRunner.Preview(python,services,output,original,geometryParameters,
                        "原布置几何试排",cancel,progress);
                    if ((string)baseline["status"] != "search_incomplete") previous = baseline;
                    else return Unavailable(baseline,"原布置试排尚未完成。");
                }
                cancel.ThrowIfCancellationRequested();
                await dispatcher.InvokeAsync(verifyOriginal,DispatcherPriority.Normal,cancel).Task;
                progress?.Invoke(draftOnly ? "检查调整后的墙板和楼板…" : Weighted ? "按当前权重划分并计价…" : "计算调整方案…");
                Report = await CompleteConstraintRunner.RunWithBackgroundGatewayAsync(python,services,output,Source,
                    PartitionSettings(Operation),parameters,Operation == FixedWeightPartition ? "weight_grid" : Operation,
                    draftOnly ? 120 : PartitionBudget(Operation,Source),gateway,cancel,progress);
                cancel.ThrowIfCancellationRequested();
                await dispatcher.InvokeAsync(verifyOriginal,DispatcherPriority.Normal,cancel).Task;
                var evaluation = draftOnly ? InspectPlacement(parameters) : Inspect();
                cancel.ThrowIfCancellationRequested();
                Approved = evaluation.Fingerprint;
                if (Approved != null) reviewedInput = inputCopy;
                return evaluation;
            }

            private LayoutTrialResult Unavailable(JObject result,string message,JObject preview=null)
            {
                string fingerprint = (string)Source["source_fingerprint"];
                var issues = PartitionDiagnostics.Read(result,fingerprint);
                if ((string)result?["status"] == "weight_grid_candidate_paths_unavailable")
                {
                    message = PartitionDiagnostics.PathMessage(result,Source);
                    var first = issues.FirstOrDefault(i => i.Geometry);
                    if (first != null) first.Detail = message;
                }
                else if (string.IsNullOrWhiteSpace(message)) message = issues.FirstOrDefault()?.Detail ?? "未得到可用划分。";
                if (issues.Count == 0) issues.Add(new PartitionConflict { Reason = "划分待核", Detail = message });
                return new LayoutTrialResult {
                    Before = LayoutTrialPlan.Read(previous), After = LayoutTrialPlan.Read(preview), Findings = issues,
                    Summary = message + "\n保留原布置。"
                };
            }

            private LayoutTrialResult InspectPlacement(JObject parameters)
            {
                var result=Report?["result"] as JObject;
                if ((string)Report?["execution"]!="completed" || result==null)
                    return Unavailable(null,"调整试排未完成。"+((string)Report?["error"]??""));
                if ((string)result["operation"]!="weight_grid" ||
                    (string)result["source_fingerprint"]!=(string)Source["source_fingerprint"] ||
                    (bool?)result["automatic_model_writeback"]!=false || !MatchesWeightControls(result))
                    return Unavailable(null,"试排对象或划分条件已变，请重新检查所选调整。");

                string status=(string)result["status"];
                if (status!="placement_preview_available")
                {
                    var checks=(result["placement_checks"] as JArray)?.OfType<JObject>().ToList();
                    var conflict=checks?.SelectMany(c=>(c["conflicts"] as JArray??new JArray()).OfType<JObject>()).FirstOrDefault();
                    string detail=null;
                    if(conflict!=null)
                    {
                        var issues=PartitionDiagnostics.Read(new JObject {["preliminary_conflicts"]=new JArray(conflict)},
                            (string)Source["source_fingerprint"]);
                        detail=issues.FirstOrDefault()?.Detail;
                    }
                    if (string.IsNullOrWhiteSpace(detail))
                    {
                        if(status=="placement_no_solution")detail="各墙段无法组成同时满足节点和板区要求的划分。请核对相交墙及板区支承。";
                        else if(status=="placement_check_incomplete" || status=="search_incomplete")
                            detail="尚未找到满足支承、跨层和节点要求的组合。请核对墙端、相交墙及板区边界。";
                    }
                    return Unavailable(result,detail);
                }
                var preview=result["placement_preview"] as JObject;
                var geometry=preview?["geometry_result"] as JObject;
                var pending=preview?["pending_preliminary_modules"] as JArray;
                bool missingTables=(parameters["table_types"] as JArray)?.Count==0;
                if ((bool?)preview?["placement_draft_only"]!=true || (bool?)preview["non_through_junctions_only"]!=true ||
                    !Matches(Source,geometry) || (int?)geometry["adaptive_wall_exception_limit"]!=profile.EffectiveTargets.WallRemainderLimit ||
                    (preview["preliminary_conflicts"] as JArray)?.Count!=0 ||
                    (preview["opening_relaxations"] as JArray)?.Count!=0 ||
                    (bool?)preview["interfloor_review"]?["feasible"]!=true ||
                    (bool?)preview["preliminary_review"]?["laps"]?["feasible"]!=true ||
                    pending==null || (pending.Count>0 && !(missingTables && pending.Count==1 && (string)pending[0]=="production" &&
                        (string)preview["preliminary_review"]?["production"]?["status"]=="data_incomplete" &&
                        preview["preliminary_review"]?["production"]?["error"]==null)))
                    return Unavailable(result,"所选调整仍有洞边、跨层、支承或生产条件未通过。",preview);
                var comparison=LayoutTrialRunner.Summarize(previous,preview,Source);
                if (comparison.Fingerprint==null)return comparison;
                ConstraintModelApplication.BuildFirstPartitionPreviewPlan(Source,preview);
                comparison.Summary=LayoutTrialRunner.PanelCounts(geometry)+"。"+
                    (missingTables?"未配置模台，生产条件待核。":"")+
                    (waiveHeight?"本轮未检查节点高差。":"")+
                    "生成后可在结构布置中编辑，正式比选另算。";
                return comparison;
            }

            private LayoutTrialResult Inspect()
            {
                var result = Report?["result"] as JObject;
                if ((string)Report?["execution"] != "completed" || result == null)
                    return Unavailable(null,"求解未完成。"+((string)Report?["error"] ?? ""));
                if ((string)result["operation"] != (Operation == FixedWeightPartition ? "weight_grid" : Operation) ||
                    (result["source_fingerprint"] != null && (string)result["source_fingerprint"] != (string)Source["source_fingerprint"]))
                    return Unavailable(null,"划分结果与本次布置不一致。");
                string status = (string)result["status"];
                if (status == "search_interrupted" || status == "search_incomplete" ||
                    status == "engineering_inputs_pending" || status == "model_input_incomplete")
                    return Unavailable(result,null);
                JObject preview;
                if (Weighted)
                {
                    if (status != (Operation == FixedWeightPartition ? "fixed_weight_available" : "weight_grid_available"))
                        return Unavailable(result,status == "weight_grid_incomplete" ? "权重网格尚未算完。" : null);
                    if (!MatchesWeightControls(result) || (preview = PrimaryWeighted(result)) == null)
                        return Unavailable(null,"本次权重或节点高差条件与返回方案不一致。");
                }
                else if (Operation == "first_partition" || (Operation == "ranked" && status == "partition_estimate_available"))
                {
                    preview = (result["partition_previews"] as JArray)?.OfType<JObject>().FirstOrDefault()
                        ?? result["first_partition_preview"] as JObject;
                    if ((string)preview?["status"] != "preview_available") return Unavailable(result,null);
                }
                else return InspectOther(result);

                if (!Matches(Source,preview["geometry_result"])) return Unavailable(null,"划分结果不属于当前调整方案。");
                var comparison = LayoutTrialRunner.Summarize(previous,preview,Source);
                if (comparison.Fingerprint != null)
                {
                    // The model application step has stronger checks than the
                    // display. Check every row the results page will materialize.
                    var variants = result["partition_previews"] as JArray ?? new JArray(preview);
                    if (variants.Count == 0) return Unavailable(result,"没有可用的板体方案。");
                    foreach (var row in variants.OfType<JObject>())
                    {
                        if (!Matches(Source,row["geometry_result"])) return Unavailable(null,"备选方案的模型范围已变化。");
                        ConstraintModelApplication.BuildFirstPartitionPreviewPlan(Source,row);
                    }
                }
                if (Weighted)
                {
                    var estimate = preview["partition_estimate"] as JObject;
                    string cost = (decimal?)estimate?["total_rmb"] is decimal total
                        ? "含税估算 "+total.ToString("N2")+" 元" : "估算待补";
                    if (knownBlockedWalls>0)
                        comparison.Summary=comparison.Summary.Replace("原布置  未形成整栋试排","原布置 · "+knownBlockedWalls+" 组墙段无法分缝");
                    comparison.Summary = comparison.Summary.Replace("原布置  ",previousWeighted ? "原布置 · 加权  " : "原布置 · 几何试排  ")
                        .Replace("调整后  ","调整后 · 加权方案 1  ").Replace("几何试排完成，","")
                        + "\n" + cost + (waiveHeight ? "，本轮未检查节点高差。" : "。");
                    int unmatched=comparison.Findings?.Count(i=>i.Change=="未核")??0;
                    if(!previousWeighted && unmatched>0)
                        comparison.Summary=comparison.Summary.Replace("未核 "+unmatched+" 项",
                            "两次规则不同，原试排 "+unmatched+" 项未逐项核对");
                }
                return comparison;
            }

            // These operations return their own geometry and engineering data.
            // A fallback first_partition_preview alone cannot authorize a write.
            private LayoutTrialResult InspectOther(JObject result)
            {
                JObject geometry;
                bool simple = Operation == "review" || Operation == "geometry";
                if (simple)
                {
                    geometry = result["geometry_result"] as JObject;
                    if (!ConstraintModelApplication.CanApplyGeometryResult(geometry)) return Unavailable(result,null);
                    if (Operation == "review")
                    {
                        var check = result["preliminary_review"];
                        if ((bool?)check?["laps"]?["feasible"] != true ||
                            (string)check?["production"]?["status"] != "individual_fit_checked" ||
                            !(check["production"]["conflicts"] is JArray conflicts) || conflicts.Count != 0)
                            return Unavailable(result,"尚未通过搭接与模台初核。");
                    }
                }
                else
                {
                    var row = ConstraintOptimizationWorkbench.CompleteSolutionRows(result["result"] as JObject,Operation).FirstOrDefault();
                    var engineering = row?.Candidate?["engineering"];
                    var detail = (engineering?["reports"]?["partition_connections"] ?? engineering?["reports"]?["native_connections"]) as JObject;
                    if (!ReadyEngineering(engineering,detail)) return Unavailable(result,null);
                    geometry = detail["geometry_result"] as JObject;
                }
                if (!Matches(Source,geometry)) return Unavailable(null,"划分方案与当前布置不一致。");
                ConstraintModelApplication.BuildPlan(Source,geometry);
                return new LayoutTrialResult {
                    Before = LayoutTrialPlan.Read(previous), After = LayoutTrialPlan.ReadGeometry(geometry),
                    Findings = PartitionDiagnostics.Read(result,(string)Source["source_fingerprint"]),
                    Summary = "原布置 · 几何试排  " + LayoutTrialRunner.Quantities(previous) +
                        "\n调整后  " + LayoutTrialRunner.PanelCounts(geometry) + (Operation == "geometry" ?
                        "，仅检查几何条件。" : "。支承和连接另行复核。"),
                    Fingerprint = (string)Source["source_fingerprint"]
                };
            }

            // A reviewed draft is not a live-edit receipt. Re-evaluate every
            // selected change before handing a new scheme to the arrangement editor.
            internal void RequireDraft(string tested,JObject trial)
            {
                dispatcher.VerifyAccess();
                verifyOriginal();
                if(directTarget || string.IsNullOrEmpty(Approved) || tested!=Approved ||
                   (string)trial?["source_fingerprint"]!=Approved ||
                   (string)Source?["input_token"]!="layout-trial:"+Approved ||
                   reviewedInput==null || !JToken.DeepEquals(reviewedInput,trial))
                    throw new InvalidOperationException("所选洞口、墙体或支承已变，请重新复算。");
            }

            internal void RequireReviewed(string tested,JObject trial)
            {
                dispatcher.VerifyAccess();
                verifyOriginal();
                if (!directTarget || string.IsNullOrEmpty(Approved) || tested != Approved ||
                    (string)trial["source_fingerprint"] != Approved || (string)Source["input_token"] != StructuralLayoutHost.ModelToken(Approved) ||
                    reviewedInput == null || !JToken.DeepEquals(reviewedInput,trial))
                    throw new InvalidOperationException("跨向或支承条件已变，请重新计算。");
            }
        }

        private static bool ReadyEngineering(JToken engineering,JObject detail) =>
            (bool?)engineering?["feasible"] == true && detail?["geometry_result"] is JObject &&
            ((string)detail["assessment_method"] == "analytical_projection" ||
            new[]{"actual_geometry_inventory_complete","actual_operation_space_verified",
                "finished_concrete_stock_nonoverlap_verified","steel_finished_concrete_nonoverlap_verified"}.All(k=>(bool?)detail[k]==true));

        private void PresentReviewedLayout(LayoutRunReview review,Dictionary<string,DbElement> originals)
        {
            StructuralLayoutHost.RequireSlicingInputUnchanged(doc,true,(string)review.Source["input_token"]);
            LoadReviewedRows(review,originals);
        }

        private void LoadReviewedRows(LayoutRunReview review,Dictionary<string,DbElement> originals)
        {
            var source=review.Source;
            if(string.IsNullOrWhiteSpace(review.Approved) || review.Approved!=(string)source["source_fingerprint"])
                throw new InvalidOperationException("本次条件下未取得可用划分。");
            InvalidateCandidates();
            _candidateLog = "";
            _applied = _economicModeForRun = _autoTransportForRun = _stopAfterCurrent = false;
            _lastPipeline = null;
            _applicationRecord = null;
            _integerProfile = review.Profile;
            RefreshPartitionLabel(CurrentTargets);
            _integerProfileFingerprint = review.Approved;
            _integerRunReport = review.Report;
            PresentIntegerResult(source,review.Operation,originals,true,false,false,
                preview => AddFirstPartitionPreviewRow(source,preview,originals));
            if (_pendingSchemes.Count == 0) throw new InvalidOperationException("未能载入本次研判的划分结果。");
            ShowSelectedCost();
        }
    }
}
