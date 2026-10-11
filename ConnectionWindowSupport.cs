using System;
using System.Windows;
using System.Windows.Controls;

namespace Axisnetextr
{
    internal static class ConnectionWindowSupport
    {
        public static void FitToWorkArea(Window window)
        {
            var area = SystemParameters.WorkArea;
            window.Height = Math.Min(window.Height, area.Height);
            window.Width = Math.Min(window.Width, area.Width);
            window.Left = Math.Max(area.Left, Math.Min(window.Left, area.Right - window.Width));
            window.Top = Math.Max(area.Top, Math.Min(window.Top, area.Bottom - window.Height));
        }

        public static bool ReadDimensions(TextBox[] fields, string[] labels, TextBlock feedback, out double[] values, params int[] allowZeroIndices)
        {
            values = new double[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                bool allowZero = Array.IndexOf(allowZeroIndices, i) >= 0;
                if (ConnectionWorkflowRules.TryPositiveDimension(fields[i].Text, out values[i])
                    || (allowZero && values[i] == 0 && double.TryParse(fields[i].Text, out values[i]) && values[i] == 0)) continue;
                feedback.Text = labels[i] + (allowZero ? "：请输入不小于 0" : "：请输入大于 0") + " 的有限数值（单位 mm）。模型尚未修改。";
                fields[i].BringIntoView();
                fields[i].Focus();
                fields[i].SelectAll();
                return false;
            }
            feedback.Text = "参数格式检查通过，正在准备节点布置。";
            return true;
        }
    }
}
