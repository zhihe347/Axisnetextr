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
    }
}
