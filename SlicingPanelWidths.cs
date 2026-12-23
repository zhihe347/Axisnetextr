using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    // 同一面连续墙可能因构造变化拆成多个求解区域。按求解器的作用域计余尺，不能按区域重置。
    public sealed class WallWidthRow
    {
        public int Number { get; set; }
        public string Floor { get; set; }
        public string Location { get; set; }
        public int Wall { get; set; }
        public double Nominal { get; set; }
        public double Start { get; set; }
        public double End { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        [JsonIgnore] public bool Remainder => ConstraintModelApplication.NonModular(Nominal);
        [JsonIgnore] public string Classification => Remainder ? "余尺" : "整模数";
        internal static string Summary(List<WallWidthRow> rows, int limit)
        {
            if (rows == null || rows.Count == 0) return "";
            int n = rows.Count(r => r.Remainder);
            int max = rows.GroupBy(r => r.Wall).Max(g => g.Count(r => r.Remainder));
            return $"名义宽按 300 mm 计，整模数 {rows.Count - n} 块，余尺 {n} 块" +
                (n == 0 ? "" : $"。单面连续墙最多用了 {max} 块余尺板") + (limit > 0 ? $"，上限 {limit} 块/墙" : "") + "。";
        }
        internal static int Limit(JObject geometry)
        {
            return (int?)geometry["imported_wall_exception_limit"] ?? (int?)geometry["adaptive_wall_exception_limit"]
                ?? (int?)geometry["wall_modulus_fallback"]?["maximum_per_wall"]
                ?? ((bool?)geometry["adaptive_wall_exception_preview"] == true ? 2 : 1);
        }
        internal static List<WallWidthRow> Read(JObject source, JObject geometry)
        {
            var result = new List<WallWidthRow>();
            var walls = new Dictionary<string,int>();
            var floors = source["source_elements"].GroupBy(e => (string)e["FloorId"])
                .ToDictionary(g => g.Key, g => (string)g.First()["FloorName"] ?? "—");
            foreach (JObject group in geometry["groups"])
            {
                var c = group["candidates"][0];
                if ((string)c["element_category"] != "wall") continue;
                var t = group["world_from_local"].Values<double>().ToArray();
                string scope = c["wall_exception_scope"]?.ToString(Formatting.None) ?? (string)group["group_id"];
                if (!walls.TryGetValue(scope, out int number)) walls.Add(scope, number = walls.Count + 1);
                if (!floors.TryGetValue((string)group["floor_id"], out string floor)) floor = "—";
                var dimensions = (JArray)c["panel_dimensions"];
                for (int i=0; i<dimensions.Count; ++i)
                {
                    var d = dimensions[i];
                    var a = ConstraintModelApplication.Bounds(c["actual_geometry"]["panels"][i]);
                    var n = ConstraintModelApplication.Bounds(c["nominal_geometry"]["panels"][i]);
                    double x = (a[0] + a[2]) / 2, y = (a[1] + a[3]) / 2;
                    string location = $"{t[0]*x+t[1]*y+t[4]:0.##}, {t[2]*x+t[3]*y+t[5]:0.##}";
                    result.Add(new WallWidthRow
                    {
                        Number=result.Count+1, Floor=floor, Wall=number, Location=location,
                        Nominal=(double)d["nominal_width_mm"], Width=(double)d["actual_width_mm"],
                        Start=a[0]-n[0], End=n[2]-a[2], Height=(double)d["height_mm"]
                    });
                }
            }
            return result;
        }
    }

    internal sealed class WallWidthWindow : Window
    {
        internal WallWidthWindow(SlicingCandidatePreview scheme)
        {
            Title = "墙板尺寸 · " + scheme.Name;
            Width = Math.Min(SystemParameters.WorkArea.Width, 960);
            Height = Math.Min(SystemParameters.WorkArea.Height, 620);
            MinWidth = 540; MinHeight = 350;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;
            var body = new DockPanel { Margin=new Thickness(16) };
            Content = body;
            var rows = scheme.WallWidths;
            void DockItem(UIElement item, Dock side) { DockPanel.SetDock(item,side); body.Children.Add(item); }
            var title = new TextBlock { Text=WallWidthRow.Summary(rows,scheme.WallWidthLimit),
                FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,10) };
            DockItem(title,Dock.Top);
            var filter = new CheckBox { Content="只看余尺板", Margin=new Thickness(0,0,0,8), IsEnabled=rows.Any(r=>r.Remainder) };
            DockItem(filter,Dock.Top);
            var hint = new TextBlock { Text="尺寸单位为 mm。首、末端按墙的局部坐标从小到大排列。板高取墙身高度，女儿墙另计。",
                Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,0) };
            DockItem(hint,Dock.Bottom);
            var selected = new TextBlock { FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0) };
            DockItem(selected,Dock.Bottom);
            var grid = new DataGrid { AutoGenerateColumns=false, IsReadOnly=true, CanUserAddRows=false,
                HeadersVisibility=DataGridHeadersVisibility.Column, GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush=Brushes.AliceBlue, AlternatingRowBackground=Brushes.WhiteSmoke,
                RowHeight=31, ColumnHeaderHeight=34, SelectionMode=DataGridSelectionMode.Single,
                ClipboardCopyMode=DataGridClipboardCopyMode.IncludeHeader };
            var cell = new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
            cell.Setters.Add(new Setter(TextBlock.PaddingProperty,new Thickness(5,0,4,0)));
            void Column(string label,string path, int width, bool mm=false)
            {
                grid.Columns.Add(new DataGridTextColumn { Header=label, Width=width, ElementStyle=cell,
                    Binding=new Binding(path){ StringFormat=mm?"{0:0.###}":null } });
            }
            Column("序号","Number",52); Column("楼层","Floor",70); Column("墙序","Wall",54);
            Column("板中心 X, Y","Location",178);
            Column("名义宽","Nominal",94,true); Column("首端扣减","Start",88,true);
            Column("末端扣减","End",88,true); Column("实宽","Width",91,true);
            Column("板高","Height",84,true); Column("模数","Classification",80);
            grid.SelectionChanged += (s,e) => {
                var r = grid.SelectedItem as WallWidthRow;
                selected.Text = r==null ? "" : $"第 {r.Number} 块    实宽 {r.Width:0.###} = 名义宽 {r.Nominal:0.###} − {r.Start:0.###} − {r.End:0.###} mm    板高 {r.Height:0.###} mm";
            };
            void Update()
            {
                grid.ItemsSource = filter.IsChecked==true ? rows.Where(r=>r.Remainder).ToList() : rows;
                grid.SelectedIndex=0;
                if (grid.SelectedItem!=null) grid.ScrollIntoView(grid.SelectedItem);
            }
            filter.Checked+=(s,e)=>Update();
            filter.Unchecked+=(s,e)=>Update();
            body.Children.Add(grid);
            Update();
            PreviewKeyDown+=(s,e)=> { if (e.Key==Key.Escape) { e.Handled=true; Close(); } };
        }
    }

    public partial class PlugIn_SlicingPanel
    {
        private void ShowWallWidths_Click(object sender,RoutedEventArgs e)
        {
            if (!(gridCostSchemes.SelectedItem is SlicingCandidatePreview row) || !(row.WallWidths?.Count>0)) return;
            new WallWidthWindow(row) { Owner=Window.GetWindow(this) }.ShowDialog();
        }
    }
}
