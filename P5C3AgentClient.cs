using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Axisnetextr
{
    /// <summary>Fail-closed client for the frozen whole-building P5-C3 Agent.</summary>
    public sealed class P5C3AgentClient
    {
        public const string DefaultEndpoint = "http://127.0.0.1:18083/api/p5c3/predict_building";
        public const string ExpectedModelSha256 = "e201fa96fa825ed5a2df62b58590e7540c79fcd4e676e1ad4c5fabb77224b96a";
        private readonly HttpClient _http;
        private readonly string _endpoint;

        public P5C3AgentClient(HttpClient httpClient = null, string endpoint = DefaultEndpoint)
        {
            _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _endpoint = endpoint;
        }

        public async Task<P5C3BuildingInference> PredictBuildingAsync(JObject problem, CancellationToken cancellationToken = default(CancellationToken))
        {
            if ((string)problem["schema_id"] != "p5c3-building-problem") throw new ArgumentException("Expected p5c3-building-problem", nameof(problem));
            var expectedOrder = (JArray)problem["decision_order"] ?? throw new ArgumentException("Missing decision_order", nameof(problem));
            using (var content = new StringContent(problem.ToString(Formatting.None), Encoding.UTF8, "application/json"))
            using (var response = await _http.PostAsync(_endpoint, content, cancellationToken).ConfigureAwait(false))
            {
                var payload = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException("P5-C3 inference rejected: " + (string)payload["detail"]);
                if ((string)payload["status"] != "success" || (string)payload["schema_id"] != "p5c3-v013d-inference-response") throw new InvalidOperationException("Unexpected P5-C3 response contract");
                if ((string)payload["problem_graph_sha256"] != (string)problem["graph_sha256"]) throw new InvalidOperationException("P5-C3 graph hash mismatch");
                if ((string)payload["provenance"]?["model_sha256"] != ExpectedModelSha256) throw new InvalidOperationException("P5-C3 frozen model hash mismatch");
                if ((bool?)payload["hard_feasible"] != true || (int?)payload["mask_violations"] != 0) throw new InvalidOperationException("P5-C3 returned an unsafe solution");
                var selections = (JArray)payload["selections"] ?? throw new InvalidOperationException("Missing P5-C3 selections");
                if (selections.Count != expectedOrder.Count) throw new InvalidOperationException("P5-C3 selection count differs from decision_order");
                for (int i = 0; i < expectedOrder.Count; i++)
                    if ((int)selections[i]["step"] != i || (string)selections[i]["entity_kind"] != (string)expectedOrder[i]["entity_kind"] || (string)selections[i]["entity_uid"] != (string)expectedOrder[i]["entity_uid"])
                        throw new InvalidOperationException("P5-C3 selection order/identity mismatch at step " + i);
                return new P5C3BuildingInference(payload);
            }
        }
    }

    public sealed class P5C3BuildingInference
    {
        public JObject Raw { get; private set; }
        public string CorrelationId { get { return (string)Raw["correlation_id"]; } }
        public IReadOnlyList<double> Objective { get { return Raw["objective"].Values<double>().ToList(); } }
        public IReadOnlyDictionary<string, string> CandidateByEntityUid { get; private set; }
        internal P5C3BuildingInference(JObject raw)
        {
            Raw = raw;
            CandidateByEntityUid = ((JArray)raw["selections"]).ToDictionary(row => (string)row["entity_uid"], row => (string)row["candidate_id"], StringComparer.Ordinal);
        }
    }
}
