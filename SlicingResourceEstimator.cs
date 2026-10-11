using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public sealed class SlicingResourceResult
    {
        public bool Feasible { get; set; }
        public string Issue { get; set; }
        public string IssueTitle { get; set; } = "资源参数待完善";
        public string Truck { get; set; }
        public string TruckSource { get; set; }
        public int Trips { get; set; }
        public decimal TripPrice { get; set; }
        public string Crane { get; set; }
        public string CraneSource { get; set; }
        public int Shifts { get; set; }
        public decimal ShiftPrice { get; set; }
        public decimal Mobilization { get; set; }
        public decimal MaxPanelTon { get; set; }
    }
    public static class SlicingResourceEstimator
    {
        public static SlicingResourceResult Evaluate(IReadOnlyList<SlicingCargo> cargo, SlicingCostProfile p)
        {
            var result = new SlicingResourceResult();
            if (cargo == null || cargo.Count == 0) { result.Issue = "没有可运输构件。"; return result; }
            if (!(p.DensityTonM3 > 0) || !(p.RiggingTon >= 0) || !(p.LiftFactor >= 1)
                || !(p.WorkingRadiusM > 0) || !(p.WorkingHeightM > 0))
            { result.Issue = "请填写综合密度、吊具重量、吊装系数（≥1）、工作半径与高度。"; return result; }
            if (cargo.Any(c => !Positive(c.EnvelopeVolumeM3) || !Positive(c.LongSideMm) || !Positive(c.ShortSideMm) || !Positive(c.ThicknessMm)))
            { result.Issue = "构件包络尺寸或体积无效。"; return result; }
            if (p.Trucks == null || p.Cranes == null || p.Trucks.Any(t=>t==null) || p.Cranes.Any(c=>c==null))
            { result.Issue="资源库格式无效。"; return result; }
            if (p.Trucks.Any(t=>string.IsNullOrWhiteSpace(t.Name)||string.IsNullOrWhiteSpace(t.Source)||!(t.LongMm>0)||!(t.ShortMm>0)||!(t.ThickMm>0)||!(t.PayloadTon>0)||!(t.Slots>0)||!(t.TripPrice>=0)))
            { result.Issue="车辆库存在未填写完整的尺寸、载重、槽位、报价或依据，请补齐或删除该行。"; return result; }
            if (p.Cranes.Any(c=>string.IsNullOrWhiteSpace(c.Name)||string.IsNullOrWhiteSpace(c.Source)||!(c.RadiusM>0)||!(c.HeightM>0)||!(c.AllowableTon>0)||!(c.PanelsPerShift>0)||!(c.ShiftPrice>=0)||!(c.MobilizationPrice>=0)))
            { result.Issue="起重设备库存在未填写完整的性能、效率、报价或依据，请补齐或删除该行。"; return result; }
            try
            {
                var weights = cargo.Select(c => (decimal)c.EnvelopeVolumeM3 * p.DensityTonM3.Value).OrderByDescending(x => x).ToList();
                result.MaxPanelTon = weights.Max();
                decimal? bestTransport = null;
                foreach (var truck in p.Trucks ?? new List<SlicingTruck>())
                {
                    if (string.IsNullOrWhiteSpace(truck.Name) || string.IsNullOrWhiteSpace(truck.Source) || !(truck.PayloadTon > 0)
                        || !(truck.Slots > 0) || !(truck.TripPrice >= 0) || !(truck.LongMm > 0) || !(truck.ShortMm > 0) || !(truck.ThickMm > 0)) continue;
                    if (cargo.Any(c => (decimal)c.LongSideMm > truck.LongMm || (decimal)c.ShortSideMm > truck.ShortMm || (decimal)c.ThicknessMm > truck.ThickMm)
                        || weights.Any(w => w > truck.PayloadTon)) continue;
                    var bins = new List<Tuple<decimal, int>>();
                    foreach (decimal weight in weights)
                    {
                        int index = bins.FindIndex(b => b.Item2 < truck.Slots && b.Item1 + weight <= truck.PayloadTon);
                        if (index < 0) bins.Add(Tuple.Create(weight, 1));
                        else bins[index] = Tuple.Create(bins[index].Item1 + weight, bins[index].Item2 + 1);
                    }
                    decimal price = bins.Count * truck.TripPrice.Value;
                    if (!bestTransport.HasValue || price < bestTransport.Value)
                    { bestTransport = price; result.Truck = truck.Name; result.TruckSource=truck.Source; result.Trips = bins.Count; result.TripPrice = truck.TripPrice.Value; }
                }
                if (!bestTransport.HasValue)
                {
                    result.IssueTitle=p.Trucks.Count==0?"尚未填写运输车辆":"运输条件不满足";
                    result.Issue=(p.Trucks.Count==0?"尚未添加可用运输车辆。":"没有车辆同时满足尺寸和载重。")
                        +"构件最大长边 "+cargo.Max(c=>c.LongSideMm).ToString("0.#")+" mm、短边 "+cargo.Max(c=>c.ShortSideMm).ToString("0.#")+" mm、厚度 "+cargo.Max(c=>c.ThicknessMm).ToString("0.#")+" mm；最大估算重量 "+result.MaxPanelTon.ToString("0.###")+" t。"
                        +string.Join("；",p.Trucks.Select(t=>t.Name+"：槽位 "+t.LongMm+" × "+t.ShortMm+" × "+t.ThickMm+" mm，净载重 "+t.PayloadTon+" t"))
                        +(p.DensityTonM3>100?"。密度当前为 "+p.DensityTonM3+" t/m³，请核对是否把 kg/m³ 数值填入了 t/m³；2500 kg/m³ 等于 2.5 t/m³。":"");
                    return result;
                }
                decimal? bestCrane = null;
                decimal demand = (result.MaxPanelTon + p.RiggingTon.Value) * p.LiftFactor.Value;
                foreach (var crane in p.Cranes ?? new List<SlicingCrane>())
                {
                    if (string.IsNullOrWhiteSpace(crane.Name) || string.IsNullOrWhiteSpace(crane.Source) || !(crane.AllowableTon >= demand)
                        || !(crane.RadiusM >= p.WorkingRadiusM) || !(crane.HeightM >= p.WorkingHeightM) || !(crane.PanelsPerShift > 0)
                        || !(crane.ShiftPrice >= 0) || !(crane.MobilizationPrice >= 0)) continue;
                    int shifts = (int)Math.Ceiling((decimal)cargo.Count / crane.PanelsPerShift.Value);
                    decimal price = shifts * crane.ShiftPrice.Value + crane.MobilizationPrice.Value;
                    if (!bestCrane.HasValue || price < bestCrane.Value)
                    { bestCrane = price; result.Crane = crane.Name; result.CraneSource=crane.Source; result.Shifts = shifts; result.ShiftPrice = crane.ShiftPrice.Value; result.Mobilization = crane.MobilizationPrice.Value; }
                }
                if (!bestCrane.HasValue)
                {
                    result.IssueTitle=p.Cranes.Count==0?"尚未填写起重设备":"吊装条件不满足";
                    result.Issue="起重设备需在半径 "+p.WorkingRadiusM+" m、高度 "+p.WorkingHeightM+" m 范围内满足计算吊重 "+demand.ToString("0.###")+" t（最大构件 "+result.MaxPanelTon.ToString("0.###")+" t + 吊具 "+p.RiggingTon+" t，再乘系数 "+p.LiftFactor+"）。"
                        +string.Join("；",p.Cranes.Select(c=>c.Name+"：所填能力范围 "+c.RadiusM+" m / "+c.HeightM+" m，允许吊重 "+c.AllowableTon+" t"));
                    return result;
                }
                result.Feasible = true;
                return result;
            }
            catch (OverflowException) { result.Issue = "资源参数或构件尺寸过大，无法计算。"; return result; }
        }
        private static bool Positive(double v) { return v > 0 && !double.IsInfinity(v) && !double.IsNaN(v); }
    }
}
