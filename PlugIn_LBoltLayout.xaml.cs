using System;
using System.Collections.Generic;
using System.Windows;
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

            // 右上角布局
            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + this.Owner.Width - this.Width - 20;
                    this.Top = this.Owner.Top + 60;
                }
                else
                {
                    this.Left = SystemParameters.WorkArea.Width - this.Width - 20;
                    this.Top = 60;
                }
            };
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
                    txtLog.Text = result;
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