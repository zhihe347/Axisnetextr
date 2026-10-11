using Microsoft.Win32;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Axisnetextr
{
    public sealed class AnalysisIfcExportWindow : Window
    {
        private readonly AnalysisIfcModelSummary summary;
        private readonly TextBlock validation;
        private readonly CheckBox walls = Check("墙板（IfcWall）", true);
        private readonly CheckBox slabs = Check("楼板（IfcSlab）", true);
        private readonly CheckBox plates = Check("连接钢板（IfcPlate）", true);
        private readonly CheckBox openings = Check("门窗洞口（IfcOpeningElement）", true);
        private readonly CheckBox bolts = Check("螺栓点位（IfcMechanicalFastener）", true);
        private readonly CheckBox materials = Check("材料与结构属性", true);
        private readonly TextBox outputPath = new TextBox { Height = 29, Margin = new Thickness(0, 3, 8, 3), Padding = new Thickness(6, 3, 6, 3) };
        public AnalysisIfcExportOptions Options { get; private set; }
        public string FilePath { get; private set; }
        public bool IsConfirmed { get; private set; }

        public AnalysisIfcExportWindow(AnalysisIfcModelSummary value)
        {
            summary = value;
            Title = "结构分析 IFC 导出 — 预处理确认";
            Width = 720; Height = 700; MinWidth = 650; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.ToolWindow; Topmost = true; ShowInTaskbar = false;
            Background = new SolidColorBrush(Color.FromRgb(245, 247, 250));

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(Banner());
            var body = new StackPanel(); Grid.SetRow(body, 1);
            body.Children.Add(Card("模型预处理统计", SummaryGrid()));
            body.Children.Add(Card("导出内容", OptionsPanel()));
            body.Children.Add(Card("输出文件", OutputPanel()));
            body.Children.Add(Card("数据质量检查", QualityPanel()));
            validation = new TextBlock { Foreground = Brushes.Firebrick, Margin = new Thickness(4, 2, 4, 0), TextWrapping = TextWrapping.Wrap };
            body.Children.Add(validation);
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetRow(scroll, 1); root.Children.Add(scroll);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var cancel = Button("取消", 86, Brushes.Gainsboro, Brushes.Black); cancel.Click += (s, e) => Close();
            var export = Button("确认并导出", 130, new SolidColorBrush(Color.FromRgb(25, 67, 125)), Brushes.White); export.Click += Export_Click;
            buttons.Children.Add(cancel); buttons.Children.Add(export); Grid.SetRow(buttons, 2); root.Children.Add(buttons);
            Content = root;
            outputPath.Text = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "EasyBIM_StructuralAnalysis.ifc");
        }

        private UIElement Banner()
        {
            var text = new TextBlock { Text = "此处展示实际将写入 IFC 的结构对象。导出采用简化八角点实体、标准构件分类和材料关系，供 OpenSees 前处理读取。", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(13, 71, 161)) };
            var border = new Border { Background = new SolidColorBrush(Color.FromRgb(227, 242, 253)), BorderBrush = new SolidColorBrush(Color.FromRgb(144, 202, 249)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), Child = text };
            return border;
        }

        private UIElement SummaryGrid()
        {
            var grid = new UniformGrid { Columns = 3 };
            grid.Children.Add(Stat("墙板", summary.WallCount)); grid.Children.Add(Stat("楼板", summary.SlabCount)); grid.Children.Add(Stat("钢板", summary.PlateCount));
            grid.Children.Add(Stat("洞口", summary.OpeningCount)); grid.Children.Add(Stat("螺栓点", summary.BoltCount)); grid.Children.Add(Stat("总构件", summary.TotalCount));
            return grid;
        }

        private UIElement OptionsPanel()
        {
            var grid = new UniformGrid { Columns = 2 };
            foreach (var c in new[] { walls, slabs, plates, openings, bolts, materials }) grid.Children.Add(c);
            return grid;
        }

        private UIElement OutputPanel()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            grid.Children.Add(outputPath);
            var browse = Button("浏览…", 80, Brushes.Gainsboro, Brushes.Black); browse.Margin = new Thickness(0, 3, 0, 3);
            browse.Click += (s, e) =>
            {
                var dialog = new SaveFileDialog { Title = "选择结构分析 IFC 输出位置", Filter = "IFC4 文件 (*.ifc)|*.ifc", FileName = System.IO.Path.GetFileName(outputPath.Text), AddExtension = true, DefaultExt = ".ifc" };
                string directory = System.IO.Path.GetDirectoryName(outputPath.Text);
                if (!string.IsNullOrWhiteSpace(directory) && System.IO.Directory.Exists(directory)) dialog.InitialDirectory = directory;
                if (dialog.ShowDialog(this) == true) outputPath.Text = dialog.FileName;
            };
            Grid.SetColumn(browse, 1); grid.Children.Add(browse); return grid;
        }

        private UIElement QualityPanel()
        {
            string text = summary.TotalCount == 0 ? "未发现可导出的结构构件。" :
                "✓ 构件将获得稳定 GlobalId 和可读名称\n✓ 坐标单位：毫米；IFC版本：IFC4\n✓ 墙/板/钢板按结构类型区分\n" +
                (summary.OrphanOpeningCount == 0 ? "✓ 所有洞口均找到宿主墙" : "△ " + summary.OrphanOpeningCount + " 个洞口未找到宿主墙，将跳过") +
                "\n△ 钢板和螺栓采用分析简化表达，请在接收端按属性集读取尺寸。";
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 22, Foreground = summary.TotalCount == 0 ? Brushes.Firebrick : new SolidColorBrush(Color.FromRgb(55, 71, 79)) };
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            if (summary.TotalCount == 0) { validation.Text = "当前模型没有可导出的结构构件。"; return; }
            if (walls.IsChecked != true && slabs.IsChecked != true && plates.IsChecked != true && openings.IsChecked != true && bolts.IsChecked != true)
            { validation.Text = "请至少选择一类构件。"; return; }
            if (openings.IsChecked == true && walls.IsChecked != true)
            { validation.Text = "洞口需要关联宿主墙，请同时勾选墙板。"; return; }
            if (bolts.IsChecked == true && plates.IsChecked != true)
            { validation.Text = "螺栓点需要保留所属连接钢板，请同时勾选连接钢板。"; return; }
            string path = (outputPath.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(path)) { validation.Text = "请选择输出文件。"; return; }
            if (!string.Equals(System.IO.Path.GetExtension(path), ".ifc", StringComparison.OrdinalIgnoreCase)) path += ".ifc";
            string folder = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder)) { validation.Text = "输出目录不存在，请重新选择。"; return; }
            Options = new AnalysisIfcExportOptions { ExportWalls = walls.IsChecked == true, ExportSlabs = slabs.IsChecked == true, ExportPlates = plates.IsChecked == true, ExportOpenings = openings.IsChecked == true, ExportBolts = bolts.IsChecked == true, ExportMaterials = materials.IsChecked == true };
            FilePath = path; IsConfirmed = true; Close();
        }

        private static Border Card(string title, UIElement child)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0, 51, 102)), Margin = new Thickness(0, 0, 0, 9) }); panel.Children.Add(child);
            return new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(13), Margin = new Thickness(0, 0, 0, 9), Child = panel };
        }
        private static TextBlock Stat(string name, int value) { return new TextBlock { Text = name + "\n" + value, TextAlignment = TextAlignment.Center, FontSize = 13, Margin = new Thickness(5, 7, 5, 10), Foreground = new SolidColorBrush(Color.FromRgb(55, 71, 79)) }; }
        private static CheckBox Check(string text, bool value) { return new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(8), FontSize = 13 }; }
        private static Button Button(string text, double width, Brush background, Brush foreground) { return new Button { Content = text, Width = width, Height = 34, Margin = new Thickness(8, 0, 0, 0), Background = background, Foreground = foreground, FontWeight = FontWeights.SemiBold }; }
    }
}
