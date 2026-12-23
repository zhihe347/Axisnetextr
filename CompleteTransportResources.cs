using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class CompleteVehicleAxle
    {
        public string Name{get;set;}="";public decimal? BaseLoadTon{get;set;}public decimal? MaxTon{get;set;}
        public decimal? Constant{get;set;}public decimal? XCoefficient{get;set;}public decimal? YCoefficient{get;set;}
    }
    public sealed class CompleteContinuousVehicle
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";public string Category{get;set;}public string Source{get;set;}="";
        public decimal? LengthMm{get;set;}public decimal? WidthMm{get;set;}public decimal? HeightMm{get;set;}
        public decimal? TypeLengthLimitMm{get;set;}public decimal? TypeWidthLimitMm{get;set;}public decimal? TypeHeightLimitMm{get;set;}public string VehicleLimitSource{get;set;}="";
        public decimal? TareTon{get;set;}public decimal? RackTon{get;set;}public decimal? AuxiliaryTon{get;set;}public decimal? MaxGrossTon{get;set;}public decimal? PayloadTon{get;set;}
        public decimal? DeckHeightMm{get;set;}public decimal? CargoClearanceMm{get;set;}
        public decimal? LoadXmin{get;set;}public decimal? LoadXmax{get;set;}public decimal? LoadYmin{get;set;}public decimal? LoadYmax{get;set;}public decimal? LoadZmax{get;set;}
        public decimal? DeckXmin{get;set;}public decimal? DeckXmax{get;set;}public decimal? DeckYmin{get;set;}public decimal? DeckYmax{get;set;}
        public bool? DeckSupportVerified{get;set;}public string DeckSupportSource{get;set;}="";
        public decimal? BaseCgX{get;set;}public decimal? BaseCgY{get;set;}public decimal? BaseCgZ{get;set;}
        public decimal? CgXmin{get;set;}public decimal? CgXmax{get;set;}public decimal? CgYmin{get;set;}public decimal? CgYmax{get;set;}public decimal? CgZmax{get;set;}
        public bool? StabilityVerified{get;set;}public string StabilitySource{get;set;}="";
        public bool? RestraintVerified{get;set;}public string RestraintSource{get;set;}="";public string AxleModelSource{get;set;}="";
        public string PermitStatus{get;set;}public string PermitSource{get;set;}="";public bool? RouteVerified{get;set;}public string RouteSource{get;set;}="";
        public decimal? TripPriceRmb{get;set;}public decimal? SpecialPriceRmb{get;set;}
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteVehicleAxle> Axles{get;set;}=new List<CompleteVehicleAxle>();
        public CompleteWallRack Rack{get;set;}=new CompleteWallRack();
    }
    public sealed class CompleteWallRack
    {
        public string Source{get;set;}="";public string GeometrySource{get;set;}="";public string SupportSource{get;set;}="";
        public string CapacitySource{get;set;}="";public string BalanceSource{get;set;}="";
        public bool? GeometryVerified{get;set;}public bool? SupportVerified{get;set;}public bool? RestraintVerified{get;set;}
        public decimal? TiltDegrees{get;set;}public decimal? HalfBaseYmm{get;set;}public decimal? BaseElevationMm{get;set;}
        public decimal? NormalDepthMaxMm{get;set;}public decimal? NormalClearanceMm{get;set;}public decimal? EdgeClearanceMm{get;set;}
        public decimal? TotalCapacityTon{get;set;}public decimal? SideCapacityTon{get;set;}public decimal? MaxSideMassDifferenceTon{get;set;}
        public decimal? FootXmin{get;set;}public decimal? FootXmax{get;set;}public decimal? FootAbsYmin{get;set;}public decimal? FootAbsYmax{get;set;}
        public decimal? EnvelopeXmin{get;set;}public decimal? EnvelopeXmax{get;set;}public decimal? EnvelopeYmin{get;set;}public decimal? EnvelopeYmax{get;set;}public decimal? EnvelopeZmax{get;set;}
    }
    public sealed class CompleteTransportPad
    {public decimal? U0{get;set;}public decimal? V0{get;set;}public decimal? U1{get;set;}public decimal? V1{get;set;}}
    public sealed class CompleteTransportProfile
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";public string Category{get;set;}public string SourceIds{get;set;}="";public string Source{get;set;}="";
        public decimal? MaxStripWidthMm{get;set;}public decimal? MaxSpanMm{get;set;}public decimal? MaxThicknessMm{get;set;}public decimal? MaxMassTon{get;set;}
        public bool? SupportAnalysisVerified{get;set;}public string SupportDesignSource{get;set;}="";public bool? SupportCoordinationVerified{get;set;}
        public bool? RestraintVerified{get;set;}public bool? SoftProtectionVerified{get;set;}public decimal? PaddingMm{get;set;}
        public decimal? MaxSuperimposedTon{get;set;}public string CapacitySource{get;set;}="";public bool? RotationAllowed{get;set;}public string PadCoordinateModel{get;set;}
        public int? FinishedFaceSign{get;set;}public bool? InclinedBaseSupportVerified{get;set;}public decimal? SupportCapacityTon{get;set;}
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteTransportPad> Pads{get;set;}=new List<CompleteTransportPad>();
    }
    public sealed partial class CompleteProjectConditions
    {
        public string TransportModel{get;set;}="continuous";
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteContinuousVehicle> ContinuousVehicles{get;set;}=new List<CompleteContinuousVehicle>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteTransportProfile> TransportProfiles{get;set;}=new List<CompleteTransportProfile>();
        private void ValidateTransportResources()
        {
            if(ContinuousVehicles==null||TransportProfiles==null||ContinuousVehicles.Any(v=>v==null||v.Axles==null)||TransportProfiles.Any(p=>p==null||p.Pads==null))throw new InvalidOperationException("完整运输资源结构无效。");
            if(TransportModel!=null&&TransportModel!="continuous"&&TransportModel!="certified_slots")throw new InvalidOperationException("运输求解域未适配。");
            if(ContinuousVehicles.Any(v=>string.IsNullOrWhiteSpace(v.Id))||ContinuousVehicles.GroupBy(v=>v.Id).Any(g=>g.Count()>1)
                ||TransportProfiles.Any(p=>string.IsNullOrWhiteSpace(p.Id))||TransportProfiles.GroupBy(p=>p.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("运输设备或设计范围身份缺失、重复。");
            foreach(var v in ContinuousVehicles)
            {
                if(v.Category!=null&&v.Category!="slab"&&v.Category!="wall")throw new InvalidOperationException("运输构件类别无效。");
                if(new[]{v.LengthMm,v.WidthMm,v.HeightMm,v.TypeLengthLimitMm,v.TypeWidthLimitMm,v.TypeHeightLimitMm,v.TareTon,v.MaxGrossTon,v.PayloadTon}.Any(n=>n.HasValue&&n<=0)
                    ||new[]{v.RackTon,v.AuxiliaryTon,v.DeckHeightMm,v.CargoClearanceMm,v.TripPriceRmb,v.SpecialPriceRmb}.Any(n=>n<0))throw new InvalidOperationException("车辆尺寸、载荷及费用无效。");
                if(v.PermitStatus!=null&&v.PermitStatus!="ordinary_only"&&v.PermitStatus!="pending"&&v.PermitStatus!="confirmed")throw new InvalidOperationException("运输许可状态无效。");
                foreach(var range in new[]{new[]{v.LoadXmin,v.LoadXmax},new[]{v.LoadYmin,v.LoadYmax},new[]{v.DeckXmin,v.DeckXmax},new[]{v.DeckYmin,v.DeckYmax},new[]{v.CgXmin,v.CgXmax},new[]{v.CgYmin,v.CgYmax}})
                    if(range.All(n=>n.HasValue)&&range[1]<range[0])throw new InvalidOperationException("车辆空间或稳定范围上下界颠倒。");
                foreach(var axle in v.Axles)if(axle==null||axle.BaseLoadTon<0||axle.MaxTon<=0)throw new InvalidOperationException("轴组质量或限值无效。");
                var r=v.Rack;
                if(r==null)throw new InvalidOperationException("墙板架体参数结构无效。");
                if(new[]{r.TiltDegrees,r.HalfBaseYmm,r.BaseElevationMm,r.NormalDepthMaxMm,r.NormalClearanceMm,r.EdgeClearanceMm,r.MaxSideMassDifferenceTon,r.FootAbsYmin,r.FootAbsYmax}.Any(n=>n<0)
                    ||r.TiltDegrees>10||r.TotalCapacityTon<=0||r.SideCapacityTon<=0)throw new InvalidOperationException("墙板架体角度、质量差或承载参数无效。");
                foreach(var range in new[]{new[]{r.FootXmin,r.FootXmax},new[]{r.FootAbsYmin,r.FootAbsYmax},new[]{r.EnvelopeXmin,r.EnvelopeXmax},new[]{r.EnvelopeYmin,r.EnvelopeYmax}})
                    if(range.All(n=>n.HasValue)&&range[1]<=range[0])throw new InvalidOperationException("墙板架体支承或外廓范围无效。");
            }
            foreach(var p in TransportProfiles)
            {
                if(p.Category!=null&&p.Category!="wall"&&p.Category!="slab")throw new InvalidOperationException("运输设计类别无效。");
                if(new[]{p.MaxStripWidthMm,p.MaxSpanMm,p.MaxThicknessMm,p.MaxMassTon}.Any(n=>n.HasValue&&n<=0)||p.PaddingMm<0||p.MaxSuperimposedTon<0)throw new InvalidOperationException("运输设计适用上限或支承参数无效。");
                if(p.PadCoordinateModel!=null&&p.PadCoordinateModel!="fraction"&&p.PadCoordinateModel!="millimeters")throw new InvalidOperationException("垫木坐标口径未适配。");
                if(p.FinishedFaceSign.HasValue&&p.FinishedFaceSign!=1&&p.FinishedFaceSign!=-1||p.SupportCapacityTon<=0)throw new InvalidOperationException("墙板饰面方向或运输支承能力无效。");
                foreach(var pad in p.Pads)
                    if(pad==null||new[]{pad.U0,pad.V0,pad.U1,pad.V1}.Any(n=>n<0)
                        ||pad.U0.HasValue&&pad.U1.HasValue&&pad.U1<=pad.U0||pad.V0.HasValue&&pad.V1.HasValue&&pad.V1<=pad.V0
                        ||p.PadCoordinateModel=="fraction"&&new[]{pad.U0,pad.V0,pad.U1,pad.V1}.Any(n=>n>1))throw new InvalidOperationException("垫木支承矩形坐标无效。");
            }
        }
    }
    public static partial class CompleteProjectAdapter
    {
        private static JToken Flag(bool? value){return value.HasValue?(JToken)new JValue(value.Value):JValue.CreateNull();}
        private static JObject WallRack(CompleteWallRack r)
        {
            return new JObject{["source"]=r.Source,["geometry_source"]=r.GeometrySource,["support_source"]=r.SupportSource,["capacity_source"]=r.CapacitySource,["balance_source"]=r.BalanceSource,
                ["geometry_verified"]=Flag(r.GeometryVerified),["support_verified"]=Flag(r.SupportVerified),["restraint_verified"]=Flag(r.RestraintVerified),
                ["tilt_degrees"]=Number(r.TiltDegrees),["half_base_y_mm"]=Number(r.HalfBaseYmm),["base_elevation_mm"]=Number(r.BaseElevationMm),
                ["normal_depth_max_mm"]=Number(r.NormalDepthMaxMm),["normal_clearance_mm"]=Number(r.NormalClearanceMm),["edge_clearance_mm"]=Number(r.EdgeClearanceMm),
                ["total_capacity_ton"]=Number(r.TotalCapacityTon),["side_capacity_ton"]=Number(r.SideCapacityTon),["max_side_mass_difference_ton"]=Number(r.MaxSideMassDifferenceTon),
                ["symmetry_model"]="paired_centers",["foot_support_bounds_x_abs_y_mm"]=new JArray(Number(r.FootXmin),Number(r.FootXmax),Number(r.FootAbsYmin),Number(r.FootAbsYmax)),
                ["envelope_mm"]=new JArray(Number(r.EnvelopeXmin),Number(r.EnvelopeXmax),Number(r.EnvelopeYmin),Number(r.EnvelopeYmax),Number(r.EnvelopeZmax))};
        }
        private static void AddTransportResources(JObject target,CompleteProjectConditions c)
        {
            target["transport_model"]=c.TransportModel;
            target["continuous_vehicle_types"]=new JArray(c.ContinuousVehicles.Select(v=>new JObject{
                ["id"]=v.Id,["name"]=v.Name,["category"]=v.Category,["source"]=v.Source,
                ["vehicle_length_mm"]=Number(v.LengthMm),["vehicle_width_mm"]=Number(v.WidthMm),["vehicle_height_mm"]=Number(v.HeightMm),
                ["vehicle_type_limits_mm"]=new JArray(Number(v.TypeLengthLimitMm),Number(v.TypeWidthLimitMm),Number(v.TypeHeightLimitMm)),["vehicle_limit_source"]=v.VehicleLimitSource,
                ["tare_ton"]=Number(v.TareTon),["rack_ton"]=Number(v.RackTon),["auxiliary_ton"]=Number(v.AuxiliaryTon),["max_gross_ton"]=Number(v.MaxGrossTon),["payload_ton"]=Number(v.PayloadTon),
                ["deck_height_mm"]=Number(v.DeckHeightMm),["cargo_clearance_mm"]=Number(v.CargoClearanceMm),
                ["load_bounds_mm"]=new JArray(Number(v.LoadXmin),Number(v.LoadXmax),Number(v.LoadYmin),Number(v.LoadYmax),Number(v.LoadZmax)),
                ["deck_support_bounds_xy_mm"]=new JArray(Number(v.DeckXmin),Number(v.DeckXmax),Number(v.DeckYmin),Number(v.DeckYmax)),
                ["deck_support_verified"]=Flag(v.DeckSupportVerified),["deck_support_source"]=v.DeckSupportSource,
                ["base_cg_xyz_mm"]=new JArray(Number(v.BaseCgX),Number(v.BaseCgY),Number(v.BaseCgZ)),
                ["cg_limits_mm"]=new JArray(Number(v.CgXmin),Number(v.CgXmax),Number(v.CgYmin),Number(v.CgYmax),Number(v.CgZmax)),
                ["stability_verified"]=Flag(v.StabilityVerified),["stability_source"]=v.StabilitySource,["restraint_verified"]=Flag(v.RestraintVerified),["restraint_source"]=v.RestraintSource,
                ["axle_model_source"]=v.AxleModelSource,["permit_status"]=v.PermitStatus,["permit_source"]=v.PermitSource,["route_verified"]=Flag(v.RouteVerified),["route_source"]=v.RouteSource,
                ["trip_price_rmb"]=Number(v.TripPriceRmb),["special_price_rmb"]=Number(v.SpecialPriceRmb),
                ["rack"]=WallRack(v.Rack),
                ["axles"]=new JArray(v.Axles.Select(a=>new JObject{["name"]=a.Name,["base_load_ton"]=Number(a.BaseLoadTon),["max_ton"]=Number(a.MaxTon),["reaction_affine"]=new JArray(Number(a.Constant),Number(a.XCoefficient),Number(a.YCoefficient))}))}));
            target["transport_design_profiles"]=new JArray(c.TransportProfiles.Select(p=>new JObject{
                ["id"]=p.Id,["name"]=p.Name,["category"]=p.Category,["source"]=p.Source,
                ["source_ids"]=new JArray((p.SourceIds??"").Split(new[]{',',';','，','\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(s=>s.Trim()).Where(s=>s.Length>0).Distinct()),
                ["max_strip_width_mm"]=Number(p.MaxStripWidthMm),["max_span_mm"]=Number(p.MaxSpanMm),["max_thickness_mm"]=Number(p.MaxThicknessMm),["max_mass_ton"]=Number(p.MaxMassTon),
                ["support_analysis_verified"]=Flag(p.SupportAnalysisVerified),["support_design_source"]=p.SupportDesignSource,["support_coordination_verified"]=Flag(p.SupportCoordinationVerified),
                ["restraint_verified"]=Flag(p.RestraintVerified),["soft_protection_verified"]=Flag(p.SoftProtectionVerified),["padding_mm"]=Number(p.PaddingMm),
                ["max_superimposed_ton"]=Number(p.MaxSuperimposedTon),["capacity_source"]=p.CapacitySource,["rotation_90_allowed"]=Flag(p.RotationAllowed),["pad_coordinate_model"]=p.PadCoordinateModel,
                ["finished_face_sign"]=p.FinishedFaceSign.HasValue?(JToken)new JValue(p.FinishedFaceSign.Value):JValue.CreateNull(),["inclined_base_support_verified"]=Flag(p.InclinedBaseSupportVerified),["support_capacity_ton"]=Number(p.SupportCapacityTon),
                ["pads"]=new JArray(p.Pads.Select(a=>(JToken)new JArray(Number(a.U0),Number(a.V0),Number(a.U1),Number(a.V1))))}));
        }
    }
}
