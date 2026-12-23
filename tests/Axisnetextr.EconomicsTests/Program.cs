using System;
using System.Linq;
using Axisnetextr;

static class Program
{
    static SlicingCostEstimate Sample(string id, decimal quantity, decimal? price)
    {
        var estimate = new SlicingCostEstimate { SchemeId = id, ScopeId = "test-scope", GeometryFeasible = true, ResourcesFeasible = true };
        estimate.Items.Add(new SlicingCostItem { Key = "panel", Label = "构件作业", Unit = "块", Quantity = quantity,
            UnitPrice = price, QuantityBasis = "测试工程量", QuoteBasis = "测试报价" });
        return estimate;
    }
    static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void Main()
    {
        var incomplete = Sample("missing", 10, null);
        var unsafeScheme = Sample("unsafe", 1, 1); unsafeScheme.GeometryFeasible = false;
        var noCrane = Sample("no-crane", 1, 1); noCrane.ResourcesFeasible = false;
        var cheaper = Sample("cheaper", 3, 50);
        var expensive = Sample("expensive", 2, 100);
        var ranked = SlicingEconomics.Rank(new[] { incomplete, unsafeScheme, expensive, noCrane, cheaper });
        Assert(ranked.Count == 2 && ranked[0] == cheaper && cheaper.Total == 150, "排名或可行性过滤失败");
        Assert(!incomplete.Total.HasValue && incomplete.Issues.Any(), "空报价不能当作零费用");
        expensive.ScopeId = "other-scope";
        bool rejected = false;
        try { SlicingEconomics.Rank(new[] { cheaper, expensive }); } catch (InvalidOperationException) { rejected = true; }
        Assert(rejected, "不同口径不能比较");
        var negative = Sample("negative", 1, -1); negative.Validate();
        Assert(!negative.CanRank, "负报价应被拒绝");
        var explicitZero = Sample("zero", 1, 0); explicitZero.Validate();
        explicitZero.Items[0].QuoteBasis=null;explicitZero.Validate();
        Assert(explicitZero.CanRank,"报价文字来源不是必填项");
        Assert(explicitZero.CanRank && explicitZero.Total == 0, "明确报价为零应与缺失区分");
        var overflow = Sample("overflow", decimal.MaxValue, 2); overflow.Validate();
        Assert(!overflow.CanRank && overflow.Issues.Any(), "溢出应报告而不能参与排名");
        var profile = new SlicingCostProfile { DensityTonM3=2.5m,RiggingTon=0.1m,LiftFactor=1.1m,WorkingRadiusM=10,WorkingHeightM=20 };
        profile.Trucks.Add(new SlicingTruck { Name="test-truck",LongMm=6000,ShortMm=3000,ThickMm=300,PayloadTon=8,Slots=3,TripPrice=500,Source="test" });
        profile.Cranes.Add(new SlicingCrane { Name="small",RadiusM=10,HeightM=20,AllowableTon=3,PanelsPerShift=4,ShiftPrice=1000,MobilizationPrice=200,Source="test" });
        profile.Cranes.Add(new SlicingCrane { Name="large",RadiusM=10,HeightM=20,AllowableTon=10,PanelsPerShift=5,ShiftPrice=1500,MobilizationPrice=300,Source="test" });
        var cargo=Enumerable.Range(0,5).Select(i=>new SlicingCargo{LongSideMm=3000,ShortSideMm=2000,ThicknessMm=200,EnvelopeVolumeM3=1}).ToList();
        var resources=SlicingResourceEstimator.Evaluate(cargo,profile);
        Assert(resources.Feasible&&resources.Trips==2&&resources.Crane=="large"&&resources.Shifts==1,"应比较总台班费用而非单台班价格");
        Assert(!SlicingResourceEstimator.Evaluate(cargo,profile,"常规运输").Feasible,"旧车辆缺少模式和路线确认不得自动推荐");
        profile.Trucks[0].TransportMode="常规运输";profile.Trucks[0].RouteStatus="已确认可用";
        Assert(SlicingResourceEstimator.Evaluate(cargo,profile,"常规运输").Feasible,"路线文字依据不应阻止比较");
        profile.Trucks[0].RouteBasis="本项目车辆支架和路线限界已核对";
        Assert(SlicingResourceEstimator.Evaluate(cargo,profile,"常规运输").Feasible,"已确认且能力满足的常规车辆可用");
        Assert(!SlicingResourceEstimator.Evaluate(cargo,profile,"超宽运输").Feasible,"超宽方案不得借用常规车辆");
        var special=new SlicingTruck{Name="special",TransportMode="超宽运输",RouteStatus="已确认可用",RouteBasis="test route",LongMm=6000,ShortMm=4200,ThickMm=300,PayloadTon=8,Slots=3,TripPrice=900,Source="含专项运输费用"};
        profile.Trucks.Add(special);
        Assert(SlicingResourceEstimator.Evaluate(cargo,profile,"超宽运输").TripPrice==900,"超宽使用独立报价");
        special.RouteStatus="不可用";
        Assert(!SlicingResourceEstimator.Evaluate(cargo,profile,"超宽运输").Feasible,"不可用路线不能推荐");
        profile.Trucks.Remove(special);
        Console.WriteLine("PASS: mode isolation, old profiles unconfirmed, route evidence required, separate transport pricing and unavailable route gate");
        cargo[0].EnvelopeVolumeM3=2;
        resources=SlicingResourceEstimator.Evaluate(cargo,profile);
        Assert(resources.Feasible&&resources.Crane=="large","吊重必须包含吊具和系数");
        cargo[0].LongSideMm=7000;
        Assert(!SlicingResourceEstimator.Evaluate(cargo,profile).Feasible,"超出可装尺寸应拒绝");
        cargo[0].LongSideMm=3000;profile.Cranes[1].RadiusM=9;
        Assert(!SlicingResourceEstimator.Evaluate(cargo,profile).Feasible,"工作半径不满足不能选用");
        profile.DensityTonM3=null;
        Assert(!SlicingResourceEstimator.Evaluate(cargo,profile).Feasible,"不得默填密度");
        var profileRoundTrip = new SlicingCostProfile();
        Assert(profileRoundTrip.Quotes.All(q=>!q.Price.HasValue)&&profileRoundTrip.Trucks.Count==0,"不得预填价格或虚构设备");
        Console.WriteLine("PASS: ranking, missing quotes, feasibility gates, scope isolation, negative/zero prices, overflow");
        Console.WriteLine("PASS: resource capacity, truck packing, crane total price, work radius, missing inputs");
        TestBreakdown();
    }
    static void TestBreakdown()
    {
        var quote=new SlicingQuote{Key="wall-work",Name="墙板作业",Unit="块",Price=999,Source="旧综合价",UseBreakdown=true};
        quote.Components.Add(new SlicingCostComponent{Name="人工",Unit="工时",Consumption=1.5m,UnitPrice=40,Source="测试工时"});
        quote.Components.Add(new SlicingCostComponent{Name="面积工序",Unit="工时",Driver="墙板毛面积",Consumption=0.1m,UnitPrice=50,Source="测试效率"});
        var measured=new SlicingMeasuredQuantity{Key="wall-work",Quantity=3,Basis="测试实际数量"};
        var snapshot=new SlicingQuantitySnapshot{WallGrossAreaM2=20};
        var item=SlicingCostBreakdown.Build(quote,measured,snapshot);
        Assert(item.Amount==280&&item.CalculatedAmount==280,"拆分金额应为3×1.5×40+20×0.1×50，不叠加旧报价且不因单价除法丢失精度");
        snapshot.WallGrossAreaM2=30;
        Assert(SlicingCostBreakdown.Build(quote,measured,snapshot).Amount==330,"同块数不同面积应改变作业费用");
        snapshot.WallGrossAreaM2=null;
        Assert(!SlicingCostBreakdown.Build(quote,measured,snapshot).UnitPrice.HasValue,"旧候选缺少面积不能默当0");
        snapshot.WallGrossAreaM2=0;
        Assert(!SlicingCostBreakdown.Build(quote,measured,snapshot).UnitPrice.HasValue,"零面积不能为正数量构件生成免费面积作业");
        quote.UseBreakdown=false;
        Assert(SlicingCostBreakdown.Build(quote,measured,snapshot).Amount==2997,"关闭拆分应恢复原综合报价");
        quote.UseBreakdown=true;quote.Components[0].UnitPrice=null;
        item=SlicingCostBreakdown.Build(quote,measured,snapshot);
        Assert(!item.UnitPrice.HasValue&&item.CalculationIssue!=null,"拆分缺价不能回退到旧综合价");
        var estimate=Sample("breakdown",1,1);estimate.Items.Clear();estimate.Items.Add(item);estimate.Validate();
        Assert(!estimate.CanRank&&estimate.Issues.Any(s=>s.Contains("人工")),"缺项必须阻止比较并定位项目");
        var mould=new SlicingQuote{Key="wall-type",Name="模具",Unit="种",UseBreakdown=true};
        mould.Components.Add(new SlicingCostComponent{Name="购置",Unit="套",Consumption=2,UnitPrice=1000,Allocation=2,Source="两套、两个项目均摊"});
        mould.Components.Add(new SlicingCostComponent{Name="残值",Unit="套",Consumption=2,UnitPrice=200,Allocation=2,Credit=true,Source="同一分摊范围"});
        var types=new SlicingMeasuredQuantity{Key="wall-type",Quantity=3,Basis="类型数"};
        Assert(SlicingCostBreakdown.Build(mould,types,snapshot).Amount==2400,"模具购置及残值应按相同分摊范围抵减");
        mould.Components[1].UnitPrice=2000;
        Assert(!SlicingCostBreakdown.Build(mould,types,snapshot).UnitPrice.HasValue,"过量残值抵减应阻止计价");
        mould.Components[1].UnitPrice=200;mould.Components[0].Allocation=0;
        Assert(SlicingCostBreakdown.Validate(mould)!=null,"分摊零分母必须拒绝");
        mould.Components[0].Allocation=1;mould.Components[0].Consumption=decimal.MaxValue;
        Assert(SlicingCostBreakdown.Build(mould,types,snapshot).CalculationIssue!=null,"明细溢出不能崩溃");
        var p=new SlicingCostProfile{UseScheduleCosts=true,WallPanelsPerProductionDay=4,SlabPanelsPerProductionDay=3,FactoryDailyCost=100,SiteDailyCost=200,InstallationShiftsPerDay=2,FactoryMinimumDays=0,SiteMinimumDays=2,ScheduleSource="测试产能和场租"};
        snapshot.Add("wall-work",9,"测试");snapshot.Add("slab-work",3,"测试");
        var schedule=SlicingCostBreakdown.ScheduleItems(snapshot,p,3);
        p.ScheduleSource=null;
        Assert(SlicingCostBreakdown.ScheduleItems(snapshot,p,3).All(i=>i.CalculationIssue==null),"工期文字依据不是必填项");
        Assert(schedule[0].Quantity==4&&schedule[0].Amount==400&&schedule[1].Quantity==2&&schedule[1].Amount==400,"生产顺序天数与安装天数应独立计算且考虑最低租期");
        p.FactoryDailyCost=null;
        Assert(SlicingCostBreakdown.ScheduleItems(snapshot,p,3).Single().CalculationIssue!=null,"工期费缺价不能计0");
        p.UseScheduleCosts=false;Assert(SlicingCostBreakdown.ScheduleItems(snapshot,p,3).Count==0,"关闭工期费用不增加项目");
        p.DensityTonM3=2.5m;p.RiggingTon=.1m;p.LiftFactor=1.1m;p.WorkingRadiusM=10;p.WorkingHeightM=20;
        p.Trucks.Add(new SlicingTruck{Name="运输",LongMm=6000,ShortMm=3000,ThickMm=300,PayloadTon=30,Slots=10,TripPrice=100,Source="测试"});
        p.Cranes.Add(new SlicingCrane{Name="慢",RadiusM=10,HeightM=20,AllowableTon=10,PanelsPerShift=2,ShiftPrice=100,MobilizationPrice=0,Source="测试"});
        p.Cranes.Add(new SlicingCrane{Name="快",RadiusM=10,HeightM=20,AllowableTon=10,PanelsPerShift=10,ShiftPrice=600,MobilizationPrice=0,Source="测试"});
        var cargo=Enumerable.Range(0,10).Select(i=>new SlicingCargo{LongSideMm=3000,ShortSideMm=2000,ThicknessMm=200,EnvelopeVolumeM3=1}).ToList();
        Assert(SlicingResourceEstimator.Evaluate(cargo,p).Crane=="慢","仅设备费应选500元设备");
        p.UseScheduleCosts=true;p.InstallationShiftsPerDay=1;p.SiteMinimumDays=0;p.SiteDailyCost=100;
        Assert(SlicingResourceEstimator.Evaluate(cargo,p).Crane=="快","工期费用应使600+100优于500+500");
        foreach(var t in p.Trucks)t.Source=null;foreach(var c in p.Cranes)c.Source=null;
        Assert(SlicingResourceEstimator.Evaluate(cargo,p).Feasible,"设备和车辆文字依据不是必填项");
        Console.WriteLine("PASS: breakdown replacement, area drivers, missing data, exact totals, mould allocation and residuals, overflow, schedule costs and coupled crane choice");
    }
}
