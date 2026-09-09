using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Axisnetextr
{
    public sealed class StructuralTraceInput
    {
        public string ElementUid { get; set; }
        public string ElementType { get; set; }
        public string SchemeId { get; set; }
        public string ParentUid { get; set; }
        public string SegmentId { get; set; }
        public string PersistedFingerprint { get; set; }
        public string RecomputedFingerprint { get; set; }
    }

    public sealed class StructuralSectionInput
    {
        public string SectionId { get; set; }
        public string ElementUid { get; set; }
        public double TotalThickness { get; set; }
        public IList<double> LayerThicknesses { get; set; } = new List<double>();
    }

    public sealed class StructuralModelGateIssue
    {
        public string Code { get; set; }
        public string ElementUid { get; set; }
        public string Message { get; set; }
    }

    public sealed class StructuralModelGateResult
    {
        public bool Passed { get { return Issues.Count == 0; } }
        public string EffectiveSchemeId { get; set; }
        public string PayloadSha256 { get; set; }
        public IList<StructuralModelGateIssue> Issues { get; } = new List<StructuralModelGateIssue>();
    }

    /// <summary>G0：进入 OpenSees 前验证身份、内容指纹和 LayeredShell 厚度守恒。</summary>
    public static class StructuralModelGate
    {
        public static string Number(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "non-finite";
            return Math.Round(value, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture);
        }

        public static string Sha256(string value)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        public static string BuildStableSegmentId(string elementType, string parentUid, double start, double end)
        {
            string digest = Sha256(string.Join("|", new[]
            {
                elementType ?? string.Empty, parentUid ?? string.Empty, Number(start), Number(end)
            }));
            return (elementType ?? "element").ToLowerInvariant() + "-" + digest.Substring(0, 24);
        }

        public static string ComputeContentFingerprint(
            string elementType, string parentUid, string segmentId, IEnumerable<string> canonicalFields)
        {
            var fields = canonicalFields == null ? new List<string>() : canonicalFields.ToList();
            fields.Sort(StringComparer.Ordinal);
            string payload = string.Join("\n", new[]
            {
                "type=" + (elementType ?? string.Empty),
                "parent=" + (parentUid ?? string.Empty),
                "segment=" + (segmentId ?? string.Empty),
                string.Join("\n", fields)
            });
            return Sha256(payload);
        }

        public static string ComputeSchemeId(
            IEnumerable<string> fingerprints, string sourceGraphSha256, string algorithmMode, string modelSha256)
        {
            var sorted = (fingerprints ?? Enumerable.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .OrderBy(v => v, StringComparer.Ordinal)
                .ToList();
            string payload = "source_graph=" + (sourceGraphSha256 ?? string.Empty)
                + "\nalgorithm=" + (algorithmMode ?? string.Empty)
                + "\nmodel=" + (modelSha256 ?? string.Empty)
                + "\nelements=" + string.Join("\n", sorted);
            return "scheme-sha256:" + Sha256(payload);
        }

        public static StructuralModelGateResult Validate(
            IEnumerable<StructuralTraceInput> traces,
            IEnumerable<StructuralSectionInput> sections,
            string sourceGraphSha256 = null,
            string algorithmMode = null,
            string modelSha256 = null)
        {
            var result = new StructuralModelGateResult();
            var traceList = (traces ?? Enumerable.Empty<StructuralTraceInput>()).ToList();
            var sectionList = (sections ?? Enumerable.Empty<StructuralSectionInput>()).ToList();
            var seenElements = new HashSet<string>(StringComparer.Ordinal);
            var seenSegments = new HashSet<string>(StringComparer.Ordinal);
            var schemes = new HashSet<string>(StringComparer.Ordinal);
            var effectiveFingerprints = new List<string>();
            int tracedCount = 0, nativeCount = 0;

            foreach (StructuralTraceInput trace in traceList)
            {
                string uid = trace.ElementUid ?? string.Empty;
                if (string.IsNullOrWhiteSpace(uid) || !seenElements.Add(uid))
                    Add(result, "G0_ELEMENT_ID_INVALID", uid, "构件 UID 为空或重复。");

                bool any = Has(trace.SchemeId) || Has(trace.ParentUid) || Has(trace.SegmentId) || Has(trace.PersistedFingerprint);
                bool all = Has(trace.SchemeId) && Has(trace.ParentUid) && Has(trace.SegmentId) && Has(trace.PersistedFingerprint);
                if (any && !all)
                {
                    Add(result, "G0_TRACE_INCOMPLETE", uid, "划分追踪字段必须同时完整存在。手工复制或旧版本写入可能破坏了身份链。");
                    continue;
                }
                if (all) tracedCount++; else nativeCount++;

                string effectiveSegment = all ? trace.SegmentId : "native-" + Sha256((trace.ElementType ?? "") + "|" + uid).Substring(0, 24);
                if (!seenSegments.Add(effectiveSegment))
                    Add(result, "G0_SEGMENT_DUPLICATE", uid, "segment_id 重复：" + effectiveSegment);

                if (!Has(trace.RecomputedFingerprint))
                    Add(result, "G0_FINGERPRINT_MISSING", uid, "无法从当前构件内容重新计算指纹。");
                else
                    effectiveFingerprints.Add(trace.RecomputedFingerprint);

                if (all)
                {
                    schemes.Add(trace.SchemeId);
                    if (!string.Equals(trace.PersistedFingerprint, trace.RecomputedFingerprint, StringComparison.OrdinalIgnoreCase))
                        Add(result, "G0_FINGERPRINT_MISMATCH", uid, "当前几何、材料或配筋与划分时内容不一致。");
                }
            }

            if (schemes.Count > 1)
                Add(result, "G0_SCHEME_MIXED", string.Empty, "模型包含多个划分方案，禁止混合进入同一次计算。");
            if (tracedCount > 0 && nativeCount > 0)
                Add(result, "G0_TRACE_MODE_MIXED", string.Empty, "模型同时包含已划分构件和原生未划分构件，需统一来源后再计算。");

            foreach (StructuralSectionInput section in sectionList)
            {
                if (!FinitePositive(section.TotalThickness))
                {
                    Add(result, "G0_SECTION_TOTAL_INVALID", section.ElementUid, "截面总厚度必须是有限正数。");
                    continue;
                }
                if (section.LayerThicknesses == null || section.LayerThicknesses.Count == 0
                    || section.LayerThicknesses.Any(v => !FinitePositive(v)))
                {
                    Add(result, "G0_SECTION_LAYER_INVALID", section.ElementUid, "LayeredShell 每一层厚度都必须是有限正数。");
                    continue;
                }
                double sum = section.LayerThicknesses.Sum();
                double tolerance = Math.Max(1e-6, section.TotalThickness * 1e-9);
                if (Math.Abs(sum - section.TotalThickness) > tolerance)
                    Add(result, "G0_SECTION_THICKNESS_MISMATCH", section.ElementUid,
                        "LayeredShell 分层厚度和 " + Number(sum) + "mm 不等于构件厚度 " + Number(section.TotalThickness) + "mm。");
            }

            result.EffectiveSchemeId = schemes.Count == 1
                ? schemes.First()
                : ComputeSchemeId(effectiveFingerprints, sourceGraphSha256, algorithmMode ?? "native", modelSha256);
            var sectionPayload = sectionList.OrderBy(s => s.SectionId, StringComparer.Ordinal)
                .Select(s => (s.SectionId ?? "") + "|" + Number(s.TotalThickness) + "|"
                    + string.Join(",", (s.LayerThicknesses ?? new List<double>()).Select(Number)));
            result.PayloadSha256 = Sha256(result.EffectiveSchemeId + "\n"
                + string.Join("\n", effectiveFingerprints.OrderBy(v => v, StringComparer.Ordinal)) + "\n"
                + string.Join("\n", sectionPayload));
            return result;
        }

        private static bool Has(string value) { return !string.IsNullOrWhiteSpace(value); }
        private static bool FinitePositive(double value) { return value > 0 && !double.IsNaN(value) && !double.IsInfinity(value); }
        private static void Add(StructuralModelGateResult result, string code, string uid, string message)
        {
            result.Issues.Add(new StructuralModelGateIssue { Code = code, ElementUid = uid, Message = message });
        }
    }
}
