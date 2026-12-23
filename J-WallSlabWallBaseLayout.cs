using EBAPI.Core;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Axisnetextr
{
    public partial class Cmd_10_WallSlabJoint
    {
        internal const string UpperWallSlabAssembly = StructuralConnectionAudit.UpperWallSlabAssemblyType;

        internal static bool IsUpperWallSlabAssembly(string id)
            => id != null && id.StartsWith(UpperWallSlabAssembly + ":", StringComparison.Ordinal);

        public partial class WallSlabEngine
        {
            private sealed class UpperWallSlabSeat
            {
                public EbSlab Slab;
                public DbPt Outward;
                public double Start;
                public double End;
            }

            private Dictionary<string, int> PlaceUpperWallSlabConnections(List<EbWallPanel> walls, List<EbSlab> slabs,
                Dictionary<string, List<EbWallHole>> openings, Dictionary<string, View> views,
                SlicingNodeDimensions size, HashSet<string> affectedWalls, HashSet<string> affectedSlabs)
            {
                var countByWall = new Dictionary<string, int>();
                var existing = views.Values.Distinct().SelectMany(doc.GetElements).GroupBy(e => e.UniqueId)
                    .Select(g => g.First()).ToList();
                var occupied = existing.Select(WallBaseGrooveBounds).Where(bounds => bounds != null).ToList();
                var through = existing.OfType<EbVerticalLPlate>().Where(p => !string.IsNullOrEmpty(p.LayoutUpperWallUid) &&
                    (p.LayoutAssemblyId.StartsWith(AssemblySingleInterstory + ":", StringComparison.Ordinal) ||
                     p.LayoutAssemblyId.StartsWith(AssemblyDoubleInterstory + ":", StringComparison.Ordinal)))
                    .ToLookup(p => p.LayoutUpperWallUid);
                foreach (var wall in walls.OrderBy(w => w.BotBaseElev)
                    .ThenBy(w => w.ConPts[0].X).ThenBy(w => w.ConPts[0].Y))
                {
                    var start = wall.ConPts[0];
                    var end = wall.ConPts[wall.ConPts.Count - 2];
                    double length = GMath.Distance2D(start, end);
                    if (length < 1) continue;
                    var axis = GetDir(start, end);
                    var levelSlabs = slabs.Where(s => wall.BotBaseElev >= s.Elevation - 1 &&
                        size.EdgeDistance - size.BoltDiameter / 2 >= wall.BotBaseElev - s.Elevation).ToList();
                    if (levelSlabs.Count == 0) continue;

                    var throughOffsets = through[wall.UniqueId].GroupBy(p => p.LayoutAssemblyId)
                        .Select(g => Along(g.First().ConPts[0], start, axis)).ToList();
                    int minimum = MinimumWallJointGroups(length);
                    if (throughOffsets.Count >= minimum) continue;
                    var doorClearance = OpeningExclusions(openings[wall.UniqueId], start, axis,
                        size.CompositeLWidth / 2 + 100, wall.BotBaseElev, wall.BotBaseElev + size.CompositeLeg).ToList();
                    var seats = levelSlabs.SelectMany(s => FindWallBaseSeats(wall, s, walls, doorClearance, size, occupied)).ToList();
                    if (seats.Count == 0) continue;

                    double spacing = size.CompositeLWidth + 2 * size.GrooveExtension;
                    List<double> targets = minimum == 1 ? new List<double> { length / 2 }
                        : throughOffsets.Count == 0
                        ? new List<double> { length / 4, 3 * length / 4 }
                        : new List<double> { throughOffsets[0] <= length / 2 ? 3 * length / 4 : length / 4 };
                    var doorSpans = OpeningExclusions(openings[wall.UniqueId].Where(h => h.IsDoor), start, axis,
                        0, wall.BotBaseElev, wall.BotBaseElev + size.CompositeLeg).ToList();
                    var excluded = throughOffsets.Select(x => Tuple.Create(x - spacing, x + spacing)).ToList();
                    if (throughOffsets.Count == 1)
                        excluded.AddRange(PierExclusion(doorSpans, throughOffsets[0], length));
                    var candidates = seats.SelectMany(seat => SubtractStationExclusions(new[] { Tuple.Create(seat.Start, seat.End) }, excluded)
                        .SelectMany(range => targets.Concat(new[] { range.Item1, range.Item2 })
                            .Select(x => Math.Max(range.Item1, Math.Min(range.Item2, x))).Distinct()
                            .Where(offset => minimum > 1 || Math.Abs(offset - length / 2) <= 0.1)
                            .Select(offset => Tuple.Create(seat, offset)))).OrderBy(q => q.Item1.Slab.UniqueId).ToList();
                    var pair = targets.Count == 2
                        ? (from a in candidates from b in candidates
                           where b.Item2 - a.Item2 >= spacing - 0.1 &&
                               (doorSpans.Count == 0 || doorSpans.Any(h => a.Item2 <= h.Item1 && b.Item2 >= h.Item2))
                           orderby Math.Abs(a.Item2 - targets[0]) + Math.Abs(b.Item2 - targets[1]),
                               a.Item1.Outward.X * b.Item1.Outward.X + a.Item1.Outward.Y * b.Item1.Outward.Y descending
                           select new[] { a, b }).FirstOrDefault()
                        : null;
                    var selected = pair ?? candidates.OrderBy(c => targets.Min(t => Math.Abs(t - c.Item2))).Take(1).ToArray();
                    foreach (var choice in selected)
                    {
                        var seat = choice.Item1;
                        var slab = seat.Slab;
                        var center = new DbPt(start.X + axis.X * choice.Item2, start.Y + axis.Y * choice.Item2, slab.Elevation);
                        var plates = AddUpperWallSlabAssembly(views[wall.UniqueId], wall, slab, center, axis, seat.Outward, size);
                        occupied.AddRange(plates.Select(WallBaseGrooveBounds).Where(bounds => bounds != null));
                        affectedWalls.Add(wall.UniqueId);
                        affectedSlabs.Add(slab.UniqueId);
                    }
                    if (selected.Length > 0) countByWall.Add(wall.UniqueId, selected.Length);
                }
                return countByWall;
            }

            private static IEnumerable<Tuple<double, double>> PierExclusion(List<Tuple<double, double>> doors, double offset, double length)
            {
                if (doors.Count == 0) yield break;
                foreach (var pier in SubtractStationExclusions(new[] { Tuple.Create(0.0, length) }, doors))
                    if (offset >= pier.Item1 && offset <= pier.Item2) yield return pier;
            }

            private IEnumerable<UpperWallSlabSeat> FindWallBaseSeats(EbWallPanel wall, EbSlab slab, List<EbWallPanel> walls,
                List<Tuple<double, double>> openings, SlicingNodeDimensions size, List<double[]> occupied)
            {
                var start = wall.ConPts[0];
                var end = wall.ConPts[wall.ConPts.Count - 2];
                var axis = GetDir(start, end);
                double length = GMath.Distance2D(start, end);
                double wallHalf = wall.Thickness / 2;
                double halfWidth = size.CompositeLWidth / 2 + size.GrooveExtension;
                double endMargin = CompositeJointClearance.Margin(size.CompositeLWidth, size.GrooveExtension);
                double soffit = slab.Elevation - slab.Thickness;
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    var outward = new DbPt(-axis.Y * sign, axis.X * sign, 0);
                    double near = wallHalf - Math.Max(size.GrooveDepth, size.GrooveExtension);
                    double far = wallHalf + size.CompositeLeg + size.GrooveExtension;
                    double lo = 0, hi = length;
                    if (!ClipSlabLine(slab, start, axis, outward, near, ref lo, ref hi) ||
                        !ClipSlabLine(slab, start, axis, outward, far, ref lo, ref hi)) continue;
                    var seats = CompositeJointClearance.Seats(lo, hi, endMargin, InterfaceCuts(wall, slab, walls, start, axis));
                    var lowerWalls = LowerWallFootprints(wall, slab, walls, axis, outward);
                    var conflicts = OccupiedWallBaseRanges(occupied, start, axis, outward, near, far,
                        soffit, slab.Elevation, wall.BotBaseElev + size.CompositeLeg, size.GrooveDepth, halfWidth);
                    foreach (var range in SubtractStationExclusions(seats, openings.Concat(lowerWalls).Concat(conflicts)))
                        yield return new UpperWallSlabSeat { Slab = slab, Outward = outward, Start = range.Item1, End = range.Item2 };
                }
            }

            // 楼板四边界裁出板上水平肢和板底直板共同可用的墙轴区间。
            private static bool ClipSlabLine(EbSlab slab, DbPt start, DbPt axis, DbPt outward, double cross, ref double lo, ref double hi)
            {
                var corners = slab.ConPts.Take(4).ToArray();
                var middle = new DbPt(corners.Average(p => p.X), corners.Average(p => p.Y), 0);
                double x = start.X + outward.X * cross, y = start.Y + outward.Y * cross;
                for (int i = 0; i < corners.Length; i++)
                {
                    var a = corners[i]; var b = corners[(i + 1) % corners.Length];
                    double nx = a.Y - b.Y, ny = b.X - a.X;
                    if ((middle.X - a.X) * nx + (middle.Y - a.Y) * ny < 0) { nx = -nx; ny = -ny; }
                    double distance = (x - a.X) * nx + (y - a.Y) * ny;
                    double direction = axis.X * nx + axis.Y * ny;
                    if (Math.Abs(direction) < 1e-6)
                    {
                        if (distance < -1e-5) return false;
                    }
                    else if (direction > 0) lo = Math.Max(lo, -distance / direction);
                    else hi = Math.Min(hi, -distance / direction);
                    if (lo > hi) return false;
                }
                return true;
            }

            private IEnumerable<Tuple<double, double>> LowerWallFootprints(EbWallPanel wall, EbSlab slab,
                IEnumerable<EbWallPanel> walls, DbPt axis, DbPt outward)
            {
                double soffit = slab.Elevation - slab.Thickness;
                var origin = wall.ConPts[0];
                foreach (var lower in walls.Where(w => w.BotBaseElev < soffit - 10 && w.TopBaseElev >= soffit - 100 &&
                    w.TopBaseElev <= slab.Elevation + 100))
                {
                    var a = lower.ConPts[0]; var b = lower.ConPts[lower.ConPts.Count - 2];
                    var direction = GetDir(a, b);
                    double lateralHalf = Math.Abs(direction.X * axis.X + direction.Y * axis.Y) * lower.Thickness / 2;
                    double acrossA = Along(a, origin, outward), acrossB = Along(b, origin, outward);
                    if (Math.Min(acrossA, acrossB) - lateralHalf >= wall.Thickness / 2 ||
                        Math.Max(acrossA, acrossB) + lateralHalf <= -wall.Thickness / 2) continue;
                    // 这里判定站位处有无下墙。板底直板埋在楼板内，板边余量由板轮廓裁切另行约束。
                    double alongHalf = Math.Abs(direction.X * outward.X + direction.Y * outward.Y) * lower.Thickness / 2;
                    double from = Along(a, origin, axis), to = Along(b, origin, axis);
                    yield return Tuple.Create(Math.Min(from, to) - alongHalf, Math.Max(from, to) + alongHalf);
                }
            }

            private static IEnumerable<Tuple<double, double>> OccupiedWallBaseRanges(List<double[]> occupied,
                DbPt start, DbPt axis, DbPt outward, double near, double far, double soffit, double slabTop,
                double wallLegTop, double grooveDepth, double halfWidth)
            {
                foreach (var box in occupied)
                {
                    bool hitsBottom = box[2] < soffit + grooveDepth - 0.1 && box[5] > soffit + 0.1;
                    bool hitsTop = box[2] < wallLegTop - 0.1 && box[5] > slabTop - grooveDepth + 0.1;
                    if (!hitsBottom && !hitsTop) continue;
                    var corners = from x in new[] { box[0], box[3] } from y in new[] { box[1], box[4] } select new DbPt(x, y, 0);
                    var across = corners.Select(c => Along(c, start, outward)).ToList();
                    if (across.Max() <= near + 0.1 || across.Min() >= far - 0.1) continue;
                    var along = corners.Select(c => Along(c, start, axis)).ToList();
                    yield return Tuple.Create(along.Min() - halfWidth - 0.1, along.Max() + halfWidth + 0.1);
                }
            }

            private static double[] WallBaseGrooveBounds(DbElement element)
            {
                var solid = (element as EbVerticalLPlate)?.GetDrawingCutSolids3D().FirstOrDefault()
                    ?? (element as EbCoverPlate)?.GetDrawingCutSolids3D().FirstOrDefault()
                    ?? (element as EbSlabPlate)?.GetDrawingCutSolids3D().FirstOrDefault();
                return solid == null || solid.IsEmpty() ? null : CompleteNativeDetailGateway.Bounds(solid);
            }

            private DbElement[] AddUpperWallSlabAssembly(View view, EbWallPanel wall, EbSlab slab,
                DbPt center, DbPt axis, DbPt outward, SlicingNodeDimensions size)
            {
                currentSourceWallUid = wall.UniqueId;
                currentUpperWallUid = "";
                currentLayoutSignature = "upper-wall-slab-v2";
                currentAssemblyId = NewAssemblyId(UpperWallSlabAssembly);
                SetSlabOwners(slab);
                RequireJointSeat(center, size.CompositeLWidth);
                var face = new DbPt(center.X + wall.Thickness / 2 * outward.X, center.Y + wall.Thickness / 2 * outward.Y, center.Z);
                var top = new EbVerticalLPlate(face, new DbPt(face.X + axis.X, face.Y + axis.Y, face.Z),
                    new DbPt(face.X - outward.X, face.Y - outward.Y, face.Z), new DbPt(face.X, face.Y, face.Z - 1), doc.IsPreview)
                {
                    IsInitializing = true, PlateWidth = size.CompositeLWidth, WallLegLength = size.CompositeLeg,
                    SlabLegLength = size.CompositeLeg, PlateThickness = size.PlateThickness, BoltDiameter = size.BoltDiameter,
                    EdgeDist = size.EdgeDistance, GrooveExt = size.GrooveExtension, GrooveDepth = size.GrooveDepth, BoltHoleDepth = size.HoleDepth
                };

                // 直板在板底，中心与上侧 L 板水平肢中心同投影。两块钢板使用同一组四孔坐标。
                var bottomCenter = new DbPt(face.X + size.CompositeLeg / 2 * outward.X,
                    face.Y + size.CompositeLeg / 2 * outward.Y, slab.Elevation - slab.Thickness);
                var bottom = new EbCoverPlate(bottomCenter,
                    new DbPt(bottomCenter.X + axis.X, bottomCenter.Y + axis.Y, bottomCenter.Z),
                    new DbPt(bottomCenter.X, bottomCenter.Y, bottomCenter.Z + 1), doc.IsPreview)
                {
                    IsInitializing = true, PlateWidth = size.CompositeLWidth, LegLength = size.CompositeLeg,
                    PlateThickness = size.PlateThickness, BoltDiameter = size.BoltDiameter, EdgeDist = size.EdgeDistance,
                    GrooveExt = size.GrooveExtension, GrooveDepth = size.GrooveDepth, BoltHoleDepth = slab.Thickness,
                    Suppress2D = true
                };
                // The upper wall leg is a single-sided anchor. The slab leg and lower pad form the pair.
                AnalysisIfcExporter.RequirePairs(new DbElement[] { top, bottom }, null, true);
                TagGeneratedElement(top);
                TagGeneratedElement(bottom, slab.UniqueId);
                CompleteConnectionOwnership.Stamp(top, new[] { wall.UniqueId, slab.UniqueId });
                CompleteConnectionOwnership.Stamp(bottom, new[] { slab.UniqueId });
                top.IsInitializing = false;
                bottom.IsInitializing = false;
                foreach (var part in new DbElement[] { top, bottom })
                {
                    doc.AddElement(part, view);
                    RegisterTempCutter(part);
                }
                currentAssemblyId = "";
                return new DbElement[] { top, bottom };
            }
        }
    }
}
