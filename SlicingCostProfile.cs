using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public sealed class SlicingQuote
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }
        public decimal? Price { get; set; }
        public string Coverage { get; set; }
        public string Source { get; set; }
        public bool UseBreakdown { get; set; }
        public List<SlicingCostComponent> Components { get; set; } = new List<SlicingCostComponent>();
        public string PricingMode { get { return UseBreakdown?"明细计算":"综合报价"; } }
    }
    public sealed class RankedSlicingConstruction
    {
        public decimal PhaseTwoWallCornerGapMm { get; set; } = 5;
        public decimal PhaseTwoWallVerticalGapMm { get; set; } = 10;
        public decimal PhaseTwoSlabGapMm { get; set; } = 10;
        public decimal WallSlabInstallationGapMm { get; set; } = 5;
        public decimal PhaseTwoSlabWidthEndGapMm { get; set; } = 5;
        public decimal? SlabMaxWidthRatio { get; set; }
    }
    // Percentage inputs for the fixed weight-grid operation only. The older
    // optimizer uses unit fractions and a different objective, so keep them separate.
    public sealed class PartitionPreference
    {
        public decimal CostPercent { get; set; } = 40;
        public decimal TypePercent { get; set; } = 20;
        public decimal SeamPercent { get; set; } = 40;
        public int SchemeCount { get; set; } = 4;
        [System.ComponentModel.DefaultValue(4)]
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling=Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public int WallRemainderLimit { get; set; } = 4;
        internal void ValidateRemainderLimit()
        {
            if (WallRemainderLimit<1 || WallRemainderLimit>4)
                throw new InvalidOperationException("每面连续墙的余尺板上限须为 1 至 4 块。");
        }

        internal decimal[] Percentages => new[]{CostPercent,TypePercent,SeamPercent};
        internal string Label => string.Join(" / ",Percentages.Select(w=>w.ToString("G29")+"%"));
        internal string Summary => $"成本 {CostPercent:G29}% · 板型 {TypePercent:G29}% · 竖缝 {SeamPercent:G29}%";
        internal void Validate()
        {
            if (Percentages.Any(w=>w<0 || w>100) || Percentages.Sum()!=100)
                throw new InvalidOperationException("成本、板型和竖缝权重均应为非负数，合计 100%。");
            ValidateRemainderLimit();
            if (SchemeCount<1 || SchemeCount>4)
                throw new InvalidOperationException("本次保留方案数可选 1 至 4 套。");
        }
        internal bool Matches(Newtonsoft.Json.Linq.JArray values) => values?.Count==3 &&
            Percentages.Select((p,i)=>Math.Abs((decimal)values[i]-p)<=0.00000001m).All(v=>v);
    }

    public sealed class SlicingCostProfile
    {
        public string Schema { get; set; } = "easybim-difference-cost-v1";
        public string Project { get; set; } = "";
        public string QuoteDate { get; set; } = "";
        public bool UseReferencePrices { get; set; }
        [Newtonsoft.Json.JsonProperty(ObjectCreationHandling=Newtonsoft.Json.ObjectCreationHandling.Replace)]
        public List<SlicingQuote> Quotes { get; set; } = new List<SlicingQuote>();
        public SlicingProjectCostInputs ProjectCostTable { get; set; }
        public RankedSlicingConstruction RankedConstruction { get; set; } = new RankedSlicingConstruction();
        [Newtonsoft.Json.JsonProperty(NullValueHandling=Newtonsoft.Json.NullValueHandling.Ignore)]
        public PartitionPreference PartitionTargets { get; set; }
        internal PartitionPreference EffectiveTargets => PartitionTargets ?? new PartitionPreference();
        public string WallTransportOrientation { get; set; } = "平放";
        public decimal? MilpSlabMinimumWidthMm { get; set; }
        public decimal? MilpSlabMaximumWidthMm { get; set; }
        public decimal? DensityTonM3 { get; set; }
        public decimal? RiggingTon { get; set; }
        public decimal? LiftFactor { get; set; }
        public decimal? WorkingRadiusM { get; set; }
        public decimal? WorkingHeightM { get; set; }
        // Phase-two project construction input. Null means not supplied;
        // never substitute zero or the required bearing length.
        public decimal? WallSlabInstallationGapMm { get; set; }
        public decimal? PhaseTwoWallVerticalGapMm { get; set; }
        public decimal? PhaseTwoWallHorizontalGapMm { get; set; }
        public decimal? PhaseTwoSlabGapMm { get; set; }
        public decimal? PhaseTwoCostWeight { get; set; }
        public decimal? PhaseTwoTypeWeight { get; set; }
        public decimal? PhaseTwoSeamWeight { get; set; }
        internal List<string> PhaseTwoGapMissingInputs()
        {
            var result=new List<string>();
            if(!PhaseTwoWallVerticalGapMm.HasValue)result.Add("gv：墙板竖向接缝宽度");
            if(!PhaseTwoSlabGapMm.HasValue)result.Add("gs：楼板拼缝宽度");
            if(!WallSlabInstallationGapMm.HasValue)result.Add("gws：墙板—楼板水平安装预留");
            if(PhaseTwoWallVerticalGapMm<0||PhaseTwoSlabGapMm<0||WallSlabInstallationGapMm<0)
                result.Add("接缝或安装预留存在负值");
            return result;
        }
        public List<string> PhaseTwoMissingInputs()
        {
            var result=PhaseTwoGapMissingInputs();
            var weights=new[]{PhaseTwoCostWeight,PhaseTwoTypeWeight,PhaseTwoSeamWeight};
            if(!weights.All(w=>w.HasValue))result.Add("三目标权重尚未完整填写");
            else if(weights.Any(w=>w<0)||weights.Sum(w=>w.Value)!=1m)result.Add("三个权重必须非负且合计为1");
            return result;
        }
        public List<SlicingTruck> Trucks { get; set; } = new List<SlicingTruck>();
        public List<SlicingCrane> Cranes { get; set; } = new List<SlicingCrane>();
        public SlicingNodeDimensions Nodes { get; set; } = new SlicingNodeDimensions();
        public CompleteProjectConditions Complete {get;set;}=new CompleteProjectConditions();
        public bool UseScheduleCosts { get; set; }
        public decimal? WallPanelsPerProductionDay { get; set; }
        public decimal? SlabPanelsPerProductionDay { get; set; }
        public decimal? InstallationShiftsPerDay { get; set; } = 1;
        public decimal? FactoryDailyCost { get; set; }
        public decimal? SiteDailyCost { get; set; }
        public decimal? FactoryMinimumDays { get; set; } = 0;
        public decimal? SiteMinimumDays { get; set; } = 0;
        public string ScheduleSource { get; set; }
        public SlicingCostProfile()
        {
            Add("wall-work", "墙板基本作业", "块", "每块重复的生产、司索和基本安装作业；不含模具、连接、车辆和起重机费用");
            Add("slab-work", "楼板基本作业", "块", "每块重复的生产、司索和基本安装作业；不含模具、连接、车辆和起重机费用");
            Add("wall-type", "墙板新增类型", "种", "本项目每种完整构造类型的模具及换型综合费，只计一次；不自动共模");
            Add("slab-type", "楼板新增类型", "种", "本项目每种完整构造类型的模具及换型综合费，只计一次；不自动共模");
            Add("wall-joint", "墙板新增拼缝", "m", "新增竖向拼缝填缝、密封材料和施工；不含钢板螺栓连接，不计方案间共同接缝");
            Add("slab-joint", "楼板新增拼缝", "m", "新增楼板拼缝材料和施工；不含连接件，不计方案间共同接缝");
            Add("node-L", "竖缝 L 型连接", "套", "一片 L 型钢板及配套螺栓、安装施工的综合价");
            Add("node-straight", "竖缝直钢板连接", "套", "一片直钢板及配套螺栓、安装施工的综合价");
            Add("node-slab", "楼板平钢板连接", "套", "一片平钢板及配套螺栓、安装施工的综合价，上下片分别计数");
        }
        public SlicingQuote Add(string key, string name, string unit, string coverage)
        {
            var existing = Quotes.Find(q => q.Key == key);
            if (existing != null) { existing.Name=name;existing.Unit=unit;existing.Coverage=coverage;return existing; }
            var row = new SlicingQuote { Key = key, Name = name, Unit = unit, Coverage = coverage };
            if(UseReferencePrices)SlicingReferencePrices.Fill(row);
            Quotes.Add(row); return row;
        }
        public static SlicingCostProfile CreateReferenceProfile()
        {
            var profile=new SlicingCostProfile{WallTransportOrientation="立式架",UseReferencePrices=true,QuoteDate="通用参考估算 v2026-10-04"};
            profile.FillMissingReferencePrices();return profile;
        }
        public void FillMissingReferencePrices()
        {
            UseReferencePrices=true;
            foreach(var quote in Quotes)if(quote!=null&&!quote.Price.HasValue)SlicingReferencePrices.Fill(quote);
        }
        public List<string> ValidateMilpInputs(bool standardTransport,bool specialTransport)
        {
            var errors=new List<string>();
            Action<decimal?,decimal,bool,string> check=(value,min,strict,label)=>{
                if(!value.HasValue||(strict?value.Value<=min:value.Value<min))
                    errors.Add(label+"：请填写"+(strict?"大于":"不小于")+min+"的数值。");
            };
            if(WallTransportOrientation!="平放"&&WallTransportOrientation!="立式架")errors.Add("墙板运输方式无效。");
            check(DensityTonM3,0,true,"运输资源 → 钢筋混凝土综合密度（t/m³）");
            check(MilpSlabMinimumWidthMm,0,true,"运输资源 → 楼板最小分格宽度（mm）");
            check(MilpSlabMaximumWidthMm,0,true,"运输资源 → 楼板最大分格宽度（mm）");
            if(MilpSlabMaximumWidthMm<MilpSlabMinimumWidthMm)errors.Add("楼板最大分格宽度不能小于最小分格宽度。");
            check(RiggingTon,0,false,"吊装资源 → 吊具重量（t）");
            check(LiftFactor,1,false,"吊装资源 → 吊装计算系数");
            check(WorkingRadiusM,0,true,"吊装资源 → 最大工作半径（m）");
            check(WorkingHeightM,0,true,"吊装资源 → 所需吊装高度（m）");
            if(UseScheduleCosts)errors.Add("工期与场地 → 当前 MILP 尚不支持工期联合计费，请关闭该选项。");
            foreach(string key in new[]{"wall-work","slab-work","wall-type","slab-type","wall-joint","slab-joint"}){
                var quote=Quotes?.FirstOrDefault(q=>q!=null&&q.Key==key);
                if(quote==null||quote.UseBreakdown||!quote.Price.HasValue||quote.Price<0)
                    errors.Add("综合报价 → "+(quote?.Name??key)+"：需要非负综合单价，暂不支持明细计价。");
            }
            foreach(string mode in new[]{"常规运输","超宽运输"}){
                if(mode=="常规运输"?!standardTransport:!specialTransport)continue;
                var trucks=(Trucks??new List<SlicingTruck>()).Where(t=>t!=null&&t.TransportMode==mode&&t.RouteStatus=="已确认可用").ToList();
                if(trucks.Count==0)errors.Add("运输资源 → "+mode+"：请添加车辆并核实路线后标记为“已确认可用”。");
                foreach(var t in trucks){
                    string label="运输资源 → "+mode+" / "+(t.Name??"未命名车型")+" → ";
                    check(t.LongMm,0,true,label+"长边（mm）");check(t.ShortMm,0,true,label+"短边（mm）");
                    check(t.ThickMm,0,true,label+"厚度（mm）");check(t.PayloadTon,0,true,label+"净载重（t）");
                    check(t.Slots,0,true,label+"每车块数");check(t.TripPrice,0,false,label+"元/车次");
                    if(WallTransportOrientation=="立式架"){
                        check(t.DeckHeightMm,0,false,label+"车台离地高度（mm）");check(t.RackBaseHeightMm,0,false,label+"架底垫高（mm）");
                        check(t.MaxLoadedHeightMm,0,true,label+"允许装载总高（mm）");check(t.RackFixedWidthMm,0,false,label+"支架固定占宽（mm）");
                        check(t.RackGapMm,0,false,label+"板间净距（mm）");check(t.RackSlots,0,true,label+"每架最大墙板数");
                        if(t.MaxLoadedHeightMm<=t.DeckHeightMm+t.RackBaseHeightMm)errors.Add(label+"装载总高没有为墙板留出高度。");
                        if(t.RackFixedWidthMm>=t.ShortMm)errors.Add(label+"支架占宽必须小于可用车宽。");
                    }
                }
            }
            var cranes=(Cranes??new List<SlicingCrane>()).Where(c=>c!=null).ToList();
            if(cranes.Count==0)errors.Add("吊装资源 → 请添加至少一台实际可用的起重设备。");
            foreach(var c in cranes){
                string label="吊装资源 → "+(c.Name??"未命名设备")+" → ";
                check(c.RadiusM,0,true,label+"半径（m）");check(c.HeightM,0,true,label+"高度（m）");
                check(c.AllowableTon,0,true,label+"允许吊重（t）");check(c.PanelsPerShift,0,true,label+"块/台班");
                check(c.ShiftPrice,0,false,label+"元/台班");check(c.MobilizationPrice,0,false,label+"进退场费用");
            }
            if(cranes.Count>0&&WorkingRadiusM>0&&WorkingHeightM>0&&!cranes.Any(c=>c.RadiusM>=WorkingRadiusM&&c.HeightM>=WorkingHeightM))
                errors.Add("吊装资源 → 没有设备同时满足所需工作半径与吊装高度。");
            return errors;
        }
    }
    public sealed class SlicingTruck
    {
        public string TransportMode { get; set; } = "待指定";
        public string RouteStatus { get; set; } = "待确认";
        public decimal? DeckHeightMm { get; set; }
        public decimal? RackBaseHeightMm { get; set; }
        public decimal? MaxLoadedHeightMm { get; set; }
        public decimal? RackFixedWidthMm { get; set; }
        public decimal? RackGapMm { get; set; }
        public int? RackSlots { get; set; }
        public string RouteBasis { get; set; }
        public string Name { get; set; }
        public decimal? LongMm { get; set; }
        public decimal? ShortMm { get; set; }
        public decimal? ThickMm { get; set; }
        public decimal? PayloadTon { get; set; }
        public int? Slots { get; set; }
        public decimal? TripPrice { get; set; }
        public string Source { get; set; }
    }
    public sealed class SlicingCrane
    {
        public string Name { get; set; }
        public decimal? RadiusM { get; set; }
        public decimal? HeightM { get; set; }
        public decimal? AllowableTon { get; set; }
        public int? PanelsPerShift { get; set; }
        public decimal? ShiftPrice { get; set; }
        public decimal? MobilizationPrice { get; set; }
        public string Source { get; set; }
    }
    public sealed class SlicingNodeDimensions
    {
        public double CornerLeg { get; set; } = 140;
        public double VerticalWidth { get; set; } = 240;
        public double VerticalHeight { get; set; } = 190;
        public double PlateThickness { get; set; } = 6;
        public double BoltDiameter { get; set; } = 20;
        public double GrooveExtension { get; set; } = 20;
        public double GrooveDepth { get; set; } = 20;
        public double SlabWidth { get; set; } = 190;
        public double SlabHeight { get; set; } = 190;
        public double EdgeDistance { get; set; } = 50;
        public int SlabBoltCount { get; set; } = 4;
        public double SlabGap { get; set; } = 20;
        public double CompositeStraightWidth { get; set; } = 190;
        public double CompositeStraightHeight { get; set; } = 200;
        public double CompositeLWidth { get; set; } = 190;
        public double CompositeLeg { get; set; } = 200;
        public double HoleDepth { get; set; } = 150;
        public void Validate()
        {
            foreach (var p in GetType().GetProperties())
            {
                double value = Convert.ToDouble(p.GetValue(this));
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                    throw new InvalidOperationException("节点构造尺寸必须为有限正数：" + p.Name);
            }
            if (SlabBoltCount != 2 && SlabBoltCount != 4) throw new InvalidOperationException("楼板每侧螺栓数只能为 2 或 4。");
            if (EdgeDistance < 50) throw new InvalidOperationException("退边距须至少为 50 mm，与实际楼板节点布置一致。");
            if (EdgeDistance < BoltDiameter / 2 || Math.Min(SlabHeight, Math.Min(CompositeLeg, Math.Min(CompositeLWidth, CompositeStraightWidth))) < EdgeDistance * 2 + BoltDiameter
                || (SlabBoltCount == 4 && SlabWidth < EdgeDistance * 2 + BoltDiameter) || SlabWidth < BoltDiameter)
                throw new InvalidOperationException("节点尺寸不足以容纳当前孔径和退边距。");
        }
    }
    public sealed class SlicingMeasuredQuantity
    {
        public string Key { get; set; }
        public decimal Quantity { get; set; }
        public string Basis { get; set; }
    }
    public sealed class SlicingCargo
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public double PanelLengthMm { get; set; }
        public double PanelHeightMm { get; set; }
        public double LongSideMm { get; set; }
        public double ShortSideMm { get; set; }
        public double ThicknessMm { get; set; }
        public double EnvelopeVolumeM3 { get; set; }
    }
    public sealed class SlicingQuantitySnapshot
    {
        public List<SlicingMeasuredQuantity> Quantities { get; set; } = new List<SlicingMeasuredQuantity>();
        public List<SlicingCargo> Cargo { get; set; } = new List<SlicingCargo>();
        public string NodeReport { get; set; }
        public string NodeConfiguration { get; set; }
        public double MinimumLiftHeightM { get; set; }
        public decimal? WallGrossAreaM2 { get; set; }
        public decimal? SlabGrossAreaM2 { get; set; }
        public void Add(string key, decimal quantity, string basis)
        {
            Quantities.Add(new SlicingMeasuredQuantity { Key = key, Quantity = quantity, Basis = basis });
        }
    }
}
