using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Axisnetextr
{
    public sealed class DrawingAnnotationWindow:Window
    {
        private readonly List<DrawingSheet> drawings;
        private readonly Func<DrawingSheet> import;
        private readonly Action<double[],string> apply;
        private readonly bool levels;
        private readonly string code,initialPath;
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true};
        private readonly ComboBox source=new ComboBox{Width=300,DisplayMemberPath="Path"};
        private readonly ComboBox unit=new ComboBox{ItemsSource=new[]{"mm（毫米）","m（米）"}};
        private readonly ComboBox target=new ComboBox();
        private readonly ComboBox numbers=new ComboBox{MinHeight=34};
        private readonly TextBox search=new TextBox();
        private readonly ListBox matches=new ListBox{Height=100};
        private readonly TextBlock message=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,8)};
        private readonly TextBlock chosen=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        private readonly TextBlock difference=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        private readonly CheckBox confirmed=new CheckBox{Content="已核对标注对象、单位和参照面",Margin=new Thickness(0,12,0,8)};
        private readonly List<TextBox> fields=new List<TextBox>();
        private readonly List<string> origins=new List<string>();
        public readonly List<DrawingStroke> Highlights=new List<DrawingStroke>();
        private DrawingSheet Sheet {get{return source.SelectedItem as DrawingSheet;}}
        private DrawingLabel selected;private double scale=1,ox=20,oy=20;private Point? pan;private bool programmatic;
        public DrawingAnnotationWindow(IEnumerable<DrawingSheet> sheets,DrawingSheet initial,string title,string query,bool floorLevels,string[] captions,double?[] values,Func<DrawingSheet> importDrawing,Action<double[],string> applyValues)
        {
            drawings=sheets.ToList();import=importDrawing;apply=applyValues;levels=floorLevels;code=query;initialPath=initial?.Path;
            Title=title;Width=1200;Height=820;MinWidth=960;MinHeight=640;WindowStartupLocation=WindowStartupLocation.CenterOwner;WorkflowUi.Apply(this);
            var root=new DockPanel{Background=Brushes.White,Margin=new Thickness(16)};Content=root;
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            header.Children.Add(new TextBlock{Text=title,FontSize=22,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
            header.Children.Add(new TextBlock{Text=levels?"点选底、顶标高可自动计算层高；也可选择层高标注，由底标高推算顶标高。请核对结构面与建筑完成面的差别。":"红线标识当前门窗位置。可打开门窗表或立面图，点选洞高、窗台标注；同编号的本层对象统一应用。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,12)});
            var bar=new WrapPanel{Margin=new Thickness(0,0,0,10)};header.Children.Add(bar);bar.Children.Add(source);
            Button(bar,"打开参考 DWG",()=>{var s=import();if(s==null)return;if(!drawings.Contains(s))drawings.Add(s);source.ItemsSource=null;source.ItemsSource=drawings;source.SelectedItem=s;});
            if(!levels)Button(bar,"查看同编号门窗表候选",ReviewSchedule);
            Button(bar,"显示整图",Fit);Button(bar,"定位当前门窗",FocusTargets);
            Button(bar,"两点量测尺寸",()=>{
                if(Sheet==null)throw new InvalidOperationException("请先打开图纸。");
                WorkflowWindows.ShowChild(this,new DrawingMeasureWindow(Sheet,(value,evidence)=>{
                    int i=target.SelectedIndex;
                    if(levels){double bottom;if(!double.TryParse(fields[0].Text,NumberStyles.Float,CultureInfo.InvariantCulture,out bottom)||!StructuralLayoutWorkflow.Finite(bottom))throw new InvalidOperationException("先填写结构底标高，量测尺寸将作为层高推算顶标高。");value+=bottom;i=1;evidence="底标高 "+bottom+" mm + 量测层高；"+evidence;}
                    if(i<0||i>=fields.Count)return;programmatic=true;try{fields[i].Text=value.ToString("0.###",CultureInfo.InvariantCulture);origins[i]=evidence;}finally{programmatic=false;}confirmed.IsChecked=false;UpdateDifference();message.Text="已填入量测尺寸，请核对后应用。";
                }));
            });
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(330)});root.Children.Add(grid);
            grid.Children.Add(new Border{Child=canvas,BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1)});
            var right=new DockPanel{Margin=new Thickness(16,0,0,0)};Grid.SetColumn(right,1);grid.Children.Add(right);
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);right.Children.Add(footer);
            var panel=new StackPanel();var scroll=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};right.Children.Add(scroll);
            Label(panel,"筛选图中文字（可改为编号、窗台或标高）");panel.Children.Add(search);panel.Children.Add(matches);
            panel.Children.Add(chosen);Label(panel,"无单位数字按以下单位读取");unit.SelectedIndex=levels?1:0;panel.Children.Add(unit);
            Label(panel,"选中文字中的数值 → 毫米");panel.Children.Add(numbers);
            Label(panel,"填入字段");target.ItemsSource=levels?captions.Concat(new[]{"层高（底标高＋层高→顶标高）"}).ToArray():captions;target.SelectedIndex=0;panel.Children.Add(target);Button(panel,"将选中数值填入字段",AssignNumber);
            var outputs=new System.Windows.Controls.Primitives.UniformGrid{Columns=captions.Length,Margin=new Thickness(0,8,0,0)};footer.Children.Add(outputs);
            for(int i=0;i<captions.Length;i++)
            {
                var cell=new StackPanel{Margin=new Thickness(0,0,6,0)};outputs.Children.Add(cell);Label(cell,captions[i]);var field=new TextBox{Text=values[i]?.ToString("0.###",CultureInfo.InvariantCulture)??""};fields.Add(field);origins.Add("保留原值 / 人工填写");cell.Children.Add(field);int n=i;
                field.TextChanged+=(s,e)=>{if(!programmatic){origins[n]="人工填写";confirmed.IsChecked=false;}UpdateDifference();};
            }
            footer.Children.Add(difference);footer.Children.Add(confirmed);footer.Children.Add(message);
            var actions=new WrapPanel();footer.Children.Add(actions);var save=Button(actions,"核对并应用",Commit);WorkflowUi.Primary(save);Button(actions,"取消",Close);
            search.TextChanged+=(s,e)=>RefreshMatches();source.SelectionChanged+=(s,e)=>{selected=null;numbers.ItemsSource=null;chosen.Text="";RefreshMatches();Fit();};
            matches.SelectionChanged+=(s,e)=>{if(matches.SelectedItem is ListBoxItem item){selected=item.Tag as DrawingLabel;ReadNumbers();FocusSelected();}};
            unit.SelectionChanged+=(s,e)=>{confirmed.IsChecked=false;ReadNumbers();};
            canvas.SizeChanged+=(s,e)=>Fit();
            canvas.MouseWheel+=(s,e)=>{var p=e.GetPosition(canvas);double factor=e.Delta>0?1.2:1/1.2;scale*=factor;ox=p.X-(p.X-ox)*factor;oy=p.Y-(p.Y-oy)*factor;Draw();e.Handled=true;};
            canvas.MouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){pan=e.GetPosition(canvas);canvas.CaptureMouse();}};
            canvas.MouseMove+=(s,e)=>{if(pan.HasValue&&e.MiddleButton==MouseButtonState.Pressed){var p=e.GetPosition(canvas);ox+=p.X-pan.Value.X;oy+=p.Y-pan.Value.Y;pan=p;Draw();}};
            canvas.MouseUp+=(s,e)=>{pan=null;canvas.ReleaseMouseCapture();};
            canvas.MouseLeftButtonDown+=(s,e)=>{if(Sheet==null)return;var p=e.GetPosition(canvas);selected=Sheet.Labels.Where(l=>l!=null).Select(l=>new{Label=l,Box=DrawingTextVisual.Bounds(l,scale,ox,oy)}).Where(x=>{var b=x.Box;b.Inflate(4,4);return b.Contains(p);}).OrderBy(x=>x.Box.Width*x.Box.Height).Select(x=>x.Label).FirstOrDefault();ReadNumbers();Draw();};
            source.ItemsSource=drawings;source.SelectedItem=initial??drawings.FirstOrDefault();search.Text=query??"";
            if(!levels&&Sheet!=null)for(int i=0;i<fields.Count;i++)if(string.IsNullOrWhiteSpace(fields[i].Text))
            {var suggestion=DrawingAnnotations.Suggest(Sheet.Labels,code,i==1);if(suggestion.HasValue){fields[i].Text=suggestion.Value.ToString("0.###",CultureInfo.InvariantCulture);origins[i]="同编号明确文字候选，待核对；"+Sheet.Path+"；版本 "+Sheet.FileHash;}}
            UpdateDifference();
        }
        private void ReviewSchedule()
        {
            if(Sheet==null)throw new InvalidOperationException("请先打开门窗表所在图纸。");
            var rows=DrawingAnnotations.ScheduleCandidates(Sheet,code);if(rows.Count==0){message.Text="未找到带明确编号/尺寸列标题的同编号表格行。可切换门窗表图纸，或继续点选明确尺寸文字；未按编号猜测尺寸。";return;}
            var box=new Window{Title="同编号门窗表候选 · "+code,Width=900,Height=520,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16)};box.Content=root;var panel=new StackPanel();DockPanel.SetDock(panel,Dock.Bottom);root.Children.Add(panel);var help=new TextBlock{Text="选择一行后回到图纸核对原文位置，再使用“核对并应用”。存在冲突时不自动选用。未提供的字段保留原值。",TextWrapping=TextWrapping.Wrap};panel.Children.Add(help);var use=new Button{Content="定位并填入所选行候选",Margin=new Thickness(0,10,0,0)};panel.Children.Add(use);
            var table=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,ItemsSource=rows};root.Children.Add(table);foreach(var c in new[]{new[]{"编号","Code"},new[]{"宽 mm","Width"},new[]{"高 mm","Height"},new[]{"窗台 mm","Sill"},new[]{"待核问题","Issue"}})table.Columns.Add(new DataGridTextColumn{Header=c[0],Binding=new System.Windows.Data.Binding(c[1]),MinWidth=110,Width=new DataGridLength(c[1]=="Issue"?3:1,DataGridLengthUnitType.Star)});
            use.Click+=(a,b)=>{var row=table.SelectedItem as OpeningScheduleCandidate;if(row==null){help.Text="请选择候选行。";return;}programmatic=true;try{if(row.Height.HasValue&&fields.Count>0){fields[0].Text=row.Height.Value.ToString("R",CultureInfo.InvariantCulture);origins[0]=row.Evidence;}if(row.Sill.HasValue&&fields.Count>1){fields[1].Text=row.Sill.Value.ToString("R",CultureInfo.InvariantCulture);origins[1]=row.Evidence;}}finally{programmatic=false;}confirmed.IsChecked=false;selected=row.Anchor;ReadNumbers();FocusSelected();message.Text="已填入表格候选，尚未应用。"+row.Issue;box.Close();};WorkflowWindows.ShowChild(this,box);
        }
        private static void Label(Panel p,string text){p.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)});}
        private Button Button(Panel p,string text,Action action){var b=new Button{Content=text,Margin=new Thickness(4)};b.Click+=(s,e)=>{try{action();}catch(Exception ex){message.Text=ex.Message;}};p.Children.Add(b);return b;}
        private void RefreshMatches()
        {
            matches.Items.Clear();if(Sheet==null)return;string q=search.Text.Trim();
            foreach(var l in Sheet.Labels.Where(l=>l!=null&&!string.IsNullOrWhiteSpace(l.Text)&&(q.Length==0||l.Text.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0)).Take(200))
                matches.Items.Add(new ListBoxItem{Content=new TextBlock{Text=l.Text,TextWrapping=TextWrapping.Wrap},Tag=l});
        }
        private void ReadNumbers()
        {
            chosen.Text=selected==null?"在图上点选文字，或选择筛选结果。":"已选："+selected.Text;
            var values=DrawingAnnotations.Numbers(selected?.Text,unit.SelectedIndex==1);numbers.ItemsSource=values;if(values.Count>0)numbers.SelectedIndex=0;
            if(selected!=null&&values.Count==0)message.Text="该文字没有可读取的独立尺寸数字；编号本身不会自动当成尺寸。";
        }
        private void AssignNumber()
        {
            if(selected==null||numbers.SelectedItem==null)throw new InvalidOperationException("请先点选含尺寸的文字，并选择数值。");
            int i=target.SelectedIndex;double value=(double)numbers.SelectedItem;string calculation="";
            if(levels&&i==2){double bottom;if(!double.TryParse(fields[0].Text,NumberStyles.Float,CultureInfo.InvariantCulture,out bottom)||!StructuralLayoutWorkflow.Finite(bottom)||value<=0)throw new InvalidOperationException("先填写有效底标高，并选择正的层高数值。");calculation="底标高 "+bottom+" mm + 层高 "+value+" mm；";value+=bottom;i=1;}
            programmatic=true;try{fields[i].Text=value.ToString("0.###",CultureInfo.InvariantCulture);}finally{programmatic=false;}
            origins[i]=calculation+Sheet.Path+"；版本 "+Sheet.FileHash+"；文字「"+selected.Text+"」；位置 "+selected.X.ToString("R",CultureInfo.InvariantCulture)+","+selected.Y.ToString("R",CultureInfo.InvariantCulture)+"；无单位按 "+unit.SelectedItem;
            confirmed.IsChecked=false;message.Text="已填入 "+target.SelectedItem+"，可继续选择其他字段。";UpdateDifference();
        }
        private void UpdateDifference()
        {double a,b;difference.Text=levels&&fields.Count==2&&double.TryParse(fields[0].Text,out a)&&double.TryParse(fields[1].Text,out b)?"层高 = 顶标高 − 底标高 = "+(b-a).ToString("0.###")+" mm":"";}
        private void Commit()
        {
            var values=new List<double>();foreach(var field in fields){double value;if(!double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out value)||!StructuralLayoutWorkflow.Finite(value))throw new InvalidOperationException("请补齐有效数值，最终输入单位为毫米。");values.Add(value);}
            if(confirmed.IsChecked!=true)throw new InvalidOperationException("请核对标注对应对象、单位和参照面后勾选确认。");
            apply(values.ToArray(),string.Join("；",origins.Select((origin,i)=>target.Items[i]+"="+values[i].ToString("R",CultureInfo.InvariantCulture)+" mm；"+origin)));Close();
        }
        private void FocusSelected(){if(selected==null)return;scale=Math.Min((canvas.ActualWidth-80)/Math.Max(1500,DrawingAnnotations.TextWidth(selected)*4),(canvas.ActualHeight-80)/Math.Max(1500,DrawingAnnotations.TextHeight(selected)*10));ox=canvas.ActualWidth/2-selected.X*scale;oy=canvas.ActualHeight/2+selected.Y*scale;Draw();}
        private void FocusTargets(){if(Sheet?.Path!=initialPath||Highlights.Count==0){message.Text="当前参考图中没有平面门窗定位，请切换回原平面。";return;}FitBounds(Highlights.Min(l=>Math.Min(l.X1,l.X2))-1000,Highlights.Min(l=>Math.Min(l.Y1,l.Y2))-1000,Highlights.Max(l=>Math.Max(l.X1,l.X2))+1000,Highlights.Max(l=>Math.Max(l.Y1,l.Y2))+1000);}
        private void Fit()
        {
            if(Sheet==null||canvas.ActualWidth<20)return;
            var points=Sheet.Lines.SelectMany(l=>new[]{new Point(l.X1,l.Y1),new Point(l.X2,l.Y2)}).Concat(Sheet.Labels.Where(l=>l!=null).Select(l=>new Point(l.X,l.Y))).ToList();
            if(points.Count==0)return;FitBounds(points.Min(p=>p.X),points.Min(p=>p.Y),points.Max(p=>p.X),points.Max(p=>p.Y));
        }
        private void FitBounds(double x1,double y1,double x2,double y2){scale=Math.Max(0.000001,Math.Min((canvas.ActualWidth-60)/Math.Max(1,x2-x1),(canvas.ActualHeight-60)/Math.Max(1,y2-y1)));ox=canvas.ActualWidth/2-(x1+x2)/2*scale;oy=canvas.ActualHeight/2+(y1+y2)/2*scale;Draw();}
        private void Draw()
        {
            canvas.Children.Clear();if(Sheet==null)return;
            var geometry=new StreamGeometry();using(var ctx=geometry.Open())foreach(var l in Sheet.Lines){ctx.BeginFigure(new Point(l.X1*scale+ox,oy-l.Y1*scale),false,false);ctx.LineTo(new Point(l.X2*scale+ox,oy-l.Y2*scale),true,false);}geometry.Freeze();
            canvas.Children.Add(new Path{Data=geometry,Stroke=Brushes.LightSlateGray,StrokeThickness=.7,IsHitTestVisible=false});
            foreach(var l in Sheet.Labels.Where(l=>l!=null))DrawingTextVisual.Draw(canvas,l,scale,ox,oy,l==selected?Brushes.Blue:Brushes.Black);
            if(Sheet.Path==initialPath)foreach(var l in Highlights)canvas.Children.Add(new Line{X1=l.X1*scale+ox,Y1=oy-l.Y1*scale,X2=l.X2*scale+ox,Y2=oy-l.Y2*scale,Stroke=Brushes.Crimson,StrokeThickness=4,IsHitTestVisible=false});
            if(selected!=null){var b=DrawingTextVisual.Bounds(selected,scale,ox,oy);var outline=new Rectangle{Width=b.Width+8,Height=b.Height+8,Stroke=Brushes.RoyalBlue,StrokeThickness=2,IsHitTestVisible=false};Canvas.SetLeft(outline,b.Left-4);Canvas.SetTop(outline,b.Top-4);canvas.Children.Add(outline);}
        }
    }
}
