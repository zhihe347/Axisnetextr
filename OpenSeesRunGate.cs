using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Axisnetextr
{
    /// <summary>
    /// 单个 OpenSees 输出文件的契约检查结果。
    /// </summary>
    public sealed class OpenSeesOutputCheck
    {
        public string FileName = "";
        public long Bytes;
        public int Rows;
        public int Columns;
        public string Sha256 = "";
    }

    /// <summary>
    /// G1 求解结果硬门。Passed=false 时，下游不得解析、配筋或回写。
    /// </summary>
    public sealed class OpenSeesRunValidation
    {
        public bool Passed;
        public string IssueCode = "";
        public string ErrorInfo = "";
        public int ProcessExitCode;
        public int AnalyzeReturnCode = int.MinValue;
        public string SolverStatus = "missing";
        public List<OpenSeesOutputCheck> Outputs = new List<OpenSeesOutputCheck>();
    }

    /// <summary>
    /// OpenSees 运行目录、状态文件和 recorder 输出的独立校验器。
    /// 该类型不依赖 EB API，可由独立测试工程直接编译验证。
    /// </summary>
    public static class OpenSeesRunGate
    {
        public const string StatusFileName = "analysis_status.txt";
        public const string ManifestFileName = "analysis_run_manifest.json";
        public const int DefaultStaticSteps = 10;
        public const int DefaultModeCount = 20;

        public static string CreateRunDirectory(string rootDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(local)) local = Path.GetTempPath();
                rootDirectory = Path.Combine(local, "EasyBIM", "AnalysisRuns");
            }

            Directory.CreateDirectory(rootDirectory);
            string runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture)
                + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string runDirectory = Path.Combine(rootDirectory, runId);
            Directory.CreateDirectory(runDirectory);
            return runDirectory;
        }

        public static OpenSeesRunValidation Validate(
            string runDirectory,
            int processExitCode,
            int expectedNodeCount,
            int expectedBaseNodeCount,
            int expectedSpringCount,
            int expectedStaticSteps = DefaultStaticSteps,
            int expectedModeCount = DefaultModeCount,
            IEnumerable<OpenSeesElementResponseExpectation> expectedElementResponses = null)
        {
            var result = new OpenSeesRunValidation { ProcessExitCode = processExitCode };

            int analyzeCode;
            string solverStatus;
            string statusError;
            bool hasStatus = TryReadSolverStatus(runDirectory, out analyzeCode, out solverStatus, out statusError);
            if (hasStatus)
            {
                result.AnalyzeReturnCode = analyzeCode;
                result.SolverStatus = solverStatus;
            }

            if (processExitCode != 0)
            {
                string processIssueCode = "G1_PROCESS_FAILED";
                if (hasStatus && string.Equals(solverStatus, "stability_failed", StringComparison.Ordinal))
                    processIssueCode = "G1_STABILITY_FAILED";
                else if (hasStatus && string.Equals(solverStatus, "static_failed", StringComparison.Ordinal))
                    processIssueCode = "G1_ANALYSIS_FAILED";
                else if (hasStatus && string.Equals(solverStatus, "modal_failed", StringComparison.Ordinal))
                    processIssueCode = "G1_MODAL_FAILED";
                return Fail(result, processIssueCode, string.Format(
                    CultureInfo.InvariantCulture,
                    "OpenSees 进程退出码为 {0}；analyze={1}，status={2}。",
                    processExitCode,
                    hasStatus ? analyzeCode.ToString(CultureInfo.InvariantCulture) : "missing",
                    hasStatus ? solverStatus : "missing"));
            }

            if (!hasStatus)
                return Fail(result, "G1_STATUS_MISSING", statusError);

            if (analyzeCode != 0)
                return Fail(result, "G1_ANALYSIS_FAILED", "OpenSees analyze 返回非零值: " + analyzeCode.ToString(CultureInfo.InvariantCulture));

            if (!string.Equals(solverStatus, "passed", StringComparison.Ordinal))
                return Fail(result, "G1_SOLVER_STAGE_FAILED", "OpenSees 未到达 passed 状态，实际为: " + solverStatus);

            if (expectedNodeCount <= 0)
                return Fail(result, "G1_OUTPUT_CONTRACT_INVALID", "期望节点数必须大于 0。");
            if (expectedBaseNodeCount <= 0)
                return Fail(result, "G1_OUTPUT_CONTRACT_INVALID", "期望基底节点数必须大于 0。");
            if (expectedStaticSteps <= 0)
                return Fail(result, "G1_OUTPUT_CONTRACT_INVALID", "期望静力步数必须大于 0。");
            if (expectedModeCount < 0)
                return Fail(result, "G1_OUTPUT_CONTRACT_INVALID", "期望模态数不能小于 0。");

            OpenSeesOutputCheck check;
            string error;
            if (!TryValidateNumericMatrix(
                Path.Combine(runDirectory, "displacement.txt"),
                expectedStaticSteps,
                expectedNodeCount * 3,
                0,
                out check,
                out error))
                return Fail(result, ErrorCodeForOutput(error), error);
            result.Outputs.Add(check);

            if (!TryValidateNumericMatrix(
                Path.Combine(runDirectory, "baseReaction.txt"),
                expectedStaticSteps,
                expectedBaseNodeCount * 3,
                0,
                out check,
                out error))
                return Fail(result, ErrorCodeForOutput(error), error);
            result.Outputs.Add(check);

            if (expectedSpringCount > 0)
            {
                if (!TryValidateNumericMatrix(
                    Path.Combine(runDirectory, "springForces.txt"),
                    expectedStaticSteps,
                    0,
                    expectedSpringCount * 3,
                    out check,
                    out error))
                    return Fail(result, ErrorCodeForOutput(error), error);

                if (check.Columns % expectedSpringCount != 0)
                    return Fail(result, "G1_OUTPUT_COLUMN_MISMATCH", string.Format(
                        CultureInfo.InvariantCulture,
                        "springForces.txt 列数 {0} 不能按 {1} 个弹簧等分。",
                        check.Columns,
                        expectedSpringCount));
                result.Outputs.Add(check);
            }

            if (expectedElementResponses != null)
            {
                foreach (OpenSeesElementResponseExpectation response in expectedElementResponses)
                {
                    if (response == null || string.IsNullOrWhiteSpace(response.FileName)
                        || response.ElementCount <= 0 || response.ComponentsPerElement <= 0)
                        return Fail(result, "G1_OUTPUT_CONTRACT_INVALID", "壳单元响应输出契约无效。");
                    if (Path.GetFileName(response.FileName) != response.FileName)
                        return Fail(result, "G1_OUTPUT_CONTRACT_INVALID", "壳单元响应文件名不能包含目录: " + response.FileName);

                    if (!TryValidateNumericMatrix(
                        Path.Combine(runDirectory, response.FileName),
                        expectedStaticSteps,
                        response.ElementCount * response.ComponentsPerElement,
                        0,
                        out check,
                        out error))
                        return Fail(result, ErrorCodeForOutput(error), error);
                    result.Outputs.Add(check);
                }
            }

            for (int mode = 1; mode <= expectedModeCount; mode++)
            {
                string modeFile = "eigen_mode" + mode.ToString(CultureInfo.InvariantCulture) + ".txt";
                if (!TryValidateNumericMatrix(
                    Path.Combine(runDirectory, modeFile),
                    1,
                    expectedNodeCount * 3,
                    0,
                    out check,
                    out error))
                    return Fail(result, ErrorCodeForOutput(error), error);
                result.Outputs.Add(check);
            }

            result.Passed = true;
            result.IssueCode = "";
            result.ErrorInfo = "";
            return result;
        }

        public static string WriteManifest(
            string runDirectory,
            string executablePath,
            string tclPath,
            DateTime startedUtc,
            DateTime endedUtc,
            OpenSeesRunValidation validation)
        {
            if (validation == null) throw new ArgumentNullException("validation");
            Directory.CreateDirectory(runDirectory);

            var artifactPaths = new List<string>();
            AddIfExists(artifactPaths, tclPath);
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "opensees_log.txt"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, StatusFileName));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "displacement.txt"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "baseReaction.txt"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "springForces.txt"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "element_result_map.json"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "structural_model_g0.json"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "opensees_node_map.json"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "connection_topology_g0c.json"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "pre_solve_connection_audit.json"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "analysis_model_3d.html"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "component_demand_envelopes.json"));
            AddIfExists(artifactPaths, Path.Combine(runDirectory, "component_section_force_envelopes.json"));
            foreach (string responsePath in Directory.GetFiles(runDirectory, "*_shell*_forces.txt").OrderBy(p => p, StringComparer.Ordinal))
                AddIfExists(artifactPaths, responsePath);
            foreach (string modePath in Directory.GetFiles(runDirectory, "eigen_mode*.txt").OrderBy(p => p, StringComparer.Ordinal))
                AddIfExists(artifactPaths, modePath);

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"schema_version\": \"1.0.0\",");
            sb.AppendLine("  \"run_id\": " + JsonString(new DirectoryInfo(runDirectory).Name) + ",");
            sb.AppendLine("  \"run_directory\": " + JsonString(Path.GetFullPath(runDirectory)) + ",");
            sb.AppendLine("  \"started_utc\": " + JsonString(startedUtc.ToString("o", CultureInfo.InvariantCulture)) + ",");
            sb.AppendLine("  \"ended_utc\": " + JsonString(endedUtc.ToString("o", CultureInfo.InvariantCulture)) + ",");
            sb.AppendLine("  \"process_exit_code\": " + validation.ProcessExitCode.ToString(CultureInfo.InvariantCulture) + ",");
            sb.AppendLine("  \"analyze_return_code\": " + (validation.AnalyzeReturnCode == int.MinValue ? "null" : validation.AnalyzeReturnCode.ToString(CultureInfo.InvariantCulture)) + ",");
            sb.AppendLine("  \"solver_status\": " + JsonString(validation.SolverStatus) + ",");
            sb.AppendLine("  \"gate_status\": " + JsonString(validation.Passed ? "passed" : "failed") + ",");
            sb.AppendLine("  \"issue_code\": " + JsonString(validation.IssueCode) + ",");
            sb.AppendLine("  \"error_info\": " + JsonString(validation.ErrorInfo) + ",");
            sb.AppendLine("  \"solver\": {");
            sb.AppendLine("    \"executable_path\": " + JsonString(executablePath) + ",");
            sb.AppendLine("    \"executable_sha256\": " + JsonString(File.Exists(executablePath) ? ComputeSha256(executablePath) : "") + "");
            sb.AppendLine("  },");
            sb.AppendLine("  \"artifacts\": [");

            for (int i = 0; i < artifactPaths.Count; i++)
            {
                string path = artifactPaths[i];
                var info = new FileInfo(path);
                sb.AppendLine("    {");
                sb.AppendLine("      \"path\": " + JsonString(path) + ",");
                sb.AppendLine("      \"bytes\": " + info.Length.ToString(CultureInfo.InvariantCulture) + ",");
                sb.AppendLine("      \"sha256\": " + JsonString(ComputeSha256(path)));
                sb.Append("    }");
                sb.AppendLine(i + 1 < artifactPaths.Count ? "," : "");
            }

            sb.AppendLine("  ]");
            sb.AppendLine("}");

            string manifestPath = Path.Combine(runDirectory, ManifestFileName);
            File.WriteAllText(manifestPath, sb.ToString(), new UTF8Encoding(false));
            return manifestPath;
        }

        public static double ParseFiniteInvariant(string token, string context)
        {
            double value;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.IsNaN(value)
                || double.IsInfinity(value))
                throw new InvalidDataException(context + " 包含无效或非有限数值: " + token);
            return value;
        }

        private static OpenSeesRunValidation Fail(OpenSeesRunValidation result, string issueCode, string error)
        {
            result.Passed = false;
            result.IssueCode = issueCode;
            result.ErrorInfo = error ?? "OpenSees 运行校验失败。";
            return result;
        }

        private static bool TryReadSolverStatus(
            string runDirectory,
            out int analyzeCode,
            out string solverStatus,
            out string error)
        {
            analyzeCode = int.MinValue;
            solverStatus = "missing";
            error = "";
            string path = Path.Combine(runDirectory, StatusFileName);
            if (!File.Exists(path))
            {
                error = "未找到机器可读求解状态文件: " + path;
                return false;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                int separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    error = "求解状态文件包含无效行: " + line;
                    return false;
                }
                values[line.Substring(0, separator)] = line.Substring(separator + 1);
            }

            string analyzeText;
            if (!values.TryGetValue("analyze_return_code", out analyzeText)
                || !int.TryParse(analyzeText, NumberStyles.Integer, CultureInfo.InvariantCulture, out analyzeCode))
            {
                error = "求解状态文件缺少有效 analyze_return_code。";
                return false;
            }

            if (!values.TryGetValue("status", out solverStatus) || string.IsNullOrWhiteSpace(solverStatus))
            {
                error = "求解状态文件缺少 status。";
                return false;
            }
            return true;
        }

        private static bool TryValidateNumericMatrix(
            string path,
            int expectedRows,
            int expectedColumns,
            int minimumColumns,
            out OpenSeesOutputCheck check,
            out string error)
        {
            check = null;
            error = "";
            if (!File.Exists(path))
            {
                error = "OUTPUT_MISSING|未找到必要结果文件: " + path;
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length <= 0)
            {
                error = "OUTPUT_EMPTY|必要结果文件为空: " + path;
                return false;
            }

            string[] lines = File.ReadAllLines(path, Encoding.UTF8)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToArray();
            if (lines.Length != expectedRows)
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "OUTPUT_ROW_MISMATCH|{0} 应有 {1} 行，实际 {2} 行。",
                    Path.GetFileName(path),
                    expectedRows,
                    lines.Length);
                return false;
            }

            int columns = -1;
            for (int row = 0; row < lines.Length; row++)
            {
                string[] tokens = lines[row].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (columns < 0) columns = tokens.Length;
                if (tokens.Length != columns)
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "OUTPUT_COLUMN_MISMATCH|{0} 第 {1} 行列数不一致。", Path.GetFileName(path), row + 1);
                    return false;
                }
                if (expectedColumns > 0 && tokens.Length != expectedColumns)
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "OUTPUT_COLUMN_MISMATCH|{0} 应有 {1} 列，实际 {2} 列。",
                        Path.GetFileName(path), expectedColumns, tokens.Length);
                    return false;
                }
                if (minimumColumns > 0 && tokens.Length < minimumColumns)
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "OUTPUT_COLUMN_MISMATCH|{0} 至少应有 {1} 列，实际 {2} 列。",
                        Path.GetFileName(path), minimumColumns, tokens.Length);
                    return false;
                }

                for (int col = 0; col < tokens.Length; col++)
                {
                    double value;
                    if (!double.TryParse(tokens[col], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                        || double.IsNaN(value)
                        || double.IsInfinity(value))
                    {
                        error = string.Format(CultureInfo.InvariantCulture,
                            "OUTPUT_NON_NUMERIC|{0} 第 {1} 行第 {2} 列不是有限数值: {3}",
                            Path.GetFileName(path), row + 1, col + 1, tokens[col]);
                        return false;
                    }
                }
            }

            check = new OpenSeesOutputCheck
            {
                FileName = Path.GetFileName(path),
                Bytes = info.Length,
                Rows = lines.Length,
                Columns = columns,
                Sha256 = ComputeSha256(path)
            };
            return true;
        }

        private static string ErrorCodeForOutput(string error)
        {
            if (string.IsNullOrEmpty(error)) return "G1_OUTPUT_INVALID";
            int separator = error.IndexOf('|');
            string kind = separator > 0 ? error.Substring(0, separator) : "OUTPUT_INVALID";
            return "G1_" + kind;
        }

        private static void AddIfExists(List<string> paths, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                paths.Add(Path.GetFullPath(path));
        }

        private static string ComputeSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static string JsonString(string value)
        {
            if (value == null) return "null";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
