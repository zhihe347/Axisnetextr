using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PageData = Axisnetextr.RebarNativeDrawings.DrawingPage;

namespace Axisnetextr
{
    internal sealed class DrawingSurface : FrameworkElement
    {
        private PageData page;
        private double[] bounds;
        private readonly DrawingVisual graphic = new DrawingVisual();
        private double zoom=1;
        // Store pan before the viewport scale so a resized or restored view
        // keeps the same point on the sheet at its centre.
        private Vector pan;
        private bool followBars;
        private double Units => bounds!=null && ActualWidth>32 && ActualHeight>32 ? FitScale(bounds) : 1;
        private Point? anchor,pressed;
        private readonly List<Tuple<Rect,string>> codeBoxes=new List<Tuple<Rect,string>>();
        internal Action<string> Navigate;
        internal Tuple<double,Vector> View => Tuple.Create(zoom,pan);
        internal void Restore(Tuple<double,Vector> view)
        {
            if(view==null)return;
            zoom=view.Item1;pan=view.Item2;Position();
        }
        private static readonly Dictionary<string,Brush> Inks = new Dictionary<string,Brush> {
            ["轮廓"]=Brushes.MidnightBlue, ["尺寸"]=Brushes.SteelBlue, ["钢筋"]=Brushes.DarkCyan,
            ["钢板"]=Brushes.DarkSlateBlue, ["剖切"]=Brushes.DarkSlateGray, ["剖面填充"]=Brushes.LightSlateGray, ["平面编号"]=Brushes.DarkCyan,
            ["平面引线"]=Brushes.Teal, ["孔位"]=Brushes.Firebrick, ["凹槽"]=Brushes.Sienna,
            ["图框"]=Brushes.SlateGray, ["墙体底图"]=Brushes.SlateGray, ["板边底图"]=Brushes.LightSteelBlue
        };
        private static readonly Typeface Face=new Typeface("Microsoft YaHei UI");
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => index==0 ? graphic : throw new ArgumentOutOfRangeException();
        internal DrawingSurface()
        {
            ClipToBounds = true; Focusable=true;
            Cursor=Cursors.Hand;
            AddVisualChild(graphic);
            SizeChanged+=(s,e)=>{if(followBars)ShowBarTable();else Position();};
            MouseWheel+=(s,e)=>{ Zoom(e.Delta>0 ? 1.25 : .8,e.GetPosition(this)); e.Handled=true; };
            MouseDown+=(s,e)=>{
                if(e.ChangedButton!=MouseButton.Left && e.ChangedButton!=MouseButton.Middle) return;
                Focus();
                if(e.ClickCount>1){ Fit(); return; }
                anchor=e.GetPosition(this);
                pressed=e.ChangedButton==MouseButton.Left ? anchor : null;
                CaptureMouse();e.Handled=true;
            };
            MouseMove+=(s,e)=>{
                if(!anchor.HasValue || !IsMouseCaptured)return;
                var now=e.GetPosition(this);
                if(pressed.HasValue && (now-pressed.Value).Length<SystemParameters.MinimumHorizontalDragDistance)return;
                pressed=null;followBars=false;pan+=(now-anchor.Value)/Units;anchor=now;Position();
            };
            MouseUp+=(s,e)=>{
                var now=e.GetPosition(this);
                var code=pressed.HasValue && e.ChangedButton==MouseButton.Left &&
                    (now-pressed.Value).Length<SystemParameters.MinimumHorizontalDragDistance ? CodeAt(now) : null;
                pressed=anchor=null;ReleaseMouseCapture();
                if(code!=null){Navigate?.Invoke(code);e.Handled=true;}
            };
            LostMouseCapture+=(s,e)=>pressed=anchor=null;
            KeyDown+=(s,e)=>{
                double distance=32/Units;
                switch(e.Key)
                {
                    case Key.Home: Fit(); break;
                    case Key.Add: case Key.OemPlus: Zoom(1.25); break;
                    case Key.Subtract: case Key.OemMinus: Zoom(.8); break;
                    case Key.Left: followBars=false;pan.X+=distance; break; case Key.Right: followBars=false;pan.X-=distance; break;
                    case Key.Down: followBars=false;pan.Y-=distance; break; case Key.Up: followBars=false;pan.Y+=distance; break;
                    default:return;
                }
                e.Handled=true;Position();
            };
        }
        protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Brushes.White,null,new Rect(RenderSize));
        internal void Load(PageData data)
        {
            page=data;followBars=false;
            codeBoxes.Clear();
            using(var dc=graphic.RenderOpen())
            {
                if(data==null)return;
                bounds=RebarNativeDrawings.DrawingBounds(data.Items);
                double u=page.PlotScale;
                var pens=new Dictionary<string,Pen>();
                foreach(var p in page.Items)
                {
                    string role=p.Role??"";
                    var brush=Inks.TryGetValue(role,out var color)?color:Brushes.Black;
                    string key=role+(p.Hidden?"-dash":"");
                    if(!pens.TryGetValue(key,out var pen))
                    {
                        double width=role=="墙体底图" ? .95 : role=="轮廓" || role=="钢筋" ? .38 : role=="尺寸" || role=="剖面填充" ? .16 : .24;
                        pen=new Pen(brush,width*u);
                        if(p.Hidden)pen.DashStyle=new DashStyle(new[]{6d,4},0);
                        pen.Freeze();pens.Add(key,pen);
                    }
                    var pt=new Point(p.X,-p.Y);
                    if(p.Kind=="line")dc.DrawLine(pen,pt,new Point(p.X2,-p.Y2));
                    else if(p.Kind=="circle")dc.DrawEllipse(null,pen,pt,p.Size*.5,p.Size*.5);
                    else if(p.Kind=="text" && p.Size>0 && !string.IsNullOrEmpty(p.Text))
                    {
                        var text=new FormattedText(p.Text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                            Face,p.Size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                        if(page.Plan && role=="平面编号" && p.Angle==0)
                        {
                            // A steel plate and its section can share one label. Use
                            // actual text advances to distinguish the two targets.
                            double Advance(int n)=>n==0?0:new FormattedText(p.Text.Substring(0,n),
                                CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Face,p.Size,brush,
                                VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
                            foreach(System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(p.Text,@"[^\s/×]+"))
                            {
                                if(match.Index>0 && p.Text[match.Index-1]=='×')continue;
                                double x=Advance(match.Index);
                                var box=new Rect(pt.X+x,pt.Y-text.Baseline,Advance(match.Index+match.Length)-x,text.Height);
                                codeBoxes.Add(Tuple.Create(box,match.Value));
                            }
                        }
                        if(p.Angle!=0)dc.PushTransform(new RotateTransform(-p.Angle*180/Math.PI,pt.X,pt.Y));
                        dc.DrawText(text,new Point(pt.X,pt.Y-text.Baseline));
                        if(p.Angle!=0)dc.Pop();
                    }
                }
            }
            Fit();
        }
        internal string CodeAt(Point screen)
        {
            if(page?.Plan!=true || graphic.Transform?.Inverse==null)return null;
            var p=graphic.Transform.Inverse.Transform(screen);
            return codeBoxes.FirstOrDefault(pair=>pair.Item1.Contains(p))?.Item2;
        }
        private double FitScale(double[] area)=>Math.Min((ActualWidth-32)/Math.Max(1,area[2]-area[0]),
            (ActualHeight-32)/Math.Max(1,area[3]-area[1]));
        internal void ShowBarTable()
        {
            if(page==null||ActualWidth<=32||ActualHeight<=32||!page.Items.Any(p=>p.IsBarTable))return;
            followBars=true;
            var area=RebarNativeDrawings.DrawingBounds(page.Items.Where(p=>p.IsBarTable));
            zoom=Math.Max(1,Math.Min(64,FitScale(area)/FitScale(bounds)*.94));
            pan=new Vector(bounds[2]+bounds[0]-area[2]-area[0],area[3]+area[1]-bounds[3]-bounds[1])*(zoom/2);
            Position();
        }
        internal void Fit(){ followBars=false;zoom=1;pan=new Vector(); Position(); }
        internal void Zoom(double factor,Point? point=null)
        {
            double next=Math.Max(.4,Math.Min(64,zoom*factor));
            var center=new Point(ActualWidth/2,ActualHeight/2);
            followBars=false;
            var offset=((point??center)-center)/Units;
            pan=offset-(offset-pan)*(next/zoom);zoom=next;
            Position();
        }
        private void Position()
        {
            if(page==null||bounds==null||ActualWidth<=32||ActualHeight<=32)return;
            double scale=zoom*FitScale(bounds);
            graphic.Transform=new MatrixTransform(scale,0,0,scale,ActualWidth/2+pan.X*Units-(bounds[2]+bounds[0])/2*scale,
                ActualHeight/2+pan.Y*Units+(bounds[3]+bounds[1])/2*scale);
        }
    }

    public sealed class DrawingPreviewWindow : Window
    {
        private readonly List<PageData> pages;
        private readonly ListBox catalog=new ListBox {DisplayMemberPath="ListName",Padding=new Thickness(0,4,0,4)};
        private readonly DrawingSurface drawing=new DrawingSurface();
        private readonly TextBlock title=Text("",16,true), detail=Text(""), message=Text("");
        private readonly TextBox query=new TextBox{ToolTip="按型号、楼层、规格或状态筛选"};
        private readonly CheckBox pending=new CheckBox {Content="仅看待核与缺项",Margin=new Thickness(0,6,0,8)};
        private readonly Button generate,goBack,focusBars;
        private PageData previousPlan;
        private Tuple<double,Vector> previousView;
        private static TextBlock Text(string value,double size=13,bool bold=false) => new TextBlock{Text=value,FontSize=size,
            FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
        public DrawingPreviewWindow(List<PageData> sheets,bool canWrite)
        {
            pages=sheets??throw new ArgumentNullException(nameof(sheets));
            Title="结构图纸预览"; Width=1350;Height=830;MinWidth=840;MinHeight=540;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            WorkflowUi.Apply(this);
            var root=new DockPanel {Margin=new Thickness(14),Background=Brushes.White};
            Content=root;
            var bottom=new DockPanel {Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var actions=new WrapPanel();DockPanel.SetDock(actions,Dock.Right);bottom.Children.Add(actions);
            if(pages.Any(p=>p.Bars.Count>0))
                WorkflowUi.Command(actions,"导出配筋表","export",ExportBars);
            WorkflowUi.Command(actions,"导出型号表","export",Export);
            generate=WorkflowUi.Command(actions,"生成本次图纸","sheet",()=>DialogResult=true,true);
            generate.IsEnabled=canWrite && pages.Count>0;
            WorkflowUi.Command(actions,"关闭",null,Close).IsCancel=true;
            message.Margin=new Thickness(0,0,12,0);
            bottom.Children.Add(message);
            var side=new DockPanel{Width=214,Margin=new Thickness(0,0,14,0)};
            DockPanel.SetDock(side,Dock.Left);root.Children.Add(side);
            var tools=new StackPanel();DockPanel.SetDock(tools,Dock.Top);side.Children.Add(tools);
            tools.Children.Add(Text("图目  "+pages.Count+" 项",18,true));
            tools.Children.Add(new TextBlock{Text="查找型号或楼层",Margin=new Thickness(0,10,0,5)});
            tools.Children.Add(query);tools.Children.Add(pending);
            var links=new StackPanel{Margin=new Thickness(0,6,0,0)};
            DockPanel.SetDock(links,Dock.Bottom);side.Children.Add(links);
            goBack=WorkflowUi.Command(links,"返回平面","back",ReturnToPlan);
            focusBars=WorkflowUi.Command(links,"查看配筋表","locate",drawing.ShowBarTable);
            drawing.Navigate=OpenDetail;
            var itemStyle=new Style(typeof(ListBoxItem));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,9,6,9)));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
            catalog.ItemContainerStyle=itemStyle;
            side.Children.Add(catalog);
            var header=new DockPanel{Margin=new Thickness(0,0,0,10)};
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            var zoom=new WrapPanel();DockPanel.SetDock(zoom,Dock.Right);header.Children.Add(zoom);
            WorkflowUi.Command(zoom,"缩小",null,()=>drawing.Zoom(.8));
            WorkflowUi.Command(zoom,"放大",null,()=>drawing.Zoom(1.25));
            WorkflowUi.Command(zoom,"全图","fit",drawing.Fit);
            var titles=new StackPanel();titles.Children.Add(title);detail.Margin=new Thickness(0,6,0,0);titles.Children.Add(detail);
            header.Children.Add(titles);
            root.Children.Add(new Border{BorderBrush=Brushes.LightSteelBlue,BorderThickness=new Thickness(1),Child=drawing});
            query.TextChanged+=(s,e)=>Filter();
            pending.Click+=(s,e)=>Filter();
            catalog.SelectionChanged+=(s,e)=>ShowPage();
            Filter();
        }
        private void Filter()
        {
            string q=query.Text.Trim();
            var results=pages.Where(p=>(pending.IsChecked!=true || p.State.Contains("待") || p.State.Contains("过期"))
                && (p.ListName+" "+p.Floor+" "+p.State+" "+p.Specification).IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0).ToList();
            var previous=catalog.SelectedItem;
            catalog.ItemsSource=results;
            if(results.Count>0)catalog.SelectedItem=results.Contains(previous)?previous:results[0];
            else ShowPage();
        }
        private void SelectPage(PageData page)
        {
            if(!catalog.Items.Contains(page))
            {
                query.Clear();
                pending.IsChecked=false;
                Filter();
            }
            catalog.SelectedItem=page;
            catalog.ScrollIntoView(page);
        }
        private void OpenDetail(string code)
        {
            var plan=catalog.SelectedItem as PageData;
            var match=pages.FirstOrDefault(p=>!p.Plan && p.Code==code);
            if(plan?.Plan!=true || match==null)return;
            var view=drawing.View;
            SelectPage(match);
            previousPlan=plan;
            previousView=view;
            goBack.Content="返回 "+plan.Floor+" 平面";
            goBack.Visibility=Visibility.Visible;
        }
        private void ReturnToPlan()
        {
            if(previousPlan==null)return;
            var view=previousView;
            SelectPage(previousPlan);
            drawing.Restore(view);
        }
        private void ShowPage()
        {
            var current=catalog.SelectedItem as PageData;
            previousPlan=null;previousView=null;
            goBack.Visibility=Visibility.Collapsed;
            focusBars.Visibility=current!=null && current.Items.Any(p=>p.IsBarTable) ? Visibility.Visible : Visibility.Collapsed;
            drawing.Load(current);
            title.Text=current==null ? "没有匹配的图目" : current.ListName+"     1:"+current.PlotScale.ToString("0.##")+"    "+current.State;
            detail.Text=current==null ? "" : current.Specification + (current.Plan ? "    单击编号查看详图" :
                "    本次 "+current.Quantity+" 件  /  全楼 "+current.Total+" 件    "+current.Floor);
            message.Text="本次共 "+pages.Count(p=>p.Plan)+" 层，"+pages.Count(p=>!p.Plan)+" 种详图。筛选仅改变预览列表。";
        }
        private static string Cell(string value)
        {
            string text=value??"";
            string trimmed=text.TrimStart();
            if(trimmed.Length>0 && "=+-@".Contains(trimmed[0]))text="'"+text;
            return "\""+text.Replace("\"","\"\"")+"\"";
        }
        internal static List<string> BarRows(IEnumerable<PageData> source)
        {
            string Number(double v)=>v.ToString("0.##",CultureInfo.InvariantCulture);
            var lines=new List<string>{"型号,涉及楼层,本次数量,全楼总量,编号,面别,方向,钢级,直径(mm),间距(mm),中心距本面(mm),单件排数,单件图示段数,单件图示总长(mm),本次图示总长(mm),状态,长度口径"};
            foreach(var page in source.Where(p=>!p.Plan))
            foreach(var b in page.Bars)
                lines.Add(string.Join(",",new[]{page.Code,page.Floor,page.Quantity.ToString(),page.Total.ToString(),
                    b.Mark,b.Face,b.Direction,b.Grade,Number(b.Diameter),Number(b.Spacing),
                    b.CentreDepth.HasValue?Number(b.CentreDepth.Value):"待补",b.Positions.ToString(),b.Segments.ToString(),
                    Number(b.LineLength),Number(b.LineLength*page.Quantity),page.State,
                    "仅计图示直段中心线，锚固、弯折、搭接及洞边附加筋另计"}.Select(Cell)));
            return lines;
        }
        private void ExportBars()
        {
            var file=new SaveFileDialog {Filter="配筋明细 (*.csv)|*.csv",FileName="单件配筋明细.csv"};
            if(file.ShowDialog(this)!=true)return;
            try
            {
                var lines=BarRows(pages);
                File.WriteAllLines(file.FileName,lines,new UTF8Encoding(true));
                message.Text="已导出 "+(lines.Count-1)+" 组配筋。长度仅计图示直段。";
            }
            catch(Exception error){message.Text=error.Message;}
        }
        private void Export()
        {
            var file=new SaveFileDialog { Filter="型号表 (*.csv)|*.csv",FileName="构件及钢板型号表.csv" };
            if (file.ShowDialog(this)!=true)return;
            try
            {
                var lines=new List<string>{"型号,图名,涉及楼层,规格,本次数量,全楼总量,状态,构件标识"};
                foreach(var p in pages.Where(p=>!p.Plan))
                    lines.Add(string.Join(",",new[]{p.Code,p.Title,p.Floor,p.Specification,p.Quantity.ToString(),p.Total.ToString(),
                        p.State,string.Join(" ",p.TargetIds)}.Select(Cell)));
                File.WriteAllLines(file.FileName,lines,new UTF8Encoding(true));
                message.Text="已导出 "+(lines.Count-1)+" 种详图。";
            }
            catch(Exception error){message.Text=error.Message;}
        }
    }
}
