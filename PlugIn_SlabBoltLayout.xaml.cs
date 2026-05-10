using System;
using System.Collections.Generic;
using System.Windows;
using EBAPI.Core;
using GuiDB;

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
            // 提取面板上所有的参数
            double.TryParse(txtBaseWidth.Text, out double bWidth);
            double.TryParse(txtBaseHeight.Text, out double bHeight);
            double.TryParse(txtPlateThick.Text, out double pThick);
            double.TryParse(txtBoltDia.Text, out double bDia);
            double.TryParse(txtEdgeDist.Text, out double eDist);
            double.TryParse(txtDefaultGap.Text, out double dGap);

            // 提取新增的凹槽属性
            double.TryParse(txtGrooveExt.Text, out double gExt);
            double.TryParse(txtGrooveDepth.Text, out double gDepth);

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;

            ui.RunInChildThread((obj) =>
            {
                string report = "";
                ui.RunInMainThread(() =>
                {
                    using (new Transaction("自动楼板平钢板排布"))
                    {
                        TransManager.TransClose = true;
                        Cmd_09_SlabBoltLayout.SlabBoltEngine engine = new Cmd_09_SlabBoltLayout.SlabBoltEngine(doc, ui);

                        // 核心：将所有 8 个参数传递给引擎
                        report = engine.ExecuteLayout(bWidth, bHeight, pThick, bDia, eDist, dGap, gExt, gDepth);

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
                using (new Transaction("清理楼板螺栓图元"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> toRemove = new List<DbElement>();

                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbSlabPlate) toRemove.Add(ele);
                    }

                    foreach (var ele in toRemove) doc.RemoveElement(ele);

                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbSlab slab)
                        {
                            slab.Activate();
                            slab.CalSolid();
                        }
                    }

                    txtDetails.Text = "清理完成。所有楼板平钢板已被移除，楼板实体已恢复。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) { this.Close(); }
        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}