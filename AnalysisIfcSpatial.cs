using EBAPI.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Axisnetextr
{
    public sealed partial class AnalysisIfcExporter
    {
        private sealed class SourceStorey
        {
            public string Id, Name;
            public double Elevation;
        }

        private string projectScope;
        private readonly Dictionary<string, SourceStorey> elementLevels = new Dictionary<string, SourceStorey>();
        private readonly HashSet<string> multipleLevels = new HashSet<string>();
        private readonly Dictionary<int, string> productKeys = new Dictionary<int, string>();

        private void CaptureSpatialContext(Document doc)
        {
            if (!string.IsNullOrWhiteSpace(doc.UniqueId)) projectScope = doc.UniqueId;
            var known = new HashSet<string>(elements.Select(e => e.UniqueId));
            foreach (var view in ArrangementModelHost.Floors(doc))
                RegisterStorey(view.UniqueId, view.ViewName, view.BotLevel,
                    doc.GetElements(view).Where(e => known.Contains(e.UniqueId)).Select(e => e.UniqueId));
        }

        internal void RegisterStorey(string id, string name, double bottom, IEnumerable<string> ids)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            var source = new SourceStorey { Id = id, Name = name, Elevation = bottom };
            foreach (var uid in ids)
            {
                if (multipleLevels.Contains(uid)) continue;
                if (elementLevels.TryGetValue(uid, out var previous) && previous.Id != id)
                {
                    multipleLevels.Add(uid);
                    elementLevels.Remove(uid);
                }
                else elementLevels[uid] = source;
            }
        }

        private string SpatialId(string role) => Gid(projectScope + "|" + role);

        private void AddSpatialGroups(Dictionary<int,string> products, bool split, AnalysisIfcModelSummary result)
        {
            bool useLevels = split && elementLevels.Count != 0;
            var fallback = new SourceStorey { Id = "", Name = useLevels ? "楼层待核" : "Structural Model" };
            var groups = products.GroupBy(p => useLevels && elementLevels.TryGetValue(p.Value, out var level) ? level : fallback)
                .OrderBy(g => g.Key.Elevation).ThenBy(g => g.Key.Id, StringComparer.Ordinal);
            var storeys = new List<int>();
            foreach (var group in groups)
            {
                var floor = group.Key;
                if (floor == fallback && useLevels) result.UnassignedCount += group.Count();
                string key = floor == fallback ? (useLevels ? "unassigned" : "analysis") : "view:" + floor.Id;
                // Product vertices use absolute world coordinates. Do not translate
                // them again when adding a floor placement and nominal elevation.
                int placement = AddPlacement(new P(0, 0, floor.Elevation), new P(0, 0, 1));
                int spatial = Add("IFCBUILDINGSTOREY(" + Q(SpatialId("storey:" + key)) + ",#" + ownerHistory +
                    "," + Q(floor.Name) + ",$,$,#" + placement + ",$,$,.ELEMENT.," + F(floor.Elevation) + ")");
                storeys.Add(spatial);
                Add("IFCRELCONTAINEDINSPATIALSTRUCTURE(" + Q(SpatialId("containment:" + key)) + ",#" + ownerHistory +
                    ",$,$,(" + Refs(group.Select(p => p.Key)) + "),#" + spatial + ")");
            }
            if (storeys.Count > 0)
                Add("IFCRELAGGREGATES(" + Q(SpatialId("agg:storey")) + ",#" + ownerHistory +
                    ",$,$,#" + building + ",(" + Refs(storeys) + "))");
            result.StoreyCount = storeys.Count;
        }

        private static void RecordMissingHost(AnalysisIfcModelSummary summary, EbWallHole h, string reason)
        {
            summary.OrphanOpeningCount++;
            string id = h.UniqueId ?? "";
            var point = h.ConPts != null && h.ConPts.Count > 0 ? h.ConPts[0] : null;
            string location = point == null ? "" : string.Format(CultureInfo.InvariantCulture,
                "  ({0:0.#}, {1:0.#}, {2:0.#}) mm", point.X, point.Y, point.Z);
            summary.OpeningIssues.Add((h.IsDoor ? "门洞 " : "窗洞 ") + id.Substring(0, Math.Min(8,id.Length)) +
                location + "  " + reason);
        }

        // Use the original wall plane. Its physical body has already been cut.
        // Both jambs and the full sill-to-head interval must belong to one wall.
        private EbWallPanel FindHost(EbWallHole h, out string reason)
        {
            const double tolerance = 1.0; // Same geometric tolerance as the drawing capture, in mm.
            reason = "洞口控制点或尺寸无效";
            if (h?.ConPts == null || h.ConPts.Count < 2) return null;
            var start = h.ConPts[0];
            var end = h.ConPts[1];
            double x = end.X - start.X, y = end.Y - start.Y;
            double width = Math.Sqrt(x*x + y*y);
            double sill = start.Z + (h.IsDoor ? 0 : h.SillHeight);
            double head = sill + h.OpeningHeight;
            if (!(width > tolerance && h.OpeningWidth > 0 && h.OpeningHeight > 0) ||
                !RebarWorkflow.Finite(width) || !RebarWorkflow.Finite(sill) || !RebarWorkflow.Finite(head) ||
                !(Math.Abs(start.Z - end.Z) <= tolerance) || !(Math.Abs(width - h.OpeningWidth) <= tolerance)) return null;
            if (multipleLevels.Contains(h.UniqueId)) { reason = "洞口跨多个来源楼层"; return null; }
            elementLevels.TryGetValue(h.UniqueId, out var level);
            EbWallPanel match = null;
            reason = "未找到覆盖洞口的同层墙板";
            foreach (var w in walls)
            {
                if (w.ConPts == null || w.ConPts.Count < 2 || !(w.Thickness > 0) ||
                    multipleLevels.Contains(w.UniqueId)) continue;
                elementLevels.TryGetValue(w.UniqueId, out var candidate);
                if (level?.Id != candidate?.Id) continue;
                var a = w.ConPts[0];
                var b = w.ConPts[1];
                double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx*dx + dy*dy);
                if (!(length > tolerance)) continue;
                dx /= length;
                dy /= length;
                double offset1 = (start.X-a.X)*dy - (start.Y-a.Y)*dx;
                double offset2 = (end.X-a.X)*dy - (end.Y-a.Y)*dx;
                if (!(Math.Abs(offset1-offset2) <= tolerance &&
                      Math.Max(Math.Abs(offset1), Math.Abs(offset2)) <= w.Thickness/2 + tolerance)) continue;
                double s1 = (start.X-a.X)*dx + (start.Y-a.Y)*dy;
                double s2 = (end.X-a.X)*dx + (end.Y-a.Y)*dy;
                if (Math.Min(s1,s2) < -tolerance || Math.Max(s1,s2) > length+tolerance)
                {
                    if (Math.Min(s1,s2) < length && Math.Max(s1,s2) > 0) reason = "洞口跨越墙端或分缝";
                    continue;
                }
                if (!(sill >= w.BotBaseElev + w.BotStartOffset - tolerance &&
                      head <= w.TopBaseElev + w.TopStartOffset + tolerance))
                {
                    reason = "洞底或洞顶超出墙板标高";
                    continue;
                }
                if (match != null) { reason = "同时匹配多面墙，需核对宿主"; return null; }
                match = w;
            }
            if (match != null) reason = null;
            return match;
        }
    }
}
