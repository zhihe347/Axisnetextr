using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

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
            RunLayout(false);
        }

        private void btnIncremental_Click(object sender, RoutedEventArgs e)
        {
            RunLayout(true);
        }

        private void RunLayout(bool incremental)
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
            SetActionButtonsEnabled(false);
            string originalTitle = Title;
            PumpLayoutUi(1, incremental ? "正在比较模型指纹并定位修改区域" : "正在准备快速墙—楼板—墙连接布置");

            string res = "";
            try
            {
                using (new Transaction("三维墙板协同连接自动排布"))
                {
                    TransManager.TransClose = true;
                    Cmd_10_WallSlabJoint.WallSlabEngine engine = new Cmd_10_WallSlabJoint.WallSlabEngine(doc, ui, PumpLayoutUi);
                    res = engine.ExecuteLayout(strW, strH, lw, leg, thick, dia, edge, 20.0, 20.0, hDepth, true, incremental);
                    ui.RedrawAllViews();
                }
            }
            catch (Exception ex)
            {
                res = "布置失败：" + ex.Message;
            }
            finally
            {
                TransManager.TransClose = false;
                Title = originalTitle;
                txtDetails.Text += "\n\n" + res;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                SetActionButtonsEnabled(true);
            }
        }

        private void btnDetailed_Click(object sender, RoutedEventArgs e)
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            SetActionButtonsEnabled(false);
            string originalTitle = Title;
            PumpLayoutUi(1, "正在准备按需生成精细钢板、螺栓孔与主体切割");
            string result = "";
            try
            {
                using (new Transaction("墙板协同连接精细实体生成"))
                {
                    TransManager.TransClose = true;
                    var engine = new Cmd_10_WallSlabJoint.WallSlabEngine(doc, ui, PumpLayoutUi);
                    result = engine.GenerateDetailedSolids();
                }
            }
            catch (Exception ex) { result = "精细实体生成失败：" + ex.Message; }
            finally
            {
                TransManager.TransClose = false;
                Title = originalTitle;
                txtDetails.Text += "\n\n" + result;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                SetActionButtonsEnabled(true);
            }
        }

        private void SetActionButtonsEnabled(bool enabled)
        {
            btnGenerate.IsEnabled = enabled;
            btnIncremental.IsEnabled = enabled;
            btnDetailed.IsEnabled = enabled;
            btnClear.IsEnabled = enabled;
        }

        private void PumpLayoutUi(int percent, string message)
        {
            Title = $"墙-板-墙连接：正在布置 {percent}%";
            txtDetails.Text = $"运行状态：{message}\n进度：{percent}%\n\n请保持 EasyBIM 与本窗口打开。";
            LoadingOverlay.UpdateLayout();
            var frame = new DispatcherFrame();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new DispatcherOperationCallback(state =>
            {
                ((DispatcherFrame)state).Continue = false;
                return null;
            }), frame);
            Dispatcher.PushFrame(frame);
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理三维协同节点"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> list = new List<DbElement>();
                    HashSet<string> seen = new HashSet<string>();
                    bool hadDetailedConnections = false;
                    var allViews = new List<View> { doc.ActiveView2D };
                    var floorViews = doc.GetViews(ViewFilter.FloorView);
                    if (floorViews != null)
                        foreach (var floorView in floorViews) allViews.Add(doc.GetViewByUniqueId(floorView.UniqueId));

                    // 清理本步骤在所有楼层生成的L板、盖板和隐藏直板；保留墙板拼缝步骤的可见直板。
                    foreach (View view in allViews.Where(v => v != null))
                        foreach (DbElement ele in doc.GetElements(view))
                        {
                            bool generatedByThisStep = ele is EbVerticalLPlate || ele is EbCoverPlate
                                || (ele is EbStraightPlate straight && straight.Suppress2D);
                            if (generatedByThisStep && seen.Add(ele.UniqueId))
                            {
                                list.Add(ele);
                                bool lightweight = ele is EbVerticalLPlate lp ? lp.LightweightMode
                                    : ele is EbStraightPlate sp ? sp.LightweightMode
                                    : ele is EbCoverPlate cp && cp.LightweightMode;
                                if (!lightweight) hadDetailedConnections = true;
                            }
                        }
                    foreach (var ele in list) doc.RemoveElement(ele);

                    // 快速逻辑连接没有切割主体，清理时无需重建全部墙板和楼板。
                    if (hadDetailedConnections)
                    {
                        foreach (View view in allViews.Where(v => v != null))
                        foreach (DbElement ele in doc.GetElements(view))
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
