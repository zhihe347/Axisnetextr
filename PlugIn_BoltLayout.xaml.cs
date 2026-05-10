using System;
using System.Collections.Generic;
using System.Windows;
using EBAPI.Core;
using GuiDB;

namespace Axisnetextr
{
    public partial class PlugIn_BoltLayout : Window
    {
        public static PlugIn_BoltLayout _inst = null;
        private UserInterface ui;
        private Document doc;

        public PlugIn_BoltLayout(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;

            if (Application.Current != null) this.Owner = Application.Current.MainWindow;
            _inst = this;

            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + this.Owner.Width - this.Width - 20;
                    this.Top = this.Owner.Top + 60;
                }
            };
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            double.TryParse(txtWidth.Text, out double pWidth);
            double.TryParse(txtHeight.Text, out double pHeight);
            double.TryParse(txtPlateThick.Text, out double pThick);
            double.TryParse(txtBoltDia.Text, out double bDia);
            double.TryParse(txtGrooveExt.Text, out double gExt);
            double.TryParse(txtGrooveDepth.Text, out double gDepth);

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;

            ui.RunInChildThread((obj) =>
            {
                string report = "";
                ui.RunInMainThread(() =>
                {
                    using (new Transaction("自动直钢板螺栓排布"))
                    {
                        TransManager.TransClose = true;
                        Cmd_07_BoltLayout.BoltEngine engine = new Cmd_07_BoltLayout.BoltEngine(doc, ui);
                        report = engine.ExecuteLayout(pWidth, pHeight, pThick, gExt, gDepth, bDia);
                        TransManager.TransClose = false;
                        ui.RedrawAllViews();
                    }
                });

                this.Dispatcher.Invoke(() =>
                {
                    txtDetails.Text = report;
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    btnGenerate.IsEnabled = true;
                });
            }, null, false);
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理螺栓图元"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> toRemove = new List<DbElement>();

                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbStraightPlate) toRemove.Add(ele);
                    }

                    foreach (var ele in toRemove) doc.RemoveElement(ele);
                    txtDetails.Text = "清理完成。所有直钢板已被移除。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) { this.Close(); }
        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}