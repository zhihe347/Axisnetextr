using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class SlicingResourceResult
    {
        public bool Feasible { get; set; }
        public bool OutsideConfiguredLimits { get; internal set; }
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
        public static SlicingResourceResult Evaluate(IReadOnlyList<SlicingCargo> cargo, SlicingCostProfile p, string transportMode = null, JObject milpReceipt = null)
            =>Evaluate(cargo,p,transportMode,milpReceipt,true,true,p.UseScheduleCosts);

        internal static SlicingResourceResult EvaluateForCostTable(IReadOnlyList<SlicingCargo> cargo,SlicingCostProfile profile,string mode)
            =>Evaluate(cargo,profile,mode,null,profile.ProjectCostTable.UsesTripTransport,false,false);

        internal static bool ConfirmedComparisonTruck(SlicingTruck truck)
            =>truck!=null&&truck.RouteStatus=="已确认可用"&&(truck.TransportMode=="常规运输"||truck.TransportMode=="超宽运输");

        internal static JObject TransportCostFloorInputs(SlicingCostProfile profile)
        {
            var trucks=(profile.Trucks??new List<SlicingTruck>()).Where(ConfirmedComparisonTruck).ToList();
            bool standing=profile.WallTransportOrientation=="立式架";
            if(!(profile.DensityTonM3>0)||trucks.Count==0||trucks.Any(t=>!(t.TripPrice>=0)||!(t.Slots>0)||
                !(t.PayloadTon>0)||!(t.LongMm>0)||!(t.ShortMm>0)||!(t.ThickMm>0)||standing&&
                (!(t.RackSlots>0)||!(UprightHeightLimitMm(t)>0)||!(t.RackFixedWidthMm>=0)||!(t.RackFixedWidthMm<t.ShortMm))))return null;
            return new JObject{["density_ton_per_m3"]=profile.DensityTonM3,["wall_upright"]=standing,
                ["trucks"]=new JArray(trucks.Select(t=>new JObject{
                    ["name"]=t.Name,["price_rmb"]=t.TripPrice,["payload_ton"]=t.PayloadTon.Value+.00001m,
                    ["flat_slots"]=t.Slots,["wall_slots"]=standing?t.RackSlots:t.Slots,
                    ["flat_limits_mm"]=new JArray(t.LongMm,t.ShortMm,t.ThickMm),
                    ["wall_limits_mm"]=standing?new JArray(t.LongMm,UprightHeightLimitMm(t),t.ShortMm-t.RackFixedWidthMm):
                        new JArray(t.LongMm,t.ShortMm,t.ThickMm)
                }))};
        }

        private static SlicingResourceResult Evaluate(IReadOnlyList<SlicingCargo> cargo,SlicingCostProfile p,string transportMode,JObject milpReceipt,
            bool truckTariff,bool craneTariff,bool scheduleCosts)
        {
            var result = new SlicingResourceResult();
            var trucks=p.Trucks;
            if(transportMode!=null)
            {
                if(transportMode!="常规运输"&&transportMode!="超宽运输") {result.Issue="运输模式无效，请重新生成方案。";return result;}
                trucks=(p.Trucks??new List<SlicingTruck>()).Where(t=>t!=null&&t.TransportMode==transportMode&&t.RouteStatus=="已确认可用").ToList();
                if(trucks.Count==0){result.IssueTitle=transportMode+"待确认";result.Issue="请在运输资源中添加"+transportMode+"车辆，确认本项目路线可用；不可用或待确认车辆不参与推荐。";return result;}
            }
            if (cargo == null || cargo.Count == 0) { result.Issue = "没有可运输构件。"; return result; }
            if (!(p.DensityTonM3 > 0) || !(p.RiggingTon >= 0) || !(p.LiftFactor >= 1)
                || !(p.WorkingRadiusM > 0) || !(p.WorkingHeightM > 0))
            { result.Issue = "请填写综合密度、吊具重量、吊装系数（≥1）、工作半径与高度。"; return result; }
            if (cargo.Any(c => !Positive(c.EnvelopeVolumeM3) || !Positive(c.LongSideMm) || !Positive(c.ShortSideMm) || !Positive(c.ThicknessMm)))
            { result.Issue = "构件包络尺寸或体积无效。"; return result; }
            if (p.Trucks == null || p.Cranes == null || p.Trucks.Any(t=>t==null) || p.Cranes.Any(c=>c==null))
            { result.Issue="资源库格式无效。"; return result; }
            if (trucks.Any(t=>string.IsNullOrWhiteSpace(t.Name)||!(t.LongMm>0)||!(t.ShortMm>0)||!(t.ThickMm>0)||!(t.PayloadTon>0)||!(t.Slots>0)||truckTariff&&!(t.TripPrice>=0)))
            { result.Issue="车辆库存在未填写完整的尺寸、载重、槽位或报价，请补齐或删除该行。"; return result; }
            if (p.Cranes.Any(c=>string.IsNullOrWhiteSpace(c.Name)||!(c.RadiusM>0)||!(c.HeightM>0)||!(c.AllowableTon>0)||!(c.PanelsPerShift>0)||craneTariff&&(!(c.ShiftPrice>=0)||!(c.MobilizationPrice>=0))))
            { result.Issue="起重设备库存在未填写完整的性能、效率或报价，请补齐或删除该行。"; return result; }
            if(p.WallTransportOrientation!="平放"&&p.WallTransportOrientation!="立式架"){result.Issue="墙板运输方式无效。";return result;}
            if(p.WallTransportOrientation=="立式架"&&trucks.Any(t=>!(t.DeckHeightMm>=0)||!(t.RackBaseHeightMm>=0)||!(t.MaxLoadedHeightMm>t.DeckHeightMm+t.RackBaseHeightMm)
                ||!(t.RackFixedWidthMm>=0)||!(t.RackFixedWidthMm<t.ShortMm)||!(t.RackGapMm>=0)||!(t.RackSlots>0)))
            {result.Issue="请补齐立式架车台高度、垫高、允许总高、固定占宽、板间净距及每架块数。";return result;}
            if(p.WallTransportOrientation=="立式架"&&cargo.Any(c=>c.Kind=="墙板"&&(!Positive(c.PanelLengthMm)||!Positive(c.PanelHeightMm))))
            {result.Issue="历史构件缺少有方向的板长与板高，请重新生成，不能用排序后的长短边推测立放方向。";return result;}
            try
            {
                if(scheduleCosts&&(!(p.SiteDailyCost>=0)||!(p.InstallationShiftsPerDay>0)||!(p.SiteMinimumDays>=0)))
                {result.Issue="启用工期费用后，请填写现场日费用、每天安装台班数及最低现场计费天数。";return result;}
                var weights = cargo.Select(c => (decimal)c.EnvelopeVolumeM3 * p.DensityTonM3.Value).OrderByDescending(x => x).ToList();
                result.MaxPanelTon = weights.Max();
                decimal? bestTransport = null;
                foreach (var truck in trucks ?? new List<SlicingTruck>())
                {
                    if (string.IsNullOrWhiteSpace(truck.Name)  || !(truck.PayloadTon > 0)
                        || !(truck.Slots > 0) || truckTariff&&!(truck.TripPrice >= 0) || !(truck.LongMm > 0) || !(truck.ShortMm > 0) || !(truck.ThickMm > 0)) continue;
                    if (milpReceipt!=null&&(string)milpReceipt["result"]?["truck"]!=truck.Name)continue;
                    if (cargo.Any(c => !Fits(c,truck,p))
                        || weights.Any(w => w > truck.PayloadTon)) continue;
                    int trips=0;
                    if(milpReceipt!=null){
                        string issue;
                        if(!VerifyManifest(cargo,truck,p,milpReceipt,out trips,out issue)){result.Issue=issue;return result;}
                    }else trips=EstimateTrips(cargo,truck,p);
                    decimal price = truckTariff?trips*truck.TripPrice.Value:trips;
                    if (!bestTransport.HasValue || price < bestTransport.Value)
                    { bestTransport = price; result.Truck = truck.Name; result.TruckSource=truck.Source; result.Trips = trips; result.TripPrice = truck.TripPrice.GetValueOrDefault(); }
                }
                if (!bestTransport.HasValue)
                {
                    result.OutsideConfiguredLimits=trucks.Count>0&&milpReceipt==null;
                    result.IssueTitle=trucks.Count==0?"尚未填写运输车辆":"运输条件不满足";
                    result.Issue=(trucks.Count==0?"尚未添加可用运输车辆。":"没有车辆同时满足尺寸和载重。")
                        +"构件最大长边 "+cargo.Max(c=>c.LongSideMm).ToString("0.#")+" mm、短边 "+cargo.Max(c=>c.ShortSideMm).ToString("0.#")+" mm、厚度 "+cargo.Max(c=>c.ThicknessMm).ToString("0.#")+" mm；最大估算重量 "+result.MaxPanelTon.ToString("0.###")+" t。"
                        +string.Join("；",trucks.Select(t=>t.Name+"：槽位 "+t.LongMm+" × "+t.ShortMm+" × "+t.ThickMm+" mm，净载重 "+t.PayloadTon+" t"))
                        +(p.DensityTonM3>100?"。密度当前为 "+p.DensityTonM3+" t/m³，请核对是否把 kg/m³ 数值填入了 t/m³；2500 kg/m³ 等于 2.5 t/m³。":"");
                    return result;
                }
                decimal? bestCrane = null;
                decimal demand = (result.MaxPanelTon + p.RiggingTon.Value) * p.LiftFactor.Value;
                foreach (var crane in p.Cranes ?? new List<SlicingCrane>())
                {
                    if(milpReceipt!=null&&(string)milpReceipt["result"]?["crane"]!=crane.Name)continue;
                    if (string.IsNullOrWhiteSpace(crane.Name)  || !(crane.AllowableTon >= demand)
                        || !(crane.RadiusM >= p.WorkingRadiusM) || !(crane.HeightM >= p.WorkingHeightM) || !(crane.PanelsPerShift > 0)
                        || craneTariff&&(!(crane.ShiftPrice >= 0) || !(crane.MobilizationPrice >= 0))) continue;
                    int shifts = (int)Math.Ceiling((decimal)cargo.Count / crane.PanelsPerShift.Value);
                    decimal price = craneTariff?shifts*crane.ShiftPrice.Value+crane.MobilizationPrice.Value:shifts;
                    if(scheduleCosts)price+=SlicingCostBreakdown.InstallationDays(shifts,p)*p.SiteDailyCost.Value;
                    if (!bestCrane.HasValue || price < bestCrane.Value)
                    { bestCrane = price; result.Crane = crane.Name; result.CraneSource=crane.Source; result.Shifts = shifts; result.ShiftPrice = crane.ShiftPrice.GetValueOrDefault(); result.Mobilization = crane.MobilizationPrice.GetValueOrDefault(); }
                }
                if (!bestCrane.HasValue)
                {
                    result.OutsideConfiguredLimits=p.Cranes.Count>0&&milpReceipt==null;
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
        internal static bool Upright(SlicingCargo c,SlicingCostProfile p){return c.Kind=="墙板"&&p.WallTransportOrientation=="立式架";}
        internal static decimal? UprightHeightLimitMm(SlicingTruck t)=>t.MaxLoadedHeightMm-t.DeckHeightMm-t.RackBaseHeightMm;
        internal static bool FitsUprightHeight(SlicingCargo c,SlicingTruck t)=>(decimal)c.PanelHeightMm<=UprightHeightLimitMm(t)+0.00001m;
        internal static int EstimateTrips(IReadOnlyList<SlicingCargo> cargo,SlicingTruck truck,SlicingCostProfile profile)
        {
            int trips=0;
            foreach(var group in cargo.GroupBy(c=>c.Kind))
            {
                var bins=new List<List<SlicingCargo>>();
                foreach(var part in group.OrderByDescending(c=>c.EnvelopeVolumeM3))
                {
                    var bin=bins.FirstOrDefault(b=>LoadFits(b.Concat(new[]{part}).ToList(),truck,profile));
                    if(bin==null){bin=new List<SlicingCargo>();bins.Add(bin);}
                    bin.Add(part);
                }
                trips+=bins.Count;
            }
            return trips;
        }
        public static bool Fits(SlicingCargo c,SlicingTruck t,SlicingCostProfile p)
        {
            const decimal eps=0.00001m;
            if(Upright(c,p))return c.PanelLengthMm>0&&c.PanelHeightMm>0
                &&(decimal)c.PanelLengthMm<=t.LongMm+eps
                &&FitsUprightHeight(c,t)
                &&(decimal)c.ThicknessMm+t.RackFixedWidthMm<=t.ShortMm+eps;
            return (decimal)c.LongSideMm<=t.LongMm+eps&&(decimal)c.ShortSideMm<=t.ShortMm+eps&&(decimal)c.ThicknessMm<=t.ThickMm+eps;
        }
        public static bool LoadFits(IReadOnlyList<SlicingCargo> load,SlicingTruck t,SlicingCostProfile p)
        {
            if(load.Count==0)return true;
            bool standing=Upright(load[0],p);
            return load.All(c=>c.Kind==load[0].Kind&&Fits(c,t,p))&&load.Count<=(standing?t.RackSlots:t.Slots)
                &&load.Sum(c=>(decimal)c.EnvelopeVolumeM3*p.DensityTonM3.Value)<=t.PayloadTon+0.00001m
                &&(!standing||t.RackFixedWidthMm+load.Sum(c=>(decimal)c.ThicknessMm)+(load.Count-1)*t.RackGapMm<=t.ShortMm+0.00001m);
        }
        private static bool VerifyManifest(IReadOnlyList<SlicingCargo> cargo,SlicingTruck truck,SlicingCostProfile p,JObject receipt,out int trips,out string issue)
        {
            trips=0;issue="MILP运输清单与生成后的实际构件不一致，请重新求解。";
            var parts=receipt["result"]?["pieces"] as JArray;var loads=receipt["result"]?["loads"] as JArray;
            if(parts==null||loads==null||parts.Count!=cargo.Count)return false;
            var remaining=cargo.ToList();var matched=new List<SlicingCargo>();
            foreach(JObject part in parts){
                string kind=(string)part["kind"]=="wall"?"墙板":"楼板";
                double width=(double)part["width"],height=(double?)part["transport_height_mm"]??-1,thickness=(double)part["thickness"];
                int index=remaining.FindIndex(c=>c.Kind==kind&&Math.Abs(c.PanelLengthMm-width)<0.00001&&Math.Abs(c.PanelHeightMm-height)<0.00001&&Math.Abs(c.ThicknessMm-thickness)<0.00001);
                if(index<0&&kind=="楼板")index=remaining.FindIndex(c=>c.Kind==kind&&Math.Abs(c.PanelLengthMm-height)<0.00001&&Math.Abs(c.PanelHeightMm-width)<0.00001&&Math.Abs(c.ThicknessMm-thickness)<0.00001);
                if(index<0)return false;matched.Add(remaining[index]);remaining.RemoveAt(index);
            }
            var seen=new HashSet<int>();
            foreach(JArray load in loads){
                var actual=new List<SlicingCargo>();
                foreach(int index in load.Values<int>()){
                    if(index<0||index>=matched.Count||!seen.Add(index))return false;actual.Add(matched[index]);
                }
                if(!LoadFits(actual,truck,p))return false;
            }
            if(seen.Count!=matched.Count)return false;
            trips=loads.Count;issue=null;return true;
        }
        private static bool Positive(double v) { return v > 0 && !double.IsInfinity(v) && !double.IsNaN(v); }
    }
}
