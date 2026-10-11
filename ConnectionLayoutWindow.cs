using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;

namespace Axisnetextr
{
    [CommandType("Complex", "连接节点布置面板")]
    public sealed class Cmd_ConnectionLayout : IExternalCommand
    {
        public Result Execute(ExternalCommandData data)
        {
            ConnectionLayoutWindow.Open(data, 0);
            return Result.Succeeded;
        }
    }

    // One document owns one workspace; all legacy commands select a page here.
    public sealed class ConnectionLayoutWindow : Window
    {
        private static ConnectionLayoutWindow instance;
        private readonly Document document;
        private readonly ListBox navigation = new ListBox();
        private readonly ContentControl editor = new ContentControl();
        private readonly ConnectionLayoutPane[] panes;
        public bool IsBusy { get { return panes.Any(p => p.IsBusy); } }

        public static void Open(ExternalCommandData data, int page)
        {
            data.UI.RunInMainThread(() =>
            {
                try
                {
                    if (instance != null && !ReferenceEquals(instance.document, data.Document))
                    {
                        if (instance.IsBusy) return;
                        instance.Close();
                    }
                    if (instance == null)
                    {
                        instance = new ConnectionLayoutWindow(data);
                        instance.Show();
                    }
                    if (!instance.IsBusy) instance.navigation.SelectedIndex = page;
                    instance.Activate();
                }
                catch (Exception ex) { MessageBox.Show("节点面板打开失败：" + ex.Message, "连接节点"); }
            });
        }

        private ConnectionLayoutWindow(ExternalCommandData data)
        {
            document = data.Document;
            Title = "连接节点 · 布置工作台";
            Width = 1140; Height = 800; MinWidth = 900; MinHeight = 540;
            FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 13;
            Background = Brushes.White;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            if (Application.Current != null) Owner = Application.Current.MainWindow;
            panes = new ConnectionLayoutPane[] { new PlugIn_LBoltLayout(data), new PlugIn_BoltLayout(data), new PlugIn_SlabBoltLayout(data), new PlugIn_WallSlabJoint(data) };
            var root = new DockPanel { Background = Brushes.White }; Content = root;
            var header = new StackPanel { Margin = new Thickness(24, 18, 24, 18) };
            header.Children.Add(new TextBlock { Text = "连接节点布置", FontSize = 25, FontWeight = FontWeights.SemiBold });
            header.Children.Add(new TextBlock { Text = "选择节点类型 → 调整构造参数 → 自动布置与检查", Margin = new Thickness(0, 8, 0, 0), Foreground = Brushes.SlateGray });
            DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
            var side = new DockPanel { Width = 216, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(side, Dock.Left); root.Children.Add(side);
            var help = new TextBlock { Text = "切换类型保留本次参数。\n布置范围随节点类型显示。\n生成后请在模型中检查位置。", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, Margin = new Thickness(12, 16, 12, 24), LineHeight = 23 };
            DockPanel.SetDock(help, Dock.Bottom); side.Children.Add(help);
            navigation.BorderThickness = new Thickness(0);
            navigation.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            string[] titles = { "竖缝 · L 型钢板", "竖缝 · 直钢板", "横缝 · 平钢板", "墙—楼板 · 复合节点" };
            string[] subtitles = { "墙板转角 / 当前视图", "墙板拼接 / 当前视图", "楼板拼缝 / 全部楼层", "层间与顶层 / 全部楼层" };
            for (int i = 0; i < titles.Length; i++)
            {
                var item = new StackPanel { Margin = new Thickness(10, 14, 8, 14) };
                item.Children.Add(new TextBlock { Text = titles[i], FontWeight = FontWeights.SemiBold, FontSize = 14 });
                item.Children.Add(new TextBlock { Text = subtitles[i], FontSize = 12, Margin = new Thickness(0, 7, 0, 0) });
                navigation.Items.Add(new ListBoxItem { Content = item });
            }
            side.Children.Add(navigation); root.Children.Add(editor);
            navigation.SelectionChanged += (s, e) => { if (navigation.SelectedIndex >= 0) editor.Content = panes[navigation.SelectedIndex]; };
            foreach (var pane in panes) pane.BusyChanged += () => navigation.IsEnabled = !IsBusy;
            navigation.SelectedIndex = 0;
            Loaded += (s, e) => ConnectionWindowSupport.FitToWorkArea(this);
            Closing += (s, e) => { if (IsBusy) e.Cancel = true; };
            Closed += (s, e) => { if (ReferenceEquals(instance, this)) instance = null; };
        }
    }

    public class ConnectionLayoutPane : UserControl
    {
        private Border overlay;
        public event Action BusyChanged;
        public bool IsBusy { get { return overlay != null && overlay.Visibility == Visibility.Visible; } }
        protected string Title
        {
            get { return Window.GetWindow(this)?.Title ?? "连接节点 · 布置工作台"; }
            set { var window = Window.GetWindow(this); if (window != null) window.Title = value; }
        }

        protected void InitializeAssistant()
        {
            overlay = (Border)FindName("LoadingOverlay");
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(Border))
                .AddValueChanged(overlay, (s, e) => BusyChanged?.Invoke());
            var fields = Descendants(this).OfType<TextBox>().Where(t => t.Tag != null).ToArray();
            var feedback = (TextBlock)FindName("txtValidation");
            var preview = (ConnectionPlatePreview)FindName("platePreview");
            var previewRegion = (Grid)FindName("previewRegion");
            previewRegion.SizeChanged += (s, e) =>
            {
                var visibility = previewRegion.ActualHeight < 340 ? Visibility.Collapsed : Visibility.Visible;
                ((FrameworkElement)previewRegion.Children[2]).Visibility = visibility;
                ((FrameworkElement)previewRegion.Children[3]).Visibility = visibility;
            };
            Action validate = () =>
            {
                var errors = new List<string>();
                foreach (var field in fields)
                {
                    double value;
                    bool zero = field.Name == "txtGrooveExt" || field.Name == "txtGrooveDepth";
                    bool valid = double.TryParse(field.Text, out value) && !double.IsNaN(value) && !double.IsInfinity(value) && (zero ? value >= 0 : value > 0);
                    field.BorderBrush = valid ? new SolidColorBrush(Color.FromRgb(203, 213, 225)) : Brushes.Firebrick;
                    field.ToolTip = valid ? field.Tag + "（mm）" : field.Tag + (zero ? "必须为不小于 0 的数值" : "必须为大于 0 的数值");
                    if (!valid) errors.Add(field.ToolTip.ToString());
                }
                if (errors.Count == 0)
                {
                    var dimensions = fields.ToDictionary(f => f.Name, f => double.Parse(f.Text));
                    string fitError = null;
                    if (this is PlugIn_SlabBoltLayout)
                    {
                        double edge = dimensions["txtEdgeDist"], dia = dimensions["txtBoltDia"];
                        fitError = edge < 50 ? "楼板拼缝退边距至少为 50 mm，请调整退边距。" :
                            ConnectionWorkflowRules.CheckHoleRows(dimensions["txtBaseHeight"], edge, dia, "整体高度");
                        var count = (ComboBox)FindName("cmbBoltNum");
                        fitError = fitError ?? (count.SelectedIndex == 1
                            ? ConnectionWorkflowRules.CheckHoleRows(dimensions["txtBaseWidth"], edge, dia, "单边宽度")
                            : dimensions["txtBaseWidth"] < dia ? "单边宽度小于孔径，请调整尺寸。" : null);
                    }
                    else if (this is PlugIn_WallSlabJoint)
                    {
                        foreach (string field in new[] { "txtStrPlateW", "txtLPlateW", "txtLegLen" })
                            fitError = fitError ?? ConnectionWorkflowRules.CheckHoleRows(dimensions[field], dimensions["txtEdgeDist"], dimensions["txtBoltDia"], fields.First(f => f.Name == field).Tag.ToString());
                    }
                    if (fitError != null) errors.Add(fitError);
                }
                feedback.Text = errors.Count == 0 ? "尺寸格式已检查，共 " + fields.Length + " 项。\n布置时将按当前参数识别节点位置。" : string.Join("\n", errors);
                feedback.Foreground = errors.Count == 0 ? Brushes.DarkSlateBlue : Brushes.Firebrick;
                int kind = this is PlugIn_LBoltLayout ? 0 : this is PlugIn_BoltLayout ? 1 : this is PlugIn_SlabBoltLayout ? 2 : 3;
                var countBox = FindName("cmbBoltNum") as ComboBox;
                preview.UpdateParameters(kind, errors.Count == 0 ? fields.ToDictionary(f => f.Name, f => double.Parse(f.Text)) : null,
                    countBox != null && countBox.SelectedIndex == 0 ? 2 : 4, errors.Count == 0);
            };
            foreach (var field in fields) field.TextChanged += (s, e) => validate();
            var boltCount = FindName("cmbBoltNum") as ComboBox;
            if (boltCount != null) boltCount.SelectionChanged += (s, e) => validate();
            validate();
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            foreach (object child in LogicalTreeHelper.GetChildren(parent))
            {
                var dependency = child as DependencyObject;
                if (dependency == null) continue;
                yield return dependency;
                foreach (var descendant in Descendants(dependency)) yield return descendant;
            }
        }
    }
}
