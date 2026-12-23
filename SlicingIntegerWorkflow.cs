using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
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
    public partial class PlugIn_SlicingPanel
    {
        private readonly ComboBoxItem _integerMode=new ComboBoxItem{Content="墙板与楼板联合划分"};
        private readonly StackPanel _integerOptions=new StackPanel{Margin=new Thickness(0,8,0,0)};
        private readonly ComboBox _integerOperation=new ComboBox();
        private readonly CheckBox _skipWeightedJunctionHeightCheck=new CheckBox{Content="本轮跳过节点高差检查",IsChecked=true,
            Margin=new Thickness(0,8,0,0),ToolTip="取消勾选后，加权划分同时检查节点高差。"};
        private readonly Dictionary<UIElement,Visibility> _legacySlicingOptions=new Dictionary<UIElement,Visibility>();
        private Button _comparisonSettingsButton;
        private Button _comparisonDetailsButton;
        private readonly TextBlock _integerAssessmentSummary=new TextBlock{TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(0,0,0,10),Visibility=Visibility.Collapsed};
        private const string IntegerReviewLabel="划分与工程初核";
        private const string FixedWeightPartition="weighted_partition";
        private readonly Expander _operationOptions=new Expander{Margin=new Thickness(0,8,0,0)};
        private PartitionPreference CurrentTargets => _integerProfile?.EffectiveTargets ?? new PartitionPreference();
        private void RefreshPartitionLabel(PartitionPreference values)
        {
            var item=_integerOperation.Items.OfType<ComboBoxItem>().FirstOrDefault(i=>(string)i.Tag==FixedWeightPartition);
            if(item==null)return;
            item.Content="三目标加权 "+values.Label;
            if(_integerOperation.SelectedItem==item)
            {
                _operationOptions.Header=values.Summary;
                _operationOptions.ToolTip="保留 "+values.SchemeCount+" 套以内。权重和套数可在项目参数中设置。";
            }
        }
        private SlicingCostProfile _integerProfile;
        private string _integerProfileFingerprint;
        private JObject _integerRunReport;
        private TaskCompletionSource<bool> _integerSolveCompletion;
        private static bool UsesPartitionWeights(string operation)=>operation==FixedWeightPartition||operation=="weight_grid";
        private static bool IsRankedLike(string operation)=>operation=="ranked"||operation=="ga_ranked"||UsesPartitionWeights(operation);
        private bool IsIntegerMode=>ReferenceEquals(cmbAlgorithmMode.SelectedItem,_integerMode);
        private bool IsExperimentReplay=>(cmbAlgorithmMode.SelectedItem as ComboBoxItem)?.Content as string==ExperimentReplay1.Label;

        private void InitIntegerMode()
        {
            cmbAlgorithmMode.Items.Add(_integerMode);
            foreach(var option in new[]{(IntegerReviewLabel,"review"),("几何预览","geometry"),("单目标参考方案","references"),("三目标加权","weighted"),
                ("权重敏感性比较","sensitivity"),("Pareto 阈值比较","pareto"),("全楼几何试排","first_partition"),
                ("三目标权重网格搜索","weight_grid"),
                ("三目标加权 "+CurrentTargets.Label,FixedWeightPartition),
                ("成本优先 · 整数规划","ranked"),("成本优先 · 遗传算法","ga_ranked")})
                _integerOperation.Items.Add(new ComboBoxItem{Content=option.Item1,Tag=option.Item2});
            _integerOperation.SelectedItem=_integerOperation.Items.OfType<ComboBoxItem>().Single(item=>(string)item.Tag==FixedWeightPartition);
            var modeControls=new StackPanel();
            modeControls.Children.Add(_integerOperation);
            _operationOptions.Content=modeControls;
            _integerOptions.Children.Add(_operationOptions);
            RefreshPartitionLabel(CurrentTargets);
            _integerOptions.Children.Add(_skipWeightedJunctionHeightCheck);
            var settings=new Button{Content="项目参数",Margin=new Thickness(0,8,0,0),MinHeight=36};
            WorkflowUi.Icon(settings,"settings");
            settings.Click+=(s,e)=>EditIntegerProject();
            _integerOperation.SelectionChanged+=(s,e)=>{
                var selected=_integerOperation.SelectedItem as ComboBoxItem;
                string operation=(string)selected?.Tag;
                _skipWeightedJunctionHeightCheck.Visibility=UsesPartitionWeights(operation)?Visibility.Visible:Visibility.Collapsed;
                _operationOptions.Header=selected?.Content;
                _operationOptions.ToolTip=null;
                RefreshPartitionLabel(CurrentTargets);
                settings.Content=operation=="review"||IsRankedLike(operation)?"项目参数":operation=="geometry"?"设置预览缝宽":"工程与优化参数";
                SetIntegerColumnLabels(IsIntegerMode);
                InvalidateCandidates();
            };
            _skipWeightedJunctionHeightCheck.Checked+=(s,e)=>InvalidateCandidates();
            _skipWeightedJunctionHeightCheck.Unchecked+=(s,e)=>InvalidateCandidates();
            _integerOptions.Children.Insert(0,settings);
            ((StackPanel)cmbAlgorithmMode.Parent).Children.Add(_integerOptions);
            var inputs=(StackPanel)((ScrollViewer)panelSlicingInputs.Child).Content;
            // The full-building preview is shared by both sets of solver controls.
            foreach(var item in inputs.Children.Cast<UIElement>().SkipWhile(e=>e!=cmbTransportMode.Parent).TakeWhile(e=>e!=btnFirstPartitionPreview))
                _legacySlicingOptions.Add(item,item.Visibility);
            _comparisonSettingsButton=((StackPanel)txtEconomicsState.Parent).Children.OfType<WrapPanel>().First()
                .Children.OfType<Button>().First();
            _comparisonDetailsButton=btnCalculationDetails;
            ((StackPanel)txtEconomicsState.Parent).Children.Insert(1,_integerAssessmentSummary);
            txtLoadingProgress.MaxWidth=620;
            txtLoadingProgress.TextWrapping=TextWrapping.Wrap;
            txtLoadingProgress.FontSize=18;
            gridCostSchemes.SizeChanged+=(s,e)=>SizeComparisonColumns();
            cmbAlgorithmMode.SelectedItem=_integerMode;
        }

        private void SizeComparisonColumns()
        {
            var columns=gridCostSchemes.Columns;
            if(columns.Count<9)return;
            bool metrics=columns[7].Visibility==Visibility.Visible;
            if(!metrics)
            {
                columns[1].Width=new DataGridLength(1,DataGridLengthUnitType.Star);
                columns[6].Width=new DataGridLength(1.1,DataGridLengthUnitType.Star);
                return;
            }
            double space=gridCostSchemes.ActualWidth-SystemParameters.VerticalScrollBarWidth-6-46*2-121-100-88;
            columns[1].Width=new DataGridLength(Math.Max(98,space*0.44));
            columns[6].Width=new DataGridLength(Math.Max(104,space*0.56));
        }

        private void ShowComparisonMetrics(bool enabled)
        {
            var columns=gridCostSchemes.Columns;
            columns[7].Visibility=columns[8].Visibility=enabled ? Visibility.Visible : Visibility.Collapsed;
            if(columns[6].DisplayIndex!=8)columns[6].DisplayIndex=8;
            SizeComparisonColumns();
        }

        private void SetIntegerColumnLabels(bool integer)
        {
            gridCostSchemes.Columns[2].Header=integer?"工程条件":"运输模式";
            string operation=(string)(_integerOperation.SelectedItem as ComboBoxItem)?.Tag;
            bool review=operation=="review";
            bool ga=operation=="ga_ranked";
            btnGenerate.Content=integer&&ga?"开始求解":"计算划分";
            _integerAssessmentSummary.Visibility=Visibility.Collapsed;
            gridCostSchemes.Columns[5].Header=integer?(IsRankedLike(operation)?"含税估算 / 元":review?"综合成本 / 元":"实际成本 / 元"):"差异费用 / 元";
            bool simple=integer&&review;
            bool ranked=integer&&IsRankedLike(operation);
            gridCostSchemes.Columns[1].MinWidth=UsesPartitionWeights(operation)?98:ranked?120:80;
            ShowComparisonMetrics(integer && UsesPartitionWeights(operation));
            foreach(var index in new[]{0,2})gridCostSchemes.Columns[index].Visibility=simple||ranked?Visibility.Collapsed:Visibility.Visible;
            gridCostSchemes.Columns[5].Visibility=simple?Visibility.Collapsed:Visibility.Visible;
            gridCostSchemes.Columns[6].Header=simple?"初核状态":"评价状态";
            _comparisonSettingsButton.Visibility=simple?Visibility.Collapsed:Visibility.Visible;
            _comparisonSettingsButton.Content=integer?(IsRankedLike(operation)?"项目参数":"工程与优化参数"):"编辑项目报价";
            _comparisonDetailsButton.Content=simple?"查看初核明细":ranked?"查看计价与校核明细":integer?"查看计算明细":"查看成本计算明细";
            if(_pendingSchemes.Count==0&&_integerRunReport==null)
                txtEconomicsState.Text=simple?"计算后可查看板数和初核结果。":"计算后可比较方案。";
        }

        private static string IntegerServiceRoot() => CompleteConstraintRunner.ServiceRoot();

        private static string IntegerOutput(string directory)=>Path.GetFullPath(Path.Combine(IntegerServiceRoot(),"..","output",directory));

        private static string IntegerProjectFile(string fingerprint)=>Path.Combine(IntegerOutput("constraint-project-settings"),fingerprint+".json");

        private static JObject LoadWeightGridBaseline(JObject source)
        {
            string directory=IntegerOutput("experimental-model");
            string manifestPath=Path.Combine(directory,"manifest.json");
            if(!File.Exists(manifestPath))return null;
            var manifest=JObject.Parse(File.ReadAllText(manifestPath,Encoding.UTF8));
            if((string)manifest["source_fingerprint"]!=(string)source["source_fingerprint"])return null;
            var record=manifest["comparison_baseline"] as JObject;
            if(record==null)return null;
            string file=(string)record["file"];
            if(string.IsNullOrWhiteSpace(file)||Path.GetFileName(file)!=file)
                throw new InvalidOperationException("权重网格对照基准文件名无效。");
            byte[] bytes=File.ReadAllBytes(Path.Combine(directory,file));
            string digest;
            using(var sha=SHA256.Create())digest=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
            if(!string.Equals(digest,(string)record["sha256"],StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("权重网格对照基准文件的校验值不一致。");
            var baseline=JObject.Parse(Encoding.UTF8.GetString(bytes));
            var geometry=baseline["preview"]?["geometry_result"];
            if((string)geometry?["source_fingerprint"]!=(string)source["source_fingerprint"]||
                (string)geometry?["input_token"]!=(string)source["input_token"])return null;
            baseline["sha256"]=digest;
            return baseline;
        }

        private void LoadIntegerProjectProfile(string fingerprint)
        {
            if(fingerprint!=_integerProfileFingerprint)
            {
                string file=IntegerProjectFile(fingerprint);
                var profile=File.Exists(file)?JsonConvert.DeserializeObject<SlicingCostProfile>(File.ReadAllText(file,Encoding.UTF8)):new SlicingCostProfile();
                if(profile==null)throw new InvalidOperationException("整数划分项目参数存档无效。");
                if(!File.Exists(file))
                {
                    profile.DensityTonM3=_costProfile.DensityTonM3;profile.WallTransportOrientation=_costProfile.WallTransportOrientation;
                    profile.Trucks=JArray.FromObject(_costProfile.Trucks).ToObject<List<SlicingTruck>>();
                    profile.Cranes=JArray.FromObject(_costProfile.Cranes).ToObject<List<SlicingCrane>>();
                    profile.RiggingTon=_costProfile.RiggingTon;profile.LiftFactor=_costProfile.LiftFactor;
                    profile.WorkingRadiusM=_costProfile.WorkingRadiusM;profile.WorkingHeightM=_costProfile.WorkingHeightM;
                    profile.Quotes=JArray.FromObject(_costProfile.Quotes).ToObject<List<SlicingQuote>>();
                    profile.UseReferencePrices=_costProfile.UseReferencePrices;profile.QuoteDate=_costProfile.QuoteDate;
                    profile.PhaseTwoWallVerticalGapMm=_costProfile.PhaseTwoWallVerticalGapMm;
                    profile.PhaseTwoWallHorizontalGapMm=_costProfile.PhaseTwoWallHorizontalGapMm;
                    profile.PhaseTwoSlabGapMm=_costProfile.PhaseTwoSlabGapMm;
                    profile.WallSlabInstallationGapMm=_costProfile.WallSlabInstallationGapMm;
                }
                _integerProfile=profile;_integerProfileFingerprint=fingerprint;
                RefreshPartitionLabel(CurrentTargets);
            }
        }

        private JObject CaptureIntegerSource(bool allowEngineeringPending=false)
        {
            bool direct=chkDirectExistingModel.IsChecked==true;
            if(!StructuralLayoutHost.TryGetSlicingInput(doc,direct,out var ids,out var token,out var reason))
                throw new InvalidOperationException(reason);
            string fingerprint=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc).Where(e=>ids.Contains(e.Id)));
            string profileIssue=null;
            try{LoadIntegerProjectProfile(fingerprint);}
            catch(Exception error) when(allowEngineeringPending&&CompleteConstraintSourceCapture.IsPendingInputError(error))
            {
                profileIssue=error.Message;
                _integerProfile=new SlicingCostProfile();
                _integerProfileFingerprint=null;
            }
            if(IsRankedLike((string)(_integerOperation.SelectedItem as ComboBoxItem)?.Tag)&&_integerProfile.ProjectCostTable==null)
                _integerProfile.ProjectCostTable=new SlicingProjectCostInputs();
            var source=CompleteConstraintSourceCapture.Capture(doc,direct,_integerProfile,allowEngineeringPending);
            if(profileIssue!=null)CompleteConstraintSourceCapture.AddPendingInput(source,"project_profile",profileIssue);
            if((string)source["source_fingerprint"]!=fingerprint||(string)source["input_token"]!=token)
                throw new InvalidOperationException("读取参数时模型已改变，请重新读取。");
            try
            {
                if(IsRankedLike((string)(_integerOperation.SelectedItem as ComboBoxItem)?.Tag))
                    SlicingProjectCostTable.FillModelArea(_integerProfile.ProjectCostTable,source);
                ConstraintSupportContext.RestoreAndStore(source,IntegerOutput("constraint-support-context"),IntegerOutput("constraint-workbench"),_integerProfile.WallSlabInstallationGapMm);
                CompleteSupportContext.RestoreAndStore(source,IntegerOutput("complete-support-context"),_integerProfile.WallSlabInstallationGapMm,_integerProfile);
            }
            catch(Exception error) when(allowEngineeringPending&&CompleteConstraintSourceCapture.IsPendingInputError(error))
            {
                CompleteConstraintSourceCapture.AddPendingInput(source,"support_context",error.Message);
            }
            return source;
        }

        private void EditIntegerProject()
        {
            if(_isGenerating||doc==null)return;
            try
            {
                var source=CaptureIntegerSource();
                string operation=(string)((ComboBoxItem)_integerOperation.SelectedItem).Tag;
                var last=_integerRunReport?["result"];
                if(IsRankedLike(operation)&&(string)last?["source_fingerprint"]==(string)source["source_fingerprint"])
                {
                    var quote=last?["result"]?["best"]?["engineering"]?["reports"]?["comparison_cost"];
                    if((string)quote?["scope"]=="project_cost_table")source["last_project_quote"]=quote.DeepClone();
                }
                var window=new SlicingCostSettingsWindow(_integerProfile,operation!="review",operation=="review"?null:source,operation){Owner=this};
                string path=IntegerProjectFile(_integerProfileFingerprint);
                WorkflowWindows.ShowEditor(this,window,()=>{
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path,JsonConvert.SerializeObject(window.Profile,Formatting.Indented),new UTF8Encoding(false));
                    _integerProfile=window.Profile;InvalidateCandidates();
                    RefreshPartitionLabel(CurrentTargets);
                    txtState.Text="已保存当前模型的划分参数。";
                });
            }
            catch(Exception error){txtState.Text="项目参数读取或保存失败："+error.Message;}
        }

        private JObject CaptureWithConstruction(out Dictionary<string,DbElement> originals)
        {
            bool Positive(string value,out double parsed)=>double.TryParse(value,out parsed)&&StructuralLayoutWorkflow.Finite(parsed)&&parsed>0;
            var missingConstruction=new List<string>();
            if(!Positive(txtLapWidth.Text,out double width))missingConstruction.Add("LapWidth");
            if(!Positive(txtLapDepth.Text,out double depth))missingConstruction.Add("LapDepth");
            if(!Positive(txtParapetHeight.Text,out double parapet))missingConstruction.Add("ParapetWallHeight");
            var source=CaptureIntegerSource(allowEngineeringPending:true);
            var ids=new HashSet<string>(source["source_elements"].Select(e=>(string)e["Id"]));
            originals=ArrangementModelHost.Floors(doc).SelectMany(v=>doc.GetElements(v)).Where(e=>ids.Contains(e.UniqueId))
                .GroupBy(e=>e.UniqueId).ToDictionary(g=>g.Key,g=>g.First());
            var walls=originals.Values.OfType<EbWallPanel>().ToList();
            if(walls.Count!=(int)source["counts"]["walls"])throw new InvalidOperationException("参与划分的墙板未完整读取。");
            var slabs=originals.Values.OfType<EbSlab>().ToList();
            source["wall_construction_overrides"]=Cmd_06_ModularSlicing.ModularSlicingPipeline.ReadWallConstruction(walls,width,depth,parapet,
                _floorConstruction.Select(f=>f.Copy()).ToList(),out JObject constructionSections,out JArray constructionIssues,
                out JArray exteriorWallIds,slabs,missingConstruction);
            source["exterior_wall_ids"]=exteriorWallIds;
            if(constructionSections.HasValues)source["wall_construction_sections"]=constructionSections;
            if(constructionIssues.HasValues)source["wall_construction_issues"]=constructionIssues;
            return source;
        }

        private async void RunIntegerWorkflow(string quickOperation=null)
        {
            string operation=quickOperation ?? (string)((ComboBoxItem)_integerOperation.SelectedItem).Tag;
            bool fixedWeights=operation==FixedWeightPartition;
            bool direct=chkDirectExistingModel.IsChecked==true;
            JObject source;
            string services,python;
            Dictionary<string,DbElement> originals;
            try
            {
                source=CaptureWithConstruction(out originals);
                services=CompleteConstraintRunner.ResolveServices(IntegerServiceRoot(),out bool development);
                python=CompleteConstraintRunner.FindPython(services,development);
            }
            catch(Exception error){txtState.Text="整数划分准备失败："+error.Message;return;}

            bool isGa=operation=="ga_ranked";
            InvalidateCandidates();_candidateLog="";_applied=false;_lastPipeline=null;_applicationRecord=null;
            _economicModeForRun=false;_autoTransportForRun=false;_stopAfterCurrent=false;
            _generationCancellation=new CancellationTokenSource();
            var solveCompletion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _integerSolveCompletion=solveCompletion;
            SetIntegerBusy(true);
            double? gaBudget=PartitionBudget(operation,source);
            if(isGa)
            {
                txtLoadingTitle.Text="遗传算法（GA）协同演化求解中";
                txtLoadingTitle.Visibility=Visibility.Visible;
                panelGaProgress.Visibility=Visibility.Visible;
                progressGaBudget.Value=0;
                txtGaGenStats.Text=$"第 0 代准备中（种群 16，时间预算 {gaBudget:0} 秒）";
                txtGaBestStats.Text="正在构建路径图并初始化跨层对齐种群…";
                txtLoadingProgress.FontSize=15;
                txtState.Text="正在启动遗传算法演化求解…";
            }
            else
            {
                txtLoadingTitle.Visibility=Visibility.Collapsed;
                panelGaProgress.Visibility=Visibility.Collapsed;
                txtLoadingProgress.FontSize=18;
                txtState.Text="正在计算分缝与板宽…";
            }
            txtLoadingProgress.Text=txtState.Text;
            bool previewPublished=false,engineeringPublished=false;
            var visiblePreviews=new Dictionary<string,JObject>();
            bool ShowFirstPartition(JObject preview)
            {
                string stage=(string)preview["optimization"]?["stage"]??"initial";
                if(visiblePreviews.TryGetValue(stage,out var previous)&&JToken.DeepEquals(previous,preview))return true;
                if(!AddFirstPartitionPreviewRow(source,preview,originals))return false;
                visiblePreviews[stage]=preview;
                return true;
            }
            try
            {
                var settings=PartitionSettings(operation);
                var parameters=PartitionParameters(source,operation,_integerProfile,_skipWeightedJunctionHeightCheck.IsChecked==true);
                if(UsesPartitionWeights(operation))
                    IncludePlacementRequest(ArchitecturalWorkflowHost.Current(doc),source,parameters,_skipWeightedJunctionHeightCheck.IsChecked==true);
                Func<JObject,CancellationToken,Task<JObject>> gateway=null;
                Task<JObject> NativeCheck(JObject payload,CancellationToken cancel)
                {
                    if(gateway==null)gateway=CompleteNativeDetailGateway.CreateBackgroundGateway(doc,source,direct,Dispatcher,
                        IsRankedLike(operation)?_integerProfile:null,projectionOnly:IsRankedLike(operation));
                    return gateway(payload,cancel);
                }
                Action<JObject> observer=isGa?(Action<JObject>)(snap=>{
                    if(_stopAfterCurrent)return;
                    double elapsed=(double?)snap["elapsed_seconds"]??0;
                    double? budget=(double?)snap["budget_seconds"];
                    if(budget.HasValue&&budget.Value>0)progressGaBudget.Value=Math.Min(100.0,elapsed*100.0/budget.Value);
                    var gp=snap["ga_progress"] as JObject;
                    if(gp!=null)
                    {
                        int gen=(int?)gp["generation"]??0;
                        int done=(int?)gp["evaluated_in_gen"]??0;
                        int pop=(int?)gp["population_size"]??0;
                        int calls=(int?)gp["engineering_calls"]??0;
                        int feas=(int?)gp["feasible_count"]??0;
                        txtGaGenStats.Text=$"当前进化：第 {gen} 代（本代 {done}/{pop}） | 工程评价 {calls} 次 | 可行解 {feas} 个";
                        if((double?)gp["best_cost_rmb"] is double bestCost)
                        {
                            int np=(int?)gp["best_panels"]??0;
                            int nt=(int?)gp["best_types"]??0;
                            double seamM=(double?)gp["best_seam_m"]??0;
                            double ff=(double?)gp["first_feasible_seconds"]??0;
                            txtGaBestStats.Text=$"当前最优含税价：{bestCost:N2} 元（{np} 块 / {nt} 类 / 竖缝 {seamM:0.##} m，第 {ff:0.#} 秒得首解）";
                        }
                        else
                        {
                            txtGaBestStats.Text="尚无完整可行解，正在执行 H1/H2 冲突定向修复…";
                        }
                    }
                }):null;
                _integerRunReport=await CompleteConstraintRunner.RunWithBackgroundGatewayAsync(python,services,IntegerOutput(isGa?"genetic-slicing":"integer-slicing"),source,settings,
                    parameters,fixedWeights?"weight_grid":operation,gaBudget,NativeCheck,_generationCancellation.Token,
                    message=>{
                        if(_stopAfterCurrent)return;
                        txtState.Text=txtLoadingProgress.Text=message;
                        if(engineeringPublished)txtEconomicsState.Text="已有通过校核的划分。"+message;
                        else if(previewPublished)txtEconomicsState.Text="全楼试排可查看。"+message;
                    },observer,preview=>{
                        if(_stopAfterCurrent)return;
                        previewPublished=ShowFirstPartition(preview)||previewPublished;
                        if(!previewPublished)return;
                        var selection=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
                        gridCostSchemes.ItemsSource=_pendingSchemes.ToList();
                        gridCostSchemes.SelectedItem=_pendingSchemes.FirstOrDefault(row=>row.SchemeId==selection?.SchemeId)??_pendingSchemes.First();
                        LoadingOverlay.Visibility=Visibility.Collapsed;
                        txtEconomicsState.Text=$"已有 {_pendingSchemes.Count(row=>row.FirstPartitionPreview)} 套全楼划分可查看。";
                        tabEconomics.IsSelected=true;
                    },checkpoint=>{
                        AddCheckedIntegerRows(source,checkpoint["result"] as JObject,operation,originals,direct,bestOnly:true);
                        engineeringPublished=_pendingSchemes.Any(row=>row.IntegerWorkflow&&!row.FirstPartitionPreview);
                        if(!engineeringPublished)return;
                        gridCostSchemes.ItemsSource=_pendingSchemes.ToList();gridCostSchemes.SelectedIndex=0;
                        LoadingOverlay.Visibility=Visibility.Collapsed;
                        txtEconomicsState.Text="已有通过校核的划分。继续优化，可点击停止并保留当前结果。";
                        tabEconomics.IsSelected=true;
                    });
                PresentIntegerResult(source,operation,originals,direct,previewPublished,engineeringPublished,ShowFirstPartition);
            }
            catch(OperationCanceledException){txtEconomicsState.Text=txtState.Text=isGa?"遗传算法求解已停止。":"整数划分已停止。";}
            catch(Exception error){txtState.Text=(isGa?"遗传算法未完成：":"整数划分未完成：")+error.Message;_candidateLog=error.ToString();}
            finally
            {
                _generationCancellation.Dispose();_generationCancellation=null;
                txtLoadingTitle.Visibility=Visibility.Collapsed;
                panelGaProgress.Visibility=Visibility.Collapsed;
                txtLoadingProgress.FontSize=18;
                pendingPlacement=null;
                _integerSolveCompletion=null;
                SetIntegerBusy(false);ShowSelectedCost();
                solveCompletion.TrySetResult(true);
            }
        }

        private static JObject PartitionSettings(string operation) => new JObject{["coordinate_tolerance_mm"]=0.000001,["area_tolerance_mm2"]=0.000001,
            ["offer_first_partition_preview"]=true,["engineering_checks_advisory"]=operation=="ranked"};

        private static JObject PartitionParameters(JObject source,string operation,SlicingCostProfile profile,bool skipHeight)
        {
            JObject parameters;
            try
            {
                parameters=operation=="geometry"?new JObject():operation=="review"||operation=="first_partition"?new JObject{
                    ["table_types"]=CompleteProjectAdapter.ProductionTableInputs(profile.Complete??new CompleteProjectConditions())}:
                    IsRankedLike(operation)?SlicingPostReview.ComparisonParameters(profile,source):CompleteProjectAdapter.Build(profile);
                if(operation=="weight_grid"&&LoadWeightGridBaseline(source) is JObject baseline)
                    parameters["weight_grid_baseline"]=baseline;
            }
            catch(Exception error) when(CompleteConstraintSourceCapture.IsPendingInputError(error))
            {
                CompleteConstraintSourceCapture.AddPendingInput(source,"engineering_parameters",error.Message);
                parameters=new JObject();
            }
            AddPartitionWeightControls(source,parameters,operation,skipHeight,profile.EffectiveTargets);
            return parameters;
        }

        private static double? PartitionBudget(string operation,JObject source)
        {
            int count=((int?)source["counts"]?["walls"]??0)+((int?)source["counts"]?["slabs"]??0);
            if(operation==FixedWeightPartition)return 1200;
            return operation=="ga_ranked" ? (double?)Math.Min(900.0,Math.Max(300.0,120.0+15.0*count)) : null;
        }

        // Publish either a normal solve or the exact solve inspected in the layout dialog.
        private void PresentIntegerResult(JObject source,string operation,Dictionary<string,DbElement> originals,bool direct,
            bool previewPublished,bool engineeringPublished,Func<JObject,bool> showFirstPartition)
        {
            bool isGa=operation=="ga_ranked",fixedWeights=operation==FixedWeightPartition;
            if(IsRankedLike(operation))foreach(var quote in _integerRunReport.SelectTokens("$..comparison_cost.unpriced_quotes[*]").OfType<JObject>())
                _integerProfile.Add((string)quote["Key"],(string)quote["Name"],(string)quote["Unit"],(string)quote["Coverage"]);
            string previewLog=previewPublished?_candidateLog:"";
            _candidateLog=ConstraintOptimizationWorkbench.DescribeCompleteReport(_integerRunReport);
            var result=_integerRunReport["result"] as JObject;
            var geometry=result?["geometry_result"] as JObject;
            var adaptive=result?["adaptive_wall_modulus"] as JObject;
            var firstPreview=result?["first_partition_preview"] as JObject;
            bool jointTrial=(string)adaptive?["rule"]=="localized_partition_trial";
            string comparisonNote="";
            if(geometry!=null)
            {
                _candidateLog=(operation=="review"?IntegerReviewLabel:"几何预览")+"  "+(string)geometry["status"]+Environment.NewLine+
                    ConstraintOptimizationWorkbench.DescribeGeometryIssues(geometry);
                var feedback=geometry["search"]?["review_feedback"] as JObject;
                if(feedback!=null)_candidateLog+=Environment.NewLine+SlicingPostReview.DescribeFeedback(feedback);
                AddIntegerGeometryRow(source,geometry,result["preliminary_review"] as JObject,originals,direct);
                foreach(var variant in result["alternative_reviews"] as JArray??new JArray())
                    AddIntegerGeometryRow(source,variant["geometry_result"] as JObject,variant["preliminary_review"] as JObject,originals,direct);
                var comparison=geometry["search"]?["selection_comparison"] as JArray;
                var second=comparison?.FirstOrDefault(item=>(string)item["selection_policy"]=="fewest_panels");
                if((string)second?["status"]=="search_incomplete")comparisonNote="少板优先方案的搜索未完成。";
                else if(second?["identical_to"]!=null)comparisonNote="两个目标选出了同一个方案。";
                if((int?)feedback?["cut_count"]>0)comparisonNote+="已根据搭接或模台冲突重新求解。";
                string adaptiveReport=ConstraintOptimizationWorkbench.DescribeAdaptiveWallModulus(adaptive);
                if(!string.IsNullOrEmpty(adaptiveReport))_candidateLog+=Environment.NewLine+adaptiveReport;
            }
            AddIntegerTrialRow(source,adaptive,originals);
            bool firstPreviewAvailable=previewPublished;
            if(!_stopAfterCurrent)
            {
                if(result?["partition_previews"] is JArray variants)
                    foreach(var variant in variants.OfType<JObject>())
                        firstPreviewAvailable=showFirstPartition(variant)||firstPreviewAvailable;
                else if(firstPreview!=null)firstPreviewAvailable=showFirstPartition(firstPreview)||firstPreviewAvailable;
            }
            if(previewPublished)_candidateLog+=Environment.NewLine+previewLog;
            var previousSelection=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            if(engineeringPublished)_pendingSchemes.RemoveAll(row=>row.IntegerWorkflow&&!row.FirstPartitionPreview);
            AddCheckedIntegerRows(source,result?["result"] as JObject,operation,originals,direct);
            gridCostSchemes.ItemsSource=_pendingSchemes.ToList();
            var sameSelection=previousSelection==null?null:_pendingSchemes.FirstOrDefault(row=>row.SchemeId==previousSelection.SchemeId);
            if(sameSelection!=null)gridCostSchemes.SelectedItem=sameSelection;
            else gridCostSchemes.SelectedIndex=_pendingSchemes.Count>0?0:-1;
            string status=(string)result?["status"];
            string solveStatus=(string)(result?["result"] as JObject)?["status"];
            var preparation=result?["preparation"] as JObject;
            var issues=((preparation??geometry??firstPreview)?["issues"] as JArray??new JArray()).OfType<JObject>().ToList();
            bool constructionPending=issues.Any(issue=>(string)issue["reason"]=="wall_construction_requires_review");
            bool nodeCoveragePending=issues.Any(issue=>
                (string)issue["reason"]=="source_node_decomposition_unavailable"||issue["unadapted_patterns"] is JArray);
            string outcome=status=="engineering_inputs_pending"?"工程参数待补，见计算明细。":
                status=="partition_estimate_available"?$"已生成 {_pendingSchemes.Count(row=>row.FirstPartitionPreview)} 套全楼划分。可选择一套查看工程量、估算和待核项。":
                status=="partition_quantity_pending"?"已保留线性整数划分，估算完成所需数据见方案明细。":
                status=="weight_grid_candidate_paths_unavailable"?PartitionDiagnostics.PathMessage(result,source):
                status=="geometry_inputs_missing"?"模型几何输入有缺项，见计算明细中的楼层、构件和字段。":
                status=="constraint_conflict"?"工程约束存在可证明的尺寸冲突，见计算明细。":
                status=="search_interrupted"?"搜索已停止。":
                status=="search_incomplete"||status=="geometry_search_incomplete"||solveStatus=="search_incomplete"||solveStatus=="feasible_search_incomplete"?"搜索尚未完成。":
                status=="engineering_search_failed"?"工程求解失败，见计算明细。":
                firstPreviewAvailable&&solveStatus=="finite_domain_infeasible"?"当前分缝范围内没有通过工程校核的组合，见计算明细。":
                _pendingSchemes.Count==0&&(string)firstPreview?["status"]=="candidate_generation_failed"?"几何候选生成未找到全楼组合，见计算明细。":null;
            if(operation=="weight_grid"&&result!=null)
            {
                int coarse=result["coarse"] is JArray coarseRuns?coarseRuns.Count:0;
                int fine=result["fine"] is JArray fineRuns?fineRuns.Count:0;
                if(outcome==null||coarse+fine>0)
                    outcome=$"已记录 {coarse} 组粗网格、{fine} 组细网格。{(status=="weight_grid_available"?"可比较各方案和适用权重。":"部分方案或计量待核，详见计算明细。")}";
            }
            if(fixedWeights)
            {
                if(status=="fixed_weight_available"||firstPreviewAvailable)
                {
                    int found=_pendingSchemes.Count(row=>row.FirstPartitionPreview);
                    outcome=$"三目标加权划分 · {found} 套方案";
                    if(found<CurrentTargets.SchemeCount&&status!="search_interrupted")
                        outcome+="，本轮未取得全部 "+CurrentTargets.SchemeCount+" 套。";
                }
                else if(status=="weight_grid_anchors_incomplete"||status=="weight_grid_normalization_incomplete")
                    outcome="本轮单目标基准或归一化校核尚未完成，见计算明细。";
                else if(status=="fixed_weight_incomplete")
                    outcome="本轮加权求解未取得通过初核的方案，见计算明细。";
            }
            txtState.Text=outcome!=null?(firstPreviewAvailable&&status!="partition_estimate_available"&&!UsesPartitionWeights(operation)?"已保留全楼试排。":"")+outcome:firstPreviewAvailable?(ConstraintModelApplication.CanApplyFirstPartitionPreview(firstPreview)?
                "已生成全楼几何划分。可应用板体划分，待核项见方案明细。":"已生成全楼几何试排。部分墙板实体宽不足 600 mm，位置见方案明细。"):
                status=="engineering_inputs_pending"?(IsRankedLike(operation)?"方案比较还缺项目参数，见计算明细。":"完整算法停在项目输入检查，缺项见计算明细。"):
                (string)adaptive?["status"]=="preview_available"?(jointTrial?"已生成全楼划分试排。放宽位置和待核项见方案比较。":"已生成余尺板放宽备选。放宽位置和待核项见方案比较。"):
                _pendingSchemes.Count>0?(isGa?"已通过遗传算法生成 "+_pendingSchemes.Count+" 项划分方案，请在方案比较页查看。":"已生成 "+_pendingSchemes.Count+" 项整数划分，请在方案比较页查看。"+comparisonNote):
                constructionPending?"墙顶构造待核。待核墙体的楼层和轴线位置见计算明细。":
                status=="model_input_incomplete"&&nodeCoveragePending?"节点模式覆盖不足，请在计算明细中查看待核节点。":
                status=="preliminary_review_infeasible"?"本次分缝范围内没有方案能满足已核实的搭接和模台条件。请查看计算明细。":
                solveStatus=="finite_domain_infeasible"?"当前有限分缝范围内无可行划分。请查看计算明细中的具体冲突。":
                "本次未生成可展示的方案，请查看计算明细。";
            bool metricRows=_pendingSchemes.Any(row=>row.ComparisonSlabTypeCount.HasValue);
            ShowComparisonMetrics(metricRows);
            txtEconomicsState.Text=metricRows
                ? "按墙板和楼板分别统计板型，竖缝按墙板实长汇总。"
                : txtState.Text;
            tabEconomics.IsSelected=true;
            ShowIntegerAssessment(result,operation);
            ReportFeedback(source,result,operation);
        }

        private static void AddPartitionWeightControls(JObject source,JObject parameters,string operation,bool skipJunctionHeightCheck,PartitionPreference targets)
        {
            if(!UsesPartitionWeights(operation))return;
            source["junction_height_check_waived"]=skipJunctionHeightCheck;
            var controls=new JObject{["skip_junction_height_check"]=skipJunctionHeightCheck};
            targets.ValidateRemainderLimit();
            if(targets.WallRemainderLimit!=4)controls["wall_exception_limit"]=targets.WallRemainderLimit;
            if(operation==FixedWeightPartition)
            {
                targets.Validate();
                controls["selected_weights_pct"]=new JArray(targets.Percentages.Select(value=>
                    value==decimal.Truncate(value) ? new JValue((int)value) : new JValue(value)));
                controls["fixed_scheme_count"]=targets.SchemeCount;
                controls["reference_run_seconds"]=150;
                controls["per_run_seconds"]=60;
                controls["max_pricing_checks_per_weight"]=20;
            }
            parameters["weight_grid_controls"]=controls;
        }

        private void AddCheckedIntegerRows(JObject source,JObject solve,string operation,
            Dictionary<string,DbElement> originals,bool direct,bool bestOnly=false)
        {
            foreach(var row in ConstraintOptimizationWorkbench.CompleteSolutionRows(solve,operation).Take(bestOnly?1:int.MaxValue))
            {
                var reports=row.Candidate["engineering"]?["reports"];
                var detail=(reports?["partition_connections"]??reports?["native_connections"]) as JObject;
                var finalGeometry=detail?["geometry_result"] as JObject;
                if(finalGeometry==null)continue;
                Func<CancellationToken,Task> apply=null;
                bool projected=(string)detail["assessment_method"]=="analytical_projection";
                if (ReadyEngineering(row.Candidate["engineering"],detail))
                    apply=cancel=>ApplyIntegerCandidateAsync(source,row.Candidate,finalGeometry,direct,cancel);
                bool wallRatio=(solve?["objective_priority"] as JArray)?.Values<string>().Contains("wall_post_connection_type_ratio")==true;
                string rankedMetrics=wallRatio?$"墙板连接后 {(int?)row.Candidate["engineering"]?["actual_wall_type_count"]} 类 / {(int?)row.Candidate["engineering"]?["actual_wall_panel_count"]} 块，类型占比 {row.TypeRatio:P1}，墙板竖缝 {row.SeamMm/1000:0.###} m。":
                    $"连接后类型 {row.TypeCount} 种，墙板竖缝 {row.SeamMm/1000:0.###} m。";
                string summary=row.Engineering+"。"+row.Proof+Environment.NewLine+
                    (IsRankedLike(operation)?rankedMetrics:
                        "Nt/Np "+row.TypeRatio.ToString("0.0000")+"，接缝 "+row.SeamMm.ToString("N1")+" mm。");
                if(IsRankedLike(operation)&&(int?)row.Candidate["slab_exception_count"] is int slabExceptions)
                {
                    int slabMax=(int?)finalGeometry["slab_modulus_fallback"]?["maximum_per_slab"]??1;
                    summary+=Environment.NewLine+$"楼板非模数余尺板共 {slabExceptions} 块，每块源楼板最多 {slabMax} 块。";
                }
                if(finalGeometry["wall_modulus_fallback"] is JObject modulus)
                    summary+=Environment.NewLine+ConstraintOptimizationWorkbench.DescribeWallModulusFallback(modulus);
                if(finalGeometry["slab_modulus_fallback"] is JObject slabModulus)
                    summary+=Environment.NewLine+ConstraintOptimizationWorkbench.DescribeSlabModulusFallback(slabModulus);
                var estimate=reports?["comparison_cost"] as JObject;
                if(projected)
                {
                    if((int?)estimate?["selected"]?["Resources"]?["Trips"] is int trips)
                        summary+=Environment.NewLine+$"运输 {trips} 车次。";
                    summary+=Environment.NewLine+(string)estimate?["quantity_basis"];
                }
                AddIntegerRow(row.Name,source,finalGeometry,originals,summary,row.Cost,null,
                    comparisonEstimate:(string)row.Candidate["engineering"]?["stage"]=="partition_comparison",applyAsync:apply,
                    calculationDetails:IsRankedLike(operation)?SlicingPostReview.DescribeComparison(estimate):null,
                    trips:(int?)estimate?["selected"]?["Resources"]?["Trips"],
                    typeCount:wallRatio?(int?)row.Candidate["engineering"]?["actual_wall_type_count"]:
                        IsRankedLike(operation)?(int?)row.TypeCount:null,wallSeamMm:IsRankedLike(operation)?(double?)row.SeamMm:null,
                    comparisonQuote:estimate);
            }
        }

        private void ShowIntegerAssessment(JObject result,string operation)
        {
            if(!IsRankedLike(operation)||result==null)return;
            if(UsesPartitionWeights(operation))
            {
                var first=(result["partition_previews"] as JArray)?.First as JObject;
                string check=(string)result["junction_height_check"];
                if(first==null && string.IsNullOrEmpty(check))return;
                string note=check=="waived_for_this_run"?"未检查节点高差":
                    check=="required"?"本轮要求检查节点高差":"节点高差检查范围待核";
                if(first!=null)
                {
                    string alignment=(bool?)first["interfloor_review"]?["feasible"]==true?"对缝初核通过":"对缝待核";
                    int pending=(first["pending_preliminary_modules"] as JArray)?.Count??0;
                    note+="    首套方案  "+alignment+(pending==0?"":"，另有 "+pending+" 项待核");
                }
                _integerAssessmentSummary.Text=note+"。";
                _integerAssessmentSummary.Visibility=Visibility.Visible;
                return;
            }
            var solve=result["result"] as JObject;
            if(operation=="ga_ranked")
            {
                var ga=solve?["ga_stats"] as JObject;
                var gaBest=solve?["best"] as JObject;
                int gens=(int?)ga?["generations_completed"]??0;
                int evals=(int?)ga?["engineering_calls"]??0;
                int feas=(int?)ga?["feasible_count"]??0;
                string gaMain=gaBest!=null?$"已找到可行方案（第 {gens} 代，评价 {evals} 次，可行 {feas} 次），最优性未证":
                    $"遗传算法未找到可行方案（第 {gens} 代，评价 {evals} 次）";
                if((double?)gaBest?["engineering"]?["core_cost_rmb"] is double bestCost)gaMain+="，当前最优 "+bestCost.ToString("N2")+" 元";
                string gaSub=(bool?)gaBest?["engineering"]?["feasible"]==true
                    ?"搭接、错缝、模板空间、模台、运输和吊装通过，费用已估算"
                    :(string)result["status"]=="engineering_inputs_pending"?"待补项目条件":"等待通过校核的组合";
                _integerAssessmentSummary.Text="遗传算法  "+gaMain+Environment.NewLine+"工程校核  "+gaSub;
                _integerAssessmentSummary.Visibility=Visibility.Visible;
                return;
            }
            bool optimum=(string)solve?["status"]=="finite_domain_optimal";
            var best=solve?["best"] as JObject;
            var partition=result["first_partition_preview"] as JObject;
            if(best==null&&(string)partition?["status"]=="preview_available")
            {
                string partitionStatus=(string)partition["optimization"]?["state"]=="retained_domain_ranked"
                    ?"已完成保留候选范围内的排序":"已保留可行划分，优化最优性待证明";
                string engineeringStatus;
                switch((string)result["engineering_status"])
                {
                    case "engineering_inputs_pending":engineeringStatus="部分工程条件待补";break;
                    case "constraint_conflict":engineeringStatus="存在尺寸冲突，见计算明细";break;
                    case "search_incomplete":engineeringStatus="工程搜索尚未完成";break;
                    default:engineeringStatus="待工程校核，见计算明细";break;
                }
                _integerAssessmentSummary.Text="整数划分  "+partitionStatus+Environment.NewLine+"工程校核  "+engineeringStatus;
                _integerAssessmentSummary.Visibility=Visibility.Visible;
                return;
            }
            var bounds=(result["solver_control"] as JObject)?["cost_bounds"] as JObject;
            string main=optimum?"最优性已证明":best!=null?"已有可行组合，最优性待证明":
                (string)solve?["status"]=="finite_domain_infeasible"?"当前分缝范围无可行组合":"尚无通过校核的组合";
            if((double?)bounds?["lower_rmb"] is double lower)main+="，下界 "+lower.ToString("N2")+" 元";
            if((double?)bounds?["gap_rmb"] is double gap)main+="，差额 "+gap.ToString("N2")+" 元";
            string sub=(bool?)best?["engineering"]?["feasible"]==true
                ?"搭接、错缝、模板空间、模台、运输和吊装通过，费用已估算"
                :(string)result["status"]=="engineering_inputs_pending"?"待补项目条件":"等待通过校核的组合";
            _integerAssessmentSummary.Text="主问题   "+main+Environment.NewLine+"子问题   "+sub;
            _integerAssessmentSummary.Visibility=Visibility.Visible;
        }

        private void SetIntegerBusy(bool busy)
        {
            btnSlabReview.IsEnabled=btnLayoutFeedback.IsEnabled=!busy;
            _isGenerating=busy;btnStopCandidates.IsEnabled=busy;panelSlicingInputs.IsEnabled=!busy;tabConstruction.IsEnabled=!busy;
            btnClear.Visibility=Visibility.Collapsed;
            btnClear.IsEnabled=!busy;btnGenerate.IsEnabled=!busy;
            btnApplyScheme.IsEnabled=false;btnExport.IsEnabled=false;LoadingOverlay.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
            if(!busy)CloseWhenIdle();
        }

        private void AddIntegerGeometryRow(JObject source,JObject geometry,JObject review,Dictionary<string,DbElement> originals,bool direct)
        {
            if(geometry==null||!ConstraintModelApplication.CanApplyGeometryResult(geometry))return;
            string name="整数划分预览";
            if(review!=null)
            {
                switch((string)geometry["search"]?["selection_policy"])
                {
                    case "preferred_slab_widths":name="常用板宽优先";break;
                    case "fewest_panels":name="少板优先";break;
                    default:name=IntegerReviewLabel;break;
                }
            }
            Action apply=review==null?null:(Action)(()=>ApplyIntegerGeometry(source,geometry,direct));
            AddIntegerRow(name,source,geometry,originals,_candidateLog,null,apply,review);
        }

        private void AddIntegerTrialRow(JObject source,JObject trial,Dictionary<string,DbElement> originals)
        {
            if((string)trial?["status"]!="preview_available"||!(trial["geometry_result"] is JObject geometry))return;
            bool jointTrial=(string)trial["rule"]=="localized_partition_trial";
            var quote=trial["comparison_quote"] as JObject;
            AddIntegerRow(jointTrial?"全楼划分试排":"余尺板放宽备选",source,geometry,originals,
                ConstraintOptimizationWorkbench.DescribeAdaptiveWallModulus(trial),(double?)quote?["total_rmb"],null,
                review:trial["preliminary_review"] as JObject,comparisonEstimate:quote!=null,comparisonQuote:quote,
                adaptivePreview:true,pricingStatus:ConstraintOptimizationWorkbench.DescribeAdaptivePricing(trial));
        }

        private void FirstPartitionPreview_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating||doc==null)return;
            cmbAlgorithmMode.SelectedItem=_integerMode;
            RunIntegerWorkflow("first_partition");
        }

        internal static string DescribeFirstPartitionOpening(JObject opening)
        {
            string floor=(string)opening["floor_name"]??(string)opening["floor_id"];
            string id=(string)opening["opening_number"]??(string)opening["opening_id"];
            string location=$"楼层 {floor}，洞口 {id}，";
            if(opening["source_axis_endpoints_xy_mm"] is JArray ends&&ends.Count==2)
            {
                string PointText(JToken p)=>$"({(double)p[0]:0.#}, {(double)p[1]:0.#})";
                location+=$"{PointText(ends[0])} 至 {PointText(ends[1])}，";
            }
            return $"{location}{(double)opening["opening_width_mm"]:0.#} mm 洞口";
        }

        private bool AddFirstPartitionPreviewRow(JObject source,JObject preview,Dictionary<string,DbElement> originals)
        {
            if(preview==null)return false;
            if((string)preview["status"]!="preview_available")
            {
                _candidateLog+=Environment.NewLine+"首个几何试排："+(string)preview["reason"]+Environment.NewLine+
                    ConstraintOptimizationWorkbench.DescribeGeometryIssues(preview);
                if(preview["opening_width_conflicts"] is JArray conflicts&&conflicts.Count>0)
                    _candidateLog+=Environment.NewLine+conflicts.ToString(Formatting.Indented);
                return false;
            }
            var geometry=(JObject)preview["geometry_result"];
            var plan=ConstraintModelApplication.BuildFirstPartitionPreviewPlan(source,preview);
            int Count(string field)=>(preview[field] as JArray)?.Count??0;
            var summary=$"名义墙板宽度不超过 {(double)preview["wall_nominal_width_limit_mm"]:0} mm，节点断开。"+Environment.NewLine+
                $"试排调整：墙端构造 {Count("wall_tail_merges")} 处，洞口分缝 {Count("opening_relaxations")} 处，节点端距 {Count("node_end_relaxations")} 处。"+
                Environment.NewLine+$"上下层对缝冲突 {(preview["interfloor_review"]?["conflicts"] as JArray)?.Count??0} 组，初核冲突 {Count("preliminary_conflicts")} 项。";
            switch((string)preview["optimization"]?["state"])
            {
                case "feasible":summary+="\n已找到首个全楼整数可行方案，正在继续选优。";break;
                case "incomplete":summary+="\n优化尚未完成，已保留可行方案。";break;
                case "retained_domain_ranked":summary+="\n已完成保留候选范围内的成本、类型和竖缝排序。";break;
                case "no_distinct_partition":summary+="\n在保留的候选范围和当前几何质量条件下，只找到这一套板体位置。";break;
            }
            if(Count("protected_facade_nodes")>0)
                summary+=Environment.NewLine+$"{Count("protected_facade_nodes")} 处内外墙交接由外墙占据节点核心，内墙内收。";
            if(Count("construction_pending")>0)
                summary+=Environment.NewLine+$"{Count("construction_pending")} 处墙顶构造待确认，试排按源墙几何显示。";
            if(Count("construction_transition_alignments")>0)
                summary+=Environment.NewLine+$"{Count("construction_transition_alignments")} 处墙顶构造分界与节点板边合并，具体位置见计算明细。";
            if(Count("cantilever_host_merges")>0)
                summary+=Environment.NewLine+$"{Count("cantilever_host_merges")} 组悬挑板与相邻房间板联合划分，跨根边的板体连续，根边支承待工程校核。";
            if(preview["opening_width_conflicts"] is JArray widthConflicts&&widthConflicts.Count>0)
            {
                summary+=Environment.NewLine+$"{widthConflicts.Count} 个洞口加两侧净墙肢的宽度超过墙板上限。";
                foreach(var opening in widthConflicts.OfType<JObject>().Take(3))
                    summary+=Environment.NewLine+DescribeOpeningWidthConflict(opening);
            }
            bool canApply=ConstraintModelApplication.CanApplyFirstPartitionPreview(preview);
            if(Count("opening_relaxations")>0)
                summary+=Environment.NewLine+$"{Count("opening_relaxations")} 处净墙肢不足 400 mm，应用后列入工程待核项。";
            if(!canApply)
                summary+=Environment.NewLine+"部分墙板实体宽不足 600 mm，方案可查看。";
            var details=new JObject{["wall_tail_merges"]=preview["wall_tail_merges"],
                ["cantilever_host_merges"]=preview["cantilever_host_merges"],
                ["construction_transition_alignments"]=preview["construction_transition_alignments"],
                ["opening_relaxations"]=preview["opening_relaxations"],["node_end_relaxations"]=preview["node_end_relaxations"],
                ["wall_relaxations"]=preview["wall_relaxations"],["interfloor_conflicts"]=preview["interfloor_review"]?["conflicts"],
                ["preliminary_conflicts"]=preview["preliminary_conflicts"],["construction_pending"]=preview["construction_pending"],
                ["preview_construction_defaults"]=preview["preview_construction_defaults"],
                ["optimization"]=preview["optimization"],["candidate_coverage"]=preview["candidate_coverage"],
                ["protected_facade_nodes"]=preview["protected_facade_nodes"],["selection_priorities"]=preview["selection_priorities"],
                ["opening_width_conflicts"]=preview["opening_width_conflicts"],["opening_placements"]=preview["opening_placements"]};
            _candidateLog+=Environment.NewLine+summary+Environment.NewLine+details.ToString(Formatting.Indented);
            Action apply=canApply?(Action)(()=>{
                var receipt=ConstraintModelApplication.ApplyFirstPartitionPreview(doc,source,preview,IntegerOutput("constraint-model-applications"));
                RecordIntegerApplication(receipt,"已应用全楼几何划分，保留原门窗洞口。新板体标记为待工程校核。");
            }):null;
            var estimate=preview["partition_estimate"] as JObject;
            if(estimate!=null)
            {
                if(estimate["quantities_by_category"] is JObject quantities)
                    foreach(var group in quantities.Properties())
                        summary+=Environment.NewLine+$"{(group.Name=="wall"?"墙板":"楼板")}混凝土 {(decimal)group.Value["concrete_m3"]:0.###} m³。";
                summary+=Environment.NewLine+(string)estimate["quantity_basis"];
                if((double?)estimate["wall_vertical_seam_m"] is double seams)
                    summary+=Environment.NewLine+$"墙板竖缝总长 {seams:0.###} m。";
                if((decimal?)estimate["priced_subtotal_rmb"] is decimal subtotal)
                    summary+=Environment.NewLine+$"已计价含税小计 {subtotal:N2} 元。";
                if((string)estimate["reason"] is string reason)summary+=Environment.NewLine+"估算待补："+reason;
            }
            var types=geometry.SelectTokens("$.groups[*].candidates[*]").Where(candidate=>(string)candidate["element_category"]=="wall")
                .SelectMany(candidate=>candidate["panel_type_ids"] as JArray??new JArray()).Select(type=>(string)type).ToList();
            int distinctTypes=types.Distinct().Count();
            if(types.Count>0)summary+=Environment.NewLine+$"墙板板体 {distinctTypes} 类 / {types.Count} 块，类型占比 {(double)distinctTypes/types.Count:P1}。";
            var optimization=preview["optimization"];
            string name=(string)optimization?["stage"]=="refined"?"扩展候选优化方案":
                (string)optimization?["stage"]=="initial"?"首套可行方案":"全楼整数可行方案";
            if(preview["weight_grid_metrics"] is JObject metrics && preview["weight_grid_scenarios"] is JArray scenarios)
            {
                name=$"权重方案 {optimization["scheme_number"]}";
                var fixedWeight=scenarios.OfType<JObject>().FirstOrDefault(row=>row["scheme_number"]!=null||(string)row["name"]=="fixed_weight");
                if(fixedWeight!=null)
                {
                    int number=(int?)fixedWeight["scheme_number"]??1;
                    name=$"三目标加权方案 {number}";
                    if((bool?)fixedWeight["tied_with_previous"]==true)name+="（同分）";
                    bool orderProven=(bool?)fixedWeight["order_proven"]??(string)fixedWeight["status"]=="retained_domain_model_optimal";
                    summary+=Environment.NewLine+(orderProven?$"第 {number} 套在保留候选域内的加权顺序已证。"
                        :"已保留通过初核的可行解，加权顺序待证明。");
                    if((double?)fixedWeight["normalized_model_score"] is double score)
                        summary+=Environment.NewLine+$"归一化加权分数 {score:0.000000}。";
                    if((decimal?)metrics["cost_model_rmb"] is decimal modelCost)
                        summary+=Environment.NewLine+$"搜索用可变成本模型下界 {modelCost:N2} 元。";
                    if((double?)metrics["wall_seam_measured_m"] is double measuredSeam&&estimate?["wall_vertical_seam_m"]==null)
                        summary+=Environment.NewLine+$"墙板竖缝总长 {measuredSeam:0.###} m。";
                }
                summary+=Environment.NewLine+$"楼板板体 {metrics["slab_types"]} 类 / {metrics["slab_panels"]} 块。";
                var weights=scenarios.Where(row=>(string)row["role"]==null).Select(row=>row["weights_pct"]).OfType<JArray>()
                    .Select(w=>string.Join("/",w.Select(value=>$"{value}%")));
                if(weights.Any())summary+=Environment.NewLine+"成本／板型／竖缝权重 "+string.Join("、",weights);
                int pricedScenarios=scenarios.Count(row=>(string)row["role"]=="fully_priced_incumbent");
                if(pricedScenarios>0)summary+=Environment.NewLine+$"已为 {pricedScenarios} 组计算保留本方案作为完整复价备选。";
                details["weight_grid_metrics"]=metrics.DeepClone();
                details["weight_grid_scenarios"]=scenarios.DeepClone();
                if(preview["weight_grid_delta"] is JObject delta)
                {
                    string baseline=(string)preview["weight_grid_baseline_label"];
                    details["comparison_baseline"]=baseline;
                    details["weight_grid_delta"]=delta.DeepClone();
                    string Difference(string key,string unit)=>(double?)delta[key] is double value?
                        value.ToString("+0.##;-0.##;0",CultureInfo.CurrentCulture)+" "+unit:"待复价";
                    summary+=Environment.NewLine+$"相比 {baseline} 基准，可变成本 {Difference("cost_repriced_rmb","元")}，墙板类型 {Difference("wall_types","类")}，楼板类型 {Difference("slab_types","类")}，竖缝 {Difference("wall_seam_measured_m","m")}。";
                }
                if(estimate?["j_support_placement"] is JObject jSupport)
                {
                    details["j_support_placement"]=jSupport.DeepClone();
                    int omitted=(jSupport["omitted_segments"] as JArray)?.Count??0;
                    if(omitted>0)summary+=Environment.NewLine+$"{omitted} 段净支承长度未超过适用钢板投影宽度加 240 mm，按项目规则免设 J 节点。";
                }
                if(estimate?["wall_slab_coordination"] is JObject coordination)
                {
                    details["wall_slab_coordination"]=coordination.DeepClone();
                    if((bool?)coordination["feasible"]==true)
                    {
                        int exempt=(coordination["checks"] as JArray)?.Count(c=>(bool?)c["clearance_exempt"]==true)??0;
                        summary+=Environment.NewLine+$"墙板与楼板相对位置校核通过，其中 {exempt} 对中心线偏移不超过 150 mm，免查净距。";
                    }
                    else if((bool?)coordination["feasible"]==null)
                        summary+=Environment.NewLine+"墙板与楼板相对位置校核待补。";
                }
                if((decimal?)metrics["cost_repriced_rmb"] is decimal variable)
                    summary+=Environment.NewLine+$"方案可变成本 {variable:N2} 元。";
                else if((decimal?)metrics["priced_variable_subtotal_rmb"] is decimal priced)
                    summary+=Environment.NewLine+$"可变成本已计价小计 {priced:N2} 元，部分计量待核。";
                if(estimate?.SelectTokens("$.connection_quantities.issues[*].position_evidence.conflicts[*]").Any()==true)
                    summary+=Environment.NewLine+"当前连接模板存在局部布置冲突，详见计价与校核明细。";
            }
            if ((bool?)preview["weight_grid_measurement"]==true)
            {
                bool? waived=(bool?)source["junction_height_check_waived"];
                string scope=waived==true ? "本轮未检查节点高差。" : waived==false ?
                    "节点高差已列入本轮划分条件。" : "节点高差检查范围待核。";
                summary=scope+Environment.NewLine+summary;
                details["junction_height_check_waived"]=source["junction_height_check_waived"];
            }
            if((bool?)optimization?["recommended"]==true)name+="（推荐）";
            int existing=_pendingSchemes.FindIndex(row=>row.FirstPartitionPreview&&row.SchemeId==plan.SchemeId);
            AddIntegerRow(name,source,geometry,originals,summary,(double?)estimate?["total_rmb"],apply,
                comparisonQuote:estimate,preparedPlan:plan,typeCount:distinctTypes,wallSeamMm:(double?)estimate?["wall_vertical_seam_m"]*1000,
                calculationDetails:SlicingPostReview.DescribeComparison(estimate)+Environment.NewLine+details.ToString(Formatting.Indented));
            var added=_pendingSchemes[_pendingSchemes.Count-1];
            if(preview["weight_grid_metrics"] is JObject measures)
            {
                added.ComparisonSlabTypeCount=(int?)measures["slab_types"];
                added.ComparisonTypeCount=(int?)measures["wall_types"] ?? added.ComparisonTypeCount;
                if((double?)measures["wall_seam_measured_m"] is double length) added.ComparisonWallSeamMm=length*1000;
            }
            if((string)estimate?["state"]=="partial"&&(decimal?)estimate["priced_subtotal_rmb"] is decimal partial)
            {
                added.Amount=partial.ToString("N2",CultureInfo.CurrentCulture);
                added.State="部分估算 · 待工程校核";
            }
            if(existing>=0)
            {
                _pendingSchemes[existing]=added;
                _pendingSchemes.RemoveAt(_pendingSchemes.Count-1);
            }
            return true;
        }

        internal static string DescribeOpeningWidthConflict(JObject opening)
        {
            double pier=(double?)opening["minimum_pier_each_side_mm"]??400;
            return $"{DescribeFirstPartitionOpening(opening)}，{opening["opening_width_mm"]:0.#} + {pier:0.#} × 2 = " +
                $"{opening["minimum_actual_panel_width_mm"]:0.#} mm，超过名义板宽上限 {opening["wall_nominal_width_limit_mm"]:0.#} mm。";
        }

        private void ImportGeometryPreview_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating||doc==null)return;
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="导入 EasyBIM 几何划分方案",Filter="EasyBIM 几何划分 (*.json)|*.json"};
            if(dialog.ShowDialog(this)!=true)return;
            try
            {
                var package=JObject.Parse(File.ReadAllText(dialog.FileName,Encoding.UTF8));
                JObject source,geometry;
                JObject firstPreview=null;
                ConstraintApplicationPlan plan=null;
                if((string)package["schema"]=="easybim-first-partition-preview-v1")
                {
                    firstPreview=ConstraintModelApplication.ReadImportedFirstPartitionPreview(package,out source);
                    geometry=(JObject)firstPreview["geometry_result"];
                }
                else plan=ConstraintModelApplication.PrepareImportedPreview(package,out source,out geometry);
                StructuralLayoutHost.RequireSlicingInputUnchanged(doc,true,(string)source["input_token"]);
                LoadIntegerProjectProfile((string)source["source_fingerprint"]);
                var ids=plan==null?new HashSet<string>(source["source_elements"]
                    .Where(item=>(string)item["Kind"]=="wall"||(string)item["Kind"]=="slab").Select(item=>(string)item["Id"])):
                    new HashSet<string>(plan.SourceIds);
                var originals=ArrangementModelHost.Floors(doc).SelectMany(v=>doc.GetElements(v))
                    .Where(item=>ids.Contains(item.UniqueId)).GroupBy(item=>item.UniqueId).ToDictionary(g=>g.Key,g=>g.First());
                if(originals.Count!=ids.Count)throw new InvalidOperationException("当前模型缺少方案中的参与构件。");
                if(firstPreview!=null)
                {
                    InvalidateCandidates();_applied=false;_applicationRecord=null;_economicModeForRun=false;_lastPipeline=null;
                    _candidateLog="";
                    if(!AddFirstPartitionPreviewRow(source,firstPreview,originals))
                        throw new InvalidOperationException("文件中没有可显示的几何试排。");
                    _integerRunReport=new JObject{["execution"]="completed",["result"]=new JObject{
                        ["operation"]="first_partition",["first_partition_preview"]=firstPreview}};
                    gridCostSchemes.ItemsSource=_pendingSchemes.ToList();gridCostSchemes.SelectedIndex=0;
                    tabEconomics.IsSelected=true;
                    txtState.Text=txtEconomicsState.Text=ConstraintModelApplication.CanApplyFirstPartitionPreview(firstPreview)?
                        "已导入几何试排。可应用板体划分，待核项见方案明细。":"已导入几何试排。请在计算明细中核对限制条件。";
                    ShowSelectedCost();
                    return;
                }
                var summary=new StringBuilder("已核对源模型和划分实体。应用后，板体标记为待工程校核。");
                int cantileverCount=plan.Panels.Count(p=>p.CantileverRootEdge!=null);
                if(cantileverCount>0)summary.AppendLine().Append($"按确认的根边写入 {cantileverCount} 块悬挑楼板。本次写回仅生成板体。");
                if(plan.PendingEngineeringIssues.Any(issue=>(string)issue["reason"]=="opening_clearance_requires_review"||
                    (string)issue["reason"]=="node_end_clearance_requires_review"))
                    summary.AppendLine().Append("部分门窗洞口及节点端距采用试排值，具体偏离见方案文件。");
                if(plan.PendingEngineeringIssues.Any(issue=>(string)issue["reason"]=="interfloor_seams_require_review"))
                    summary.AppendLine().Append("存在上下层未对齐墙缝，位置见方案文件。");
                InvalidateCandidates();_applied=false;_applicationRecord=null;_economicModeForRun=false;_lastPipeline=null;
                _candidateLog=summary.ToString();
                AddIntegerRow("导入的几何划分",source,geometry,originals,_candidateLog,null,()=>{
                    var receipt=ConstraintModelApplication.ApplyImportedPreview(doc,source,plan,IntegerOutput("constraint-model-applications"));
                    RecordIntegerApplication(receipt,"已应用几何划分。请核对板体后保存工程。");
                },preparedPlan:plan);
                _integerRunReport=new JObject{["execution"]="completed",["result"]=new JObject{
                    ["operation"]="import_geometry",["geometry_result"]=geometry}};
                gridCostSchemes.ItemsSource=_pendingSchemes.ToList();gridCostSchemes.SelectedIndex=0;
                tabEconomics.IsSelected=true;
                txtState.Text=txtEconomicsState.Text="已导入几何划分。可预览或应用到当前模型。";
                ShowSelectedCost();
            }
            catch(Exception error){txtState.Text="方案导入失败："+error.Message;}
        }

        private void AddIntegerRow(string name,JObject source,JObject geometry,Dictionary<string,DbElement> originals,string summary,double? cost,Action apply,JObject review=null,
            bool comparisonEstimate=false,Func<CancellationToken,Task> applyAsync=null,string calculationDetails=null,
            int? trips=null,int? typeCount=null,double? wallSeamMm=null,JObject comparisonQuote=null,bool adaptivePreview=false,string pricingStatus=null,
            ConstraintApplicationPlan preparedPlan=null)
        {
            var plan=preparedPlan??(adaptivePreview?ConstraintModelApplication.BuildAdaptivePreviewPlan(source,geometry):ConstraintModelApplication.BuildPlan(source,geometry));
            var data=new Cmd_06_ModularSlicing.SchemeData();
            foreach(var panel in plan.Panels)
                data.ElementsWithView.Add(Tuple.Create(ConstraintModelApplication.CreateDetachedPanel(panel,originals[panel.SourceIds[0]],plan.SchemeId),panel.FloorId));
            if(review!=null)
            {
                var cargo=data.ElementsWithView.Select((item,index)=>{
                    var part=SlicingQuantityCollector.TransportCargo(item.Item1);part.Id=plan.Panels[index].Key;return part;
                }).ToList();
                double top=Math.Max(plan.Panels.Max(p=>p.Top),data.ElementsWithView.Select(e=>e.Item1).OfType<EbWallPanel>()
                    .Select(w=>w.TopBaseElev+(w.HasParapetWall?w.ParapetWallHeight:0)).DefaultIfEmpty(double.MinValue).Max());
                review["resources"]=SlicingPostReview.EstimateResources(cargo,_integerProfile,(top-plan.Panels.Min(p=>p.Bottom))/1000);
                summary=(adaptivePreview?summary+Environment.NewLine:"")+SlicingPostReview.Describe(review);
            }
            _pendingSchemes.Add(new SlicingCandidatePreview{IntegerWorkflow=true,Name=name,TransportMode=review==null?"项目工程条件":"项目参数",SchemeId=plan.SchemeId,
                Walls=plan.Panels.Count(p=>p.Kind=="wall"),Slabs=plan.Panels.Count(p=>p.Kind=="slab"),
                ComparisonCostRmb=cost,ComparisonTrips=trips,ComparisonTypeCount=typeCount,ComparisonWallSeamMm=wallSeamMm,
                ComparisonQuote=comparisonQuote,
                AdaptivePreview=adaptivePreview,PricingStatus=pricingStatus,
                SlabLayouts=ReadSlabLayouts(geometry),
                WallWidths=WallWidthRow.Read(source,geometry),WallWidthLimit=WallWidthRow.Limit(geometry),
                GeometryOnlyApplication=apply!=null&&(review!=null||preparedPlan!=null)&&!adaptivePreview,
                FirstPartitionPreview=(bool?)geometry["first_partition_preview"]==true,
                ComparisonEstimate=comparisonEstimate,State=adaptivePreview?"放宽备选，待工程校核":review!=null?"已出初核结果":comparisonEstimate?"校核通过":preparedPlan!=null||apply==null&&applyAsync==null?"待工程校核":"工程可行",Amount=cost?.ToString("N2",CultureInfo.CurrentCulture)??"—",
                Report=summary+(string.IsNullOrWhiteSpace(calculationDetails)?"":Environment.NewLine+calculationDetails),
                ReviewSummary=summary,LapDetails=SlicingPostReview.DescribeLapLocations(review),
                Apply=apply,ApplyAsync=applyAsync,Geometry=CaptureCandidateGeometry(data,true)});
        }
        internal static List<SlicingSlabLayout> ReadSlabLayouts(JObject geometry)
        {
            return geometry["groups"].Where(group=>(string)group["candidates"][0]["element_category"]=="slab")
                .Select(group=>{
                    var candidate=group["candidates"][0];
                    return new SlicingSlabLayout{
                        SourceId=(string)candidate["source_ids"][0],FloorId=(string)group["floor_id"],
                        WidthAxis=(string)candidate["panel_dimensions"][0]["width_axis"],
                        WidthsMm=candidate["panel_dimensions"].Select(d=>(double)d["actual_width_mm"]).ToArray(),
                        CutPositionsMm=candidate["nominal_cut_positions"]?.Values<double>().ToArray()??Array.Empty<double>()
                    };
                }).ToList();
        }

        private void ApplyIntegerGeometry(JObject source,JObject geometry,bool direct)
        {
            StructuralLayoutHost.RequireSlicingInputUnchanged(doc,direct,(string)source["input_token"]);
            var applied=ConstraintModelApplication.Apply(doc,source,geometry,IntegerOutput("constraint-model-applications"));
            RecordIntegerApplication(applied,"已应用几何划分。新板体标记为待工程校核，原门窗洞口保留。请核对模型后保存工程。");
        }

        private async Task ApplyIntegerCandidateAsync(JObject source,JObject candidate,JObject geometry,bool direct,CancellationToken cancel)
        {
            StructuralLayoutHost.RequireSlicingInputUnchanged(doc,direct,(string)source["input_token"]);
            var receipt=ConstraintModelApplication.CreatePartitionReceipt(source,candidate);
            receipt["calculation_trace"]=ConstraintModelApplication.BindCalculationTrace(source,candidate,_integerRunReport);
            txtState.Text=txtLoadingProgress.Text="正在写入划分后的墙板和楼板并核对模型…";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            cancel.ThrowIfCancellationRequested();
            JObject applied=null;
            await RunIntegerWritebackAsync(()=>{
                StructuralLayoutHost.RequireSlicingInputUnchanged(doc,direct,(string)source["input_token"]);
                applied=ConstraintModelApplication.ApplyVerifiedPartition(doc,source,geometry,receipt,IntegerOutput("constraint-model-applications"));
            },cancel);
            RecordIntegerApplication(applied,"墙板和楼板划分已应用，原门窗洞口已保留。请保存工程，节点可在节点布置面板处理。");
        }

        private void RecordIntegerApplication(JObject applied,string message)
        {
            _applicationRecord=applied;_applied=true;_integerRunReport["model_application"]=applied;
            txtState.Text=message;
            var components=(JArray)applied["components"];
            var holes=(JArray)applied["preserved_opening_ids"];
            txtDetails.Text=$"已写入墙板 {components.Count(c=>(string)c["kind"]=="wall")} 块，楼板 {components.Count(c=>(string)c["kind"]=="slab")} 块。"+
                $"保留门窗洞口 {holes.Count} 个。节点待布置。"+Environment.NewLine+Environment.NewLine+
                "写回凭据"+Environment.NewLine+(string)applied["receipt_path"];
            tabResult.IsSelected=true;
            try
            {
                string fingerprint=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc));
                File.WriteAllText(IntegerProjectFile(fingerprint),JsonConvert.SerializeObject(_integerProfile,Formatting.Indented),new UTF8Encoding(false));
            }
            catch(Exception error){txtState.Text+=" 项目参数存档失败："+error.Message;}
            try{ui.RedrawAllViews();}catch(Exception error){txtState.Text+=" 视图刷新失败："+error.Message;}
        }
    }
}
