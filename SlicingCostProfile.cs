using System;
using System.Collections.Generic;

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
    }
    public sealed class SlicingCostProfile
    {
        public string Schema { get; set; } = "easybim-difference-cost-v1";
        public string Project { get; set; } = "";
        public string QuoteDate { get; set; } = "";
        public bool UseReferencePrices { get; set; }
        public List<SlicingQuote> Quotes { get; set; } = new List<SlicingQuote>();
        public decimal? DensityTonM3 { get; set; }
        public decimal? RiggingTon { get; set; }
        public decimal? LiftFactor { get; set; }
        public decimal? WorkingRadiusM { get; set; }
        public decimal? WorkingHeightM { get; set; }
        public List<SlicingTruck> Trucks { get; set; } = new List<SlicingTruck>();
        public List<SlicingCrane> Cranes { get; set; } = new List<SlicingCrane>();
        public SlicingNodeDimensions Nodes { get; set; } = new SlicingNodeDimensions();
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
            var profile=new SlicingCostProfile{UseReferencePrices=true,QuoteDate="通用参考估算 v2026-10-04"};
            profile.FillMissingReferencePrices();return profile;
        }
        public void FillMissingReferencePrices()
        {
            UseReferencePrices=true;
            foreach(var quote in Quotes)if(quote!=null&&!quote.Price.HasValue)SlicingReferencePrices.Fill(quote);
        }
    }
    public sealed class SlicingTruck
    {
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
        public void Add(string key, decimal quantity, string basis)
        {
            Quantities.Add(new SlicingMeasuredQuantity { Key = key, Quantity = quantity, Basis = basis });
        }
    }
}
