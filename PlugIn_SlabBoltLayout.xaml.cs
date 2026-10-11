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
    public partial class PlugIn_SlabBoltLayout : ConnectionLayoutPane
    {
        private UserInterface ui;
        private Document doc;

        public PlugIn_SlabBoltLayout(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            InitializeAssistant();
            var economicNodes=SlicingEconomicApplication.NodesFor(doc);
            if(economicNodes!=null)
            {
                txtBaseWidth.Text=economicNodes.SlabWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtBaseHeight.Text=economicNodes.SlabHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtPlateThick.Text=economicNodes.PlateThickness.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtBoltDia.Text=economicNodes.BoltDiameter.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtEdgeDist.Text=economicNodes.EdgeDistance.ToString(System.Globalization.CultureInfo.CurrentCulture);
                cmbBoltNum.SelectedIndex=economicNodes.SlabBoltCount==2?0:1;
                txtFeedback.Text="已载入当前经济方案的节点参数；修改构造后需要重新进行经济评价。";
            }
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            double[] values;
            if (!ConnectionWindowSupport.ReadDimensions(
                new[] { txtBaseWidth, txtBaseHeight, txtPlateThick, txtBoltDia, txtEdgeDist },
                new[] { "单边宽度", "整体高度", "板厚", "螺栓直径", "退边距" }, txtFeedback, out values)) return;
            double bWidth = values[0], bHeight = values[1], pThick = values[2], bDia = values[3], eDist = values[4];

            // 读取下拉框选中的螺栓数量
            int bNum = int.Parse((cmbBoltNum.SelectedItem as ComboBoxItem).Content.ToString());
            // The engine applies a 50 mm minimum; evaluate the actual value, without silently changing the input.
            double effectiveEdge = Math.Max(eDist, 50.0);
            string fitError = ConnectionWorkflowRules.CheckHoleRows(bHeight, effectiveEdge, bDia, "整体高度");
            if (bNum == 4) fitError = fitError ?? ConnectionWorkflowRules.CheckHoleRows(bWidth, effectiveEdge, bDia, "单边宽度");
            else if (bWidth < bDia) fitError = "单边宽度小于孔径，孔洞会越出钢板。请核对参数。";
            if (fitError != null) { txtFeedback.Text = fitError; return; }
            if (eDist < effectiveEdge)
            {
                txtFeedback.Text = "楼板拼缝布置引擎的现有最小退边距为 50 mm；请将退边距明确设置为至少 50 mm 后再运行。";
                txtEdgeDist.BringIntoView(); txtEdgeDist.Focus(); txtEdgeDist.SelectAll();
                return;
            }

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
                    var savedNodes=SlicingEconomicApplication.NodesFor(doc);
                    res = engine.ExecuteLayout(bWidth, bHeight, pThick, bDia, eDist, bNum, savedNodes?.SlabGap ?? 20.0, savedNodes?.GrooveExtension ?? 20.0, savedNodes?.GrooveDepth ?? 20.0);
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
                txtFeedback.Text = res;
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
                txtFeedback.Text = result;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                btnGenerate.IsEnabled = true;
                btnDetailed.IsEnabled = true;
            }
        }

        private void PumpLayoutUi(int percent, string message)
        {
            Title = $"楼板拼接：正在布置 {percent}%";
            txtProgress.Text = message;
            layoutProgress.Value = percent;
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
            if (MessageBox.Show(Window.GetWindow(this), "清理全部楼层的楼板拼缝平钢板。保留墙—楼板连接的连续盖板及跨洞连接。是否继续？",
                "确认清理范围", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理图元"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> platesToRemove = new List<DbElement>();
                    HashSet<string> affectedSlabIds = new HashSet<string>();
                    HashSet<string> seenPlateIds = new HashSet<string>();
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
                            if (ele is EbSlabPlate plate
                                && !ConnectionWorkflowRules.IsWallAssemblyPlate(plate.LayoutSourceWallUid, plate.LayoutAssemblyId)
                                && seenPlateIds.Add(plate.UniqueId))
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

                    // 更新布置反馈

                    txtFeedback.Text = $"已清理 {platesToRemove.Count} 个楼板拼缝构件，保留墙—楼板节点盖板。请检查节点位置及布置记录。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
            }
            catch (Exception ex) { txtFeedback.Text = "清理未完成：" + ex.Message + "。请检查模型后再操作。"; }
            finally { TransManager.TransClose = false; }
        }


        private void btnClose_Click(object sender, RoutedEventArgs e) { Window.GetWindow(this)?.Close(); }
        private void btnCopyReport_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(txtFeedback.Text + "\n\n" + txtDetails.Text); }
            catch (Exception ex) { txtFeedback.Text = "复制失败，请重试：" + ex.Message; }
        }
    }
}
