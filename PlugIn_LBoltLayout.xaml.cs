using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using EBAPI.Core;
using GuiDB;

namespace Axisnetextr
{
    public partial class PlugIn_LBoltLayout : Window
    {
        public static PlugIn_LBoltLayout _inst = null;
        private UserInterface ui;
        private Document doc;

        public PlugIn_LBoltLayout(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            this.Owner = Application.Current?.MainWindow;
            _inst = this;

            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + 200;
                    this.Top = this.Owner.Top + (this.Owner.Height - this.Height) / 2;
                }
                else
                {
                    this.Left = SystemParameters.WorkArea.Width - this.Width - 20;
                    this.Top = 60;
                }
                UpdateMechanicalEstimate();
            };
        }

        private void OnParameterChanged_Text(object sender, TextChangedEventArgs e) { UpdateMechanicalEstimate(); }
        private void OnParameterChanged_Combo(object sender, SelectionChangedEventArgs e) { UpdateMechanicalEstimate(); }

        private void UpdateMechanicalEstimate()
        {
            if (txtFinalCapacity == null || cmbSteelGrade == null || cmbBoltGrade == null || txtLog == null) return;

            if (!double.TryParse(txtPlateThick.Text, out double t) ||
                !double.TryParse(txtBoltDia.Text, out double d))
            {
                txtFinalCapacity.Text = "数据无效";
                return;
            }

            string boltGradeStr = (cmbBoltGrade.SelectedItem as ComboBoxItem).Content.ToString();
            string steelGradeStr = (cmbSteelGrade.SelectedItem as ComboBoxItem).Content.ToString();

            double fv = 320.0;
            if (cmbBoltGrade.SelectedIndex == 0) fv = 140.0;
            else if (cmbBoltGrade.SelectedIndex == 2) fv = 500.0;

            double fc = 470.0;
            switch (cmbSteelGrade.SelectedIndex)
            {
                case 0: fc = 305.0; break;
                case 1: fc = 470.0; break;
                case 2: fc = 505.0; break;
                case 3: fc = 540.0; break;
                case 4: fc = 590.0; break;
            }

            int n = 2; // L型钢板：单肢2颗螺栓
            double boltArea = Math.PI * ((d / 2.0) * (d / 2.0));
            double totalBoltShear = (n * boltArea * fv) / 1000.0;
            double totalPlateBearing = (n * d * t * fc) / 1000.0;
            double finalCapacity = Math.Min(totalBoltShear, totalPlateBearing);

            txtShearLimit.Text = totalBoltShear.ToString("F1") + " kN";
            txtBearingLimit.Text = totalPlateBearing.ToString("F1") + " kN";
            txtFinalCapacity.Text = finalCapacity.ToString("F1") + " kN";

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("======= 节点力学验算书 (依据 GB 50017) =======");
            sb.AppendLine($"[设计参数]");
            sb.AppendLine($" · 钢板厚度(t): {t} mm | 螺栓直径(d): {d} mm");
            sb.AppendLine($" · 单肢螺栓数量(n): {n} 个");
            sb.AppendLine($" · 钢材等级: {steelGradeStr} -> fc={fc} MPa");
            sb.AppendLine($" · 螺栓等级: {boltGradeStr} -> fv={fv} MPa");
            sb.AppendLine();

            sb.AppendLine("[计算过程]");
            sb.AppendLine($" 1. 螺栓抗剪承载力 (单肢{n}颗螺栓):");
            sb.AppendLine($"    公式: N_v = n * (π * d² / 4) * fv");
            sb.AppendLine($"    过程: {n} * (3.14 * {d}² / 4) * {fv} / 1000");
            sb.AppendLine($"    结果: {totalBoltShear:F2} kN");
            sb.AppendLine();

            sb.AppendLine($" 2. 钢板孔壁承压承载力 (单肢{n}个孔):");
            sb.AppendLine($"    公式: N_c = n * d * t * fc");
            sb.AppendLine($"    过程: {n} * {d} * {t} * {fc} / 1000");
            sb.AppendLine($"    结果: {totalPlateBearing:F2} kN");
            sb.AppendLine();

            sb.AppendLine("[验算结论]");
            string limitingFactor = totalBoltShear < totalPlateBearing ? "螺栓抗剪" : "孔壁承压";
            sb.AppendLine($" ➤ 单节点有效设计承载力: {finalCapacity:F2} kN");
            sb.AppendLine($"   (受[{limitingFactor}]强度控制)");
            sb.AppendLine("==========================================");

            txtLog.Text = sb.ToString();
        }

        private void btnRun_Click(object sender, RoutedEventArgs e)
        {
            double.TryParse(txtBaseLeg.Text, out double baseLeg);
            double.TryParse(txtHeight.Text, out double pHeight);
            double.TryParse(txtPlateThick.Text, out double pThick);
            double.TryParse(txtBoltDia.Text, out double bDia);
            double.TryParse(txtGrooveExt.Text, out double gExt);
            double.TryParse(txtGrooveDepth.Text, out double gDepth);

            LoadingOverlay.Visibility = Visibility.Visible;
            btnRun.IsEnabled = false;

            ui.RunInChildThread((obj) =>
            {
                string result = "";
                ui.RunInMainThread(() =>
                {
                    using (new Transaction("L型钢板自动布置"))
                    {
                        TransManager.TransClose = true;
                        var engine = new Cmd_08_LBoltLayout.LBoltEngine(doc);
                        result = engine.ExecuteLayout(baseLeg, pHeight, pThick, bDia, gExt, gDepth);
                        TransManager.TransClose = false;
                        ui.RedrawAllViews();
                    }
                });

                this.Dispatcher.Invoke(() =>
                {
                    txtLog.Text += "\n\n" + result;
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    btnRun.IsEnabled = true;
                });
            }, null, false);
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理L型板"))
                {
                    TransManager.TransClose = true;
                    var elements = doc.GetElements(doc.ActiveView2D);
                    List<DbElement> toRemove = new List<DbElement>();
                    foreach (var ele in elements) if (ele is EbLShapedPlate) toRemove.Add(ele);
                    foreach (var ele in toRemove) doc.RemoveElement(ele);

                    // 恢复墙板未扣减状态（L型钢板凹槽切在墙上）
                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                        if (ele is EbWallPanel w) { w.Activate(); w.CalSolid(); }

                    UpdateMechanicalEstimate();
                    txtLog.Text = "清理完成。所有 L 型包角钢板已被移除。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) => this.Close();
        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}