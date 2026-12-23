using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Axisnetextr
{
    /// <summary>
    /// Separates the raw Agent output, the server-selected output and the final
    /// C# deployment output. Only cuts accepted by the frozen Python P1 oracle
    /// may flow into the next production stage.
    /// </summary>
    public sealed class P1AlgorithmResult
    {
        public List<double> RawAgentCuts { get; set; } = new List<double>();
        public List<double> ServerSelectedCuts { get; set; } = new List<double>();
        public List<double> ValidatedDeploymentCuts { get; set; } = new List<double>();
        public string SelectedSource { get; set; } = "unknown";
        public string CorrelationId { get; set; }
        public JObject InferenceProvenance { get; set; }
        public P1ValidationArtifact RawAgentValidation { get; set; }
        public P1ValidationArtifact ServerSelectedValidation { get; set; }

        public static P1AlgorithmResult Failed(string message)
        {
            return new P1AlgorithmResult
            {
                RawAgentValidation = P1ValidationArtifact.ServiceFailure("raw_agent", message),
                ServerSelectedValidation = P1ValidationArtifact.ServiceFailure("server_selected", message),
            };
        }
    }

    public sealed class P1ValidationArtifact
    {
        public string OutputKind { get; set; }
        public string AuditId { get; set; }
        public bool ServiceReachable { get; set; }
        public bool IsInputValid { get; set; }
        public bool IsFeasible { get; set; }
        public JObject Problem { get; set; }
        public JObject Solution { get; set; }
        public JObject Report { get; set; }

        public static P1ValidationArtifact ServiceFailure(string outputKind, string message)
        {
            return new P1ValidationArtifact
            {
                OutputKind = outputKind,
                ServiceReachable = false,
                IsInputValid = false,
                IsFeasible = false,
                Report = new JObject
                {
                    ["adapter_error"] = message ?? "unknown P1 validation failure",
                    ["is_input_valid"] = false,
                    ["is_feasible"] = false,
                },
            };
        }
    }

    public static class P1ContractBridge
    {
        public const string ContractVersion = "1.0.0";
        public const string RuleProfileId = "wall-p1-cn";
        public const string RuleProfileVersion = "1.0.0";
        public const string RuleProfileSha256 = "b45120eb6099aa4b97362808841fd25e652301cfdd47de5ddcc81e919aecafb7";
        public const string AdapterId = "axisnetextr-p1-production-bridge";
        public const string AdapterVersion = "1.0.0";

        private const string RulesetFileName = "ruleset-wall-p1-cn-v1.json";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object RulesetLock = new object();
        private static readonly HttpClient ValidationHttpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        private static JObject _ruleset;

        public static async Task<P1AlgorithmResult> ValidatePredictionAsync(
            Cmd_06_ModularSlicing.SafeSegmentData segment,
            IList<double> rawAgentCuts,
            IList<double> serverSelectedCuts,
            string selectedSource,
            string correlationId,
            JObject inferenceProvenance,
            HttpClient httpClient)
        {
            string auditId = string.IsNullOrWhiteSpace(correlationId)
                ? CreateAuditId(segment.segment_id)
                : correlationId;
            JObject provenance = inferenceProvenance != null
                ? (JObject)inferenceProvenance.DeepClone()
                : new JObject();
            provenance["correlation_id"] = auditId;
            provenance["selected_source"] = selectedSource ?? "unknown";
            var auditContext = new JObject
            {
                ["correlation_id"] = auditId,
                ["selected_source"] = selectedSource ?? "unknown",
                ["inference_provenance"] = provenance,
            };
            P1ValidationArtifact rawValidation = await ValidateAndAuditAsync(
                segment,
                rawAgentCuts ?? new List<double>(),
                "raw_agent",
                auditId,
                auditContext,
                httpClient).ConfigureAwait(false);
            P1ValidationArtifact selectedValidation = await ValidateAndAuditAsync(
                segment,
                serverSelectedCuts ?? new List<double>(),
                "server_selected",
                auditId,
                auditContext,
                httpClient).ConfigureAwait(false);

            return new P1AlgorithmResult
            {
                RawAgentCuts = new List<double>(rawAgentCuts ?? new List<double>()),
                ServerSelectedCuts = new List<double>(serverSelectedCuts ?? new List<double>()),
                ValidatedDeploymentCuts = selectedValidation.IsFeasible
                    ? new List<double>(serverSelectedCuts ?? new List<double>())
                    : new List<double>(),
                SelectedSource = selectedSource ?? "unknown",
                CorrelationId = auditId,
                InferenceProvenance = provenance,
                RawAgentValidation = rawValidation,
                ServerSelectedValidation = selectedValidation,
            };
        }

        public static async Task<P1ValidationArtifact> ValidateAndAuditAsync(
            Cmd_06_ModularSlicing.SafeSegmentData segment,
            IList<double> submittedCuts,
            string outputKind,
            string correlationId)
        {
            return await ValidateAndAuditAsync(
                segment,
                submittedCuts,
                outputKind,
                correlationId,
                null,
                ValidationHttpClient).ConfigureAwait(false);
        }

        public static async Task<P1ValidationArtifact> ValidateAndAuditAsync(
            Cmd_06_ModularSlicing.SafeSegmentData segment,
            IList<double> submittedCuts,
            string outputKind,
            string correlationId,
            JObject auditContext)
        {
            return await ValidateAndAuditAsync(
                segment,
                submittedCuts,
                outputKind,
                correlationId,
                auditContext,
                ValidationHttpClient).ConfigureAwait(false);
        }

        public static async Task<P1ValidationArtifact> ValidateAndAuditAsync(
            Cmd_06_ModularSlicing.SafeSegmentData segment,
            IList<double> submittedCuts,
            string outputKind,
            string correlationId,
            JObject auditContext,
            HttpClient httpClient)
        {
            if (segment == null) throw new ArgumentNullException(nameof(segment));
            if (httpClient == null) throw new ArgumentNullException(nameof(httpClient));

            JObject ruleset = LoadRuleset();
            JObject problem = BuildProblem(segment, ruleset);
            JObject solution = BuildSolution(problem, segment, submittedCuts, outputKind, auditContext);
            string auditId = string.IsNullOrWhiteSpace(correlationId)
                ? CreateAuditId(segment.segment_id)
                : correlationId;

            WriteAuditJson(auditId, outputKind, "problem", problem);
            WriteAuditJson(auditId, outputKind, "solution", solution);

            JObject report;
            bool serviceReachable = false;
            try
            {
                JObject request = new JObject
                {
                    ["problem"] = problem,
                    ["solution"] = solution,
                    ["ruleset"] = ruleset,
                };
                using (var content = new StringContent(
                    request.ToString(Formatting.None), Encoding.UTF8, "application/json"))
                using (HttpResponseMessage response = await httpClient.PostAsync(
                    Cmd_06_ModularSlicing.SlicingConfig.P1ValidatorEndpoint,
                    content).ConfigureAwait(false))
                {
                    string responseText = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    JObject responseJson = JObject.Parse(responseText);
                    if (!string.Equals((string)responseJson["status"], "success", StringComparison.Ordinal) ||
                        !(responseJson["report"] is JObject responseReport))
                    {
                        throw new InvalidDataException("P1 validator response does not contain a success report.");
                    }
                    report = responseReport;
                    serviceReachable = true;
                }
            }
            catch (Exception ex)
            {
                report = new JObject
                {
                    ["adapter_error"] = ex.Message,
                    ["is_input_valid"] = false,
                    ["is_feasible"] = false,
                    ["violations"] = new JArray(),
                    ["warnings"] = new JArray(),
                };
            }

            WriteAuditJson(auditId, outputKind, "validation", report);
            return new P1ValidationArtifact
            {
                OutputKind = outputKind,
                AuditId = auditId,
                ServiceReachable = serviceReachable,
                IsInputValid = serviceReachable && (bool?)report["is_input_valid"] == true,
                IsFeasible = serviceReachable && (bool?)report["is_feasible"] == true,
                Problem = problem,
                Solution = solution,
                Report = report,
            };
        }

        public static string CreateCorrelationId(string segmentId)
        {
            return CreateAuditId(segmentId);
        }

        public static string BuildStableSegmentId(string wallId, double startMm, double endMm)
        {
            string source = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0}_{1}_{2}", wallId ?? "wall", ToIntegerMillimetres(startMm, "start_mm"),
                ToIntegerMillimetres(endMm, "end_mm"));
            var safe = new string(source.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_'
                ? ch : '_').ToArray());
            return safe.Length <= 96 ? safe : safe.Substring(0, 96);
        }

        private static JObject BuildProblem(
            Cmd_06_ModularSlicing.SafeSegmentData segment,
            JObject ruleset)
        {
            long length = PositiveMillimetres(segment.length, "length");
            long height = PositiveMillimetres(segment.wall_height, "wall_height");
            long thickness = PositiveMillimetres(segment.wall_thickness, "wall_thickness");
            long maximum = PositiveMillimetres(segment.max_limit, "max_limit");
            var forbidden = new JArray();
            var openings = new JArray();

            int openingCount = segment.holes == null ? 0 : segment.holes.Count;
            for (int index = 0; index < openingCount; index++)
            {
                double widthRaw = segment.hole_widths != null && index < segment.hole_widths.Count
                    ? segment.hole_widths[index]
                    : 1000.0;
                long width = PositiveMillimetres(widthRaw, "hole_widths[" + index + "]");
                long center = ToIntegerMillimetres(segment.holes[index], "holes[" + index + "]");
                long start = ToIntegerMillimetres(segment.holes[index] - widthRaw / 2.0,
                    "opening_start[" + index + "]");
                long end = ToIntegerMillimetres(segment.holes[index] + widthRaw / 2.0,
                    "opening_end[" + index + "]");
                start = Math.Max(0, Math.Min(start, length));
                end = Math.Max(0, Math.Min(end, length));
                center = Math.Max(start, Math.Min(center, end));
                if (end <= start)
                    throw new InvalidDataException("Opening interval must have positive width.");

                string openingId = "O" + (index + 1).ToString("D3");
                string intervalId = "F" + (index + 1).ToString("D3");
                long forbiddenStart = Math.Max(0, start - 400);
                long forbiddenEnd = Math.Min(length, end + 400);
                forbidden.Add(new JObject
                {
                    ["interval_id"] = intervalId,
                    ["start_mm"] = forbiddenStart,
                    ["end_mm"] = forbiddenEnd,
                    ["boundary_policy"] = "open",
                    ["source_ref"] = openingId,
                });
                openings.Add(new JObject
                {
                    ["opening_id"] = openingId,
                    ["opening_type"] = "other",
                    ["start_mm"] = start,
                    ["end_mm"] = end,
                    ["center_mm"] = center,
                    ["center_cut_policy"] = "allowed",
                    ["forbidden_interval_ids"] = new JArray(intervalId),
                });
            }

            var mandatorySeams = new JArray();
            if (segment.nodes != null)
            {
                for (int index = 0; index < segment.nodes.Count; index++)
                {
                    long position = ToIntegerMillimetres(segment.nodes[index], "nodes[" + index + "]");
                    if (position <= 0 || position >= length) continue;
                    var exceptions = new JArray();
                    foreach (JObject interval in forbidden.OfType<JObject>())
                    {
                        if ((long)interval["start_mm"] < position && position < (long)interval["end_mm"])
                            exceptions.Add((string)interval["interval_id"]);
                    }
                    mandatorySeams.Add(new JObject
                    {
                        ["seam_id"] = "M" + (index + 1).ToString("D3"),
                        ["position_mm"] = position,
                        ["match_tolerance_mm"] = 0,
                        ["source_type"] = "structural_node",
                        ["exception_for_interval_ids"] = exceptions,
                    });
                }
            }

            var preferredSeams = new JArray();
            if (segment.global_seams != null)
            {
                for (int index = 0; index < segment.global_seams.Count; index++)
                {
                    long position = ToIntegerMillimetres(
                        segment.global_seams[index], "global_seams[" + index + "]");
                    if (position <= 0 || position >= length) continue;
                    preferredSeams.Add(new JObject
                    {
                        ["seam_id"] = "S" + (index + 1).ToString("D3"),
                        ["position_mm"] = position,
                        ["match_tolerance_mm"] = 100,
                        ["source_type"] = "slab_seam",
                    });
                }
            }

            string transportClass = maximum == 2700
                ? "wall_normal_2700"
                : maximum == 4200 ? "wall_special_4200" : "project_specific_" + maximum;
            var wallSegment = new JObject
            {
                ["segment_id"] = segment.segment_id,
                ["length_mm"] = length,
                ["height_mm"] = height,
                ["thickness_mm"] = thickness,
                ["panel_width_limits"] = new JObject
                {
                    ["min_hard_width_mm"] = 900,
                    ["preferred_min_width_mm"] = 1200,
                    ["max_hard_width_mm"] = maximum,
                    ["transport_class"] = transportClass,
                },
                ["openings"] = openings,
                ["forbidden_intervals"] = forbidden,
                ["mandatory_seams"] = mandatorySeams,
                ["preferred_seams"] = preferredSeams,
                ["allow_short_wall_single_panel"] = length < 900,
                ["provenance"] = new JObject
                {
                    ["adapter_id"] = AdapterId,
                    ["adapter_version"] = AdapterVersion,
                },
            };
            return new JObject
            {
                ["schema_id"] = "panelization-problem",
                ["schema_version"] = ContractVersion,
                ["problem_id"] = "axisnetextr/" + segment.segment_id,
                ["problem_kind"] = "wall_p1",
                ["rule_profile_ref"] = new JObject
                {
                    ["id"] = RuleProfileId,
                    ["version"] = RuleProfileVersion,
                    ["sha256"] = CanonicalSha256(ruleset),
                },
                ["coordinate_policy"] = new JObject
                {
                    ["length_unit"] = "mm",
                    ["coordinate_grid_mm"] = 1,
                },
                ["wall_segments"] = new JArray(wallSegment),
                ["metadata"] = new JObject
                {
                    ["producer"] = AdapterId,
                    ["research_contract"] = "P1-Wall-v1",
                    ["building_mapping"] = new JObject
                    {
                        ["mapping_version"] = "p5c2-audit-v1",
                        ["original_physical_wall_uid"] = segment.original_physical_wall_uid,
                        ["wall_stack_id"] = segment.wall_stack_id,
                        ["storey_reference_elevation_mm"] = ToIntegerMillimetres(segment.storey_reference_elevation_mm, "storey_reference_elevation_mm"),
                        ["physical_wall_bottom_elevation_mm"] = ToIntegerMillimetres(segment.physical_wall_bottom_elevation_mm, "physical_wall_bottom_elevation_mm"),
                        ["physical_wall_top_elevation_mm"] = ToIntegerMillimetres(segment.physical_wall_top_elevation_mm, "physical_wall_top_elevation_mm"),
                        ["vertical_joint_gap_from_storey_mm"] = ToIntegerMillimetres(segment.vertical_joint_gap_from_storey_mm, "vertical_joint_gap_from_storey_mm"),
                        ["global_axis_start_mm"] = new JObject
                        {
                            ["x"] = segment.global_axis_start_x_mm,
                            ["y"] = segment.global_axis_start_y_mm,
                        },
                        ["global_axis_end_mm"] = new JObject
                        {
                            ["x"] = segment.global_axis_end_x_mm,
                            ["y"] = segment.global_axis_end_y_mm,
                        },
                        ["original_wall_local_interval_mm"] = new JArray(
                            segment.original_wall_local_start_mm,
                            segment.original_wall_local_end_mm),
                    },
                },
            };
        }

        private static JObject BuildSolution(
            JObject problem,
            Cmd_06_ModularSlicing.SafeSegmentData segment,
            IList<double> submittedCuts,
            string outputKind,
            JObject auditContext)
        {
            long length = PositiveMillimetres(segment.length, "length");
            var panels = new JArray();
            long previous = 0;
            int panelIndex = 0;
            foreach (double cutValue in submittedCuts ?? new List<double>())
            {
                long cut = ToIntegerMillimetres(cutValue, "submitted_cut[" + panelIndex + "]");
                panels.Add(new JObject
                {
                    ["panel_id"] = segment.segment_id + "-P" + (panelIndex + 1).ToString("D3"),
                    ["start_mm"] = previous,
                    ["end_mm"] = cut,
                });
                previous = cut;
                panelIndex++;
            }
            panels.Add(new JObject
            {
                ["panel_id"] = segment.segment_id + "-P" + (panelIndex + 1).ToString("D3"),
                ["start_mm"] = previous,
                ["end_mm"] = length,
            });

            var solverMetadata = new JObject
            {
                ["solver_id"] = "axisnetextr-runtime",
                ["output_kind"] = outputKind,
                ["output_semantics"] = outputKind == "raw_agent"
                    ? "decoded_agent_trajectory_before_external_alignment"
                    : outputKind == "server_selected"
                        ? "server_best_of_n_after_alignment_or_rule_baseline"
                        : "csharp_repaired_deployment_candidate",
                ["adapter_version"] = AdapterVersion,
            };
            if (auditContext != null)
                solverMetadata["audit_context"] = auditContext.DeepClone();

            return new JObject
            {
                ["schema_id"] = "panelization-solution",
                ["schema_version"] = ContractVersion,
                ["problem_id"] = (string)problem["problem_id"],
                ["problem_sha256"] = CanonicalSha256(problem),
                ["solution_id"] = "axisnetextr/" + segment.segment_id + "/" + outputKind,
                ["wall_panelizations"] = new JArray(new JObject
                {
                    ["segment_id"] = segment.segment_id,
                    ["panels"] = panels,
                }),
                ["solver_metadata"] = solverMetadata,
            };
        }

        private static JObject LoadRuleset()
        {
            lock (RulesetLock)
            {
                if (_ruleset != null) return (JObject)_ruleset.DeepClone();
                string configuredRoot = Environment.GetEnvironmentVariable("PRECAST_P1_CONTRACT_ROOT");
                string[] candidates = new[]
                {
                    string.IsNullOrWhiteSpace(configuredRoot) ? null : Path.Combine(configuredRoot, RulesetFileName),
                    Path.Combine(Path.GetDirectoryName(typeof(P1ContractBridge).Assembly.Location), "Contracts", "P1", RulesetFileName),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Contracts", "P1", RulesetFileName),
                    @"F:\PrecastSplitting\research_artifacts\01_problem_definition\contracts\panelization-v1\ruleset-wall-p1-cn-v1.json",
                };
                string path = candidates.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate));
                if (path == null)
                    throw new FileNotFoundException("Frozen P1 ruleset was not found. Set PRECAST_P1_CONTRACT_ROOT.");

                var settings = new JsonLoadSettings
                {
                    CommentHandling = CommentHandling.Ignore,
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                    LineInfoHandling = LineInfoHandling.Load,
                };
                JObject ruleset;
                using (var reader = new JsonTextReader(new StringReader(File.ReadAllText(path, Encoding.UTF8))))
                {
                    reader.FloatParseHandling = FloatParseHandling.Decimal;
                    ruleset = JObject.Load(reader, settings);
                }
                string actualHash = CanonicalSha256(ruleset);
                if (!string.Equals(actualHash, RuleProfileSha256, StringComparison.Ordinal))
                    throw new InvalidDataException("Frozen P1 ruleset hash mismatch: " + actualHash);
                _ruleset = ruleset;
                return (JObject)_ruleset.DeepClone();
            }
        }

        private static string CanonicalSha256(JToken value)
        {
            JToken canonical = Canonicalize(value);
            byte[] bytes = Utf8NoBom.GetBytes(canonical.ToString(Formatting.None));
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static JToken Canonicalize(JToken value)
        {
            if (value is JObject obj)
            {
                var sorted = new JObject();
                foreach (JProperty property in obj.Properties().OrderBy(item => item.Name, StringComparer.Ordinal))
                    sorted.Add(property.Name, Canonicalize(property.Value));
                return sorted;
            }
            if (value is JArray array)
                return new JArray(array.Select(Canonicalize));
            return value.DeepClone();
        }

        private static long PositiveMillimetres(double value, string field)
        {
            long result = ToIntegerMillimetres(value, field);
            if (result <= 0) throw new InvalidDataException(field + " must be positive integer millimetres.");
            return result;
        }

        private static long ToIntegerMillimetres(double value, string field)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException(field + " is not finite.");
            double rounded = Math.Round(value, 0, MidpointRounding.ToEven);
            if (Math.Abs(value - rounded) > 0.5000000001)
                throw new InvalidDataException(field + " exceeds the 0.5 mm conversion limit.");
            if (rounded < long.MinValue || rounded > long.MaxValue)
                throw new InvalidDataException(field + " is outside Int64 range.");
            return checked((long)rounded);
        }

        private static string CreateAuditId(string segmentId)
        {
            string safeSegment = new string((segmentId ?? "segment").Select(ch =>
                char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_').ToArray());
            return DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + safeSegment + "_" +
                   Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static void WriteAuditJson(string auditId, string outputKind, string suffix, JObject value)
        {
            string root = Environment.GetEnvironmentVariable("PRECAST_P1_AUDIT_ROOT");
            if (string.IsNullOrWhiteSpace(root))
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EasyBIM-WallPanel","logs","p1_runtime");
            string directory = Path.Combine(root, DateTime.UtcNow.ToString("yyyy-MM-dd"));
            Directory.CreateDirectory(directory);
            string fileName = auditId + "." + outputKind + "." + suffix + ".json";
            File.WriteAllText(
                Path.Combine(directory, fileName),
                value.ToString(Formatting.Indented) + Environment.NewLine,
                Utf8NoBom);
        }
    }
}
