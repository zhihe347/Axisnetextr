using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using EBAPI.Core;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace Axisnetextr
{
    public sealed class LayoutReviewRow
    {
        public LayoutInputElement Input { get; set; }
        public LayoutDecision Decision { get; set; }
        public Action Changed { get; set; }
        public string Id { get { return Input.Id; } }
        public string Floor { get { return Input.FloorName; } }
        public string Kind { get { return Input.Kind == "wall" ? "墙" : Input.Kind == "slab" ? "楼板/屋面" : "洞口"; } }
        public string Hint { get { return Input.Hint; } }
        public bool Include { get { return Decision.Include; } set { Decision.Include=value;Changed(); } }
        public bool Reviewed { get { return Decision.Reviewed; } set { Decision.Reviewed=value;Changed(); } }
        public string Note { get { return Decision.Note; } set { Decision.Note=value;Changed(); } }
    }

    public sealed class StructuralLayoutWindow : Window
    {
        private readonly Document doc;
        private LayoutReviewPackage package;
        private readonly DataGrid grid = new DataGrid { AutoGenerateColumns=false, CanUserAddRows=false, CanUserDeleteRows=false, IsReadOnly=false, SelectionMode=DataGridSelectionMode.Single, RowHeight=28, FontSize=13, GridLinesVisibility=DataGridGridLinesVisibility.Horizontal };
        private readonly Canvas canvas = new Canvas { Background=Brushes.White, ClipToBounds=true };
        private readonly ComboBox floor = new ComboBox { Width=230, Margin=new Thickness(8) };
        private readonly TextBox notes = new TextBox { AcceptsReturn=true, TextWrapping=TextWrapping.Wrap, Height=65, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        private readonly CheckBox support = new CheckBox { Content="已核对纳入主体的墙、洞口及楼板支承关系，并填写下面的依据或处理说明", Margin=new Thickness(0,7,0,7) };
        private readonly TextBlock status = new TextBlock { TextWrapping=TextWrapping.Wrap, Foreground=Brushes.DarkSlateBlue, Margin=new Thickness(0,8,0,8) };
        private bool loading;
        private List<LayoutReviewRow> rows = new List<LayoutReviewRow>();

        public StructuralLayoutWindow(Document document)
        {
            WorkflowUi.Apply(this);
            doc=document;FontFamily=new FontFamily("Microsoft YaHei");FontSize=14;Background=Brushes.White;Title="结构布置 · 首版流程工作台";Width=1240;Height=840;MinWidth=980;MinHeight=680;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            if(Application.Current!=null) Owner=Application.Current.MainWindow;
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};Content=root;
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            header.Children.Add(new TextBlock{Text="建筑输入 → 结构布置审核 → 确认 → 构件划分",FontSize=23,FontWeight=FontWeights.SemiBold});
            header.Children.Add(new TextBlock{Text="复用当前模型。勾选“纳入主体”用于选择后续划分对象；原始模型不删除。请结合平面预览核对构件位置。",Margin=new Thickness(0,8,0,8),TextWrapping=TextWrapping.Wrap});
            var bar=new WrapPanel();header.Children.Add(bar);
            AddButton(bar,"重新读取模型",Refresh);AddButton(bar,"打开布置记录",LoadFile);AddButton(bar,"保存草案",()=>Save(false));AddButton(bar,"确认并保存布置",()=>Save(true));
            bar.Children.Add(floor);
            floor.SelectionChanged+=(s,e)=>Filter();
            header.Children.Add(status);
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            footer.Children.Add(support);footer.Children.Add(notes);
            footer.Children.Add(new TextBlock{Text="轻钢遮雨棚与支柱不属于本模块；若旧模型在该处已有混凝土板，请取消纳入并注明原因。确认后修改几何、洞口、轴网或布置决定，须重新审核。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});root.Children.Add(body);
            body.Children.Add(grid);Grid.SetColumn(canvas,1);body.Children.Add(new Border{Child=canvas,BorderThickness=new Thickness(1),BorderBrush=Brushes.LightGray,Margin=new Thickness(10,0,0,0)});
            Grid.SetColumn(body.Children[1],1);
            grid.Columns.Add(new DataGridCheckBoxColumn{Header="纳入主体",Binding=new Binding("Include"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged}});
            grid.Columns.Add(new DataGridCheckBoxColumn{Header="已核对",Binding=new Binding("Reviewed"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged}});
            Column("楼层","Floor",95,true);Column("类别","Kind",65,true);Column("构件ID","Id",115,true);Column("说明/排除原因","Note",175,false);Column("自动提示","Hint",290,true);
            var rowStyle=new Style(typeof(DataGridRow));
            rowStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Hint")));
            grid.RowStyle=rowStyle;
            grid.SelectionChanged+=(s,e)=>Draw();canvas.SizeChanged+=(s,e)=>Draw();
            support.Checked+=(s,e)=>Changed();support.Unchecked+=(s,e)=>Changed();notes.TextChanged+=(s,e)=>Changed();
            Loaded+=(s,e)=>{ if(doc!=null) { try { Refresh(); } catch(Exception ex) { status.Text="模型读取失败："+ex.Message; } } };
        }
        public static StructuralLayoutWindow CreatePreview(LayoutReviewPackage input)
        {
            var window = new StructuralLayoutWindow(null);
            window.Bind(input);
            window.status.Text = "界面验证样例：未连接宿主文档，不能生成构件。";
            return window;
        }
        private void AddButton(Panel panel,string text,Action action)
        {
            var b=new Button{Content=text,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,7,0)};
            b.Click+=(s,e)=>{try{action();}catch(Exception ex){MessageBox.Show(ex.Message,"结构布置");}};panel.Children.Add(b);
        }
        private void Column(string title,string path,double width,bool readOnly)
        { grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=width,IsReadOnly=readOnly}); }
        private void Changed()
        {
            if(loading||package==null)return;
            package.ConfirmedFingerprint=null;package.ConfirmedUtc=null;
            if(doc!=null) StructuralLayoutHost.Invalidate(doc);status.Text="布置草案已变更，确认状态已失效。";Draw();
        }
        private void ReadForm()
        {
            grid.CommitEdit(DataGridEditingUnit.Cell,true);grid.CommitEdit(DataGridEditingUnit.Row,true);
            package.SupportReviewCompleted=support.IsChecked==true;package.SupportReviewNote=notes.Text;
        }
        private void Bind(LayoutReviewPackage p)
        {
            loading=true;package=p;
            var decisions=p.Decisions.ToDictionary(x=>x.Id);
            rows=p.Inputs.Select(x=>new LayoutReviewRow{Input=x,Decision=decisions[x.Id],Changed=Changed}).ToList();
            floor.ItemsSource=new[]{"全部楼层"}.Concat(p.Inputs.Select(x=>x.FloorName).Distinct()).ToArray();floor.SelectedIndex=0;
            support.IsChecked=p.SupportReviewCompleted;notes.Text=p.SupportReviewNote??"";
            loading=false;Filter();
        }
        private void Refresh()
        {
            var input=StructuralLayoutHost.Capture(doc);var old=StructuralLayoutHost.Current(doc);
            if(old!=null && old.InputFingerprint==StructuralLayoutWorkflow.InputFingerprint(input)) Bind(old);
            else { Bind(StructuralLayoutWorkflow.Create(input));StructuralLayoutHost.Set(doc,package); }
            string reason;
            status.Text=StructuralLayoutWorkflow.CanSlice(package,input,out reason) ? "当前布置已确认，可进入构件划分。" :
                "已读取 "+input.Count+" 个墙、板、洞口。请逐项核对；需要修正几何时返回模型编辑后重新读取。";
        }
        private void Filter()
        { var name=floor.SelectedItem as string;grid.ItemsSource=rows.Where(r=>name=="全部楼层"||name==r.Floor).ToList();Draw(); }
        private void Draw()
        {
            canvas.Children.Clear();if(canvas.ActualWidth<10||rows.Count==0)return;
            string name=floor.SelectedItem as string;
            var list=rows.Where(r=>name=="全部楼层"||name==r.Floor).ToList();
            var coords=list.SelectMany(r=>r.Input.Geometry.Select((v,i)=>new{v,i})).ToList();
            if(coords.Count==0)return;
            double minX=list.Min(r=>r.Input.Geometry.Where((x,i)=>i%3==0).Min()),maxX=list.Max(r=>r.Input.Geometry.Where((x,i)=>i%3==0).Max());
            double minY=list.Min(r=>r.Input.Geometry.Where((x,i)=>i%3==1).Min()),maxY=list.Max(r=>r.Input.Geometry.Where((x,i)=>i%3==1).Max());
            double scale=Math.Min((canvas.ActualWidth-40)/Math.Max(1,maxX-minX),(canvas.ActualHeight-90)/Math.Max(1,maxY-minY));
            double plotBottom=60+(canvas.ActualHeight-90+(maxY-minY)*scale)/2;
            foreach(var r in list.OrderBy(x=>x.Input.Kind=="slab"?0:1))
            {
                var g=r.Input.Geometry;int count=r.Input.Kind=="slab"?4:2;
                Brush brush=!r.Include?Brushes.LightGray:r==grid.SelectedItem?Brushes.Crimson:r.Input.Kind=="opening"?Brushes.DarkOrange:Brushes.SteelBlue;
                var line=new System.Windows.Shapes.Polyline{Stroke=brush,StrokeThickness=r==grid.SelectedItem?4:2};
                for(int i=0;i<count&&i*3+1<g.Length;i++)line.Points.Add(new Point(20+(g[i*3]-minX)*scale,plotBottom-(g[i*3+1]-minY)*scale));
                if(r.Input.Kind=="slab"&&line.Points.Count>0)line.Points.Add(line.Points[0]);canvas.Children.Add(line);
            }
            var legend=new TextBlock{Text="蓝：纳入候选  灰：排除  橙：洞口  红：当前行\n全部楼层为平面叠合，可选择单层查看",TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Brushes.DimGray};
            Canvas.SetTop(legend,3);Canvas.SetLeft(legend,8);canvas.Children.Add(legend);
        }
        private void Save(bool confirm)
        {
            if(package==null)return;ReadForm();
            var now=StructuralLayoutHost.Capture(doc);
            if(package.InputFingerprint!=StructuralLayoutWorkflow.InputFingerprint(now))
                throw new InvalidOperationException("模型已经变化，请重新读取，旧草案不能覆盖当前模型。");
            if(confirm)
            {
                var errors=StructuralLayoutWorkflow.Validate(package,now);
                if(errors.Count>0){MessageBox.Show(string.Join("\n",errors),"尚不能确认");return;}
            }
            var dialog=new SaveFileDialog{Title=confirm?"保存已确认的结构布置":"保存结构布置草案",Filter="布置记录 (*.json)|*.json",FileName=confirm?"结构布置_已确认.json":"结构布置_草案.json"};
            if(dialog.ShowDialog(this)!=true)return;
            if(confirm) StructuralLayoutWorkflow.Confirm(package,now);
            else {package.ConfirmedFingerprint=null;package.ConfirmedUtc=null;}
            File.WriteAllText(dialog.FileName,JsonConvert.SerializeObject(package,Formatting.Indented),new System.Text.UTF8Encoding(false));
            StructuralLayoutHost.Set(doc,package);
            status.Text=confirm?"已确认并保存。关闭窗口后可使用“构件智能化拆分”。":"草案已保存，尚未允许正式划分。";
        }
        private void LoadFile()
        {
            var dialog=new OpenFileDialog{Title="打开结构布置记录",Filter="布置记录 (*.json)|*.json"};
            if(dialog.ShowDialog(this)!=true)return;
            var p=JsonConvert.DeserializeObject<LayoutReviewPackage>(File.ReadAllText(dialog.FileName),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None});
            if(p==null||p.SchemaVersion!=1||p.Inputs==null||p.Decisions==null||
                p.InputFingerprint!=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc))||
                p.InputFingerprint!=StructuralLayoutWorkflow.InputFingerprint(p.Inputs))
                throw new InvalidOperationException("记录格式无效，或不是当前模型版本；不会恢复旧确认。");
            if(p.Decisions.Any(x=>x==null)||p.Inputs.Any(x=>x==null)||
                p.Decisions.Select(x=>x.Id).Distinct().Count()!=p.Decisions.Count||
                !p.Inputs.Select(x=>x.Id).OrderBy(x=>x).SequenceEqual(p.Decisions.Select(x=>x.Id).OrderBy(x=>x)))
                throw new InvalidOperationException("记录中的构件决定不完整或重复。");
            Bind(p);StructuralLayoutHost.Set(doc,p);
            string reason;status.Text=StructuralLayoutWorkflow.CanSlice(p,StructuralLayoutHost.Capture(doc),out reason)?"已恢复有效的布置确认。":"已打开草案："+reason;
        }
    }
}
