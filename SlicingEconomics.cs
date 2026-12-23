using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    /// <summary>
    /// Compares scheme-dependent costs only. Quantities and quotes must use the
    /// same scope and unit; no regional prices or production rates are inferred.
    /// </summary>
    public sealed class SlicingCostItem
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Unit { get; set; }
        public decimal Quantity { get; set; }
        public decimal? UnitPrice { get; set; }
        public string QuantityBasis { get; set; }
        public string QuoteBasis { get; set; }
        public string CalculationIssue { get; set; }
        public decimal? CalculatedAmount { get; set; }
        public decimal? Amount { get { return UnitPrice.HasValue ? (CalculatedAmount??Quantity * UnitPrice.Value) : (decimal?)null; } }
    }

    public sealed class SlicingCostEstimate
    {
        public string SchemeId { get; set; }
        public string ScopeId { get; set; }
        public bool GeometryFeasible { get; set; }
        public bool ResourcesFeasible { get; set; }
        public int OpeningCrossingSeamCount { get; set; }
        public List<SlicingCostItem> Items { get; set; } = new List<SlicingCostItem>();
        public List<string> Issues { get; set; } = new List<string>();
        public decimal? Total { get; private set; }
        public bool CanRank { get { return Total.HasValue && Issues.Count == 0; } }

        public void Validate()
        {
            Total = null;
            if(Issues==null)Issues=new List<string>();else Issues.Clear();
            if (string.IsNullOrWhiteSpace(SchemeId)) Issues.Add("缺少方案标识。");
            if (string.IsNullOrWhiteSpace(ScopeId)) Issues.Add("缺少统一计价口径标识。");
            if (!GeometryFeasible) Issues.Add("方案尚未通过划分约束检查。");
            if (!ResourcesFeasible) Issues.Add("方案尚未通过运输与吊装资源检查。");
            if (OpeningCrossingSeamCount<0) Issues.Add("洞口中切数量不能为负。");
            if (Items == null || Items.Count == 0) { Issues.Add("没有可比较的成本明细。"); return; }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in Items)
            {
                if (item == null) { Issues.Add("成本明细为空。"); continue; }
                if(!string.IsNullOrWhiteSpace(item.CalculationIssue))Issues.Add(item.CalculationIssue);
                if(item.CalculatedAmount<0)Issues.Add("明细合计不能为负："+item.Label);
                if (string.IsNullOrWhiteSpace(item.Key) || !keys.Add(item.Key)) Issues.Add("成本项目标识缺失或重复：" + item.Label);
                if (string.IsNullOrWhiteSpace(item.Unit)) Issues.Add("缺少计价单位：" + item.Label);
                if (item.Quantity < 0) Issues.Add("工程量不能为负：" + item.Label);
                if (string.IsNullOrWhiteSpace(item.QuantityBasis)) Issues.Add("缺少工程量统计依据：" + item.Label);
                if (!item.UnitPrice.HasValue) Issues.Add("尚未填写综合单价：" + item.Label);
                else if (item.UnitPrice.Value < 0) Issues.Add("综合单价不能为负：" + item.Label);
            }
            if (Issues.Count == 0)
            {
                try { Total = Items.Sum(item => item.Amount.Value); }
                catch (OverflowException) { Issues.Add("工程量或报价过大，无法计算。"); }
            }
        }
    }

    public static class SlicingEconomics
    {
        internal static SlicingCostEstimate Estimate(SlicingQuantitySnapshot snapshot,SlicingCostProfile profile,
            SlicingResourceResult resources,string schemeId,int openingCrossingSeams=0)
        {
            if(resources.Feasible&&profile.WorkingHeightM<(decimal)snapshot.MinimumLiftHeightM)
            {
                resources.Feasible=false;
                resources.Issue="所填吊装高度低于模型构件的整体高度范围，请核对设备基准与所需高度。";
            }
            var estimate=new SlicingCostEstimate{SchemeId=schemeId,ScopeId=Newtonsoft.Json.JsonConvert.SerializeObject(profile),
                GeometryFeasible=true,ResourcesFeasible=resources.Feasible,OpeningCrossingSeamCount=openingCrossingSeams};
            foreach(var quantity in snapshot.Quantities.Where(x=>x.Quantity>0))
                estimate.Items.Add(SlicingCostBreakdown.Build(profile.Quotes.FirstOrDefault(q=>q.Key==quantity.Key),quantity,snapshot));
            if(resources.Feasible)
            {
                estimate.Items.Add(new SlicingCostItem{Key="transport",Label="运输",Unit="车次",Quantity=resources.Trips,UnitPrice=resources.TripPrice,QuantityBasis="按尺寸、槽位和净载重估算车次",QuoteBasis=resources.TruckSource+" / "+resources.Truck});
                estimate.Items.Add(new SlicingCostItem{Key="crane",Label="起重设备",Unit="台班",Quantity=resources.Shifts,UnitPrice=resources.ShiftPrice,QuantityBasis="构件数除以预计每台班块数并向上取整",QuoteBasis=resources.CraneSource+" / "+resources.Crane});
                estimate.Items.Add(new SlicingCostItem{Key="mobilization",Label="起重设备进退场",Unit="项",Quantity=1,UnitPrice=resources.Mobilization,QuantityBasis="单设备完成本方案",QuoteBasis=resources.CraneSource+" / "+resources.Crane});
            }
            estimate.Items.AddRange(SlicingCostBreakdown.ScheduleItems(snapshot,profile,resources.Shifts));
            estimate.Validate();return estimate;
        }

        public static IReadOnlyList<SlicingCostEstimate> Rank(IEnumerable<SlicingCostEstimate> estimates)
        {
            if (estimates == null) throw new ArgumentNullException(nameof(estimates));
            var rows = estimates.ToList();
            if (rows.Any(row => row == null)) throw new ArgumentException("候选方案不能为空。");
            foreach (var row in rows) row.Validate();
            var eligible = rows.Where(row => row.CanRank).ToList();
            if (eligible.Select(row => row.ScopeId).Distinct(StringComparer.Ordinal).Count() > 1)
                throw new InvalidOperationException("候选方案的计价口径不同，不能直接比较。");
            if (eligible.Select(row => row.SchemeId).Distinct(StringComparer.Ordinal).Count() != eligible.Count)
                throw new InvalidOperationException("候选方案重复，请按最终划分结果去重后比较。");
            // User policy: cutting openings is a last resort, above economic savings.
            return eligible.OrderBy(row => row.OpeningCrossingSeamCount).ThenBy(row => row.Total.Value).ToList();
        }
    }
}
