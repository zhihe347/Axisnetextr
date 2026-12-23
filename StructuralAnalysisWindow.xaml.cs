using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Axisnetextr
{
    public partial class StructuralAnalysisWindow : Window
    {
        private StructuralResultData _data;

        public StructuralAnalysisWindow(StructuralResultData data)
        {
            InitializeComponent();
            WorkflowUi.Apply(this);
            _data = data;
            Populate();
        }

        private void Populate()
        {
            // 状态
            if (_data.Success)
            {
                borderStatus.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9));
                txtStatusIcon.Text = "✓";
                txtStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
                txtStatusTitle.Text = "数值求解完成（研究工况）";
                txtStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
                txtStatusSub.Text = string.Format(
                    "当前工况：结构自重 + {0}向等效地震；尚未包含附加恒载、活载及规范荷载组合 — {1} — AnalysisRun: {2}",
                    _data.SeismicDirection,
                    System.IO.Path.GetFileName(_data.ExePath),
                    System.IO.Path.GetFileName(_data.RunDirectory));
            }
            else
            {
                borderStatus.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE));
                txtStatusIcon.Text = "✗";
                txtStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
                txtStatusTitle.Text = (_data.GateIssueCode ?? "").StartsWith("G0C", StringComparison.Ordinal)
                    ? "求解前连接审计未通过" : "求解失败";
                txtStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
                txtStatusSub.Text = string.Format("[{0}] {1}\nAnalysisRun: {2}",
                    string.IsNullOrEmpty(_data.GateIssueCode) ? "G1_UNKNOWN" : _data.GateIssueCode,
                    _data.ErrorInfo,
                    _data.RunDirectory);
            }

            // 模型概要
            txtWallsSlabs.Text = string.Format("{0} 片墙板 + {1} 块楼板", _data.WallCount, _data.SlabCount);
            txtNodesElems.Text = string.Format("{0} / {1} / {2}", _data.TotalNodes, _data.TotalElements, _data.BoltSpringCount);
            txtSpringDetail.Text = string.Format("{0} / {1} / {2} / {3} / {4}", _data.LPlateSprings,
                _data.CoverPlateSprings, _data.SlabPlateSprings, _data.StraightPlateSprings, _data.LShapedPlateSprings);

            if (!_data.Success)
            {
                PopulateBlockedState();
                return;
            }

            // 模态分析
            PopulateModal();

            // 位移
            txtMaxDisp.Text = string.Format("{0:F2} mm  (节点{1})", _data.MaxDisp, _data.MaxDispNode);
            txtHorizVert.Text = string.Format("水平{0:F2} / 竖向{1:F2} mm", _data.MaxHorizDisp, _data.MaxDispZ);
            double driftDenominator = 1.0 / Math.Max(_data.DriftLimit, 1e-12);
            double actualDriftDenominator = _data.DriftRatio > 1e-12 ? 1.0 / _data.DriftRatio : 0.0;
            txtDrift.Text = string.Format("1/{0:F0}  (限值1/{1:F0})  {2}",
                actualDriftDenominator,
                driftDenominator, _data.DriftOK ? "✓" : "✗");

            // 连接验算
            txtForceL.Text = string.Format("利用率 {0:P0}  (逐连接 Fc/Vu)", _data.SpringMaxUtilL);
            txtForceS.Text = string.Format("利用率 {0:P0}  (逐连接 Fc/Vu)", _data.SpringMaxUtilS);
            txtForceSt.Text = string.Format("利用率 {0:P0}  (逐连接 Fc/Vu)", _data.SpringMaxUtilSt);
            if (_data.SpringOverstressCount > 0)
            {
                txtOverstress.Text = string.Format("{0} 个弹簧超限", _data.SpringOverstressCount);
                txtOverstress.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
            }
            else
            {
                txtOverstress.Text = "✓ 所有弹簧满足承载力要求";
                txtOverstress.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
            }

            // 综合判定
            txtCheckDrift.Text = string.Format("位移角 1/{0:F0} < 1/{1:F0}  {2}",
                actualDriftDenominator,
                driftDenominator, _data.DriftOK ? "✓" : "✗");
            txtCheckPeriod.Text = _data.ModalMassCoverageOK
                ? string.Format("周期比 {0:F2} < 0.9  {1}", _data.PeriodRatio, _data.PeriodRatioOK ? "✓" : "✗")
                : string.Format("模态质量不足 X {0:P0} / Y {1:P0}  ✗", _data.CumulativeModePMR_X, _data.CumulativeModePMR_Y);
            double swr = _data.BaseShear / Math.Max(_data.SumFz, 1);
            txtCheckShear.Text = string.Format("剪重比 {0:F1}% > {1:F1}%  {2}",
                swr * 100, _data.MinShearWeightRatio * 100, _data.ShearWeightOK ? "✓" : "✗");
            txtRebarFeedback.Text = "配筋状态：" + _data.RebarSuggestion;

            if (_data.DriftCheckOK && _data.PeriodCheckOK && _data.ShearWeightOK)
            {
                borderVerdict.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9));
                txtVerdict.Text = string.Format("✓ {0}", _data.OverallVerdict);
                txtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            else
            {
                borderVerdict.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xE0));
                txtVerdict.Text = string.Format("{0}", _data.OverallVerdict);
                txtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0x51, 0x00));
            }

        }

        private void PopulateBlockedState()
        {
            bool preSolveBlocked = (_data.GateIssueCode ?? "").StartsWith("G0C", StringComparison.Ordinal);
            string gateName = preSolveBlocked ? "求解前连接审计" : "G1";
            gridModes.Children.Clear();
            gridModes.RowDefinitions.Clear();
            gridModes.ColumnDefinitions.Clear();
            txtPeriodRatio.Text = "模态结果：未计算（" + gateName + "已拦截）";
            txtPeriodRatio.Foreground = new SolidColorBrush(Color.FromRgb(0x75, 0x75, 0x75));
            txtMaxDisp.Text = "未计算（" + gateName + "已拦截）";
            txtHorizVert.Text = "未计算";
            txtDrift.Text = "未计算";
            txtForceL.Text = "未计算";
            txtForceS.Text = "未计算";
            txtForceSt.Text = "未计算";
            txtOverstress.Text = "未执行连接验算";
            txtOverstress.Foreground = new SolidColorBrush(Color.FromRgb(0x75, 0x75, 0x75));
            txtCheckDrift.Text = "位移角：未计算";
            txtCheckPeriod.Text = "周期比：未计算";
            txtCheckShear.Text = "剪重比：未计算";
            txtRebarFeedback.Text = "配筋反馈：已禁止（" + gateName + "未通过）";
            borderVerdict.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE));
            txtVerdict.Text = "✗ 分析结果无效，禁止验算、配筋和回写";
            txtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
        }

        private void PopulateModal()
        {
            gridModes.RowDefinitions.Clear();
            gridModes.Children.Clear();
            gridModes.ColumnDefinitions.Clear();
            gridModes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            gridModes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            gridModes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            gridModes.ColumnDefinitions.Add(new ColumnDefinition());

            var header = new[] { "阶数", "周期(s)", "频率(Hz)", "振型类型" };
            for (int c = 0; c < 4; c++)
            {
                var tb = new TextBlock { Text = header[c], FontSize = 11, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)) };
                Grid.SetRow(tb, 0); Grid.SetColumn(tb, c);
                gridModes.Children.Add(tb);
                gridModes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
            }

            for (int m = 0; m < _data.NumModes; m++)
            {
                gridModes.RowDefinitions.Add(new RowDefinition { Height = new GridLength(20) });
                var vals = new[] {
                    string.Format("T{0}", m + 1),
                    string.Format("{0:F4}", _data.Periods[m]),
                    string.Format("{0:F2}", _data.Freqs[m]),
                    _data.ModeTypes[m]
                };
                for (int c = 0; c < 4; c++)
                {
                    var tb = new TextBlock { Text = vals[c], FontSize = 11,
                        FontFamily = c < 3 ? new System.Windows.Media.FontFamily("Consolas") :
                            new System.Windows.Media.FontFamily("Microsoft YaHei") };
                    if (c == 3 && (_data.ModeTypes[m].Contains("扭转") || _data.ModeTypes[m].Contains("局部")))
                        tb.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
                    Grid.SetRow(tb, m + 1); Grid.SetColumn(tb, c);
                    gridModes.Children.Add(tb);
                }
            }

            // 周期比
            if (!_data.ModalMassCoverageOK)
            {
                txtPeriodRatio.Text = string.Format(
                    "累计模态参与质量 X={0:P1}、Y={1:P1}，未同时达到90%；当前阶数不足，禁止判定整体扭转周期比。",
                    _data.CumulativeModePMR_X, _data.CumulativeModePMR_Y);
                txtPeriodRatio.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
            }
            else if (_data.PeriodRatioOK)
            {
                txtPeriodRatio.Text = string.Format("扭转周期比 Tt/T1 = {0:F2} < 0.9  ✓ 满足抗规要求",
                    _data.PeriodRatio);
                txtPeriodRatio.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            else
            {
                txtPeriodRatio.Text = string.Format("扭转周期比 Tt/T1 = {0:F2} ≥ 0.9  ✗ 超限!",
                    _data.PeriodRatio);
                txtPeriodRatio.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
            }
        }

        private void btn3D_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_data.Html3DPath))
                Process.Start(_data.Html3DPath);
            else
                MessageBox.Show("3D振型文件未生成。", "提示");
        }

        private void btnAnalysisModel_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_data.AnalysisModelHtmlPath))
                Process.Start(_data.AnalysisModelHtmlPath);
            else
                MessageBox.Show("分析模型演示文件未生成。\n请先运行结构计算生成模型。", "提示");
        }

        private void btnOpenTcl_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_data.TclPath))
                Process.Start("notepad.exe", "\"" + _data.TclPath + "\"");
        }

        private void btnOpenLog_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_data.LogPath))
                Process.Start("notepad.exe", "\"" + _data.LogPath + "\"");
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
