using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EBAPI.Core;
using GuiDB;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace Axisnetextr
{
    public sealed class SlicingCandidatePreview
    {
        public bool ComparisonEstimate { get; set; }
        public double? ComparisonCostRmb { get; set; }
        public int? ComparisonTrips { get; set; }
        public int? ComparisonTypeCount { get; set; }
        public int? ComparisonSlabTypeCount { get; set; }
        [JsonIgnore] public string ShortName => (Name??"").Replace("三目标加权方案 ","加权 ").Replace("（同分）"," · 同分");
        [JsonIgnore] public string PanelTypeCounts => ComparisonTypeCount.HasValue && ComparisonSlabTypeCount.HasValue ?
            ComparisonTypeCount+" / "+ComparisonSlabTypeCount : "—";
        [JsonIgnore] public string WallSeamMetres => ComparisonWallSeamMm.HasValue ?
            (ComparisonWallSeamMm.Value/1000).ToString("0.###",CultureInfo.CurrentCulture) : "—";
        public double? ComparisonWallSeamMm { get; set; }
        public Newtonsoft.Json.Linq.JObject ComparisonQuote { get; set; }
        public string Name { get; set; }
        public string TransportMode { get; set; }
        public int Rank { get; set; }
        public string DisplayRank { get { return Rank>0?Rank.ToString():"—"; } }
        public string SchemeId { get; set; }
        public int Walls { get; set; }
        public int Slabs { get; set; }
        public int OpeningCrossingSeamCount { get; set; }
        public string Amount { get; set; } = "待填写参数";
        public string Resources { get; set; } = "";
        public string State { get; set; } = "待评价";
        public bool IntegerWorkflow { get; set; }
        public bool GeometryOnlyApplication { get; set; }
        public bool AdaptivePreview { get; set; }
        public bool FirstPartitionPreview { get; set; }
        public string PricingStatus { get; set; }
        [JsonIgnore] public Cmd_06_ModularSlicing.ModularSlicingPipeline Pipeline { get; set; }
        [JsonIgnore] public Action Apply { get; set; }
        [JsonIgnore] public Func<CancellationToken,Task> ApplyAsync { get; set; }
        public string Report { get; set; }
        public string ReviewSummary {get;set;}
        public string LapDetails {get;set;}
        public Newtonsoft.Json.Linq.JObject MilpReceipt {get;set;}
        public List<SlicingGeometryRow> Geometry {get;set;}=new List<SlicingGeometryRow>();
        public List<WallWidthRow> WallWidths {get;set;}=new List<WallWidthRow>();
        public int WallWidthLimit {get;set;}
        public List<SlicingSlabLayout> SlabLayouts {get;set;}=new List<SlicingSlabLayout>();
        public SlicingQuantitySnapshot Quantities { get; set; }
        public string QuantityError { get; set; }
        public object NodePreviewInput { get; set; }
        public SlicingCostEstimate Estimate { get; set; }
        public SlicingResourceResult ResourceEstimate { get; set; }
    }
    public partial class PlugIn_SlicingPanel
    {
        private SlicingCostProfile _costProfile = SlicingCostProfile.CreateReferenceProfile();
        private readonly List<SlicingCandidatePreview> _pendingSchemes = new List<SlicingCandidatePreview>();
        private bool _economicModeForRun;
        private bool _autoTransportForRun;
        private bool _transportRunComplete;
        private string _candidateLog = "";
        private bool _applied;
        private Newtonsoft.Json.Linq.JObject _applicationRecord;

        private void InitEconomics()
        {
            gridCostSchemes.SelectionChanged += (s,e)=>ShowSelectedCost();
            Closing += (s,e)=>{
                if(!IsWorking)return;
                e.Cancel=true;
                if(_closeAfterWork)return;
                _closeAfterWork=true;
                WorkflowWindows.ViewModel(this);
                // A solve can stop immediately. Let an active write transaction finish.
                if(_isGenerating && (_integerSolveCompletion!=null || _generationCancellation==null))
                    StopCandidates_Click(this,null);
            };
            foreach(var box in new[]{txtVerticalGap,txtSlabGap,txtLapWidth,txtLapDepth,txtParapetHeight})
                box.TextChanged += (s,e)=>InvalidateCandidates();
            cmbAlgorithmMode.SelectionChanged += (s,e)=>InvalidateCandidates();
            cmbTransportMode.SelectionChanged += (s,e)=>InvalidateCandidates();
            chkDirectExistingModel.Click += (s,e)=>InvalidateCandidates();
            chkEconomic.Click += (s,e)=>InvalidateCandidates();
            chkEconomic.Checked+=(s,e)=>txtCandidateCount.IsEnabled=!IsIntegerMode&&!IsExperimentReplay&&cmbAlgorithmMode.SelectedIndex!=4;
            chkEconomic.Unchecked+=(s,e)=>txtCandidateCount.IsEnabled=false;
            txtCandidateCount.IsEnabled=chkEconomic.IsChecked==true&&!IsIntegerMode&&!IsExperimentReplay&&cmbAlgorithmMode.SelectedIndex!=4;
        }
        private void InvalidateCandidates()
        {
            ResetFeedback();
            _reviewOnly=false;_importedComparison=null;
            _integerAssessmentSummary.Visibility=Visibility.Collapsed;
            if(_pendingSchemes.Count==0&&_integerRunReport==null)return;
            _integerRunReport=null;
            _pendingSchemes.Clear();gridCostSchemes.ItemsSource=null;btnApplyScheme.IsEnabled=false;btnExport.IsEnabled=false;
            txtEconomicsState.Text="划分条件已变化，请重新生成候选。";
        }
        private void btnCostSettings_Click(object sender,RoutedEventArgs e)
        {
            if(IsIntegerMode){EditIntegerProject();return;}
            if(_reviewOnly){txtState.Text="当前复核历史记录，报价保持导出时的值。请重新生成候选后编辑当前项目报价。";return;}
            if(_isGenerating){txtState.Text="正在生成候选，可先查看已完成方案；本批完成后可修改报价。";return;}
            var window=new SlicingCostSettingsWindow(_costProfile){Owner=this};
            WorkflowWindows.ShowEditor(this,window,()=>{
                bool nodesChanged=JsonConvert.SerializeObject(_costProfile.Nodes)!=JsonConvert.SerializeObject(window.Profile.Nodes);
                _costProfile=window.Profile;
                if(nodesChanged||_pendingSchemes.Any(r=>r.MilpReceipt!=null))InvalidateCandidates();else RefreshCostComparison();
            });
        }
        private void RefreshCostComparison()
        {
            if(_reviewOnly){ShowSelectedCost();return;}
            foreach(var row in _pendingSchemes)
            {
                row.Rank=0;row.Estimate=null;row.ResourceEstimate=null;row.Amount="待填写参数";row.Resources="";
                if(!_economicModeForRun){row.State="原方法方案（未做经济比较）";continue;}
                if(row.Quantities==null){row.Amount="无法计算";row.State="节点或工程量预计算失败";continue;}
                var resources=SlicingResourceEstimator.Evaluate(row.Quantities.Cargo,_costProfile,row.TransportMode,row.MilpReceipt);
                var estimate=SlicingEconomics.Estimate(row.Quantities,_costProfile,resources,row.SchemeId+"|"+row.TransportMode,row.OpeningCrossingSeamCount);
                row.ResourceEstimate=resources;
                if(resources.Feasible)
                    row.Resources=resources.Truck+" / "+resources.Trips+" 车；"+resources.Crane+" / "+resources.Shifts+" 台班";
                row.Estimate=estimate;
                bool reference=estimate.Items.Any(i=>(i.QuoteBasis??"").StartsWith(SlicingReferencePrices.Prefix,StringComparison.Ordinal));
                row.State=estimate.CanRank?(reference?"参考估算（可比较）":"可比较"):(resources.Feasible?"报价未完整":resources.IssueTitle);
                if(estimate.CanRank&&row.OpeningCrossingSeamCount>0)row.State+="，洞口中切 "+row.OpeningCrossingSeamCount+" 处";
                row.Amount=estimate.CanRank?estimate.Total.Value.ToString("N2",CultureInfo.CurrentCulture):"—";
            }
            var ranked=SlicingEconomics.Rank(_pendingSchemes.Where(r=>r.Estimate!=null).Select(r=>r.Estimate));
            var valid=ranked.Select(estimate=>_pendingSchemes.Single(r=>ReferenceEquals(r.Estimate,estimate))).ToList();
            for(int i=0;i<valid.Count;i++)valid[i].Rank=i+1;
            var previous=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            gridCostSchemes.ItemsSource=_pendingSchemes.OrderBy(r=>r.Rank==0?int.MaxValue:r.Rank).ToList();
            gridCostSchemes.SelectedItem=previous??valid.FirstOrDefault()??_pendingSchemes.FirstOrDefault();
            txtEconomicsState.Text=_pendingSchemes.Count==0?"新项目已预填参考单价；请核对项目报价，并设置实际车辆与起重条件。":
                "不同划分 "+_pendingSchemes.Count+" 个；节点及工程量通过 "+_pendingSchemes.Count(r=>r.Quantities!=null)+" 个；可比较 "+valid.Count+" 个。"+
                (valid.Count<2?"可比较方案不足两个，尚不能判断经济性改善。":"通过校验的候选先优选洞口完整，再按估算差异费用排序。")+
                (string.IsNullOrWhiteSpace(_candidateLog)?"":"生成记录见下方明细。");
            if(_autoTransportForRun)txtEconomicsState.Text=TransportRecommendation();
            ShowSelectedCost();
        }
        private string TransportRecommendation()
        {
            if(!_transportRunComplete)return "两种运输模式尚未全部完成，当前结果仅供查看，暂不推荐。";
            var eligible=_pendingSchemes.Where(r=>r.Estimate?.CanRank==true).OrderBy(r=>r.Rank).ToList();
            if(eligible.Count==0)return "暂不能推荐：请补齐运输路线、车辆、吊装或报价条件，再重新评价。";
            var best=eligible[0];var other=eligible.FirstOrDefault(r=>r.TransportMode!=best.TransportMode);
            if(other==null)return "目前仅"+best.TransportMode+"有可比较方案（"+best.Name+"）。另一模式未通过或条件未齐，尚不能判断两种模式谁更经济。";
            string reason=best.OpeningCrossingSeamCount<other.OpeningCrossingSeamCount?"切缝穿过门窗洞口更少，优先保护洞口完整。":best.Estimate.Total==other.Estimate.Total?"洞口情况及比较费用相同，两种模式均可选择。":"洞口中切数量相同，比另一模式最佳方案少 "+(other.Estimate.Total.Value-best.Estimate.Total.Value).ToString("N2")+" 元。";
            return "推荐 "+best.Name+"（"+best.TransportMode+"）："+reason+"按已确认条件与当前报价估算，不是总造价。";
        }
        private void UpdateClearAction()
        {
            btnClear.Visibility=(_applied && !_reviewOnly && _lastPipeline?.LastSchemeData!=null &&
                !string.IsNullOrEmpty(_appliedModelToken)) ? Visibility.Visible : Visibility.Collapsed;
        }
        private void ShowSelectedCost()
        {
            UpdateClearAction();
            var row=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            btnWallWidths.Visibility=row?.WallWidths?.Count>0?Visibility.Visible:Visibility.Collapsed;
            btnApplyScheme.Content=row?.FirstPartitionPreview==true?"应用板体划分":row?.GeometryOnlyApplication==true?"应用几何划分":
                row?.IntegerWorkflow==true?"应用板体划分":"应用所选方案";
            btnApplyScheme.ToolTip=row?.AdaptivePreview==true?"旧放宽试排仅供查阅。请按已确认的约束重新求解。":null;
            ToolTipService.SetShowOnDisabled(btnApplyScheme,row?.AdaptivePreview==true);
            btnApplyScheme.IsEnabled=!_isGenerating&&!_applied&&row!=null&&!_reviewOnly&&(!_economicModeForRun||(row.Estimate!=null&&row.Estimate.CanRank));
            btnExport.IsEnabled=!_isGenerating&&(_pendingSchemes.Count>0||_integerRunReport!=null);
            if(row==null){_selectedTechnicalDetails=_candidateLog;txtCostDetails.Text=_integerRunReport!=null?_candidateLog:"先生成方案，再选择一行查看结果。";return;}
            if(row.IntegerWorkflow)
            {
                bool canStopForPreview=row.FirstPartitionPreview&&_integerSolveCompletion!=null&&!_stopAfterCurrent;
                btnApplyScheme.IsEnabled=(!_isGenerating||canStopForPreview)&&!_applied&&!_reviewOnly&&!row.AdaptivePreview&&(row.Apply!=null||row.ApplyAsync!=null);
                string trialStatus=row.FirstPartitionPreview?"板体划分待工程校核。\n":
                    row.AdaptivePreview?"旧放宽试排仅供查阅。\n"+row.PricingStatus+"\n":"";
                txtCostDetails.Text=row.Name+"\n墙板 "+row.Walls+" 块，楼板 "+row.Slabs+" 块\n"+
                    (row.WallWidths?.Count>0 ? WallWidthRow.Summary(row.WallWidths,row.WallWidthLimit)+"\n" : "")+trialStatus+(row.ReviewSummary??row.Report)+
                    (row.FirstPartitionPreview||row.Amount=="—"?"":"\n"+(row.ComparisonEstimate?"方案估算 ":"实际成本 ")+row.Amount+" 元");
                if(row.GeometryOnlyApplication)
                    txtCostDetails.Text+=_reviewOnly?"\n当前为历史报告。重新生成可应用的划分后可写入模型。":
                        "\n应用后替换选区内的原墙板和楼板，保留洞口。";
                else if(!_reviewOnly&&(row.Apply!=null||row.ApplyAsync!=null))
                    txtCostDetails.Text+="\n应用时写入墙板和楼板。连接空间与费用见计算明细，节点在后续步骤布置。";
                _selectedTechnicalDetails=txtCostDetails.Text+Environment.NewLine+_candidateLog;
                if(row.Report!=row.ReviewSummary&&!string.IsNullOrEmpty(row.Report))_selectedTechnicalDetails+=Environment.NewLine+row.Report;
                if(!string.IsNullOrEmpty(row.LapDetails))_selectedTechnicalDetails+=Environment.NewLine+Environment.NewLine+row.LapDetails;
                return;
            }
            var text=new StringBuilder();text.AppendLine(row.Name+"（成本计算）");
            text.AppendLine("比较费用 = 下列各项之和（不含方案共同费用）。");
            if(row.Estimate==null)text.AppendLine("尚未计算，请先补齐工程量与报价。");
            else
            {
                foreach(var item in row.Estimate.Items)
                {
                    text.AppendLine("\n"+item.Label+"："+item.Quantity.ToString("0.###")+" "+item.Unit+" × "+(item.UnitPrice?.ToString("0.####")??"未报价")+" = "+SafeAmount(item)+" 元");
                    text.AppendLine("数量计算："+item.QuantityBasis);
                    if(item.CalculatedAmount.HasValue)text.AppendLine(item.QuoteBasis);
                    if(!string.IsNullOrWhiteSpace(item.CalculationIssue))text.AppendLine(item.CalculationIssue);
                }
                text.AppendLine("\n合计："+(row.Estimate.Total?.ToString("N2")??"待补齐")+" 元");
            }
            _selectedTechnicalDetails=text.ToString();
            var summary=new StringBuilder();summary.AppendLine(row.Name+(string.IsNullOrEmpty(row.TransportMode)?"":"（"+row.TransportMode+"）")+"：墙板 "+row.Walls+" 块，楼板 "+row.Slabs+" 块。");
            summary.AppendLine("费用："+(row.Estimate?.CanRank==true?row.Amount+" 元（本次比较范围）":"尚未算齐"));
            summary.AppendLine(row.OpeningCrossingSeamCount==0?"门窗洞口：没有切缝穿过洞口。":"门窗洞口：有 "+row.OpeningCrossingSeamCount+" 处被切缝穿过，请重点检查。");
            string issue=!string.IsNullOrWhiteSpace(row.QuantityError)?"工程量计算未完成，请查看详细检查。":row.ResourceEstimate!=null&&!row.ResourceEstimate.Feasible?row.ResourceEstimate.Issue:row.Estimate?.Issues?.FirstOrDefault();
            summary.AppendLine("下一步："+(_reviewOnly?"这是历史记录，可查看，不能直接应用。":!string.IsNullOrWhiteSpace(issue)?issue:btnApplyScheme.IsEnabled?"先对比划分位置，确认后点击“应用所选方案”。":"请等待计算完成，或查看已应用记录。"));
            if(_pendingSchemes.Count<2)summary.AppendLine("目前只有一套不同方案，不能据此判断哪套更经济。");
            else summary.AppendLine("点击“对比划分方案”查看位置差异；灰色相同，彩色为不同构件。");
            txtCostDetails.Text=summary.ToString();
        }
        private async void btnApplyScheme_Click(object sender,RoutedEventArgs e)
        {
            if(_reviewOnly)return;
            var row=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            if(row==null||_applied||row.AdaptivePreview)return;
            if(_isGenerating)
            {
                var solving=_integerSolveCompletion;
                if(solving==null||!row.FirstPartitionPreview||row.Apply==null||_stopAfterCurrent)return;
                _stopAfterCurrent=true;
                btnApplyScheme.IsEnabled=false;
                _generationCancellation.Cancel();
                await solving.Task;
                if(_closeAfterWork||_isGenerating||_reviewOnly||_applied||!_pendingSchemes.Contains(row))return;
            }
            if(row.IntegerWorkflow)
            {
                if(row.Apply==null&&row.ApplyAsync==null)return;
                _stopAfterCurrent=false;
                _generationCancellation=new CancellationTokenSource();
                SetIntegerBusy(true);
                txtState.Text=txtLoadingProgress.Text="正在准备写回选中的划分方案…";
                try
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    _generationCancellation.Token.ThrowIfCancellationRequested();
                    if(row.ApplyAsync!=null)await row.ApplyAsync(_generationCancellation.Token);
                    else await RunIntegerWritebackAsync(row.Apply,_generationCancellation.Token);
                }
                catch(OperationCanceledException){txtState.Text="已停止应用。";}
                catch(Exception error)
                {
                    txtState.Text="整数划分应用失败："+error.Message;
                    if(error.Data["rollback_verified"] is bool verified&&verified)txtState.Text+=" 已回滚并核对原模型。";
                }
                finally
                {
                    _generationCancellation.Dispose();_generationCancellation=null;
                    SetIntegerBusy(false);ShowSelectedCost();
                }
                return;
            }
            RefreshCostComparison();
            if(_economicModeForRun&&(row.Estimate==null||!row.Estimate.CanRank)){txtState.Text="当前候选尚未完成经济评价，请完善参数。";return;}
            var frozen=SlicingEconomicApplication.Freeze(row,_costProfile,_economicModeForRun);
            LoadingOverlay.Visibility=Visibility.Visible;btnApplyScheme.IsEnabled=false;
            ui.RunInMainThread(()=>
            {
                try
                {
                    using(new Transaction("应用构件划分候选"))
                    {
                        bool previous=TransManager.TransClose;
                        try{TransManager.TransClose=true;row.Apply();}finally{TransManager.TransClose=previous;}
                        ui.RedrawAllViews();
                    }
                    _lastPipeline=row.Pipeline;_applied=true;_appliedModelToken=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc));txtState.Text="已应用 "+row.Name+"。";
                    _applicationRecord=frozen;
                    UpdateClearAction();
                    try{SlicingEconomicApplication.Save(doc,frozen);}
                    catch(Exception saveError){txtState.Text+=" 应用记录保存失败："+saveError.Message+"。请立即导出比较记录；暂勿执行节点布置。";}
                    txtDetails.Text=row.Report+(_economicModeForRun?"\n估算差异成本："+row.Amount+" 元；不代表项目总造价。":"");
                    btnApplyScheme.IsEnabled=false;
                }
                catch(Exception ex){txtState.Text="应用失败："+ex.Message;ShowSelectedCost();}
                finally{LoadingOverlay.Visibility=Visibility.Collapsed;CloseWhenIdle();}
            });
        }
        private Task RunIntegerWritebackAsync(Action write,CancellationToken cancel)
        {
            var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ui.RunInMainThread(()=>
            {
                try{cancel.ThrowIfCancellationRequested();write();completed.SetResult(true);}
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){completed.SetCanceled();}
                catch(Exception error){completed.SetException(error);}
            });
            return completed.Task;
        }
        private static string SafeAmount(SlicingCostItem item)
        { try{return item.Amount?.ToString("N2")??"—";}catch(OverflowException){return "数值超出范围";} }
        private void ExportCostComparison()
        {
            if(_isGenerating)return;
            if(_pendingSchemes.Count==0&&_integerRunReport==null)return;
            var dialog=new SaveFileDialog{Filter="方案比较与报价记录 (*.json)|*.json",FileName="构件划分经济性比较.json"};
            if(dialog.ShowDialog(this)!=true)return;
            try
            {
                var record=new{schema="easybim-economic-comparison-v1",generated_at=DateTimeOffset.Now,
                    cost_basis=_integerRunReport?["result"]?["preliminary_review"] is Newtonsoft.Json.Linq.JObject?"按录入项目条件估算的运输和吊装费用":
                        _integerRunReport!=null?"整数划分工程校核报告及实际成本":"墙板和楼板差异成本，非项目总造价；候选内估算比较，非全局最优证明",
                    project_profile=_integerRunReport!=null?_integerProfile:_costProfile,candidates=_pendingSchemes,generation_log=_candidateLog,model_applied=_applied,
                    floor_construction=_floorConstruction,wall_gap_mm=_integerRunReport!=null?_integerProfile.PhaseTwoWallVerticalGapMm:IsExperimentReplay?10:20,
                    wall_junction_gap_mm=_integerRunReport!=null?(double?)null:IsExperimentReplay?ExperimentReplay1.CornerGap:Cmd_06_ModularSlicing.SlicingConfig.CornerGap,
                    slab_offset_mm=_integerRunReport!=null?(decimal?)null:10,integer_calculation_report=_integerRunReport,
                    applied_scheme=_applied?(_integerRunReport!=null?(string)_applicationRecord?["scheme_id"]:_lastPipeline?.LastSchemeData?.SchemeId):null,
                    application_record=_applicationRecord};
                File.WriteAllText(dialog.FileName,_reviewOnly?_importedComparison.ToString(Formatting.Indented):JsonConvert.SerializeObject(record,Formatting.Indented),Encoding.UTF8);
                txtState.Text="已导出方案、工程量、报价、资源条件和校验记录。";
            }catch(Exception ex){txtState.Text="导出失败："+ex.Message;}
        }
    }
}
