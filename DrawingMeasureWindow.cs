using System;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Axisnetextr
{
    public sealed class DrawingMeasureWindow:Window
    {
        private readonly DrawingSheet sheet;
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true};
        private readonly TextBlock result=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6)};
        private readonly TextBox factor=new TextBox{Text="1",Width=80};
        private readonly TextBox known=new TextBox{Width=100};
        private readonly ComboBox direction=new ComboBox{ItemsSource=new[]{"直线距离","水平距离","竖向距离"},SelectedIndex=2,Width=110};
        private readonly CheckBox confirmed=new CheckBox{Content="已核对图纸比例与量取位置"};
        private Point? a,b,pan;private double scale=1,ox=20,oy=20;
        public DrawingMeasureWindow(DrawingSheet drawing,Action<double,string> use=null)
        {
            sheet=drawing??throw new ArgumentNullException(nameof(drawing));Title="图纸两点量测";Width=1080;Height=760;MinWidth=850;MinHeight=560;WorkflowUi.Apply(this);
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};Content=root;
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(new TextBlock{Text="依次点击起点、终点；滚轮缩放，中键平移。靠近线端点或交点会吸附；按住 Alt 可自由取点。",TextWrapping=TextWrapping.Wrap});
            var bar=new WrapPanel();top.Children.Add(bar);bar.Children.Add(direction);bar.Children.Add(new TextBlock{Text=" 1图形单位 = ",VerticalAlignment=VerticalAlignment.Center});bar.Children.Add(factor);bar.Children.Add(new TextBlock{Text=" mm　已知距离(mm)：",VerticalAlignment=VerticalAlignment.Center});bar.Children.Add(known);
            Add(bar,"用当前两点校准",()=>{double mm;if(!double.TryParse(known.Text,out mm)||!StructuralLayoutWorkflow.Finite(mm)||mm<=0)throw new InvalidOperationException("请输入正的已知距离（毫米）。");double raw=Distance();if(raw<=0)throw new InvalidOperationException("请先量取已知尺寸的两个端点。");factor.Text=(mm/raw).ToString("R",CultureInfo.InvariantCulture);confirmed.IsChecked=false;});
            Add(bar,"重新量取",()=>{a=b=null;confirmed.IsChecked=false;Draw();});Add(bar,"显示整图",Fit);
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);footer.Children.Add(result);footer.Children.Add(confirmed);
            if(use!=null)WorkflowUi.Primary(Add(footer,"使用量测值",()=>{double value=Value();if(confirmed.IsChecked!=true)throw new InvalidOperationException("请先核对图纸比例与量取位置。");use(value,sheet.Path+"；版本 "+sheet.FileHash+"；两点量测 "+direction.SelectedItem+"；起点 "+a.Value+"；终点 "+b.Value+"；毫米系数 "+factor.Text);Close();}));
            root.Children.Add(canvas);
            direction.SelectionChanged+=(s,e)=>{confirmed.IsChecked=false;Draw();};factor.TextChanged+=(s,e)=>{confirmed.IsChecked=false;Draw();};
            canvas.MouseLeftButtonDown+=(s,e)=>{var p=e.GetPosition(canvas);var world=new Point((p.X-ox)/scale,(oy-p.Y)/scale);var snap=Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)?null:DrawingPrecision.Snap(sheet.Lines,world.X,world.Y,8/scale,true,true);if(snap!=null)world=new Point(snap.X,snap.Y);if(!a.HasValue||b.HasValue){a=world;b=null;}else b=world;confirmed.IsChecked=false;Draw();};
            canvas.MouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){pan=e.GetPosition(canvas);canvas.CaptureMouse();}};
            canvas.MouseMove+=(s,e)=>{if(pan.HasValue&&e.MiddleButton==MouseButtonState.Pressed){var p=e.GetPosition(canvas);ox+=p.X-pan.Value.X;oy+=p.Y-pan.Value.Y;pan=p;Draw();}};
            canvas.MouseUp+=(s,e)=>{pan=null;canvas.ReleaseMouseCapture();};
            canvas.MouseWheel+=(s,e)=>{var p=e.GetPosition(canvas);double next=Math.Max(1e-8,Math.Min(1e6,scale*(e.Delta>0?1.2:1/1.2))),k=next/scale;scale=next;ox=p.X-(p.X-ox)*k;oy=p.Y-(p.Y-oy)*k;Draw();e.Handled=true;};
            canvas.SizeChanged+=(s,e)=>Fit();PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){a=b=null;confirmed.IsChecked=false;Draw();}};
            result.Text=drawing.MillimetresConfirmed?"图纸已按毫米校准。请选取两点。":"图纸比例尚未确认，请先量取一个已知尺寸并校准。";
        }
        private Button Add(Panel p,string title,Action action){var button=new Button{Content=title,Margin=new Thickness(4)};button.Click+=(s,e)=>{try{action();}catch(Exception ex){result.Text=ex.Message;}};p.Children.Add(button);return button;}
        private double Distance(){if(!a.HasValue||!b.HasValue)return 0;var d=b.Value-a.Value;return direction.SelectedIndex==1?Math.Abs(d.X):direction.SelectedIndex==2?Math.Abs(d.Y):d.Length;}
        private double Value(){double k;if(!double.TryParse(factor.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out k)||!StructuralLayoutWorkflow.Finite(k)||k<=0)throw new InvalidOperationException("毫米换算系数必须为正数。");double value=Distance()*k;if(!StructuralLayoutWorkflow.Finite(value)||value<=0)throw new InvalidOperationException("请量取两个不同的位置，并检查距离方向。");return value;}
        private void Fit(){if(sheet.Lines.Count==0||canvas.ActualWidth<50)return;var pts=sheet.Lines.SelectMany(l=>new[]{new Point(l.X1,l.Y1),new Point(l.X2,l.Y2)}).ToList();double x=pts.Min(p=>p.X),y=pts.Min(p=>p.Y),w=pts.Max(p=>p.X)-x,h=pts.Max(p=>p.Y)-y;scale=Math.Max(1e-8,Math.Min((canvas.ActualWidth-40)/Math.Max(1,w),(canvas.ActualHeight-40)/Math.Max(1,h)));ox=canvas.ActualWidth/2-(x+w/2)*scale;oy=canvas.ActualHeight/2+(y+h/2)*scale;Draw();}
        private void Draw()
        {
            canvas.Children.Clear();var geometry=new StreamGeometry();using(var c=geometry.Open())foreach(var l in sheet.Lines){c.BeginFigure(new Point(ox+l.X1*scale,oy-l.Y1*scale),false,false);c.LineTo(new Point(ox+l.X2*scale,oy-l.Y2*scale),true,false);}canvas.Children.Add(new Path{Data=geometry,Stroke=Brushes.SlateGray,StrokeThickness=.7,IsHitTestVisible=false});
            foreach(var label in sheet.Labels.Where(l=>l!=null))DrawingTextVisual.Draw(canvas,label,scale,ox,oy,Brushes.Black);
            foreach(var p in new[]{a,b}.Where(p=>p.HasValue)){var dot=new Ellipse{Width=8,Height=8,Fill=Brushes.Red,IsHitTestVisible=false};Canvas.SetLeft(dot,ox+p.Value.X*scale-4);Canvas.SetTop(dot,oy-p.Value.Y*scale-4);canvas.Children.Add(dot);}
            if(a.HasValue&&b.HasValue){canvas.Children.Add(new Line{X1=ox+a.Value.X*scale,Y1=oy-a.Value.Y*scale,X2=ox+b.Value.X*scale,Y2=oy-b.Value.Y*scale,Stroke=Brushes.Red,StrokeThickness=2,IsHitTestVisible=false});try{result.Text=direction.SelectedItem+"："+Value().ToString("0.###")+" mm。量测是尺寸，不是绝对标高。";}catch(Exception ex){result.Text=ex.Message;}}
            else result.Text="请选择"+(a.HasValue?"终点":"起点")+"。比例未确认时，请先用已知尺寸校准。";
        }
    }
}
