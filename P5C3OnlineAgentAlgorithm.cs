using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace Axisnetextr
{
    /// <summary>Latest frozen whole-building Agent applied to the current audited EasyBIM graph.</summary>
    public sealed class P5C3OnlineAgentAlgorithm : Cmd_06_ModularSlicing.ISlicingAlgorithm
    {
        public const string ModeLabel = "P5-C3 latest whole-building Agent + exact vertical-seam guard";
        public const string ExpectedConnectorGuard = "wall-slab-bolt-layout-compatible-v2-exact-seams";
        public const string ExpectedSlabRefinement = "selected-wall-conditioned-900hard-1200preferred-compact-plus1-v2";
        private const string Endpoint = "http://127.0.0.1:18083/api/p5c3/predict_live_graph";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
        private readonly Dictionary<string, List<double>> _wallCuts = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<double>> _slabCuts = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _wallLengths = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _slabLengths = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly List<Tuple<string, string>> _verticalPairs = new List<Tuple<string, string>>();
        public string CorrelationId { get; private set; }
        public IReadOnlyList<double> Objective { get; private set; }
        public string ModelSha256 { get { return P5C3AgentClient.ExpectedModelSha256; } }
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

        public async Task PrepareAsync(string graphPath, double maxWallWidthMm)
        {
            if (IsPrepared) throw new InvalidOperationException("P5-C3 live Agent was already prepared.");
            var graph = JObject.Parse(File.ReadAllText(graphPath, Encoding.UTF8));
            var request = new JObject { ["graph"] = graph, ["max_wall_width_mm"] = (int)Math.Round(maxWallWidthMm) };
            JObject payload;
            using (var content = new StringContent(request.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json"))
            using (var response = await Http.PostAsync(Endpoint, content).ConfigureAwait(false))
            {
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                payload = JObject.Parse(text);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("P5-C3 live inference rejected: " + (string)payload["detail"]);
            }
            if ((string)payload["schema_id"] != "p5c3-v013d-live-building-response") throw new InvalidDataException("Unexpected live P5-C3 response.");
            var problem = (JObject)payload["problem"];
            var inference = (JObject)payload["inference"];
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
                _wallCuts[uid] = ((JArray)candidate["cut_positions_mm"]).Values<double>().OrderBy(x => x).ToList();
                _wallLengths[uid] = (double)wall["length_mm"];
            }
            foreach (JObject slab in (JArray)problem["slabs"])
            {
                string uid = (string)slab["slab_uid"], candidateId = selected["slab|" + uid];
                JObject candidate = ((JArray)slab["candidates"]).Cast<JObject>().Single(x => (string)x["candidate_id"] == candidateId);
                _slabCuts[uid] = ((JArray)candidate["cut_positions_mm"]).Values<double>().OrderBy(x => x).ToList();
                _slabLengths[uid] = (double)slab["length_mm"];
            }
            CorrelationId = (string)inference["correlation_id"];
            Objective = ((JArray)inference["objective"]).Values<double>().ToList();
            IsPrepared = true;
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
            if (Math.Abs(_slabLengths[uid] - actualLength) > 1.0) throw new InvalidDataException("Live P5-C3 slab length mismatch: " + uid);
            var result = new List<double> { 0.0 }; result.AddRange(cuts); result.Add(actualLength); return result;
        }
    }
}
