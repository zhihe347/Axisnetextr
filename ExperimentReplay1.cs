using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;

namespace Axisnetextr
{
    [CommandType("Complex", "实验复现1")]
    public sealed class Cmd_ExperimentReplay1 : IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        {
            data.UI.RunInMainThread(() =>
            {
                if (PlugIn_SlicingPanel._inst != null)
                {
                    PlugIn_SlicingPanel._inst.OpenExperimentReplay1();
                    PlugIn_SlicingPanel._inst.Activate();
                }
                else
                {
                    var panel = new PlugIn_SlicingPanel(data);
                    panel.Show();
                    panel.OpenExperimentReplay1();
                }
            });
            return Result.Succeeded;
        }
    }

    // Dimensions are finished panel widths, not seam-centre spacings.
    public sealed class ExperimentReplay1 : Cmd_06_ModularSlicing.ISlicingAlgorithm
    {
        public const string Label = "实验复现1";
        public const double Gap = 10;
        public const double CornerGap = 5;
        // Through/dominant ends previously retained zero adjustment. Inset them too.
        // Recessed ends already include thickness + CornerGap; do not subtract twice.
        public static double ApplyCornerInset(double adjustment, bool atJunction)
            => atJunction && Math.Abs(adjustment) < 0.000001 ? -CornerGap : adjustment;

        public static double WallLengthError(double length)
            => Math.Min(Math.Abs(length - 4490), Math.Abs(length - 7190));

        public static List<double> WallCuts(double length)
            => Cuts(length, Math.Abs(length - 4490) < Math.Abs(length - 7190)
                ? new double[] {1490,1490,1490} : new double[] {3590,3590}, "墙段");

        public static List<double> SlabCuts(double length)
        {
            // 7000 is the gross bay width; 6990 is already inset. Preserve both
            // representations without changing panel widths or deducting twice.
            double inset = Math.Abs(length - 7000) <= 0.01 ? CornerGap : 0;
            return Cuts(length - 2 * inset, new double[] {2390,2190,2390}, "楼板")
                .Select(c => c + inset).ToList();
        }

        public static void ValidateSlabBoundary(IList<DbPt> points, string uid)
        {
            // EbSlab stores four perimeter corners followed by a centre grip.
            // Only the first four points form the solid (see EbSlab.CalSolid).
            if (points == null || points.Count < 4)
                throw new InvalidOperationException("实验复现1的楼板缺少四个边界角点：" + uid);
            var p = points.Take(4).ToArray();
            if (p.Any(q => q == null || double.IsNaN(q.X) || double.IsNaN(q.Y)
                || double.IsInfinity(q.X) || double.IsInfinity(q.Y)))
                throw new InvalidOperationException("实验复现1的楼板角点坐标无效：" + uid);
            double ux=p[1].X-p[0].X, uy=p[1].Y-p[0].Y;
            double vx=p[3].X-p[0].X, vy=p[3].Y-p[0].Y;
            double a=Math.Sqrt(ux*ux+uy*uy), b=Math.Sqrt(vx*vx+vy*vy);
            double dx=p[1].X+p[3].X-p[0].X-p[2].X;
            double dy=p[1].Y+p[3].Y-p[0].Y-p[2].Y;
            if (a < 0.01 || b < 0.01 || Math.Abs(ux*vx+uy*vy)/(a*b) > 0.000001
                || Math.Sqrt(dx*dx+dy*dy) > 0.01)
                throw new InvalidOperationException("实验复现1的楼板边界不是有效矩形：" + uid);
        }

        private static List<double> Cuts(double length, double[] widths, string kind)
        {
            double expected = widths.Sum() + Gap * (widths.Length - 1);
            if (double.IsNaN(length) || double.IsInfinity(length) || Math.Abs(length - expected) > 0.01)
                throw new InvalidOperationException(Label + "：" + kind + "净总长为 " + length.ToString("0.###")
                    + " mm，指定板宽及内部拼缝需要 " + expected + " mm。请核对轴线、墙端或板区边界；未调整指定尺寸，未应用方案。");
            var result = new List<double> {0};
            double end = 0;
            for (int i = 0; i < widths.Length - 1; i++)
            {
                end += widths[i];
                result.Add(end + Gap / 2);
                end += Gap;
            }
            result.Add(expected);
            return result;
        }

        public Task<P1AlgorithmResult> CalculateSegmentAsync(Cmd_06_ModularSlicing.SafeSegmentData data)
            => throw new InvalidOperationException("实验复现1必须使用固定净尺寸，不调用预测或规则修复。");
    }
}
