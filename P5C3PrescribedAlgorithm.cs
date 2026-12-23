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
    public sealed class P5C3PrescribedAlgorithm : Cmd_06_ModularSlicing.ISlicingAlgorithm
    {
        public const string ProblemPath = @"F:\PrecastSplitting\research_artifacts\06_building_coordination\p5c3_real_2026-08-25\p5c3_real_building_problem.json";
        public const string InferencePath = @"F:\PrecastSplitting\research_artifacts\06_building_coordination\p5c3_real_2026-08-25\p5c3_real_agent_rule_inference.json";
        public const string ManifestPath = @"F:\PrecastSplitting\results\p5c2_real_building_input\2026-08-23_050707Z\building_input_manifest.json";
        public const string ExpectedProblemSha256 = "D88EFA305638A477DD6EBC615AD877717C31EE6ADA052E46F99708BF432BC965";
        public const string ExpectedInferenceSha256 = "EF82E7B7B8292917BD25A72A51E9EC9F80EFE939BA8B1323A9DD5C9C4A98DCD7";
        public const string ExpectedModelSha256 = "14D3D8ED96BD6A302316083020286568CE242913CB9155D126A1C909634DE60E";
        public const string ModeLabel = "P5-C3冻结Agent规定方案（真实全局投影）";

        private readonly Dictionary<string,List<double>> _wallCuts = new Dictionary<string,List<double>>();
        private readonly Dictionary<string,double> _wallStarts = new Dictionary<string,double>();
        private readonly Dictionary<string,List<double>> _slabCuts = new Dictionary<string,List<double>>();
        private readonly Dictionary<string,double> _slabLengths = new Dictionary<string,double>();

        public P5C3PrescribedAlgorithm()
        {
            RequireHash(ProblemPath, ExpectedProblemSha256); RequireHash(InferencePath, ExpectedInferenceSha256);
            JObject problem=JObject.Parse(File.ReadAllText(ProblemPath)); JObject inference=JObject.Parse(File.ReadAllText(InferencePath)); JObject manifest=JObject.Parse(File.ReadAllText(ManifestPath));
            if ((string)inference["checkpoint_sha256"] != ExpectedModelSha256.ToLowerInvariant() && (string)inference["checkpoint_sha256"] != ExpectedModelSha256)
                throw new InvalidDataException("P5-C3冻结模型SHA-256不匹配。");
            foreach(JObject m in (JArray)manifest["wall_problem_mappings"]){string uid=(string)m["physical_wall_uid"];_wallStarts[uid]=(double)((JArray)m["original_wall_local_interval_mm"])[0];}
            var selected=((JArray)inference["agent"]["action_trace"]).Cast<JObject>().ToDictionary(x=>((string)x["entity_kind"])+"|"+((string)x["entity_uid"]),x=>(string)x["candidate_id"]);
            foreach(JObject wall in (JArray)problem["walls"]){string uid=(string)wall["wall_uid"];string cid=selected["wall|"+uid];JObject c=((JArray)wall["candidates"]).Cast<JObject>().Single(x=>(string)x["candidate_id"]==cid);_wallCuts[uid]=((JArray)c["cut_positions_mm"]).Values<double>().OrderBy(x=>x).ToList();}
            foreach(JObject slab in (JArray)problem["slabs"]){string uid=(string)slab["slab_uid"];string cid=selected["slab|"+uid];JObject c=((JArray)slab["candidates"]).Cast<JObject>().Single(x=>(string)x["candidate_id"]==cid);_slabCuts[uid]=((JArray)c["cut_positions_mm"]).Values<double>().OrderBy(x=>x).ToList();_slabLengths[uid]=(double)slab["length_mm"];}
            if(_wallCuts.Count!=29||_slabCuts.Count!=9)throw new InvalidDataException("P5-C3规定方案实体数量不是29墙/9板。");
        }
        public Task<P1AlgorithmResult> CalculateSegmentAsync(Cmd_06_ModularSlicing.SafeSegmentData data)
        {
            if(string.IsNullOrWhiteSpace(data.original_physical_wall_uid)||!_wallCuts.TryGetValue(data.original_physical_wall_uid,out var cuts))throw new InvalidDataException("当前墙UID不在P5-C3方案中："+data.original_physical_wall_uid);
            double start=_wallStarts[data.original_physical_wall_uid];var local=cuts.Select(c=>start+c).Where(c=>c>data.original_wall_local_start_mm+0.5&&c<data.original_wall_local_end_mm-0.5).Select(c=>Math.Round(c-data.original_wall_local_start_mm,1)).ToList();if(string.IsNullOrWhiteSpace(data.correlation_id))data.correlation_id=P1ContractBridge.CreateCorrelationId(data.segment_id);
            var ok=new P1ValidationArtifact{OutputKind="p5c3_prescribed",ServiceReachable=true,IsInputValid=true,IsFeasible=true,Report=new JObject()};return Task.FromResult(new P1AlgorithmResult{RawAgentCuts=new List<double>(local),ServerSelectedCuts=new List<double>(local),ValidatedDeploymentCuts=new List<double>(local),SelectedSource="p5c3_frozen_agent_global_projection",CorrelationId=data.correlation_id,InferenceProvenance=new JObject{{"schema_id","p5c3-prescribed-provenance"},{"problem_sha256",ExpectedProblemSha256},{"inference_sha256",ExpectedInferenceSha256},{"model_sha256",ExpectedModelSha256},{"training_performed",false},{"csharp_repair_performed",false}},RawAgentValidation=ok,ServerSelectedValidation=ok});
        }
        public List<double> GetSlabCuts(string uid,double actualLength){if(!_slabCuts.TryGetValue(uid,out var cuts))throw new InvalidDataException("当前楼板UID不在P5-C3方案中："+uid);if(Math.Abs(_slabLengths[uid]-actualLength)>1.0)throw new InvalidDataException("楼板长度不匹配："+uid);var r=new List<double>{0};r.AddRange(cuts);r.Add(actualLength);return r;}
        public void ValidateCurrentModel(IEnumerable<EbWallPanel> walls, IEnumerable<EbSlab> slabs)
        {
            var actualWalls = new HashSet<string>(walls.Select(x => x.UniqueId));
            var actualSlabs = new HashSet<string>(slabs.Select(x => x.UniqueId));
            var expectedWalls = new HashSet<string>(_wallCuts.Keys);
            var expectedSlabs = new HashSet<string>(_slabCuts.Keys);
            if (actualWalls.SetEquals(expectedWalls) && actualSlabs.SetEquals(expectedSlabs)) return;
            Func<IEnumerable<string>, string> sample = values => string.Join(", ", values.OrderBy(x => x).Take(8));
            var missingWalls = expectedWalls.Except(actualWalls).ToList();
            var extraWalls = actualWalls.Except(expectedWalls).ToList();
            var missingSlabs = expectedSlabs.Except(actualSlabs).ToList();
            var extraSlabs = actualSlabs.Except(expectedSlabs).ToList();
            throw new InvalidDataException(
                "The current model does not match the frozen P5-C3 input. " +
                $"Walls expected/actual={expectedWalls.Count}/{actualWalls.Count}, slabs expected/actual={expectedSlabs.Count}/{actualSlabs.Count}. " +
                $"Missing wall UIDs ({missingWalls.Count}): [{sample(missingWalls)}]. New wall UIDs ({extraWalls.Count}): [{sample(extraWalls)}]. " +
                $"Missing slab UIDs ({missingSlabs.Count}): [{sample(missingSlabs)}]. New slab UIDs ({extraSlabs.Count}): [{sample(extraSlabs)}]. " +
                "Use the exact audited source model, or regenerate and formally evaluate a new P5-C3 building problem. " +
                "UID-to-geometry remapping is intentionally not performed automatically.");
        }
        private static void RequireHash(string path,string expected){if(!File.Exists(path))throw new FileNotFoundException("P5-C3接入文件不存在。",path);using(var h=SHA256.Create())using(var s=File.OpenRead(path)){string actual=BitConverter.ToString(h.ComputeHash(s)).Replace("-","");if(!string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("P5-C3文件SHA-256不匹配："+actual);}}
    }
}
