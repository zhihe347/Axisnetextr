using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Axisnetextr
{
    // SDK-independent layout input. Native elements remain unchanged during review.
    public sealed class LayoutInputElement
    {
        public string Id { get; set; }
        public string FloorId { get; set; }
        public string FloorName { get; set; }
        public string Kind { get; set; } // wall, slab, opening, auxiliary
        public double[] Geometry { get; set; } = new double[0];
        public string Content { get; set; } // complete adapter fingerprint
        public string Hint { get; set; }
    }

    public sealed class LayoutDecision
    {
        public string Id { get; set; }
        public bool Include { get; set; }
        public bool Reviewed { get; set; }
        public string Note { get; set; }
    }

    public sealed class LayoutReviewPackage
    {
        public int SchemaVersion { get; set; } = 1;
        public string InputFingerprint { get; set; }
        public string ConfirmedFingerprint { get; set; }
        public string ConfirmedUtc { get; set; }
        public bool SupportReviewCompleted { get; set; }
        public string SupportReviewNote { get; set; }
        public List<LayoutInputElement> Inputs { get; set; } = new List<LayoutInputElement>();
        public List<LayoutDecision> Decisions { get; set; } = new List<LayoutDecision>();
    }

    public static class StructuralLayoutWorkflow
    {
        public static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        private static string Hash(Action<BinaryWriter> write)
        {
            using (var ms = new MemoryStream())
            {
                using (var writer = new BinaryWriter(ms, Encoding.UTF8, true)) write(writer);
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }
        public static string InputFingerprint(IEnumerable<LayoutInputElement> inputs)
        {
            if (inputs == null) throw new ArgumentNullException("inputs");
            return Hash(w =>
            {
                foreach (var e in inputs.OrderBy(x => x.Id, StringComparer.Ordinal))
                {
                    w.Write(e.Id ?? ""); w.Write(e.FloorId ?? ""); w.Write(e.FloorName ?? "");
                    w.Write(e.Kind ?? ""); w.Write(e.Content ?? "");
                    w.Write(e.Geometry == null ? -1 : e.Geometry.Length);
                    foreach (var n in e.Geometry ?? new double[0]) w.Write(n);
                }
            });
        }
        private static string DecisionFingerprint(LayoutReviewPackage p)
        {
            return Hash(w =>
            {
                w.Write(p.SchemaVersion); w.Write(p.InputFingerprint ?? "");
                w.Write(p.SupportReviewCompleted); w.Write(p.SupportReviewNote ?? "");
                foreach (var d in p.Decisions.OrderBy(x => x.Id, StringComparer.Ordinal))
                { w.Write(d.Id ?? ""); w.Write(d.Include); w.Write(d.Reviewed); w.Write(d.Note ?? ""); }
            });
        }
        public static LayoutReviewPackage Create(IEnumerable<LayoutInputElement> inputs)
        {
            var p = new LayoutReviewPackage { Inputs = inputs.ToList() };
            p.InputFingerprint = InputFingerprint(p.Inputs);
            p.Decisions = p.Inputs.Select(e => new LayoutDecision {
                Id = e.Id, Include = e.Kind == "wall" || e.Kind == "slab" || e.Kind == "opening",
                Reviewed = false, Note = ""
            }).ToList();
            return p;
        }
        public static List<string> Validate(LayoutReviewPackage p, IEnumerable<LayoutInputElement> current)
        {
            var errors = new List<string>();
            if (p == null || p.SchemaVersion != 1 || p.Inputs == null || p.Decisions == null)
                return new List<string> { "布置数据格式无效。" };
            var now = current == null ? new List<LayoutInputElement>() : current.ToList();
            if (p.Inputs.Count == 0 || now.Count == 0) errors.Add("没有可审核的模型输入。");
            if (p.Inputs.Any(e => e == null || string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.FloorId)))
                return new List<string> { "模型输入缺少构件或楼层标识。" };
            if (p.Decisions.Any(d => d == null || string.IsNullOrWhiteSpace(d.Id)))
                return new List<string> { "布置决定缺少构件标识。" };
            if (p.Inputs.Select(e => e.Id).Distinct().Count() != p.Inputs.Count ||
                p.Decisions.Select(d => d.Id).Distinct().Count() != p.Decisions.Count)
                errors.Add("存在重复构件标识。");
            if (p.Inputs.Any(e => e.Geometry == null || e.Geometry.Length == 0 || e.Geometry.Any(n => !Finite(n))))
                errors.Add("模型中存在缺失或非有限几何坐标。");
            if (p.Inputs.Any(e => e.Kind != "wall" && e.Kind != "slab" && e.Kind != "opening" && e.Kind != "auxiliary"))
                errors.Add("存在未知构件类别。");
            if (InputFingerprint(p.Inputs) != p.InputFingerprint || InputFingerprint(now) != p.InputFingerprint)
                errors.Add("输入模型已变化，须重新读取并审核结构布置；旧确认不再有效。");
            if (!p.Inputs.Select(e => e.Id).OrderBy(x => x).SequenceEqual(p.Decisions.Select(d => d.Id).OrderBy(x => x)))
                errors.Add("布置决定未完整覆盖模型构件。");
            if (p.Decisions.Any(d => !d.Reviewed)) errors.Add("尚有构件未核对用途、几何和是否纳入主体。");
            if (p.Decisions.Any(d => !d.Include && string.IsNullOrWhiteSpace(d.Note)))
                errors.Add("排除的构件必须填写原因；不会删除原模型。");
            var byId = p.Inputs.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
            if (p.Decisions.Any(d => !d.Include && byId.ContainsKey(d.Id) && byId[d.Id].Kind == "opening"))
                errors.Add("洞口不能通过排除来忽略；请先在模型中核对洞口。未纳入墙体的洞口会保留原位。");
            if (p.Decisions.Any(d => d.Include && byId.ContainsKey(d.Id) && byId[d.Id].Kind == "auxiliary"))
                errors.Add("辅助区域或轻钢构件不能进入主体混凝土划分。");
            if (!p.Decisions.Any(d => d.Include && byId.ContainsKey(d.Id) &&
                (byId[d.Id].Kind == "wall" || byId[d.Id].Kind == "slab"))) errors.Add("没有纳入主体的墙或板。");
            if (!p.SupportReviewCompleted || string.IsNullOrWhiteSpace(p.SupportReviewNote))
                errors.Add("须填写墙顶、洞口上部、楼板支承及连接的核对说明，再确认布置；几何提示不替代结构计算。");
            return errors;
        }
        public static List<string> Confirm(LayoutReviewPackage p, IEnumerable<LayoutInputElement> current)
        {
            var errors = Validate(p, current);
            if (p == null) return errors;
            p.ConfirmedFingerprint = null; p.ConfirmedUtc = null;
            if (errors.Count == 0)
            {
                p.ConfirmedFingerprint = DecisionFingerprint(p);
                p.ConfirmedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            }
            return errors;
        }
        public static bool CanSlice(LayoutReviewPackage p, IEnumerable<LayoutInputElement> current, out string reason)
        {
            var errors = Validate(p, current);
            if (errors.Count != 0) { reason = string.Join("\n", errors); return false; }
            if (string.IsNullOrEmpty(p.ConfirmedUtc) || p.ConfirmedFingerprint != DecisionFingerprint(p))
            { reason = "布置尚未确认，或确认后修改了布置决定。"; return false; }
            reason = ""; return true;
        }
        public static HashSet<string> SelectedIds(LayoutReviewPackage p)
        {
            return new HashSet<string>(p.Decisions.Where(x => x.Include).Select(x => x.Id), StringComparer.Ordinal);
        }
    }
}
