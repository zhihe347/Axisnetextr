using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Axisnetextr
{
    public partial class PlugIn_SlabBoltLayout : Window
    {
        public static PlugIn_SlabBoltLayout _inst = null;
        private UserInterface ui;
        private Document doc;

        public PlugIn_SlabBoltLayout(ExternalCommandData commandData)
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

        // 文本框输入改变时触发
        private void OnParameterChanged(object sender, TextChangedEventArgs e) { UpdateMechanicalEstimate(); }
        private void OnParameterChanged_Text(object sender, TextChangedEventArgs e) { UpdateMechanicalEstimate(); }

        // 下拉菜单选择改变时触发
        private void OnParameterChanged_Combo(object sender, SelectionChangedEventArgs e) { UpdateMechanicalEstimate(); }
        private void OnParameterChangedCombo(object sender, SelectionChangedEventArgs e) { UpdateMechanicalEstimate(); }

        /// <summary>
        /// 核心力学验算逻辑：根据 UI 参数实时更新计算书
        /// </summary>
        private void UpdateMechanicalEstimate()
        {
            // 增加对 cmbBoltNum 的非空检查
            if (txtFinalCapacity == null || cmbSteelGrade == null || cmbBoltGrade == null || cmbBoltNum == null || txtDetails == null) return;

            // 1. 读取几何与数量参数
            if (!double.TryParse(txtPlateThick.Text, out double t) ||
                !double.TryParse(txtBoltDia.Text, out double d))
            {
                txtFinalCapacity.Text = "数据无效";
                return;
            }

            // 获取下拉框选中的螺栓数量 (2 或 4)
            int n = int.Parse((cmbBoltNum.SelectedItem as ComboBoxItem).Content.ToString());

            // 2. 确定材料设计强度 (依据 GB 50017-2017)
            string boltGradeStr = (cmbBoltGrade.SelectedItem as ComboBoxItem).Content.ToString();
            string steelGradeStr = (cmbSteelGrade.SelectedItem as ComboBoxItem).Content.ToString();

            double fv = 320.0; // 8.8级默认
            if (cmbBoltGrade.SelectedIndex == 0) fv = 140.0;      // 4.8级
            else if (cmbBoltGrade.SelectedIndex == 2) fv = 500.0; // 10.9级

            double fc = 470.0; // Q355默认
            switch (cmbSteelGrade.SelectedIndex)
            {
                case 0: fc = 305.0; break; // Q235
                case 1: fc = 470.0; break; // Q355
                case 2: fc = 505.0; break; // Q390
                case 3: fc = 540.0; break; // Q420
                case 4: fc = 590.0; break; // Q460
            }

            // 3. 执行核心逻辑计算
            double boltArea = Math.PI * ((d / 2.0) * (d / 2.0));
            // 抗剪与承压计算均乘以 UI 选择的数量 n
            double totalBoltShear = (n * boltArea * fv) / 1000.0;
            double totalPlateBearing = (n * d * t * fc) / 1000.0;
            double finalCapacity = Math.Min(totalBoltShear, totalPlateBearing);

            // 4. 更新 UI 数值显示
            txtShearLimit.Text = totalBoltShear.ToString("F1") + " kN";
            txtBearingLimit.Text = totalPlateBearing.ToString("F1") + " kN";
            txtFinalCapacity.Text = finalCapacity.ToString("F1") + " kN";

            // 5. 生成详细的计算推导过程
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("======= 节点力学验算书 (依据 GB 50017) =======");
            sb.AppendLine($"[设计参数]");
            sb.AppendLine($" · 钢板厚度(t): {t} mm | 螺栓直径(d): {d} mm");
            sb.AppendLine($" · 单边螺栓数量(n): {n} 个");
            sb.AppendLine($" · 钢材等级: {steelGradeStr} -> fc={fc} MPa");
            sb.AppendLine($" · 螺栓等级: {boltGradeStr} -> fv={fv} MPa");
            sb.AppendLine();

            sb.AppendLine("[计算过程]");
            sb.AppendLine($" 1. 螺栓抗剪承载力 (单侧{n}颗螺栓):");
            sb.AppendLine($"    公式: N_v = n * (π * d² / 4) * fv");
            sb.AppendLine($"    过程: {n} * (3.14 * {d}² / 4) * {fv} / 1000");
            sb.AppendLine($"    结果: {totalBoltShear:F2} kN");
            sb.AppendLine();

            sb.AppendLine($" 2. 钢板孔壁承压承载力 (单侧{n}个孔):");
            sb.AppendLine($"    公式: N_c = n * d * t * fc");
            sb.AppendLine($"    过程: {n} * {d} * {t} * {fc} / 1000");
            sb.AppendLine($"    结果: {totalPlateBearing:F2} kN");
            sb.AppendLine();

            sb.AppendLine("[验算结论]");
            string limitingFactor = totalBoltShear < totalPlateBearing ? "螺栓抗剪" : "孔壁承压";
            sb.AppendLine($" ➤ 单节点有效设计承载力: {finalCapacity:F2} kN");
            sb.AppendLine($"   (受[{limitingFactor}]强度控制)");
            sb.AppendLine("==========================================");

            txtDetails.Text = sb.ToString();
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            // 读取 UI 各项参数
            double.TryParse(txtBaseWidth.Text, out double bWidth);
            double.TryParse(txtBaseHeight.Text, out double bHeight);
            double.TryParse(txtPlateThick.Text, out double pThick);
            double.TryParse(txtBoltDia.Text, out double bDia);
            double.TryParse(txtEdgeDist.Text, out double eDist);

            // 读取下拉框选中的螺栓数量
            int bNum = int.Parse((cmbBoltNum.SelectedItem as ComboBoxItem).Content.ToString());

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;
            btnDetailed.IsEnabled = false;
            string originalTitle = Title;
            PumpLayoutUi(1, "正在准备楼板拼缝连接布置");

            // 直接在主线程执行，避免 RunInChildThread→RunInMainThread 的跨线程 COM 编组死锁
            string res = "";
            try
            {
                using (new Transaction("自动排布"))
                {
                    TransManager.TransClose = true;
                    Cmd_09_SlabBoltLayout.SlabBoltEngine engine = new Cmd_09_SlabBoltLayout.SlabBoltEngine(doc, ui, PumpLayoutUi);
                    res = engine.ExecuteLayout(bWidth, bHeight, pThick, bDia, eDist, bNum, 20.0, 20.0, 20.0);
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
                btnGenerate.IsEnabled = true;
                btnDetailed.IsEnabled = true;
            }
        }

        private void btnDetailed_Click(object sender, RoutedEventArgs e)
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;
            btnDetailed.IsEnabled = false;
            string originalTitle = Title;
            PumpLayoutUi(1, "正在准备生成全部连接的精细实体");
            string result = "";
            try
            {
                using (new Transaction("全部钢板螺栓精细实体生成"))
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
                btnGenerate.IsEnabled = true;
                btnDetailed.IsEnabled = true;
            }
        }

        private void PumpLayoutUi(int percent, string message)
        {
            Title = $"楼板拼接：正在布置 {percent}%";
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
                using (new Transaction("清理图元"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> platesToRemove = new List<DbElement>();
                    HashSet<string> affectedSlabIds = new HashSet<string>();
                    bool hadDetailedConnections = false;

                    // 遍历所有视图（与布置逻辑一致），收集所有平钢板图元
                    var allViews = new List<View> { doc.ActiveView2D };
                    var floorViews = doc.GetViews(ViewFilter.FloorView);
                    if (floorViews != null) foreach (var fvEle in floorViews) allViews.Add(doc.GetViewByUniqueId(fvEle.UniqueId));

                    foreach (var view in allViews)
                    {
                        if (view == null) continue;
                        foreach (DbElement ele in doc.GetElements(view))
                        {
                            if (ele is EbSlabPlate plate)
                            {
                                platesToRemove.Add(ele);
                                if (!plate.LightweightMode) hadDetailedConnections = true;
                            }
                            if (ele is EbSlab slab) affectedSlabIds.Add(slab.UniqueId);
                        }
                    }

                    // 删除所有平钢板
                    foreach (var ele in platesToRemove) doc.RemoveElement(ele);

                    // 快速逻辑连接没有切割楼板，清理时无需重建全部楼板。
                    if (hadDetailedConnections)
                    {
                        foreach (var view in allViews)
                        {
                            if (view == null) continue;
                            foreach (DbElement ele in doc.GetElements(view))
                            {
                                if (ele is EbSlab s && affectedSlabIds.Contains(s.UniqueId))
                                {
                                    s.Activate(); s.CalSolid();
                                }
                            }
                        }
                    }

                    // 重置计算书显示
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
