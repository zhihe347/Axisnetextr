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
    public partial class PlugIn_WallSlabJoint : ConnectionLayoutPane
    {
        private UserInterface ui;
        private Document doc;

        public PlugIn_WallSlabJoint(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            InitializeAssistant();
            var economicNodes=SlicingEconomicApplication.NodesFor(doc);
            if(economicNodes!=null)
            {
                txtStrPlateW.Text=economicNodes.CompositeStraightWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtStrPlateH.Text=economicNodes.CompositeStraightHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtLPlateW.Text=economicNodes.CompositeLWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtLegLen.Text=economicNodes.CompositeLeg.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtThick.Text=economicNodes.PlateThickness.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtBoltDia.Text=economicNodes.BoltDiameter.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtEdgeDist.Text=economicNodes.EdgeDistance.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtHoleDepth.Text=economicNodes.HoleDepth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtFeedback.Text="已载入当前经济方案的节点参数；修改构造后需要重新进行经济评价。";
            }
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
            double[] values;
            if (!ConnectionWindowSupport.ReadDimensions(
                new[] { txtStrPlateW, txtStrPlateH, txtLPlateW, txtLegLen, txtThick, txtBoltDia, txtEdgeDist, txtHoleDepth },
                new[] { "直板宽度", "直板高度", "L 板宽度", "L 板肢长", "板厚", "螺栓直径", "退边距", "打孔深度" },
                txtFeedback, out values)) return;
            double strW = values[0], strH = values[1], lw = values[2], leg = values[3],
                thick = values[4], dia = values[5], edge = values[6], hDepth = values[7];
            string fitError = ConnectionWorkflowRules.CheckHoleRows(strW, edge, dia, "直板宽度")
                ?? ConnectionWorkflowRules.CheckHoleRows(lw, edge, dia, "L 板宽度")
                ?? ConnectionWorkflowRules.CheckHoleRows(leg, edge, dia, "L 板肢长");
            if (fitError != null) { txtFeedback.Text = fitError; return; }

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
                    var savedNodes=SlicingEconomicApplication.NodesFor(doc);
                    res = engine.ExecuteLayout(strW, strH, lw, leg, thick, dia, edge, savedNodes?.GrooveExtension ?? 20.0, savedNodes?.GrooveDepth ?? 20.0, hDepth, true, incremental);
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
                txtFeedback.Text = result;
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
            btnClose.IsEnabled = enabled;
        }

        private void PumpLayoutUi(int percent, string message)
        {
            Title = $"墙-板-墙连接：正在布置 {percent}%";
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
            if (MessageBox.Show(Window.GetWindow(this), "清理全部楼层的墙—楼板连接（含连续盖板）。保留墙板及楼板拼缝步骤的连接。是否继续？",
                "确认清理范围", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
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
                                || (ele is EbStraightPlate straight && straight.Suppress2D)
                                || (ele is EbSlabPlate slabPlate && ConnectionWorkflowRules.IsWallAssemblyPlate(slabPlate.LayoutSourceWallUid, slabPlate.LayoutAssemblyId));
                            if (generatedByThisStep && seen.Add(ele.UniqueId))
                            {
                                list.Add(ele);
                                bool lightweight = ele is EbVerticalLPlate lp ? lp.LightweightMode
                                    : ele is EbStraightPlate sp ? sp.LightweightMode
                                    : ele is EbSlabPlate fp ? fp.LightweightMode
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

                    txtFeedback.Text = $"已清理 {list.Count} 个墙—楼板连接构件。可重新布置；请检查节点位置及布置记录。";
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
