using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Axisnetextr
{
    public sealed class ElevationReviewWindow:Window
    {
        private readonly List<DrawingSheet> drawings;
        private readonly List<ElevationFloorEdit> floors;
        private readonly Func<DrawingSheet> import;
        private readonly Action<List<ElevationFloorEdit>> apply;
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true};
        private readonly ComboBox source=new ComboBox{Width=320,DisplayMemberPath="Path"};
        private readonly ComboBox unit=new ComboBox{Width=160,ItemsSource=new[]{"无单位按 m","无单位按 mm"},SelectedIndex=0};
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
        private readonly StackPanel table=new StackPanel();
        private readonly ListBox candidates=new ListBox{Height=140,DisplayMemberPath="Display"};
        private readonly List<Row> rows=new List<Row>();
        private List<ElevationCandidate> found=new List<ElevationCandidate>();
        private bool filling;
        private double scale=1,ox=20,oy=20;private Point? start,pan;private double[] scope;private DrawingLabel selected;
        private DrawingSheet Sheet {get{return source.SelectedItem as DrawingSheet;}}
        private sealed class Row
        {
            public ElevationFloorEdit Floor;public CheckBox Use,Reviewed;public ComboBox Bottom,Top;public TextBlock Height;public double? ManualBottom,ManualTop;public string ManualEvidence;public TextBox Note;
        }
        public ElevationReviewWindow(IEnumerable<DrawingSheet> sheets,DrawingSheet initial,IEnumerable<ElevationFloorEdit> floorValues,Func<DrawingSheet> importDrawing,Action<List<ElevationFloorEdit>> applyValues)
        {
            drawings=sheets.ToList();floors=floorValues.ToList();import=importDrawing;apply=applyValues;
            Title="立面 / 剖面 · 楼层标高核对";Width=1380;Height=860;MinWidth=1060;MinHeight=680;WindowStartupLocation=WindowStartupLocation.CenterOwner;WorkflowUi.Apply(this);
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};Content=root;
            var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
            head.Children.Add(new TextBlock{Text="框选图纸 → 识别标高 → 核对楼层 → 批量应用",FontSize=22,FontWeight=FontWeights.SemiBold});
            head.Children.Add(new TextBlock{Text="左键拖框选择一幅立面或剖面的标高区域，滚轮缩放，中键平移。候选按标高文字、符号与引线筛选；点击候选可定位原图。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
            var bar=new WrapPanel();head.Children.Add(bar);bar.Children.Add(source);bar.Children.Add(unit);
            Button(bar,"打开参考 DWG",()=>{var s=import();if(s==null)return;if(!drawings.Contains(s))drawings.Add(s);source.ItemsSource=null;source.ItemsSource=drawings;source.SelectedItem=s;});
            Button(bar,"显示整图",Fit);Button(bar,"识别框选区域",Recognize);
            Button(bar,"两点量测尺寸",()=>{if(Sheet==null)throw new InvalidOperationException("请先打开图纸。");WorkflowWindows.ShowChild(this,new DrawingMeasureWindow(Sheet));});
            var footer=new DockPanel{Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var actions=new WrapPanel();DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);WorkflowUi.Primary(Button(actions,"应用已核对楼层",Commit));Button(actions,"取消",Close);footer.Children.Add(status);
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(520)});root.Children.Add(grid);
            grid.Children.Add(new Border{Child=canvas,BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1)});
            var right=new DockPanel{Margin=new Thickness(14,0,0,0)};Grid.SetColumn(right,1);grid.Children.Add(right);
            var summary=new StackPanel();DockPanel.SetDock(summary,Dock.Top);right.Children.Add(summary);
            summary.Children.Add(new TextBlock{Text="识别候选（点击定位，重复标注保留来源）",FontWeight=FontWeights.SemiBold});summary.Children.Add(candidates);
            summary.Children.Add(new TextBlock{Text="以下底 / 顶对应本系统楼层区间。楼层名称仅用于提示，不自动推断相邻楼层或补齐缺失标高。建筑完成面及局部标高须先核实转换依据，再通过手工补充填写。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
            right.Children.Add(new ScrollViewer{Content=table,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            foreach(var f in floors)BuildRow(f);
            candidates.SelectionChanged+=(s,e)=>Focus((candidates.SelectedItem as ElevationCandidate)?.Label);
            source.SelectionChanged+=(s,e)=>{Reset();Fit();};unit.SelectionChanged+=(s,e)=>Reset();
            canvas.SizeChanged+=(s,e)=>{if(scope==null)Fit();else Draw();};
            canvas.MouseWheel+=(s,e)=>{var p=e.GetPosition(canvas);double k=e.Delta>0?1.2:1/1.2;scale=Math.Max(1e-8,Math.Min(1e6,scale*k));ox=p.X-(p.X-ox)*k;oy=p.Y-(p.Y-oy)*k;Draw();e.Handled=true;};
            canvas.MouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){pan=e.GetPosition(canvas);canvas.CaptureMouse();}};
            canvas.MouseLeftButtonDown+=(s,e)=>{if(Sheet==null)return;start=World(e.GetPosition(canvas));canvas.CaptureMouse();};
            canvas.MouseMove+=(s,e)=>{var p=e.GetPosition(canvas);if(pan.HasValue&&e.MiddleButton==MouseButtonState.Pressed){ox+=p.X-pan.Value.X;oy+=p.Y-pan.Value.Y;pan=p;Draw();}else if(start.HasValue&&e.LeftButton==MouseButtonState.Pressed){SetScope(World(p));Draw();}};
            canvas.MouseUp+=(s,e)=>{if(e.ChangedButton==MouseButton.Left&&start.HasValue){SetScope(World(e.GetPosition(canvas)));start=null;canvas.ReleaseMouseCapture();Recognize();}pan=null;canvas.ReleaseMouseCapture();};
            source.ItemsSource=drawings;source.SelectedItem=initial??drawings.FirstOrDefault();status.Text="先打开参考图，再框选标高区域。所有原值在应用前保持不变。";
        }
        private Button Button(Panel p,string text,Action action){var b=new Button{Content=text,Margin=new Thickness(3)};b.Click+=(s,e)=>{try{action();}catch(Exception ex){status.Text=ex.Message;}};p.Children.Add(b);return b;}
        private static string N(double? n){return n.HasValue?n.Value.ToString("0.###"):"未填写";}
        private void BuildRow(ElevationFloorEdit f)
        {
            var p=new StackPanel{Margin=new Thickness(8)};table.Children.Add(new Border{Child=p,BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1),Margin=new Thickness(0,0,0,10)});
            var r=new Row{Floor=f,Use=new CheckBox{Content=f.Name+" · 纳入本次更新"},Reviewed=new CheckBox{Content="已核对楼层对应、单位和结构参照面"},Bottom=new ComboBox{DisplayMemberPath="Display",MinWidth=180},Top=new ComboBox{DisplayMemberPath="Display",MinWidth=180},Height=new TextBlock{TextWrapping=TextWrapping.Wrap},Note=new TextBox{ToolTip="手工补充或建筑面换算时，填写结构参照面、差值及依据"}};rows.Add(r);
            p.Children.Add(r.Use);p.Children.Add(new TextBlock{Text="原值：底 "+N(f.Bottom)+" / 顶 "+N(f.Top)+" mm",Margin=new Thickness(0,5,0,5)});
            var pair=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};p.Children.Add(pair);
            var lower=new StackPanel{Margin=new Thickness(0,0,6,0)};var upper=new StackPanel();pair.Children.Add(lower);pair.Children.Add(upper);
            lower.Children.Add(new TextBlock{Text="结构底标高候选"});lower.Children.Add(r.Bottom);upper.Children.Add(new TextBlock{Text="结构顶标高候选（楼板顶）"});upper.Children.Add(r.Top);p.Children.Add(r.Height);p.Children.Add(r.Reviewed);
            var extra=new StackPanel();p.Children.Add(new Expander{Header="补充 / 换算（仅缺失时）",Content=extra});extra.Children.Add(new TextBlock{Text="补充依据（手工填写时必填）"});extra.Children.Add(r.Note);r.Note.TextChanged+=(s,e)=>r.Reviewed.IsChecked=false;
            Button(extra,"手工补充 / 单点拾取",()=>{
                var picker=new DrawingAnnotationWindow(drawings,Sheet,f.Name+" · 手工补充结构标高",f.Name,true,new[]{"结构底标高 mm","结构顶标高 mm"},new[]{r.ManualBottom??f.Bottom,r.ManualTop??f.Top},import,(v,basis)=>{
                    ElevationRecognition.Validate(new[]{new ElevationFloorEdit{Id=f.Id,Name=f.Name,Bottom=v[0],Top=v[1]}});
                    r.Bottom.SelectedItem=null;r.Top.SelectedItem=null;r.ManualBottom=v[0];r.ManualTop=v[1];r.ManualEvidence=basis;r.Use.IsChecked=true;r.Reviewed.IsChecked=false;Update(r);
                });WorkflowWindows.ShowChild(this,picker);
            });
            r.Bottom.SelectionChanged+=(s,e)=>Changed(r,r.Bottom);r.Top.SelectionChanged+=(s,e)=>Changed(r,r.Top);Update(r);
        }
        private void Changed(Row r,ComboBox box){box.ToolTip=(box.SelectedItem as ElevationCandidate)?.Display+"\n"+(box.SelectedItem as ElevationCandidate)?.Label.Text;r.ManualBottom=null;r.ManualTop=null;r.ManualEvidence=null;r.Reviewed.IsChecked=false;if(box.SelectedItem!=null)r.Use.IsChecked=true;Update(r);if(!filling)Focus((box.SelectedItem as ElevationCandidate)?.Label);}
        private void Update(Row r){var b=(r.Bottom.SelectedItem as ElevationCandidate)?.Value??r.ManualBottom;var t=(r.Top.SelectedItem as ElevationCandidate)?.Value??r.ManualTop;r.Height.Text="本次：底 "+N(b)+" / 顶 "+N(t)+" mm；层高 "+(b.HasValue&&t.HasValue?N(t-b):"待补齐")+" mm";}
        private void Reset(){scope=null;selected=null;found.Clear();candidates.ItemsSource=null;foreach(var r in rows){r.Bottom.ItemsSource=null;r.Top.ItemsSource=null;r.ManualBottom=null;r.ManualTop=null;r.ManualEvidence=null;r.Note.Text="";r.Use.IsChecked=false;r.Reviewed.IsChecked=false;Update(r);}status.Text="图纸或单位已改变，请重新框选识别。";Draw();}
        private Point World(Point p){return new Point((p.X-ox)/scale,(oy-p.Y)/scale);}
        private void SetScope(Point p){if(!start.HasValue)return;scope=new[]{Math.Min(start.Value.X,p.X),Math.Min(start.Value.Y,p.Y),Math.Max(start.Value.X,p.X),Math.Max(start.Value.Y,p.Y)};}
        private void Recognize()
        {
            if(Sheet==null||scope==null||scope[2]-scope[0]<1||scope[3]-scope[1]<1){status.Text="请先拖框选择立面 / 剖面的标高区域。";return;}
            found=ElevationRecognition.Recognize(Sheet,scope,floors.Select(f=>f.Name),unit.SelectedIndex==0);candidates.ItemsSource=found;filling=true;
            foreach(var r in rows){r.Bottom.ItemsSource=null;r.Top.ItemsSource=null;r.ManualBottom=null;r.ManualTop=null;r.ManualEvidence=null;r.Note.Text="";r.Use.IsChecked=false;r.Reviewed.IsChecked=false;r.Bottom.ItemsSource=found.OrderByDescending(c=>c.Floor==r.Floor.Name).ToList();r.Top.ItemsSource=found.OrderByDescending(c=>c.Floor==r.Floor.Name).ToList();
                var same=found.Where(c=>c.Floor==r.Floor.Name&&c.Nature=="结构标高").ToList();
                var low=same.Where(c=>(c.Label.Text??"").Contains("底标高")).ToList();var high=same.Where(c=>(c.Label.Text??"").Contains("顶标高")).ToList();
                if(low.Select(c=>c.Value).Distinct().Count()==1)r.Bottom.SelectedItem=low[0];if(high.Select(c=>c.Value).Distinct().Count()==1)r.Top.SelectedItem=high[0];
                r.Reviewed.IsChecked=false;Update(r);}
            filling=false;status.Text="识别到 "+found.Count+" 处候选；按楼层选择底 / 顶标高并核对。未识别的标注可用手工补充。";Draw();
        }
        private string Evidence(ElevationCandidate c){return c==null?"":Sheet.Path+"；版本 "+Sheet.FileHash+"；框选 "+string.Join(",",scope.Select(x=>x.ToString("R")))+"；文字「"+c.Label.Text+"」@"+c.Label.X+","+c.Label.Y+"；"+c.Display+"；"+unit.SelectedItem;}
        private void Commit()
        {
            var edits=new List<ElevationFloorEdit>();
            foreach(var r in rows.Where(x=>x.Use.IsChecked==true))
            {
                if(r.Reviewed.IsChecked!=true)throw new InvalidOperationException(r.Floor.Name+" 尚未核对。");
                var b=r.Bottom.SelectedItem as ElevationCandidate;var t=r.Top.SelectedItem as ElevationCandidate;
                if(new[]{b,t}.Any(x=>x!=null&&(x.Nature=="建筑完成面"||x.Nature=="局部或非楼层顶面")))throw new InvalidOperationException(r.Floor.Name+" 选中了建筑或局部标高，请核实结构标高后用手工补充，并记录转换依据。");
                if(r.ManualEvidence!=null&&string.IsNullOrWhiteSpace(r.Note.Text))throw new InvalidOperationException(r.Floor.Name+"：请填写手工补充或换算依据。");
                edits.Add(new ElevationFloorEdit{Id=r.Floor.Id,Name=r.Floor.Name,Bottom=b?.Value??r.ManualBottom,Top=t?.Value??r.ManualTop,Evidence="补充依据："+r.Note.Text+"\n"+(r.ManualEvidence??("底："+Evidence(b)+"\n顶："+Evidence(t)+"\n已人工核对结构参照面和楼层对应"))});
            }
            ElevationRecognition.Validate(edits);apply(edits);Close();
        }
        private void Focus(DrawingLabel l){selected=l;if(l==null)return;double h=DrawingAnnotations.TextHeight(l);scale=Math.Min(canvas.ActualWidth/(DrawingAnnotations.TextWidth(l)+20*h),canvas.ActualHeight/(12*h));ox=canvas.ActualWidth/2-l.X*scale;oy=canvas.ActualHeight/2+l.Y*scale;Draw();}
        private void Fit(){if(Sheet==null||canvas.ActualWidth<20)return;var pts=Sheet.Lines.SelectMany(l=>new[]{new Point(l.X1,l.Y1),new Point(l.X2,l.Y2)}).Concat(Sheet.Labels.Select(l=>new Point(l.X,l.Y))).ToList();if(pts.Count==0)return;double a=pts.Min(p=>p.X),b=pts.Min(p=>p.Y),c=pts.Max(p=>p.X),d=pts.Max(p=>p.Y);scale=Math.Max(1e-8,Math.Min((canvas.ActualWidth-50)/Math.Max(1,c-a),(canvas.ActualHeight-50)/Math.Max(1,d-b)));ox=canvas.ActualWidth/2-(a+c)/2*scale;oy=canvas.ActualHeight/2+(b+d)/2*scale;Draw();}
        private void Draw()
        {
            canvas.Children.Clear();if(Sheet==null)return;var g=new StreamGeometry();using(var ctx=g.Open())foreach(var l in Sheet.Lines){ctx.BeginFigure(new Point(ox+l.X1*scale,oy-l.Y1*scale),false,false);ctx.LineTo(new Point(ox+l.X2*scale,oy-l.Y2*scale),true,false);}g.Freeze();canvas.Children.Add(new Path{Data=g,Stroke=Brushes.LightSlateGray,StrokeThickness=.7,IsHitTestVisible=false});
            foreach(var l in Sheet.Labels)DrawingTextVisual.Draw(canvas,l,scale,ox,oy,found.Any(c=>c.Label==l)?Brushes.RoyalBlue:Brushes.Black);
            if(scope!=null)Outline(new Rect(ox+scope[0]*scale,oy-scope[3]*scale,(scope[2]-scope[0])*scale,(scope[3]-scope[1])*scale),Brushes.Teal);
            if(selected!=null){var r=DrawingTextVisual.Bounds(selected,scale,ox,oy);r.Inflate(5,5);Outline(r,Brushes.Crimson);}
        }
        private void Outline(Rect r,Brush color){var shape=new Rectangle{Width=r.Width,Height=r.Height,Stroke=color,StrokeThickness=2,IsHitTestVisible=false};Canvas.SetLeft(shape,r.Left);Canvas.SetTop(shape,r.Top);canvas.Children.Add(shape);}
    }
}
