using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class CompleteProductionTable
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");
        public string Name{get;set;}="";
        public string Category{get;set;}
        public decimal? LengthMm{get;set;}public decimal? WidthMm{get;set;}
        public decimal? LeftMm{get;set;}public decimal? RightMm{get;set;}
        public decimal? FrontMm{get;set;}public decimal? BackMm{get;set;}
        public decimal? SpacingMm{get;set;}
        public string Source{get;set;}="";
    }
    public sealed class CompleteCostItem
    {
        public string Category{get;set;}public string QuantityKey{get;set;}
        public decimal? UnitPrice{get;set;}public string Coverage{get;set;}="";public string Source{get;set;}="";
    }
    public sealed class CompleteCostCoverage
    {
        public string Category{get;set;}public string Disposition{get;set;}
        public string IncludedIn{get;set;}="";public string Source{get;set;}="";
    }
    public sealed class CompleteWorkloadCalibration
    {
        public decimal? A{get;set;}public decimal? B{get;set;}public decimal? C{get;set;}
        public decimal? RmbPerWorkUnit{get;set;}public string Source{get;set;}="";
    }
    public sealed class CompleteWeightScenario
    {
        public string Name{get;set;}="";
        public decimal? CostWeight{get;set;}public decimal? TypeWeight{get;set;}public decimal? SeamWeight{get;set;}
        public string Source{get;set;}="";
    }
    public sealed class CompleteEpsilonPair
    {
        public decimal? TypeRatioLimit{get;set;}public decimal? SeamLimitMm{get;set;}
        public string Source{get;set;}="";
    }
    public sealed class CompleteAuxiliaryEdgeReview
    {
        public string SlabId{get;set;}public string EdgeId{get;set;}public string SourceFingerprint{get;set;}
        public string EdgeFingerprint{get;set;}public string Decision{get;set;}public string Basis{get;set;}
        public string EdgeName{get;set;}public string Coordinates{get;set;}public string WallIds{get;set;}
    }
    public sealed partial class CompleteProjectConditions
    {
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteAuxiliaryEdgeReview> AuxiliaryEdgeReviews{get;set;}=new List<CompleteAuxiliaryEdgeReview>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteProductionTable> ProductionTables{get;set;}=new List<CompleteProductionTable>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteCostItem> CostItems{get;set;}=new List<CompleteCostItem>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteCostCoverage> CostCoverage{get;set;}=new[]{"material","mold","connection","transport","lifting"}.Select(c=>new CompleteCostCoverage{Category=c}).ToList();
        public CompleteWorkloadCalibration Production{get;set;}=new CompleteWorkloadCalibration();
        public CompleteWorkloadCalibration Installation{get;set;}=new CompleteWorkloadCalibration();
        public string DensitySource{get;set;}="";
        public string MassDistributionModel{get;set;}public string MassDistributionSource{get;set;}="";
        public decimal? SteelDensityTonM3{get;set;}public string SteelDensitySource{get;set;}="";
        public string ConnectionAttachmentStage{get;set;}
        public string AttachmentStageSource{get;set;}="";
        public decimal? CostMinRmb{get;set;}public decimal? CostMaxRmb{get;set;}
        public decimal? TypeRatioMin{get;set;}public decimal? TypeRatioMax{get;set;}
        public decimal? SeamMinMm{get;set;}public decimal? SeamMaxMm{get;set;}
        public string NormalizationSource{get;set;}="";
        public decimal? TotalSolveTimeLimitSeconds{get;set;}public int? MaxFeedbackIterations{get;set;}
        public decimal? ConnectionTimeLimitSeconds{get;set;}public decimal? RelativeGapTarget{get;set;}
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteWeightScenario> WeightScenarios{get;set;}=new List<CompleteWeightScenario>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteEpsilonPair> EpsilonPairs{get;set;}=new List<CompleteEpsilonPair>();
        public void ValidateEnteredValues()
        {
            if(AuxiliaryEdgeReviews==null||AuxiliaryEdgeReviews.Any(r=>r==null))throw new InvalidOperationException("辅助支承确认记录无效。");
            if(AuxiliaryEdgeReviews.Any(r=>!string.IsNullOrWhiteSpace(r.Decision)&&r.Decision!="auxiliary"&&r.Decision!="contact_only"))throw new InvalidOperationException("辅助支承确认选项无效。");
            if(TotalSolveTimeLimitSeconds<=0||ConnectionTimeLimitSeconds<=0||MaxFeedbackIterations<=0||RelativeGapTarget<0||RelativeGapTarget>1)throw new InvalidOperationException("求解和连接时限、反馈轮次须为正；目标证明间隙须在0至1之间，留空为不限制轮次/时间并要求精确证明。");
            ValidateLiftingResources();
            ValidateTransportResources();
            if(!string.IsNullOrWhiteSpace(MassDistributionModel)&&MassDistributionModel!="uniform_net_volume")throw new InvalidOperationException("质量分布模型未适配，请保留未指定或使用有依据的净实体均匀模型。");
            if(ProductionTables==null||CostItems==null||CostCoverage==null||Production==null||Installation==null||WeightScenarios==null||EpsilonPairs==null)throw new InvalidOperationException("完整流程参数结构不完整。");
            if(WeightScenarios.Any(s=>s==null)||EpsilonPairs.Any(s=>s==null))throw new InvalidOperationException("目标比较参数行无效。");
            if(WeightScenarios.Where(s=>!string.IsNullOrWhiteSpace(s.Name)).GroupBy(s=>s.Name).Any(g=>g.Count()>1))throw new InvalidOperationException("权重比较方案名称不能重复。");
            foreach(var scenario in WeightScenarios)
            {
                var weights=new[]{scenario.CostWeight,scenario.TypeWeight,scenario.SeamWeight};
                if(weights.Any(v=>v<0)||weights.All(v=>v.HasValue)&&Math.Abs(weights.Sum(v=>v.Value)-1)>0.000000001m)
                    throw new InvalidOperationException("每组比较权重须非负且合计为1；未填写完整的组可保存，运行时需补齐。");
            }
            if(EpsilonPairs.Any(s=>s.TypeRatioLimit<0||s.SeamLimitMm<0))throw new InvalidOperationException("Pareto筛选阈值不能为负。");
            foreach(var table in ProductionTables)
            {
                if(table==null||string.IsNullOrWhiteSpace(table.Id))throw new InvalidOperationException("模台身份缺失。");
                if(table.Category!=null&&table.Category!="wall"&&table.Category!="slab")throw new InvalidOperationException("模台类别无效。");
                if(new[]{table.LengthMm,table.WidthMm}.Any(v=>v.HasValue&&v<=0)||new[]{table.LeftMm,table.RightMm,table.FrontMm,table.BackMm,table.SpacingMm}.Any(v=>v<0))throw new InvalidOperationException("模台尺寸须为正，预留和净距不能为负。");
                if(table.LengthMm.HasValue&&table.LeftMm.HasValue&&table.RightMm.HasValue&&table.LengthMm<=table.LeftMm+table.RightMm
                    ||table.WidthMm.HasValue&&table.FrontMm.HasValue&&table.BackMm.HasValue&&table.WidthMm<=table.FrontMm+table.BackMm)throw new InvalidOperationException("模台四周预留已占满生产区域。");
            }
            if(ProductionTables.GroupBy(t=>t.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("模台身份重复。");
            if(CostItems.Any(c=>c==null||c.UnitPrice<0))throw new InvalidOperationException("成本项目无效或单价为负。");
            var categories=new HashSet<string>(new[]{"material","mold","connection","transport","lifting"});
            if(CostCoverage.Any(c=>c==null||!categories.Contains(c.Category))||CostCoverage.GroupBy(c=>c.Category).Any(g=>g.Count()>1))throw new InvalidOperationException("成本计价声明类别缺失、无效或重复。");
            if(CostItems.Any(c=>c.Category!=null&&!categories.Contains(c.Category)))throw new InvalidOperationException("成本项目类别无效。");
            foreach(var row in CostCoverage)
            {
                if(row.Disposition=="resource_tariffs"&&row.Category!="transport"&&row.Category!="lifting")throw new InvalidOperationException("实际资源报价计费只适用于运输和吊装。");
                var seen=new HashSet<string>();var cursor=row;
                while(cursor!=null&&cursor.Disposition=="included_in_other_item"&&!string.IsNullOrWhiteSpace(cursor.IncludedIn))
                {
                    if(!seen.Add(cursor.Category))throw new InvalidOperationException("成本包含关系存在循环。");
                    if(!categories.Contains(cursor.IncludedIn))throw new InvalidOperationException("费用包含目标必须是核心成本类别。");
                    cursor=CostCoverage.FirstOrDefault(c=>c.Category==cursor.IncludedIn);
                }
            }
            if(SteelDensityTonM3.HasValue&&SteelDensityTonM3<=0)throw new InvalidOperationException("连接钢材密度须为正数。");
            foreach(var model in new[]{Production,Installation})if(new[]{model.A,model.B,model.C,model.RmbPerWorkUnit}.Any(v=>v<0))throw new InvalidOperationException("工作量系数与标定单价不能为负。");
            foreach(var pair in new[]{new[]{CostMinRmb,CostMaxRmb},new[]{TypeRatioMin,TypeRatioMax},new[]{SeamMinMm,SeamMaxMm}})
                if(pair.Any(v=>v<0)||pair.All(v=>v.HasValue)&&pair[1]<pair[0])throw new InvalidOperationException("归一化区间无效。");
        }
    }
    public static partial class CompleteProjectAdapter
    {
        private static JToken Number(decimal? value){return value.HasValue?(JToken)new JValue(value.Value):JValue.CreateNull();}
        private static JObject Calibration(CompleteWorkloadCalibration model)
        {
            if(!new[]{model.A,model.B,model.C}.All(v=>v.HasValue)||string.IsNullOrWhiteSpace(model.Source))return null;
            var result=new JObject{["coefficients"]=new JArray(model.A.Value,model.B.Value,model.C.Value),["source"]=model.Source};
            if(model.RmbPerWorkUnit.HasValue)result["rmb_per_work_unit"]=model.RmbPerWorkUnit.Value;return result;
        }
        internal static JArray ProductionTableInputs(CompleteProjectConditions conditions)
        {
            return new JArray(conditions.ProductionTables.Select(t=>new JObject{
                ["id"]=t.Id,["name"]=t.Name,["category"]=t.Category,["source"]=t.Source,
                ["length_mm"]=Number(t.LengthMm),["width_mm"]=Number(t.WidthMm),["left_mm"]=Number(t.LeftMm),["right_mm"]=Number(t.RightMm),
                ["front_mm"]=Number(t.FrontMm),["back_mm"]=Number(t.BackMm),["spacing_mm"]=Number(t.SpacingMm)}));
        }
        public static JObject Build(SlicingCostProfile profile)
        {
            var conditions=profile.Complete??new CompleteProjectConditions();conditions.ValidateEnteredValues();
            var result=new JObject{["table_types"]=ProductionTableInputs(conditions),
                ["material"]=new JObject{["density_ton_m3"]=Number(profile.DensityTonM3),["density_source"]=conditions.DensitySource,
                    ["mass_distribution_model"]=conditions.MassDistributionModel,["mass_distribution_source"]=conditions.MassDistributionSource}};
            var prices=new JObject();var coverage=new JObject();var costIssues=new JArray();
            for(int i=0;i<conditions.CostItems.Count;i++)
            {
                var item=conditions.CostItems[i];
                bool started=!string.IsNullOrWhiteSpace(item.Category)||!string.IsNullOrWhiteSpace(item.QuantityKey)||item.UnitPrice.HasValue||!string.IsNullOrWhiteSpace(item.Source)||!string.IsNullOrWhiteSpace(item.Coverage);
                var declaration=conditions.CostCoverage.FirstOrDefault(c=>c.Category==item.Category);
                if(!started||(declaration!=null&&!string.IsNullOrWhiteSpace(declaration.Disposition)&&declaration.Disposition!="priced"))continue;
                var absent=new List<string>();
                if(string.IsNullOrWhiteSpace(item.Category))absent.Add("category");
                if(string.IsNullOrWhiteSpace(item.QuantityKey))absent.Add("quantity_key");
                if(!item.UnitPrice.HasValue)absent.Add("unit_price");
                if(string.IsNullOrWhiteSpace(item.Source))absent.Add("source");
                if(string.IsNullOrWhiteSpace(item.Coverage))absent.Add("coverage");
                if(absent.Count>0)costIssues.Add(new JObject{["row_number"]=i+1,["category"]=item.Category,["missing_fields"]=new JArray(absent)});
            }
            foreach(string category in new[]{"material","mold","connection","transport","lifting"})
            {
                var declaration=conditions.CostCoverage.FirstOrDefault(c=>c.Category==category);
                var rows=conditions.CostItems.Where(c=>c.Category==category&&c.UnitPrice.HasValue&&!string.IsNullOrWhiteSpace(c.QuantityKey)&&!string.IsNullOrWhiteSpace(c.Source)&&!string.IsNullOrWhiteSpace(c.Coverage)).ToList();
                if(rows.Count>0&&(declaration==null||declaration.Disposition=="priced"))prices[category]=new JArray(rows.Select(c=>new JObject{["quantity_key"]=c.QuantityKey,["unit_price"]=c.UnitPrice.Value,["currency"]="CNY",["source"]=c.Source,["coverage"]=c.Coverage}));
                if(declaration==null||string.IsNullOrWhiteSpace(declaration.Source))continue;
                string kind=declaration.Disposition;
                if(kind=="priced"&&rows.Count==0)continue;
                if(kind=="included_in_other_item"&&string.IsNullOrWhiteSpace(declaration.IncludedIn))continue;
                if(kind!="priced"&&kind!="explicitly_zero"&&kind!="included_in_other_item"&&kind!="resource_tariffs")continue;
                coverage[category]=new JObject{["disposition"]=kind,["source"]=declaration.Source,["included_in"]=declaration.IncludedIn};
                if(kind=="resource_tariffs")prices[category]=new JObject{["method"]="optimized_resource_cost",["source"]=declaration.Source};
                if(prices[category]==null)prices[category]=new JArray();
            }
            var production=Calibration(conditions.Production);if(production!=null)prices["production"]=production;
            var installation=Calibration(conditions.Installation);if(installation!=null)prices["installation"]=installation;
            result["cost_parameters"]=prices;result["core_accounting_coverage"]=coverage;result["cost_input_issues"]=costIssues;
            var weights=new[]{profile.PhaseTwoCostWeight,profile.PhaseTwoTypeWeight,profile.PhaseTwoSeamWeight};
            if(weights.All(v=>v.HasValue))result["weights"]=new JArray(weights.Select(v=>(JToken)new JValue(v.Value)));
            var ranges=new[]{new[]{conditions.CostMinRmb,conditions.CostMaxRmb},new[]{conditions.TypeRatioMin,conditions.TypeRatioMax},new[]{conditions.SeamMinMm,conditions.SeamMaxMm}};
            if(ranges.All(p=>p.All(v=>v.HasValue)))result["normalization_ranges"]=new JArray(ranges.Select(p=>(JToken)new JArray(p.Select(v=>(JToken)new JValue(v.Value)))));
            result["normalization_source"]=conditions.NormalizationSource;
            result["solver_limits"]=new JObject{["total_time_limit_seconds"]=Number(conditions.TotalSolveTimeLimitSeconds),
                ["max_feedback_iterations"]=conditions.MaxFeedbackIterations.HasValue?(JToken)new JValue(conditions.MaxFeedbackIterations.Value):JValue.CreateNull(),
                ["connection_time_limit_seconds"]=Number(conditions.ConnectionTimeLimitSeconds),["relative_gap_target"]=Number(conditions.RelativeGapTarget)};
            result["weight_scenarios"]=new JArray(conditions.WeightScenarios.Select(s=>new JObject{["name"]=s.Name,
                ["weights"]=new JArray(Number(s.CostWeight),Number(s.TypeWeight),Number(s.SeamWeight)),["source"]=s.Source}));
            result["epsilon_pairs"]=new JArray(conditions.EpsilonPairs.Select(s=>(JToken)new JArray(Number(s.TypeRatioLimit),Number(s.SeamLimitMm))));
            result["epsilon_sources"]=new JArray(conditions.EpsilonPairs.Select(s=>s.Source));
            AddLiftingResources(result,conditions);
            AddTransportResources(result,conditions);
            return result;
        }
    }
}
