using System;
using System.Globalization;

namespace Axisnetextr
{
    // Pure rules shared by the UI and regression tests. No structural design values are changed here.
    internal static class ConnectionWorkflowRules
    {
        public static bool IsWallAssemblyPlate(string sourceWallUid, string assemblyId)
        {
            return !string.IsNullOrWhiteSpace(sourceWallUid) || !string.IsNullOrWhiteSpace(assemblyId);
        }

        public static bool TryPositiveDimension(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float,
                CultureInfo.CurrentCulture, out value) && !double.IsNaN(value)
                && !double.IsInfinity(value) && value > 0;
        }

        public static string CheckHoleRows(double span, double edge, double diameter, string label)
        {
            // Geometric fit only, NOT a code-prescribed bolt spacing or capacity check.
            if (edge < diameter / 2)
                return "退边距小于孔半径，孔洞将越出钢板；请检查退边距与孔径。";
            if (span - 2 * edge < diameter)
                return label + "无法容纳当前两排孔；保持孔数时，该尺寸至少需为 "
                    + (2 * edge + diameter).ToString("0.###", CultureInfo.CurrentCulture)
                    + " mm。请核对参数；未自动改变尺寸或孔数。";
            return null;
        }
    }
}
