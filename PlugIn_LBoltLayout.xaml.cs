using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using EBAPI.Core;
using GuiDB;

namespace Axisnetextr
{
    public partial class PlugIn_LBoltLayout : ConnectionLayoutPane
    {
        private UserInterface ui;
        private Document doc;

        public PlugIn_LBoltLayout(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            InitializeAssistant();
            var economicNodes=SlicingEconomicApplication.NodesFor(doc);
            if(economicNodes!=null)
            {
                txtBaseLeg.Text=economicNodes.CornerLeg.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtHeight.Text=economicNodes.VerticalHeight.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtPlateThick.Text=economicNodes.PlateThickness.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtBoltDia.Text=economicNodes.BoltDiameter.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtGrooveExt.Text=economicNodes.GrooveExtension.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtGrooveDepth.Text=economicNodes.GrooveDepth.ToString(System.Globalization.CultureInfo.CurrentCulture);
                txtLog.Text="已载入当前经济方案的节点参数；修改构造后需要重新进行经济评价。";
            }
        }

        private void btnRun_Click(object sender, RoutedEventArgs e)
        {
            double[] values;
            if (!ConnectionWindowSupport.ReadDimensions(
                new[] { txtBaseLeg, txtHeight, txtPlateThick, txtBoltDia, txtGrooveExt, txtGrooveDepth },
                new[] { "肢长", "钢板高度", "板厚", "螺栓直径", "凹槽外扩", "凹槽深度" }, txtLog, out values, 4, 5)) return;
            double baseLeg = values[0], pHeight = values[1], pThick = values[2], bDia = values[3], gExt = values[4], gDepth = values[5];

            LoadingOverlay.Visibility = Visibility.Visible;
            btnRun.IsEnabled = false;

            string result = "";
            try
            {
            using (new Transaction("L型钢板自动布置"))
            {
                TransManager.TransClose = true;
                var engine = new Cmd_08_LBoltLayout.LBoltEngine(doc);
                    engine.Progress = (percent, message) =>
                    {
                        txtProgress.Text = message;
                        layoutProgress.IsIndeterminate = false;
                        layoutProgress.Value = percent;
                        ConnectionPlacementUi.Render();
                    };
                    engine.Progress(1, "计算钢板位置");
                result = engine.ExecuteLayout(baseLeg, pHeight, pThick, bDia, gExt, gDepth);
                TransManager.TransClose = false;
                ui.RedrawAllViews();
            }
            }
            catch (Exception ex) { result = "布置未完成：" + ex.Message + "。请核查模型后重试。"; }
            finally
            {
                TransManager.TransClose = false;
                txtLog.Text += "\n\n" + result;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                btnRun.IsEnabled = true;
            }
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(Window.GetWindow(this), "清理当前视图的墙板包角 L 型钢板。是否继续？",
                "确认清理范围", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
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


                    txtLog.Text = "清理完成。所有 L 型包角钢板已被移除。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
            }
            catch (Exception ex) { txtLog.Text = "清理未完成：" + ex.Message; }
            finally { TransManager.TransClose = false; }
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
    }
}
