using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Net.Http;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    [CommandType("Complex", "06. 构件拆分")]
    public partial class Cmd_06_ModularSlicing : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData)
        {
            commandData.UI.RunInMainThread(() => {
                try
                {
                    var previous=PlugIn_SlicingPanel._inst;
                    if(previous!=null && !previous.IsDocument(commandData.Document))
                    {
                        if(previous.IsWorking){WorkflowWindows.Restore(previous);return;}
                        previous.Close();
                        if(previous.IsVisible)return;
                    }
                    var window=PlugIn_SlicingPanel._inst;
                    if(window==null) WorkflowWindows.Open(commandData.Document,()=>new PlugIn_SlicingPanel(commandData));
                    else WorkflowWindows.Restore(window);
                }
                catch (Exception error) { System.Windows.MessageBox.Show(error.GetBaseException().Message,"构件划分"); }
            });
            return Result.Succeeded;
        }

        public static class SlicingConfig
        {
            public const double MinWallWidth = 900.0;
            // 与 P1 适配器一致的毫米级几何容差，防止 900 mm 边界因 double 误差被误判。
            public const double P1GeometryToleranceMm = 0.5;
            public const double MinSlabWidth = 900.0;
            public const double AbsoluteMaxSlabWidth = 4200.0;
            public const double CornerGap = 10.0;
            public const int HttpTimeoutSeconds = 15;
            public const string ApiEndpoint = "http://127.0.0.1:8000/api/predict_segment";
            public const string P5AApiEndpoint = "http://127.0.0.1:18081/api/p5a/predict_segment";
            public const string P5AModelSha256 = "44d175fe0c001abcb456e42294b2d188ffa9097909b06d24d251911338483e71";
            public const string P1ValidatorEndpoint = "http://127.0.0.1:8000/api/validate_p1";
            public static readonly bool EnableInferenceCache = false;
            public const int MaxCacheSize = 2000;
        }

        public class SafeSegmentData
        {
            public string segment_id { get; set; }
            public string correlation_id { get; set; }
            // P5-C2 audit-only building mapping. These fields do not participate
            // in inference, validation, candidate generation, or geometry edits.
            [JsonIgnore] public string original_physical_wall_uid { get; set; }
            [JsonIgnore] public string wall_stack_id { get; set; }
            [JsonIgnore] public double storey_reference_elevation_mm { get; set; }
            [JsonIgnore] public double physical_wall_bottom_elevation_mm { get; set; }
            [JsonIgnore] public double physical_wall_top_elevation_mm { get; set; }
            [JsonIgnore] public double vertical_joint_gap_from_storey_mm { get; set; }
            [JsonIgnore] public double global_axis_start_x_mm { get; set; }
            [JsonIgnore] public double global_axis_start_y_mm { get; set; }
            [JsonIgnore] public double global_axis_end_x_mm { get; set; }
            [JsonIgnore] public double global_axis_end_y_mm { get; set; }
            [JsonIgnore] public double original_wall_local_start_mm { get; set; }
            [JsonIgnore] public double original_wall_local_end_mm { get; set; }
            public double length { get; set; }
            public double max_limit { get; set; }
            public double optimal_modulus { get; set; }
            public List<double> global_seams { get; set; } = new List<double>();
            public List<double> holes { get; set; } = new List<double>();
            public List<double> hole_widths { get; set; } = new List<double>();
            public List<double> nodes { get; set; } = new List<double>();
            public List<int> bev_shape { get; set; } = new List<int>();
            public List<int> bev_matrix { get; set; } = new List<int>();
            // 成本参数
            public double steel_price_per_kg { get; set; }
            public double distance_km { get; set; }
            public double wall_height { get; set; }
            public double wall_thickness { get; set; }
            // 成本画像选择
            public string region { get; set; } = "datong";
            // 自定义覆盖（null=使用区域预设值）
            public double? custom_concrete_per_m3 { get; set; }
            public double? custom_rebar_per_ton { get; set; }
            public double? custom_bolt_per_set { get; set; }
            public double? custom_production_labor_per_m3 { get; set; }
            public double? custom_installation_labor_per_m3 { get; set; }

            public string ToJsonString()
            {
                return JsonConvert.SerializeObject(this, Formatting.None);
            }
        }

        // ============================================================
        // 跨楼层三维拓扑拆分 —— 核心数据结构
        // ============================================================

        /// <summary>候选切点权重类型</summary>
        public enum CutWeightType
        {
            Mandatory_Hole = 1,    // 强制：大洞口中心
            Mandatory_Node = 2,    // 强制：T/L 交叉节点
            Optional_Modulus = 3   // 可选：标准模数位置
        }

        /// <summary>
        /// 竖向墙线栈 —— 包裹各楼层中心线重合的墙体。
        /// 同一根 WallStack 上所有楼层共用一套切点。
        /// </summary>
        public class WallStack
        {
            /// <summary>二维核心轴线段（参考中心线）</summary>
            public DbPt AxisStart { get; set; }
            public DbPt AxisEnd { get; set; }
            public DbPt Direction { get; set; }
            public double Length { get; set; }

            /// <summary>该竖向墙线在各楼层的物理墙体列表</summary>
            public List<EbWallPanel> PhysicalWalls { get; set; } = new List<EbWallPanel>();

            /// <summary>各楼层信息（标高、洞口Uid列表等）</summary>
            public List<WallStackFloor> Floors { get; set; } = new List<WallStackFloor>();

            /// <summary>候选切点集合</summary>
            public List<CandidateCutPoint> CandidateCuts { get; set; } = new List<CandidateCutPoint>();

            /// <summary>最终选中的切点（距 AxisStart 的距离，mm）</summary>
            public List<double> SelectedCuts { get; set; } = new List<double>();

            public bool IsOuterWall { get; set; }
            public bool IsSharedWall { get; set; }
            public string StackId { get; set; }
        }

        /// <summary>WallStack 中的单层信息</summary>
        public class WallStackFloor
        {
            public double Elevation { get; set; }
            public string ViewId { get; set; }
            public double PhysLength { get; set; }
            public List<string> HoleUids { get; set; } = new List<string>();
        }

        /// <summary>
        /// 一维候选切点 —— 在 WallStack 轴线上某一位置是否下刀。
        /// </summary>
        public class CandidateCutPoint
        {
            /// <summary>相对 AxisStart 的距离（mm）</summary>
            public double Position { get; set; }

            /// <summary>切点类型：洞口强制 / 节点强制 / 模数可选</summary>
            public CutWeightType WeightType { get; set; }

            /// <summary>来源楼层标高，用于追溯该切点由哪层洞口或节点引入</summary>
            public double SourceElevation { get; set; }

            /// <summary>可选标记</summary>
            public bool IsSelected { get; set; }
        }

        /// <summary>
        /// 楼板-墙支撑关系 —— 记录楼板边界与哪些 WallStack 存在依赖。
        /// </summary>
        public class SlabSupportInfo
        {
            /// <summary>楼板 UniqueId</summary>
            public string SlabUid { get; set; }

            /// <summary>所属视图 ID</summary>
            public string ViewId { get; set; }

            /// <summary>铺设方向长度 / 跨度方向长度</summary>
            public double LayLength { get; set; }
            public double SpanLength { get; set; }

            /// <summary>铺设方向单位向量 / 跨度方向单位向量</summary>
            public DbPt LayDir { get; set; }
            public DbPt SpanDir { get; set; }

            /// <summary>支撑此楼板的 WallStack ID 列表</summary>
            public List<string> SupportStackIds { get; set; } = new List<string>();

            /// <summary>从支撑墙切点派生的楼板拼缝位置</summary>
            public List<double> DerivedSeams { get; set; } = new List<double>();
        }

        public class SchemeData
        {
            public string SchemeId { get; set; } = "";
            public int OriginalIndex { get; set; }
            public bool IsSpecialTransport { get; set; }
            public double Modulus { get; set; }
            public double SlabOffset { get; set; }
            public bool XPriority { get; set; }
            public List<Tuple<DbElement, string>> ElementsWithView { get; set; } = new List<Tuple<DbElement, string>>();

            public int WallCount { get; set; }
            public int SlabCount { get; set; }
            public int HoleCount { get; set; }
            public int BoltCount { get; set; }
            public int TotalSeams { get; set; }
            public double TotalSteelPlateKg { get; set; }

            public int OuterWallSeamCount { get; set; }
            public double OuterScore { get; set; }
            public int ExposedInnerCount { get; set; }
            public double WrapScore { get; set; }

            public Dictionary<string, int> WallStats { get; set; } = new Dictionary<string, int>();
            public Dictionary<string, int> SlabStats { get; set; } = new Dictionary<string, int>();

            public double StandardRate { get; set; }
            public double AlignRate { get; set; }
            public int EdgeSeams { get; set; }
            public int MatchedEdgeSeams { get; set; }
            internal int StandardPieces;
            public double CostScore { get; set; }
            public double FinalScore { get; set; }
            public string AlgorithmMode { get; set; } = "unknown";
            public string ModelSha256 { get; set; } = "not_reported";
            public int UpstreamInferenceCount { get; set; }
            public int RawAgentFeasibleCount { get; set; }
            public int RawAgentInfeasibleCount { get; set; }
            public int AcceptedServerCutCount { get; set; }
            public int CSharpRepairOperationCount { get; set; }
            public int WholePanelMergedCuts { get; set; }
            public int OpeningCrossingSeamCount { get; set; }
            public int FinalVerticalPairCount { get; set; }
            public double FinalMaximumVerticalSeamOffsetMm { get; set; }
            public int WallSlabProjectionCount { get; set; }
            public int RefinedSlabCount { get; set; }
            public int CoordinatedWallSlabProjectionCount { get; set; }
            public int EdgeExemptProjectionCount { get; set; }
            public int ConflictExemptProjectionCount { get; set; }
            public int SlabPanelCount { get; set; }
            public int TheoreticalMinimumSlabPanelCount { get; set; }
            public int ExtraSlabPanelCount { get; set; }
            public int BelowPreferredSlabPanelCount { get; set; }
            public double MaximumWallSlabOffsetMm { get; set; }
            public double MeanWallSlabOffsetMm { get; set; }
            public double MaximumBoundaryAwareWallSlabOffsetMm { get; set; }
            public Dictionary<string, int> SelectedSourceCounts { get; set; } = new Dictionary<string, int>();
        }

        public interface ISlicingAlgorithm
        {
            Task<P1AlgorithmResult> CalculateSegmentAsync(SafeSegmentData segmentData);
        }

        public interface ISchemeScoringStrategy
        {
            void Evaluate(SchemeData scheme, int minBolts, int maxBolts);
        }

        public class DrlSlicingAlgorithm : ISlicingAlgorithm
        {
            private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(SlicingConfig.HttpTimeoutSeconds) };
            private readonly Dictionary<string, P1AlgorithmResult> _dlActionCache = new Dictionary<string, P1AlgorithmResult>();
            private readonly string _apiEndpoint;
            private readonly string _requiredSelectedSource;
            private readonly string _expectedModelSha256;
            public bool StrictNoFallback { get; }
            public string ModeLabel { get; }

            public DrlSlicingAlgorithm(string apiEndpoint = null, string requiredSelectedSource = null,
                string expectedModelSha256 = null, bool strictNoFallback = false,
                string modeLabel = "生产模式（旧PPO/规则自动择优）")
            {
                _apiEndpoint = string.IsNullOrWhiteSpace(apiEndpoint) ? SlicingConfig.ApiEndpoint : apiEndpoint;
                _requiredSelectedSource = requiredSelectedSource;
                _expectedModelSha256 = expectedModelSha256;
                StrictNoFallback = strictNoFallback;
                ModeLabel = modeLabel;
            }

            public async Task<P1AlgorithmResult> CalculateSegmentAsync(SafeSegmentData segmentData)
            {
                int bevFingerprint = segmentData.bev_matrix != null && segmentData.bev_matrix.Count > 0
                    ? segmentData.bev_matrix.Take(16).Aggregate(0, (hash, val) => hash * 31 + val)
                    : 0;
                string cacheKey = $"seg_{segmentData.segment_id}_{Math.Round(segmentData.length, 1)}_{segmentData.max_limit}_{bevFingerprint}_{string.Join("_", segmentData.global_seams)}";
                if (SlicingConfig.EnableInferenceCache && _dlActionCache.TryGetValue(cacheKey, out var cachedResult))
                    return cachedResult;

                try
                {
                    if (string.IsNullOrWhiteSpace(segmentData.correlation_id))
                        segmentData.correlation_id = P1ContractBridge.CreateCorrelationId(segmentData.segment_id);
                    var content = new StringContent(segmentData.ToJsonString(), Encoding.UTF8, "application/json");
                    HttpResponseMessage response = await _httpClient.PostAsync(_apiEndpoint, content);
                    response.EnsureSuccessStatusCode();
                    string responseText = await response.Content.ReadAsStringAsync();
                    JObject responseJson = JObject.Parse(responseText);
                    if (!string.Equals((string)responseJson["status"], "success", StringComparison.Ordinal))
                        throw new InvalidDataException((string)responseJson["message"] ?? "Prediction service returned a non-success status.");

                    List<double> rawAgentCuts = responseJson["agent_raw_cut_points"] is JArray rawArray
                        ? rawArray.Values<double>().ToList()
                        : new List<double>();
                    List<double> selectedCuts = responseJson["cut_points"] is JArray selectedArray
                        ? selectedArray.Values<double>().ToList()
                        : new List<double>();
                    string selectedSource = (string)responseJson["selected_source"] ?? "legacy_or_unknown";
                    string responseCorrelationId = (string)responseJson["correlation_id"];
                    if (!string.Equals(responseCorrelationId, segmentData.correlation_id, StringComparison.Ordinal))
                        throw new InvalidDataException("Prediction correlation_id does not match the request.");
                    JObject inferenceProvenance = responseJson["provenance"] as JObject
                        ?? throw new InvalidDataException("Prediction response does not contain provenance.");
                    if (!string.Equals((string)inferenceProvenance["schema_id"],
                        "axisnetextr-inference-provenance", StringComparison.Ordinal))
                        throw new InvalidDataException("Prediction provenance schema_id is invalid.");
                    if (!string.Equals((string)inferenceProvenance["correlation_id"],
                        responseCorrelationId, StringComparison.Ordinal))
                        throw new InvalidDataException("Prediction provenance correlation_id does not match.");
                    if (!string.Equals((string)inferenceProvenance["selected_source"],
                        selectedSource, StringComparison.Ordinal))
                        throw new InvalidDataException("Prediction provenance selected_source does not match.");
                    if ((bool?)inferenceProvenance["model_loaded"] == true &&
                        string.IsNullOrWhiteSpace((string)inferenceProvenance["model_sha256"]))
                        throw new InvalidDataException("Loaded model provenance does not contain model_sha256.");
                    if (!string.IsNullOrWhiteSpace(_requiredSelectedSource) &&
                        !string.Equals(selectedSource, _requiredSelectedSource, StringComparison.Ordinal))
                        throw new InvalidDataException("Strict experiment mode rejected selected_source=" + selectedSource + ".");
                    if (!string.IsNullOrWhiteSpace(_expectedModelSha256) &&
                        !string.Equals((string)inferenceProvenance["model_sha256"], _expectedModelSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Strict experiment mode rejected an unexpected model SHA-256.");
                    P1AlgorithmResult result = await P1ContractBridge.ValidatePredictionAsync(
                        segmentData, rawAgentCuts, selectedCuts, selectedSource,
                        responseCorrelationId, inferenceProvenance, _httpClient);

                    if (SlicingConfig.EnableInferenceCache)
                    {
                        if (_dlActionCache.Count >= SlicingConfig.MaxCacheSize) _dlActionCache.Clear();
                        _dlActionCache[cacheKey] = result;
                    }
                    return result;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[P1/AI 接口异常] : {ex.Message}");
                    return P1AlgorithmResult.Failed(ex.Message);
                }
            }
        }

        public class DefaultScoringStrategy : ISchemeScoringStrategy
        {
            public void Evaluate(SchemeData sData, int minBolts, int maxBolts)
            {
                sData.OuterScore = (sData.OuterWallSeamCount == 0) ? 100.0 : 50.0;
                sData.WrapScore = (sData.ExposedInnerCount == 0) ? 100.0 : 0.0;

                sData.CostScore = (maxBolts == minBolts) ? 100.0 : 100.0 * (maxBolts - sData.BoltCount) / (maxBolts - minBolts);

                double maxLimit = sData.IsSpecialTransport ? 4200.0 : 2700.0;
                double sizeRewardScore = (sData.Modulus / maxLimit) * 100.0;

                int standardParts = sData.StandardPieces;
                int totalParts = sData.SlabCount + sData.WallCount;
                sData.StandardRate = totalParts > 0 ? (double)standardParts / totalParts * 100.0 : 0.0;

                double rawScore = (sizeRewardScore * 0.30) + (sData.StandardRate * 0.30) + (sData.CostScore * 0.10);
                rawScore=sData.EdgeSeams>0 ? rawScore+sData.AlignRate*.30 : rawScore/.70;
                sData.FinalScore = 75.0 + (rawScore * 0.25);

                if (sData.WrapScore == 0.0) sData.FinalScore = -1.0;
            }
        }

        public static class BimElementFactory
        {
            public static EbWallHole SafeCloneHole(EbWallHole origHole) => CloneOpening(origHole,origHole.OpeningWidth);
            internal static EbWallHole CloneOpening(EbWallHole origHole,double width)
            {
                // Apply dimensions while detached, before adding points. Public
                // setters then have no previous host geometry to regenerate.
                var newHole=new EbWallHole {
                    IsInitializing=true, IsDoor=origHole.IsDoor, OpeningWidth=width,
                    OpeningHeight=origHole.OpeningHeight,SillHeight=origHole.SillHeight,
                    WallThickness=origHole.WallThickness
                };
                foreach(var pt in origHole.ConPts)newHole.ConPts.Add(pt.EleCopy());
                newHole.IsInitializing=false;
                newHole.ColorIndex = origHole.ColorIndex;
                newHole.LayerId = origHole.LayerId;
                newHole.StyleIndex = origHole.StyleIndex;
                return newHole;
            }

            public static void SetPrivateFieldSafe(object obj, string fieldName, object value)
            {
                try
                {
                    var field = obj.GetType().GetField(fieldName, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (field != null) field.SetValue(obj, value);
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("构件属性 "+fieldName+" 未更新。"+ex.Message); }
            }
        }

        public partial class ModularSlicingPipeline
        {
            public double? ConstructionLapWidthMm { get; set; }
            public double? ConstructionLapDepthMm { get; set; }
            public double? ConstructionParapetHeightMm { get; set; }
            public bool PreferWholePanels { get; set; }
            public List<SlicingFloorConstruction> FloorConstruction { get; set; } = new List<SlicingFloorConstruction>();
            private readonly Dictionary<string,Tuple<DbPt,DbPt>> layoutAxes=new Dictionary<string,Tuple<DbPt,DbPt>>();
            private List<EbWallPanel> roofContextWalls=new List<EbWallPanel>();
            private List<EbWallHole> nodePlanningHoles=new List<EbWallHole>();
            private void ResolveLayoutAxes(List<EbWallPanel> walls)
            {
                layoutAxes.Clear();
                foreach(var wall in walls.Where(w=>!string.IsNullOrEmpty(w.ArrangementSchemeId)))
                {
                    var points=new[]{wall.ConPts[0],wall.ConPts[1]};
                    for(int end=0;end<2;end++)
                    {
                        var candidates=new List<DbPt>();
                        foreach(var other in walls.Where(w=>w!=wall&&Math.Abs(w.BotBaseElev-wall.BotBaseElev)<1))
                        {
                            var intersection=GetIntersection(wall.ConPts[0],wall.ConPts[1],other.ConPts[0],other.ConPts[1]);
                            if(intersection==null)continue;
                            if(GMath.Distance2D(points[end],intersection)<=Math.Max(wall.Thickness,other.Thickness)/2+10&&
                               PointToLineDistance(intersection,other.ConPts[0],other.ConPts[1])<=other.Thickness/2+10)candidates.Add(intersection);
                        }
                        if(candidates.Count>0)points[end]=candidates.OrderBy(x=>GMath.Distance2D(x,points[end])).First();
                    }
                    layoutAxes[wall.UniqueId]=Tuple.Create(points[0],points[1]);
                }
            }
            private EbWallPanel ConstructionFor(EbWallPanel original,List<EbWallPanel> floorWalls,bool outer,bool ground,bool roof)
            {
                var result=(EbWallPanel)original.EleCopy(true);
                if(ConstructionLapWidthMm.HasValue)result.LapWidth=ConstructionLapWidthMm.Value;
                if(ConstructionLapDepthMm.HasValue)result.LapDepth=ConstructionLapDepthMm.Value;
                if(ConstructionParapetHeightMm.HasValue)result.ParapetWallHeight=ConstructionParapetHeightMm.Value;
                var floor=FloorConstruction.FirstOrDefault(f=>Math.Abs(f.ElevationMm-original.BotBaseElev)<0.51);
                if(floor!=null){floor.Validate();result.LapWidth=floor.LapWidthMm;result.LapDepth=floor.LapDepthMm;result.ParapetWallHeight=floor.ParapetHeightMm;}
                if(floor?.OverrideRabbets==true)
                {result.RabbetTopWidth=floor.RabbetTopWidth;result.RabbetBottomWidth=floor.RabbetBottomWidth;result.RabbetDepth=floor.RabbetDepth;result.BottomRabbetTopWidth=floor.BottomRabbetTopWidth;result.BottomRabbetBottomWidth=floor.BottomRabbetBottomWidth;result.BottomRabbetDepth=floor.BottomRabbetDepth;}
                if(outer)
                {
                    var a=GetAxisStart(original);var b=GetAxisEnd(original);var d=GetDir(a,b);double offset=original.Thickness/2+100;
                    var left=new DbPt((a.X+b.X)/2-d.Y*offset,(a.Y+b.Y)/2+d.X*offset,a.Z);
                    var right=new DbPt((a.X+b.X)/2+d.Y*offset,(a.Y+b.Y)/2-d.X*offset,a.Z);
                    bool le=IsPointExposed(left,floorWalls),re=IsPointExposed(right,floorWalls);
                    if(le==re)throw new InvalidOperationException("无法确定墙板内外侧，请检查本层墙体闭合与节点连接。墙ID："+original.UniqueId);
                    result.NotchSide=le?NotchSideType.右侧:NotchSideType.左侧;
                }
                result.HasNotch=outer;result.HasParapetWall=outer&&roof;result.HasRabbet=outer&&!roof;
                result.HasBottomRabbet=outer&&!ground;
                if(outer&&((!roof&&(result.LapWidth+Math.Max(result.RabbetTopWidth,result.RabbetBottomWidth)>=original.Thickness||result.RabbetDepth>=original.TopBaseElev-original.BotBaseElev))
                    ||(!ground&&(Math.Max(result.BottomRabbetTopWidth,result.BottomRabbetBottomWidth)>=original.Thickness||result.BottomRabbetDepth>=original.TopBaseElev-original.BotBaseElev))))
                    throw new InvalidOperationException("企口尺寸不适用于当前墙厚或墙高。墙ID："+original.UniqueId);
                if(!outer&&!string.IsNullOrEmpty(original.ArrangementSchemeId))result.TopBaseElev=original.TopBaseElev-result.LapDepth;
                if(result.LapWidth<=0||result.LapDepth<=0||result.LapDepth>=original.TopBaseElev-original.BotBaseElev||
                   (outer&&result.LapWidth+(roof?0:result.RabbetTopWidth)>=original.Thickness))
                    throw new InvalidOperationException("墙板搭接与企口尺寸不适用于当前厚度或层高。墙ID："+original.UniqueId);
                return result;
            }

            private double WallJunctionGap => _algorithm is ExperimentReplay1 ? ExperimentReplay1.CornerGap : SlicingConfig.CornerGap;

            private int ValidateNodeBreaks(IEnumerable<EbWallPanel> panels,List<EbWallPanel> originals)
            {
                int checkedNodes=0;
                foreach(var panel in panels)
                {
                    var a=panel.ConPts[0];var b=panel.ConPts[1];var dir=GetDir(a,b);double length=GMath.Distance2D(a,b);
                    foreach(var other in originals.Where(w=>Math.Abs(w.BotBaseElev-panel.BotBaseElev)<1))
                    {
                        var oa=GetAxisStart(other);var ob=GetAxisEnd(other);var od=GetDir(oa,ob);
                        if(Math.Abs(dir.X*od.X+dir.Y*od.Y)>0.5)continue;
                        var point=GetIntersection(a,b,oa,ob);if(point==null)continue;
                        double position=ProjectLength(a,dir,point),otherPosition=ProjectLength(oa,od,point);
                        if(otherPosition < -10||otherPosition>GMath.Distance2D(oa,ob)+10)continue;
                        double endZone=panel.Thickness/2+WallJunctionGap+1;
                        if(position>endZone&&position<length-endZone)
                            throw new InvalidOperationException("T/L 节点校验失败：生成墙板仍跨越交接节点。墙板 "+panel.UniqueId+"，相交墙 "+other.UniqueId);
                        if(position>=-endZone&&position<=length+endZone)checkedNodes++;
                    }
                }
                return checkedNodes;
            }

            private Document doc;
            private UserInterface ui;
            private readonly ISlicingAlgorithm _algorithm;
            private readonly ISchemeScoringStrategy _scoringStrategy;

            /// <summary>最后一次拆分的统计数据（供导出用）</summary>
            public SchemeData LastSchemeData { get; private set; }

            public ModularSlicingPipeline(Document document, UserInterface userInterface, ISlicingAlgorithm algorithm, ISchemeScoringStrategy scoringStrategy)
            {
                doc = document;
                ui = userInterface;
                _algorithm = algorithm;
                _scoringStrategy = scoringStrategy;
            }

            public async Task<(string Report, Action ApplyModifications)> ExecuteRankedSchemesAsync(
                bool isSpecialTransport, double totalVertGap, double totalSlabGap,
                string steelGrade, double steelPricePerKg, double distanceKm,
                string region = "datong", bool directExistingModel = false)
            {
                View activeView = doc.ActiveView2D ?? doc.ActiveView3D;
                Stage("读取并核对模型");
                if (activeView == null) return ("请打开一个楼层平面或三维视图。", null);

                HashSet<string> layoutSelectedIds;
                string layoutReason, layoutConfirmationToken;
                if (!StructuralLayoutHost.TryGetSlicingInput(doc, directExistingModel, out layoutSelectedIds, out layoutConfirmationToken, out layoutReason))
                    return ("划分输入尚未就绪：\n" + layoutReason, null);
                BatchPreparation?.RequireToken(layoutConfirmationToken);


                double halfVertGap = totalVertGap / 2.0;
                double halfSlabGap = totalSlabGap / 2.0;

                List<EbSlab> originalSlabs = new List<EbSlab>();
                List<EbWallPanel> originalWalls = new List<EbWallPanel>();
                List<EbWallHole> originalHoles = new List<EbWallHole>();
                List<DbElement> originalAxes = new List<DbElement>();
                Dictionary<DbElement, string> originalToViewId = new Dictionary<DbElement, string>();

                if(BatchPreparation?.Walls!=null)
                {
                    originalWalls=new List<EbWallPanel>(BatchPreparation.Walls);originalSlabs=new List<EbSlab>(BatchPreparation.Slabs);
                    originalHoles=new List<EbWallHole>(BatchPreparation.Holes);originalAxes=new List<DbElement>(BatchPreparation.Axes);
                    originalToViewId=new Dictionary<DbElement,string>(BatchPreparation.Views);
                }
                else
                {
                List<View> allValidViews = new List<View>();
                var floorViews = doc.GetViews(ViewFilter.FloorView);
                if (floorViews != null && floorViews.Count > 0)
                {
                    foreach (var fvEle in floorViews) { View v = doc.GetViewByUniqueId(fvEle.UniqueId); if (v != null) allValidViews.Add(v); }
                }
                if (activeView != null && !allValidViews.Any(v => v.UniqueId == activeView.UniqueId))
                    allValidViews.Add(activeView);
                if (allValidViews.Count == 0 && activeView != null) allValidViews.Add(activeView);

                HashSet<string> processedUids = new HashSet<string>();
                foreach (View v in allValidViews)
                {
                    foreach (DbElement ele in doc.GetElements(v))
                    {
                        if (processedUids.Contains(ele.UniqueId)) continue;
                        processedUids.Add(ele.UniqueId);
                        if (ele is EbSlab slab) { originalSlabs.Add(slab); originalToViewId[ele] = v.UniqueId; }
                        else if (ele is EbWallPanel wp && wp.ConPts != null && wp.ConPts.Count >= 2 && wp.WallLength >= 100.0) { originalWalls.Add(wp); originalToViewId[ele] = v.UniqueId; }
                        else if (ele is EbWallHole hole && hole.ConPts != null) { originalHoles.Add(hole); originalToViewId[ele] = v.UniqueId; }
                        else if (ele.GetType().Name.Contains("Axis") && ele.ConPts != null && ele.ConPts.Count >= 2) { originalAxes.Add(ele); originalToViewId[ele] = v.UniqueId; }
                    }
                }

                // Layout selection filters the slicing input, never deletes excluded source elements.
                var layoutExcludedWalls = originalWalls.Where(w => !layoutSelectedIds.Contains(w.UniqueId)).ToList();
                originalWalls = originalWalls.Where(w => layoutSelectedIds.Contains(w.UniqueId)).ToList();
                originalSlabs = originalSlabs.Where(w => layoutSelectedIds.Contains(w.UniqueId)).ToList();
                Func<EbWallPanel, EbWallHole, bool> layoutHoleCrossesWall = (w, h) =>
                    h.ConPts.Count >= 2 && Math.Abs(w.BotBaseElev - h.ConPts[0].Z) < 500.0 && w.EleArea.IfCross(h.EleArea);
                if (originalHoles.Any(h => originalWalls.Any(w => layoutHoleCrossesWall(w, h)) &&
                    layoutExcludedWalls.Any(w => layoutHoleCrossesWall(w, h))))
                    return ("同一洞口同时关联纳入与排除的墙体，请先在结构布置中核对这些墙体的选择。", null);
                originalHoles = originalHoles.Where(h => layoutSelectedIds.Contains(h.UniqueId) &&
                    originalWalls.Any(w => layoutHoleCrossesWall(w, h))).ToList();
                if(BatchPreparation!=null){BatchPreparation.Walls=new List<EbWallPanel>(originalWalls);BatchPreparation.Slabs=new List<EbSlab>(originalSlabs);
                    BatchPreparation.Holes=new List<EbWallHole>(originalHoles);BatchPreparation.Axes=new List<DbElement>(originalAxes);
                    BatchPreparation.Views=new Dictionary<DbElement,string>(originalToViewId);}
                }
                var layoutRebuiltHoleIds = new HashSet<string>();

                if (originalSlabs.Count == 0 && originalWalls.Count == 0) return ("未找到宏观骨架。", null);

                if (_algorithm is P5C2PrescribedAlgorithm p5c2Algorithm)
                    p5c2Algorithm.ValidateCurrentModel(originalWalls, originalSlabs);
                else if (_algorithm is P5C3PrescribedAlgorithm p5c3Algorithm)
                    p5c3Algorithm.ValidateCurrentModel(originalWalls, originalSlabs);

                Stage("准备建筑关系与构造");
                ResolveLayoutAxes(originalWalls);
                roofContextWalls=originalWalls;
                nodePlanningHoles=originalHoles;
                HashSet<string> outerWallIds = DetectOuterWalls(originalWalls);

                List<double> elevations = new List<double>();
                foreach (var w in originalWalls) { double elev = Math.Round(w.BotBaseElev, 0); if (!elevations.Any(e => Math.Abs(e - elev) < 500.0)) elevations.Add(elev); }
                elevations.Sort();

                // === 跨楼层 WallStack 构建 + 切点求解（替换逐墙 DRL） ===
                var wallStacks = BatchPreparation?.Stacks;
                if(wallStacks==null){wallStacks=BuildWallStacks(originalWalls);ResolveCutPoints(wallStacks, originalHoles);
                    if(BatchPreparation!=null)BatchPreparation.Stacks=wallStacks;}

                // P5-C1：只读建立整栋建筑关系图，不修改任何构件或切点。
                BuildingCoordinationGraphAudit.Result coordinationGraph = null;
                string coordinationGraphError = null;
                try
                {
                    coordinationGraph = BatchPreparation?.Graph ?? BuildingCoordinationGraphAudit.BuildAndWrite(
                        originalWalls, originalSlabs, originalHoles, wallStacks, originalToViewId);
                    if(BatchPreparation!=null&&coordinationGraph.IntegrityPassed)BatchPreparation.Graph=coordinationGraph;
                }
                catch (Exception ex)
                {
                    coordinationGraphError = ex.Message;
                    System.Diagnostics.Debug.WriteLine("[P5-C1 graph audit failed] " + ex);
                }
                if (_algorithm is P5C3OnlineAgentAlgorithm liveAgent && !liveAgent.IsMilp)
                {
                    if (coordinationGraph == null || !coordinationGraph.IntegrityPassed)
                        throw new InvalidOperationException("Current building graph failed integrity checks; live P5-C3 inference was not executed.");
                    Stage("整栋服务请求（含候选准备、推理与楼板协调）");
                    await liveAgent.PrepareAsync(coordinationGraph.AuditPath, isSpecialTransport ? 4200.0 : 2700.0);
                    Stage("节点方向与洞口协调");
                }

                // wallUid → 该墙所属 WallStack 的候选切点位置（距 AxisStart）
                var wallCutLookup = new Dictionary<string, List<double>>();
                foreach (var ws in wallStacks)
                {
                    var cutPositions = ws.CandidateCuts
                        .Select(c => c.Position).Distinct().OrderBy(x => x).ToList();
                    foreach (var pw in ws.PhysicalWalls)
                        wallCutLookup[pw.UniqueId] = cutPositions;
                }

                // 单方案模式：运输方式由用户选择，其余参数固定
                double maxAllowableWidth = isSpecialTransport ? 4200.0 : 2700.0;
                double currentModulus = maxAllowableWidth;
                double currentSlabOffset = 0.0;

                SchemeData sData = new SchemeData
                {
                    OriginalIndex = 0,
                    IsSpecialTransport = isSpecialTransport,
                    Modulus = currentModulus,
                    SlabOffset = currentSlabOffset,
                    OuterWallSeamCount = 0
                };
                if (_algorithm is ExperimentReplay1)
                    sData.AlgorithmMode = ExperimentReplay1.Label;
                else if (_algorithm is DrlSlicingAlgorithm configuredAlgorithm)
                    sData.AlgorithmMode = configuredAlgorithm.ModeLabel;
                else if (_algorithm is P5C2PrescribedAlgorithm)
                    sData.AlgorithmMode = P5C2PrescribedAlgorithm.ModeLabel;
                else if (_algorithm is P5C3PrescribedAlgorithm)
                {
                    sData.AlgorithmMode = P5C3PrescribedAlgorithm.ModeLabel;
                    sData.ModelSha256 = P5C3PrescribedAlgorithm.ExpectedModelSha256;
                }
                else if (_algorithm is P5C3OnlineAgentAlgorithm onlineAgent)
                {
                    sData.AlgorithmMode = onlineAgent.AlgorithmLabel;
                    sData.ModelSha256 = onlineAgent.ModelSha256;
                    sData.WallSlabProjectionCount = onlineAgent.WallSlabProjectionCount;
                    sData.RefinedSlabCount = onlineAgent.RefinedSlabCount;
                    sData.CoordinatedWallSlabProjectionCount = onlineAgent.CoordinatedWallSlabProjectionCount;
                    sData.EdgeExemptProjectionCount = onlineAgent.EdgeExemptProjectionCount;
                    sData.ConflictExemptProjectionCount = onlineAgent.ConflictExemptProjectionCount;
                    sData.SlabPanelCount = onlineAgent.SlabPanelCount;
                    sData.TheoreticalMinimumSlabPanelCount = onlineAgent.TheoreticalMinimumSlabPanelCount;
                    sData.ExtraSlabPanelCount = onlineAgent.ExtraSlabPanelCount;
                    sData.BelowPreferredSlabPanelCount = onlineAgent.BelowPreferredSlabPanelCount;
                    sData.MaximumWallSlabOffsetMm = onlineAgent.MaximumWallSlabOffsetMm;
                    sData.MeanWallSlabOffsetMm = onlineAgent.MeanWallSlabOffsetMm;
                    sData.MaximumBoundaryAwareWallSlabOffsetMm = onlineAgent.MaximumBoundaryAwareWallSlabOffsetMm;
                }
                foreach (var axis in originalAxes) { sData.ElementsWithView.Add(new Tuple<DbElement, string>(axis.EleCopy(true), originalToViewId[axis])); }

                    // ============================================================
                    // Block A: Pass 1 — 收集所有墙面的刚性切点 + 禁切区
                    // ============================================================
                    List<WallPass1Result> allPass1Results = new List<WallPass1Result>();
                    bool specialTransport = sData.IsSpecialTransport;
                    double maxAllowWidth = specialTransport ? 4200.0 : 2700.0;

                    var preparedFloors=elevations.ToDictionary(e=>e,e=>PreSplitMacroWalls(originalWalls.Where(w=>Math.Abs(w.BotBaseElev-e)<500.0).ToList()));
                    var nodePlan=PlanNodeDirections(preparedFloors,outerWallIds,maxAllowWidth,totalVertGap);
                    Stage("生成墙板与提交校验");
                    foreach (double currentElev in elevations)
                    {
                        var floorWalls = originalWalls.Where(w => Math.Abs(w.BotBaseElev - currentElev) < 500.0).ToList();
                        var floorHoles = originalHoles.Where(h => Math.Abs(h.ConPts[0].Z - currentElev) < 500.0).ToList();

                        List<Tuple<EbWallPanel, EbWallPanel>> preSplitFloorWalls = preparedFloors[currentElev];

                        foreach (var tupleWall in preSplitFloorWalls)
                        {
                            EbWallPanel wall = tupleWall.Item1;
                            EbWallPanel origMacroWall = tupleWall.Item2;
                            bool thisIsOuter = outerWallIds.Contains(origMacroWall.UniqueId);
                            var segmentConstruction=ConstructionFor(origMacroWall,floorWalls,thisIsOuter,
                                Math.Abs(origMacroWall.BotBaseElev-elevations[0])<1,
                                !HasUpperCoverage(wall,origMacroWall,originalWalls));

                            DbPt rawStart = wall.ConPts[0]; DbPt rawEnd = wall.ConPts[1];
                            DbPt wDir = GetDir(rawStart, rawEnd);
                            var adjustments = nodePlan[wall.UniqueId];
                            double startAdjust=adjustments.Item1, endAdjust=adjustments.Item2;
                            DbPt physStart = new DbPt(rawStart.X - wDir.X * startAdjust, rawStart.Y - wDir.Y * startAdjust, wall.BotBaseElev);
                            DbPt physEnd = new DbPt(rawEnd.X + wDir.X * endAdjust, rawEnd.Y + wDir.Y * endAdjust, wall.BotBaseElev);
                            double physLen = GMath.Distance2D(physStart, physEnd);

                            if (physLen < SlicingConfig.MinWallWidth-SlicingConfig.P1GeometryToleranceMm) throw new InvalidOperationException("节点方向选择后墙肢不足900 mm，候选拒绝，未删除墙体："+origMacroWall.UniqueId);

                            if (!thisIsOuter)
                            {
                                var currentFloorOriginals = originalWalls.Where(w => Math.Abs(w.BotBaseElev - wall.BotBaseElev) < 500.0).ToList();
                                if (IsPointExposed(physStart, currentFloorOriginals) || IsPointExposed(physEnd, currentFloorOriginals)) sData.ExposedInnerCount++;
                            }

                            // ==============================================================
                            // 🔥 终极工程规则引擎 (门窗墙肢力学禁区 + 运输模式智能包裹)
                            // ==============================================================
                            List<double> rigidCuts = new List<double> { 0.0, physLen };
                            List<Tuple<double, double>> forbiddenZones = new List<Tuple<double, double>>();

                            // 1. 处理门窗洞口：中线强制切分 vs 禁切区包裹
                            foreach (EbWallHole origHole in floorHoles)
                            {
                                if (wall.EleArea.IfCross(origHole.EleArea))
                                {
                                    DbPt holeMid = new DbPt((origHole.ConPts[0].X + origHole.ConPts[1].X) / 2.0, (origHole.ConPts[0].Y + origHole.ConPts[1].Y) / 2.0, origHole.ConPts[0].Z);
                                    double holeProj = ProjectLength(physStart, wDir, holeMid);
                                    double hWidth = origHole.OpeningWidth;
                                    double hStart = holeProj - hWidth / 2.0;
                                    double hEnd = holeProj + hWidth / 2.0;

                                    bool mustCenterCut = false;
                                    if (hWidth + 800.0 > maxAllowWidth) mustCenterCut = true;

                                    if (mustCenterCut && !(_algorithm is P5C3OnlineAgentAlgorithm))
                                    {
                                        if (holeProj >= SlicingConfig.MinWallWidth && holeProj <= physLen - SlicingConfig.MinWallWidth)
                                            rigidCuts.Add(Math.Round(holeProj / 10.0) * 10.0);
                                        forbiddenZones.Add(new Tuple<double, double>(hStart - 400.0, hEnd + 400.0));
                                    }
                                    else
                                    {
                                        forbiddenZones.Add(new Tuple<double, double>(hStart - 400.0, hEnd + 400.0));
                                    }
                                }
                            }

                            // 2. 继承 WallStack (T/L交接)
                            if (!(_algorithm is P5C3OnlineAgentAlgorithm) &&
                                wallCutLookup.TryGetValue(origMacroWall.UniqueId, out var stackCuts))
                            {
                                foreach (double c in stackCuts)
                                {
                                    if (c >= SlicingConfig.MinWallWidth && c <= physLen - SlicingConfig.MinWallWidth)
                                    {
                                        if (!forbiddenZones.Any(fz => c > fz.Item1 && c < fz.Item2)) rigidCuts.Add(c);
                                    }
                                }
                            }

                            rigidCuts = rigidCuts.Distinct().OrderBy(x => x).ToList();

                            // 3. 抹杀过近的碎片
                            List<double> cleanRigidCuts = new List<double> { rigidCuts[0] };
                            for (int i = 1; i < rigidCuts.Count; i++)
                            {
                                if (rigidCuts[i] - cleanRigidCuts.Last() >= SlicingConfig.MinWallWidth || i == rigidCuts.Count - 1)
                                    cleanRigidCuts.Add(rigidCuts[i]);
                            }
                            cleanRigidCuts = cleanRigidCuts.Distinct().OrderBy(x => x).ToList();

                            // ★ 存入 Pass1 结果，不做等距均分
                            allPass1Results.Add(new WallPass1Result
                            {
                                Construction=segmentConstruction,
                                Wall = wall,
                                OrigMacroWall = origMacroWall,
                                OrigMacroWallId = origMacroWall.UniqueId,
                                IsOuter = thisIsOuter,
                                CurrentElev = currentElev,
                                PhysStart = physStart,
                                PhysEnd = physEnd,
                                WallDir = wDir,
                                PhysLen = physLen,
                                CleanRigidCuts = cleanRigidCuts,
                                ForbiddenZones = forbiddenZones,
                            });
                        }
                    }

                    // ============================================================
                    // Block B: 全局模具优化 —— 选出最优模数 + WallStack 统一切点
                    // ============================================================
                    if (_algorithm is P5C3OnlineAgentAlgorithm milpAgent && milpAgent.IsMilp)
                    {
                        Stage("MILP接缝与资源联合优化");
                        await PrepareMilpModel(milpAgent,allPass1Results,originalSlabs,originalHoles,totalVertGap,totalSlabGap,maxAllowWidth);
                        sData.ModelSha256=milpAgent.ModelSha256;
                    }
                    double optimalModulus = FindOptimalModulus(wallStacks, maxAllowWidth);
                    sData.Modulus = optimalModulus;
                    var stackCutLookup = ComputeWallStackCuts(wallStacks, optimalModulus, maxAllowWidth);

                    // ============================================================
                    // Block C: Pass 2 —— 用 WallStack 对齐切点拆分所有墙段
                    // ============================================================
                    int totalSeamsCount = 0;
                    if(BatchPreparation==null)openingPlanCache.Clear();
                    coordinatedOpeningCuts=PlanIntactOpeningCuts(allPass1Results.Select(p=>new WholePanelRow {
                        Wall=p.Wall, OriginalUid=p.OrigMacroWallId, Start=p.PhysStart, Direction=p.WallDir,
                        Length=p.PhysLen, Mandatory=p.CleanRigidCuts,
                        Holes=originalHoles.Where(h=>OpeningBelongsToWall(h,p.Wall)).ToList()
                    }).ToList(),maxAllowWidth);
                    var wallSeams=new List<RuleSlabPartition.WallSeam>();
                    var finalWallCutRecords = new List<FinalWallCutRecord>();
                    var elevGroups = allPass1Results.GroupBy(r => Math.Round(r.CurrentElev / 500.0) * 500.0);

                    foreach (var elevGroup in elevGroups)
                    {
                        double currentElev = elevGroup.Key;
                        var floorHoles = originalHoles.Where(h => Math.Abs(h.ConPts[0].Z - currentElev) < 500.0).ToList();

                        foreach (var pass1 in elevGroup)
                        {
                            // 刚性切点基准（不含 WallStack 对齐点）
                            var mergedCuts = new List<double>(pass1.CleanRigidCuts);

                            // WallStack 对齐切点作为 AI 柔性参考，不混入刚性池
                            List<double> softSeams = new List<double>();
                            var wallStack = wallStacks.FirstOrDefault(
                                s => s.PhysicalWalls.Any(pw => pw.UniqueId == pass1.OrigMacroWallId));
                            if (stackCutLookup.TryGetValue(pass1.OrigMacroWallId, out var axisCuts))
                            {
                                double axisOffset = wallStack != null ? ProjectLength(wallStack.AxisStart, wallStack.Direction, pass1.PhysStart) : 0.0;
                                foreach (double c in axisCuts)
                                {
                                    double local = c - axisOffset;
                                    if (local > 10.0 && local < pass1.PhysLen - 10.0)
                                        softSeams.Add(Math.Round(local / 10.0) * 10.0);
                                }
                            }
                            softSeams = softSeams.Distinct().OrderBy(x => x).ToList();
                            mergedCuts = mergedCuts.Distinct().OrderBy(x => x).ToList();

                            // AI 混合决策引擎：刚性点 + 柔性对齐参考 → AI 多目标对缝寻优
                            var intersectingHoles = floorHoles
                                .Where(h => OpeningBelongsToWall(h,pass1.Wall))
                                .ToList();

                            var floorWalls = elevGroup.Select(p => p.Wall).ToList();

                            // 所有墙段都经过最终 P1 验证；短墙也不能绕过契约门。
                            List<double> compCuts = await ApplyModulusSplitsAsync(
                                    mergedCuts, pass1.ForbiddenZones,
                                    pass1.PhysLen, optimalModulus, maxAllowWidth,
                                    _algorithm, sData, softSeams,
                                    pass1.Wall, pass1.PhysStart, pass1.PhysEnd, intersectingHoles, floorWalls,
                                    pass1.OrigMacroWall, wallStack, currentElev,
                                    steelPricePerKg, distanceKm, region);

                            sData.OpeningCrossingSeamCount+=OpeningCutCount(compCuts,pass1.PhysStart,pass1.WallDir,intersectingHoles);
                            finalWallCutRecords.Add(new FinalWallCutRecord
                            {
                                OriginalWallUid = pass1.OrigMacroWallId,
                                PhysicalStart = pass1.PhysStart,
                                Direction = pass1.WallDir,
                                CutBoundariesMm = new List<double>(compCuts),
                            });

                            foreach (double cut in compCuts)
                            {
                                if (cut > 0.1 && cut < pass1.PhysLen - 0.1)
                                    wallSeams.Add(new RuleSlabPartition.WallSeam {
                                        Floor=originalToViewId[pass1.OrigMacroWall],Thickness=pass1.Wall.Thickness,
                                        X=pass1.PhysStart.X+pass1.WallDir.X*cut, Y=pass1.PhysStart.Y+pass1.WallDir.Y*cut,
                                        DirX=pass1.WallDir.X,DirY=pass1.WallDir.Y });
                            }

                            foreach (EbWallHole origHole in floorHoles)
                            {
                                if (pass1.Wall.EleArea.IfCross(origHole.EleArea))
                                {
                                    DbPt holeMid = new DbPt((origHole.ConPts[0].X + origHole.ConPts[1].X) / 2.0, (origHole.ConPts[0].Y + origHole.ConPts[1].Y) / 2.0, origHole.ConPts[0].Z);
                                    double holeProj = ProjectLength(pass1.PhysStart, pass1.WallDir, holeMid);
                                    double hStart = holeProj - origHole.OpeningWidth / 2.0;
                                    double hEnd = holeProj + origHole.OpeningWidth / 2.0;

                                    List<double> holeCuts = new List<double> { hStart };
                                    foreach (double cut in compCuts) { if (cut > hStart + 1.0 && cut < hEnd - 1.0) holeCuts.Add(cut); }
                                    holeCuts.Add(hEnd);

                                    for (int i = 0; i < holeCuts.Count - 1; i++)
                                    {
                                        double nSt = holeCuts[i]; double nEd = holeCuts[i + 1];
                                        double hOffsetStart = (i == 0) ? 0.0 : halfVertGap;
                                        double hOffsetEnd = (i == holeCuts.Count - 2) ? 0.0 : halfVertGap;
                                        double actualNSt = nSt + hOffsetStart;
                                        double actualNEd = nEd - hOffsetEnd;
                                        double displayWidth = actualNEd - actualNSt;
                                        if (displayWidth <= 10.0) continue;

                                        EbWallHole splitHole = BimElementFactory.CloneOpening(origHole,displayWidth);
                                        DbPt preciseStPt = new DbPt(pass1.PhysStart.X + pass1.WallDir.X * actualNSt, pass1.PhysStart.Y + pass1.WallDir.Y * actualNSt, origHole.ConPts[0].Z);
                                        DbPt preciseEdPt = new DbPt(pass1.PhysStart.X + pass1.WallDir.X * actualNEd, pass1.PhysStart.Y + pass1.WallDir.Y * actualNEd, origHole.ConPts[0].Z);
                                        splitHole.ConPts[0] = preciseStPt; splitHole.ConPts[1] = preciseEdPt;
                                        if (splitHole.ConPts.Count > 2) splitHole.ConPts[2] = new DbPt((preciseStPt.X + preciseEdPt.X) / 2.0, (preciseStPt.Y + preciseEdPt.Y) / 2.0, origHole.ConPts[0].Z);
                                        sData.ElementsWithView.Add(new Tuple<DbElement, string>(splitHole, originalToViewId[origHole]));
                                        sData.HoleCount++;
                                        layoutRebuiltHoleIds.Add(origHole.UniqueId);
                                    }
                                }
                            }

                            for (int i = 0; i < compCuts.Count - 1; i++)
                            {
                                double sLen = compCuts[i]; double eLen = compCuts[i + 1];
                                if (eLen - sLen < 100.0) continue;
                                var construction=pass1.Construction;
                                double rawWallLen=RuleSlabPartition.PieceWidth(compCuts,i,totalVertGap);
                                if(Math.Abs(eLen-sLen-sData.Modulus)<1e-6)sData.StandardPieces++;
                                string wKey=$"{rawWallLen:0.##} × {construction.TopBaseElev-pass1.Wall.BotBaseElev:0.##} × {pass1.Wall.Thickness:0.##} mm";
                                if (sData.WallStats.ContainsKey(wKey)) sData.WallStats[wKey]++; else sData.WallStats[wKey] = 1;

                                if (i > 0)
                                {
                                    totalSeamsCount++;
                                    if (pass1.IsOuter) sData.OuterWallSeamCount++;
                                }

                                double offsetCutStart = (i == 0) ? 0.0 : halfVertGap;
                                double offsetCutEnd = (i == compCuts.Count - 2) ? 0.0 : halfVertGap;
                                DbPt pS = new DbPt(pass1.PhysStart.X + pass1.WallDir.X * (sLen + offsetCutStart), pass1.PhysStart.Y + pass1.WallDir.Y * (sLen + offsetCutStart), pass1.Wall.BotBaseElev);
                                DbPt pE = new DbPt(pass1.PhysStart.X + pass1.WallDir.X * (eLen - offsetCutEnd), pass1.PhysStart.Y + pass1.WallDir.Y * (eLen - offsetCutEnd), pass1.Wall.BotBaseElev);

                                bool shouldHaveBottomRabbet=construction.HasBottomRabbet;

                                EbWallPanel smallWall = new EbWallPanel(pS, pE, pass1.Wall.BotBaseElev, construction.TopBaseElev, construction.HasNotch)
                                { ArrangementSchemeId = pass1.OrigMacroWall.ArrangementSchemeId, ArrangementMemberId = pass1.OrigMacroWall.ArrangementMemberId, ArchitecturalSourceIds = pass1.OrigMacroWall.ArchitecturalSourceIds, Thickness = pass1.Wall.Thickness, IsPrefab = pass1.OrigMacroWall.IsPrefab, MaterialStrength = pass1.OrigMacroWall.MaterialStrength, SeismicGrade = pass1.OrigMacroWall.SeismicGrade, WallCategory = pass1.OrigMacroWall.WallCategory, NotchSide = construction.NotchSide, LapWidth = construction.LapWidth, LapDepth = construction.LapDepth, HasParapetWall = construction.HasParapetWall, ParapetWallHeight = construction.ParapetWallHeight, HasRabbet = construction.HasRabbet, RabbetTopWidth = construction.RabbetTopWidth, RabbetBottomWidth = construction.RabbetBottomWidth, RabbetDepth = construction.RabbetDepth, HasBottomRabbet = shouldHaveBottomRabbet, BottomRabbetTopWidth = construction.BottomRabbetTopWidth, BottomRabbetBottomWidth = construction.BottomRabbetBottomWidth, BottomRabbetDepth = construction.BottomRabbetDepth, VerticalRebarDia = pass1.OrigMacroWall.VerticalRebarDia, VerticalRebarSpacing = pass1.OrigMacroWall.VerticalRebarSpacing, HorizontalRebarDia = pass1.OrigMacroWall.HorizontalRebarDia, HorizontalRebarSpacing = pass1.OrigMacroWall.HorizontalRebarSpacing, BoundaryRebarDia = pass1.OrigMacroWall.BoundaryRebarDia, BoundaryRebarCount = pass1.OrigMacroWall.BoundaryRebarCount, StirrupDia = pass1.OrigMacroWall.StirrupDia, StirrupSpacing = pass1.OrigMacroWall.StirrupSpacing };
                                string wallSegmentId = StructuralModelGate.BuildStableSegmentId("wall", pass1.OrigMacroWall.UniqueId, sLen, eLen);
                                StructuralElementIdentity.StampWall(smallWall, pass1.OrigMacroWall.UniqueId, wallSegmentId);
                                sData.ElementsWithView.Add(new Tuple<DbElement, string>(smallWall, originalToViewId[pass1.OrigMacroWall]));
                                sData.WallCount++;
                            }
                        }
                    }

                    Stage("等待最终 P1 校验");
                    if(ValidationQueue!=null)await ValidationQueue.CompleteAsync(Cancellation);
                    Stage("跨层检查与楼板生成");
                    int checkedNodeEnds=ValidateNodeBreaks(sData.ElementsWithView.Select(x=>x.Item1).OfType<EbWallPanel>(),originalWalls);

                    if (_algorithm is P5C3OnlineAgentAlgorithm finalGateAgent && !finalGateAgent.IsMilp)
                    {
                        var finalGate = ValidateOnlineFinalVerticalSeams(finalGateAgent, finalWallCutRecords);
                        sData.FinalVerticalPairCount = finalGate.Item1;
                        sData.FinalMaximumVerticalSeamOffsetMm = finalGate.Item2;
                    }

                    // ============================================================
                    // Block D: 规则分缝只参考本层板边的墙缝。已求解的楼板沿用各自切点。
                    // ============================================================
                    double slabTransportLimit = 2500.0;
                    foreach (EbSlab slab in originalSlabs)
                    {
                        if (_algorithm is ExperimentReplay1)
                            ExperimentReplay1.ValidateSlabBoundary(slab.ConPts, slab.UniqueId);
                        if (slab.ConPts.Count < 4) continue;
                        DbPt s0 = slab.ConPts[0]; DbPt s1 = slab.ConPts[1];
                        DbPt s2 = slab.ConPts[2]; DbPt s3 = slab.ConPts[3];
                        double d01 = GMath.Distance2D(s0, s1);
                        double d12 = GMath.Distance2D(s1, s2);

                        DbPt longSt, longEd, shortSt, shortEd;
                        double layLen, spanLen;
                        if (ArrangementEngine.SplitAlongFirstEdge(s0.X,s0.Y,s1.X,s1.Y,slab.LayoutSpanDirection,d01>d12)) { longSt = s0; longEd = s1; shortSt = s3; shortEd = s2; layLen = d01; spanLen = d12; }
                        else           { longSt = s1; longEd = s2; shortSt = s0; shortEd = s3; layLen = d12; spanLen = d01; }

                        var projected=RuleSlabPartition.Projections(originalToViewId[slab],
                            new[]{longSt.X,longSt.Y,longEd.X,longEd.Y,shortSt.X,shortSt.Y,shortEd.X,shortEd.Y},
                            wallSeams,SlicingConfig.P1GeometryToleranceMm);
                        List<double> slabCuts;
                        if (_algorithm is ExperimentReplay1)
                            slabCuts = ExperimentReplay1.SlabCuts(layLen);
                        else if (_algorithm is P5C2PrescribedAlgorithm prescribedAlgorithm)
                            slabCuts = prescribedAlgorithm.GetSlabCuts(slab.UniqueId, layLen);
                        else if (_algorithm is P5C3PrescribedAlgorithm p5c3PrescribedAlgorithm)
                            slabCuts = p5c3PrescribedAlgorithm.GetSlabCuts(slab.UniqueId, layLen);
                        else if (_algorithm is P5C3OnlineAgentAlgorithm p5c3OnlineAgent)
                            slabCuts = p5c3OnlineAgent.GetSlabCuts(slab.UniqueId, layLen);
                        else
                        {
                            try{slabCuts=RuleSlabPartition.Solve(layLen,SlicingConfig.MinSlabWidth,slabTransportLimit,totalSlabGap,projected);}
                            catch(InvalidOperationException error){throw new InvalidOperationException("板区 "+slab.UniqueId+"。"+error.Message,error);}
                        }
                        sData.EdgeSeams+=projected.Count;
                        var interior=slabCuts.Skip(1).Take(slabCuts.Count-2).ToList();
                        sData.MatchedEdgeSeams+=projected.Count(x=>interior.Any(y=>Math.Abs(x-y)<=SlicingConfig.P1GeometryToleranceMm));

                        // 创建拆分后的楼板
                        for (int i = 0; i < slabCuts.Count - 1; i++)
                        {
                            double offsetStart = (i == 0) ? 0 : halfSlabGap;
                            double offsetEnd = (i == slabCuts.Count - 2) ? 0 : halfSlabGap;

                            double pieceLen=RuleSlabPartition.PieceWidth(slabCuts,i,totalSlabGap);
                            if(Math.Abs(slabCuts[i+1]-slabCuts[i]-sData.Modulus)<1e-6)sData.StandardPieces++;
                            string sizeKey=$"{pieceLen:0.##} × {spanLen:0.##} × {slab.Thickness:0.##} mm";
                            if (sData.SlabStats.ContainsKey(sizeKey)) sData.SlabStats[sizeKey]++;
                            else sData.SlabStats[sizeKey] = 1;

                            double tStart = (slabCuts[i] + offsetStart) / layLen;
                            double tEnd = (slabCuts[i + 1] - offsetEnd) / layLen;

                            DbPt corner0 = InterpolatePt(longSt, longEd, tStart);
                            DbPt corner1 = InterpolatePt(longSt, longEd, tEnd);
                            DbPt corner2 = InterpolatePt(shortSt, shortEd, tEnd);
                            DbPt corner3 = InterpolatePt(shortSt, shortEd, tStart);

                            EbSlab smallSlab = new EbSlab(new List<DbPt> { corner0, corner1, corner2, corner3 }, slab.Elevation, slab.Thickness)
                            { LayoutSpanDirection = slab.LayoutSpanDirection, ArrangementSchemeId = slab.ArrangementSchemeId, ArrangementMemberId = slab.ArrangementMemberId, ArchitecturalSourceIds = slab.ArchitecturalSourceIds, MaterialStrength = slab.MaterialStrength, IsPrefab = slab.IsPrefab, TopRebarDiaX = slab.TopRebarDiaX, TopRebarSpacingX = slab.TopRebarSpacingX, TopRebarDiaY = slab.TopRebarDiaY, TopRebarSpacingY = slab.TopRebarSpacingY, BotRebarDiaX = slab.BotRebarDiaX, BotRebarSpacingX = slab.BotRebarSpacingX, BotRebarDiaY = slab.BotRebarDiaY, BotRebarSpacingY = slab.BotRebarSpacingY };
                            string slabSegmentId = StructuralModelGate.BuildStableSegmentId("slab", slab.UniqueId, slabCuts[i], slabCuts[i + 1]);
                            StructuralElementIdentity.StampSlab(smallSlab, slab.UniqueId, slabSegmentId);
                            sData.ElementsWithView.Add(new Tuple<DbElement, string>(smallSlab, originalToViewId[slab]));
                            sData.SlabCount++;
                        }
                    }

                    int wallBolts = sData.WallCount * 4;
                    int slabBolts = (sData.SlabCount * 3 + 1) * 2;
                    sData.BoltCount = wallBolts + slabBolts;
                    sData.TotalSeams = totalSeamsCount;
                    sData.TotalSteelPlateKg = totalSeamsCount * 8.59; // 4块×240×190×6mm×7850kg/m³

                    sData.AlignRate=sData.EdgeSeams>0 ? sData.MatchedEdgeSeams*100.0/sData.EdgeSeams : 0;

                if(_algorithm is P5C3OnlineAgentAlgorithm materializationAgent && materializationAgent.IsMilp)
                    materializationAgent.ValidateMilpMaterialization(sData.ElementsWithView.Select(x=>x.Item1),totalVertGap,totalSlabGap);

                List<string> schemeFingerprints = sData.ElementsWithView
                    .Select(tuple => tuple.Item1 is EbWallPanel ? ((EbWallPanel)tuple.Item1).ContentFingerprint
                        : tuple.Item1 is EbSlab ? ((EbSlab)tuple.Item1).ContentFingerprint : null)
                    .Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
                sData.SchemeId = StructuralModelGate.ComputeSchemeId(schemeFingerprints,
                    coordinationGraph == null ? null : coordinationGraph.GraphSha256,
                    sData.AlgorithmMode, sData.ModelSha256);
                foreach (var tuple in sData.ElementsWithView)
                {
                    if (tuple.Item1 is EbWallPanel tracedWall) tracedWall.SlicingSchemeId = sData.SchemeId;
                    else if (tuple.Item1 is EbSlab tracedSlab) tracedSlab.SlicingSchemeId = sData.SchemeId;
                }

                // 单方案报告
                StringBuilder finalReport = new StringBuilder();
                Dictionary<string, List<DbElement>> finalOutputByView = new Dictionary<string, List<DbElement>>();

                foreach (var tuple in sData.ElementsWithView)
                {
                    DbElement ele = tuple.Item1; string viewId = tuple.Item2;
                    if (!finalOutputByView.ContainsKey(viewId)) finalOutputByView[viewId] = new List<DbElement>();
                    finalOutputByView[viewId].Add(ele);
                }

                string transType = sData.IsSpecialTransport ? "特种超宽运输 (限宽4.2m)" : "常规标准运输 (限宽2.7m)";
                finalReport.AppendLine("构件划分明细");
                finalReport.AppendLine($"算法模式：{sData.AlgorithmMode}");
                finalReport.AppendLine($"划分方案ID：{sData.SchemeId}");
                if (_algorithm is ExperimentReplay1) finalReport.AppendLine("固定净板宽：A—B两侧墙1490、1490、1490；1—2上下墙3590、3590；上下楼板2390、2190、2390；内部拼缝均为10 mm，墙板交接与拐角处两端各缩进5 mm（已退让端不重复扣减）。7000 mm楼板划分方向两端各留5 mm；已为6990 mm的净板区不重复扣减。未进行接缝优化或尺寸修复。");
                finalReport.AppendLine(NodeDirectionReport);
                finalReport.AppendLine($"模型SHA-256：{sData.ModelSha256}");
                finalReport.AppendLine($"上游推理：{sData.UpstreamInferenceCount} 次；原始可行/不可行：{sData.RawAgentFeasibleCount}/{sData.RawAgentInfeasibleCount}");
                finalReport.AppendLine($"算法来源：{string.Join(", ", sData.SelectedSourceCounts.Select(x => x.Key + "=" + x.Value))}");
                finalReport.AppendLine($"服务切点采纳：{sData.AcceptedServerCutCount}；C#修复操作：{sData.CSharpRepairOperationCount}");
                finalReport.AppendLine("洞口完整优先：启用；额外整板优先："+(PreferWholePanels?"是":"否")+"；限宽内取消可选切缝 "+sData.WholePanelMergedCuts+" 处；强制节点与最终校验保留。");
                finalReport.AppendLine("切穿洞口的墙段内缝："+sData.OpeningCrossingSeamCount+" 处。经济推荐先比较洞口中切数量，再比较费用；保留的中切属于当前有限搜索未找到完整洞口可行切法的备选。");
                if (_algorithm is P5C3OnlineAgentAlgorithm milpReport && milpReport.IsMilp)
                    finalReport.AppendLine(milpReport.MilpSummary);
                else if (_algorithm is P5C3OnlineAgentAlgorithm)
                {
                    finalReport.AppendLine($"跨层对缝校核  {sData.FinalVerticalPairCount} 对全部通过；最大纵向偏差 {sData.FinalMaximumVerticalSeamOffsetMm:F3} mm");
                    finalReport.AppendLine($"墙—楼板协同：投影共 {sData.WallSlabProjectionCount} 个；协调命中 {sData.CoordinatedWallSlabProjectionCount} 个（≤200 mm，允许0.5 mm几何容差；最大 {sData.MaximumWallSlabOffsetMm:F1} mm，平均 {sData.MeanWallSlabOffsetMm:F1} mm）；边界豁免 {sData.EdgeExemptProjectionCount} 个；受900 mm最小板宽冲突豁免 {sData.ConflictExemptProjectionCount} 个；计入板边界后全体最大 {sData.MaximumBoundaryAwareWallSlabOffsetMm:F1} mm；楼板总数 {sData.SlabPanelCount}（理论最少 {sData.TheoreticalMinimumSlabPanelCount}，额外 {sData.ExtraSlabPanelCount}），低于1200 mm优选宽度 {sData.BelowPreferredSlabPanelCount} 块；精调楼板 {sData.RefinedSlabCount} 块");
                }
                if (coordinationGraph != null)
                {
                    finalReport.AppendLine($"P5-C1关系图：楼层{coordinationGraph.StoreyCount}，墙组{coordinationGraph.WallStackCount}（跨层{coordinationGraph.MultiStoreyStackCount}），楼板{coordinationGraph.SlabCount}");
                    finalReport.AppendLine($"墙组语义：按位置关系归组；同层多墙关系{coordinationGraph.SameStoreyMultiWallGroupCount}处（涉及墙组{coordinationGraph.SameStoreyMultiWallStackCount}，允许，已记录覆盖拓扑）");
                    finalReport.AppendLine($"支撑关系：确认{coordinationGraph.ConfirmedSupportEdgeCount}，候选{coordinationGraph.CandidateSupportEdgeCount}，未解析楼板{coordinationGraph.UnresolvedSlabCount}；完整性：{(coordinationGraph.IntegrityPassed ? "通过" : "失败")}");
                    finalReport.AppendLine($"关系图SHA-256：{coordinationGraph.GraphSha256}");
                    finalReport.AppendLine($"关系图审计：{coordinationGraph.AuditPath}");
                }
                else
                {
                    finalReport.AppendLine($"P5-C1关系图：生成失败（{coordinationGraphError}）");
                }
                if (!(_algorithm is P5C3OnlineAgentAlgorithm))
                {
                    finalReport.AppendLine($"旧算法兼容参数采用钢板钢号 {steelGrade}（{steelPricePerKg:F1}元/kg），距离 {distanceKm:F0} km。不用于新差异成本比较。");
                }
                finalReport.AppendLine($"运输方式：{transType}");
                finalReport.AppendLine($"模数基准：{sData.Modulus} mm");
                finalReport.AppendLine($"墙板竖缝 {totalVertGap:0.##} mm，楼板拼缝 {totalSlabGap:0.##} mm");
                if(_algorithm is DrlSlicingAlgorithm)
                {
                    finalReport.AppendLine($"规则取值  墙板分格下限 {SlicingConfig.MinWallWidth} mm，楼板净宽 {SlicingConfig.MinSlabWidth}–2500 mm");
                    finalReport.AppendLine(sData.EdgeSeams==0 ? "板边没有可比墙缝。" :
                        $"板边墙缝 {sData.EdgeSeams} 处，楼板对缝 {sData.MatchedEdgeSeams} 处。比较容差 {SlicingConfig.P1GeometryToleranceMm} mm。");
                }
                finalReport.AppendLine($"螺栓估算：{sData.BoltCount} 套");
                finalReport.AppendLine($"");
                finalReport.AppendLine($"墙板 {sData.WallCount} 块    净宽 × 高 × 厚");
                var sortedWalls = sData.WallStats.OrderByDescending(x => x.Value).ToList();
                foreach (var kvp in sortedWalls) { finalReport.AppendLine($"   {kvp.Key}    {kvp.Value} 块"); }
                finalReport.AppendLine($"");
                finalReport.AppendLine($"楼板 {sData.SlabCount} 块    净宽 × 跨长 × 厚");
                var sortedSlabs = sData.SlabStats.OrderByDescending(x => x.Value).ToList();
                foreach (var kvp in sortedSlabs) { finalReport.AppendLine($"   {kvp.Key}    {kvp.Value} 块"); }
                finalReport.AppendLine($"划分后洞口段数  {sData.HoleCount} 段");

                Action applyModifications = () =>
                {
                    StructuralLayoutHost.RequireSlicingInputUnchanged(doc, directExistingModel, layoutConfirmationToken);
                    StructuralLayoutHost.Invalidate(doc);
                    foreach (var ele in originalSlabs) doc.RemoveElement(ele);
                    foreach (var ele in originalWalls) doc.RemoveElement(ele);
                    foreach (var ele in originalHoles.Where(h => layoutRebuiltHoleIds.Contains(h.UniqueId))) doc.RemoveElement(ele);
                    foreach (var ele in originalAxes) doc.RemoveElement(ele);

                    foreach (var kvp in finalOutputByView) { View targetV = doc.GetViewByUniqueId(kvp.Key); if (targetV != null) doc.AddElements(kvp.Value, targetV); else doc.AddElements(kvp.Value, activeView); }
                    foreach (var list in finalOutputByView.Values)
                    {
                        foreach (DbElement e in list) { if (e.GetType().Name.Contains("Axis")) { e.Activate(); } else if (e is EbWallHole h) { h.Activate(); h.CalSolid(); } }
                        foreach (DbElement e in list) if (e is EbWallPanel w) { w.Activate(); w.ElePreCut(); w.EleCut(); w.CalSolid(); }
                        foreach (DbElement e in list) if (e is EbSlab s) { s.Activate(); s.CalSolid(); }
                    }
                };

                finalReport.AppendLine($"T/L 节点最终检查通过：检查 {checkedNodeEnds} 处墙端交接，未发现跨越节点的墙板。");
                foreach(var floor in originalWalls.GroupBy(w=>w.BotBaseElev).OrderBy(g=>g.Key))
                {
                    var c=sData.ElementsWithView.Select(t=>t.Item1).OfType<EbWallPanel>().Where(w=>Math.Abs(w.BotBaseElev-floor.Key)<1).ToList();
                    finalReport.AppendLine($"楼层底标高 {floor.Key:F0} mm 构造：内侧搭接 {c.Count(w=>w.HasNotch)} 面，外侧顶企口 {c.Count(w=>w.HasRabbet)} 面，底企口 {c.Count(w=>w.HasBottomRabbet)} 面，女儿墙 {c.Count(w=>w.HasParapetWall)} 面。");
                }
                LastSchemeData = sData;
                return (finalReport.ToString(), applyModifications);
            }

            private HashSet<string> DetectOuterWalls(List<EbWallPanel> originalWalls)
            {
                HashSet<string> outerWallIds = new HashSet<string>();
                var groupedByElev = originalWalls.GroupBy(w => Math.Round(w.BotBaseElev / 500.0) * 500.0);
                foreach (var group in groupedByElev)
                {
                    List<EbWallPanel> floorWalls = group.ToList();
                    foreach (var wallA in floorWalls)
                    {
                        DbPt pA1 = wallA.ConPts[0]; DbPt pA2 = wallA.ConPts[1]; DbPt dirA = GetDir(pA1, pA2);
                        DbPt midPt = new DbPt((pA1.X + pA2.X) / 2.0, (pA1.Y + pA2.Y) / 2.0, pA1.Z); DbPt norm = new DbPt(-dirA.Y, dirA.X, 0);
                        double offsetDist = wallA.Thickness / 2.0 + 100.0;
                        DbPt ptLeft = new DbPt(midPt.X + norm.X * offsetDist, midPt.Y + norm.Y * offsetDist, midPt.Z); DbPt ptRight = new DbPt(midPt.X - norm.X * offsetDist, midPt.Y - norm.Y * offsetDist, midPt.Z);
                        if (IsPointExposed(ptLeft, floorWalls) || IsPointExposed(ptRight, floorWalls)) outerWallIds.Add(wallA.UniqueId);
                    }
                }
                return outerWallIds;
            }

            private HashSet<string> DetectParapetWalls(List<EbWallPanel> originalWalls, HashSet<string> outerWallIds)
            {
                HashSet<string> parapetWallIds = new HashSet<string>();
                foreach (var wallA in originalWalls)
                {
                    if (outerWallIds.Contains(wallA.UniqueId))
                    {
                        bool hasTop = HasUpperCoverage(wallA,wallA,originalWalls);
                        if (!hasTop) parapetWallIds.Add(wallA.UniqueId);
                    }
                }
                return parapetWallIds;
            }

            private List<Tuple<double,double>> UpperCoverage(EbWallPanel wall,List<EbWallPanel> all)
            {
                var start=GetAxisStart(wall);var end=GetAxisEnd(wall);var dir=GetDir(start,end);
                double length=GMath.Distance2D(start,end);var intervals=new List<Tuple<double,double>>();
                foreach(var upper in all)
                {
                    if(upper.UniqueId==wall.UniqueId||upper.BotBaseElev<=wall.BotBaseElev+1||Math.Abs(wall.TopBaseElev-upper.BotBaseElev)>=500)continue;
                    var a=GetAxisStart(upper);var b=GetAxisEnd(upper);var d=GetDir(a,b);
                    if(Math.Abs(dir.X*d.X+dir.Y*d.Y)<0.998)continue;
                    if(Math.Abs((a.X-start.X)*dir.Y-(a.Y-start.Y)*dir.X)>=Math.Min(wall.Thickness,upper.Thickness))continue;
                    double pa=ProjectLength(start,dir,a),pb=ProjectLength(start,dir,b);
                    double lo=Math.Max(0,Math.Min(pa,pb)),hi=Math.Min(length,Math.Max(pa,pb));
                    if(hi-lo>10)intervals.Add(Tuple.Create(lo,hi));
                }
                var merged=new List<Tuple<double,double>>();
                foreach(var interval in intervals.OrderBy(r=>r.Item1))
                {
                    if(merged.Count>0&&interval.Item1<=merged.Last().Item2+10)
                        merged[merged.Count-1]=Tuple.Create(merged.Last().Item1,Math.Max(merged.Last().Item2,interval.Item2));
                    else merged.Add(interval);
                }
                return merged;
            }
            private bool HasUpperCoverage(EbWallPanel segment,EbWallPanel original,List<EbWallPanel> all)
            {
                var origin=GetAxisStart(original);var direction=GetDir(origin,GetAxisEnd(original));
                double a=ProjectLength(origin,direction,GetAxisStart(segment)),b=ProjectLength(origin,direction,GetAxisEnd(segment));
                return UpperCoverage(original,all).Any(r=>Math.Min(Math.Max(a,b),r.Item2)-Math.Max(Math.Min(a,b),r.Item1)>10);
            }

            private sealed class WholePanelRow
            {
                public EbWallPanel Wall;
                public string OriginalUid;
                public DbPt Start,Direction;
                public double Length;
                public List<double> Mandatory;
                public List<EbWallHole> Holes;
            }
            // A vertical-pair component changes together, or keeps its original Agent seams.
            // A window on one storey must not cause a unilateral removal on that storey.
            private HashSet<string> CoordinatedWholePanels(List<WholePanelRow> rows,double maximum)
            {
                openingPlanCache.Clear();
                return new HashSet<string>(PlanIntactOpeningCuts(rows,maximum).Where(p=>p.Value.Count==2).Select(p=>p.Key),StringComparer.Ordinal);
            }

            private int MergeWholePanelCandidate(List<double> cuts,List<double> mandatory,double length,double maximum,
                DbPt start,DbPt direction,List<EbWallHole> holes)
            {
                if(cuts.Count<=2||length<SlicingConfig.MinWallWidth||length>maximum+SlicingConfig.P1GeometryToleranceMm)return 0;
                if(mandatory.Any(c=>c>0.5&&c<length-0.5))return 0;
                foreach(var hole in holes??new List<EbWallHole>())
                {
                    var midpoint=new DbPt((hole.ConPts[0].X+hole.ConPts[1].X)/2,(hole.ConPts[0].Y+hole.ConPts[1].Y)/2,0);
                    double openingWidth=Math.Max(hole.OpeningWidth,GMath.Distance2D(hole.ConPts[0],hole.ConPts[1]));
                    double center=ProjectLength(start,direction,midpoint),half=openingWidth/2;
                    if(center-half<400-0.5||center+half>length-400+0.5)return 0;
                    if(openingWidth+800>maximum)return 0;
                }
                int removed=cuts.Count-2;cuts.Clear();cuts.Add(0);cuts.Add(length);return removed;
            }

            // Host by axis geometry, not cached display polygons (which may only touch or be stale).
            private bool OpeningBelongsToWall(EbWallHole hole,EbWallPanel wall)
            {
                if(hole?.ConPts==null||hole.ConPts.Count<2||wall?.ConPts==null||wall.ConPts.Count<2
                    ||Math.Abs(hole.ConPts[0].Z-wall.BotBaseElev)>=500)return false;
                var start=wall.ConPts[0];var end=wall.ConPts[1];
                double length=GMath.Distance2D(start,end);
                if(length<1||GMath.Distance2D(hole.ConPts[0],hole.ConPts[1])<1)return false;
                var d=GetDir(start,end);var hd=GetDir(hole.ConPts[0],hole.ConPts[1]);
                if(Math.Abs(d.X*hd.X+d.Y*hd.Y)<0.998)return false;
                foreach(var p in hole.ConPts.Take(2))
                    if(Math.Abs((p.X-start.X)*d.Y-(p.Y-start.Y)*d.X)>wall.Thickness/2+1)return false;
                double a=ProjectLength(start,d,hole.ConPts[0]),b=ProjectLength(start,d,hole.ConPts[1]);
                return Math.Max(a,b)>0.5&&Math.Min(a,b)<length-0.5;
            }

            private int OpeningCutCount(List<double> cuts,DbPt start,DbPt direction,List<EbWallHole> holes)
            {
                return cuts.Skip(1).Take(Math.Max(0,cuts.Count-2)).Count(c=>(holes??new List<EbWallHole>()).Any(h=>
                {
                    var midpoint=new DbPt((h.ConPts[0].X+h.ConPts[1].X)/2,(h.ConPts[0].Y+h.ConPts[1].Y)/2,0);
                    double center=ProjectLength(start,direction,midpoint),half=Math.Max(h.OpeningWidth,GMath.Distance2D(h.ConPts[0],h.ConPts[1]))/2;
                    return c>center-half+0.5&&c<center+half-0.5;
                }));
            }
            private int MergeOpeningAwareCandidate(List<double> cuts,List<double> mandatory,double length,double maximum,
                DbPt start,DbPt direction,List<EbWallHole> holes)
            {
                if(!PreferWholePanels&&OpeningCutCount(cuts,start,direction,holes)==0)return 0;
                return MergeWholePanelCandidate(cuts,mandatory,length,maximum,start,direction,holes);
            }

            private bool IsPointExposed(DbPt pt, List<EbWallPanel> floorWalls, double maxDist = 50000.0)
            {
                DbPt[] dirs = { new DbPt(1, 0, 0), new DbPt(-1, 0, 0), new DbPt(0, 1, 0), new DbPt(0, -1, 0), new DbPt(0.7071, 0.7071, 0), new DbPt(-0.7071, 0.7071, 0), new DbPt(0.7071, -0.7071, 0), new DbPt(-0.7071, -0.7071, 0) };
                foreach (var D in dirs) { bool hit = false; foreach (var w in floorWalls) { DbPt A = GetAxisStart(w); DbPt B = GetAxisEnd(w); double dx = B.X - A.X; double dy = B.Y - A.Y; double det = -D.X * dy + D.Y * dx; if (Math.Abs(det) > 0.0001) { double t = (-(A.X - pt.X) * dy + (A.Y - pt.Y) * dx) / det; double u = (D.X * (A.Y - pt.Y) - D.Y * (A.X - pt.X)) / det; if (t > 1.0 && t < maxDist && u >= 0.0 && u <= 1.0) { hit = true; break; } } } if (!hit) return true; }
                return false;
            }

            // ============================================================
            // 跨楼层 WallStack 构建 —— 聚类共线墙体
            // ============================================================

            /// <summary>
            /// 遍历所有原始墙体，按中心线聚类为竖向 WallStack。
            /// 平行判断：|dot| > 0.998；法向偏移容差：10mm。
            /// </summary>
            private List<WallStack> BuildWallStacks(List<EbWallPanel> allOriginalWalls)
            {
                var outerIds = DetectOuterWalls(allOriginalWalls);
                var stacks = new List<WallStack>();
                var assigned = new HashSet<string>();

                foreach (var wall in allOriginalWalls)
                {
                    if (assigned.Contains(wall.UniqueId)) continue;
                    if (wall.ConPts == null || wall.ConPts.Count < 2) continue;

                    DbPt axisSt = GetAxisStart(wall);
                    DbPt axisEd = GetAxisEnd(wall);
                    DbPt dir = GetDir(axisSt, axisEd);
                    double len = GMath.Distance2D(axisSt, axisEd);
                    if (len < 10.0) continue;

                    var stack = new WallStack
                    {
                        StackId = "WS_" + stacks.Count.ToString("D3"),
                        AxisStart = axisSt,
                        AxisEnd = axisEd,
                        Direction = dir,
                        Length = len,
                        IsOuterWall = outerIds.Contains(wall.UniqueId)
                    };

                    stack.PhysicalWalls.Add(wall);
                    assigned.Add(wall.UniqueId);

                    // 搜寻所有共线墙体
                    foreach (var other in allOriginalWalls)
                    {
                        if (assigned.Contains(other.UniqueId)) continue;
                        if (other.ConPts == null || other.ConPts.Count < 2) continue;

                        DbPt oAxisSt = GetAxisStart(other);
                        DbPt oAxisEd = GetAxisEnd(other);
                        DbPt oDir = GetDir(oAxisSt, oAxisEd);

                        // 平行判断
                        double dot = Math.Abs(dir.X * oDir.X + dir.Y * oDir.Y);
                        if (dot < 0.998) continue;

                        // 法向偏移容差：点到直线距离 ≤ 10mm
                        double dist = PointToLineDistance(oAxisSt, axisSt, axisEd);
                        if (dist > 10.0) continue;

                        // 投影重叠或间距 ≤ 500mm
                        double projSt = ProjectLength(axisSt, dir, oAxisSt);
                        double projEd = ProjectLength(axisSt, dir, oAxisEd);
                        double pMin = Math.Min(projSt, projEd);
                        double pMax = Math.Max(projSt, projEd);
                        if (pMax < -500.0 || pMin > len + 500.0) continue;

                        stack.PhysicalWalls.Add(other);
                        assigned.Add(other.UniqueId);
                        if (outerIds.Contains(other.UniqueId))
                            stack.IsOuterWall = true;
                    }

                    // 按标高排序物理墙体
                    stack.PhysicalWalls = stack.PhysicalWalls
                        .OrderBy(w => w.BotBaseElev).ToList();

                    // 填充 WallStackFloor 列表
                    foreach (var pw in stack.PhysicalWalls)
                    {
                        double elev = Math.Round(pw.BotBaseElev / 500.0) * 500.0;
                        var existingFloor = stack.Floors.Find(f => Math.Abs(f.Elevation - elev) < 100.0);
                        if (existingFloor == null)
                        {
                            stack.Floors.Add(new WallStackFloor
                            {
                                Elevation = elev,
                                PhysLength = pw.WallLength,
                                HoleUids = new List<string>()
                            });
                        }
                    }

                    // 标记共享墙
                    stack.IsSharedWall = !stack.IsOuterWall;

                    stacks.Add(stack);
                }

                return stacks;
            }

            // ============================================================
            // 多层约束投影 + 降维求解 → 候选切点收集 + 吸附消碎片
            // ============================================================

            /// <summary>
            /// 遍历 WallStack，投影洞口边界 + 节点交点 + 模数候选，
            /// 最后执行吸附合并，消除 < MinWallWidth 的碎片。
            /// </summary>
            private void ResolveCutPoints(List<WallStack> stacks, List<EbWallHole> allHoles)
            {
                foreach (var stack in stacks)
                {
                    stack.CandidateCuts.Clear();

                    // ── A) 洞口投影 → Mandatory_Hole ──
                    foreach (var hole in allHoles)
                    {
                        if (hole.ConPts == null || hole.ConPts.Count < 2) continue;
                        // 检查洞口是否与 WallStack 中任一墙体相交
                        bool intersectsAnyWall = false;
                        foreach (var wall in stack.PhysicalWalls)
                        {
                            if (wall.EleArea != null && hole.EleArea != null
                                && wall.EleArea.IfCross(hole.EleArea))
                            { intersectsAnyWall = true; break; }
                        }
                        if (!intersectsAnyWall) continue;

                        // 洞口中心投影到基准轴
                        DbPt holeMid = new DbPt(
                            (hole.ConPts[0].X + hole.ConPts[1].X) / 2.0,
                            (hole.ConPts[0].Y + hole.ConPts[1].Y) / 2.0,
                            hole.ConPts[0].Z);
                        double centerProj = ProjectLength(stack.AxisStart, stack.Direction, holeMid);
                        double halfW = hole.OpeningWidth / 2.0;
                        double hStart = centerProj - halfW;
                        double hEnd = centerProj + halfW;

                        // 洞口两侧边界作为强制切点
                        if (hStart > 10.0 && hStart < stack.Length - 10.0)
                            stack.CandidateCuts.Add(new CandidateCutPoint
                            {
                                Position = Math.Round(hStart / 10.0) * 10.0,
                                WeightType = CutWeightType.Mandatory_Hole,
                                SourceElevation = hole.ConPts[0].Z
                            });
                        if (hEnd > 10.0 && hEnd < stack.Length - 10.0)
                            stack.CandidateCuts.Add(new CandidateCutPoint
                            {
                                Position = Math.Round(hEnd / 10.0) * 10.0,
                                WeightType = CutWeightType.Mandatory_Hole,
                                SourceElevation = hole.ConPts[0].Z
                            });
                    }

                    // ── B) 节点投影 → Mandatory_Node ──
                    foreach (var other in stacks)
                    {
                        if (other == stack) continue;
                        // T型 / L型 / 十字交点
                        DbPt inter = GetIntersection(
                            stack.AxisStart, stack.AxisEnd,
                            other.AxisStart, other.AxisEnd);
                        if (inter == null) continue;

                        double proj = ProjectLength(stack.AxisStart, stack.Direction, inter);
                        if (proj > 10.0 && proj < stack.Length - 10.0)
                            stack.CandidateCuts.Add(new CandidateCutPoint
                            {
                                Position = Math.Round(proj / 10.0) * 10.0,
                                WeightType = CutWeightType.Mandatory_Node,
                                SourceElevation = other.PhysicalWalls.Count > 0
                                    ? other.PhysicalWalls[0].BotBaseElev : 0
                            });
                    }

                    // ── D) 吸附合并 —— 消除 < MinWallWidth 的碎片 ──
                    stack.CandidateCuts = stack.CandidateCuts
                        .OrderBy(c => c.Position).ToList();

                    var merged = new List<CandidateCutPoint>();
                    foreach (var cut in stack.CandidateCuts)
                    {
                        if (merged.Count == 0)
                        {
                            merged.Add(cut);
                            continue;
                        }

                        var last = merged[merged.Count - 1];
                        double gap = cut.Position - last.Position;

                        if (gap >= SlicingConfig.MinWallWidth)
                        {
                            merged.Add(cut);
                            continue;
                        }

                        // 冲突：间距 < 900mm，执行权重合并
                        // 规则：Mandatory_Node > Mandatory_Hole > Optional_Modulus
                        // 低级向高级吸附
                        int rankLast = (last.WeightType == CutWeightType.Mandatory_Node) ? 0
                                     : (last.WeightType == CutWeightType.Mandatory_Hole) ? 1 : 2;
                        int rankCurr = (cut.WeightType == CutWeightType.Mandatory_Node) ? 0
                                     : (cut.WeightType == CutWeightType.Mandatory_Hole) ? 1 : 2;

                        if (rankCurr < rankLast)
                        {
                            // 当前切点优先级更高，替换上一个
                            merged[merged.Count - 1] = cut;
                        }
                        else if (rankCurr == rankLast)
                        {
                            // 同级：取中点
                            double mid = Math.Round((last.Position + cut.Position) / 2.0 / 10.0) * 10.0;
                            last.Position = mid;
                        }
                        // else: rankCurr > rankLast → 丢弃当前切点，保留上一个
                    }

                    stack.CandidateCuts = merged;
                }
            }


            private Tuple<double,double> NodeAdjustments(EbWallPanel wall, bool thisIsOuter,
                List<Tuple<EbWallPanel,EbWallPanel>> preSplitFloorWalls, HashSet<string> outerWallIds,
                bool startXPriority, bool endXPriority)
            {
                var wDir=GetDir(wall.ConPts[0],wall.ConPts[1]);
                            bool isWallXAligned = Math.Abs(wDir.X) > Math.Abs(wDir.Y);
                            bool startDominant = isWallXAligned == startXPriority;
                            bool endDominant = isWallXAligned == endXPriority;

                            DbPt axisStart = GetAxisStart(wall);
                            DbPt axisEnd = GetAxisEnd(wall);

                            bool startIsCorner = false; bool endIsCorner = false;
                            bool startHasCollinearDominant = false; bool endHasCollinearDominant = false;
                            EbWallPanel startCollinear = null; EbWallPanel endCollinear = null;
                            EbWallPanel startPerp = null; EbWallPanel endPerp = null;
                            bool startHasOuterPerp = false; bool startHasInnerPerp = false;
                            bool startHasOuterColl = false; bool startHasInnerColl = false;
                            EbWallPanel startOuterCollWall = null;
                            bool endHasOuterPerp = false; bool endHasInnerPerp = false;
                            bool endHasOuterColl = false; bool endHasInnerColl = false;
                            EbWallPanel endOuterCollWall = null;

                            foreach (var otherTuple in preSplitFloorWalls)
                            {
                                EbWallPanel w = otherTuple.Item1;
                                EbWallPanel wMacro = otherTuple.Item2;
                                if (w == wall) continue;

                                DbPt oDir = GetDir(w.ConPts[0], w.ConPts[1]);
                                bool oIsXAligned = Math.Abs(oDir.X) > Math.Abs(oDir.Y);
                                bool oStartDominant = oIsXAligned == startXPriority;
                                bool oEndDominant = oIsXAligned == endXPriority;
                                DbPt oAxisSt = GetAxisStart(w); DbPt oAxisEd = GetAxisEnd(w);
                                bool isPerpendicular = Math.Abs(wDir.X * oDir.X + wDir.Y * oDir.Y) < 0.5;
                                bool isCollinear = !isPerpendicular;

                                bool stMatch = GMath.Distance2D(axisStart, oAxisSt) < 10.0 || GMath.Distance2D(axisStart, oAxisEd) < 10.0;
                                bool edMatch = GMath.Distance2D(axisEnd, oAxisSt) < 10.0 || GMath.Distance2D(axisEnd, oAxisEd) < 10.0;
                                bool oIsOuterWall = outerWallIds.Contains(wMacro.UniqueId);

                                if (stMatch)
                                {
                                    if (isPerpendicular) { startIsCorner = true; startPerp = w; if (oIsOuterWall) startHasOuterPerp = true; else startHasInnerPerp = true; }
                                    if (isCollinear) { if (oIsOuterWall) { startHasOuterColl = true; startOuterCollWall = w; } else startHasInnerColl = true; }
                                    if (isCollinear && oStartDominant) { startHasCollinearDominant = true; startCollinear = w; }
                                }
                                if (edMatch)
                                {
                                    if (isPerpendicular) { endIsCorner = true; endPerp = w; if (oIsOuterWall) endHasOuterPerp = true; else endHasInnerPerp = true; }
                                    if (isCollinear) { if (oIsOuterWall) { endHasOuterColl = true; endOuterCollWall = w; } else endHasInnerColl = true; }
                                    if (isCollinear && oEndDominant) { endHasCollinearDominant = true; endCollinear = w; }
                                }
                            }

                            double startAdjust = 0.0; double endAdjust = 0.0;
                            if (startIsCorner || startHasCollinearDominant || startHasOuterPerp || startHasInnerPerp || startHasOuterColl || startHasInnerColl)
                            {
                                bool effectiveDominant = startDominant;
                                bool startThrough=startHasOuterColl||startHasInnerColl;
                                if (startThrough && thisIsOuter && !startDominant) { if (!startHasOuterPerp && startHasInnerPerp) effectiveDominant = true; }
                                if (startThrough && !thisIsOuter && (startHasOuterPerp || startHasOuterColl)) { startAdjust = -(wall.Thickness + WallJunctionGap); }
                                else
                                {
                                    if (effectiveDominant)
                                    {
                                        EbWallPanel competitor = null;
                                        if (thisIsOuter && startHasOuterColl) competitor = startOuterCollWall; else if (!thisIsOuter && startHasCollinearDominant) competitor = startCollinear;
                                        if (competitor != null) { DbPt cThis = new DbPt((wall.ConPts[0].X + wall.ConPts[1].X) / 2.0, (wall.ConPts[0].Y + wall.ConPts[1].Y) / 2.0, 0); DbPt cOther = new DbPt((competitor.ConPts[0].X + competitor.ConPts[1].X) / 2.0, (competitor.ConPts[0].Y + competitor.ConPts[1].Y) / 2.0, 0); if ((cThis.X + cThis.Y) > (cOther.X + cOther.Y)) startAdjust = 0.0; else startAdjust = -(wall.Thickness + WallJunctionGap); } else { startAdjust = 0.0; }
                                    }
                                    else { startAdjust = -(wall.Thickness + WallJunctionGap); }
                                }
                            }

                            if (endIsCorner || endHasCollinearDominant || endHasOuterPerp || endHasInnerPerp || endHasOuterColl || endHasInnerColl)
                            {
                                bool effectiveDominant = endDominant;
                                bool endThrough=endHasOuterColl||endHasInnerColl;
                                if (endThrough && thisIsOuter && !endDominant) { if (!endHasOuterPerp && endHasInnerPerp) effectiveDominant = true; }
                                if (endThrough && !thisIsOuter && (endHasOuterPerp || endHasOuterColl)) { endAdjust = -(wall.Thickness + WallJunctionGap); }
                                else
                                {
                                    if (effectiveDominant)
                                    {
                                        EbWallPanel competitor = null;
                                        if (thisIsOuter && endHasOuterColl) competitor = endOuterCollWall; else if (!thisIsOuter && endHasCollinearDominant) competitor = endCollinear;
                                        if (competitor != null) { DbPt cThis = new DbPt((wall.ConPts[0].X + wall.ConPts[1].X) / 2.0, (wall.ConPts[0].Y + wall.ConPts[1].Y) / 2.0, 0); DbPt cOther = new DbPt((competitor.ConPts[0].X + competitor.ConPts[1].X) / 2.0, (competitor.ConPts[0].Y + competitor.ConPts[1].Y) / 2.0, 0); if ((cThis.X + cThis.Y) > (cOther.X + cOther.Y)) endAdjust = 0.0; else endAdjust = -(wall.Thickness + WallJunctionGap); } else { endAdjust = 0.0; }
                                    }
                                    else { endAdjust = -(wall.Thickness + WallJunctionGap); }
                                }
                            }

                if (_algorithm is ExperimentReplay1)
                {
                    startAdjust = ExperimentReplay1.ApplyCornerInset(startAdjust,
                        startIsCorner || startHasOuterColl || startHasInnerColl);
                    endAdjust = ExperimentReplay1.ApplyCornerInset(endAdjust,
                        endIsCorner || endHasOuterColl || endHasInnerColl);
                }
                return Tuple.Create(startAdjust,endAdjust);
            }
            private List<Tuple<EbWallPanel, EbWallPanel>> PreSplitMacroWalls(List<EbWallPanel> inputWalls)
            {
                List<Tuple<EbWallPanel, EbWallPanel>> result = new List<Tuple<EbWallPanel, EbWallPanel>>();
                foreach (var wall in inputWalls)
                {
                    DbPt pA = GetAxisStart(wall); DbPt pB = GetAxisEnd(wall); DbPt wDir = GetDir(pA, pB); double len = GMath.Distance2D(pA, pB); List<double> cuts = new List<double> { 0.0, len };
                    foreach (var ow in inputWalls) { if (ow == wall) continue; DbPt opA = GetAxisStart(ow); DbPt opB = GetAxisEnd(ow); DbPt inter = GetIntersection(pA, pB, opA, opB); if (inter != null) { double distA = ProjectLength(pA, wDir, inter); double distOA = ProjectLength(opA, GetDir(opA, opB), inter); double lenO = GMath.Distance2D(opA, opB); if (distA > 10.0 && distA < len - 10.0 && distOA >= -10.0 && distOA <= lenO + 10.0) cuts.Add(distA); } }
                    foreach(var covered in UpperCoverage(wall,roofContextWalls))
                        foreach(double boundary in new[]{covered.Item1,covered.Item2})
                            if(boundary>10&&boundary<len-10)cuts.Add(boundary);
                    cuts.Sort(); List<double> distinctCuts = new List<double>(); foreach (var c in cuts) { if (distinctCuts.Count == 0 || Math.Abs(c - distinctCuts.Last()) > 5.0) distinctCuts.Add(c); }
                    for (int i = 0; i < distinctCuts.Count - 1; i++) { double d1 = distinctCuts[i]; double d2 = distinctCuts[i + 1]; if (d2 - d1 < 50.0) continue; DbPt subAxisSt = new DbPt(pA.X + wDir.X * d1, pA.Y + wDir.Y * d1, pA.Z); DbPt subAxisEd = new DbPt(pA.X + wDir.X * d2, pA.Y + wDir.Y * d2, pA.Z); DbPt subRawSt = new DbPt(subAxisSt.X - wDir.X * (wall.Thickness / 2.0), subAxisSt.Y - wDir.Y * (wall.Thickness / 2.0), wall.BotBaseElev); DbPt subRawEd = new DbPt(subAxisEd.X + wDir.X * (wall.Thickness / 2.0), subAxisEd.Y + wDir.Y * (wall.Thickness / 2.0), wall.BotBaseElev); EbWallPanel subWall = new EbWallPanel(subRawSt, subRawEd, wall.BotBaseElev, wall.TopBaseElev, wall.HasNotch) { Thickness = wall.Thickness, IsPrefab = wall.IsPrefab, MaterialStrength = wall.MaterialStrength, SeismicGrade = wall.SeismicGrade, WallCategory = wall.WallCategory, NotchSide = wall.NotchSide, LapWidth = wall.LapWidth, LapDepth = wall.LapDepth, HasParapetWall = wall.HasParapetWall, ParapetWallHeight = wall.ParapetWallHeight, HasRabbet = wall.HasRabbet, RabbetTopWidth = wall.RabbetTopWidth, RabbetBottomWidth = wall.RabbetBottomWidth, RabbetDepth = wall.RabbetDepth, HasBottomRabbet = wall.HasBottomRabbet, BottomRabbetTopWidth = wall.BottomRabbetTopWidth, BottomRabbetBottomWidth = wall.BottomRabbetBottomWidth, BottomRabbetDepth = wall.BottomRabbetDepth, VerticalRebarDia = wall.VerticalRebarDia, VerticalRebarSpacing = wall.VerticalRebarSpacing, HorizontalRebarDia = wall.HorizontalRebarDia, HorizontalRebarSpacing = wall.HorizontalRebarSpacing, BoundaryRebarDia = wall.BoundaryRebarDia, BoundaryRebarCount = wall.BoundaryRebarCount, StirrupDia = wall.StirrupDia, StirrupSpacing = wall.StirrupSpacing }; result.Add(new Tuple<EbWallPanel, EbWallPanel>(subWall, wall)); }
                }
                return result;
            }

            private DbPt GetAxisStart(EbWallPanel w) { if(layoutAxes.TryGetValue(w.UniqueId,out var axis))return axis.Item1; DbPt d = GetDir(w.ConPts[0], w.ConPts[1]); return new DbPt(w.ConPts[0].X + d.X * (w.Thickness / 2.0), w.ConPts[0].Y + d.Y * (w.Thickness / 2.0), w.ConPts[0].Z); }
            private DbPt GetAxisEnd(EbWallPanel w) { if(layoutAxes.TryGetValue(w.UniqueId,out var axis))return axis.Item2; DbPt d = GetDir(w.ConPts[0], w.ConPts[1]); return new DbPt(w.ConPts[1].X - d.X * (w.Thickness / 2.0), w.ConPts[1].Y - d.Y * (w.Thickness / 2.0), w.ConPts[1].Z); }
            private DbPt InterpolatePt(DbPt pA, DbPt pB, double t) { return new DbPt(pA.X + (pB.X - pA.X) * t, pA.Y + (pB.Y - pA.Y) * t, pA.Z); }
            private DbPt GetDir(DbPt p1, DbPt p2) { double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy); if (len == 0) return new DbPt(1, 0, 0); return new DbPt(dx / len, dy / len, 0); }
            private double PointToLineDistance(DbPt pt, DbPt p1, DbPt p2) { double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y)); if (l2 == 0) return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y))); double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2)); DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z); return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y))); }
            private double ProjectLength(DbPt startPt, DbPt dir, DbPt targetPt) { return (targetPt.X - startPt.X) * dir.X + (targetPt.Y - startPt.Y) * dir.Y; }
            private DbPt GetIntersection(DbPt p1, DbPt p2, DbPt p3, DbPt p4) { double a1 = p2.Y - p1.Y; double b1 = p1.X - p2.X; double c1 = a1 * p1.X + b1 * p1.Y; double a2 = p4.Y - p3.Y; double b2 = p3.X - p4.X; double c2 = a2 * p3.X + b2 * p3.Y; double det = a1 * b2 - a2 * b1; if (Math.Abs(det) < 0.001) return null; return new DbPt((b2 * c1 - b1 * c2) / det, (a1 * c2 - a2 * c1) / det, p1.Z); }

            // ============================================================
            // 全局模具优化：Pass1 中间结果
            // ============================================================
            private class WallPass1Result
            {
                public EbWallPanel Wall, OrigMacroWall;
                public EbWallPanel Construction;
                public string OrigMacroWallId;
                public bool IsOuter;
                public double CurrentElev;
                public DbPt PhysStart, PhysEnd, WallDir;
                public double PhysLen;
                public List<double> CleanRigidCuts;
                public List<Tuple<double, double>> ForbiddenZones;
            }

            private sealed class FinalWallCutRecord
            {
                public string OriginalWallUid;
                public DbPt PhysicalStart;
                public DbPt Direction;
                public List<double> CutBoundariesMm;
            }

            private static List<double> BuildGlobalBoundaryCoordinates(
                IEnumerable<FinalWallCutRecord> records, DbPt referenceDirection)
            {
                var values = new List<double>();
                foreach (FinalWallCutRecord record in records)
                {
                    foreach (double cut in record.CutBoundariesMm)
                    {
                        double x = record.PhysicalStart.X + record.Direction.X * cut;
                        double y = record.PhysicalStart.Y + record.Direction.Y * cut;
                        values.Add(x * referenceDirection.X + y * referenceDirection.Y);
                    }
                }
                values.Sort();
                var distinct = new List<double>();
                foreach (double value in values)
                    if (distinct.Count == 0 || Math.Abs(value - distinct.Last()) > SlicingConfig.P1GeometryToleranceMm)
                        distinct.Add(value);
                return distinct;
            }

            private static Tuple<int, double> ValidateOnlineFinalVerticalSeams(
                P5C3OnlineAgentAlgorithm agent, IEnumerable<FinalWallCutRecord> records)
            {
                const double exactSeamToleranceMm = 1.0;
                var byWall = records.GroupBy(row => row.OriginalWallUid)
                    .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
                double maximumOffset = 0.0;
                int auditedPairs = 0;
                foreach (Tuple<string, string> pair in agent.VerticalPairs)
                {
                    if (!byWall.TryGetValue(pair.Item1, out var lowerRows) ||
                        !byWall.TryGetValue(pair.Item2, out var upperRows))
                        throw new InvalidOperationException(
                            "Final vertical-seam gate cannot find a paired physical wall: " +
                            pair.Item1 + " -> " + pair.Item2);
                    DbPt referenceDirection = lowerRows[0].Direction;
                    var lowerBoundaries = BuildGlobalBoundaryCoordinates(lowerRows, referenceDirection);
                    var upperBoundaries = BuildGlobalBoundaryCoordinates(upperRows, referenceDirection);
                    if (lowerBoundaries.Count < 2 || upperBoundaries.Count < 2)
                        throw new InvalidOperationException("Final vertical-seam gate found an empty wall panelization.");
                    var lowerSeams = lowerBoundaries.Skip(1).Take(lowerBoundaries.Count - 2).ToList();
                    var upperSeams = upperBoundaries.Skip(1).Take(upperBoundaries.Count - 2).ToList();
                    if (lowerSeams.Count != upperSeams.Count)
                        throw new InvalidOperationException(
                            $"跨层竖缝校验未通过：配对墙段板数不一致，下层 {lowerSeams.Count + 1} 块，上层 {upperSeams.Count + 1} 块。" +
                            $"墙体标识：{pair.Item1} → {pair.Item2}。");
                    for (int index = 0; index < lowerSeams.Count; index++)
                    {
                        double offset = Math.Abs(lowerSeams[index] - upperSeams[index]);
                        maximumOffset = Math.Max(maximumOffset, offset);
                        if (offset > exactSeamToleranceMm)
                            throw new InvalidOperationException(
                                $"跨层竖缝校验未通过：第 {index + 1} 条缝偏差 {offset:F3} mm，允许 {exactSeamToleranceMm:F3} mm。" +
                                $"墙体标识：{pair.Item1} → {pair.Item2}。");
                    }
                    auditedPairs++;
                }
                return Tuple.Create(auditedPairs, maximumOffset);
            }

            // ============================================================
            // 全局模具优化：评分选最优模数
            // ============================================================
            private double FindOptimalModulus(List<WallStack> wallStacks, double maxAllowWidth)
            {
                double[] candidates = { 900, 1200, 1500, 1800, 2100, 2400, 2700, 3000, 3300, 3600, 3900, 4200 };
                var validCandidates = candidates.Where(m => m <= maxAllowWidth).ToList();

                double bestM = maxAllowWidth;
                double bestScore = double.MinValue;
                const double CONNECTION_COST = 40.0; // 每增加一块板≈14-20组螺栓连接，成本高昂

                foreach (double M in validCandidates)
                {
                    int exactMatchPieces = 0;
                    var tailSizes = new HashSet<double>();
                    int totalPieces = 0;
                    bool valid = true;

                    // 遍历 WallStack（每个 Stack 只算一次，避免同轴墙体重复计数）
                    foreach (var ws in wallStacks)
                    {
                        var cuts = ws.CandidateCuts.Select(c => c.Position).Distinct().OrderBy(x => x).ToList();
                        if (cuts.Count == 0) { cuts = new List<double> { 0.0, ws.Length }; }
                        else
                        {
                            if (cuts[0] > 10.0) cuts.Insert(0, 0.0);
                            if (cuts.Last() < ws.Length - 10.0) cuts.Add(ws.Length);
                        }
                        if (cuts.Count < 2) continue;
                        var clean = new List<double> { cuts[0] };
                        for (int i = 1; i < cuts.Count; i++)
                            if (cuts[i] - clean.Last() >= SlicingConfig.MinWallWidth || i == cuts.Count - 1)
                                clean.Add(cuts[i]);

                        for (int i = 0; i < clean.Count - 1; i++)
                        {
                            double L = clean[i + 1] - clean[i];
                            int minPieces = (int)Math.Ceiling(L / maxAllowWidth);
                            if (minPieces < 1) minPieces = 1;
                            int pieces = Math.Max(minPieces, (int)(L / M));
                            if (L - pieces * M > M * 0.3 && (pieces + 1) * SlicingConfig.MinWallWidth <= L) pieces++;
                            double step = L / pieces;
                            if (step < SlicingConfig.MinWallWidth || step > maxAllowWidth) { valid = false; break; }
                            totalPieces += pieces;
                            if (Math.Abs(step - M) < 10.0) exactMatchPieces += pieces;
                            else tailSizes.Add(Math.Round(step / 10.0) * 10.0);
                        }
                        if (!valid) break;
                    }

                    if (!valid) continue;

                    // 大模数权重更高：2700mm一板抵1200mm两板
                    double score = exactMatchPieces * M / 10.0 - tailSizes.Count * 50.0 - totalPieces * CONNECTION_COST;
                    if (score > bestScore || (Math.Abs(score - bestScore) < 0.01 && M > bestM))
                    {
                        bestScore = score;
                        bestM = M;
                    }
                }

                return bestM;
            }

            // ============================================================
            // 竖向拼缝对齐：在 WallStack 层面计算统一切点
            // ============================================================
            private Dictionary<string, List<double>> ComputeWallStackCuts(
                List<WallStack> wallStacks, double optimalModulus, double maxAllowWidth)
            {
                var lookup = new Dictionary<string, List<double>>();

                foreach (var ws in wallStacks)
                {
                    // 取 WallStack 的刚性切点（已在 ResolveCutPoints 中计算好）
                    var rigidPositions = ws.CandidateCuts
                        .Select(c => c.Position).Distinct().OrderBy(x => x).ToList();

                    // 防御：无 CandidateCuts 的 WallStack 至少保留端点
                    if (rigidPositions.Count == 0)
                    {
                        rigidPositions = new List<double> { 0.0, ws.Length };
                    }
                    else
                    {
                        if (rigidPositions[0] > 10.0) rigidPositions.Insert(0, 0.0);
                        if (rigidPositions.Last() < ws.Length - 10.0) rigidPositions.Add(ws.Length);
                    }

                    // 碎片抹杀
                    var clean = new List<double> { rigidPositions[0] };
                    for (int i = 1; i < rigidPositions.Count; i++)
                        if (rigidPositions[i] - clean.Last() >= SlicingConfig.MinWallWidth || i == rigidPositions.Count - 1)
                            clean.Add(rigidPositions[i]);

                    // 等距均分填充
                    var allCuts = new List<double> { clean[0] };
                    for (int i = 0; i < clean.Count - 1; i++)
                    {
                        double start = clean[i];
                        double end = clean[i + 1];
                        double span = end - start;

                        int minPieces = (int)Math.Ceiling(span / maxAllowWidth);
                        if (minPieces < 1) minPieces = 1;

                        if (minPieces > 1)
                        {
                            int pieces = Math.Max(minPieces, (int)(span / optimalModulus));
                            if (span - pieces * optimalModulus > optimalModulus * 0.3 && (pieces + 1) * SlicingConfig.MinWallWidth <= span) pieces++;
                            while (span / pieces > maxAllowWidth && pieces < 100) pieces++;
                            double step = Math.Round((span / pieces) / 10.0) * 10.0;

                            for (int j = 1; j < pieces; j++)
                            {
                                double proposedCut = start + j * step;
                                if (proposedCut - allCuts.Last() >= SlicingConfig.MinWallWidth && end - proposedCut >= SlicingConfig.MinWallWidth)
                                    allCuts.Add(Math.Round(proposedCut / 10.0) * 10.0);
                            }
                            // 限宽兜底
                            double lastGap = end - allCuts.Last();
                            if (lastGap > maxAllowWidth)
                            {
                                int forcePieces = (int)Math.Ceiling(lastGap / maxAllowWidth);
                                double forceStep = lastGap / forcePieces;
                                for (int j = 1; j < forcePieces; j++)
                                {
                                    double cut = allCuts.Last() + j * forceStep;
                                    if (cut - allCuts.Last() >= SlicingConfig.MinWallWidth && end - cut >= SlicingConfig.MinWallWidth)
                                        allCuts.Add(Math.Round(cut / 10.0) * 10.0);
                                }
                            }
                        }
                        allCuts.Add(end);
                    }

                    // 防碎尾
                    if (allCuts.Count > 1 && Math.Abs(allCuts.Last() - ws.Length) < 1.0)
                    {
                        if (allCuts.Last() - allCuts[allCuts.Count - 2] < SlicingConfig.MinWallWidth)
                            allCuts.RemoveAt(allCuts.Count - 2);
                    }

                    allCuts = allCuts.Distinct().OrderBy(x => x).ToList();

                    // 分发给该 Stack 中的每面物理墙
                    foreach (var pw in ws.PhysicalWalls)
                        lookup[pw.UniqueId] = allCuts;
                }

                return lookup;
            }

            // ============================================================
            // 全局模具优化：用最优模数拆分墙段间隙
            // ============================================================
            private async Task<List<double>> ApplyModulusSplitsAsync(
                List<double> cleanRigidCuts, List<Tuple<double, double>> forbiddenZones,
                double physLen, double modulus, double maxAllowWidth,
                ISlicingAlgorithm algorithm, SchemeData schemeData, List<double> softSeams,
                EbWallPanel wall, DbPt physStart, DbPt physEnd, List<EbWallHole> intersectingHoles, List<EbWallPanel> floorWalls,
                EbWallPanel originalPhysicalWall, WallStack wallStack, double storeyElevationMm,
                double steelPricePerKg, double distanceKm, string region = "datong")
            {
                if (algorithm is ExperimentReplay1)
                {
                    schemeData.SelectedSourceCounts["experiment_replay_1_fixed_widths"] = 1;
                    return ExperimentReplay1.WallCuts(physLen);
                }
                if(algorithm is P5C3OnlineAgentAlgorithm milp && milp.IsMilp)
                {
                    var selected=milp.GetMilpSegmentCuts(wall.UniqueId,physLen,maxAllowWidth);
                    schemeData.AcceptedServerCutCount+=selected.Count-2;
                    schemeData.SelectedSourceCounts["milp_joint_optimization"]=1;
                    return selected;
                }
                DbPt originalAxisStart = originalPhysicalWall != null ? (algorithm is P5C3OnlineAgentAlgorithm ? originalPhysicalWall.ConPts[0] : GetAxisStart(originalPhysicalWall)) : physStart;
                DbPt originalAxisEnd = originalPhysicalWall != null ? (algorithm is P5C3OnlineAgentAlgorithm ? originalPhysicalWall.ConPts[1] : GetAxisEnd(originalPhysicalWall)) : physEnd;
                DbPt originalDirection = GetDir(originalAxisStart, originalAxisEnd);
                double originalLocalStart = ProjectLength(originalAxisStart, originalDirection, physStart);
                double originalLocalEnd = ProjectLength(originalAxisStart, originalDirection, physEnd);
                DbPt fullDirectionForAudit = GetDir(physStart, physEnd);
                // ============================================================
                // 0. 局部带状鸟瞰图 (Local Strip BEV) 生成 —— 每面墙一次
                // ============================================================
                List<int> bevShape = new List<int>();
                List<int> bevMatrix = new List<int>();
                try
                {
                    List<DbPt> jointNodes = cleanRigidCuts
                        .Where(c => c > 10.0 && c < physLen - 10.0)
                        .Select(c => new DbPt(physStart.X + (physEnd.X - physStart.X) / physLen * c,
                                               physStart.Y + (physEnd.Y - physStart.Y) / physLen * c, 0))
                        .ToList();

                    BEVExtractor.GenerateLocalBEV(
                        physStart, physEnd,
                        floorWalls ?? new List<EbWallPanel> { wall },
                        intersectingHoles ?? new List<EbWallHole>(),
                        jointNodes,
                        softSeams ?? new List<double>(),
                        out bevShape,
                        out bevMatrix);

                    System.Diagnostics.Debug.WriteLine("[BEV Camera] 成功生成局部鸟瞰张量，形状: [" + string.Join(",", bevShape) + "]");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[BEV Camera] 生成失败: " + ex.Message);
                }

                List<double> finalSafeCuts = new List<double> { cleanRigidCuts[0] };
                var upstreamInference = new JArray();
                int acceptedServerCutCount = 0;
                int csharpForbiddenAdjustmentCount = 0;
                int csharpFallbackCutCount = 0;
                int csharpMergeRemovedCount = 0;
                int csharpTailRepairCount = 0;
                for (int i = 0; i < cleanRigidCuts.Count - 1; i++)
                {
                    double start = cleanRigidCuts[i];
                    double end = cleanRigidCuts[i + 1];
                    double span = end - start;

                    if (span > maxAllowWidth || algorithm is P5C3OnlineAgentAlgorithm)
                    {
                        // 1. 提取当前白板段内部的期待对缝点 (转为局部坐标)
                        List<double> localSeams = softSeams != null
                            ? softSeams.Where(s => s > start + 10.0 && s < end - 10.0).Select(s => Math.Round(s - start, 1)).ToList()
                            : new List<double>();

                        // 1b. 提取局部节点与洞口一维坐标
                        List<double> localNodes = cleanRigidCuts
                            .Where(c => c > start + 10.0 && c < end - 10.0)
                            .Select(c => Math.Round(c - start, 1)).ToList();
                        List<double> localHoles = new List<double>();
                        List<double> localHoleWidths = new List<double>();
                        foreach(var h in intersectingHoles) {
                            DbPt holeMid = new DbPt((h.ConPts[0].X + h.ConPts[1].X) / 2.0, (h.ConPts[0].Y + h.ConPts[1].Y) / 2.0, h.ConPts[0].Z);
                            double hp = ProjectLength(physStart, GetDir(physStart, physEnd), holeMid);
                            if (hp > start && hp < end) {
                                localHoles.Add(Math.Round(hp - start, 1));
                                localHoleWidths.Add(h.OpeningWidth);
                            }
                        }

                        // 2. 呼叫 AI 进行多目标对缝寻优
                        var req = new SafeSegmentData {
                            segment_id = P1ContractBridge.BuildStableSegmentId(wall.UniqueId, start, end),
                            original_physical_wall_uid = originalPhysicalWall?.UniqueId,
                            wall_stack_id = wallStack?.StackId,
                            storey_reference_elevation_mm = Math.Round(storeyElevationMm, 0),
                            physical_wall_bottom_elevation_mm = Math.Round(originalPhysicalWall?.BotBaseElev ?? wall.BotBaseElev, 0),
                            physical_wall_top_elevation_mm = Math.Round(originalPhysicalWall?.TopBaseElev ?? wall.TopBaseElev, 0),
                            vertical_joint_gap_from_storey_mm = Math.Round((originalPhysicalWall?.BotBaseElev ?? wall.BotBaseElev) - storeyElevationMm, 0),
                            global_axis_start_x_mm = Math.Round(physStart.X + fullDirectionForAudit.X * start, 3),
                            global_axis_start_y_mm = Math.Round(physStart.Y + fullDirectionForAudit.Y * start, 3),
                            global_axis_end_x_mm = Math.Round(physStart.X + fullDirectionForAudit.X * end, 3),
                            global_axis_end_y_mm = Math.Round(physStart.Y + fullDirectionForAudit.Y * end, 3),
                            original_wall_local_start_mm = Math.Round(originalLocalStart + start, 3),
                            original_wall_local_end_mm = Math.Round(originalLocalStart + end, 3),
                            length = Math.Round(span, 1), max_limit = maxAllowWidth, optimal_modulus = modulus,
                            global_seams = localSeams,
                            holes = localHoles, hole_widths = localHoleWidths, nodes = localNodes,
                            bev_shape = bevShape, bev_matrix = bevMatrix,
                            steel_price_per_kg = steelPricePerKg,
                            distance_km = distanceKm,
                            wall_height = Math.Round(wall.TopBaseElev - wall.BotBaseElev, 0),
                            wall_thickness = Math.Round(wall.Thickness, 0),
                            region = region
                        };
                        P1AlgorithmResult aiResult = await algorithm.CalculateSegmentAsync(req);
                        if (algorithm is DrlSlicingAlgorithm strictAlgorithm && strictAlgorithm.StrictNoFallback &&
                            (aiResult == null || aiResult.RawAgentValidation == null || !aiResult.RawAgentValidation.IsFeasible ||
                             aiResult.ServerSelectedValidation == null || !aiResult.ServerSelectedValidation.IsFeasible))
                        {
                            string detail = aiResult?.RawAgentValidation?.Report?["adapter_error"]?.ToString()
                                ?? aiResult?.ServerSelectedValidation?.Report?["adapter_error"]?.ToString()
                                ?? "P4-B response was absent or infeasible.";
                            throw new InvalidOperationException("P4-B strict mode stopped without C# fallback: " + detail);
                        }
                        List<double> aiCuts = aiResult != null
                            ? aiResult.ValidatedDeploymentCuts
                            : new List<double>();
                        if (aiResult != null)
                        {
                            schemeData.UpstreamInferenceCount++;
                            if (aiResult.RawAgentValidation?.IsFeasible == true) schemeData.RawAgentFeasibleCount++;
                            else schemeData.RawAgentInfeasibleCount++;
                            string sourceKey = aiResult.SelectedSource ?? "unknown";
                            schemeData.SelectedSourceCounts[sourceKey] = schemeData.SelectedSourceCounts.TryGetValue(sourceKey, out int sourceCount) ? sourceCount + 1 : 1;
                            string modelSha = (string)aiResult.InferenceProvenance?["model_sha256"];
                            if (!string.IsNullOrWhiteSpace(modelSha)) schemeData.ModelSha256 = modelSha;
                            System.Diagnostics.Debug.WriteLine(
                                $"[P1] source={aiResult.SelectedSource}, raw_feasible={aiResult.RawAgentValidation?.IsFeasible}, selected_feasible={aiResult.ServerSelectedValidation?.IsFeasible}");
                            upstreamInference.Add(new JObject
                            {
                                ["correlation_id"] = aiResult.CorrelationId,
                                ["local_segment_id"] = req.segment_id,
                                ["selected_source"] = aiResult.SelectedSource,
                                ["raw_agent_feasible"] = aiResult.RawAgentValidation?.IsFeasible,
                                ["server_selected_feasible"] = aiResult.ServerSelectedValidation?.IsFeasible,
                                ["inference_provenance"] = aiResult.InferenceProvenance?.DeepClone(),
                            });
                        }

                        // 3. 吸纳 AI 切点并执行雷区防撞安检
                        if (aiCuts != null && aiCuts.Count > 0)
                        {
                            foreach (double rawAiCut in aiCuts)
                            {
                                double proposedCut = start + rawAiCut;
                                double originalProposedCut = proposedCut;
                                if (!(algorithm is P5C3OnlineAgentAlgorithm))
                                {
                                    foreach (var fz in forbiddenZones) {
                                        if (proposedCut > fz.Item1 + SlicingConfig.P1GeometryToleranceMm &&
                                            proposedCut < fz.Item2 - SlicingConfig.P1GeometryToleranceMm)
                                            proposedCut = (proposedCut - fz.Item1 < fz.Item2 - proposedCut) ? fz.Item1 - 10.0 : fz.Item2 + 10.0;
                                    }
                                }
                                if (Math.Abs(proposedCut - originalProposedCut) > 0.5)
                                    csharpForbiddenAdjustmentCount++;
                                if (proposedCut - finalSafeCuts.Last() + SlicingConfig.P1GeometryToleranceMm >= SlicingConfig.MinWallWidth &&
                                    end - proposedCut + SlicingConfig.P1GeometryToleranceMm >= SlicingConfig.MinWallWidth)
                                {
                                    double acceptedCut = algorithm is P5C2PrescribedAlgorithm ||
                                                         algorithm is P5C3PrescribedAlgorithm ||
                                                         algorithm is P5C3OnlineAgentAlgorithm
                                        ? Math.Round(proposedCut, 1)
                                        : Math.Round(proposedCut / 10.0) * 10.0;
                                    finalSafeCuts.Add(acceptedCut);
                                    acceptedServerCutCount++;
                                }
                            }
                        }

                        // 4. C# 纯规则兜底：如果 AI 罢工或遗漏导致超宽，强行等距均分填补
                        //    🔥 必须做禁切区安检，防止等距切点劈开 <1900mm 的小门洞
                        double lastGap = end - finalSafeCuts.Last();
                        if (lastGap > maxAllowWidth && !(algorithm is P5C3OnlineAgentAlgorithm &&
                            coordinatedOpeningCuts!=null&&coordinatedOpeningCuts.ContainsKey(wall.UniqueId)))
                        {
                            if (algorithm is P5C3OnlineAgentAlgorithm)
                                throw new InvalidOperationException(
                                    $"P5-C3 online result left an over-width wall interval ({lastGap:F1} mm > {maxAllowWidth:F1} mm); " +
                                    "local fallback is forbidden because it could break cross-storey seam alignment.");
                            int forcePieces = (int)Math.Ceiling(lastGap / maxAllowWidth);
                            double forceStep = lastGap / forcePieces;
                            for (int j = 1; j < forcePieces; j++)
                            {
                                double cut = finalSafeCuts.Last() + j * forceStep;
                                foreach (var fz in forbiddenZones)
                                {
                                    if (cut > fz.Item1 + SlicingConfig.P1GeometryToleranceMm &&
                                        cut < fz.Item2 - SlicingConfig.P1GeometryToleranceMm)
                                        cut = (cut - fz.Item1 < fz.Item2 - cut) ? fz.Item1 - 10.0 : fz.Item2 + 10.0;
                                }
                                if (cut - finalSafeCuts.Last() + SlicingConfig.P1GeometryToleranceMm >= SlicingConfig.MinWallWidth &&
                                    end - cut + SlicingConfig.P1GeometryToleranceMm >= SlicingConfig.MinWallWidth)
                                {
                                    finalSafeCuts.Add(Math.Round(cut / 10.0) * 10.0);
                                    csharpFallbackCutCount++;
                                }
                            }
                        }
                    }
                    finalSafeCuts.Add(end);
                }

                // 特种超宽运输：能不拆分就不拆分 → 合并相邻段，只要合起来不超限宽
                if (!(algorithm is P5C3OnlineAgentAlgorithm) &&
                    maxAllowWidth >= 4000.0 && finalSafeCuts.Count > 2)
                {
                    for (int i = finalSafeCuts.Count - 2; i >= 1; i--)
                    {
                        bool isMandatoryRigidCut = cleanRigidCuts.Any(rigid => Math.Abs(rigid - finalSafeCuts[i]) <= 0.5);
                        if (!isMandatoryRigidCut && finalSafeCuts[i + 1] - finalSafeCuts[i - 1] <= maxAllowWidth)
                        {
                            finalSafeCuts.RemoveAt(i);
                            csharpMergeRemovedCount++;
                        }
                    }
                }

                if(algorithm is P5C3OnlineAgentAlgorithm)
                {
                    if(coordinatedOpeningCuts!=null&&coordinatedOpeningCuts.TryGetValue(wall.UniqueId,out var intactCuts)
                        &&!finalSafeCuts.SequenceEqual(intactCuts))
                    {
                        int removed=Math.Max(0,finalSafeCuts.Count-intactCuts.Count);
                        csharpMergeRemovedCount+=removed;schemeData.WholePanelMergedCuts+=removed;
                        csharpForbiddenAdjustmentCount+=intactCuts.Count(c=>!finalSafeCuts.Any(old=>Math.Abs(old-c)<0.5));
                        finalSafeCuts=new List<double>(intactCuts);
                    }
                }
                // 防碎尾与去重
                if (finalSafeCuts.Count > 1 && Math.Abs(finalSafeCuts.Last() - physLen) < 1.0) {
                    if (physLen - finalSafeCuts[finalSafeCuts.Count - 2] + SlicingConfig.P1GeometryToleranceMm < SlicingConfig.MinWallWidth)
                    {
                        if (algorithm is P5C3OnlineAgentAlgorithm)
                            throw new InvalidOperationException(
                                "P5-C3 online result contains a short terminal wall panel; local tail repair is forbidden " +
                                "because it could break cross-storey seam alignment.");
                        finalSafeCuts.RemoveAt(finalSafeCuts.Count - 2);
                        csharpTailRepairCount++;
                    }
                }
                if (Math.Abs(finalSafeCuts.Last() - physLen) > 1.0) finalSafeCuts.Add(physLen);

                int csharpDeduplicatedCutCount = finalSafeCuts.Count - finalSafeCuts.Distinct().Count();
                List<double> deploymentCuts = finalSafeCuts.Distinct().OrderBy(x => x).ToList();
                var deploymentHoles = new List<double>();
                var deploymentHoleWidths = new List<double>();
                DbPt fullDirection = GetDir(physStart, physEnd);
                foreach (EbWallHole opening in intersectingHoles ?? new List<EbWallHole>())
                {
                    DbPt openingMid = new DbPt(
                        (opening.ConPts[0].X + opening.ConPts[1].X) / 2.0,
                        (opening.ConPts[0].Y + opening.ConPts[1].Y) / 2.0,
                        opening.ConPts[0].Z);
                    double position = ProjectLength(physStart, fullDirection, openingMid);
                    if (position > 0.0 && position < physLen)
                    {
                        deploymentHoles.Add(position);
                        deploymentHoleWidths.Add(opening.OpeningWidth);
                    }
                }
                var deploymentRequest = new SafeSegmentData
                {
                    segment_id = P1ContractBridge.BuildStableSegmentId(wall.UniqueId, 0.0, physLen),
                    original_physical_wall_uid = originalPhysicalWall?.UniqueId,
                    wall_stack_id = wallStack?.StackId,
                    storey_reference_elevation_mm = Math.Round(storeyElevationMm, 0),
                    physical_wall_bottom_elevation_mm = Math.Round(originalPhysicalWall?.BotBaseElev ?? wall.BotBaseElev, 0),
                    physical_wall_top_elevation_mm = Math.Round(originalPhysicalWall?.TopBaseElev ?? wall.TopBaseElev, 0),
                    vertical_joint_gap_from_storey_mm = Math.Round((originalPhysicalWall?.BotBaseElev ?? wall.BotBaseElev) - storeyElevationMm, 0),
                    global_axis_start_x_mm = Math.Round(physStart.X, 3),
                    global_axis_start_y_mm = Math.Round(physStart.Y, 3),
                    global_axis_end_x_mm = Math.Round(physEnd.X, 3),
                    global_axis_end_y_mm = Math.Round(physEnd.Y, 3),
                    original_wall_local_start_mm = Math.Round(originalLocalStart, 3),
                    original_wall_local_end_mm = Math.Round(originalLocalEnd, 3),
                    length = physLen,
                    max_limit = maxAllowWidth,
                    optimal_modulus = modulus,
                    global_seams = softSeams != null ? new List<double>(softSeams) : new List<double>(),
                    holes = deploymentHoles,
                    hole_widths = deploymentHoleWidths,
                    nodes = algorithm is P5C3OnlineAgentAlgorithm
                        ? deploymentCuts.Where(c => c > 0.0 && c < physLen).ToList()
                        : cleanRigidCuts.Where(c => c > 0.0 && c < physLen).ToList(),
                    wall_height = wall.TopBaseElev - wall.BotBaseElev,
                    wall_thickness = wall.Thickness,
                    steel_price_per_kg = steelPricePerKg,
                    distance_km = distanceKm,
                    region = region,
                };
                deploymentRequest.correlation_id = P1ContractBridge.CreateCorrelationId(deploymentRequest.segment_id);
                var selectedSourceCounts = new JObject();
                foreach (JObject upstream in upstreamInference.OfType<JObject>())
                {
                    string source = (string)upstream["selected_source"] ?? "unknown";
                    selectedSourceCounts[source] = ((int?)selectedSourceCounts[source] ?? 0) + 1;
                }
                int csharpRepairOperationCount = csharpForbiddenAdjustmentCount +
                    csharpFallbackCutCount + csharpMergeRemovedCount +
                    csharpTailRepairCount + csharpDeduplicatedCutCount;
                schemeData.AcceptedServerCutCount += acceptedServerCutCount;
                schemeData.CSharpRepairOperationCount += csharpRepairOperationCount;
                string contributionClassification = upstreamInference.Count == 0
                    ? "rule_only_no_agent_call"
                    : csharpRepairOperationCount > 0
                        ? "mixed_server_selection_and_csharp_repair"
                        : "server_selection_with_rigid_rule_framework";
                var deploymentAuditContext = new JObject
                {
                    ["correlation_id"] = deploymentRequest.correlation_id,
                    ["contribution_stage"] = "csharp_repaired",
                    ["contribution_classification"] = contributionClassification,
                    ["upstream_inference_count"] = upstreamInference.Count,
                    ["selected_source_counts"] = selectedSourceCounts,
                    ["accepted_server_cut_count"] = acceptedServerCutCount,
                    ["csharp_forbidden_adjustment_count"] = csharpForbiddenAdjustmentCount,
                    ["csharp_fallback_cut_count"] = csharpFallbackCutCount,
                    ["csharp_merge_removed_count"] = csharpMergeRemovedCount,
                    ["csharp_tail_repair_count"] = csharpTailRepairCount,
                    ["csharp_deduplicated_cut_count"] = csharpDeduplicatedCutCount,
                    ["csharp_repair_operation_count"] = csharpRepairOperationCount,
                    ["upstream_inference"] = upstreamInference.DeepClone(),
                };
                List<double> deploymentInternalCuts = deploymentCuts.Count > 2
                    ? deploymentCuts.Skip(1).Take(deploymentCuts.Count - 2).ToList()
                    : new List<double>();
                Func<Task<P1ValidationArtifact>> validate=()=>P1ContractBridge.ValidateAndAuditAsync(
                    deploymentRequest,
                    deploymentInternalCuts,
                    "csharp_repaired",
                    deploymentRequest.correlation_id,
                    deploymentAuditContext);
                if(ValidationQueue!=null){ValidationQueue.Add(validate);return deploymentCuts;}
                P1ValidationArtifact deploymentValidation=await validate();
                if (!deploymentValidation.IsFeasible)
                {
                    throw new InvalidOperationException(
                        "P1 rejected the final C# deployment solution. AuditId=" + deploymentValidation.AuditId);
                }
                return deploymentCuts;
            }
        }
    }
}
