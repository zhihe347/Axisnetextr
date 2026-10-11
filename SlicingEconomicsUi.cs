using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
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
        public string Name { get; set; }
        public int Rank { get; set; }
        public string DisplayRank { get { return Rank>0?Rank.ToString():"—"; } }
        public string SchemeId { get; set; }
        public int Walls { get; set; }
        public int Slabs { get; set; }
        public int OpeningCrossingSeamCount { get; set; }
        public string Amount { get; set; } = "待填写参数";
        public string Resources { get; set; } = "";
        public string State { get; set; } = "待评价";
        [JsonIgnore] public Cmd_06_ModularSlicing.ModularSlicingPipeline Pipeline { get; set; }
        [JsonIgnore] public Action Apply { get; set; }
        public string Report { get; set; }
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
        private string _candidateLog = "";
        private bool _applied;
        private Newtonsoft.Json.Linq.JObject _applicationRecord;

        private void InitEconomics()
        {
            gridCostSchemes.SelectionChanged += (s,e)=>ShowSelectedCost();
            Closing += (s,e)=>{if(_isGenerating||LoadingOverlay.Visibility==Visibility.Visible)e.Cancel=true;};
            foreach(var box in new[]{txtVerticalGap,txtSlabGap,txtLapWidth,txtLapDepth,txtParapetHeight})
                box.TextChanged += (s,e)=>InvalidateCandidates();
            cmbAlgorithmMode.SelectionChanged += (s,e)=>InvalidateCandidates();
            cmbTransportMode.SelectionChanged += (s,e)=>InvalidateCandidates();
            chkDirectExistingModel.Click += (s,e)=>InvalidateCandidates();
            chkEconomic.Click += (s,e)=>InvalidateCandidates();
        }
        private void InvalidateCandidates()
        {
            if(_pendingSchemes.Count==0)return;
            _pendingSchemes.Clear();gridCostSchemes.ItemsSource=null;btnApplyScheme.IsEnabled=false;btnExport.IsEnabled=false;
            txtEconomicsState.Text="划分条件已变化，请重新生成候选。";
        }
        private void btnCostSettings_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating){txtState.Text="正在生成候选，可先查看已完成方案；本批完成后可修改报价。";return;}
            var window=new SlicingCostSettingsWindow(_costProfile){Owner=this};
            if(window.ShowDialog()!=true)return;
            bool nodesChanged=JsonConvert.SerializeObject(_costProfile.Nodes)!=JsonConvert.SerializeObject(window.Profile.Nodes);
            _costProfile=window.Profile;
            if(nodesChanged)InvalidateCandidates();else RefreshCostComparison();
        }
        private void RefreshCostComparison()
        {
            foreach(var row in _pendingSchemes)
            {
                row.Rank=0;row.Estimate=null;row.ResourceEstimate=null;row.Amount="待填写参数";row.Resources="";
                if(!_economicModeForRun){row.State="原方法方案 · 未做经济比较";continue;}
                if(row.Quantities==null){row.Amount="无法计算";row.State="节点或工程量预计算失败";continue;}
                var estimate=new SlicingCostEstimate{SchemeId=row.SchemeId,ScopeId=JsonConvert.SerializeObject(_costProfile),GeometryFeasible=true};
                estimate.OpeningCrossingSeamCount=row.OpeningCrossingSeamCount;
                foreach(var quantity in row.Quantities.Quantities.Where(x=>x.Quantity>0))
                {
                    var quote=_costProfile.Quotes.FirstOrDefault(x=>x.Key==quantity.Key);
                    estimate.Items.Add(new SlicingCostItem{Key=quantity.Key,Label=quote?.Name??quantity.Key,Unit=quote?.Unit??"",
                        Quantity=quantity.Quantity,UnitPrice=quote?.Price,QuantityBasis=quantity.Basis,
                        QuoteBasis=string.IsNullOrWhiteSpace(quote?.Source)?null:quote.Source+"；"+quote.Coverage});
                }
                var resources=SlicingResourceEstimator.Evaluate(row.Quantities.Cargo,_costProfile);
                if(resources.Feasible&&_costProfile.WorkingHeightM<(decimal)row.Quantities.MinimumLiftHeightM)
                {resources.Feasible=false;resources.Issue="填写的吊装高度低于模型构件顶部相对最低构件底部的高度，请核对起重机基准与项目高度。";}
                row.ResourceEstimate=resources;estimate.ResourcesFeasible=resources.Feasible;
                if(resources.Feasible)
                {
                    estimate.Items.Add(new SlicingCostItem{Key="transport",Label="运输",Unit="车次",Quantity=resources.Trips,UnitPrice=resources.TripPrice,QuantityBasis="逐块尺寸与载重约束装载；单车型槽位装载估算",QuoteBasis=resources.TruckSource+"；"+resources.Truck});
                    estimate.Items.Add(new SlicingCostItem{Key="crane",Label="起重设备",Unit="台班",Quantity=resources.Shifts,UnitPrice=resources.ShiftPrice,QuantityBasis="总构件数÷项目预计块/台班，向上取整",QuoteBasis=resources.CraneSource+"；"+resources.Crane});
                    estimate.Items.Add(new SlicingCostItem{Key="mobilization",Label="起重设备进退场",Unit="项",Quantity=1,UnitPrice=resources.Mobilization,QuantityBasis="单设备完成本方案",QuoteBasis=resources.CraneSource+"；"+resources.Crane});
                    row.Resources=resources.Truck+" / "+resources.Trips+" 车；"+resources.Crane+" / "+resources.Shifts+" 台班";
                }
                estimate.Validate();row.Estimate=estimate;
                bool reference=estimate.Items.Any(i=>(i.QuoteBasis??"").StartsWith(SlicingReferencePrices.Prefix,StringComparison.Ordinal));
                row.State=estimate.CanRank?(reference?"参考估算 · 可比较":"可比较"):(resources.Feasible?"报价未完整":resources.IssueTitle);
                if(estimate.CanRank&&row.OpeningCrossingSeamCount>0)row.State+=" · 洞口中切 "+row.OpeningCrossingSeamCount+" 处";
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
            ShowSelectedCost();
        }
        private void ShowSelectedCost()
        {
            var row=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            btnApplyScheme.IsEnabled=!_isGenerating&&!_applied&&row!=null&&(!_economicModeForRun||(row.Estimate!=null&&row.Estimate.CanRank));
            btnExport.IsEnabled=!_isGenerating&&_pendingSchemes.Count>0;
            if(row==null){txtCostDetails.Text="选择候选查看工程量、费用及未完成项。\n"+_candidateLog;return;}
            var text=new StringBuilder();text.AppendLine(row.Name+" · "+row.SchemeId);
            if(_applicationRecord!=null)text.AppendLine("此处按当前报价显示；应用时的工程量、报价和金额已单独保存，随比较记录一并导出。");
            if(!string.IsNullOrWhiteSpace(row.QuantityError))text.AppendLine(row.QuantityError);
            if(row.ResourceEstimate!=null&&!row.ResourceEstimate.Feasible)
                text.AppendLine("暂不能比较或应用："+row.ResourceEstimate.Issue+"\n请在“项目成本与施工条件”核对；修改报价和资源后可直接重新评价，无需再次推理。\n");
            if(row.Estimate!=null)
            {
                if(row.Estimate.Items.Any(i=>(i.QuoteBasis??"").StartsWith(SlicingReferencePrices.Prefix,StringComparison.Ordinal)))
                    text.AppendLine("本方案含通用参考估算单价；排序仅供当前假设下比较，实际报价变化后请重新评价。\n");
                if(!row.Estimate.CanRank)text.AppendLine("待完善项目（请一并核对）：\n"+string.Join("\n",row.Estimate.Issues)+"\n");
                if(!string.IsNullOrWhiteSpace(row.Resources))text.AppendLine("资源选择："+row.Resources);
                text.AppendLine("估算差异成本（不含方案间共同费用）："+row.Amount+" 元");
                foreach(var item in row.Estimate.Items)
                    text.AppendLine(item.Label+"："+item.Quantity.ToString("0.###")+" "+item.Unit+" × "+(item.UnitPrice?.ToString("0.##")??"未报价")+" = "+SafeAmount(item)+" 元");
            }
            if(row.Quantities!=null)
            {text.AppendLine("\n统计依据：");foreach(var q in row.Quantities.Quantities)text.AppendLine(q.Key+"："+q.Quantity.ToString("0.###")+"；"+q.Basis);text.AppendLine("\n节点预计算：\n"+row.Quantities.NodeReport);}
            text.AppendLine("\n划分校验：\n"+row.Report);text.AppendLine("\n候选生成记录：\n"+_candidateLog);txtCostDetails.Text=text.ToString();
        }
        private void btnApplyScheme_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating)return;
            var row=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            if(row==null||_applied)return;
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
                    _lastPipeline=row.Pipeline;_applied=true;txtState.Text="已应用 "+row.Name+"。";
                    _applicationRecord=frozen;
                    try{SlicingEconomicApplication.Save(doc,frozen);}
                    catch(Exception saveError){txtState.Text+=" 应用记录保存失败："+saveError.Message+"。请立即导出比较记录；暂勿执行节点布置。";}
                    txtDetails.Text=row.Report+(_economicModeForRun?"\n估算差异成本："+row.Amount+" 元；不代表项目总造价。":"");
                    btnApplyScheme.IsEnabled=false;
                }
                catch(Exception ex){txtState.Text="应用失败："+ex.Message;ShowSelectedCost();}
                finally{LoadingOverlay.Visibility=Visibility.Collapsed;}
            });
        }
        private static string SafeAmount(SlicingCostItem item)
        { try{return item.Amount?.ToString("N2")??"—";}catch(OverflowException){return "数值超出范围";} }
        private void ExportCostComparison()
        {
            if(_isGenerating)return;
            if(_pendingSchemes.Count==0)return;
            var dialog=new SaveFileDialog{Filter="方案比较与报价记录 (*.json)|*.json",FileName="构件划分经济性比较.json"};
            if(dialog.ShowDialog(this)!=true)return;
            try
            {
                var record=new{schema="easybim-economic-comparison-v1",generated_at=DateTimeOffset.Now,
                    cost_basis="墙板和楼板差异成本，非项目总造价；候选内估算比较，非全局最优证明",
                    project_profile=_costProfile,candidates=_pendingSchemes,generation_log=_candidateLog,model_applied=_applied,
                    floor_construction=_floorConstruction,wall_gap_mm=20,slab_offset_mm=10,
                    applied_scheme=_applied?_lastPipeline?.LastSchemeData?.SchemeId:null,
                    application_record=_applicationRecord};
                File.WriteAllText(dialog.FileName,JsonConvert.SerializeObject(record,Formatting.Indented),Encoding.UTF8);
                txtState.Text="已导出方案、工程量、报价、资源条件和校验记录。";
            }catch(Exception ex){txtState.Text="导出失败："+ex.Message;}
        }
    }
}
