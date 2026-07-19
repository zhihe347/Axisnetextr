using System;
using System.Collections.Generic;
using System.Windows;
using EBAPI.Core;
using GuiDB;

namespace Axisnetextr
{
    public partial class PlugIn_SlicingPanel : Window
    {
        public static PlugIn_SlicingPanel _inst = null;
        private UserInterface ui;
        private Document doc;

        public PlugIn_SlicingPanel(ExternalCommandData commandData)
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
                    this.Left = this.Owner.Left + 200;
                    this.Top = this.Owner.Top + (this.Owner.Height - this.Height) / 2;
                }
            };
        }

        private void btnGenerate_Click(object sender, RoutedEventArgs e)
        {
            bool isSpecialTransport = cmbTransportMode.SelectedIndex == 1;
            string transportLabel = isSpecialTransport ? "特种超宽运输" : "常规标准运输";
            double.TryParse(txtVerticalGap.Text, out double vertGap);
            double.TryParse(txtSlabGap.Text, out double slabGap);

            string steelGrade = "Q235B";
            double steelPricePerKg = 3.5;
            switch (cmbSteelGrade.SelectedIndex)
            {
                case 0: steelGrade = "Q235B"; steelPricePerKg = 3.5; break;
                case 1: steelGrade = "Q355B"; steelPricePerKg = 3.7; break;
                case 2: steelGrade = "Q390";  steelPricePerKg = 3.9; break;
                case 3: steelGrade = "Q420";  steelPricePerKg = 4.1; break;
            }
            double.TryParse(txtDistance.Text, out double distanceKm);
            if (distanceKm <= 0) distanceKm = 100.0;

            LoadingOverlay.Visibility = Visibility.Visible;
            btnGenerate.IsEnabled = false;

            ui.RunInChildThread(async (obj) =>
            {
                try
                {
                    var algorithm = new Cmd_06_ModularSlicing.DrlSlicingAlgorithm();
                    var scoring = new Cmd_06_ModularSlicing.DefaultScoringStrategy();
                    var pipeline = new Cmd_06_ModularSlicing.ModularSlicingPipeline(doc, ui, algorithm, scoring);

                    var result = await pipeline.ExecuteRankedSchemesAsync(
                        isSpecialTransport, vertGap, slabGap,
                        steelGrade, steelPricePerKg, distanceKm);

                    // 3. 仅将“写入 Document”的动作封入事务并在主线程极速执行
                    ui.RunInMainThread(() =>
                    {
                        using (new Transaction($"构件拆分 - {transportLabel}"))
                        {
                            TransManager.TransClose = true;
                            if (result.ApplyModifications != null)
                            {
                                result.ApplyModifications.Invoke();
                            }
                            TransManager.TransClose = false;
                            ui.RedrawAllViews();
                        }
                    });

                    // 4. 更新 UI 显示
                    this.Dispatcher.Invoke(() =>
                    {
                        txtDetails.Text = result.Report;
                        LoadingOverlay.Visibility = Visibility.Collapsed;
                        btnGenerate.IsEnabled = true;
                    });
                }
                catch (Exception ex)
                {
                    // 增加异常保底逻辑，防止子线程报错导致程序无限挂起
                    this.Dispatcher.Invoke(() =>
                    {
                        txtDetails.Text = $"[系统异常] 发生未处理的错误:\n{ex.Message}\n{ex.StackTrace}";
                        LoadingOverlay.Visibility = Visibility.Collapsed;
                        btnGenerate.IsEnabled = true;
                    });
                }
            }, null, false);
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            ui.RunInMainThread(() =>
            {
                using (new Transaction("清理拆分模型"))
                {
                    TransManager.TransClose = true;
                    List<DbElement> toRemove = new List<DbElement>();
                    foreach (DbElement ele in doc.GetElements(doc.ActiveView2D))
                    {
                        if (ele is EbWallPanel || ele is EbSlab || ele is EbWallHole || ele.GetType().Name.Contains("Axis")) toRemove.Add(ele);
                    }
                    foreach (var ele in toRemove) doc.RemoveElement(ele);
                    txtDetails.Text = "清理完成。请重新生成宏观骨架后进行拆分。";
                    TransManager.TransClose = false;
                    ui.RedrawAllViews();
                }
            });
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
    }
}