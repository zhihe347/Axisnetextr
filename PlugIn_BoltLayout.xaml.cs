using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using EBAPI.Core;
using GuiDB;

namespace Axisnetextr
{
    public partial class PlugIn_BoltLayout : ConnectionLayoutPane
    {
        private UserInterface ui;
        private Document doc;

        public PlugIn_BoltLayout(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            InitializeAssistant();
            var economicNodes=SlicingEconomicApplication.NodesFor(doc);
            if(economicNodes!=null)
            {
                txtWidth.Text=economicNodes.VerticalWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtHeight.Text=economicNodes.VerticalHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtPlateThick.Text=economicNodes.PlateThickness.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtBoltDia.Text=economicNodes.BoltDiameter.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtGrooveExt.Text=economicNodes.GrooveExtension.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtGrooveDepth.Text=economicNodes.GrooveDepth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtDetails.Text="已载入当前经济方案的节点参数；修改构造后需要重新进行经济评价。";
            }
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            double[] values;
            if (!ConnectionWindowSupport.ReadDimensions(
                new[] { txtWidth, txtHeight, txtPlateThick, txtBoltDia, txtGrooveExt, txtGrooveDepth },
                new[] { "钢板宽度", "钢板高度", "板厚", "螺栓直径", "凹槽外扩", "凹槽深度" }, txtDetails, out values, 4, 5)) return;
            double pWidth = values[0], pHeight = values[1], pThick = values[2], bDia = values[3], gExt = values[4], gDepth = values[5];

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;

            string report = "";
            try
            {
            using (new Transaction("自动直钢板螺栓排布"))
            {
                TransManager.TransClose = true;
                Cmd_07_BoltLayout.BoltEngine engine = new Cmd_07_BoltLayout.BoltEngine(doc, ui);
                    engine.Progress = (percent, message) =>
                    {
                        txtProgress.Text = message;
                        layoutProgress.IsIndeterminate = false;
                        layoutProgress.Value = percent;
                        ConnectionPlacementUi.Render();
                    };
                    engine.Progress(1, "计算钢板位置");
                report = engine.ExecuteLayout(pWidth, pHeight, pThick, gExt, gDepth, bDia);
                TransManager.TransClose = false;
                ui.RedrawAllViews();
            }
            }
            catch (Exception ex) { report = "布置未完成：" + ex.Message + "。请核查模型后重试。"; }
            finally
            {
                TransManager.TransClose = false;
                txtDetails.Text += "\n\n" + report;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                btnGenerate.IsEnabled = true;
            }
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(Window.GetWindow(this), "清理当前视图的墙板拼缝直钢板，保留墙—楼板节点外侧直板。是否继续？",
                "确认清理范围", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理螺栓图元"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> toRemove = new List<DbElement>();

                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbStraightPlate plate && !plate.Suppress2D
                            && !ConnectionWorkflowRules.IsWallAssemblyPlate(plate.LayoutSourceWallUid, plate.LayoutAssemblyId)) toRemove.Add(ele);
                    }

                    foreach (var ele in toRemove) doc.RemoveElement(ele);

                    // 恢复墙板未扣减状态（直钢板凹槽切在墙上）
                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                        if (ele is EbWallPanel w) { w.Activate(); w.CalSolid(); }


                    txtDetails.Text = $"已清理当前视图的 {toRemove.Count} 个墙板拼缝直钢板；墙—楼板节点外侧直板保留。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
            }
            catch (Exception ex) { txtDetails.Text = "清理未完成：" + ex.Message; }
            finally { TransManager.TransClose = false; }
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) { Window.GetWindow(this)?.Close(); }
    }
}
