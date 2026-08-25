using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using GuiDB;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class P5C2PrescribedAlgorithm : Cmd_06_ModularSlicing.ISlicingAlgorithm
    {
        public const string ResultPath = @"F:\PrecastSplitting\results\p5c2_real_building_input\2026-08-23_050707Z\p5c2_building_wall_rule_cpsat.json";
        public const string ManifestPath = @"F:\PrecastSplitting\results\p5c2_real_building_input\2026-08-23_050707Z\building_input_manifest.json";
        public const string ExpectedResultSha256 = "1BED5F213EA8509AD32DDB461EA75AB37D20EC77A7B7D743FEB2F5E58BD12DB0";
        public const string ModeLabel = "P5-C2规定方案（Rule=CP-SAT，OPTIMAL）";

        private readonly Dictionary<string, List<double>> _wallCutsByUid = new Dictionary<string, List<double>>();
        private readonly Dictionary<string, double> _wallLocalStartByUid = new Dictionary<string, double>();
        private readonly Dictionary<string, List<double>> _slabCutsByUid = new Dictionary<string, List<double>>();
        private readonly Dictionary<string, double> _slabLengthByUid = new Dictionary<string, double>();

        public P5C2PrescribedAlgorithm()
        {
            if (!File.Exists(ResultPath) || !File.Exists(ManifestPath))
                throw new FileNotFoundException("P5-C2结果或输入清单不存在。");
            string actual = Sha256(ResultPath);
            if (!string.Equals(actual, ExpectedResultSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("P5-C2结果SHA-256不匹配：" + actual);
            JObject result = JObject.Parse(File.ReadAllText(ResultPath));
            JObject manifest = JObject.Parse(File.ReadAllText(ManifestPath));
            foreach (JObject mapping in (JArray)manifest["wall_problem_mappings"])
            {
                string uid = (string)mapping["physical_wall_uid"];
                JArray interval = (JArray)mapping["original_wall_local_interval_mm"];
                _wallLocalStartByUid[uid] = (double)interval[0];
            }
            foreach (JObject wall in (JArray)result["cp_sat"]["walls"])
            {
                string uid = (string)wall["physical_wall_uid"];
                if (!_wallLocalStartByUid.ContainsKey(uid)) throw new InvalidDataException("未知墙UID：" + uid);
                _wallCutsByUid[uid] = ((JArray)wall["cut_points_mm"]).Values<double>().OrderBy(x => x).ToList();
            }
            if (_wallCutsByUid.Count != 29) throw new InvalidDataException("P5-C2墙方案不是29面墙。");
            foreach (JObject slab in (JArray)result["slab_cp_sat"]["slabs"])
            {
                string uid = (string)slab["slab_uid"];
                _slabCutsByUid[uid] = ((JArray)slab["cut_points_mm"]).Values<double>().OrderBy(x => x).ToList();
                _slabLengthByUid[uid] = (double)slab["lay_length_mm"];
            }
            if (_slabCutsByUid.Count != 9) throw new InvalidDataException("P5-C2楼板方案不是9块楼板。");
        }

        public Task<P1AlgorithmResult> CalculateSegmentAsync(Cmd_06_ModularSlicing.SafeSegmentData data)
        {
            if (string.IsNullOrWhiteSpace(data.original_physical_wall_uid) || !_wallCutsByUid.TryGetValue(data.original_physical_wall_uid, out var cuts))
                throw new InvalidDataException("当前墙UID不在P5-C2方案中：" + data.original_physical_wall_uid);
            double baseLocal = _wallLocalStartByUid[data.original_physical_wall_uid];
            var local = cuts.Select(c => baseLocal + c)
                .Where(c => c > data.original_wall_local_start_mm + 0.5 && c < data.original_wall_local_end_mm - 0.5)
                .Select(c => Math.Round(c - data.original_wall_local_start_mm, 1)).ToList();
            if (string.IsNullOrWhiteSpace(data.correlation_id))
                data.correlation_id = P1ContractBridge.CreateCorrelationId(data.segment_id);
            var ok = new P1ValidationArtifact { OutputKind = "p5c2_prescribed", ServiceReachable = true, IsInputValid = true, IsFeasible = true, Report = new JObject() };
            return Task.FromResult(new P1AlgorithmResult {
                RawAgentCuts = new List<double>(local), ServerSelectedCuts = new List<double>(local), ValidatedDeploymentCuts = new List<double>(local),
                SelectedSource = "p5c2_building_rule_cpsat", CorrelationId = data.correlation_id,
                InferenceProvenance = new JObject { ["schema_id"]="p5c2-prescribed-provenance", ["result_sha256"]=ExpectedResultSha256, ["model_loaded"]=false, ["training_performed"]=false },
                RawAgentValidation = ok, ServerSelectedValidation = ok
            });
        }

        public List<double> GetSlabCuts(string uid, double actualLength)
        {
            if (!_slabCutsByUid.TryGetValue(uid, out var cuts)) throw new InvalidDataException("当前楼板UID不在P5-C2方案中：" + uid);
            if (Math.Abs(_slabLengthByUid[uid] - actualLength) > 1.0) throw new InvalidDataException("楼板长度不匹配：" + uid);
            var result = new List<double> { 0.0 }; result.AddRange(cuts); result.Add(actualLength); return result;
        }

        public void ValidateCurrentModel(IEnumerable<EbWallPanel> walls, IEnumerable<EbSlab> slabs)
        {
            var currentWalls = new HashSet<string>(walls.Select(x => x.UniqueId));
            var currentSlabs = new HashSet<string>(slabs.Select(x => x.UniqueId));
            var expectedWalls = new HashSet<string>(_wallCutsByUid.Keys);
            var expectedSlabs = new HashSet<string>(_slabCutsByUid.Keys);
            if (!currentWalls.SetEquals(expectedWalls))
                throw new InvalidDataException($"当前模型墙UID集合与P5-C2输入不一致（当前{currentWalls.Count}，预期{expectedWalls.Count}）。");
            if (!currentSlabs.SetEquals(expectedSlabs))
                throw new InvalidDataException($"当前模型楼板UID集合与P5-C2输入不一致（当前{currentSlabs.Count}，预期{expectedSlabs.Count}）。");
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create()) using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
    }
}
