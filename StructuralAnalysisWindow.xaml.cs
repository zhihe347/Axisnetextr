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
                txtStatusTitle.Text = "求解成功";
                txtStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
                txtStatusSub.Text = string.Format("OpenSEES 静力+模态分析完成 — {0}",
                    System.IO.Path.GetFileName(_data.ExePath));
            }
            else
            {
                borderStatus.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE));
                txtStatusIcon.Text = "✗";
                txtStatusIcon.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
                txtStatusTitle.Text = "求解失败";
                txtStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
                txtStatusSub.Text = _data.ErrorInfo;
            }

            // 模型概要
            txtWallsSlabs.Text = string.Format("{0} 片墙板 + {1} 块楼板", _data.WallCount, _data.SlabCount);
            txtNodesElems.Text = string.Format("{0} / {1} / {2}", _data.TotalNodes, _data.TotalElements, _data.BoltSpringCount);
            txtSpringDetail.Text = string.Format("{0} / {1} / {2}", _data.LPlateSprings, _data.SlabPlateSprings, _data.StraightPlateSprings);

            // 模态分析
            PopulateModal();

            // 位移
            txtMaxDisp.Text = string.Format("{0:F2} mm  (节点{1})", _data.MaxDisp, _data.MaxDispNode);
            txtHorizVert.Text = string.Format("水平{0:F2} / 竖向{1:F2} mm", _data.MaxHorizDisp, _data.MaxDispZ);
            txtDrift.Text = string.Format("1/{0:F0}  (限值1/1200)  {1}",
                _data.MaxHorizDisp > 0.01 ? _data.MaxWallHeight / _data.MaxHorizDisp : 0,
                _data.DriftOK ? "✓" : "✗");

            // 连接验算
            txtForceL.Text = string.Format("利用率 {0:P0}  (承载力50kN)", _data.SpringMaxUtilL);
            txtForceS.Text = string.Format("利用率 {0:P0}  (承载力30kN)", _data.SpringMaxUtilS);
            txtForceSt.Text = string.Format("利用率 {0:P0}  (承载力40kN)", _data.SpringMaxUtilSt);
            if (_data.SpringOverstressCount > 0)
            {
                txtOverstress.Text = string.Format("⚠ {0}个弹簧超限!", _data.SpringOverstressCount);
                txtOverstress.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
            }
            else
            {
                txtOverstress.Text = "✓ 所有弹簧满足承载力要求";
                txtOverstress.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50));
            }

            // 综合判定
            txtCheckDrift.Text = string.Format("位移角 1/{0:F0} < 1/1200  {1}",
                _data.MaxHorizDisp > 0.01 ? _data.MaxWallHeight / _data.MaxHorizDisp : 0,
                _data.DriftOK ? "✓" : "✗");
            txtCheckPeriod.Text = string.Format("周期比 {0:F2} < 0.9  {1}",
                _data.PeriodRatio, _data.PeriodRatioOK ? "✓" : "✗");
            double swr = _data.BaseShear / Math.Max(_data.SumFz, 1);
            txtCheckShear.Text = string.Format("剪重比 {0:F1}% > 3.2%  {1}",
                swr * 100, _data.ShearWeightOK ? "✓" : "✗");
            txtRebarFeedback.Text = string.Format("墙竖向筋利用率{0:P0} 水平筋{1:P0} → {2}",
                _data.WallVertRebarUtil, _data.WallHorizRebarUtil, _data.RebarSuggestion);

            if (_data.DriftCheckOK && _data.PeriodCheckOK && _data.ShearWeightOK)
            {
                borderVerdict.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9));
                txtVerdict.Text = string.Format("✓ {0}", _data.OverallVerdict);
                txtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            else
            {
                borderVerdict.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xE0));
                txtVerdict.Text = string.Format("⚠ {0}", _data.OverallVerdict);
                txtVerdict.Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0x51, 0x00));
            }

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
                    if (c == 3 && _data.ModeTypes[m].Contains("扭转"))
                        tb.Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x2F, 0x2F));
                    Grid.SetRow(tb, m + 1); Grid.SetColumn(tb, c);
                    gridModes.Children.Add(tb);
                }
            }

            // 周期比
            if (_data.PeriodRatioOK)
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
