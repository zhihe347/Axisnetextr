using EBAPI.Core;
using GuiDB;
using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FormsDialog = System.Windows.Forms.OpenFileDialog;

namespace Axisnetextr
{
    public partial class PlugIn_ScanCompare : Window
    {
        public static PlugIn_ScanCompare _inst = null;
        private UserInterface ui;
        private Document doc;
        private ScanMeshData scanData;
        private ScanMeshData externalBimData;  // 外部导入的BIM模型
        private BimModelExporter bimData;
        private string lastFilePath;
        private bool scanLoaded, bimReady;
        private TextBlock txtStlPath, txtStlInfo, txtBimInfo, txtStatus;
        private TextBox txtDevMax, txtMaxFaces;
        private Button btnLoad, btnExportBim, btnImportBim, btnCompare, btnClose;

        public PlugIn_ScanCompare(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;
            if (Application.Current != null)
                this.Owner = Application.Current.MainWindow;
            _inst = this;
            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                { this.Left = this.Owner.Left + 250; this.Top = this.Owner.Top + 80; }
            };
            BuildUI();
        }

        private void BuildUI()
        {
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ── 1. 加载扫描文件 ──
            var gb1 = new GroupBox { Header = "1. 加载扫描文件", Margin = new Thickness(0, 0, 0, 8), BorderBrush = Brushes.LightGray, Padding = new Thickness(5) };
            Grid.SetRow(gb1, 0);
            var sp1 = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            var gridStl = new Grid();
            gridStl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            gridStl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            txtStlPath = new TextBlock { Text = "未选择扫描文件", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
            Grid.SetColumn(txtStlPath, 0);
            btnLoad = new Button { Content = "选择扫描文件", Width = 90, Height = 26 };
            btnLoad.Click += btnLoad_Click;
            Grid.SetColumn(btnLoad, 1);
            gridStl.Children.Add(txtStlPath); gridStl.Children.Add(btnLoad);
            sp1.Children.Add(gridStl);
            txtStlInfo = new TextBlock { FontSize = 10, Foreground = Brushes.Gray, Margin = new Thickness(0, 3, 0, 0) };
            sp1.Children.Add(txtStlInfo);
            gb1.Content = sp1;
            rootGrid.Children.Add(gb1);

            // ── 2. 导出 BIM ──
            var gb2 = new GroupBox { Header = "2. BIM参考模型", Margin = new Thickness(0, 0, 0, 8), BorderBrush = Brushes.LightGray, Padding = new Thickness(5) };
            Grid.SetRow(gb2, 1);
            var sp2 = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            btnExportBim = new Button { Content = "从当前EasyBIM模型导出", Width = 180, Height = 26 };
            btnExportBim.Click += btnExportBim_Click;
            sp2.Children.Add(btnExportBim);
            btnImportBim = new Button { Content = "从外部文件导入 (STL/OBJ)", Width = 180, Height = 26, Margin = new Thickness(0, 4, 0, 0) };
            btnImportBim.Click += btnImportBim_Click;
            sp2.Children.Add(btnImportBim);
            txtBimInfo = new TextBlock { FontSize = 10, Foreground = Brushes.Gray, Margin = new Thickness(0, 3, 0, 0) };
            sp2.Children.Add(txtBimInfo);
            gb2.Content = sp2;
            rootGrid.Children.Add(gb2);

            // ── 3. 参数 ──
            var gb3 = new GroupBox { Header = "3. 色差图参数", Margin = new Thickness(0, 0, 0, 8), BorderBrush = Brushes.LightGray, Padding = new Thickness(5) };
            Grid.SetRow(gb3, 2);
            var sp3 = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            var g1 = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g1.Children.Add(new TextBlock { Text = "色差范围(mm):", VerticalAlignment = VerticalAlignment.Center, Width = 105 });
            txtDevMax = new TextBox { Text = "50", Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
            Grid.SetColumn(txtDevMax, 1); g1.Children.Add(txtDevMax);
            sp3.Children.Add(g1);
            var g2 = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            g2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g2.Children.Add(new TextBlock { Text = "最大点数/面数:", VerticalAlignment = VerticalAlignment.Center, Width = 105 });
            txtMaxFaces = new TextBox { Text = "1000000", Height = 24, VerticalContentAlignment = VerticalAlignment.Center };
            Grid.SetColumn(txtMaxFaces, 1); g2.Children.Add(txtMaxFaces);
            sp3.Children.Add(g2);
            gb3.Content = sp3;
            rootGrid.Children.Add(gb3);

            // ── 4. 状态 ──
            var border = new Border { BorderBrush = Brushes.DarkGray, BorderThickness = new Thickness(1), Background = Brushes.White, Margin = new Thickness(0, 0, 0, 8) };
            Grid.SetRow(border, 3);
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6) };
            txtStatus = new TextBlock { Text = "就绪。请先加载扫描文件。", TextWrapping = TextWrapping.Wrap, FontSize = 11, LineHeight = 18 };
            sv.Content = txtStatus;
            border.Child = sv;
            rootGrid.Children.Add(border);

            // ── 5. 按钮 ──
            var spBtn = new StackPanel();
            Grid.SetRow(spBtn, 4);
            btnCompare = new Button { Content = "生成色差对比图", Height = 35, Background = new SolidColorBrush(Color.FromRgb(33, 150, 243)), Foreground = Brushes.White, FontWeight = FontWeights.Bold, IsEnabled = false };
            btnCompare.Click += btnCompare_Click;
            spBtn.Children.Add(btnCompare);
            btnClose = new Button { Content = "关闭", Height = 28, Margin = new Thickness(0, 5, 0, 0), Background = new SolidColorBrush(Color.FromRgb(224, 224, 224)) };
            btnClose.Click += btnClose_Click;
            spBtn.Children.Add(btnClose);
            rootGrid.Children.Add(spBtn);
        }

        private void btnLoad_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new FormsDialog { Multiselect = false, Title = "选择扫描文件", Filter = "扫描文件 (*.pj3;*.stl)|*.pj3;*.stl|所有文件 (*.*)|*.*" };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            lastFilePath = dlg.FileName;
            txtStlPath.Text = Path.GetFileName(lastFilePath);
            int maxPoints = 1000000;
            double.TryParse(txtMaxFaces.Text, out double mp);
            if (mp > 0) maxPoints = (int)mp;

            AppendStatus("正在解析: " + lastFilePath);
            scanData = new ScanMeshData();

            ui.RunInChildThread((obj) =>
            {
                bool ok = scanData.LoadFile(lastFilePath, maxPoints);
                this.Dispatcher.Invoke(() =>
                {
                    if (ok)
                    {
                        scanLoaded = true;
                        if (scanData.Triangles.Count > 0)
                            txtStlInfo.Text = string.Format("原始 {0:N0} 点 → 简化 {1:N0} 面 | 范围: {2:F0}×{3:F0}×{4:F0} mm",
                                scanData.OriginalPointCount, scanData.SimplifiedPointCount,
                                scanData.BBoxMaxX - scanData.BBoxMinX, scanData.BBoxMaxY - scanData.BBoxMinY, scanData.BBoxMaxZ - scanData.BBoxMinZ);
                        else
                            txtStlInfo.Text = string.Format("原始 {0:N0} 点 → 采样 {1:N0} 点 | 范围: {2:F0}×{3:F0}×{4:F0} mm",
                                scanData.OriginalPointCount, scanData.SimplifiedPointCount,
                                scanData.BBoxMaxX - scanData.BBoxMinX, scanData.BBoxMaxY - scanData.BBoxMinY, scanData.BBoxMaxZ - scanData.BBoxMinZ);
                        AppendStatus(string.Format("加载成功: {0:N0} 个点", scanData.SimplifiedPointCount));
                        UpdateCompareButton();
                    }
                    else { AppendStatus("文件加载失败，请检查格式。"); }
                });
            }, null, false);
        }

        private void btnExportBim_Click(object sender, RoutedEventArgs e)
        {
            AppendStatus("正在导出当前BIM模型...");
            bimData = new BimModelExporter();
            ui.RunInMainThread(() =>
            {
                bimData.ExportFromDocument(doc);
                externalBimData = null;  // 清除外部导入
                bimReady = true;
                txtBimInfo.Text = string.Format("[当前模型] {0} 构件, {1:N0} 三角面", bimData.ElementCount, bimData.Triangles.Count / 3);
                AppendStatus(string.Format("BIM导出成功: {0} 个构件, {1:N0} 面", bimData.ElementCount, bimData.Triangles.Count / 3));
                UpdateCompareButton();
            });
        }

        private void btnImportBim_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new FormsDialog { Multiselect = false, Title = "导入外部BIM模型", Filter = "BIM/网格文件 (*.ifc;*.stl;*.obj)|*.ifc;*.stl;*.obj|IFC文件 (*.ifc)|*.ifc|STL网格 (*.stl)|*.stl|OBJ网格 (*.obj)|*.obj|所有文件 (*.*)|*.*" };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            string filePath = dlg.FileName;
            int maxPoints = 1000000;
            double.TryParse(txtMaxFaces.Text, out double mp);
            if (mp > 0) maxPoints = (int)mp;

            AppendStatus("正在导入外部BIM: " + filePath);

            var extBim = new ScanMeshData();
            bool isIfc = filePath.ToLower().EndsWith(".ifc");

            ui.RunInChildThread((obj) =>
            {
                bool ok;
                if (isIfc)
                {
                    var ifcParser = new IfcGeometryParser();
                    ok = ifcParser.LoadIfc(filePath, maxPoints);
                    if (ok)
                    {
                        extBim.Vertices = ifcParser.Vertices;
                        extBim.Triangles = ifcParser.Triangles;
                        extBim.OriginalPointCount = ifcParser.Vertices.Count / 3;
                        extBim.SimplifiedPointCount = ifcParser.Vertices.Count / 3;
                    }
                }
                else
                {
                    ok = extBim.LoadFile(filePath, maxPoints);
                }
                this.Dispatcher.Invoke(() =>
                {
                    if (ok)
                    {
                        externalBimData = extBim;
                        bimData = null;  // 清除EasyBIM导出
                        bimReady = true;
                        txtBimInfo.Text = string.Format("[外部文件] {0} 点, {1:N0} 三角面 | {2}",
                            extBim.OriginalPointCount, extBim.Triangles.Count / 3,
                            Path.GetFileName(filePath));
                        AppendStatus(string.Format("外部BIM导入成功: {0:N0} 点", extBim.SimplifiedPointCount));
                        UpdateCompareButton();
                    }
                    else { AppendStatus("外部文件导入失败，请检查格式。"); }
                });
            }, null, false);
        }

        private void btnCompare_Click(object sender, RoutedEventArgs e)
        {
            if (!scanLoaded || !bimReady) return;
            double devMax = 50.0;
            double.TryParse(txtDevMax.Text, out devMax);

            AppendStatus("正在生成色差对比图...");
            string html;
            if (externalBimData != null)
                html = GenerateCompareHtml(scanData, externalBimData, devMax);
            else
                html = GenerateCompareHtml(scanData, bimData, devMax);

            string outPath = Path.Combine(
                Path.GetDirectoryName(lastFilePath) ?? Path.GetTempPath(),
                Path.GetFileNameWithoutExtension(lastFilePath) + "_compare.html");
            File.WriteAllText(outPath, html, Encoding.UTF8);
            AppendStatus("对比图已生成: " + outPath);

            try { System.Diagnostics.Process.Start(outPath); }
            catch { AppendStatus("无法自动打开浏览器，请手动打开上述文件。"); }
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) { this.Close(); }
        protected override void OnClosed(EventArgs e) { _inst = null; base.OnClosed(e); }
        private void UpdateCompareButton() { btnCompare.IsEnabled = scanLoaded && bimReady; }

        private void AppendStatus(string msg)
        {
            this.Dispatcher.Invoke(() =>
            {
                txtStatus.Text += string.Format("[{0:HH:mm:ss}] {1}\n", DateTime.Now, msg);
            });
        }

        private string GenerateCompareHtml(ScanMeshData scan, ScanMeshData extBim, double devMax)
        {
            string html = LoadTemplate();
            html = html.Replace("{DEVMIN}", devMax.ToString("F0"));
            html = html.Replace("{DEVMAX}", devMax.ToString("F0"));
            html = html.Replace("{DEVFLOAT}", devMax.ToString("F2"));
            html = html.Replace("{SCANVERTS}", FloatArrayToJs(scan.Vertices));
            html = html.Replace("{SCANTRIS}", IntArrayToJs(scan.Triangles));
            html = html.Replace("{BIMVERTS}", FloatArrayToJs(extBim.Vertices));
            html = html.Replace("{BIMTRIS}", IntArrayToJs(extBim.Triangles));
            return html;
        }

        private string GenerateCompareHtml(ScanMeshData scan, BimModelExporter bim, double devMax)
        {
            string html = LoadTemplate();
            html = html.Replace("{DEVMIN}", devMax.ToString("F0"));
            html = html.Replace("{DEVMAX}", devMax.ToString("F0"));
            html = html.Replace("{DEVFLOAT}", devMax.ToString("F2"));
            html = html.Replace("{SCANVERTS}", FloatArrayToJs(scan.Vertices));
            html = html.Replace("{SCANTRIS}", IntArrayToJs(scan.Triangles));
            html = html.Replace("{BIMVERTS}", FloatArrayToJs(bim.Vertices));
            html = html.Replace("{BIMTRIS}", IntArrayToJs(bim.Triangles));
            return html;
        }

        private static string LoadTemplate()
        {
            string templatePath = Path.Combine(
                Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? ".",
                "CompareTemplate.html");
            if (!File.Exists(templatePath))
                templatePath = @"F:\EasyBIM\Axisnetextr\CompareTemplate.html";
            return File.ReadAllText(templatePath, Encoding.UTF8);
        }

        private static string FloatArrayToJs(System.Collections.Generic.List<float> arr)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < arr.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(arr[i].ToString("F2"));
            }
            return sb.ToString();
        }

        private static string IntArrayToJs(System.Collections.Generic.List<int> arr)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < arr.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(arr[i]);
            }
            return sb.ToString();
        }
    }
}
