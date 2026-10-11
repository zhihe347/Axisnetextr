using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace Axisnetextr
{
    public sealed class SlicingCostSettingsWindow : Window
    {
        public SlicingCostProfile Profile { get; private set; }
        private readonly List<DataGrid> grids = new List<DataGrid>();
        private readonly List<Tuple<System.Reflection.PropertyInfo,TextBox>> nodeFields = new List<Tuple<System.Reflection.PropertyInfo,TextBox>>();
        private readonly TextBlock feedback = new TextBlock { Foreground=Brushes.Firebrick, TextWrapping=TextWrapping.Wrap };
        public SlicingCostSettingsWindow(SlicingCostProfile profile)
        {
            Profile=JsonConvert.DeserializeObject<SlicingCostProfile>(JsonConvert.SerializeObject(profile),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
            Title="项目成本与施工条件";Width=1080;Height=780;MinWidth=900;MinHeight=580;
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/Axisnetextr;component/EconomicsTheme.xaml",UriKind.Relative) });
            FontFamily=new FontFamily("Microsoft YaHei");FontSize=13;Foreground=Ink;Background=Surface;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var root=new DockPanel{Margin=new Thickness(24),Background=Surface};Content=root;
            var heading=new StackPanel{Margin=new Thickness(0,0,0,16)};DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
            heading.Children.Add(new TextBlock{Text="项目成本与施工条件",FontSize=25,FontWeight=FontWeights.SemiBold});
            heading.Children.Add(Note("填写报价与可用设备，为候选方案提供统一的比较依据。"));
            var bottom=new StackPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);bottom.Children.Add(feedback);
            var bar=new DockPanel();bottom.Children.Add(bar);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(actions,Dock.Right);bar.Children.Add(actions);
            Button(actions,"取消",()=>Close());Button(actions,"保存设置",()=>{if(Commit()){DialogResult=true;}},true);
            var files=new StackPanel{Orientation=Orientation.Horizontal};bar.Children.Add(files);
            Button(files,"导入参数",Import);Button(files,"导出参数",Export);
            Button(files,"补齐参考价",()=>{if(!Commit())return;Profile.FillMissingReferencePrices();foreach(var grid in grids)grid.Items.Refresh();feedback.Text="已补齐已知项目的空白单价及估算来源；已有价格（含0）未改动。";});
            var tabs=new TabControl();root.Children.Add(tabs);
            var quotes=new StackPanel{Margin=new Thickness(14)};
            quotes.Children.Add(Note("新项目预填通用参考估算，可直接修改单价和来源。参考值不是项目实时报价；未知节点仍需报价。0 表示明确免费。"));
            quotes.Children.Add(Help("查看参考价说明","模板 v2026-10-04：人工概算基准300元/工日（8小时），参照宁夏2026年第1期公开人工价格区间。每块工时、模具摊销、连接材料加工量均为初始假设，不是市场发布的综合单价。墙板/楼板作业350/250元，新增类型1500/1000元，拼缝60/40元每米；连接单片60～120元，复合节点按组成相加。详见《经济参考价与复查_20261004》。车辆与起重机能力必须按项目实际填写。"));
            Fields(quotes,"项目名称",nameof(Profile.Project),"报价日期 / 版本",nameof(Profile.QuoteDate));
            var q=Grid(Profile.Quotes,false,350);
            Column(q,"成本项目","Name",240,true);Column(q,"单位","Unit",60,true);Column(q,"单价 / 元","Price",120);Column(q,"报价来源","Source",0);
            var detail=new FrameworkElementFactory(typeof(TextBlock));detail.SetBinding(TextBlock.TextProperty,new Binding("Coverage"){StringFormat="计价范围：{0}"});detail.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);detail.SetValue(TextBlock.MarginProperty,new Thickness(16,10,16,12));detail.SetValue(TextBlock.ForegroundProperty,Muted);
            q.RowDetailsTemplate=new DataTemplate{VisualTree=detail};q.RowDetailsVisibilityMode=DataGridRowDetailsVisibilityMode.VisibleWhenSelected;
            quotes.Children.Add(q);tabs.Items.Add(Tab("综合报价",quotes));
            var logistics=new StackPanel{Margin=new Thickness(14)};
            logistics.Children.Add(Note("设置可用车型、装载能力和单车报价。每个槽位放一块构件。"));
            logistics.Children.Add(Help("查看运输计价说明","槽位尺寸须由运输单位确认。报价包括距离、过路费和该车型特殊运输费用；载重须扣除支架等附件。逐车型计算，不优化混合车型和运输排程。"));
            Field(logistics,"钢筋混凝土综合密度 / t·m⁻³",nameof(Profile.DensityTonM3));
            logistics.Children.Add(Note("单位换算示例：2500 kg/m³ = 2.5 t/m³；车辆 12 m 应填 12000 mm。示例不是项目默认值。"));
            logistics.Children.Add(Help("重量如何估算","完整尺寸包络体积 × 综合密度，包含女儿墙，不扣洞口与凹槽，属于保守估算。"));
            var t=Grid(Profile.Trucks,true,290);
            t.InitializingNewItem+=(s,e)=>{var row=e.NewItem as SlicingTruck;if(row!=null){row.TripPrice=1800;row.Source="参考估算：单程100 km、往返200 km×6元/km+调度600元=1800元/车次；不含超限护送等专项费，需按路线改价；装载能力另行核实";}};
            Column(t,"车型","Name",110);Column(t,"长边 mm","LongMm",70);Column(t,"短边 mm","ShortMm",70);Column(t,"厚度 mm","ThickMm",70);Column(t,"净载重 t","PayloadTon",80);Column(t,"槽位","Slots",60);Column(t,"元/车次","TripPrice",90);Column(t,"报价及装载依据","Source",0);
            logistics.Children.Add(t);logistics.Children.Add(Note("在表格末行添加车型；选中行后按 Delete 删除。"));tabs.Items.Add(Tab("运输资源",logistics));
            var lifting=new StackPanel{Margin=new Thickness(14)};
            lifting.Children.Add(Note("允许吊重请填实际工作范围内的最小值，不是设备标称吨位。"));
            lifting.Children.Add(Help("查看吊装计价说明","设备能力以资料为依据。台班按墙板和楼板总数 ÷ 每台班完成块数向上取整，计入台班及进退场费用。"));
            Fields(lifting,"吊具重量 / t",nameof(Profile.RiggingTon),"吊装计算系数 / ≥1",nameof(Profile.LiftFactor),"最大工作半径 / m",nameof(Profile.WorkingRadiusM),"所需吊装高度 / m",nameof(Profile.WorkingHeightM));
            var c=Grid(Profile.Cranes,true,240);
            c.InitializingNewItem+=(s,e)=>{var row=e.NewItem as SlicingCrane;if(row!=null){row.ShiftPrice=2200;row.MobilizationPrice=1000;row.Source="参考估算：台班价参照北京造价协会2025年2月50t汽车吊2200元/台班；进退场1000元为占位假设，若台班已含则改0；非本设备实时报价，性能另行核实";}};
            Column(c,"设备","Name",100);Column(c,"半径 m","RadiusM",70);Column(c,"高度 m","HeightM",70);Column(c,"允许吊重 t","AllowableTon",85);Column(c,"块/台班","PanelsPerShift",75);Column(c,"元/台班","ShiftPrice",85);Column(c,"进退场 元","MobilizationPrice",85);Column(c,"性能及报价依据","Source",0);
            lifting.Children.Add(c);lifting.Children.Add(Note("在表格末行添加设备；选中行后按 Delete 删除。"));tabs.Items.Add(Tab("吊装资源",lifting));
            var nodes=new StackPanel{Margin=new Thickness(14)};
            nodes.Children.Add(Note("通常可保留默认值。修改后需重新生成候选；应用时与节点布置保持一致。尺寸单位：mm。"));
            string[] names={"L板肢长","竖缝直板宽度","竖缝钢板高度","钢板厚度","螺栓直径","凹槽外扩","凹槽深度","楼板平板单侧宽度","楼板平板高度","退边距","楼板每侧螺栓数（2/4）","楼板连接默认缝宽","复合节点直板宽度","复合节点直板高度","复合节点 L 板宽度","复合节点 L 板肢长","孔深"};
            var sections=new System.Windows.Controls.Primitives.UniformGrid[4];
            string[] titles={"通用尺寸","竖向拼缝","楼板拼缝","墙—楼板复合节点"};
            for(int j=0;j<4;j++){
                sections[j]=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,12,0,4)};
                nodes.Children.Add(new Expander{Header=titles[j],IsExpanded=j==0,Content=sections[j],FontWeight=FontWeights.SemiBold});
            }
            var props=typeof(SlicingNodeDimensions).GetProperties();
            for(int i=0;i<props.Length;i++)
            {
                var prop=props[i];
                int section=i<=2?1:(i==7||i==8||i==10||i==11?2:(i>=12&&i<=15?3:0));
                var line=new StackPanel{Margin=new Thickness(0,0,20,14)};
                var box=new TextBox{Text=Convert.ToString(prop.GetValue(Profile.Nodes),CultureInfo.CurrentCulture)};
                System.Windows.Documents.TextElement.SetFontWeight(line,FontWeights.Normal);
                line.Children.Add(new Label{Content=names[i],Target=box,Padding=new Thickness(0,0,0,6)});
                line.Children.Add(box);sections[section].Children.Add(line);nodeFields.Add(Tuple.Create(prop,box));
            }
            tabs.Items.Add(Tab("节点构造",nodes));
        }
        private bool Commit()
        {
            try
            {
                foreach(var grid in grids) { if(!grid.CommitEdit(DataGridEditingUnit.Cell,true)||!grid.CommitEdit(DataGridEditingUnit.Row,true))throw new InvalidOperationException("请修正表格中的无效数值。"); }
                if(HasError((DependencyObject)Content))throw new InvalidOperationException("请输入有效数值，空白可保留为待填写。");
                foreach(var row in nodeFields)row.Item1.SetValue(Profile.Nodes,Convert.ChangeType(row.Item2.Text,row.Item1.PropertyType,CultureInfo.CurrentCulture));
                Profile.Nodes.Validate();
                if(Profile.Quotes.Any(q=>q.Price<0))throw new InvalidOperationException("报价不能为负。");
                return true;
            }
            catch(Exception e){feedback.Text=e.Message;return false;}
        }
        private static bool HasError(DependencyObject obj)
        { if(Validation.GetHasError(obj))return true;for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)if(HasError(VisualTreeHelper.GetChild(obj,i)))return true;return false; }
        private void Export()
        {
            if(!Commit())return;var dialog=new SaveFileDialog{Filter="项目成本参数 (*.json)|*.json",FileName="项目成本参数.json"};
            if(dialog.ShowDialog(this)==true)try{System.IO.File.WriteAllText(dialog.FileName,JsonConvert.SerializeObject(Profile,Formatting.Indented),System.Text.Encoding.UTF8);}catch(Exception e){feedback.Text=e.Message;}
        }
        private void Import()
        {
            var dialog=new OpenFileDialog{Filter="项目成本参数 (*.json)|*.json"};if(dialog.ShowDialog(this)!=true)return;
            try
            {
                var p=JsonConvert.DeserializeObject<SlicingCostProfile>(System.IO.File.ReadAllText(dialog.FileName),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
                if(p==null||p.Schema!="easybim-difference-cost-v1"||p.Quotes==null||p.Nodes==null||p.Trucks==null||p.Cranes==null)throw new InvalidOperationException("参数文件格式不正确。");
                p.Nodes.Validate();if(p.Quotes.Any(q=>q==null||string.IsNullOrWhiteSpace(q.Key)||q.Price<0)||p.Quotes.GroupBy(q=>q.Key).Any(g=>g.Count()>1))throw new InvalidOperationException("报价项目缺失、重复或无效。");
                p=PrepareImport(Profile,p);
                var next=new SlicingCostSettingsWindow(p){Owner=this};if(next.ShowDialog()==true){Profile=next.Profile;DialogResult=true;}
            }catch(Exception e){feedback.Text=e.Message;}
        }
        private static SlicingCostProfile PrepareImport(SlicingCostProfile current,SlicingCostProfile imported)
        {
            // Work on an isolated copy: cancelling the preview must not change the current project.
            var result=JsonConvert.DeserializeObject<SlicingCostProfile>(JsonConvert.SerializeObject(imported),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
            var definitions=new SlicingCostProfile();
            foreach(var q in current.Quotes.Where(q=>q.Key.StartsWith("assembly:",StringComparison.Ordinal)))
                definitions.Add(q.Key,q.Name,q.Unit,q.Coverage);
            foreach(var q in result.Quotes)
            {
                var target=definitions.Quotes.FirstOrDefault(x=>x.Key==q.Key);
                if(target==null&&q.Key.StartsWith("assembly:",StringComparison.Ordinal))
                    target=definitions.Add(q.Key,q.Name,q.Unit,q.Coverage);
                if(target!=null){target.Price=q.Price;target.Source=q.Source;}
            }
            // Absent prices remain blank instead of inheriting another project's quotation.
            result.Quotes=definitions.Quotes;
            return result;
        }
        private void Fields(Panel panel,params string[] entries)
        {
            var fields=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,8,0,0)};
            for(int i=0;i<entries.Length;i+=2){
                var cell=new StackPanel{Margin=new Thickness(0,0,20,12)};
                var box=new TextBox();box.SetBinding(TextBox.TextProperty,new Binding(entries[i+1]){Source=Profile,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged,ValidatesOnExceptions=true});
                cell.Children.Add(new Label{Content=entries[i],Target=box,Padding=new Thickness(0,0,0,6)});cell.Children.Add(box);fields.Children.Add(cell);
            }
            panel.Children.Add(fields);
        }
        private void Field(Panel panel,string label,string path)
        {
            var line=new DockPanel{Margin=new Thickness(0,5,0,5)};line.Children.Add(new TextBlock{Text=label,Width=250,VerticalAlignment=VerticalAlignment.Center});
            var box=new TextBox{Width=260,Padding=new Thickness(7),HorizontalAlignment=HorizontalAlignment.Left};box.SetBinding(TextBox.TextProperty,new Binding(path){Source=Profile,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged,ValidatesOnExceptions=true});line.Children.Add(box);panel.Children.Add(line);
        }
        private DataGrid Grid(object rows,bool editableRows,double height)
        { var g=new DataGrid{ItemsSource=(System.Collections.IEnumerable)rows,AutoGenerateColumns=false,CanUserAddRows=editableRows,CanUserDeleteRows=editableRows,RowHeaderWidth=0,Margin=new Thickness(0,12,0,8),Background=Brushes.White};ScrollViewer.SetVerticalScrollBarVisibility(g,ScrollBarVisibility.Disabled);grids.Add(g);return g; }
        private static void Column(DataGrid grid,string title,string path,double width,bool readOnly=false)
        {
            var style=new Style(typeof(TextBlock));style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(4,5,4,5)));
            if(path=="Source")
            {
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.NoWrap));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(path)));
            }
            grid.Columns.Add(new DataGridTextColumn{Header=title,MinWidth=width==0?150:width,Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),IsReadOnly=readOnly,ElementStyle=style,Binding=new Binding(path){UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,ValidatesOnExceptions=true}});
        }
        private static TabItem Tab(string label,UIElement content){return new TabItem{Header=label,Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};}
        private static TextBlock Note(string text){return new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Foreground=Muted,LineHeight=22,Margin=new Thickness(0,8,0,8)};}
        private static readonly Brush Surface=new SolidColorBrush(Color.FromRgb(241,245,249));
        private static readonly Brush Ink=new SolidColorBrush(Color.FromRgb(15,23,42));
        private static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(71,85,105));
        private static Expander Help(string title,string text){return new Expander{Header=title,Content=Note(text)};}
        private static void Button(Panel panel,string label,Action action,bool primary=false){var button=new Button{Content=label,Padding=new Thickness(16,8,16,8),Margin=new Thickness(0,8,10,0)};if(primary)button.SetResourceReference(StyleProperty,"EconomicsPrimary");button.Click+=(s,e)=>action();panel.Children.Add(button);}
    }
}
