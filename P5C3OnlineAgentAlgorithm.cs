using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Threading;

namespace Axisnetextr
{
    /// <summary>Latest frozen whole-building Agent applied to the current audited EasyBIM graph.</summary>
    public sealed partial class P5C3OnlineAgentAlgorithm : Cmd_06_ModularSlicing.ISlicingAlgorithm
    {
        public const string ModeLabel = "整栋协同优化划分";
        public const string ExpectedConnectorGuard = "wall-slab-bolt-layout-compatible-v2-exact-seams";
        public const string ExpectedSlabRefinement = "selected-wall-conditioned-900hard-1200preferred-compact-plus1-v2";
        private const string Endpoint = SlicingCancelableService.BaseUrl+"/api/p5c3/predict_live_graph";
        public CancellationToken Cancellation {get;set;}
        public string ActiveRequestId {get;private set;}
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        private readonly Dictionary<string, List<double>> _wallCuts = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<double>> _slabCuts = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _wallLengths = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _slabLengths = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly List<Tuple<string, string>> _verticalPairs = new List<Tuple<string, string>>();
        public string CorrelationId { get; private set; }
        public IReadOnlyList<double> Objective { get; private set; }
        public string ModelSha256 { get { return IsMilp ? ((string)MilpReceipt?["solver_sha256"] ?? "MILP awaiting solve") : P5C3AgentClient.ExpectedModelSha256; } }
        public bool IsPrepared { get; private set; }
        public IReadOnlyList<Tuple<string, string>> VerticalPairs { get { return _verticalPairs; } }
        public int WallSlabProjectionCount { get; private set; }
        public int RefinedSlabCount { get; private set; }
        public int CoordinatedWallSlabProjectionCount { get; private set; }
        public int EdgeExemptProjectionCount { get; private set; }
        public int ConflictExemptProjectionCount { get; private set; }
        public int SlabPanelCount { get; private set; }
        public int TheoreticalMinimumSlabPanelCount { get; private set; }
        public int ExtraSlabPanelCount { get; private set; }
        public int BelowPreferredSlabPanelCount { get; private set; }
        public double MaximumBoundaryAwareWallSlabOffsetMm { get; private set; }
        public double MaximumWallSlabOffsetMm { get; private set; }
        public double MeanWallSlabOffsetMm { get; private set; }
        public int? CandidateSeed { get; private set; }
        public P5C3OnlineAgentAlgorithm(int? candidateSeed = null) { CandidateSeed = candidateSeed; }

        public async Task PrepareAsync(string graphPath, double maxWallWidthMm)
        {
            if (IsPrepared) throw new InvalidOperationException("P5-C3 live Agent was already prepared.");
            var graph = JObject.Parse(File.ReadAllText(graphPath, Encoding.UTF8));
            var request = new JObject { ["graph"] = graph, ["max_wall_width_mm"] = (int)Math.Round(maxWallWidthMm) };
            if (CandidateSeed.HasValue) request["candidate_seed"] = CandidateSeed.Value;
            JObject payload;
            string requestId = Guid.NewGuid().ToString("N");
            request["request_id"]=requestId;
            await SlicingCancelableService.Ensure(Cancellation).ConfigureAwait(false);
            Cancellation.ThrowIfCancellationRequested();
            ActiveRequestId=requestId;
            Action<string> trace = message => TraceRequest(requestId, message);
            trace("开始请求；graph=" + (string)graph["graph_sha256"] + "; seed=" + CandidateSeed + "; path=" + graphPath);
            try
            {
            using (var content = new StringContent(request.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json"))
            using (var response = await Http.PostAsync(Endpoint, content,Cancellation).ConfigureAwait(false))
            {
                trace("收到响应；HTTP=" + (int)response.StatusCode);
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                payload = JObject.Parse(text);
                Cancellation.ThrowIfCancellationRequested();
                if (!response.IsSuccessStatusCode)
                {
                    string detail=(string)payload["detail"] ?? "";
                    throw new InvalidOperationException("P5-C3 live inference rejected: " + detail);
                }
            }
            }
            catch (TaskCanceledException ex)
            {
                if(Cancellation.IsCancellationRequested){await SlicingCancelableService.Cancel(requestId).ConfigureAwait(false);throw new OperationCanceledException(Cancellation);}
                bool stopped = await SlicingCancelableService.Cancel(requestId).ConfigureAwait(false);
                trace("请求超时：" + ex);
                throw new SlicingServiceUnavailableException("整栋推理服务在 10 分钟内未返回。" + (stopped ? "本次后台计算已停止。" : "尚未确认后台停止，请勿连续重试。") + "请求编号：" + requestId, ex);
            }
            catch (HttpRequestException ex)
            {
                trace("连接异常：" + ex);
                throw new SlicingServiceUnavailableException("无法完成与本机推理服务（127.0.0.1:18084）的通信。请检查服务是否正常运行。请求编号：" + requestId, ex);
            }
            catch (Exception ex) { trace("响应读取失败：" + ex); throw; }
            trace("开始校验响应；服务编号=" + (string)payload["inference"]?["correlation_id"]);
            if ((string)payload["schema_id"] != "p5c3-v013d-live-building-response") throw new InvalidDataException("Unexpected live P5-C3 response.");
            var problem = (JObject)payload["problem"];
            var inference = (JObject)payload["inference"];
            ValidateResponseSource(graph,problem,inference);
            if (CandidateSeed.HasValue && ((string)inference["provenance"]?["economic_candidate_protocol"] != "seeded-legal-policy-v1"
                || (int?)inference["provenance"]?["candidate_seed"] != CandidateSeed))
                throw new InvalidDataException("当前推理服务尚未启用多候选协议，请更新服务后再生成经济性候选。");
            if ((string)inference["provenance"]?["model_sha256"] != ModelSha256) throw new InvalidDataException("Latest P5-C3 model hash mismatch.");
            if ((bool?)inference["hard_feasible"] != true || (int?)inference["mask_violations"] != 0) throw new InvalidDataException("Latest P5-C3 returned an unsafe solution.");
            if ((string)inference["provenance"]?["live_connector_guard"] != ExpectedConnectorGuard
                || (bool?)inference["connector_guard"]?["enabled"] != true
                || (bool?)inference["connector_guard"]?["feasible"] != true
                || (int?)inference["connector_guard"]?["failed_vertical_pair_count"] != 0)
                throw new InvalidDataException("Latest P5-C3 solution did not pass the wall-slab-bolt connector guard.");
            var slabRefinement = (JObject)inference["slab_refinement"];
            if (slabRefinement == null ||
                (bool?)slabRefinement["feasible"] != true ||
                (string)slabRefinement["policy"] != ExpectedSlabRefinement ||
                (double?)slabRefinement["minimum_slab_width_mm"] != 900.0 ||
                (double?)slabRefinement["maximum_slab_width_mm"] != 2500.0 ||
                (double?)slabRefinement["preferred_minimum_slab_width_mm"] != 1200.0 ||
                (int?)slabRefinement["maximum_extra_panel_count_per_slab"] != 1 ||
                (double?)slabRefinement["coordination_tolerance_mm"] != 200.0 ||
                (double?)slabRefinement["maximum_coordinated_wall_slab_offset_mm"] > 200.5)
                throw new InvalidDataException("Latest P5-C3 solution did not pass the selected-wall slab refinement gate.");
            WallSlabProjectionCount = (int?)slabRefinement["wall_projection_count"] ?? 0;
            RefinedSlabCount = (int?)slabRefinement["refined_slab_count"] ?? 0;
            CoordinatedWallSlabProjectionCount = (int?)slabRefinement["coordinated_projection_count"] ?? 0;
            EdgeExemptProjectionCount = (int?)slabRefinement["edge_exempt_projection_count"] ?? 0;
            ConflictExemptProjectionCount = (int?)slabRefinement["conflict_exempt_projection_count"] ?? 0;
            SlabPanelCount = (int?)slabRefinement["selected_panel_count"] ?? 0;
            TheoreticalMinimumSlabPanelCount = (int?)slabRefinement["theoretical_minimum_panel_count"] ?? 0;
            ExtraSlabPanelCount = (int?)slabRefinement["extra_panel_count"] ?? 0;
            BelowPreferredSlabPanelCount = (int?)slabRefinement["below_preferred_width_count"] ?? 0;
            MaximumWallSlabOffsetMm = (double?)slabRefinement["maximum_coordinated_wall_slab_offset_mm"] ?? 0.0;
            MeanWallSlabOffsetMm = (double?)slabRefinement["mean_coordinated_wall_slab_offset_mm"] ?? 0.0;
            MaximumBoundaryAwareWallSlabOffsetMm = (double?)slabRefinement["maximum_boundary_aware_wall_slab_offset_mm"] ?? 0.0;
            if (WallSlabProjectionCount != CoordinatedWallSlabProjectionCount + EdgeExemptProjectionCount + ConflictExemptProjectionCount)
                throw new InvalidDataException("Latest P5-C3 slab refinement projection accounting mismatch.");
            foreach (JObject pair in (JArray)problem["vertical_pairs"])
                _verticalPairs.Add(Tuple.Create((string)pair["lower_wall_uid"], (string)pair["upper_wall_uid"]));
            var selected = ((JArray)inference["selections"]).Cast<JObject>().ToDictionary(
                row => ((string)row["entity_kind"]) + "|" + ((string)row["entity_uid"]), row => (string)row["candidate_id"]);
            foreach (JObject wall in (JArray)problem["walls"])
            {
                string uid = (string)wall["wall_uid"], candidateId = selected["wall|" + uid];
                JObject candidate = ((JArray)wall["candidates"]).Cast<JObject>().Single(x => (string)x["candidate_id"] == candidateId);
                if((bool?)candidate["hard_feasible"]!=true)throw new InvalidDataException("Selected wall candidate is not hard feasible.");
                _wallCuts[uid] = ((JArray)candidate["cut_positions_mm"]).Values<double>().OrderBy(x => x).ToList();
                _wallLengths[uid] = (double)wall["length_mm"];
            }
            foreach (JObject slab in (JArray)problem["slabs"])
            {
                string uid = (string)slab["slab_uid"], candidateId = selected["slab|" + uid];
                JObject candidate = ((JArray)slab["candidates"]).Cast<JObject>().Single(x => (string)x["candidate_id"] == candidateId);
                if((bool?)candidate["hard_feasible"]!=true)throw new InvalidDataException("Selected slab candidate is not hard feasible.");
                _slabCuts[uid] = ((JArray)candidate["cut_positions_mm"]).Values<double>().OrderBy(x => x).ToList();
                _slabLengths[uid] = (double)slab["length_mm"];
            }
            CorrelationId = (string)inference["correlation_id"];
            Objective = ((JArray)inference["objective"]).Values<double>().ToList();
            IsPrepared = true;
            trace("响应校验完成，返回划分流程");
        }

        private static void TraceRequest(string requestId, string message)
        {
            try
            {
                string folder = Path.Combine(Path.GetTempPath(), "EasyBIM", "slicing-requests");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, requestId + ".log"), DateTime.Now.ToString("O") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("请求日志保存失败：" + ex.Message); }
        }

        private static void ValidateResponseSource(JObject graph,JObject problem,JObject inference)
        {
            string source=(string)graph?["graph_sha256"],returned=(string)problem?["metadata"]?["source_graph_sha256"];
            string problemHash=(string)problem?["graph_sha256"];
            if(string.IsNullOrWhiteSpace(source)||source!=returned||string.IsNullOrWhiteSpace(problemHash)
                ||problemHash!=(string)inference?["problem_graph_sha256"])
                throw new InvalidDataException("推理响应与本次输入模型不一致，候选已拒绝，请重新生成。");
        }

        internal double[] GetWallCutsForNodePlanning(string uid)
        {
            if(IsMilp && !IsPrepared)return new double[0];
            if(!IsPrepared || !_wallCuts.TryGetValue(uid,out var cuts))
                throw new InvalidOperationException("节点方向规划缺少已准备的墙体切点："+uid);
            return cuts.ToArray();
        }

        public Task<P1AlgorithmResult> CalculateSegmentAsync(Cmd_06_ModularSlicing.SafeSegmentData data)
        {
            if (!IsPrepared) throw new InvalidOperationException("P5-C3 live Agent has not been prepared.");
            if (string.IsNullOrWhiteSpace(data.original_physical_wall_uid) || !_wallCuts.TryGetValue(data.original_physical_wall_uid, out var cuts))
                throw new InvalidDataException("Current wall is absent from the live P5-C3 solution: " + data.original_physical_wall_uid);
            var local = cuts.Where(c => c > data.original_wall_local_start_mm + 0.5 && c < data.original_wall_local_end_mm - 0.5)
                .Select(c => Math.Round(c - data.original_wall_local_start_mm, 1)).ToList();
            var validation = new P1ValidationArtifact { OutputKind = "p5c3_live", ServiceReachable = true, IsInputValid = true, IsFeasible = true, Report = new JObject() };
            var provenance = new JObject { ["schema_id"] = "p5c3-live-provenance", ["model_sha256"] = ModelSha256,
                ["correlation_id"] = CorrelationId, ["training_performed"] = false, ["csharp_repair_performed"] = false };
            return Task.FromResult(new P1AlgorithmResult { RawAgentCuts = local, ServerSelectedCuts = local,
                ValidatedDeploymentCuts = local, SelectedSource = "p5c3_latest_whole_building_agent", CorrelationId = CorrelationId,
                InferenceProvenance = provenance, RawAgentValidation = validation, ServerSelectedValidation = validation });
        }

        public List<double> GetSlabCuts(string uid, double actualLength)
        {
            if (!_slabCuts.TryGetValue(uid, out var cuts)) throw new InvalidDataException("Current slab is absent from the live P5-C3 solution: " + uid);
            if (Math.Abs(_slabLengths[uid] - actualLength) > (IsMilp ? 0.00001 : 1.0)) throw new InvalidDataException("Live P5-C3 slab length mismatch: " + uid);
            var result = new List<double> { 0.0 }; result.AddRange(cuts); result.Add(actualLength); return result;
        }
    }

    public sealed class SlicingServiceUnavailableException : Exception
    {
        public SlicingServiceUnavailableException(string message, Exception inner) : base(message, inner) { }
    }
}
