using EB3DDB;
using EB3DMath;
using EBAPI.Elements;
using EBAPI.Core;
using GuiDB;
using GuiMath;
using System.Collections.Generic;

namespace Axisnetextr
{
    internal static class StructuralElementIdentity
    {
        public static void StampWall(EbWallPanel wall, string parentUid, string segmentId)
        {
            wall.ParentElementUid = parentUid ?? "";
            wall.SegmentId = segmentId ?? "";
            wall.ContentFingerprint = ComputeWallFingerprint(wall, wall.ParentElementUid, wall.SegmentId);
        }

        public static void StampSlab(EbSlab slab, string parentUid, string segmentId)
        {
            slab.ParentElementUid = parentUid ?? "";
            slab.SegmentId = segmentId ?? "";
            slab.ContentFingerprint = ComputeSlabFingerprint(slab, slab.ParentElementUid, slab.SegmentId);
        }

        public static string ComputeWallFingerprint(EbWallPanel wall, string parentUid, string segmentId)
        {
            var fields = new List<string>();
            for (int i = 0; i < 2 && i < wall.ConPts.Count; i++) AddPoint(fields, "p" + i, wall.ConPts[i]);
            fields.Add("bot=" + StructuralModelGate.Number(wall.BotBaseElev));
            fields.Add("top=" + StructuralModelGate.Number(wall.TopBaseElev));
            fields.Add("thickness=" + StructuralModelGate.Number(wall.Thickness));
            fields.Add("material=" + (int)wall.MaterialStrength);
            fields.Add("prefab=" + wall.IsPrefab);
            fields.Add("category=" + (int)wall.WallCategory);
            fields.Add("v_dia=" + StructuralModelGate.Number(wall.VerticalRebarDia));
            fields.Add("v_spacing=" + StructuralModelGate.Number(wall.VerticalRebarSpacing));
            fields.Add("h_dia=" + StructuralModelGate.Number(wall.HorizontalRebarDia));
            fields.Add("h_spacing=" + StructuralModelGate.Number(wall.HorizontalRebarSpacing));
            return StructuralModelGate.ComputeContentFingerprint("wall", parentUid, segmentId, fields);
        }

        public static string ComputeSlabFingerprint(EbSlab slab, string parentUid, string segmentId)
        {
            var fields = new List<string>();
            for (int i = 0; i < 4 && i < slab.ConPts.Count; i++) AddPoint(fields, "p" + i, slab.ConPts[i]);
            fields.Add("elevation=" + StructuralModelGate.Number(slab.Elevation));
            fields.Add("thickness=" + StructuralModelGate.Number(slab.Thickness));
            fields.Add("material=" + (int)slab.MaterialStrength);
            fields.Add("prefab=" + slab.IsPrefab);
            fields.Add("tx=" + StructuralModelGate.Number(slab.TopRebarDiaX) + "@" + StructuralModelGate.Number(slab.TopRebarSpacingX));
            fields.Add("ty=" + StructuralModelGate.Number(slab.TopRebarDiaY) + "@" + StructuralModelGate.Number(slab.TopRebarSpacingY));
            fields.Add("bx=" + StructuralModelGate.Number(slab.BotRebarDiaX) + "@" + StructuralModelGate.Number(slab.BotRebarSpacingX));
            fields.Add("by=" + StructuralModelGate.Number(slab.BotRebarDiaY) + "@" + StructuralModelGate.Number(slab.BotRebarSpacingY));
            if(!string.IsNullOrEmpty(slab.CantileverRootEdge))fields.Add("cantilever_root="+slab.CantileverRootEdge);
            return StructuralModelGate.ComputeContentFingerprint("slab", parentUid, segmentId, fields);
        }

        public static StructuralTraceInput BuildWallTrace(EbWallPanel wall)
        {
            bool persisted = HasAny(wall.SlicingSchemeId, wall.ParentElementUid, wall.SegmentId, wall.ContentFingerprint);
            string parent = persisted ? wall.ParentElementUid : wall.UniqueId;
            string segment = persisted ? wall.SegmentId : StructuralModelGate.BuildStableSegmentId("wall", parent, 0, wall.WallLength);
            return new StructuralTraceInput
            {
                ElementUid = wall.UniqueId, ElementType = "wall", SchemeId = wall.SlicingSchemeId,
                ParentUid = wall.ParentElementUid, SegmentId = wall.SegmentId,
                PersistedFingerprint = wall.ContentFingerprint,
                RecomputedFingerprint = ComputeWallFingerprint(wall, parent, segment)
            };
        }

        public static StructuralTraceInput BuildSlabTrace(EbSlab slab)
        {
            bool persisted = HasAny(slab.SlicingSchemeId, slab.ParentElementUid, slab.SegmentId, slab.ContentFingerprint);
            string parent = persisted ? slab.ParentElementUid : slab.UniqueId;
            string segment = persisted ? slab.SegmentId : StructuralModelGate.BuildStableSegmentId("slab", parent, 0, PolygonPerimeter(slab));
            return new StructuralTraceInput
            {
                ElementUid = slab.UniqueId, ElementType = "slab", SchemeId = slab.SlicingSchemeId,
                ParentUid = slab.ParentElementUid, SegmentId = slab.SegmentId,
                PersistedFingerprint = slab.ContentFingerprint,
                RecomputedFingerprint = ComputeSlabFingerprint(slab, parent, segment)
            };
        }

        private static bool HasAny(params string[] values)
        {
            foreach (string value in values) if (!string.IsNullOrWhiteSpace(value)) return true;
            return false;
        }

        private static void AddPoint(List<string> fields, string name, DbPt point)
        {
            fields.Add(name + "=" + StructuralModelGate.Number(point.X) + ","
                + StructuralModelGate.Number(point.Y) + "," + StructuralModelGate.Number(point.Z));
        }

        private static double PolygonPerimeter(EbSlab slab)
        {
            double value = 0;
            for (int i = 0; i < 4 && i < slab.ConPts.Count; i++)
            {
                DbPt a = slab.ConPts[i]; DbPt b = slab.ConPts[(i + 1) % 4];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                value += System.Math.Sqrt(dx * dx + dy * dy);
            }
            return value;
        }
    }
}
