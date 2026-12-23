using Microsoft.Win32;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Axisnetextr
{
    public partial class StructuralAnalysisSetupWindow : Window
    {
        public StructuralAnalysisOptions Options { get; private set; }
        public bool IsConfirmed { get; private set; }

        public StructuralAnalysisSetupWindow(StructuralAnalysisOptions options)
        {
            InitializeComponent();
            WorkflowUi.Apply(this);
            Options = options ?? StructuralAnalysisOptions.CreateDefault("");
            Populate();
        }

        private void Populate()
        {
            txtSolverPath.Text = Options.SolverPath;
            SelectTag(cmbSeismicGrade, Options.SeismicGradeOverride.ToString(CultureInfo.InvariantCulture));
            SelectTag(cmbDirection, Options.SeismicDirection);
            SelectTag(cmbConnectionMode, Options.ConnectionConstitutiveMode);
            txtAlphaMax.Text = Format(Options.AlphaMaxOverride);
            txtUnitWeight.Text = Format(Options.ConcreteUnitWeightKNPerM3);
            txtGravityFactor.Text = Format(Options.GravityLoadFactor);
            txtSeismicWeightFactor.Text = Format(Options.SeismicWeightFactor);
            txtSeismicFactor.Text = Format(Options.SeismicLoadFactor);
            txtStaticSteps.Text = Options.StaticSteps.ToString(CultureInfo.InvariantCulture);
            txtMaxIterations.Text = Options.MaxIterations.ToString(CultureInfo.InvariantCulture);
            txtTolerance.Text = Options.ConvergenceTolerance.ToString("0.0e+0", CultureInfo.InvariantCulture);
            txtModeCount.Text = Options.ModeCount.ToString(CultureInfo.InvariantCulture);
            txtShellMeshSize.Text = Format(Options.ShellMeshMaxSizeMm);
            txtTimeout.Text = Options.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            txtDriftDenominator.Text = Format(Options.DriftLimitDenominator);
            txtMinShearRatioPercent.Text = Format(Options.MinShearWeightRatio * 100.0);
        }

        private void btnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "选择 OpenSees.exe", Filter = "OpenSees|OpenSees.exe|可执行文件|*.exe" };
            if (File.Exists(txtSolverPath.Text)) dialog.InitialDirectory = Path.GetDirectoryName(txtSolverPath.Text);
            if (dialog.ShowDialog(this) == true) txtSolverPath.Text = dialog.FileName;
        }

        private void btnRun_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var value = new StructuralAnalysisOptions
                {
                    SolverPath = (txtSolverPath.Text ?? "").Trim(),
                    SeismicGradeOverride = ParseTagInt(cmbSeismicGrade),
                    SeismicDirection = ParseTag(cmbDirection),
                    ConnectionConstitutiveMode = ParseTag(cmbConnectionMode),
                    AlphaMaxOverride = ParseDouble(txtAlphaMax, "αmax"),
                    ConcreteUnitWeightKNPerM3 = ParseDouble(txtUnitWeight, "混凝土重度"),
                    GravityLoadFactor = ParseDouble(txtGravityFactor, "重力荷载系数"),
                    SeismicWeightFactor = ParseDouble(txtSeismicWeightFactor, "重力代表值系数"),
                    SeismicLoadFactor = ParseDouble(txtSeismicFactor, "地震作用放大系数"),
                    StaticSteps = ParseInt(txtStaticSteps, "静力分析步数"),
                    MaxIterations = ParseInt(txtMaxIterations, "最大迭代次数"),
                    ConvergenceTolerance = ParseDouble(txtTolerance, "收敛容差"),
                    ModeCount = ParseInt(txtModeCount, "模态阶数"),
                    ShellMeshMaxSizeMm = ParseDouble(txtShellMeshSize, "四边形壳网格最大边长"),
                    TimeoutSeconds = ParseInt(txtTimeout, "求解超时"),
                    DriftLimitDenominator = ParseDouble(txtDriftDenominator, "位移角限值分母"),
                    MinShearWeightRatio = ParseDouble(txtMinShearRatioPercent, "最小剪重比") / 100.0
                };
                var errors = value.Validate();
                if (errors.Count > 0) { txtValidation.Text = string.Join("\n", errors); txtValidation.BringIntoView(); return; }
                if (string.IsNullOrWhiteSpace(value.SolverPath) || !File.Exists(value.SolverPath))
                {
                    txtValidation.Text = "请选择存在的 OpenSees.exe 后再开始计算。";
                    txtSolverPath.BringIntoView(); txtSolverPath.Focus(); txtSolverPath.SelectAll();
                    return;
                }
                Options = value;
                IsConfirmed = true;
                Close();
            }
            catch (FormatException ex) { txtValidation.Text = ex.Message; }
        }

        private void btnCancel_Click(object sender, RoutedEventArgs e) { IsConfirmed = false; Close(); }
        private static string Format(double value) { return value.ToString("0.########", CultureInfo.InvariantCulture); }
        private static string ParseTag(ComboBox combo) { return ((ComboBoxItem)combo.SelectedItem).Tag.ToString(); }
        private static int ParseTagInt(ComboBox combo) { return int.Parse(ParseTag(combo), CultureInfo.InvariantCulture); }
        private static void SelectTag(ComboBox combo, string tag)
        {
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag.ToString(), tag, StringComparison.Ordinal)) ?? combo.Items[0];
        }
        private static int ParseInt(TextBox box, string name)
        {
            int value;
            if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                box.BringIntoView(); box.Focus(); box.SelectAll();
                throw new FormatException(name + "必须是整数。");
            }
            return value;
        }
        private static double ParseDouble(TextBox box, string name)
        {
            double value;
            string text = (box.Text ?? "").Trim().Replace(',', '.');
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.IsNaN(value) || double.IsInfinity(value))
            {
                box.BringIntoView(); box.Focus(); box.SelectAll();
                throw new FormatException(name + "必须是有限的有效数值。");
            }
            return value;
        }
    }
}
