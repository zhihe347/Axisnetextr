using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Axisnetextr
{
    public sealed class SlicingCostComponent
    {
        public string Name { get; set; }
        public string Unit { get; set; }
        public string Driver { get; set; } = "计价数量";
        public decimal? Consumption { get; set; }
        public decimal? UnitPrice { get; set; }
        public decimal LossPercent { get; set; }
        public decimal Allocation { get; set; } = 1;
        public bool Credit { get; set; }
        public string Source { get; set; }
    }

    public static class SlicingCostBreakdown
    {
        public static decimal InstallationDays(int shifts,SlicingCostProfile profile)
        {
            if(shifts<0||!(profile.InstallationShiftsPerDay>0)||!(profile.SiteMinimumDays>=0))throw new InvalidOperationException("请填写有效安装台班数、每天安装台班数和非负最低现场计费天数。");
            return Math.Max(Math.Ceiling(shifts/profile.InstallationShiftsPerDay.Value),profile.SiteMinimumDays.Value);
        }
        public static List<SlicingCostItem> ScheduleItems(SlicingQuantitySnapshot snapshot,SlicingCostProfile profile,int shifts)
        {
            var items=new List<SlicingCostItem>();if(!profile.UseScheduleCosts)return items;
            try
            {
                decimal walls=snapshot.Quantities.Where(q=>q.Key=="wall-work").Sum(q=>q.Quantity),slabs=snapshot.Quantities.Where(q=>q.Key=="slab-work").Sum(q=>q.Quantity);
                if(walls<0||slabs<0||!(profile.FactoryDailyCost>=0)||!(profile.SiteDailyCost>=0)||!(profile.FactoryMinimumDays>=0))throw new InvalidOperationException("请填写非负场地日费用、最低生产计费天数及工期计价依据。");
                if(walls>0&&!(profile.WallPanelsPerProductionDay>0)||slabs>0&&!(profile.SlabPanelsPerProductionDay>0))throw new InvalidOperationException("请填写本项目墙板、楼板的每日生产能力；能力须大于0。");
                decimal production=Math.Max(Math.Ceiling((walls>0?walls/profile.WallPanelsPerProductionDay.Value:0)+(slabs>0?slabs/profile.SlabPanelsPerProductionDay.Value:0)),profile.FactoryMinimumDays.Value);
                items.Add(new SlicingCostItem{Key="factory-duration",Label="生产场地及日常费用",Unit="天",Quantity=production,UnitPrice=profile.FactoryDailyCost,QuantityBasis="顺序生产：向上取整(墙板数÷墙板日产能+楼板数÷楼板日产能)，再取最低计费天数；不模拟并行排程",QuoteBasis=profile.ScheduleSource});
                items.Add(new SlicingCostItem{Key="site-duration",Label="安装现场日常费用",Unit="天",Quantity=InstallationDays(shifts,profile),UnitPrice=profile.SiteDailyCost,QuantityBasis="向上取整(所选起重设备台班数÷每天安装台班数)，再取最低计费天数；不重复计起重机租金",QuoteBasis=profile.ScheduleSource});
            }
            catch(Exception ex) when(ex is OverflowException||ex is InvalidOperationException)
            {items.Clear();items.Add(new SlicingCostItem{Key="schedule-pending",Label="工期相关费用",Unit="项",Quantity=1,QuantityBasis="启用了工期费用",QuoteBasis=profile.ScheduleSource,CalculationIssue=ex is OverflowException?"工期参数过大，无法计算。":ex.Message});}
            return items;
        }
        public static readonly string[] Drivers={"计价数量","墙板毛面积","楼板毛面积"};
        public static string Validate(SlicingQuote quote)
        {
            if(quote==null)return "缺少报价项目。";
            if(!quote.UseBreakdown)return null;
            if(quote.Components==null||quote.Components.Count==0)return quote.Name+"：未填写单价组成。";
            foreach(var c in quote.Components)
            {
                if(c==null||string.IsNullOrWhiteSpace(c.Name)||string.IsNullOrWhiteSpace(c.Unit))return quote.Name+"：组成项目名称或单位未填写。";
                if(!Drivers.Contains(c.Driver))return c.Name+"：计量依据无效。";
                if(c.Driver=="墙板毛面积"&&quote.Key!="wall-work"||c.Driver=="楼板毛面积"&&quote.Key!="slab-work")return c.Name+"：面积计量仅用于对应墙板或楼板基本作业，不能用于节点或类型费用。";
                if(!(c.Consumption>=0)||!(c.UnitPrice>=0)||c.LossPercent<0||c.LossPercent>100||c.Allocation<=0)return c.Name+"：请填写非负消耗量和单价、0～100%的损耗及大于0的分摊份数。";
                if(c.Credit&&(quote.Key!="wall-type"&&quote.Key!="slab-type"))return c.Name+"：残值抵减仅用于模具类型费用。";
                if(c.Credit&&c.LossPercent!=0)return c.Name+"：残值抵减不能增加损耗。";
            }
            return null;
        }

        public static SlicingCostItem Build(SlicingQuote quote,SlicingMeasuredQuantity quantity,SlicingQuantitySnapshot snapshot)
        {
            var result=new SlicingCostItem{Key=quantity.Key,Label=quote?.Name??quantity.Key,Unit=quote?.Unit??"",Quantity=quantity.Quantity,
                QuantityBasis=quantity.Basis,UnitPrice=quote?.Price,QuoteBasis=string.IsNullOrWhiteSpace(quote?.Source)?null:quote.Source+"；"+quote.Coverage};
            if(quote==null||!quote.UseBreakdown)return result;
            result.UnitPrice=null;result.QuoteBasis="明细计算";
            var error=Validate(quote);
            if(error!=null){result.CalculationIssue=error;return result;}
            try
            {
                decimal total=0;var lines=new List<string>();
                foreach(var c in quote.Components)
                {
                    decimal? basis=c.Driver=="墙板毛面积"?snapshot.WallGrossAreaM2:c.Driver=="楼板毛面积"?snapshot.SlabGrossAreaM2:quantity.Quantity;
                    if(!basis.HasValue||basis<0||(c.Driver!="计价数量"&&basis==0))throw new InvalidOperationException(c.Name+"：缺少有效面积工程量，请重新生成候选。面积不能用运输包络体积替代。");
                    decimal amount=basis.Value*c.Consumption.Value*(1+c.LossPercent/100)*c.UnitPrice.Value/c.Allocation;
                    total+=c.Credit?-amount:amount;
                    lines.Add(c.Name+"："+basis.Value.ToString("0.####",CultureInfo.CurrentCulture)+"（"+c.Driver+"）× "+c.Consumption+" "+c.Unit+" × "+c.UnitPrice+" 元/"+c.Unit+" × (1+"+c.LossPercent+"%) ÷ "+c.Allocation+" = "+(c.Credit?"−":"")+amount.ToString("0.####")+" 元");
                }
                if(total<0)throw new InvalidOperationException(quote.Name+"：残值抵减超过费用，不能生成负综合单价。");
                if(quantity.Quantity<=0)throw new InvalidOperationException("计价数量必须大于0。");
                result.UnitPrice=total/quantity.Quantity;
                result.CalculatedAmount=total;
                result.QuoteBasis="明细计算（替代综合报价）：\n"+string.Join("\n",lines)+"\n计价范围："+quote.Coverage;
            }
            catch(Exception ex) when(ex is OverflowException||ex is InvalidOperationException)
            {result.CalculationIssue=ex is OverflowException?quote.Name+"：参数过大，无法计算。":ex.Message;}
            return result;
        }
    }
}
