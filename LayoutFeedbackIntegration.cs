using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EBAPI.Core;
using GuiDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    internal static class LayoutTrialRunner
    {
        private static int Count(JObject preview,string key) => (preview?[key] as JArray)?.Count ?? 0;
        internal static string PanelCounts(JObject geometry)
        {
            var candidates = ((JArray)geometry["groups"]).Select(g => g["candidates"][0]).ToList();
            int Pieces(string kind) => candidates.Where(c => (string)c["element_category"] == kind)
                .Sum(c => (c["panel_dimensions"] as JArray)?.Count ?? 0);
            int remainders=candidates.Where(c=>(string)c["element_category"]=="wall")
                .SelectMany(c=>(JArray)c["panel_dimensions"]??new JArray())
                .Count(d=>(double?)d["nominal_width_mm"] is double w && ConstraintModelApplication.NonModular(w));
            return "墙板 " + Pieces("wall") + " 块（余尺 "+remainders+" 块），楼板 " + Pieces("slab") + " 块";
        }

        internal static string Quantities(JObject preview)
        {
            if ((string)preview?["status"] != "preview_available")
                return (string)preview?["status"] == "search_incomplete" ? "搜索未完成" : "未形成整栋试排";
            int pending = Count(preview,"construction_pending")+Count(preview,"pending_preliminary_modules")+Count(preview,"conditional_node_choices");
            var notes=new List<string>();
            void Note(string key,string name){int n=Count(preview,key);if(n>0)notes.Add(name+" "+n);}
            Note("opening_relaxations","洞边");Note("node_end_relaxations","端距");Note("wall_relaxations","余尺墙段");
            return PanelCounts((JObject)preview["geometry_result"]) +
                (notes.Count==0?"":"，放宽 "+string.Join("、",notes))+(pending==0?"":"，另待核 "+pending+" 项");
        }
        internal static async Task<LayoutTrialResult> Compare(string root,string output,JObject original,JObject trial,
            JObject parameters,CancellationToken cancel,Action<string> progress)
        {
            string services = CompleteConstraintRunner.ResolveServices(root,out bool dev);
            string python = CompleteConstraintRunner.FindPython(services,dev);
            var before = await Preview(python,services,output,original,parameters,"原布置试排",cancel,progress);
            var after = await Preview(python,services,output,trial,parameters,"调整方案试排",cancel,progress);
            return Summarize(before,after,trial);
        }

        internal static async Task<JObject> Preview(string python,string services,string output,JObject input,
            JObject parameters,string label,CancellationToken cancel,Action<string> progress)
        {
            var settings = new JObject { ["coordinate_tolerance_mm"]=1e-6, ["area_tolerance_mm2"]=1e-6, ["offer_first_partition_preview"]=true };
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(label);
            var report = await CompleteConstraintRunner.RunWithBackgroundGatewayAsync(python,services,output,input,settings,parameters,
                "first_partition",120,(request,token) => throw new InvalidOperationException("几何试排不写入模型。"),
                cancel,message => progress?.Invoke(label+"  "+message));
            cancel.ThrowIfCancellationRequested();
            var preview = report["result"]?["first_partition_preview"] as JObject;
            if (preview == null || ((string)preview["status"]=="preview_available" &&
                ((string)preview["geometry_result"]?["source_fingerprint"]!=(string)input["source_fingerprint"] ||
                (string)preview["geometry_result"]?["input_token"]!=(string)input["input_token"])))
                throw new InvalidOperationException("未收到对应模型的试排结果。");
            return preview;
        }

        private static bool MultiStorey(JObject source) =>
            (int?)source?["counts"]?["floors"]>1 || (source?["source_elements"] as JArray ?? new JArray())
            .OfType<JObject>().Select(e=>(string)e["FloorId"]).Where(id=>!string.IsNullOrEmpty(id)).Distinct().Take(2).Count()>1;

        private static bool WorseOpening(JObject before,JObject after)
        {
            if((string)before?["status"]!="preview_available")return false;
            var old=(before["opening_relaxations"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            // A change at a different opening is not equivalent to one less issue elsewhere.
            foreach(var row in (after["opening_relaxations"] as JArray ?? new JArray()).OfType<JObject>()
                .OrderBy(x=>(double?)x["actual_clearance_mm"]))
            {
                string id=(string)row["opening_id"];
                var match=old.Where(r=>!string.IsNullOrEmpty(id) && (string)r["opening_id"]==id &&
                    (double?)r["actual_clearance_mm"]<=(double?)row["actual_clearance_mm"]+1e-6)
                    .OrderByDescending(r=>(double?)r["actual_clearance_mm"]).FirstOrDefault();
                if(match==null)return true;
                old.Remove(match);
            }
            return false;
        }

        internal static LayoutTrialResult Summarize(JObject before,JObject after,JObject trial)
        {
            string text = "原布置  "+Quantities(before)+"\n调整后  "+Quantities(after);
            var findings=PartitionDiagnostics.Compare(before,after,(string)trial?["source_fingerprint"]);
            string reason = null;
            if (string.IsNullOrWhiteSpace((string)trial?["source_fingerprint"]) ||
                ((string)after?["status"]=="preview_available" &&
                ((string)after["geometry_result"]?["source_fingerprint"]!=(string)trial["source_fingerprint"] ||
                 (string)after["geometry_result"]?["input_token"]!=(string)trial["input_token"])))
                reason="试排记录与调整方案不一致。";
            else if (!ConstraintModelApplication.CanApplyFirstPartitionPreview(after))
            {
                var first = findings.FirstOrDefault();
                reason = first?.Detail ?? "未得到可用的整栋几何试排。";
            }
            else if (Count(after,"preliminary_conflicts")>0 || (bool?)after["interfloor_review"]?["feasible"] == false)
                reason = "仍有跨层或构造冲突。";
            else if (Count(after,"opening_width_conflicts")>0) reason = "仍有洞口宽度冲突。";
            else if ((bool?)after["interfloor_review"]?["feasible"]!=true && MultiStorey(trial))
                reason="跨层对缝尚未核定。";
            else if (WorseOpening(before,after))
                reason = "调整后新增洞边净距放宽或净距减小，请核对洞口与接缝。";
            string changes = string.Join("，",new[]{"新增","保留","已消除","未核"}.Select(k=>new{key=k,n=findings.Count(i=>i.Change==k)})
                .Where(x=>x.n>0).Select(x=>x.key+" "+x.n+" 项"));
            if (findings.Any(i=>i.Change=="无基线")) changes="原布置无完整试排，待核项无法对比";
            return new LayoutTrialResult { Findings=findings, Before=LayoutTrialPlan.Read(before), After=LayoutTrialPlan.Read(after),
                Summary = text + (reason == null ?
                    (changes.Length>0 ? "\n"+changes+"。承载与连接另行复核。" :
                     findings.Count>0 ? "\n待核项见左表，承载与连接另行复核。" : "\n几何试排完成，承载与连接另行复核。") : "\n"+reason),
                Fingerprint = reason == null ? (string)trial["source_fingerprint"] : null };
        }
    }

    public partial class PlugIn_SlicingPanel
    {
        private ExternalCommandData feedbackCommand;
        private string reportFingerprint, feedbackOperation;
        private readonly LayoutPlanView overview = new LayoutPlanView();

        private void InitLayoutFeedback(ExternalCommandData data)
        {
            feedbackCommand=data;
            gridPlacement.MouseDoubleClick+=(s,e)=>{
                if(gridPlacement.SelectedItem is PlacementEdit && e.OriginalSource is DependencyObject node &&
                    ItemsControl.ContainerFromElement(gridPlacement,node) is DataGridRow)
                    LayoutFeedback_Click(btnLayoutFeedback,e);
            };
            gridPlacement.PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.Enter && gridPlacement.SelectedItem is PlacementEdit)
                {
                    e.Handled=true;
                    LayoutFeedback_Click(btnLayoutFeedback,e);
                }
            };
            WorkflowUi.Icon(btnLayoutFeedback,"layout");
            WorkflowUi.Icon(btnSlabReview,"review");
            WorkflowUi.Icon(btnFirstPartitionPreview,"preview");
            WorkflowUi.Icon(btnGenerate,"partition");
            WorkflowUi.Icon(btnApplyScheme,"check");
            WorkflowUi.Icon(btnExport,"export");
            WorkflowUi.Icon(btnEditConstruction,"settings");
            WorkflowUi.Icon(btnStopCandidates,"stop");
            btnStopCandidates.IsEnabledChanged += (s,e)=>btnStopCandidates.Visibility =
                btnStopCandidates.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            ResetFeedback();
            modelOverview.Child=overview;
            floorOverview.SelectionChanged += (s,e) => {
                overview.FloorId=(floorOverview.SelectedItem as ArrangementFloor)?.SourceId;
                overview.InvalidateVisual();
            };
            chkDirectExistingModel.Click += (s,e)=>RefreshOverview();
            if (doc==null) return;
            var ws=ArchitecturalWorkflowHost.Current(doc).Structure;
            if (ws?.Bindings?.Count>0 && StructuralLayoutHost.TryGetSelection(doc,out var chosen,out var reason))
                chkDirectExistingModel.IsChecked=false;
            RefreshOverview();
        }
        private void RefreshOverview()
        {
            overview.Study=null;
            overview.Layout=null;
            floorOverview.ItemsSource=null;
            overview.InvalidateVisual();
            if (doc==null) return;
            try
            {
                if(!StructuralLayoutHost.TryGetSlicingInput(doc,chkDirectExistingModel.IsChecked==true,out var ids,out var token,out var reason))
                { inputOverview.Text=reason; return; }
                var elements=StructuralLayoutHost.Capture(doc).Where(e=>ids.Contains(e.Id)).ToList();
                var model=LayoutFeedbackSource.Read(ArchitecturalWorkflowHost.Current(doc),
                    new JObject { ["source_elements"]=JArray.FromObject(elements),
                        ["source_fingerprint"]=StructuralLayoutWorkflow.InputFingerprint(elements) },null);
                if(IsIntegerMode)
                {
                    if(model.Fingerprint==_integerProfileFingerprint)RefreshPartitionLabel(CurrentTargets);
                    else
                    {
                        string path=IntegerProjectFile(model.Fingerprint);
                        var values=File.Exists(path)?JObject.Parse(File.ReadAllText(path,Encoding.UTF8))["PartitionTargets"]?.ToObject<PartitionPreference>():null;
                        RefreshPartitionLabel(values??new PartitionPreference());
                    }
                }
                overview.Study=new LayoutAssessment { Project=model.Project, Baseline=model.Scheme, Live=model.Live };
                overview.Layout=model.Scheme;
                var ordered=model.Scheme.Floors.OrderBy(f=>f.Bottom).ToList();
                floorOverview.ItemsSource=ordered;
                if (ordered.Count>0)floorOverview.SelectedIndex=0;
                inputOverview.Text=ordered.Count+" 层    墙 "+elements.Count(e=>e.Kind=="wall")+" 面    板区 "+
                    elements.Count(e=>e.Kind=="slab")+" 个    洞口 "+elements.Count(e=>e.Kind=="opening")+" 个";
            }
            catch (Exception error) { inputOverview.Text="平面预览未完成。"+error.Message; }
        }
        private void ConstraintStudy_Click(object sender,RoutedEventArgs e)
        {
            if (_isGenerating || doc==null) return;
            try
            {
                WorkflowWindows.ShowChild(this,new ConstraintOptimizationWorkbench(doc,()=>ui.RedrawAllViews()),()=>{
                    InvalidateCandidates();
                    _integerProfileFingerprint=null;
                    RefreshOverview();
                });
            }
            catch(Exception error) { txtState.Text=error.Message; }
        }
        private void Experiment_Click(object sender,RoutedEventArgs e) => OpenExperimentReplay1();

        private FeedbackLimits CurrentLimits()
        {
            var settings = _integerProfile?.RankedConstruction ?? new RankedSlicingConstruction();
            return new FeedbackLimits { Joint=(double)settings.PhaseTwoSlabGapMm, EndGap=(double)settings.PhaseTwoSlabWidthEndGapMm,
                InstallationGap=(double)settings.WallSlabInstallationGapMm };
        }
        private PlacementReview pendingPlacement;
        private void IncludePlacementRequest(ArchitecturalProject project,JObject source,JObject parameters,bool skipHeight)
        {
            // Use exactly the same native members and locks as the adjustment editor.
            // Imported geometry that has no recoverable scheme can still be partitioned.
            try
            {
                var input=LayoutFeedbackSource.Read(project,source,null);
                pendingPlacement=new PlacementReview(input,true,skipHeight){WallRemainderLimit=CurrentTargets.WallRemainderLimit};
                parameters["placement_request"]=pendingPlacement.Request(true);
            }
            catch(Exception error) when(error is InvalidOperationException || error is ArgumentException ||
                                        error is JsonException || error is FormatException)
            {
                _candidateLog+="\n未能读取布置锁定状态。"+error.Message;
            }
        }

        private void ResetFeedback()
        {
            if(panelFeedback.Visibility==Visibility.Visible)
            {
                panelFeedback.Visibility=Visibility.Collapsed;
                panelComparison.Visibility=Visibility.Visible;
                tabEconomics.Header="方案比较";
                gridPlacement.ItemsSource=null;
                btnApplyScheme.Visibility=Visibility.Visible;
                btnExport.Content="导出比较";
                if((string)btnGenerate.Content=="重新计算")btnGenerate.Content="计算划分";
                WorkflowUi.Primary(btnGenerate);
                btnSlabReview.ClearValue(StyleProperty);
                txtState.Text="划分条件已更改，请重新计算。";
            }
            reportFingerprint=feedbackOperation=null;
            btnSlabReview.Visibility=btnLayoutFeedback.Visibility=Visibility.Collapsed;
            btnLayoutFeedback.Content="调整布置";
            btnLayoutFeedback.ClearValue(StyleProperty);
            btnLayoutFeedback.ToolTip=null;
        }

        private void ShowFeedbackRows(JObject result,List<PartitionConflict> problems,int wallCount)
        {
            if(_pendingSchemes.Count!=0)return;
            PlacementResult plan=null;
            if(wallCount>0 && result["placement_suggestion"] is JObject raw)
            {
                try
                {
                    plan=pendingPlacement?.FromPartition(raw);
                }
                catch(InvalidOperationException e){_candidateLog+="\n"+e.Message;}
            }

            bool positions=plan?.Edits?.Count>0;
            tabEconomics.Header=positions?"调整建议":"划分问题";
            panelComparison.Visibility=Visibility.Collapsed;
            panelFeedback.Visibility=Visibility.Visible;
            btnGenerate.Content="重新计算";
            btnGenerate.ClearValue(StyleProperty);
            btnExport.Content="导出报告";
            btnApplyScheme.Visibility=Visibility.Collapsed;
            if(wallCount==0 && btnSlabReview.Visibility==Visibility.Visible)WorkflowUi.Primary(btnSlabReview);
            feedbackNote.Text=(string)result["junction_height_check"]=="waived_for_this_run"?"本轮未检查节点高差。":"";
            gridPlacement.Columns.Clear();
            void Column(string title,string path,double minimum,double share=0)
            {
                var text=new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(path));
                text.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(path));
                text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
                text.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
                text.SetValue(MarginProperty,new Thickness(8,0,4,0));
                gridPlacement.Columns.Add(new DataGridTemplateColumn { Header=title,MinWidth=minimum,
                    Width=share>0?new DataGridLength(share,DataGridLengthUnitType.Star):new DataGridLength(minimum),
                    CellTemplate=new DataTemplate{VisualTree=text} });
            }
            Column("楼层","Floor",64);
            if(positions)
            {
                int holes=plan.Edits.Count(x=>x.Kind=="opening");
                int walls=plan.Edits.Count-holes;
                feedbackTitle.Text="建议调整 "+holes+" 处洞口"+(walls>0?"、"+walls+" 处墙体":"");
                feedbackHint.Text="双击一行查看原位置和建议位置，可修改移动量或目标坐标。";
                feedbackNote.Text=(plan.Status=="compatible"?"生成方案时检查墙板和楼板能否共同划分。":plan.Explanation)+feedbackNote.Text;
                Column("构件","Subject",180,1.3);Column("原因","Description",110,0.8);
                Column("建议移动","Movement",118,0.9);Column("位置变化","Position",215,1.55);
                gridPlacement.ItemsSource=plan.Edits;
            }
            else
            {
                feedbackTitle.Text=wallCount>0?"分缝受限的位置":"划分未完成";
                feedbackHint.Text=plan?.Explanation ?? (PartitionDiagnostics.ProductionPending(result)
                    ?"请在项目参数中填写本项目使用的墙板和楼板模台尺寸。":"请按表中原因核对原布置和划分条件。");
                Column("问题","Reason",150);Column("说明","Detail",340,1);
                gridPlacement.ItemsSource=problems;
            }
            gridPlacement.SelectedIndex=gridPlacement.Items.Count>0?0:-1;
        }

        private void ReportFeedback(JObject source,JObject result,string operation)
        {
            ResetFeedback();
            feedbackOperation=operation;
            reportFingerprint=(string)source["source_fingerprint"];
            if(result==null)return;
            int wallCount=BlockedWallCount(result,source,operation);
            int slabs=BlockedGroupCount(result,source,"slab");
            var list=PartitionDiagnostics.Read(result,reportFingerprint);
            var slabIds=new HashSet<string>((source["source_elements"] as JArray??new JArray())
                .Where(e=>(string)e["Kind"]=="slab").Select(e=>(string)e["Id"]));
            bool slabProblem=slabs>0 || list.Any(i=>i.ElementId!=null && slabIds.Contains(i.ElementId));
            if(slabProblem)
            {
                btnSlabReview.Visibility=Visibility.Visible;
                btnSlabReview.ToolTip="查看本次划分中的板区边界、跨向和支承问题。";
            }
            if(wallCount>0)
            {
                btnLayoutFeedback.Visibility=Visibility.Visible;
                btnLayoutFeedback.Content="调整布置 ("+wallCount+")";
                btnLayoutFeedback.ToolTip="查看本次分缝建议，可修改洞口坐标、墙端和交点位置。";
                WorkflowUi.Primary(btnLayoutFeedback);
                int edits=(result["placement_suggestion"]?["edits"] as JArray)?.Count??0;
                txtEconomicsState.Text=txtState.Text=wallCount+" 组墙段无法分缝。"+
                    (edits>0?"点“调整布置”核对 "+edits+" 项建议。":"点“调整布置”查看原因和可移动位置。")+
                    (slabProblem?"另有板区需检查。":"");
                ShowFeedbackRows(result,list,wallCount);
                return;
            }
            if(PartitionDiagnostics.ProductionPending(result))
            {
                txtEconomicsState.Text=txtState.Text=PartitionDiagnostics.ProductionMessage;
                ShowFeedbackRows(result,list,0);
                return;
            }
            var geometry=list.FirstOrDefault(i=>i.Geometry && !slabIds.Contains(i.ElementId));
            if(geometry!=null)
            {
                btnLayoutFeedback.Visibility=Visibility.Visible;
                btnLayoutFeedback.ToolTip=geometry.Detail;
                txtEconomicsState.Text=txtState.Text=geometry.Reason+"。"+geometry.Detail+" 点“调整布置”查看位置。";
            }
            else if(slabProblem)
            {
                txtEconomicsState.Text=txtState.Text=(slabs>0?slabs+" 个板区无法分格。":"板区支承或跨向需核对。")+"点“检查板区”定位。";
                ShowFeedbackRows(result,list,0);
            }
        }

        internal static int BlockedWallCount(JObject result,JObject input,string operation) =>
            UsesPartitionWeights(operation)?BlockedGroupCount(result,input,"wall"):0;

        private static int BlockedGroupCount(JObject result,JObject input,string kind)
        {
            var issues=result?["preparation"]?["issues"] as JArray;
            var source=input?["source_elements"] as JArray;
            if(issues==null || source==null)return 0;
            var elements=new HashSet<string>(source.Where(e=>(string)e["Kind"]==kind).Select(e=>(string)e["Id"]));
            var groups=new HashSet<string>();
            foreach(var issue in issues.OfType<JObject>().Where(i=>(string)i["reason"]=="no_compact_geometry_path"))
            {
                var ids=(issue["source_ids"] as JArray ?? new JArray()).Values<string>().Where(elements.Contains).OrderBy(id=>id).ToList();
                if(ids.Count>0)groups.Add(string.Join("|",ids));
                else if(elements.Contains((string)issue["element_id"]))groups.Add((string)issue["element_id"]);
            }
            return groups.Count;
        }
        private void EditDraft(LayoutFeedbackSource model,ArrangementScheme draft,bool useInteger,string operation)
        {
            var workspace=model.Project.Structure;
            workspace.Schemes.Add(draft);
            workspace.SelectedId=draft.Id;
            // Restore the view on the new scheme. An old session id would select
            // the built scheme again in the editor's Loaded event.
            var prior=workspace.Session;
            var focus=draft.Members.FirstOrDefault(m=>m.OpeningOffsets?.Count>0);
            bool sameFloor=focus==null || focus.FloorId==prior?.FloorId;
            workspace.Session=new ArrangementViewState {
                SchemeId=draft.Id,FloorId=focus?.FloorId??prior?.FloorId,
                MemberId=focus?.Id??prior?.MemberId,Scale=sameFloor?prior?.Scale??0:0,
                X=prior?.X??0,Y=prior?.Y??0
            };
            InvalidateCandidates();
            var editor=new ArrangementWorkbench(feedbackCommand,model.Project){Owner=this,FromPartition=true};
            WorkflowWindows.ShowChild(this,editor,()=>{
                if(editor.PartitionRequested)ContinuePartition(useInteger,operation);
                else RefreshOverview();
            });
        }
        private void OpenPlacementReview(LayoutFeedbackSource model,JObject snapshot,JObject prior,string operation,
            string label,bool skipHeight,Action unchanged,int failed)
        {
            var session=new PlacementReview(model,true,skipHeight){WallRemainderLimit=CurrentTargets.WallRemainderLimit};
            string services=IntegerServiceRoot(),output=IntegerOutput("layout-trials");
            var window=new PlacementWindow(model,session,services,output,label,unchanged,failed){Owner=this};
            window.Calculation=new LayoutRunReview(services,output,snapshot,prior,_integerProfile,operation,skipHeight,false,Dispatcher,unchanged);
            window.ShowPartitionSuggestions(prior?["placement_suggestion"] as JObject);
            if(gridPlacement.SelectedItem is PlacementEdit focus)window.FocusEdit(focus.Id);
            WorkflowWindows.ShowChild(this,window,()=>{
                if(window.AcceptedDraft!=null)EditDraft(model,window.AcceptedDraft,true,operation);
            });
        }
        private void LayoutFeedback_Click(object sender,RoutedEventArgs args)
        {
            if (_isGenerating) return;
            if (doc==null) { txtState.Text="打开模型后可研判布置。"; return; }
            try
            {
                var snapshot = CaptureWithConstruction(out var originals);
                string fingerprint=(string)snapshot["source_fingerprint"];
                var report = !_reviewOnly && fingerprint == reportFingerprint ? _integerRunReport?["result"] as JObject : null;
                if (report==null && reportFingerprint!=null)
                {
                    InvalidateCandidates();
                    txtState.Text="模型或构件范围已变，请按当前布置重新划分。";
                    return;
                }
                // A quick preview must return to the same operation, not start the
                // weighted solver hidden behind it. Legacy modes retain their inputs.
                bool useInteger=IsIntegerMode;
                string resumeOperation=report==null?null:feedbackOperation;
                var model = LayoutFeedbackSource.Read(ArchitecturalWorkflowHost.Current(doc),snapshot,report);
                string operation=useInteger ? resumeOperation ?? (string)(_integerOperation.SelectedItem as ComboBoxItem)?.Tag
                    : "first_partition";
                var limits=CurrentLimits();
                limits.WeightedSlabs=UsesPartitionWeights(operation);
                if(useInteger && operation!="geometry")
                    limits.SetProductionTables(CompleteProjectAdapter.ProductionTableInputs(_integerProfile.Complete??new CompleteProjectConditions()));
                limits.OperationLabel=useInteger ? (string)_integerOperation.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i=>(string)i.Tag==operation)?.Content : "仅几何试排，采用后按原算法重算";
                bool direct=chkDirectExistingModel.IsChecked==true;
                string token=(string)snapshot["input_token"];
                bool SameRange() => new HashSet<string>(originals.Keys).SetEquals(StructuralLayoutHost.Capture(doc).Select(e=>e.Id));
                var selectedMode=cmbAlgorithmMode.SelectedItem;
                var selectedOperation=_integerOperation.SelectedItem;
                bool? skipHeight=_skipWeightedJunctionHeightCheck.IsChecked;
                string settings=JsonConvert.SerializeObject(_integerProfile);
                string InputFields() => JsonConvert.SerializeObject(new { Width=txtLapWidth.Text,Depth=txtLapDepth.Text,
                    Top=txtParapetHeight.Text, Floors=_floorConstruction });
                string fields=InputFields();
                void Unchanged()
                {
                    if(selectedMode!=cmbAlgorithmMode.SelectedItem || selectedOperation!=_integerOperation.SelectedItem ||
                        direct!=(chkDirectExistingModel.IsChecked==true) || skipHeight!=_skipWeightedJunctionHeightCheck.IsChecked ||
                        fields!=InputFields() || settings!=JsonConvert.SerializeObject(_integerProfile))
                        throw new InvalidOperationException("划分条件已变，重新打开布置研判后再计算。");
                    StructuralLayoutHost.RequireSlicingInputUnchanged(doc,direct,token);
                }
                int wallCount=BlockedWallCount(report,snapshot,operation);
                if(wallCount>0 && !ReferenceEquals(sender,btnSlabReview))
                {
                    OpenPlacementReview(model,snapshot,report,operation,limits.OperationLabel,skipHeight==true,Unchanged,wallCount);
                    return;
                }
                var study=model.Analyze(limits);
                var window=new LayoutFeedbackWindow(study) { Owner=this, FromPartition=true,
                    Analyze=model.Analyze, ReadOnlyReason=model.Blocked };
                if(model.Live && !direct && !SameRange())
                    window.ReadOnlyReason="当前只选了部分构件。可对比试排，修改跨向请回到原选区。";
                LayoutRunReview review=null;
                window.Test = async (assessment,selected,cancel,progress) => {
                    Unchanged();
                    var trial=model.Trial(assessment,selected);
                    if(review==null) review=new LayoutRunReview(IntegerServiceRoot(),IntegerOutput("layout-trials"),
                        snapshot,report,_integerProfile,operation,_skipWeightedJunctionHeightCheck.IsChecked==true,
                        model.Live,Dispatcher,Unchanged);
                    var result=await review.Review(trial,cancel,progress);
                    Unchanged();
                    return result;
                };
                ArrangementScheme draft = null;
                window.Commit = (assessment,selected,tested) => {
                    Unchanged();
                    if(model.Live)
                    {
                        if(review==null || (!direct && !SameRange())) throw new InvalidOperationException("构件范围已变化，请重新试排。");
                        review.RequireReviewed(tested,model.Trial(assessment,selected));
                        var oldProfile=_integerProfile;
                        var oldIdentity=_integerProfileFingerprint;
                        bool publishing=false;
                        try
                        {
                            model.ApplyLive(doc,assessment,selected,tested,()=>{
                                if(!useInteger)return;
                                publishing=true;
                                PresentReviewedLayout(review,originals);
                            });
                        }
                        catch
                        {
                            if(publishing)
                            {
                                _integerProfile=oldProfile;
                                _integerProfileFingerprint=oldIdentity;
                                InvalidateCandidates();
                            }
                            throw;
                        }
                    }
                    else draft = assessment.CreateScheme(model.Project,model.Scheme,selected);
                };
                WorkflowWindows.ShowChild(this,window,()=>{
                    if(!window.Accepted)return;
                    if(draft!=null){EditDraft(model,draft,useInteger,resumeOperation);return;}
                    if (!direct) chkDirectExistingModel.IsChecked=true;
                    ui.RedrawAllViews();
                    if (!useInteger) ContinuePartition(false,null);
                    else RefreshOverview();
                });
            }
            catch (Exception error) { txtState.Text=error.Message; }
        }
        private void ContinuePartition(bool useInteger,string operation)
        {
            RefreshOverview();
            InvalidateCandidates();
            if(!useInteger)
            {
                btnGenerate_Click(this,new RoutedEventArgs());
                return;
            }
            cmbAlgorithmMode.SelectedItem = _integerMode;
            if (StructuralLayoutHost.TryGetSlicingInput(doc,chkDirectExistingModel.IsChecked==true,out var ids,out var token,out var reason))
            {
                string fingerprint = StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc).Where(e => ids.Contains(e.Id)));
                // Carry over rates and project conditions. Edge reviews belong to the old geometry.
                if (_integerProfile != null && fingerprint != _integerProfileFingerprint && !File.Exists(IntegerProjectFile(fingerprint)))
                {
                    var next = JsonConvert.DeserializeObject<SlicingCostProfile>(JsonConvert.SerializeObject(_integerProfile));
                    next.Complete?.AuxiliaryEdgeReviews?.Clear();
                    _integerProfile = next;
                    _integerProfileFingerprint = fingerprint;
                }
                RunIntegerWorkflow(operation);
            }
            else txtState.Text = reason;
        }
    }

    public sealed partial class ArrangementWorkbench
    {
        internal bool FromPartition {get;set;}
        internal bool PartitionRequested {get;private set;}
        private void CloseForPartition()
        {
            // Closed fires synchronously inside Close. The owner must see the
            // requested handoff before its completion handler runs.
            PartitionRequested=true;
            Close();
            if(IsVisible){PartitionRequested=false;return;}
            if(!FromPartition)new Cmd_06_ModularSlicing().Execute(data);
        }
        private void ReviewPartition()
        {
            Need();
            LayoutAssessment Analyze(FeedbackLimits limits) => ArrangementFeedback.Analyze(project,scheme,limits);
            var window = new LayoutFeedbackWindow(Analyze(new FeedbackLimits())) { Owner=this, Analyze=Analyze };
            ArrangementScheme next = null;
            window.Commit = (assessment,choices,tested) => next=assessment.CreateScheme(project,scheme,choices);
            WorkflowWindows.ShowChild(this,window,()=>{
                if (!window.Accepted || next==null) return;
                project.Structure.Schemes.Add(next);
                project.Structure.SelectedId=next.Id;
                selected=null;
                BindSchemes();
                ScheduleSchemeRecovery();
                status.Text="已保留原布置。当前为调整方案，核对后可生成模型。";
            });
        }
    }
}
