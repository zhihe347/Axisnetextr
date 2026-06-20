using EBAPI.Core;
using GuiDB;
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace Axisnetextr
{
    public partial class PlugIn_WallSlabJoint : Window
    {
        public static PlugIn_WallSlabJoint _inst = null;
        private UserInterface ui;
        private Document doc;

        public PlugIn_WallSlabJoint(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            _inst = this;
            if (System.Windows.Application.Current != null) this.Owner = System.Windows.Application.Current.MainWindow;
            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + 200;
                    this.Top = this.Owner.Top + (this.Owner.Height - this.Height) / 2;
                }
                UpdateMechanicalEstimate();
            };
        }

        // 文本框及下拉菜单改变时触发实时力学验算
        private void OnParameterChanged_Text(object sender, TextChangedEventArgs e) { UpdateMechanicalEstimate(); }
        private void OnParameterChanged_Combo(object sender, SelectionChangedEventArgs e) { UpdateMechanicalEstimate(); }

        /// <summary>
        /// 核心力学验算模块：依据 GB 50017-2017 进行拉剪复合验算
        /// </summary>
        private void UpdateMechanicalEstimate()
        {
            if (txtFinalCapacity == null || cmbSteelGrade == null || cmbBoltGrade == null) return;

            // 1. 读取基本的几何参数
            if (!double.TryParse(txtThick.Text, out double t) ||
                !double.TryParse(txtBoltDia.Text, out double d))
            {
                txtFinalCapacity.Text = "数据无效"; return;
            }

            // 2. 健壮地解析下拉框材质 (兼容带括号说明的复杂文本)
            string boltGradeStr = (cmbBoltGrade.SelectedItem as ComboBoxItem).Content.ToString();
            string steelGradeStr = (cmbSteelGrade.SelectedItem as ComboBoxItem).Content.ToString();

            double fv = 320.0; double ft = 400.0; // 默认 8.8级
            if (boltGradeStr.Contains("4.8")) { fv = 140.0; ft = 170.0; }
            else if (boltGradeStr.Contains("10.9")) { fv = 500.0; ft = 500.0; }

            double fc = 470.0; // 默认 Q355
            if (steelGradeStr.Contains("Q235")) fc = 305.0;
            else if (steelGradeStr.Contains("Q390")) fc = 505.0;
            else if (steelGradeStr.Contains("Q420")) fc = 540.0;
            else if (steelGradeStr.Contains("Q460")) fc = 590.0;

            // 每组节点配置：外侧直板通常有4颗打入墙体，内侧L板共有4颗打入楼板
            int boltsWall = 4;
            int boltsSlab = 4;

            double boltArea = Math.PI * ((d / 2.0) * (d / 2.0));
            double effectiveBoltArea = boltArea * 0.75; // 考虑螺纹有效截面折减

            // 3. 执行验算
            // [抗拔验算] 墙体抗拔 (螺栓受拉控制) - 外直板抗倾覆
            double totalTension = (boltsWall * effectiveBoltArea * ft) / 1000.0;

            // [抗剪验算] 楼板抗剪 (螺栓受剪 + 孔壁承压控制) - 夹心L板防滑移
            double totalBoltShear = (boltsSlab * boltArea * fv) / 1000.0;
            double totalPlateBearing = (boltsSlab * d * t * fc) / 1000.0;
            double finalShear = Math.Min(totalBoltShear, totalPlateBearing);

            // [节点最终承载力] 取抗拔和抗剪中的薄弱项
            double finalCapacity = Math.Min(totalTension, finalShear);

            // 4. 更新UI前端显示
            txtTensionLimit.Text = totalTension.ToString("F1") + " kN";
            txtShearLimit.Text = finalShear.ToString("F1") + " kN";
            txtFinalCapacity.Text = finalCapacity.ToString("F1") + " kN";

            // 5. 打印详尽计算书
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("======= 墙板协同节点三维受力分析 =======");
            sb.AppendLine($"[结构参数] 板厚 t={t}mm | 螺栓 d={d}mm");
            sb.AppendLine($"[节点构成] 墙体抗拔群栓(n={boltsWall}) | 楼板夹心群栓(n={boltsSlab})");
            sb.AppendLine($"[材料取值] {steelGradeStr}(fc={fc}) | {boltGradeStr}(fv={fv}, ft={ft})");
            sb.AppendLine();
            sb.AppendLine("[1] 墙体抗拔验算 (外侧直板抵抗)");
            sb.AppendLine($" 公式: N_t = n * Ae * ft");
            sb.AppendLine($" 计算: {boltsWall} * {effectiveBoltArea:F1} * {ft} / 1000");
            sb.AppendLine($" 结果: {totalTension:F2} kN");
            sb.AppendLine();
            sb.AppendLine("[2] 楼板抗剪验算 (内侧上下L板协同)");
            sb.AppendLine($" 抗剪 (N_v): {boltsSlab} * {boltArea:F1} * {fv} / 1000 = {totalBoltShear:F2} kN");
            sb.AppendLine($" 承压 (N_c): {boltsSlab} * {d} * {t} * {fc} / 1000 = {totalPlateBearing:F2} kN");
            sb.AppendLine($" 楼板侧极限制: {finalShear:F2} kN");
            sb.AppendLine();
            sb.AppendLine("[综合评价]");
            string reason = totalTension < finalShear ? "抗拔(受拉)破坏控制" : "楼板剪切破坏控制";
            sb.AppendLine($" ➤ 节点整体薄弱环承载力: {finalCapacity:F2} kN");
            sb.AppendLine($" ➤ 预估失效模式: {reason}");
            sb.AppendLine("=======================================");
            txtDetails.Text = sb.ToString();
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            // 抓取所有新的参数（匹配您最新的 190x200 设定）
            double.TryParse(txtStrPlateW.Text, out double strW);
            double.TryParse(txtStrPlateH.Text, out double strH);
            double.TryParse(txtLPlateW.Text, out double lw);
            double.TryParse(txtLegLen.Text, out double leg);
            double.TryParse(txtThick.Text, out double thick);
            double.TryParse(txtBoltDia.Text, out double dia);
            double.TryParse(txtEdgeDist.Text, out double edge);
            double.TryParse(txtHoleDepth.Text, out double hDepth);

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;

            ui.RunInChildThread((obj) =>
            {
                string res = "";
                ui.RunInMainThread(() =>
                {
                    using (new Transaction("三维墙板协同连接自动排布"))
                    {
                        TransManager.TransClose = true;
                        Cmd_10_WallSlabJoint.WallSlabEngine engine = new Cmd_10_WallSlabJoint.WallSlabEngine(doc, ui);

                        // 将面板读取的参数传递给算法引擎
                        // 注意后方两个 20.0 是 GrooveExt 和 GrooveDepth，可以直接定死或后续添加到面板中
                        res = engine.ExecuteLayout(strW, strH, lw, leg, thick, dia, edge, 20.0, 20.0, hDepth);

                        TransManager.TransClose = false;
                        ui.RedrawAllViews();
                    }
                });

                // 将运行结果返回前台显示
                this.Dispatcher.Invoke(() =>
                {
                    txtDetails.Text += "\n\n" + res;
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    btnGenerate.IsEnabled = true;
                });
            }, null, false);
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理三维协同节点"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> list = new List<DbElement>();

                    // 找出视图中的所有 直板 和 竖向L板 图元
                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbVerticalLPlate || ele is EbCoverPlate) list.Add(ele);
                    }
                    foreach (var ele in list) doc.RemoveElement(ele);

                    // 恢复楼板和墙板的未扣减状态
                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbWallPanel w) { w.Activate(); w.CalSolid(); }
                        if (ele is EbSlab s)
                        {
                            s.Activate(); s.CalSolid();
                            try
                            {
                                var method = s.GetType().GetMethod("ApplySlabPlateCut");
                                if (method != null) method.Invoke(s, null);
                            }
                            catch { }
                        }
                    }
                    UpdateMechanicalEstimate();
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) { this.Close(); }
        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}