using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class CompleteCraneChartCell
    {
        public string Configuration{get;set;}="";
        public decimal? RadiusMinM{get;set;}public decimal? RadiusMaxM{get;set;}
        public decimal? RatedTon{get;set;}public decimal? HeightM{get;set;}public decimal? BoomLengthM{get;set;}
    }
    public sealed class CompleteCraneResource
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";
        public string Source{get;set;}="";public decimal? CenterXmm{get;set;}public decimal? CenterYmm{get;set;}
        public decimal? AvailableShiftMinutes{get;set;}public string ShiftTimeSource{get;set;}="";
        public decimal? ShiftPriceRmb{get;set;}public decimal? MobilizationPriceRmb{get;set;}public string PricingSource{get;set;}="";
        public bool? ConfigurationChangesCovered{get;set;}public string ConfigurationChangesSource{get;set;}="";
        public string ExclusiveEquipmentGroup{get;set;}="";
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteCraneChartCell> Chart{get;set;}=new List<CompleteCraneChartCell>();
    }
    public sealed class CompleteLiftingProfile
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";
        public string Category{get;set;}public string SourceIds{get;set;}="";public string Source{get;set;}="";
        public decimal? MaxStripWidthMm{get;set;}public decimal? MaxSpanMm{get;set;}public decimal? MaxThicknessMm{get;set;}public decimal? MaxMassTon{get;set;}
        public string Configuration{get;set;}="";public decimal? RequiredHeightM{get;set;}
        public decimal? RiggingTon{get;set;}public decimal? SlingTon{get;set;}public decimal? BeamTon{get;set;}
        public decimal? LoadFactor{get;set;}public string LoadFactorSource{get;set;}="";
        public decimal? DurationMinutes{get;set;}public string DurationSource{get;set;}="";
        public decimal? PointDynamicFactor{get;set;}public string PointDynamicFactorSource{get;set;}="";
        public string RiggingGeometrySource{get;set;}="";
        public bool? PlacementReachabilityVerified{get;set;}public string PlacementReachabilitySource{get;set;}="";
        public string CandidateCoordinateModel{get;set;}public string CandidateRuleSource{get;set;}="";
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteLiftingCandidateRule> CandidatePoints{get;set;}=new List<CompleteLiftingCandidateRule>();
    }
    public sealed class CompleteLiftingCandidateRule
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";
        public decimal? U{get;set;}public decimal? V{get;set;}public decimal? W{get;set;}
    }
    public sealed class CompleteReviewedLiftPoint
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";
        public decimal? AnchorXmm{get;set;}public decimal? AnchorYmm{get;set;}public decimal? AnchorZmm{get;set;}
        public decimal? SlingEndXmm{get;set;}public decimal? SlingEndYmm{get;set;}public decimal? SlingEndZmm{get;set;}
        public string GeometrySource{get;set;}="";
        public decimal? ActualReactionTon{get;set;}public decimal? AnchorCapacityTon{get;set;}public decimal? InsertCapacityTon{get;set;}public decimal? SlingCapacityTon{get;set;}
        public bool? LocalConcreteCheck{get;set;}
    }
    public sealed class CompleteReviewedLiftPanel
    {
        public string Id{get;set;}=Guid.NewGuid().ToString("N");public string Name{get;set;}="";
        public string SourceFingerprint{get;set;}="";public string PanelId{get;set;}="";public string PostConnectionTypeId{get;set;}="";
        public decimal? WeightTon{get;set;}public decimal? CenterXmm{get;set;}public decimal? CenterYmm{get;set;}public decimal? CenterZmm{get;set;}
        public bool? Reviewed{get;set;}public string ReviewSource{get;set;}="";
        public string RiggingGeometrySource{get;set;}="";public bool? ReactionAnalysisVerified{get;set;}public string ReactionAnalysisSource{get;set;}="";
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteReviewedLiftPoint> Points{get;set;}=new List<CompleteReviewedLiftPoint>();
    }
    public static class CompleteLiftingReviewImport
    {
        public static List<CompleteReviewedLiftPanel> Read(JToken root)
        {
            if(root==null)throw new InvalidOperationException("缺少吊点校核数据。");
            var arrays=root is JArray?new[]{root}:root.SelectTokens("$..review_input_templates").Concat(root.SelectTokens("$..ReviewedLiftingPanels")).ToArray();
            var input=arrays.SelectMany(a=>a.Children()).ToList();
            if(input.Count==0||input.Any(r=>!(r is JObject)||string.IsNullOrWhiteSpace((string)r["Id"])))throw new InvalidOperationException("文件中没有带明确记录编号的吊点校核记录或报告模板。");
            var records=input.Select(r=>r.ToObject<CompleteReviewedLiftPanel>()).ToList();var result=new List<CompleteReviewedLiftPanel>();
            foreach(var group in records.GroupBy(r=>r.Id))
            {
                var first=JObject.FromObject(group.First());
                if(group.Skip(1).Any(r=>!JToken.DeepEquals(first,JObject.FromObject(r))))throw new InvalidOperationException("同一吊点校核记录编号存在不同内容，请先统一："+group.Key);
                result.Add(group.First());
            }
            return result;
        }
    }
    public sealed partial class CompleteProjectConditions
    {
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteCraneResource> CraneResources{get;set;}=new List<CompleteCraneResource>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteLiftingProfile> LiftingProfiles{get;set;}=new List<CompleteLiftingProfile>();
        [JsonProperty(ObjectCreationHandling=ObjectCreationHandling.Replace)] public List<CompleteReviewedLiftPanel> ReviewedLiftingPanels{get;set;}=new List<CompleteReviewedLiftPanel>();
        private void ValidateLiftingResources()
        {
            if(ReviewedLiftingPanels==null||ReviewedLiftingPanels.Any(r=>r==null||string.IsNullOrWhiteSpace(r.Id)||r.Points==null)||ReviewedLiftingPanels.GroupBy(r=>r.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("已校核吊点记录身份缺失、重复或结构无效。");
            foreach(var review in ReviewedLiftingPanels)
            {
                if(review.WeightTon<=0||review.Points.Any(p=>p==null||string.IsNullOrWhiteSpace(p.Id))||review.Points.GroupBy(p=>p.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("吊点记录质量须为正，点编号不能缺失或重复。");
                foreach(var point in review.Points)
                    if(new[]{point.ActualReactionTon,point.AnchorCapacityTon,point.InsertCapacityTon,point.SlingCapacityTon}.Any(v=>v<0))throw new InvalidOperationException("吊点反力和承载能力不能为负。");
            }
            if(CraneResources==null||LiftingProfiles==null||CraneResources.Any(c=>c==null||c.Chart==null)||LiftingProfiles.Any(p=>p==null))throw new InvalidOperationException("完整吊装资源结构无效。");
            if(CraneResources.Any(c=>string.IsNullOrWhiteSpace(c.Id))||CraneResources.GroupBy(c=>c.Id).Any(g=>g.Count()>1)
                ||LiftingProfiles.Any(p=>string.IsNullOrWhiteSpace(p.Id))||LiftingProfiles.GroupBy(p=>p.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("起重机或吊装参数身份缺失、重复。");
            foreach(var crane in CraneResources)
            {
                if(crane.AvailableShiftMinutes<=0||crane.ShiftPriceRmb<0||crane.MobilizationPriceRmb<0)throw new InvalidOperationException("台班有效分钟须为正，设备报价不能为负。");
                foreach(var cell in crane.Chart)
                    if(cell==null||cell.RadiusMinM<0||cell.RadiusMaxM<0||cell.RatedTon<=0||cell.HeightM<0||cell.BoomLengthM<=0
                        ||cell.RadiusMinM.HasValue&&cell.RadiusMaxM.HasValue&&cell.RadiusMaxM<cell.RadiusMinM)throw new InvalidOperationException("起重性能表区间或数值无效。");
            }
            foreach(var profile in LiftingProfiles)
            {
                if(profile.Category!=null&&profile.Category!="wall"&&profile.Category!="slab")throw new InvalidOperationException("吊装参数的构件类别无效。");
                if(new[]{profile.MaxStripWidthMm,profile.MaxSpanMm,profile.MaxThicknessMm,profile.MaxMassTon,profile.LoadFactor,profile.DurationMinutes,profile.PointDynamicFactor}.Any(v=>v.HasValue&&v<=0)
                    ||new[]{profile.RiggingTon,profile.SlingTon,profile.BeamTon,profile.RequiredHeightM}.Any(v=>v<0))throw new InvalidOperationException("吊装适用上限、系数和时长须为正，附加重量与要求高度不能为负。");
                if(profile.CandidatePoints==null||profile.CandidatePoints.Any(p=>p==null||string.IsNullOrWhiteSpace(p.Id))||profile.CandidatePoints.GroupBy(p=>p.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("候选吊点规则身份缺失或重复。");
                if(profile.CandidateCoordinateModel!=null&&profile.CandidateCoordinateModel!="fraction"&&profile.CandidateCoordinateModel!="millimeters")throw new InvalidOperationException("候选吊点坐标口径无效。");
                foreach(var point in profile.CandidatePoints)
                    if(new[]{point.U,point.V,point.W}.Any(v=>v<0)||profile.CandidateCoordinateModel=="fraction"&&new[]{point.U,point.V,point.W}.Any(v=>v>1))throw new InvalidOperationException("候选吊点坐标无效，比例须在0至1之间。");
            }
        }
    }
    public static partial class CompleteProjectAdapter
    {
        private static void AddLiftingResources(JObject target,CompleteProjectConditions conditions)
        {
            target["reviewed_lifting_panels"]=new JArray(conditions.ReviewedLiftingPanels.Select(r=>new JObject{
                ["id"]=r.Id,["name"]=r.Name,["source_fingerprint"]=r.SourceFingerprint,["panel_id"]=r.PanelId,["post_connection_type_id"]=r.PostConnectionTypeId,
                ["weight_ton"]=Number(r.WeightTon),["center_of_mass_xyz_mm"]=new JArray(Number(r.CenterXmm),Number(r.CenterYmm),Number(r.CenterZmm)),
                ["reviewed"]=r.Reviewed.HasValue?(JToken)new JValue(r.Reviewed.Value):JValue.CreateNull(),["review_source"]=r.ReviewSource,["rigging_geometry_source"]=r.RiggingGeometrySource,
                ["reaction_analysis_verified"]=r.ReactionAnalysisVerified.HasValue?(JToken)new JValue(r.ReactionAnalysisVerified.Value):JValue.CreateNull(),["reaction_analysis_source"]=r.ReactionAnalysisSource,
                ["points"]=new JArray(r.Points.Select(p=>new JObject{["id"]=p.Id,["name"]=p.Name,["geometry_source"]=p.GeometrySource,
                    ["anchor_xyz_mm"]=new JArray(Number(p.AnchorXmm),Number(p.AnchorYmm),Number(p.AnchorZmm)),
                    ["sling_end_xyz_mm"]=new JArray(Number(p.SlingEndXmm),Number(p.SlingEndYmm),Number(p.SlingEndZmm)),
                    ["actual_reaction_ton"]=Number(p.ActualReactionTon),["anchor_capacity_ton"]=Number(p.AnchorCapacityTon),["insert_capacity_ton"]=Number(p.InsertCapacityTon),["sling_capacity_ton"]=Number(p.SlingCapacityTon),
                    ["local_concrete_check"]=p.LocalConcreteCheck.HasValue?(JToken)new JValue(p.LocalConcreteCheck.Value):JValue.CreateNull()}))}));
            target["cranes"]=new JArray(conditions.CraneResources.Select(c=>new JObject{
                ["id"]=c.Id,["name"]=c.Name,["source"]=c.Source,["center_xy_mm"]=new JArray(Number(c.CenterXmm),Number(c.CenterYmm)),
                ["available_shift_minutes"]=Number(c.AvailableShiftMinutes),["shift_time_source"]=c.ShiftTimeSource,
                ["shift_price_rmb"]=Number(c.ShiftPriceRmb),["mobilization_price_rmb"]=Number(c.MobilizationPriceRmb),["pricing_source"]=c.PricingSource,
                ["configuration_changes_covered"]=c.ConfigurationChangesCovered.HasValue?(JToken)new JValue(c.ConfigurationChangesCovered.Value):JValue.CreateNull(),
                ["configuration_changes_source"]=c.ConfigurationChangesSource,["exclusive_equipment_group"]=c.ExclusiveEquipmentGroup,
                ["chart"]=new JArray(c.Chart.Select(cell=>new JObject{["configuration"]=cell.Configuration,["radius_min_m"]=Number(cell.RadiusMinM),
                    ["radius_max_m"]=Number(cell.RadiusMaxM),["rated_ton"]=Number(cell.RatedTon),["height_m"]=Number(cell.HeightM),["boom_length_m"]=Number(cell.BoomLengthM)}))}));
            target["lifting_profiles"]=new JArray(conditions.LiftingProfiles.Select(p=>new JObject{
                ["id"]=p.Id,["name"]=p.Name,["category"]=p.Category,["source"]=p.Source,
                ["source_ids"]=new JArray((p.SourceIds??"").Split(new[]{',',';','，','\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(s=>s.Trim()).Where(s=>s.Length>0).Distinct()),
                ["max_strip_width_mm"]=Number(p.MaxStripWidthMm),["max_span_mm"]=Number(p.MaxSpanMm),["max_thickness_mm"]=Number(p.MaxThicknessMm),["max_mass_ton"]=Number(p.MaxMassTon),
                ["configuration"]=p.Configuration,["required_height_m"]=Number(p.RequiredHeightM),["rigging_ton"]=Number(p.RiggingTon),["sling_ton"]=Number(p.SlingTon),["beam_ton"]=Number(p.BeamTon),
                ["load_factor"]=Number(p.LoadFactor),["load_factor_source"]=p.LoadFactorSource,["duration_minutes"]=Number(p.DurationMinutes),["duration_source"]=p.DurationSource,
                ["point_dynamic_factor"]=Number(p.PointDynamicFactor),["point_dynamic_factor_source"]=p.PointDynamicFactorSource,
                ["rigging_geometry_source"]=p.RiggingGeometrySource,
                ["placement_reachability_verified"]=p.PlacementReachabilityVerified.HasValue?(JToken)new JValue(p.PlacementReachabilityVerified.Value):JValue.CreateNull(),
                ["placement_reachability_source"]=p.PlacementReachabilitySource,
                ["candidate_coordinate_model"]=p.CandidateCoordinateModel,["candidate_rule_source"]=p.CandidateRuleSource,
                ["candidate_point_rules"]=new JArray(p.CandidatePoints.Select(point=>new JObject{["id"]=point.Id,["name"]=point.Name,["coordinates"]=new JArray(Number(point.U),Number(point.V),Number(point.W))}))}));
        }
    }
}
