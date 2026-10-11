using EBAPI.Core;
using GuiDB;
using Newtonsoft.Json;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
namespace Axisnetextr
{
    [CommandType("Complex","01A. 建筑图纸处理")]
    public sealed class Cmd_ArchitecturalDrawingWizard:IExternalCommand
    {
        public Result Execute(ExternalCommandData d)
        {
            d.UI.RunInMainThread(()=>{try{new ArchitecturalDrawingWizard(d).ShowDialog();}catch(Exception e){MessageBox.Show(e.Message,"建筑图纸处理");}});
            return Result.Succeeded;
        }
    }
    internal sealed class DrawingSession
    {
        public DrawingSheet Sheet;
        public List<DbElement> Elements;
        public List<DbLine> Lines;
        public static string Hash(string path)
        {using(var f=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant();}
        public static DrawingSession Read(Document doc,string path)
        {
            var initialHash=Hash(path);
            var before=doc.GetDwgRefData();
            if(before!=null&&before.Any(b=>b!=null&&b.Eles!=null&&b.Eles.Count>0))
                throw new InvalidOperationException("当前工程已有其他 DWG 引用，无法保证只读取所选图纸。请使用无其他 DWG 引用的工程进行验证。");
            bool attached=false;
            try
            {
                doc.AttachDwgRef(path);attached=true;
                var data=doc.GetDwgRefData();
                var elements=data==null?new List<DbElement>():data.Where(b=>b?.Eles!=null).SelectMany(b=>b.Eles).ToList();
                var sheet=new DrawingSheet{Path=path,FileHash=initialHash};
                // Resolve child geometry and layer names while the DWG reference is alive.
                foreach(var e in elements)ReadElement(doc,e,sheet,null,0,0,0);
                if(sheet.Lines.Count==0)throw new InvalidOperationException("图纸未读到可显示线条，请检查 DWG 兼容性。");
                if(initialHash!=Hash(path))throw new InvalidOperationException("图纸在读取期间发生变化，请保存图纸后重试。");
                var lines=sheet.Lines.Select(l=>new DbLine(new DbPt(l.X1,l.Y1),new DbPt(l.X2,l.Y2))).ToList();
                return new DrawingSession{Sheet=sheet,Elements=elements,Lines=lines};
            }
            finally {if(attached)doc.DetachDwgRef(path);}
        }
        private static string LayerName(Document doc,DbElement e,DbLine line,string inherited)
        {
            string name=null;
            if(line!=null&&line.LayerId!=0){try{name=doc.GetLayer(line.LayerId)?.LayerName;}catch{}}
            if(string.IsNullOrWhiteSpace(name)||name=="0"){try{name=e.LayerName;}catch{name=null;}}
            if(string.IsNullOrWhiteSpace(name)||name=="0")name=inherited;
            return string.IsNullOrWhiteSpace(name)?"0":name;
        }
        private static void ReadElement(Document doc,DbElement e,DrawingSheet sheet,string inherited,double dx,double dy,int depth)
        {
            if(e==null)return;
            if(depth>32)throw new InvalidOperationException("图纸块嵌套层级过深，读取已停止。");
            var layer=LayerName(doc,e,null,inherited);
            var block=e as ElementBlock;
            if(block!=null)
            {
                var children=GuiFunction.GFunc.GetElesinBlock(block);
                double x=dx+(block._solid2D==null?0:block._solid2D.minX),y=dy+(block._solid2D==null?0:block._solid2D.minY);
                if(children!=null)foreach(var child in children)ReadElement(doc,child,sheet,layer,x,y,depth+1);
                return;
            }
            if(e.Lines!=null)foreach(var line in e.Lines)
            {
                if(line.PtSt==null||line.PtEnd==null)continue;
                var copy=new DbLine(new DbPt(line.PtSt.X+dx,line.PtSt.Y+dy),new DbPt(line.PtEnd.X+dx,line.PtEnd.Y+dy));
                AddLine(sheet,copy,LayerName(doc,e,line,layer));
            }
            if(e.Texts!=null&&e.Texts.Count>0)
                sheet.Labels.Add(new DrawingLabel{X=(e.EleArea.MinX+e.EleArea.MaxX)/2+dx,Y=(e.EleArea.MinY+e.EleArea.MaxY)/2+dy,Text=string.Join(" ",e.Texts.Select(t=>t.TextStr))});
        }
        private static void AddLine(DrawingSheet s,DbLine l,string layer)
        {if(new[]{l.PtSt.X,l.PtSt.Y,l.PtEnd.X,l.PtEnd.Y}.All(StructuralLayoutWorkflow.Finite))s.Lines.Add(new DrawingStroke{Layer=layer,X1=l.PtSt.X,Y1=l.PtSt.Y,X2=l.PtEnd.X,Y2=l.PtEnd.Y});}
        private static bool Inside(double x,double y,double[] r){return x>=r[0]&&x<=r[2]&&y>=r[1]&&y<=r[3];}
        private static string XY(DbPt a,DbPt b,DrawingSource s)
        {return string.Join(",",new[]{a.X-s.BaseX.Value,a.Y-s.BaseY.Value,b.X-s.BaseX.Value,b.Y-s.BaseY.Value}.Select(n=>n.ToString("R",CultureInfo.InvariantCulture)));}
        public List<ArchitecturalItem> Recognize(DrawingSource s)
        {
            var r=s.Scope;
            var lines=Lines.Where(l=>Inside(l.PtSt.X,l.PtSt.Y,r)&&Inside(l.PtEnd.X,l.PtEnd.Y,r)).ToList();
            if(lines.Count==0)throw new InvalidOperationException("框选范围内没有完整线条，请重新框选完整楼层平面。");
            var elems=Elements.Where(e=>Inside(e.EleArea.MinX,e.EleArea.MinY,r)&&Inside(e.EleArea.MaxX,e.EleArea.MaxY,r)).ToList();
            s.SelectionIds=string.Join(";",elems.Select(e=>e.UniqueId).OrderBy(x=>x));
            var tagged=Sheet.Lines.Where(l=>Inside(l.X1,l.Y1,r)&&Inside(l.X2,l.Y2,r)).ToList();
            var axisNames=tagged.Select(l=>l.Layer).Where(DrawingPrecision.AxisLayer).Distinct().ToList();
            var wallNames=tagged.Select(l=>l.Layer).Where(DrawingPrecision.WallLayer).Distinct().ToList();
            if(s.AxisLayer==s.WallLayer||s.AxisLayer=="0"||s.WallLayer=="0")
            {
                if(axisNames.Count==1&&wallNames.Count==1){s.AxisLayer=axisNames[0];s.WallLayer=wallNames[0];}
            }
            if(string.IsNullOrWhiteSpace(s.AxisLayer))
            {
                var names=tagged.Select(l=>l.Layer).Where(DrawingPrecision.AxisLayer).Distinct().ToList();
                if(names.Count!=1)throw new InvalidOperationException("轴线来源不明确。请展开“识别来源”，在原图上点选一条轴线进行校准。");
                s.AxisLayer=names[0];
            }
            if(string.IsNullOrWhiteSpace(s.WallLayer))
            {
                var names=tagged.Select(l=>l.Layer).Where(DrawingPrecision.WallLayer).Distinct().ToList();
                if(names.Count!=1)throw new InvalidOperationException("墙边来源不明确。请展开“识别来源”，在原图上点选一条墙边进行校准。");
                s.WallLayer=names[0];
            }
            if(s.AxisLayer==s.WallLayer||s.AxisLayer=="0"||s.WallLayer=="0")
                throw new InvalidOperationException("当前读取结果仍未区分轴网与墙边图层。请保存进度供排查；不能据此判定原图缺少图层。");
            var revision=ArchitecturalWorkflow.SourceRevision(s);
            double minx,maxx,miny,maxy;DwgAutoClassifier.ComputeExtent(lines,out minx,out maxx,out miny,out maxy);
            var axisTraces=DrawingPrecision.Axes(tagged.Where(l=>string.Equals(l.Layer,s.AxisLayer,StringComparison.OrdinalIgnoreCase)));
            var wallTraces=DrawingPrecision.Walls(tagged.Where(l=>string.Equals(l.Layer,s.WallLayer,StringComparison.OrdinalIgnoreCase)));
            if(axisTraces.Count==0||wallTraces.Count==0)throw new InvalidOperationException("当前来源未得到可靠轴线或双边墙段，请核对图层和范围；本版不再将剩余长线自动当作墙。");
            Func<DrawingStroke,DbLine> native=l=>new DbLine(new DbPt(l.X1,l.Y1),new DbPt(l.X2,l.Y2));
            var axes=axisTraces.Select(native).ToList();
            var walls=wallTraces.Select(t=>native(t.Line)).ToList();
            var result=new List<ArchitecturalItem>();int index=1;
            foreach(var a in axes)result.Add(new ArchitecturalItem{SourceId=s.Id,SourceRevision=revision,Kind="轴网",Coordinates=XY(a.PtSt,a.PtEnd,s),Label="轴线 "+index++,Evidence="来源图层："+s.AxisLayer+"；仅合并重合轴线，轴号与尺寸待核"});
            var map=new Dictionary<DbLine,string>();index=1;
            foreach(var w in walls)
            {
                var x=new ArchitecturalItem{SourceId=s.Id,SourceRevision=revision,Kind=wallTraces[walls.IndexOf(w)].NeedsReview?"待核墙线":"墙体",Coordinates=XY(w.PtSt,w.PtEnd,s),Label=(wallTraces[walls.IndexOf(w)].NeedsReview?"待核墙线 ":"墙 ")+index++,Thickness=wallTraces[walls.IndexOf(w)].Thickness,Evidence="来源图层："+s.WallLayer+"；双边线重合区段中心线，不拉动端点、不跨开口拼接；厚度为几何推测。"+wallTraces[walls.IndexOf(w)].Issue};
                map[w]=x.Id;result.Add(x);
            }
            var topology=ArchitecturalTopology.Reconstruct(s,result.Where(x=>x.Kind=="墙体"||x.Kind=="待核墙线"),Sheet.Labels.Where(l=>Inside(l.X,l.Y,r)),Sheet.Lines.Where(l=>Inside(l.X1,l.Y1,r)&&Inside(l.X2,l.Y2,r)&&(string.IsNullOrEmpty(s.WallLayer)?DrawingPrecision.WallLayer(l.Layer):l.Layer==s.WallLayer)));
            result.RemoveAll(x=>x.Kind=="墙体"||x.Kind=="待核墙线");result.AddRange(topology);
            if(result.Count==0)throw new InvalidOperationException("没有识别到轴线或墙，请检查框选范围。");
            return result;
        }
    }
    public sealed class ArchitecturalDrawingWizard:Window
    {
        private readonly ExternalCommandData data;
        private ArchitecturalProject project;
        private readonly Dictionary<string,DrawingSession> sessions=new Dictionary<string,DrawingSession>(StringComparer.OrdinalIgnoreCase);
        private DrawingSheet sheet;private DrawingSource active;
        private ArchitecturalItem selected,parentTarget;
        private int step;private string mode="inspect",drawKind;
        private double[] scope;private Point? basePoint,dragStart;private Point dragLast;private bool panning;
        private double scale=1,offsetX,offsetY;
        private readonly List<Point> polygon=new List<Point>();
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true,Focusable=true};
        private readonly StackPanel right=new StackPanel{Margin=new Thickness(16)},steps=new StackPanel();
        private readonly ListBox floors=new ListBox{BorderThickness=new Thickness(0),DisplayMemberPath="FloorName",Margin=new Thickness(0,8,0,0)};
        private readonly TextBlock title=new TextBlock{FontSize=24,FontWeight=FontWeights.SemiBold};
        private readonly TextBlock instruction=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,0),Foreground=Brushes.DimGray};
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,6,12,6)};
        private readonly TextBlock fileLabel=new TextBlock{Text="尚未打开图纸",TextTrimming=TextTrimming.CharacterEllipsis,Width=330,VerticalAlignment=VerticalAlignment.Center};
        private readonly Button primary=new Button{Padding=new Thickness(24,10,24,10),Background=new SolidColorBrush(Color.FromRgb(38,93,185)),Foreground=Brushes.White,BorderThickness=new Thickness(0)};
        private readonly Button back=new Button{Content="上一步",Padding=new Thickness(18,10,18,10),Margin=new Thickness(0,0,10,0)};
        private TextBox floorName,label,height,sill,thickness,evidence;
        private TextBlock scopeStatus;
        private CheckBox unit,excluded;private ComboBox itemKind;private bool loading;
        private readonly CheckBox captureIntersections=new CheckBox{Content="交点",IsChecked=true,Margin=new Thickness(7)};
        private readonly CheckBox captureEndpoints=new CheckBox{Content="端点",IsChecked=true,Margin=new Thickness(7)};
        private readonly CheckBox requireCapture=new CheckBox{Content="必须捕捉",IsChecked=true,Margin=new Thickness(7)};
        private readonly CheckBox allBackground=new CheckBox{Content="全部底图线",IsChecked=false,Margin=new Thickness(7)};
        private readonly CheckBox showText=new CheckBox{Content="显示文字参考",IsChecked=false,Margin=new Thickness(7)};
        private readonly Canvas interaction=new Canvas{IsHitTestVisible=false};
        private List<DrawingStroke> snapLines=new List<DrawingStroke>();
        private TextBlock layerStatus;
        private PrecisionPoint hoverSnap;
        private Point? cursor;
        private string axisLayerOverride,wallLayerOverride;

        public ArchitecturalDrawingWizard(ExternalCommandData d,ArchitecturalProject sample=null,int previewStep=0)
        {
            data=d;project=sample??ArchitecturalWorkflowHost.Current(d.Document);project.Drawings=project.Drawings??new List<DrawingSheet>();
            Title="建筑图纸处理";Width=1380;Height=880;MinWidth=1120;MinHeight=720;
            Background=Brushes.White;FontFamily=new FontFamily("Microsoft YaHei");FontSize=14;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            if(Application.Current!=null)Owner=Application.Current.MainWindow;
            var root=new DockPanel{Background=Brushes.White};
            root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty,FontFamily);
            root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty,14.0);Content=root;
            var heading=new StackPanel{Margin=new Thickness(20,14,20,12)};DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);heading.Children.Add(title);heading.Children.Add(instruction);
            var toolbar=new WrapPanel{Margin=new Thickness(16,0,16,8)};DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
            ActionButton(toolbar,"打开 DWG",OpenDrawing);ActionButton(toolbar,"打开进度",Load);ActionButton(toolbar,"保存进度",Save);ActionButton(toolbar,"显示整图",()=>Fit(false));ActionButton(toolbar,"定位本层",()=>Fit(true));toolbar.Children.Add(fileLabel);
            var captureBar=new WrapPanel{Margin=new Thickness(16,0,16,8)};DockPanel.SetDock(captureBar,Dock.Top);root.Children.Add(captureBar);
            captureBar.Children.Add(new TextBlock{Text="绘图捕捉：",VerticalAlignment=VerticalAlignment.Center});
            foreach(var box in new[]{captureIntersections,captureEndpoints,requireCapture,allBackground,showText})
            {captureBar.Children.Add(box);box.Checked+=(a,b)=>Draw();box.Unchecked+=(a,b)=>Draw();}
            var footer=new DockPanel{Margin=new Thickness(16,8,16,12)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var nav=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(nav,Dock.Right);footer.Children.Add(nav);nav.Children.Add(back);nav.Children.Add(primary);footer.Children.Add(status);
            primary.Click+=(s,e)=>Run(Next);back.Click+=(s,e)=>Run(()=>ShowStep(Math.Max(0,step-1)));
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(180)});body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(290)});root.Children.Add(body);
            var sidebar=new DockPanel{Background=new SolidColorBrush(Color.FromRgb(245,247,251)),Margin=new Thickness(8,0,8,0)};
            var sidehead=new StackPanel{Margin=new Thickness(12)};DockPanel.SetDock(sidehead,Dock.Top);sidebar.Children.Add(sidehead);sidehead.Children.Add(steps);
            sidehead.Children.Add(new TextBlock{Text="已建立楼层",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,30,0,0)});sidebar.Children.Add(floors);body.Children.Add(sidebar);
            var frame=new Border{Child=canvas,BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1)};Grid.SetColumn(frame,1);body.Children.Add(frame);
            var scroll=new ScrollViewer{Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=new SolidColorBrush(Color.FromRgb(248,250,253))};Grid.SetColumn(scroll,2);body.Children.Add(scroll);
            floors.SelectionChanged+=(s,e)=>{if(!loading)Run(()=>SelectFloor(floors.SelectedItem as DrawingSource));};
            canvas.SizeChanged+=(s,e)=>Fit(active!=null);
            canvas.MouseLeave+=(s,e)=>{cursor=null;hoverSnap=null;PaintCapture();};
            canvas.MouseLeftButtonDown+=Down;canvas.MouseMove+=Move;canvas.MouseLeftButtonUp+=Up;
            canvas.MouseWheel+=(s,e)=>{var screen=e.GetPosition(canvas);var world=World(screen);scale=Math.Max(0.000001,Math.Min(1000,scale*(e.Delta>0?1.2:1/1.2)));offsetX=screen.X-world.X*scale;offsetY=screen.Y+world.Y*scale;Draw();e.Handled=true;};
            canvas.MouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){panning=true;dragLast=e.GetPosition(canvas);canvas.CaptureMouse();}};
            canvas.MouseUp+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){panning=false;canvas.ReleaseMouseCapture();}};
            KeyDown+=(s,e)=>{if(e.Key==Key.Escape){mode="inspect";dragStart=null;polygon.Clear();canvas.ReleaseMouseCapture();Draw();status.Text="已取消当前图上操作。";}};
            Closing+=(s,e)=>{try{StoreEditor();StoreDraft();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);}catch(Exception ex){e.Cancel=true;MessageBox.Show(ex.Message,"请完成当前编辑");}};
            sheet=project.Drawings.FirstOrDefault();active=project.Sources.FirstOrDefault(s=>s.DrawingRole=="平面");
            if(active!=null){axisLayerOverride=active.AxisLayer;wallLayerOverride=active.WallLayer;sheet=project.Drawings.FirstOrDefault(x=>Same(x.Path,active.Path));scope=active.Scope;basePoint=active.BaseX.HasValue&&active.BaseY.HasValue?(Point?)new Point(active.BaseX.Value,active.BaseY.Value):null;}
            RefreshFloors();ShowStep(sample!=null?previewStep:active==null?0:2);if(sample==null)RestoreDraft();
        }
        private static bool Same(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        private void Run(Action action){try{StoreEditor();StoreDraft();action();Draw();}catch(Exception ex){status.Text=ex.Message;MessageBox.Show(ex.Message,"建筑图纸处理");}}
        private void ActionButton(Panel parent,string text,Action action)
        {var b=new Button{Content=text,Padding=new Thickness(9,7,9,7),Margin=new Thickness(3)};b.Click+=(s,e)=>Run(action);parent.Children.Add(b);}
        private void Note(string text){right.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,12),Foreground=Brushes.DimGray});}
        private TextBox Field(string caption,string text)
        {right.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,8,0,4)});var box=new TextBox{Text=text??"",Padding=new Thickness(7),MinHeight=32};right.Children.Add(box);return box;}
        private void ShowStep(int value)
        {
            step=value;mode="inspect";polygon.Clear();dragStart=null;selected=null;
            right.Children.Clear();label=height=sill=thickness=evidence=null;itemKind=null;excluded=null;unit=null;floorName=null;scopeStatus=null;
            steps.Children.Clear();string[] names={"打开图纸","划分楼层","识别与核对"};
            for(int i=0;i<3;i++)steps.Children.Add(new TextBlock{Text=(i+1)+"  "+names[i],FontWeight=i==step?FontWeights.Bold:FontWeights.Normal,Foreground=i==step?new SolidColorBrush(Color.FromRgb(38,93,185)):Brushes.DimGray,Margin=new Thickness(0,12,0,12)});
            title.Text="建筑图纸处理 · "+names[step];back.IsEnabled=step>0;
            fileLabel.Text=sheet==null?"尚未打开图纸":System.IO.Path.GetFileName(sheet.Path);fileLabel.ToolTip=sheet?.Path;
            if(step==0)
            {
                instruction.Text="选择原始 DWG。后续楼层共用这张图纸，不需要再次选择文件。";
                Note(sheet==null?"点击“打开 DWG”显示图纸。已有记录可用“打开进度”继续。":"图纸已打开。确认单位后，进入楼层框选。");
                unit=new CheckBox{Content="已核对：图纸单位为毫米",IsChecked=sheet?.MillimetresConfirmed==true,Margin=new Thickness(0,10,0,12)};right.Children.Add(unit);
                Note("底图显示可读取的线条与文字位置参考；复杂块和专用对象须与 CAD 原图核对。");
                primary.Content=sheet==null?"打开图纸":"下一步：划分楼层";
            }
            else if(step==1)
            {
                instruction.Text="给楼层命名，在图上框选完整平面，再点选共同轴网交点作为基点。滚轮缩放，中键平移。";
                floorName=Field("楼层名称",active?.FloorName??"");Note("例如：首层、二层。不同楼层应点选同一个轴网交点，本例使用 A/1。");
                ActionButton(right,"① 在图上框选楼层",()=>{EnsureSheet();mode="scope";status.Text="拖出矩形，包含本层轴网、墙和门窗，避开其他楼层及详图。";});
                ActionButton(right,"② 点选共同轴网基点",()=>{if(scope==null||scope.Length!=4)throw new InvalidOperationException("请先框选楼层。");mode="base";status.Text="点击共同轴网交点，靠近端点或交点时自动吸附。";});
                scopeStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,6)};right.Children.Add(scopeStatus);primary.Content="识别本层";
                layerStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};right.Children.Add(layerStatus);
                var calibration=new StackPanel();
                ActionButton(calibration,"点选一条轴线校准",()=>{mode="axisLayer";status.Text="点击底图中一条轴线，作为轴线来源。";});
                ActionButton(calibration,"点选一条墙边校准",()=>{mode="wallLayer";status.Text="点击底图中一条墙边，作为墙边来源。";});
                calibration.Children.Add(new TextBlock{Text="默认使用明确的建筑轴网、墙体图层；不明确时才需要点选。",TextWrapping=TextWrapping.Wrap});
                right.Children.Add(new Expander{Header="识别来源（需要时校准）",Content=calibration,Margin=new Thickness(0,15,0,0)});
            }
            else {instruction.Text="灰色为底图，蓝色为识别墙体，青色为墙上的门窗洞口，橙色为识别疑点。对照底图后整层核对；点击疑点可修改。";BuildReviewTools();primary.Content="确认建筑信息并进入结构布置";}
            Draw();
        }
        private void UpdateLayerStatus()
        {
            if(layerStatus==null||sheet==null)return;
            var names=sheet.Lines.Select(l=>l.Layer).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            var axes=names.Where(DrawingPrecision.AxisLayer).ToList();var walls=names.Where(DrawingPrecision.WallLayer).ToList();
            layerStatus.Text="已读图层："+names.Count+" 个\n轴线来源："+(axisLayerOverride??(axes.Count==1?axes[0]:"待校准"))+"\n墙边来源："+(wallLayerOverride??(walls.Count==1?walls[0]:"待校准"));
        }
        private void EnsureSheet(){if(sheet==null)throw new InvalidOperationException("请先打开 DWG。");}
        private void Next()
        {
            if(new[]{"polygon","editpolygon","line","editline"}.Contains(mode)){FinishDrawing();return;}
            if(step==0)
            {
                if(sheet==null){OpenDrawing();return;}
                if(unit?.IsChecked!=true)throw new InvalidOperationException("请先核定图纸单位。本轮识别仅支持毫米图纸。");
                sheet.MillimetresConfirmed=true;ShowStep(1);return;
            }
            if(step==1){Recognize();return;}
            if(selected!=null){ConfirmSelected();return;}
            if(active!=null&&project.Items.Any(x=>x.SourceId==active.Id&&!x.Reviewed)){ReviewWholeFloor();return;}
            if(active!=null&&!active.InventoryReviewed){CompleteInventory();Draw();return;}
            var pending=project.Sources.FirstOrDefault(s=>s.DrawingRole=="平面"&&(!s.InventoryReviewed||project.Items.Any(x=>x.SourceId==s.Id&&!x.Reviewed)));
            if(pending!=null){SelectFloor(pending);NextIssue();return;}
            VerifyFiles();
            try{ArchitecturalWorkflow.ConfirmArchitecture(project);}catch(InvalidOperationException e){throw new InvalidOperationException(Friendly(e.Message));}
            status.Text="建筑信息已确认。";
            if(data!=null){ArchitecturalWorkflowHost.Set(data.Document,project);Close();ArchitecturalWorkflowHost.Open(data,2);}
        }
        private void OpenDrawing()
        {
            var d=new OpenFileDialog{Filter="建筑图纸 (*.dwg)|*.dwg"};if(d.ShowDialog()!=true)return;
            if(data==null)throw new InvalidOperationException("离线界面预览不连接 DWG 宿主。");
            DrawingSession session;
            if(!sessions.TryGetValue(d.FileName,out session)){session=DrawingSession.Read(data.Document,d.FileName);sessions[d.FileName]=session;}
            if(DrawingSession.Hash(d.FileName)!=session.Sheet.FileHash)throw new InvalidOperationException("图纸已变化，请另存为新文件后登记。");
            var old=project.Drawings.FirstOrDefault(x=>Same(x.Path,d.FileName));
            if(old!=null&&old.FileHash!=session.Sheet.FileHash)throw new InvalidOperationException("图纸已变化，请另存为新文件后登记，避免混用旧结果。");
            sheet=old??session.Sheet;if(old==null)project.Drawings.Add(sheet);
            active=null;scope=null;basePoint=null;RefreshFloors();ShowStep(0);Fit(false);status.Text="图纸已打开；确认单位后开始划分楼层。";
        }
        private void Recognize()
        {
            EnsureSheet();if(!sheet.MillimetresConfirmed)throw new InvalidOperationException("请返回上一步确认单位。");
            string name=floorName?.Text.Trim();
            if(string.IsNullOrWhiteSpace(name)||scope?.Length!=4||!basePoint.HasValue)throw new InvalidOperationException("请填写楼层名称，并完成范围框选和基点点选。");
            if(basePoint.Value.X<scope[0]||basePoint.Value.X>scope[2]||basePoint.Value.Y<scope[1]||basePoint.Value.Y>scope[3])throw new InvalidOperationException("基点应位于本层框选范围内。");
            if(project.Sources.Any(s=>s!=active&&s.FloorName==name&&s.DrawingRole=="平面"))throw new InvalidOperationException("已有同名楼层，请选择该楼层继续核对，或使用不同名称。");
            if(active!=null&&project.Items.Any(x=>x.SourceId==active.Id)&&MessageBox.Show("重新识别将替换本层已识别和手动补充的内容。是否继续？","重新识别本层",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            if(data==null)throw new InvalidOperationException("离线预览不能执行 DWG 识别。");
            if(DrawingSession.Hash(sheet.Path)!=sheet.FileHash)throw new InvalidOperationException("原图已变化，请使用新文件重新建立来源。");
            DrawingSession session;if(!sessions.TryGetValue(sheet.Path,out session)){session=DrawingSession.Read(data.Document,sheet.Path);sessions[sheet.Path]=session;}
            var source=new DrawingSource{Id=active?.Id??Guid.NewGuid().ToString(),Path=sheet.Path,FileHash=sheet.FileHash,FloorName=name,MillimetresPerUnit=1,AxisLayer=axisLayerOverride,WallLayer=wallLayerOverride,Scope=scope.ToArray(),BaseX=basePoint.Value.X,BaseY=basePoint.Value.Y,Bottom=active?.Bottom,Top=active?.Top,MappingReviewed=true,Evidence="用户在原图中命名楼层、框选范围并点选共同基点；单位已核对为毫米。"};
            sheet.Lines=session.Sheet.Lines;sheet.Labels=session.Sheet.Labels;
            var found=session.Recognize(source);axisLayerOverride=source.AxisLayer;wallLayerOverride=source.WallLayer;
            if(active!=null){project.Sources.Remove(active);project.Items.RemoveAll(x=>x.SourceId==source.Id);}
            project.Sources.Add(source);project.Items.AddRange(found);active=source;project.WizardDraft=null;Invalidate();RefreshFloors();ShowStep(2);Fit(true);NextIssue();
        }
        private void SelectFloor(DrawingSource source)
        {
            if(source==null)return;axisLayerOverride=source.AxisLayer;wallLayerOverride=source.WallLayer;active=source;sheet=project.Drawings.FirstOrDefault(s=>Same(s.Path,source.Path));scope=source.Scope;
            basePoint=source.BaseX.HasValue&&source.BaseY.HasValue?(Point?)new Point(source.BaseX.Value,source.BaseY.Value):null;
            ShowStep(2);Fit(true);if(sheet==null)status.Text="旧记录尚未保存底图线稿，可打开对应 DWG 后重新选中该楼层。建筑记录保留。";
        }
        private void RefreshFloors(){loading=true;floors.ItemsSource=null;floors.ItemsSource=project.Sources.Where(s=>s.DrawingRole=="平面").ToList();floors.SelectedItem=active;loading=false;}
        private void BuildReviewTools()
        {
            right.Children.Clear();
            QuickDrawingTools();
            Note(active==null?"请选择左侧楼层。":active.FloorName+"：识别疑点 "+project.Items.Count(x=>x.SourceId==active.Id&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)&&ArchitecturalTopology.NeedsAttention(x))+" 处；正常对象无需逐个确认");
            ActionButton(right,"定位下一处识别疑点",NextIssue);
            ActionButton(right,"整层看图核对完成",ReviewWholeFloor);
            ActionButton(right,"补齐本层墙体交接",RepairFloorJunctions);
            ActionButton(right,"补查本层门洞",()=>{if(active==null)return;StoreEditor();int count=ArchitecturalTopology.RecoverOpenings(active,project.Items,project.Drawings.FirstOrDefault(d=>d.Path==active.Path));if(count>0){active.InventoryReviewed=false;Invalidate();}SelectItem(null);Fit(true);status.Text="已补入 "+count+" 处门洞；已有尺寸和排除设置保留。未补入时请核对原图与所属墙，必要时按原范围重新识别。";});
            ActionButton(right,"按门窗编号统一尺寸",OpeningDimensions);
            ActionButton(right,"添加下一楼层",()=>{active=null;scope=null;basePoint=null;RefreshFloors();ShowStep(1);Fit(false);});
            ActionButton(right,"重新框选当前楼层",()=>ShowStep(1));
            ActionButton(right,"按原范围重新识别本层",()=>{if(active==null)return;ShowStep(1);Recognize();});
            var add=new ComboBox{ItemsSource=new[]{"墙体","门窗洞口","楼板区域","楼板洞口","空间","楼梯","屋面区域","平台区域","辅助区域"},SelectedIndex=2,Margin=new Thickness(0,8,0,4)};right.Children.Add(add);
            ActionButton(right,"在图上补画所选要素",()=>{if(active==null||!active.BaseX.HasValue||!active.BaseY.HasValue)throw new InvalidOperationException("请先选择已确定基点的楼层。");drawKind=(string)add.SelectedItem;polygon.Clear();mode=drawKind=="墙体"||drawKind=="门窗洞口"?"line":"polygon";status.Text=mode=="line"?"在图上点选两个端点。":"依次点选边界顶点，完成后点击“结束绘制”。";});
            
            ActionButton(right,"完成本层遗漏检查",CompleteInventory);
            Note("检查无编号开口、板区及洞口、空间用途、楼梯、屋面与平台；不适用项也需说明。");
        }
        private void RepairFloorJunctions()
        {
            if(active==null)return;StoreEditor();
            int count=ArchitecturalTopology.RepairJunctions(project.Items.Where(x=>x.SourceId==active.Id));
            if(count>0){active.InventoryReviewed=false;Invalidate();}
            // Clear editors before selecting again, so stale coordinates/review flags cannot overwrite repaired records.
            selected=null;label=height=sill=thickness=evidence=null;SelectItem(null);Fit(true);
            status.Text=count>0?"已补齐 "+count+" 面墙的 L/T/十字交接。门窗与手动补充内容保留，请对照图纸整层核对。":"未发现符合墙厚及相交关系的可补齐端点；未强行填补真实空隙。";
        }
        private void OpeningDimensions()
        {
            if(active==null)return;var groups=project.Items.Where(x=>x.SourceId==active.Id&&!x.Excluded&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)&&x.Kind=="门窗洞口").GroupBy(x=>x.Label??"未编号").ToList();
            var panel=new StackPanel{Margin=new Thickness(20)};var dialog=new Window{Title="本层门窗尺寸 · 按编号填写一次",Owner=this,Width=590,Height=640,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},WindowStartupLocation=WindowStartupLocation.CenterOwner};
            panel.Children.Add(new TextBlock{Text="门洞宽度取平面实测值，洞底固定为本层底标高，只需填洞高。窗洞填写洞高及窗台高度；同编号统一应用，留空保持原值。",TextWrapping=TextWrapping.Wrap});
            var rows=new List<Tuple<List<ArchitecturalItem>,TextBox,TextBox>>();
            foreach(var group in groups)
            {
                panel.Children.Add(new TextBlock{Text=group.Key+" · "+group.Count()+" 处",FontWeight=FontWeights.Bold,Margin=new Thickness(0,12,0,4)});
                var row=new StackPanel{Orientation=Orientation.Horizontal};panel.Children.Add(row);
                bool door=group.All(ArchitecturalTopology.IsDoor);
                if(door){var widths=group.Select(x=>ArchitecturalWorkflow.Points(x.Coordinates)).Select(g=>Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2)).ToString("0.##")).Distinct();panel.Children.Add(new TextBlock{Text="门洞宽度："+string.Join("、",widths)+" mm（平面实测）；洞底 0 mm"});}
                row.Children.Add(new TextBlock{Text="洞高 mm",VerticalAlignment=VerticalAlignment.Center});var h=new TextBox{Width=100,Margin=new Thickness(8,0,16,0),Text=group.Select(x=>x.Height).Distinct().Count()==1?group.First().Height?.ToString(CultureInfo.InvariantCulture):""};row.Children.Add(h);
                var s=new TextBox{Width=100,Margin=new Thickness(8,0,0,0),Text=door?"0":group.Select(x=>x.Sill).Distinct().Count()==1?group.First().Sill?.ToString(CultureInfo.InvariantCulture):""};if(!door){row.Children.Add(new TextBlock{Text="窗台高度 mm",VerticalAlignment=VerticalAlignment.Center});row.Children.Add(s);}rows.Add(Tuple.Create(group.ToList(),h,s));
            }
            var save=new Button{Content="应用本层同编号门窗",Margin=new Thickness(0,20,0,0),Padding=new Thickness(12)};panel.Children.Add(save);
            save.Click+=(sender,args)=>{try
            {
                Func<TextBox,double?> parse=t=>{if(string.IsNullOrWhiteSpace(t.Text))return null;double n;if(!double.TryParse(t.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!StructuralLayoutWorkflow.Finite(n))throw new InvalidOperationException("请输入有效毫米数值。");return n;};
                var values=rows.Select(r=>new{Items=r.Item1,H=parse(r.Item2),S=parse(r.Item3)}).ToList();if(values.Any(v=>v.H<=0||v.S<0))throw new InvalidOperationException("洞高须大于零，洞底高度不能为负。");
                foreach(var value in values)foreach(var item in value.Items){if(value.H.HasValue)item.Height=value.H;if(value.S.HasValue)item.Sill=value.S;if(value.H.HasValue||value.S.HasValue)item.Reviewed=false;}
                Invalidate();dialog.Close();SelectItem(null);status.Text="同编号门窗尺寸已统一应用，请对照底图完成整层核对。";
            }catch(Exception ex){MessageBox.Show(dialog,ex.Message,"门窗尺寸");}};
            dialog.ShowDialog();
        }
        private void NextIssue()
        {
            if(active==null)return;
            var list=project.Items.Where(x=>x.SourceId==active.Id&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)&&ArchitecturalTopology.NeedsAttention(x)).ToList();
            int n=selected==null?-1:list.IndexOf(selected);
            SelectItem(list.Count==0?null:list[(n+1)%list.Count]);
            if(selected!=null)FocusItem(selected);else status.Text="本层没有未处理的识别疑点。请对照底图检查遗漏，再整层核对。";
        }
        private void ReviewWholeFloor()
        {
            if(active==null)return;StoreEditor();
            var issues=ArchitecturalTopology.ReviewFloor(project,active);
            if(issues.Count>0){NextIssue();status.Text="本层有 "+issues.Count+" 项待处理："+string.Join("；",issues.Take(3));return;}
            SelectItem(null);status.Text="本层已整体核对。墙与洞口关系随项目保存。";Draw();
        }
        private void SelectItem(ArchitecturalItem x)
        {
            StoreEditor();mode="inspect";polygon.Clear();hoverSnap=null;selected=x;label=height=sill=thickness=evidence=null;itemKind=null;excluded=null;
            if(x==null){BuildReviewTools();Draw();return;}
            right.Children.Clear();
            QuickDrawingTools();
            ActionButton(right,"返回本层工具",()=>SelectItem(null));
            Note((active?.FloorName??"")+" · "+(x.Label??x.Kind));

            right.Children.Add(new Separator{Margin=new Thickness(0,12,0,8)});
            right.Children.Add(new TextBlock{Text="当前对象",FontSize=17,FontWeight=FontWeights.SemiBold});
            itemKind=new ComboBox{ItemsSource=ArchitecturalWorkflow.Kinds,SelectedItem=x.Kind,Margin=new Thickness(0,8,0,0)};right.Children.Add(itemKind);
            label=Field("名称 / 用途",x.Label);
            if(new[]{"墙体","待核墙线","楼板区域","屋面区域","平台区域"}.Contains(x.Kind))thickness=Field("厚度（mm，未知可留空）",N(x.Thickness));
            if(x.Kind=="墙体"||x.Kind=="门窗洞口")height=Field("高度（mm，未知可留空）",N(x.Height));
            if(x.Kind=="门窗洞口"&&!ArchitecturalTopology.IsDoor(x))sill=Field("窗台高度（mm，未知可留空）",N(x.Sill));
            if(ArchitecturalTopology.IsDoor(x))Note("门洞：宽度取下方平面实测长度，洞底为本层底标高，只需填写洞高。");
            try{var g=ArchitecturalWorkflow.Points(x.Coordinates);if(g.Length==4)Note("平面长度："+Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2)).ToString("0.##")+" mm");}catch{}

            if(x.Kind=="门窗洞口")
            {
                var parent=project.Items.FirstOrDefault(w=>w.Id==x.ParentId);Note("所属墙："+(parent?.Label??"待指定"));
                ActionButton(right,"在图上点选所属墙",()=>{parentTarget=selected;mode="parent";status.Text="点击本层对应的墙线。";});
            }
            ActionButton(right,"在图上重画几何",()=>{drawKind=selected.Kind;polygon.Clear();mode=drawKind=="墙体"||drawKind=="待核墙线"||drawKind=="轴网"||drawKind=="门窗洞口"?"editline":"editpolygon";status.Text="重新点选端点或顶点；多边形完成后点击“结束绘制”。";});
            
            evidence=Field("核对依据 / 修改说明",x.Evidence);evidence.TextWrapping=TextWrapping.Wrap;evidence.AcceptsReturn=true;evidence.Height=75;
            excluded=new CheckBox{Content="排除该对象",IsChecked=x.Excluded,Margin=new Thickness(0,10,0,6)};right.Children.Add(excluded);
            Draw();
        }
        private void ConfirmSelected()
        {
            if(string.IsNullOrWhiteSpace(selected.Evidence))throw new InvalidOperationException("请填写核对依据。");
            var errors=ArchitecturalWorkflow.Validate(project).Where(e=>e.StartsWith(selected.Id+"：")&&!e.Contains("待核对")).ToList();
            if(errors.Count>0)throw new InvalidOperationException(Friendly(string.Join("\n",errors)));
            selected.RecognitionIssue=null;selected.Reviewed=true;Invalidate();NextIssue();
        }
        private string Friendly(string text)
        {
            foreach(var x in project.Items)text=text.Replace(x.Id,(x.Label??x.Kind));
            return text;
        }
        private static string N(double? n){return n.HasValue?n.Value.ToString("R",CultureInfo.InvariantCulture):"";}
        private static double? Parse(TextBox t)
        {if(string.IsNullOrWhiteSpace(t?.Text))return null;double n;if(!double.TryParse(t.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!StructuralLayoutWorkflow.Finite(n))throw new InvalidOperationException("尺寸请输入数值；尚未核定时留空。");return n;}
        private void StoreEditor()
        {
            if(selected==null||label==null)return;
            var h=height==null?selected.Height:Parse(height);var si=ArchitecturalTopology.IsDoor(selected)?0:sill==null?selected.Sill:Parse(sill);var th=thickness==null?selected.Thickness:Parse(thickness);
            if(h<=0||si<0||th<=0)throw new InvalidOperationException("厚度、高度须为正数；窗台高度不能为负。");
            string kind=(string)itemKind.SelectedItem;
            bool changed=selected.Label!=label.Text||selected.Kind!=kind||selected.Height!=h||selected.Sill!=si||selected.Thickness!=th||selected.Evidence!=evidence.Text||selected.Excluded!=(excluded.IsChecked==true);
            if(!changed)return;
            if(ArchitecturalTopology.IsDoor(selected))selected.OpeningType="Door";selected.Label=label.Text;selected.Kind=kind;selected.Height=h;selected.Sill=si;selected.Thickness=th;selected.Evidence=evidence.Text;selected.Excluded=excluded.IsChecked==true;selected.Reviewed=false;Invalidate();
        }
        private void Invalidate(){project.ArchitectureStamp=null;project.ArrangementStamp=null;}
        private void CompleteInventory()
        {
            if(active==null)return;
            var box=new Window{Title="本层遗漏检查",Width=460,Height=330,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            var panel=new StackPanel{Margin=new Thickness(20)};box.Content=panel;
            panel.Children.Add(new TextBlock{Text="请记录补齐的遗漏和不适用项，例如本层是否有楼梯洞口、屋面或平台。",TextWrapping=TextWrapping.Wrap});
            var text=new TextBox{AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,Height=150,Margin=new Thickness(0,14,0,10)};panel.Children.Add(text);
            var button=new Button{Content="记录并完成本层检查",Padding=new Thickness(10)};panel.Children.Add(button);
            button.Click+=(s,e)=>{if(string.IsNullOrWhiteSpace(text.Text))return;active.Evidence+="\n遗漏检查："+text.Text;active.InventoryReviewed=true;Invalidate();box.Close();status.Text="已记录本层遗漏检查。";};box.ShowDialog();
        }
        private void QuickDrawingTools()
        {
            ActionButton(right,"手动补门洞（点两端）",()=>BeginAdd("门窗洞口"));
            ActionButton(right,"新增一块楼板区域",()=>BeginAdd("楼板区域"));
            ActionButton(right,"完成当前绘制",FinishDrawing);
        }
        private void BeginAdd(string kind)
        {
            if(active==null||!active.BaseX.HasValue||!active.BaseY.HasValue)throw new InvalidOperationException("请先选择已确定基点的楼层。");
            StoreEditor();SelectItem(null);drawKind=kind;polygon.Clear();mode=kind=="门窗洞口"?"line":"polygon";
            status.Text=kind=="门窗洞口"?"沿墙中心线点选门洞两端，自动关联整墙或合并两侧墙段；完成后填写洞高。":"依次点选这一块楼板边界，点击“完成当前绘制”；可再次新增另一块独立楼板。";
        }
        private void FinishDrawing()
        {
            if(!new[]{"line","polygon","editline","editpolygon"}.Contains(mode))throw new InvalidOperationException("请先选择补画或重画操作。");
            bool edit=mode.StartsWith("edit"),line=mode=="line"||mode=="editline";
            if(!line&&polygon.Count>3&&(polygon[0]-polygon[polygon.Count-1]).Length<0.000001)polygon.RemoveAt(polygon.Count-1);
            if(polygon.Count<(line?2:3))throw new InvalidOperationException(line?"请点选两个端点。":"请至少点选三个边界顶点。");
            string coordinates=string.Join(";",polygon.Select(p=>(p.X-active.BaseX.Value).ToString("R",CultureInfo.InvariantCulture)+","+(p.Y-active.BaseY.Value).ToString("R",CultureInfo.InvariantCulture)));
            var x=edit?selected:new ArchitecturalItem{SourceId=active.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(active),Kind=drawKind,Label=drawKind+"（补充）",Evidence="根据原图点选补充，尺寸与用途待核"};
            x.Coordinates=coordinates;x.Reviewed=false;
            if(!edit&&drawKind=="门窗洞口")ArchitecturalTopology.AttachDoor(active,project.Items,x);
            else if(!edit)project.Items.Add(x);
            active.InventoryReviewed=false;Invalidate();polygon.Clear();mode="inspect";SelectItem(x);
        }
        private void StoreDraft()
        {
            if(step!=1||sheet==null)return;
            project.WizardDraft=new DrawingSource{Id=active?.Id??project.WizardDraft?.Id??Guid.NewGuid().ToString(),Path=sheet.Path,FileHash=sheet.FileHash,FloorName=floorName?.Text,AxisLayer=axisLayerOverride,WallLayer=wallLayerOverride,Scope=scope?.ToArray()??new double[0],BaseX=basePoint?.X,BaseY=basePoint?.Y};
        }
        private void RestoreDraft()
        {
            var d=project.WizardDraft;if(d==null)return;
            var drawing=project.Drawings.FirstOrDefault(x=>Same(x.Path,d.Path));if(drawing==null)return;
            sheet=drawing;axisLayerOverride=d.AxisLayer;wallLayerOverride=d.WallLayer;active=project.Sources.FirstOrDefault(x=>x.Id==d.Id);scope=d.Scope;
            basePoint=d.BaseX.HasValue&&d.BaseY.HasValue?(Point?)new Point(d.BaseX.Value,d.BaseY.Value):null;
            ShowStep(1);floorName.Text=d.FloorName??"";Fit(scope?.Length==4);
        }
        private void VerifyFiles(){foreach(var s in project.Sources)if(!File.Exists(s.Path)||DrawingSession.Hash(s.Path)!=s.FileHash)throw new InvalidOperationException("原图缺失或已变化："+s.FloorName);}
        private void Save()
        {
            var d=new SaveFileDialog{Filter="项目记录 (*.json)|*.json",FileName="建筑图纸处理进度.json"};if(d.ShowDialog()!=true)return;
            File.WriteAllText(d.FileName,JsonConvert.SerializeObject(project,Formatting.Indented),new System.Text.UTF8Encoding(false));status.Text="进度已保存，楼层范围与底图线稿会自动恢复。";
        }
        private void Load()
        {
            var d=new OpenFileDialog{Filter="项目记录 (*.json)|*.json"};if(d.ShowDialog()!=true)return;
            if(new FileInfo(d.FileName).Length>64*1024*1024)throw new InvalidOperationException("记录文件过大，请检查内容。");
            var p=JsonConvert.DeserializeObject<ArchitecturalProject>(File.ReadAllText(d.FileName),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None,MaxDepth=64});
            if(p==null||p.Version!=1||p.Sources==null||p.Items==null||p.Choices==null||p.Sources.Any(x=>x==null)||p.Items.Any(x=>x==null)||p.Choices.Any(x=>x==null))throw new InvalidOperationException("项目记录无效。");
            if(p.Sources.Any(s=>!ArchitecturalWorkflow.ValidScope(s.Scope)||(s.BaseX.HasValue&&!StructuralLayoutWorkflow.Finite(s.BaseX.Value))||(s.BaseY.HasValue&&!StructuralLayoutWorkflow.Finite(s.BaseY.Value))) ||
                (p.WizardDraft!=null&&(!ArchitecturalWorkflow.ValidScope(p.WizardDraft.Scope)||(p.WizardDraft.BaseX.HasValue&&!StructuralLayoutWorkflow.Finite(p.WizardDraft.BaseX.Value))||(p.WizardDraft.BaseY.HasValue&&!StructuralLayoutWorkflow.Finite(p.WizardDraft.BaseY.Value)))))
                throw new InvalidOperationException("记录中的楼层范围或基点无效。");
            p.Drawings=p.Drawings??new List<DrawingSheet>();
            if(p.Drawings.Any(x=>x==null||x.Lines==null||x.Labels==null||x.Labels.Any(t=>t==null||!StructuralLayoutWorkflow.Finite(t.X)||!StructuralLayoutWorkflow.Finite(t.Y))||x.Lines.Any(l=>l==null||!new[]{l.X1,l.Y1,l.X2,l.Y2}.All(StructuralLayoutWorkflow.Finite))))throw new InvalidOperationException("底图线稿无效。");
            project=p;sessions.Clear();active=project.Sources.FirstOrDefault(s=>s.DrawingRole=="平面");sheet=project.Drawings.FirstOrDefault();selected=null;label=null;
            RefreshFloors();if(active!=null)SelectFloor(active);else{ShowStep(0);Fit(false);}RestoreDraft();
        }
        private Point Screen(Point p){return new Point(p.X*scale+offsetX,-p.Y*scale+offsetY);}
        private Point World(Point p){return new Point((p.X-offsetX)/scale,(offsetY-p.Y)/scale);}
        private void Fit(bool floor)
        {
            if(canvas.ActualWidth<20||canvas.ActualHeight<20)return;
            double[] r=floor&&scope?.Length==4?scope:null;
            if(floor&&step==2&&active!=null)
            {
                var points=new List<Point>();foreach(var item in project.Items.Where(x=>x.SourceId==active.Id&&!x.Excluded&&x.Kind!="轴网"))try{points.AddRange(GlobalPoints(item));}catch{}
                if(points.Count>0)r=new[]{points.Min(p=>p.X)-500,points.Min(p=>p.Y)-500,points.Max(p=>p.X)+500,points.Max(p=>p.Y)+500};
            }
            if(r==null&&sheet?.Lines.Count>0)r=new[]{sheet.Lines.Min(l=>Math.Min(l.X1,l.X2)),sheet.Lines.Min(l=>Math.Min(l.Y1,l.Y2)),sheet.Lines.Max(l=>Math.Max(l.X1,l.X2)),sheet.Lines.Max(l=>Math.Max(l.Y1,l.Y2))};
            if(r==null){Draw();return;}
            scale=Math.Min((canvas.ActualWidth-70)/Math.Max(1,r[2]-r[0]),(canvas.ActualHeight-70)/Math.Max(1,r[3]-r[1]));
            offsetX=(canvas.ActualWidth-(r[2]-r[0])*scale)/2-r[0]*scale;offsetY=(canvas.ActualHeight+(r[3]-r[1])*scale)/2+r[1]*scale;Draw();
        }
        private void FocusItem(ArchitecturalItem x)
        {
            if(!active.BaseX.HasValue||!active.BaseY.HasValue)return;
            var g=ArchitecturalWorkflow.Points(x.Coordinates);if(g.Length<4)return;
            var xs=g.Where((v,i)=>i%2==0);var ys=g.Where((v,i)=>i%2==1);
            double cx=(xs.Min()+xs.Max())/2+active.BaseX.Value,cy=(ys.Min()+ys.Max())/2+active.BaseY.Value;
            scale=Math.Min((canvas.ActualWidth-120)/Math.Max(2500,xs.Max()-xs.Min()+1000),(canvas.ActualHeight-120)/Math.Max(2500,ys.Max()-ys.Min()+1000));
            offsetX=canvas.ActualWidth/2-cx*scale;offsetY=canvas.ActualHeight/2+cy*scale;Draw();
        }
        private static double Distance(Point p,Point a,Point b)
        {var v=b-a;double l=v.LengthSquared;if(l==0)return(p-a).Length;double t=Math.Max(0,Math.Min(1,System.Windows.Vector.Multiply(p-a,v)/l));return(p-(a+t*v)).Length;}
        private bool PointMode {get{return new[]{"base","line","polygon","editline","editpolygon"}.Contains(mode);}}
        private PrecisionPoint Capture(Point p)
        {return DrawingPrecision.Snap(snapLines,p.X,p.Y,12/scale,captureIntersections.IsChecked==true,captureEndpoints.IsChecked==true);}
        private void RebuildCapture()
        {
            snapLines=new List<DrawingStroke>();
            if(sheet!=null)
            {
                bool tagged=sheet.Lines.Any(l=>!string.IsNullOrWhiteSpace(l.Layer));
                snapLines.AddRange(sheet.Lines.Where(l=>allBackground.IsChecked==true||!tagged||DrawingPrecision.AxisLayer(l.Layer)||DrawingPrecision.WallLayer(l.Layer)||
                    (!string.IsNullOrEmpty(axisLayerOverride)&&Same(l.Layer,axisLayerOverride))||(!string.IsNullOrEmpty(wallLayerOverride)&&Same(l.Layer,wallLayerOverride))));
            }
            if(active!=null)
                foreach(var x in project.Items.Where(x=>x.SourceId==active.Id&&!x.Excluded))
                    try{var p=GlobalPoints(x);for(int i=1;i<p.Count;i++)snapLines.Add(new DrawingStroke{X1=p[i-1].X,Y1=p[i-1].Y,X2=p[i].X,Y2=p[i].Y,Layer="建筑对象"});}catch{}
            for(int i=1;i<polygon.Count;i++)snapLines.Add(new DrawingStroke{X1=polygon[i-1].X,Y1=polygon[i-1].Y,X2=polygon[i].X,Y2=polygon[i].Y,Layer="手绘"});
        }
        private void PaintCapture()
        {
            interaction.Children.Clear();if(!PointMode||!cursor.HasValue)return;
            var p=hoverSnap==null?cursor.Value:new Point(hoverSnap.X,hoverSnap.Y);
            var q=Screen(p);
            if(polygon.Count>0)
            {
                var rubber=new System.Windows.Shapes.Line{X1=Screen(polygon.Last()).X,Y1=Screen(polygon.Last()).Y,X2=q.X,Y2=q.Y,Stroke=Brushes.MediumVioletRed,StrokeThickness=1.5,StrokeDashArray=new DoubleCollection{4,3}};
                interaction.Children.Add(rubber);
            }
            if(hoverSnap!=null)
            {
                Brush brush=Brushes.ForestGreen;
                var a=new System.Windows.Shapes.Line{X1=q.X-7,Y1=q.Y-7,X2=q.X+7,Y2=q.Y+7,Stroke=brush,StrokeThickness=2};
                var b=new System.Windows.Shapes.Line{X1=q.X-7,Y1=q.Y+7,X2=q.X+7,Y2=q.Y-7,Stroke=brush,StrokeThickness=2};
                interaction.Children.Add(a);interaction.Children.Add(b);
                var note=new TextBlock{Text=hoverSnap.Kind,Foreground=brush,Background=Brushes.White,Padding=new Thickness(3)};
                Canvas.SetLeft(note,q.X+10);Canvas.SetTop(note,q.Y-24);interaction.Children.Add(note);
            }
        }
        private void Down(object sender,MouseButtonEventArgs e)
        {
            Run(()=>{
                canvas.Focus();var p=World(e.GetPosition(canvas));
                if(mode=="axisLayer"||mode=="wallLayer")
                {
                    var raw=sheet?.Lines.Where(l=>!string.IsNullOrWhiteSpace(l.Layer)).OrderBy(l=>DrawingPrecision.Distance(p.X,p.Y,l)).FirstOrDefault();
                    if(raw==null||DrawingPrecision.Distance(p.X,p.Y,raw)>12/scale){status.Text="未点中可追溯的底图线，请放大后点选。";return;}
                    if(mode=="axisLayer")axisLayerOverride=raw.Layer;else wallLayerOverride=raw.Layer;
                    status.Text="已选择来源图层："+raw.Layer;mode="inspect";return;
                }
                if(PointMode)
                {
                    hoverSnap=Capture(p);cursor=p;
                    if(hoverSnap==null&&requireCapture.IsChecked==true){status.Text="未捕捉到交点或端点，未落点。请放大或调整捕捉来源；需要自由点时取消“必须捕捉”。";PaintCapture();return;}
                    if(hoverSnap!=null)p=new Point(hoverSnap.X,hoverSnap.Y);
                }
                if(mode=="scope"){dragStart=p;canvas.CaptureMouse();return;}
                if(mode=="base"){basePoint=p;mode="inspect";status.Text="基点已点选，现在可以点击“识别本层”。";Draw();return;}
                if(new[]{"line","polygon","editline","editpolygon"}.Contains(mode)){polygon.Add(p);Draw();if((mode=="line"||mode=="editline")&&polygon.Count==2)FinishDrawing();return;}
                var x=Hit(e.GetPosition(canvas),mode=="parent");
                if(mode=="parent")
                {
                    if(x==null){status.Text="请点击当前楼层的墙线。";return;}
                    parentTarget.ParentId=x.Id;parentTarget.Reviewed=false;Invalidate();mode="inspect";SelectItem(parentTarget);return;
                }
                if(step==2)SelectItem(x);
            });
        }
        private void Move(object sender,MouseEventArgs e)
        {
            var p=e.GetPosition(canvas);
            if(PointMode&&!panning&&!dragStart.HasValue)
            {cursor=World(p);hoverSnap=Capture(cursor.Value);PaintCapture();}
            if(panning){offsetX+=p.X-dragLast.X;offsetY+=p.Y-dragLast.Y;dragLast=p;Draw();return;}
            if(dragStart.HasValue){var q=World(p);scope=new[]{Math.Min(q.X,dragStart.Value.X),Math.Min(q.Y,dragStart.Value.Y),Math.Max(q.X,dragStart.Value.X),Math.Max(q.Y,dragStart.Value.Y)};Draw();}
        }
        private void Up(object sender,MouseButtonEventArgs e)
        {
            if(!dragStart.HasValue)return;dragStart=null;canvas.ReleaseMouseCapture();mode="inspect";
            if(scope==null||scope[2]-scope[0]<1||scope[3]-scope[1]<1){scope=null;status.Text="范围太小，请重新框选。";}
            else {basePoint=null;status.Text="楼层范围已框选，下一步点选共同基点。";}Draw();
        }
        private ArchitecturalItem Hit(Point p,bool wallOnly)
        {
            if(active==null||!active.BaseX.HasValue||!active.BaseY.HasValue)return null;
            ArchitecturalItem best=null;double distance=9;
            foreach(var x in project.Items.Where(x=>x.SourceId==active.Id&&(!wallOnly||x.Kind=="墙体")))
                try{var pts=GlobalPoints(x);for(int i=1;i<pts.Count;i++){double d=Distance(p,Screen(pts[i-1]),Screen(pts[i]));if(d<distance){distance=d;best=x;}}}catch{}
            return best;
        }
        private List<Point> GlobalPoints(ArchitecturalItem x)
        {
            var s=project.Sources.First(a=>a.Id==x.SourceId);var g=ArchitecturalWorkflow.Points(x.Coordinates);
            var pts=new List<Point>();for(int i=0;i<g.Length;i+=2)pts.Add(new Point(g[i]+s.BaseX.Value,g[i+1]+s.BaseY.Value));if(pts.Count>=3)pts.Add(pts[0]);return pts;
        }
        private void Poly(IEnumerable<Point> points,Brush color,double width,bool fill=false,bool dashed=false)
        {
            var line=new System.Windows.Shapes.Polyline{Stroke=color,StrokeThickness=width,IsHitTestVisible=false};foreach(var p in points)line.Points.Add(Screen(p));if(dashed)line.StrokeDashArray=new DoubleCollection{4,3};if(fill)line.Fill=new SolidColorBrush(Color.FromArgb(22,38,93,185));canvas.Children.Add(line);
        }
        private void Draw()
        {
            UpdateLayerStatus();
            if(scopeStatus!=null)scopeStatus.Text="范围："+(scope?.Length==4?"已框选":"未框选")+"　基点："+(basePoint.HasValue?"已点选":"未点选");
            if(new[]{"polygon","editpolygon","line","editline"}.Contains(mode))primary.Content="结束绘制";
            else if(step==2)
            {
                if(selected!=null)primary.Content="确认此项，处理下一项";
                else if(active!=null&&project.Items.Any(x=>x.SourceId==active.Id&&!x.Reviewed))primary.Content="整层核对并继续";
                else if(active!=null&&!active.InventoryReviewed)primary.Content="完成本层遗漏检查";
                else if(project.Sources.Any(s=>s.DrawingRole=="平面"&&(!s.InventoryReviewed||project.Items.Any(x=>x.SourceId==s.Id&&!x.Reviewed))))primary.Content="继续核对其他楼层";
                else primary.Content="确认建筑信息并进入结构布置";
            }
            canvas.Children.Clear();if(canvas.ActualWidth<10)return;
            if(sheet?.Lines.Count>0)
            {
                var geo=new StreamGeometry();using(var c=geo.Open())foreach(var l in sheet.Lines){var a=Screen(new Point(l.X1,l.Y1));var b=Screen(new Point(l.X2,l.Y2));c.BeginFigure(a,false,false);c.LineTo(b,true,false);}geo.Freeze();
                canvas.Children.Add(new System.Windows.Shapes.Path{Data=geo,Stroke=step==2?Brushes.LightGray:Brushes.SlateGray,StrokeThickness=0.7,IsHitTestVisible=false});
                foreach(var text in (showText.IsChecked==true?sheet.Labels:new List<DrawingLabel>()).Where(t=>t!=null).Take(2500))
                {
                    var q=Screen(new Point(text.X,text.Y));if(q.X<0||q.Y<0||q.X>canvas.ActualWidth||q.Y>canvas.ActualHeight)continue;
                    var tb=new TextBlock{Text=text.Text,FontSize=10,Foreground=Brushes.Gray,MaxWidth=160,TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false};Canvas.SetLeft(tb,q.X);Canvas.SetTop(tb,q.Y);canvas.Children.Add(tb);
                }
            }
            if(scope?.Length==4)Poly(new[]{new Point(scope[0],scope[1]),new Point(scope[2],scope[1]),new Point(scope[2],scope[3]),new Point(scope[0],scope[3]),new Point(scope[0],scope[1])},Brushes.SteelBlue,1.5,step==1);
            if(basePoint.HasValue){var p=Screen(basePoint.Value);var dot=new Ellipse{Width=10,Height=10,Fill=Brushes.Crimson,IsHitTestVisible=false};Canvas.SetLeft(dot,p.X-5);Canvas.SetTop(dot,p.Y-5);canvas.Children.Add(dot);}
            if(step==2&&active!=null)foreach(var x in project.Items.Where(x=>x.SourceId==active.Id&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)).OrderBy(x=>x.Kind=="门窗洞口"?1:0))try
            {
                var points=GlobalPoints(x);bool issue=ArchitecturalTopology.NeedsAttention(x);var color=x==selected?Brushes.Crimson:x.Excluded?Brushes.DarkGray:issue?Brushes.DarkOrange:Brushes.SteelBlue;
                double width=(x.Kind=="墙体"||x.Kind=="待核墙线")?Math.Max(2,(x.Thickness??100)*scale):2;
                if(x.Kind=="门窗洞口"&&!x.Excluded&&!issue){var parent=project.Items.FirstOrDefault(w=>w.Id==x.ParentId);Poly(points,Brushes.White,Math.Max(4,(parent?.Thickness??100)*scale+1),false,false);Poly(points,Brushes.Teal,2,false,false);}
                else Poly(points,color,x==selected?Math.Max(3.5,width):width,false,issue);
                if(x.Kind=="门窗洞口"&&points.Count>=2){var text=new TextBlock{Text=x.Label,Foreground=issue?Brushes.DarkOrange:Brushes.Teal,Background=Brushes.White,FontSize=11};var at=Screen(new Point((points[0].X+points[1].X)/2,(points[0].Y+points[1].Y)/2));Canvas.SetLeft(text,at.X+5);Canvas.SetTop(text,at.Y+5);canvas.Children.Add(text);}
            }catch{}
            if(polygon.Count>0)Poly(polygon,Brushes.MediumVioletRed,2.5);
            var legend=new TextBlock{Text=sheet==null?"打开原图后，在这里框选楼层并核对识别结果。":"底图线稿 · 滚轮缩放 / 中键平移 / Esc 取消",Background=Brushes.White,Padding=new Thickness(8),Foreground=Brushes.DimGray,IsHitTestVisible=false};
            Canvas.SetLeft(legend,10);Canvas.SetTop(legend,10);canvas.Children.Add(legend);
            RebuildCapture();canvas.Children.Add(interaction);
            if(cursor.HasValue&&PointMode)hoverSnap=Capture(cursor.Value);PaintCapture();
        }
    }
}
