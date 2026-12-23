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
            d.UI.RunInMainThread(()=>{try{WorkflowWindows.Open(d.Document,()=>new ArchitecturalDrawingWizard(d));}catch(Exception e){MessageBox.Show(e.Message,"建筑图纸处理");}});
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
            Func<RefData,bool> matches=r=>r!=null&&ReferenceMatches(path,r.Path,r.Name);
            bool alreadyAttached=before!=null&&before.Any(matches);
            bool attached=false;
            try
            {
                if(!alreadyAttached){attached=doc.AttachDwgRef(path);if(!attached)throw new InvalidOperationException("宿主未成功载入所选 DWG，原有引用保持不变。");}
                var data=doc.GetDwgRefData();
                var selectedRefs=data==null?new List<RefData>():data.Where(matches).ToList();
                if(selectedRefs.Count!=1)throw new InvalidOperationException("无法唯一定位所选 DWG 引用，已停止读取，避免混入其他图纸。");
                var elements=selectedRefs.Where(b=>b.Eles!=null).SelectMany(b=>b.Eles).ToList();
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
        internal static bool ReferenceMatches(string requested,string path,string name)
        {
            Func<string,string> full=v=>{try{return string.IsNullOrWhiteSpace(v)?null:System.IO.Path.GetFullPath(v).TrimEnd(System.IO.Path.DirectorySeparatorChar);}catch{return null;}};
            var target=full(requested);if(target==null)return false;
            if(string.Equals(target,full(path),StringComparison.OrdinalIgnoreCase))return true;
            if(!string.IsNullOrWhiteSpace(path)&&!string.IsNullOrWhiteSpace(name))try{return string.Equals(target,full(System.IO.Path.Combine(path,name)),StringComparison.OrdinalIgnoreCase);}catch{}
            return false;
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
                Action<string> problem=message=>{double px=dx+(block._solid2D==null?0:block._solid2D.minX),py=dy+(block._solid2D==null?0:block._solid2D.minY);sheet.ImportProblems.Add(new DrawingImportProblem{Bounds=e.EleArea==null?null:new[]{e.EleArea.MinX+dx,e.EleArea.MinY+dy,e.EleArea.MaxX+dx,e.EleArea.MaxY+dy},Layer=layer,Message=message,X=px,Y=py,HasLocation=block._solid2D!=null&&StructuralLayoutWorkflow.Finite(px)&&StructuralLayoutWorkflow.Finite(py),BlocksRecognition=true});};
                if(children==null||children.Count==0){problem("块内图元未返回，无法证明该块已完整读取；请对照原图并使用展开后的图纸副本核对。");return;}
                if(block._ifMirror||Math.Abs(block.Ang)>1e-8||(block._scale>0&&Math.Abs(block._scale-1)>1e-8))problem("检测到旋转、镜像或缩放块，当前块读取路径尚未验证完整变换；其结构图层不得直接作为已核定识别来源。");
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
            if(e.Texts!=null)foreach(var text in e.Texts)
            {
                if(text==null||text.Pt==null||string.IsNullOrWhiteSpace(text.TextStr))continue;
                var rec=text.TextRec;
                double h=rec==null?0:Math.Abs(rec.Hight),w=rec==null?0:Math.Abs(rec.Width);
                bool hasBounds=rec!=null&&StructuralLayoutWorkflow.Finite(h)&&StructuralLayoutWorkflow.Finite(w)&&h>0&&w>0;
                if(!StructuralLayoutWorkflow.Finite(h)||h<=0)h=Math.Abs(text.Height*Math.Max(1,text.ViewSc));
                if(!StructuralLayoutWorkflow.Finite(h)||h<=0)h=200;
                if(!StructuralLayoutWorkflow.Finite(w)||w<=0)w=h*Math.Max(1,text.TextStr.Length)*0.65;
                double tx=(!hasBounds?text.Pt.X:(rec.MinX+rec.MaxX)/2)+dx,ty=(!hasBounds?text.Pt.Y:(rec.MinY+rec.MaxY)/2)+dy;
                if(StructuralLayoutWorkflow.Finite(tx)&&StructuralLayoutWorkflow.Finite(ty))sheet.Labels.Add(new DrawingLabel{X=tx,Y=ty,Text=text.TextStr,Height=h,Width=w});
            }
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
            var importProblems=(Sheet.ImportProblems??new List<DrawingImportProblem>()).Where(x=>x.BlocksRecognition&&DrawingQuality.Intersects(x,r)&&(string.IsNullOrWhiteSpace(x.Layer)||x.Layer=="0"||string.Equals(x.Layer,s.WallLayer,StringComparison.OrdinalIgnoreCase)||string.Equals(x.Layer,s.AxisLayer,StringComparison.OrdinalIgnoreCase))).ToList();
            if(importProblems.Count>0)throw new InvalidOperationException("选定结构来源存在未完整读取的块："+string.Join("；",importProblems.Select(x=>x.Message).Distinct())+" 可在图纸清单与质量检查中定位。");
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
    public sealed partial class ArchitecturalDrawingWizard:Window
    {
        private readonly ExternalCommandData data;
        private ArchitecturalProject project;
        private readonly Dictionary<string,DrawingSession> sessions=new Dictionary<string,DrawingSession>(StringComparer.OrdinalIgnoreCase);
        private string projectPath;
        private DrawingSheet sheet;private DrawingSource active;
        private ArchitecturalItem selected,parentTarget;
        private int step;private string mode="inspect",drawKind;
        private double[] scope;private Point? basePoint,dragStart;private Point dragLast;private bool panning;
        private double scale=1,offsetX,offsetY;
        private readonly List<Point> polygon=new List<Point>();
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true,Focusable=true};
        private readonly StackPanel right=new StackPanel{Margin=new Thickness(13,6,13,12)},steps=new StackPanel();
        private readonly WrapPanel captureBar=new WrapPanel{Margin=new Thickness(12,0,8,6)};
        private Button pickBase;
        private readonly ListBox floors=new ListBox{BorderThickness=new Thickness(0),DisplayMemberPath="FloorName",Margin=new Thickness(0,8,0,0)};
        private readonly TextBlock title=new TextBlock{FontSize=20,FontWeight=FontWeights.SemiBold};
        private readonly TextBlock instruction=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(15,0,12,0),VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.SlateGray};
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,6,12,6)};
        private readonly TextBlock fileLabel=new TextBlock{Text="尚未打开图纸",TextTrimming=TextTrimming.CharacterEllipsis,Width=330,VerticalAlignment=VerticalAlignment.Center};
        private readonly Button primary=new Button{Padding=new Thickness(18,8,18,8)};
        private readonly Button back=new Button{Padding=new Thickness(18,10,18,10),Margin=new Thickness(0,0,10,0)};
        private readonly Button previousReview=new Button{Content="返回上一核对项",Padding=new Thickness(18,10,18,10),Margin=new Thickness(0,0,10,0),ToolTip="返回上一项查看或修改。撤销编辑请使用顶部按钮。"};
        private TextBox floorName,label,height,sill,doorBase,thickness,evidence;
        private TextBlock scopeStatus;
        private CheckBox unit,excluded;private ComboBox itemKind;private bool loading;
        private readonly CheckBox captureIntersections=new CheckBox{Content="交点",IsChecked=true,Margin=new Thickness(7)};
        private readonly CheckBox captureEndpoints=new CheckBox{Content="端点",IsChecked=true,Margin=new Thickness(7)};
        private readonly CheckBox requireCapture=new CheckBox{Content="必须捕捉",IsChecked=true,Margin=new Thickness(7)};
        private readonly CheckBox allBackground=new CheckBox{Content="全部底图线",IsChecked=false,Margin=new Thickness(7)};
        private readonly CheckBox showText=new CheckBox{Content="显示图纸文字",IsChecked=true,Margin=new Thickness(7)};
        private readonly Canvas interaction=new Canvas{IsHitTestVisible=false};
        private List<DrawingStroke> snapLines=new List<DrawingStroke>();
        private TextBlock layerStatus;
        private PrecisionPoint hoverSnap;
        private Point? cursor;
        private string axisLayerOverride,wallLayerOverride;

        public ArchitecturalDrawingWizard(ExternalCommandData d,ArchitecturalProject sample=null,int previewStep=0)
        {
            data=d;project=sample??ArchitecturalWorkflowHost.Current(d.Document);project.Drawings=project.Drawings??new List<DrawingSheet>();
            WorkflowUi.Apply(this);
            projectPath=WorkflowProjectFiles.PathFor(project);
            Title="建筑平面";Width=1350;Height=840;MinWidth=940;MinHeight=560;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            if(Application.Current!=null)Owner=Application.Current.MainWindow;
            var root=new DockPanel{Background=Brushes.White};
            root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty,FontFamily);
            root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty,14.0);Content=root;
            var heading=new DockPanel{Margin=new Thickness(18,12,18,8)};
            DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
            DockPanel.SetDock(fileLabel,Dock.Right);fileLabel.TextAlignment=TextAlignment.Right;fileLabel.Width=235;
            heading.Children.Add(fileLabel);heading.Children.Add(title);heading.Children.Add(instruction);
            var toolbar=new WrapPanel{Margin=new Thickness(12,0,8,2)};
            DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
            var files=WorkflowUi.CommandBand(toolbar,"图纸");
            ActionButton(files,"打开 DWG",OpenDrawing,"open");
            ActionButton(files,"保存项目",Save,"save");
            WorkflowUi.Command(files,"撤销","undo",()=>UndoArchitecture(false));
            WorkflowUi.Command(files,"重做","redo",()=>UndoArchitecture(true));
            AddProjectMenu(files);
            var viewTools=WorkflowUi.CommandBand(toolbar,"视图");
            ActionButton(viewTools,"全图",()=>Fit(false),"fit");
            ActionButton(viewTools,"本层",()=>Fit(true),"layout");
            viewTools.Children.Add(allBackground);viewTools.Children.Add(showText);
            DockPanel.SetDock(captureBar,Dock.Top);root.Children.Add(captureBar);
            var captureTools=WorkflowUi.CommandBand(captureBar,"捕捉");
            captureTools.MinWidth=456;
            captureTools.Children.Add(snapSource);snapSource.SelectionChanged+=(a,b)=>{snapChoice=0;snapExplicit=false;Draw();};
            foreach(var box in new[]{captureIntersections,captureEndpoints,requireCapture,allBackground,showText})
            {if(box!=allBackground&&box!=showText)captureTools.Children.Add(box);box.Checked+=(a,b)=>Draw();box.Unchecked+=(a,b)=>Draw();}
            var precise=WorkflowUi.CommandBand(captureBar,"精确定位");ActionButton(precise,"输入坐标",ExactPoint);ActionButton(precise,"下次仅轴网",()=>{onePickSource="仅轴网";Draw();status.Text="下一次落点只捕捉轴网，落点后恢复原来源。";});
            var footer=new DockPanel{Margin=new Thickness(16,8,16,12)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var nav=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(nav,Dock.Right);footer.Children.Add(nav);WorkflowWindows.ViewButton(nav,this);nav.Children.Add(back);nav.Children.Add(previousReview);nav.Children.Add(primary);WorkflowUi.Primary(primary);footer.Children.Add(status);
            WorkflowUi.Icon(back,"back");WorkflowUi.Icon(primary,"next");
            primary.Click+=(s,e)=>Run(Next);back.Click+=(s,e)=>Run(()=>NavigateStep(Math.Max(0,step-1)));
            previousReview.Click+=(s,e)=>Run(PreviousReviewItem);
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(158)});body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(290)});root.Children.Add(body);
            var sidebar=new DockPanel{Background=new SolidColorBrush(Color.FromRgb(245,247,251)),Margin=new Thickness(8,0,8,0)};
            var sidehead=new StackPanel{Margin=new Thickness(12)};DockPanel.SetDock(sidehead,Dock.Top);sidebar.Children.Add(sidehead);sidehead.Children.Add(steps);
            sidehead.Children.Add(new TextBlock{Text="楼层",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,15,0,0)});sidebar.Children.Add(floors);body.Children.Add(sidebar);
            var frame=new Border{Child=canvas,BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1)};Grid.SetColumn(frame,1);body.Children.Add(frame);
            var scroll=new ScrollViewer{Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=new SolidColorBrush(Color.FromRgb(248,250,253))};Grid.SetColumn(scroll,2);body.Children.Add(scroll);reviewScroll=scroll;
            floors.SelectionChanged+=(s,e)=>{if(!loading)Run(()=>SelectFloor((floors.SelectedItem as ListBoxItem)?.Tag as DrawingSource));};
            canvas.SizeChanged+=(s,e)=>Fit(active!=null);
            canvas.MouseLeave+=(s,e)=>{cursor=null;hoverSnap=null;PaintCapture();};
            canvas.MouseLeftButtonDown+=Down;canvas.MouseMove+=Move;canvas.MouseLeftButtonUp+=Up;
            canvas.MouseWheel+=(s,e)=>{var screen=e.GetPosition(canvas);var world=World(screen);scale=Math.Max(0.000001,Math.Min(1000,scale*(e.Delta>0?1.2:1/1.2)));offsetX=screen.X-world.X*scale;offsetY=screen.Y+world.Y*scale;Draw();e.Handled=true;};
            canvas.MouseDown+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){panning=true;dragLast=e.GetPosition(canvas);canvas.CaptureMouse();}};
            canvas.MouseUp+=(s,e)=>{if(e.ChangedButton==MouseButton.Middle){panning=false;canvas.ReleaseMouseCapture();}};
            PreviewKeyDown+=(s,e)=>HandleDrawingKey(e);
            KeyDown+=(s,e)=>{if(e.Key==Key.Escape)CancelDrawing();};
            recoveryTimer.Tick+=(s,e)=>FlushRecovery();
            Closing+=(s,e)=>{try{StoreEditor();StoreDraft();project.WizardSession=InteractionState();ScheduleRecovery();FlushRecovery();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);}catch(Exception ex){e.Cancel=true;MessageBox.Show(ex.Message,"请完成当前编辑");}};
            sheet=project.Drawings.FirstOrDefault();active=project.Sources.FirstOrDefault(s=>s.DrawingRole=="平面");
            if(active!=null){axisLayerOverride=active.AxisLayer;wallLayerOverride=active.WallLayer;sheet=project.Drawings.FirstOrDefault(x=>Same(x.Path,active.Path));scope=active.Scope;basePoint=active.BaseX.HasValue&&active.BaseY.HasValue?(Point?)new Point(active.BaseX.Value,active.BaseY.Value):null;}
            RefreshFloors();ShowStep(sample!=null?previewStep:active==null?0:2);if(sample==null){RestoreDraft();Loaded+=(s,e)=>RestoreInteraction(project.WizardSession);}
        }
        private static bool Same(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        private void Run(Action action)
        {
            status.Foreground=Brushes.SlateGray;
            try { TrackArchitecture(()=>{StoreEditor();StoreDraft();action();Draw();}); }
            catch(Exception ex) { status.Foreground=Brushes.Firebrick; status.Text=ex.Message; }
        }
        private Button ActionButton(Panel parent,string text,Action action,string icon=null)
        {
            var button=WorkflowUi.Command(parent,text,icon,()=>Run(action));
            button.Padding=new Thickness(9,6,9,6);
            return button;
        }
        private void Note(string text){right.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,12),Foreground=Brushes.DimGray});}
        private TextBox Field(string caption,string text)
        {right.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,8,0,4)});var box=new TextBox{Text=text??"",Padding=new Thickness(7),MinHeight=32};right.Children.Add(box);return box;}
        private void ShowStep(int value)
        {
            step=value;checkingItem=false;mode="inspect";polygon.Clear();dragStart=null;selected=parentTarget=null;
            right.Children.Clear();label=height=sill=doorBase=thickness=evidence=null;itemKind=null;excluded=null;unit=null;floorName=null;scopeStatus=null;
            steps.Children.Clear();
            string[] names={"底图","楼层范围","平面核对"};
            string[] icons={"sheet","layout","review"};
            for(int i=0;i<names.Length;i++)
            {
                int page=i;
                var button=ActionButton(steps,names[page],()=>{
                    if(page<step)NavigateStep(page);
                    else if(page==step+1)Next();
                },icons[page]);
                button.HorizontalContentAlignment=HorizontalAlignment.Left;
                button.Margin=new Thickness(0,2,0,2);
                button.IsEnabled=page<=step+1;
                if(page==step)WorkflowUi.Primary(button);
            }
            captureBar.Visibility=step>0?Visibility.Visible:Visibility.Collapsed;
            pickBase=null;WorkflowUi.Icon(primary,"next");
            title.Text=names[step];
            back.Visibility=step>0?Visibility.Visible:Visibility.Collapsed;
            if(step>0)back.Content="返回"+names[step-1];
            fileLabel.Text=sheet==null?"尚未打开图纸":System.IO.Path.GetFileName(sheet.Path);fileLabel.ToolTip=sheet?.Path;
            if(step==0)
            {
                instruction.Text="同一张 DWG 可框选多个楼层。";
                Note(sheet==null?"可在“项目与检查”中打开已有记录。":"按图纸的实际比例核对单位。");
                unit=new CheckBox{Content="图纸单位为毫米",IsEnabled=sheet!=null,IsChecked=sheet?.MillimetresConfirmed==true,Margin=new Thickness(0,10,0,12)};right.Children.Add(unit);
                ActionButton(right,"单位与坐标校准",()=>WorkflowWindows.ShowChild(this,BuildCalibrationWindow()),"settings").IsEnabled=sheet!=null;
                if(sheet!=null && sheet.ImportProblems.Count>0)Note("有 "+sheet.ImportProblems.Count+" 项导入问题，可在图纸清单中查看。");
                primary.Content=sheet==null?"打开 DWG":"框选楼层";
                WorkflowUi.Icon(primary,sheet==null?"open":"next");
            }
            else if(step==1)
            {
                instruction.Text="框选整层平面，再点选各层共用的轴网交点。";
                floorName=Field("楼层名称",project.WizardDraft!=null&&(active==null||project.WizardDraft.Id==active.Id)?project.WizardDraft.FloorName:active?.FloorName??"");
                ActionButton(right,"框选楼层",()=>{EnsureSheet();mode="scope";status.Text="拖动框选轴网、墙和门窗。";},"fit");
                pickBase=ActionButton(right,"指定基点",()=>{mode="base";status.Text="点选各层共用的轴网交点。";},"locate");
                if(sheet!=null && scope==null)mode="scope";
                scopeStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,6)};right.Children.Add(scopeStatus);primary.Content=CurrentScopeUnchanged()?"继续核对本层":"识别本层";
                layerStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};right.Children.Add(layerStatus);
                var calibration=WorkflowUi.Group(right,"图层校准");
                ActionButton(calibration,"点选一条轴线校准",()=>{mode="axisLayer";status.Text="点击底图中一条轴线，作为轴线来源。";});
                ActionButton(calibration,"点选一条墙边校准",()=>{mode="wallLayer";status.Text="点击底图中一条墙边，作为墙边来源。";});
                calibration.Children.Add(new TextBlock{Text="默认使用明确的建筑轴网、墙体图层；不明确时才需要点选。",TextWrapping=TextWrapping.Wrap});
                
            }
            else {instruction.Text="蓝色为墙体，青色为门窗，橙色待核。";BuildReviewTools();primary.Content=ReviewAction();}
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
            if(mode=="region"){status.Text="请先点击图中的闭合区域。";return;}
            if(new[]{"polygon","editpolygon","line","editline","rectangle","regionPreview"}.Contains(mode)){FinishDrawing();return;}
            if(step==0)
            {
                if(sheet==null){OpenDrawing();return;}
                if(unit?.IsChecked!=true)throw new InvalidOperationException("核对图纸单位，非毫米图纸需先校准。");
                sheet.MillimetresConfirmed=true;NavigateStep(1);return;
            }
            if(step==1){if(CurrentScopeUnchanged()){NavigateStep(2);return;}Recognize();return;}
            StoreEditor();
            if(ContinueReview())return;
            foreach(var floor in project.Sources.Where(s=>s.DrawingRole=="平面"&&
                (!s.InventoryReviewed||project.Items.Any(x=>x.SourceId==s.Id&&!x.Reviewed))))
            {
                var issues=ArchitecturalTopology.ReviewFloor(project,floor);
                if(issues.Count==0)continue;
                SelectItem(null);SelectFloor(floor);NextIssue();
                status.Text=Friendly(string.Join("；",issues.Take(3)));
                return;
            }
            VerifyFiles();
            try{ArchitecturalWorkflow.ConfirmArchitecture(project);}catch(InvalidOperationException e){throw new InvalidOperationException(Friendly(e.Message));}
            status.Text="建筑信息已确认。";
            if(data!=null){ArchitecturalWorkflowHost.Set(data.Document,project);Close();if(!IsVisible)ArchitecturalWorkflowHost.Open(data,2);}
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
            sheet=old??session.Sheet;if(old==null)project.Drawings.Add(sheet);showText.IsChecked=true;
            active=null;scope=null;basePoint=null;RefreshFloors();ShowStep(0);Fit(false);status.Text="已打开图纸。"+(sheet.ImportProblems.Count>0?" 有 "+sheet.ImportProblems.Count+" 项导入问题，请查看项目与检查菜单。":"");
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
            var session=new DrawingSession{Sheet=sheet,Elements=new List<DbElement>(),Lines=sheet.Lines.Select(l=>new DbLine(new DbPt(l.X1,l.Y1),new DbPt(l.X2,l.Y2))).ToList()};
            var source=new DrawingSource{Id=active?.Id??Guid.NewGuid().ToString(),Path=sheet.Path,FileHash=sheet.FileHash,FloorName=name,MillimetresPerUnit=1,CalibrationIdentity=DrawingCalibration.Identity(sheet),AxisLayer=axisLayerOverride,WallLayer=wallLayerOverride,Scope=scope.ToArray(),BaseX=basePoint.Value.X,BaseY=basePoint.Value.Y,Bottom=active?.Bottom,Top=active?.Top,MappingReviewed=true,Evidence="用户在原图中命名楼层、框选范围并点选共同基点；单位已核对为毫米。"};
            sheet.Lines=session.Sheet.Lines;sheet.Labels=session.Sheet.Labels;
            var found=session.Recognize(source);
            if(active!=null&&project.Items.Any(x=>x.SourceId==active.Id)&&!string.IsNullOrWhiteSpace(projectPath))WorkflowProjectFiles.Save(project,projectPath+".before-recognition.json");
            if(!string.IsNullOrWhiteSpace(projectPath))WorkflowProjectFiles.Remember(project,projectPath);axisLayerOverride=source.AxisLayer;wallLayerOverride=source.WallLayer;
            if(active!=null){project.Sources.Remove(active);project.Items.RemoveAll(x=>x.SourceId==source.Id);reviewHistory.Remove(source.Id);}
            project.Sources.Add(source);project.Items.AddRange(found);active=source;project.WizardDraft=null;pageDrafts.Remove(PageKey(2));Invalidate();RefreshFloors();ShowStep(2);Fit(true);NextIssue();
        }
        private void SelectFloor(DrawingSource source)
        {
            if(source==null)return;axisLayerOverride=source.AxisLayer;wallLayerOverride=source.WallLayer;active=source;sheet=project.Drawings.FirstOrDefault(s=>Same(s.Path,source.Path));scope=source.Scope;
            basePoint=source.BaseX.HasValue&&source.BaseY.HasValue?(Point?)new Point(source.BaseX.Value,source.BaseY.Value):null;
            ShowStep(2);Fit(true);if(sheet==null)status.Text="旧记录尚未保存底图线稿，可打开对应 DWG 后重新选中该楼层。建筑记录保留。";
        }
        private void RefreshFloors()
        {
            attentionByFloor.Clear();
            loading=true;floors.ItemsSource=null;floors.DisplayMemberPath="";
            floors.Items.Clear();
            foreach(var source in project.Sources.Where(s=>s.DrawingRole=="平面"))
            {
                var items=project.Items.Where(x=>x.SourceId==source.Id&&!x.Excluded&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)).ToList();
                int pending=items.Count(x=>ArchitecturalTopology.NeedsAttention(x,project.Items));
                attentionByFloor[source.Id]=pending;
                string state=items.Count==0?"待识别 / 补充":pending>0?"待处理 "+pending+" 项":"已识别 "+items.Count+" 项";
                var panel=new StackPanel{Margin=new Thickness(4,6,4,6)};
                panel.Children.Add(new TextBlock{Text=source.FloorName,FontWeight=FontWeights.SemiBold});
                panel.Children.Add(new TextBlock{Text=state,FontSize=12,Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap});
                var item=new ListBoxItem{Content=panel,Tag=source,HorizontalContentAlignment=HorizontalAlignment.Stretch};floors.Items.Add(item);if(source==active)floors.SelectedItem=item;
            }
            loading=false;
        }
        private void RepairFloorJunctions()
        {
            if(active==null)return;StoreEditor();
            var items=project.Items.Where(x=>x.SourceId==active.Id).ToList();
            int fragments=ArchitecturalTopology.RemoveRecognizedJunctionFragments(items);
            int count=ArchitecturalTopology.RepairJunctions(items);
            if(count+fragments>0){active.InventoryReviewed=false;Invalidate();}
            // Clear editors before selecting again, so stale coordinates/review flags cannot overwrite repaired records.
            selected=null;label=height=sill=doorBase=thickness=evidence=null;SelectItem(null);Fit(true);
            status.Text=count+fragments>0?"已补齐 "+count+" 面墙的交接，排除 "+fragments+" 处重复封口。":"本层墙体交接无需整理。";
        }
        private void OpeningDimensions(){var dialog=BuildOpeningDimensionsWindow();if(dialog!=null)WorkflowWindows.ShowChild(this,dialog);}
        private Window BuildOpeningDimensionsWindow()
        {
            if(active==null)return null;StoreEditor();var groups=project.Items.Where(x=>x.SourceId==active.Id&&!x.Excluded&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)&&x.Kind=="门窗洞口").GroupBy(x=>string.IsNullOrWhiteSpace(x.Label)||x.Label.StartsWith("无编号")||x.Label.Contains("补充")?x.Id:x.Label).ToList();
            var panel=new StackPanel{Margin=new Thickness(20)};var dialog=new Window{Title="本层门窗尺寸 · 按编号填写一次",Width=590,Height=640,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},WindowStartupLocation=WindowStartupLocation.CenterOwner};if(IsVisible)dialog.Owner=this;
            panel.Children.Add(new TextBlock{Text="门洞宽度取平面实测值，洞底默认按本层结构底标高，局部抬高请在对象属性中填写偏移。窗洞填写洞高及窗台高度；同编号统一应用，留空保持原值。",TextWrapping=TextWrapping.Wrap});
            var rows=new List<Tuple<List<ArchitecturalItem>,TextBox,TextBox>>();Action storeSizes=null;
            foreach(var group in groups)
            {
                panel.Children.Add(new TextBlock{Text=(group.First().Label??"未编号")+" · "+group.Count()+" 处",FontWeight=FontWeights.Bold,Margin=new Thickness(0,12,0,4)});
                var targets=group.ToList();var locate=new Button{Content="定位本组门窗并从图纸拾取尺寸",Margin=new Thickness(0,6,0,6)};locate.Click+=(sender,args)=>{try{storeSizes();PickOpeningDimensionsFrom(targets,dialog,()=>{foreach(var r in rows){r.Item2.Text=r.Item1.Select(x=>x.Height).Distinct().Count()==1?r.Item1[0].Height?.ToString(CultureInfo.InvariantCulture)??"":"";r.Item3.Text=r.Item1.All(ArchitecturalTopology.IsDoor)?"0":r.Item1.Select(x=>x.Sill).Distinct().Count()==1?r.Item1[0].Sill?.ToString(CultureInfo.InvariantCulture)??"":"";}dialog.Activate();});}catch(Exception ex){MessageBox.Show(dialog,ex.Message,"门窗尺寸");}};panel.Children.Add(locate);
                var row=new StackPanel{Orientation=Orientation.Horizontal};panel.Children.Add(row);
                bool door=group.All(ArchitecturalTopology.IsDoor);
                if(door){var widths=group.Select(x=>ArchitecturalWorkflow.Points(x.Coordinates)).Select(g=>Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2)).ToString("0.##")).Distinct();panel.Children.Add(new TextBlock{Text="门洞宽度："+string.Join("、",widths)+" mm（平面实测）；各洞底偏移保持原值"});}
                row.Children.Add(new TextBlock{Text="洞高 mm",VerticalAlignment=VerticalAlignment.Center});var h=new TextBox{Width=100,Margin=new Thickness(8,0,16,0),Text=group.Select(x=>x.Height).Distinct().Count()==1?group.First().Height?.ToString(CultureInfo.InvariantCulture):""};row.Children.Add(h);
                var s=new TextBox{Width=100,Margin=new Thickness(8,0,0,0),Text=door?"0":group.Select(x=>x.Sill).Distinct().Count()==1?group.First().Sill?.ToString(CultureInfo.InvariantCulture):""};if(!door){row.Children.Add(new TextBlock{Text="窗台高度 mm",VerticalAlignment=VerticalAlignment.Center});row.Children.Add(s);}rows.Add(Tuple.Create(group.ToList(),h,s));
            }
            var save=new Button{Content="应用本层同编号门窗",Margin=new Thickness(0,20,0,0),Padding=new Thickness(12)};WorkflowUi.Primary(save);panel.Children.Add(save);
            var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};panel.Children.Add(feedback);
            var close=new Button{Content="完成并返回图纸"};close.Click+=(sender,args)=>{try{storeSizes();dialog.Close();SelectItem(null);}catch(Exception ex){feedback.Text=ex.Message;}};panel.Children.Add(close);
            storeSizes=()=>{
                Func<TextBox,double?> parse=t=>{if(string.IsNullOrWhiteSpace(t.Text))return null;double n;if(!double.TryParse(t.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!StructuralLayoutWorkflow.Finite(n))throw new InvalidOperationException("请输入有效毫米数值。");return n;};
                var values=rows.Select(r=>new{Items=r.Item1,H=parse(r.Item2),S=parse(r.Item3)}).ToList();if(values.Any(v=>v.H<=0||v.S<0))throw new InvalidOperationException("洞高须大于零，洞底高度不能为负。");
                bool changed=false;foreach(var value in values)foreach(var item in value.Items){if(value.H.HasValue&&item.Height!=value.H){item.Height=value.H;item.Reviewed=false;changed=true;}if(value.S.HasValue&&item.Sill!=value.S){item.Sill=value.S;item.Reviewed=false;changed=true;}}
                if(changed){active.InventoryReviewed=false;Invalidate();selected=null;SelectItem(null);ScheduleRecovery();}
            };
            save.Click+=(sender,args)=>{try{storeSizes();SelectItem(null);feedback.Text="已应用，可继续补充其他编号；完成后返回图纸核对。";status.Text=feedback.Text;}catch(Exception ex){feedback.Text=ex.Message;}};
            WorkflowUi.Apply(dialog);return dialog;
        }
        private void NextIssue()
        {
            if(active==null)return;
            int nextIndex=project.Items.IndexOf(selected)+1;
            var next=project.Items.Skip(nextIndex).Concat(project.Items.Take(nextIndex)).FirstOrDefault(x=>
                x.SourceId==active.Id&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)&&ArchitecturalTopology.NeedsAttention(x,project.Items));
            if(next!=null)FocusReviewItem(next);
            else
            {
                SelectItem(null);
                if(canvas.ActualWidth>120 && canvas.ActualHeight>120)Fit(true);
                status.Text=OtherPendingFloor()==null?"本层没有待核项。":"本层已核对，可继续核对下一层。";
            }
        }
        private void SelectItem(ArchitecturalItem x)
        {SelectReviewItem(x,true);}

        private void SelectReviewItem(ArchitecturalItem x,bool rememberCurrent)
        {
            StoreEditor();
            if(rememberCurrent&&selected!=x)RememberReviewItem();
            mode="inspect";polygon.Clear();hoverSnap=null;selected=x;label=height=sill=doorBase=thickness=evidence=null;itemKind=null;excluded=null;
            if(x==null){BuildReviewTools();Draw();return;}
            right.Children.Clear();
            BuildObjectHeading(x);
            right.Children.Add(ReviewText("对象类别",ReviewMuted));
            itemKind=new ComboBox{ItemsSource=ArchitecturalWorkflow.Kinds,SelectedItem=x.Kind,Margin=new Thickness(0,8,0,0)};right.Children.Add(itemKind);
            itemKind.SelectionChanged+=(s,e)=>{if(mode=="inspect")primary.Content=ReviewAction();};
            label=Field("名称 / 用途",x.Label);
            if(new[]{"墙体","待核墙线","楼板区域","屋面区域","平台区域"}.Contains(x.Kind))thickness=Field("厚度（mm，未知可留空）",N(x.Thickness));
            if(x.Kind=="墙体"||x.Kind=="门窗洞口")height=Field("高度（mm，未知可留空）",N(x.Height));
            if(x.Kind=="门窗洞口"&&!ArchitecturalTopology.IsDoor(x))sill=Field("窗台高度（mm，未知可留空）",N(x.Sill));
            if(ArchitecturalTopology.IsDoor(x)){doorBase=Field("门洞底相对本层结构底标高 mm（通常为 0）",N(x.OpeningBaseOffset));Note("门洞宽度取平面实测。洞底有抬高时填写明确偏移；同编号批量洞高不会覆盖各洞底偏移。");}
            try{var g=ArchitecturalWorkflow.Points(x.Coordinates);if(g.Length==4)Note("平面长度："+Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2)).ToString("0.##")+" mm");}catch{}

            if(x.Kind=="门窗洞口")
            {
                ActionButton(right,"从图纸识别 / 拾取尺寸",()=>PickOpeningDimensions(new List<ArchitecturalItem>{x}));
                var parent=project.Items.FirstOrDefault(w=>w.Id==x.ParentId);Note("所属墙："+(parent?.Label??"待指定"));
                var hostIssue=ArchitecturalTopology.OpeningHostIssue(x,project.Items);
                if(parent!=null&&hostIssue!=null)Note(hostIssue);
                ActionButton(right,"在图上点选所属墙",()=>{parentTarget=selected;mode="parent";status.Text="点选覆盖洞口的同向墙体。墙在洞口处断开时，可点同厚共线的任一侧墙段。";});
            }
            ActionButton(right,"在图上重画几何",()=>{drawKind=selected.Kind;polygon.Clear();mode=drawKind=="墙体"||drawKind=="待核墙线"||drawKind=="轴网"||drawKind=="门窗洞口"?"editline":"editpolygon";status.Text="重新点选端点或顶点；多边形完成后点击“结束绘制”。";});
            
            evidence=Field("来源与修改记录",x.Evidence);evidence.TextWrapping=TextWrapping.Wrap;evidence.AcceptsReturn=true;
            evidence.Height=54;evidence.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            excluded=new CheckBox{Content="排除该对象",IsChecked=x.Excluded,Margin=new Thickness(0,10,0,6)};
            if(x.Kind!="待核墙线" || x.Excluded)right.Children.Add(excluded);
            excluded.Checked+=(s,e)=>{if(mode=="inspect")primary.Content=ReviewAction();};
            excluded.Unchecked+=(s,e)=>{if(mode=="inspect")primary.Content=ReviewAction();};
            AddDrawingCommands();
            Draw();
        }
        private void ConfirmSelected()
        {
            StoreEditor();
            if(string.IsNullOrWhiteSpace(selected.Evidence))
                selected.Evidence=selected.Excluded?"平面核对中选择排除。":"平面核对中确认"+selected.Kind+"。";
            bool retainWall=selected.Kind=="待核墙线"&&!selected.Excluded;
            if(retainWall)selected.Kind="墙体";
            var errors=ArchitecturalWorkflow.Validate(project).Where(e=>e.StartsWith(selected.Id+"：")&&!e.Contains("待核对")).ToList();
            if(retainWall&&errors.Count>0)selected.Kind="待核墙线";
            if(errors.Count>0)throw new InvalidOperationException(Friendly(string.Join("\n",errors)));
            if(retainWall)
            {
                const string pendingWallLabel="待核墙线 ";
                if(selected.Label?.StartsWith(pendingWallLabel,StringComparison.Ordinal)==true&&int.TryParse(selected.Label.Substring(pendingWallLabel.Length),out _))
                    selected.Label="墙 "+selected.Label.Substring(pendingWallLabel.Length);
                selected.Evidence+="\n用户对照原图确认保留为墙体。";
                active.InventoryReviewed=false;
            }
            selected.RecognitionIssue=null;selected.Reviewed=true;label=null;Invalidate();NextIssue();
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
            var parsedBase=doorBase==null?(double?)selected.OpeningBaseOffset:Parse(doorBase);if(!parsedBase.HasValue)throw new InvalidOperationException("请填写门洞底偏移，按本层结构底标高时填 0。");double baseOffset=parsedBase.Value;
            if(h<=0||si<0||th<=0||baseOffset<0)throw new InvalidOperationException("厚度、高度须为正数；窗台高度不能为负。");
            string kind=(string)itemKind.SelectedItem;
            bool changed=selected.Label!=label.Text||selected.Kind!=kind||selected.Height!=h||selected.Sill!=si||selected.OpeningBaseOffset!=baseOffset||selected.Thickness!=th||selected.Evidence!=evidence.Text||selected.Excluded!=(excluded.IsChecked==true);
            if(!changed)return;
            if(ArchitecturalTopology.IsDoor(selected))selected.OpeningType="Door";selected.Label=label.Text;selected.Kind=kind;selected.Height=h;selected.Sill=si;selected.OpeningBaseOffset=baseOffset;selected.Thickness=th;selected.Evidence=evidence.Text;selected.Excluded=excluded.IsChecked==true;selected.Reviewed=false;Invalidate();
        }
        private void Invalidate(){project.ArchitectureStamp=null;project.ArrangementStamp=null;RefreshFloors();}
        private void CompleteInventory()
        {
            if(active==null)return;
            WorkflowWindows.ShowChild(this,BuildInventoryWindow());
        }
        private Window BuildInventoryWindow()
        {
            var box=new Window{Title=active.FloorName+" · 完整性清单",Width=720,Height=680,MinWidth=620,MinHeight=460,Owner=IsVisible?this:null,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);
            var root=new DockPanel{Margin=new Thickness(20),Background=Brushes.White};box.Content=root;
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};footer.Children.Add(feedback);
            var buttons=new WrapPanel();footer.Children.Add(buttons);
            var panel=new StackPanel();root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            panel.Children.Add(new TextBlock{Text="逐类核对。依据可填写对应图纸、要素或特殊要求；不适用项说明原因。待补充内容可保存草稿，不能作为已完成交接。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
            var rows=new List<Tuple<string,ComboBox,TextBox>>();
            foreach(var category in ArchitecturalWorkflow.InventoryCategories)
            {
                var old=active.Inventory?.FirstOrDefault(x=>x!=null&&x.Category==category);
                panel.Children.Add(new TextBlock{Text=category,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,4)});
                var state=new ComboBox{ItemsSource=new[]{"待核对","待补充","已核对","不适用"},SelectedItem=old?.State??"待核对"};panel.Children.Add(state);
                var note=new TextBox{Text=old?.Note??"",AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=44,Margin=new Thickness(0,6,0,0),ToolTip="填写图纸依据、特殊要求或不适用原因"};panel.Children.Add(note);rows.Add(Tuple.Create(category,state,note));
            }
            Action<bool> commit=complete=>{
                var entries=rows.Select(r=>new FloorInventoryEntry{Category=r.Item1,State=r.Item2.SelectedItem as string,Note=r.Item3.Text.Trim()}).ToList();
                if(complete&&!ArchitecturalWorkflow.InventoryComplete(entries)){feedback.Text="请完成所有类别核对，并填写依据或不适用原因；也可先保存草稿。";return;}
                active.Inventory=entries;active.InventoryReviewed=complete;Invalidate();box.Close();RefreshFloors();Draw();status.Text=complete?"本层完整性清单已完成。":"清单草稿已保留，请保存项目。";
            };
            var draft=new Button{Content="保留草稿",Margin=new Thickness(0,0,8,0)};draft.Click+=(s,e)=>commit(false);buttons.Children.Add(draft);
            var finish=new Button{Content="完成本层清单"};WorkflowUi.Primary(finish);finish.Click+=(s,e)=>commit(true);buttons.Children.Add(finish);return box;
        }
        private void BeginAdd(string kind)
        {
            if(active==null||!active.BaseX.HasValue||!active.BaseY.HasValue)throw new InvalidOperationException("请先选择已确定基点的楼层。");
            StoreEditor();SelectItem(null);drawKind=kind;polygon.Clear();mode=kind=="门窗洞口"||kind=="墙体"?"line":"polygon";
            status.Text=kind=="门窗洞口"?"沿墙中心线点选洞口两端，完成后填写洞高。":
                kind=="墙体"?"依次点选墙体中心线的两个端点。":"依次点选"+kind+"的边界顶点，再点“完成当前绘制”。";
        }
        private void FinishDrawing()
        {
            if(!new[]{"line","polygon","editline","editpolygon","rectangle","regionPreview"}.Contains(mode))throw new InvalidOperationException("请先选择补画或重画操作。");
            bool edit=mode.StartsWith("edit"),line=mode=="line"||mode=="editline";
            if(mode=="rectangle"&&polygon.Count<4)throw new InvalidOperationException("请在图上点选矩形的第二个对角点；按 Backspace 可撤回上一点。");
            if(!line&&polygon.Count>3&&(polygon[0]-polygon[polygon.Count-1]).Length<0.000001)polygon.RemoveAt(polygon.Count-1);
            if(polygon.Count<(line?2:3))throw new InvalidOperationException(line?"请点选两个端点。":"请至少点选三个边界顶点。");
            string coordinates=string.Join(";",polygon.Select(p=>(p.X-active.BaseX.Value).ToString("R",CultureInfo.InvariantCulture)+","+(p.Y-active.BaseY.Value).ToString("R",CultureInfo.InvariantCulture)));
            var x=edit?selected:new ArchitecturalItem{SourceId=active.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(active),Kind=drawKind,Label=drawKind+" "+(project.Items.Count(a=>a.SourceId==active.Id&&a.Kind==drawKind)+1),Evidence=mode=="regionPreview"?"按逻辑墙中心线闭合区域生成板区；实际构件板边、洞口和用途待核。":"根据原图点选补充，尺寸与用途待核"};
            if(edit&&drawKind=="门窗洞口")ArchitecturalTopology.RedrawOpening(project.Items,x,coordinates);
            else{x.Coordinates=coordinates;x.Reviewed=false;}
            if(!edit&&drawKind=="门窗洞口")ArchitecturalTopology.AttachDoor(active,project.Items,x);
            else if(!edit)project.Items.Add(x);
            active.InventoryReviewed=false;Invalidate();polygon.Clear();mode="inspect";SelectItem(x);
            status.Text=edit&&drawKind=="门窗洞口"?(x.ParentId==null?"洞口已重画，未找到唯一匹配的墙。请点选所属墙，或核对两侧墙段。":"洞口已重画并关联所属墙，请核对。"):
                edit?"已修改当前对象，请核对。":"已新增 "+x.Label+"；本层已有 "+project.Items.Count(a=>a.SourceId==active.Id&&!a.Excluded&&ArrangementEngine.IsArea(a.Kind))+" 个板区。可以继续新增，已画区域保留显示。";
        }
        private void StoreDraft()
        {
            if(step!=1||sheet==null)return;
            if(CurrentScopeUnchanged())
            {
                if(project.WizardDraft?.Id==active.Id)project.WizardDraft=null;
                return;
            }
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
            if(string.IsNullOrWhiteSpace(projectPath)){var d=new SaveFileDialog{Filter="项目记录 (*.json)|*.json",FileName="建筑与结构项目.json"};if(d.ShowDialog()!=true)return;projectPath=d.FileName;}
            project.WizardSession=InteractionState();WorkflowProjectFiles.Save(project,projectPath);status.Text="进度已保存，楼层范围与底图线稿会自动恢复。";
        }
        private void Load()
        {
            var d=new OpenFileDialog{Filter="项目记录 (*.json)|*.json"};if(d.ShowDialog()!=true)return;
            LoadPath(d.FileName);
        }
        private void LoadPath(string path)
        {
            if(new FileInfo(path).Length>64*1024*1024)throw new InvalidOperationException("记录文件过大，请检查内容。");
            var p=JsonConvert.DeserializeObject<ArchitecturalProject>(File.ReadAllText(path),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None,MaxDepth=64});
            if(p==null||p.Version!=1||p.Sources==null||p.Items==null||p.Choices==null||p.Sources.Any(x=>x==null)||p.Items.Any(x=>x==null)||p.Choices.Any(x=>x==null))throw new InvalidOperationException("项目记录无效。");
            if(p.Sources.Any(s=>!ArchitecturalWorkflow.ValidScope(s.Scope)||(s.BaseX.HasValue&&!StructuralLayoutWorkflow.Finite(s.BaseX.Value))||(s.BaseY.HasValue&&!StructuralLayoutWorkflow.Finite(s.BaseY.Value))) ||
                (p.WizardDraft!=null&&(!ArchitecturalWorkflow.ValidScope(p.WizardDraft.Scope)||(p.WizardDraft.BaseX.HasValue&&!StructuralLayoutWorkflow.Finite(p.WizardDraft.BaseX.Value))||(p.WizardDraft.BaseY.HasValue&&!StructuralLayoutWorkflow.Finite(p.WizardDraft.BaseY.Value)))))
                throw new InvalidOperationException("记录中的楼层范围或基点无效。");
            p.Drawings=p.Drawings??new List<DrawingSheet>();
            if(p.Drawings.Any(x=>x==null||x.Lines==null||x.Labels==null||x.Labels.Any(t=>t==null||!StructuralLayoutWorkflow.Finite(t.X)||!StructuralLayoutWorkflow.Finite(t.Y))||x.Lines.Any(l=>l==null||!new[]{l.X1,l.Y1,l.X2,l.Y2}.All(StructuralLayoutWorkflow.Finite))))throw new InvalidOperationException("底图线稿无效。");
            pageDrafts.Clear();reviewHistory.Clear();undoArchitecture.Clear();redoArchitecture.Clear();project=p;projectPath=path;WorkflowProjectFiles.Remember(project,projectPath);sessions.Clear();active=project.Sources.FirstOrDefault(s=>s.DrawingRole=="平面");sheet=project.Drawings.FirstOrDefault();selected=null;label=null;
            RefreshFloors();if(active!=null)SelectFloor(active);else{ShowStep(0);Fit(false);}RestoreDraft();RestoreInteraction(project.WizardSession);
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
        private bool PointMode {get{return new[]{"base","line","polygon","editline","editpolygon","rectangle"}.Contains(mode);}}
        private PrecisionPoint Capture(Point p)
        {
            snapCandidates=DrawingPrecision.SnapCandidates(snapLines,p.X,p.Y,8/scale,captureIntersections.IsChecked==true,captureEndpoints.IsChecked==true);
            if(snapCandidates.Count==0)return null;
            return snapCandidates[snapChoice%snapCandidates.Count];
        }
        private void RebuildCapture()
        {
            snapLines=new List<DrawingStroke>();string source=onePickSource??snapSource.SelectedItem as string??"全部底图";
            // Base-point picking follows the chosen capture source, including arbitrary CAD layers.
            bool axis=source=="仅轴网",mixed=source=="轴网、墙边与板边";
            Func<string,bool> isAxis=layer=>DrawingPrecision.AxisLayer(layer)||(!string.IsNullOrEmpty(axisLayerOverride)&&Same(layer,axisLayerOverride));
            Func<string,bool> isWall=layer=>DrawingPrecision.WallLayer(layer)||(!string.IsNullOrEmpty(wallLayerOverride)&&Same(layer,wallLayerOverride));
            if(sheet!=null)snapLines.AddRange(sheet.Lines.Where(l=>axis?isAxis(l.Layer):(allBackground.IsChecked==true||source=="全部底图"||(mixed&&isAxis(l.Layer))||(source!="墙中心与已画板边"&&isWall(l.Layer)))));
            if(active!=null)foreach(var x in project.Items.Where(x=>x.SourceId==active.Id&&!x.Excluded&&
                ((x.Kind=="轴网"&&(axis||mixed||source=="全部底图"))||(!axis&&(ArrangementEngine.IsArea(x.Kind)||x.Kind=="楼板洞口"||(source=="墙中心与已画板边"&&x.Kind=="墙体"))))))
                try{var points=GlobalPoints(x);for(int i=1;i<points.Count;i++)snapLines.Add(new DrawingStroke{X1=points[i-1].X,Y1=points[i-1].Y,X2=points[i].X,Y2=points[i].Y,Layer=x.Kind+" · "+x.Label});}catch{}
            if(!axis)for(int i=1;i<polygon.Count;i++)snapLines.Add(new DrawingStroke{X1=polygon[i-1].X,Y1=polygon[i-1].Y,X2=polygon[i].X,Y2=polygon[i].Y,Layer="当前绘制"});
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
                var note=new TextBlock{Text=hoverSnap.Kind+" · "+string.Join(" / ",hoverSnap.Sources.Take(3))+"\n"+(snapChoice%snapCandidates.Count+1)+"/"+snapCandidates.Count+" · Tab 切换\n"+hoverSnap.X.ToString("0.##")+", "+hoverSnap.Y.ToString("0.##")+" mm",Foreground=brush,Background=Brushes.White,Padding=new Thickness(3)};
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
                if(mode=="region"||mode=="regionPreview"){PickRegion(p);return;}
                if(PointMode)
                {
                    hoverSnap=Capture(p);cursor=p;
                    if(hoverSnap==null&&requireCapture.IsChecked==true){status.Text="未捕捉到交点或端点，未落点。请放大或调整捕捉来源；需要自由点时取消“必须捕捉”。";PaintCapture();return;}
                    if(hoverSnap!=null&&snapCandidates.Count>1&&!snapExplicit&&Math.Abs(snapCandidates[1].Distance-snapCandidates[0].Distance)*scale<2){status.Text="附近有多个接近的捕捉点，按 Tab 选定后落点，或放大图纸。";PaintCapture();return;}
                    if(hoverSnap!=null)p=new Point(hoverSnap.X,hoverSnap.Y);onePickSource=null;
                }
                if(mode=="scope"){dragStart=p;canvas.CaptureMouse();return;}
                if(mode=="base"){basePoint=p;mode="inspect";status.Text="已指定基点。";Draw();return;}
                if(new[]{"line","polygon","editline","editpolygon","rectangle"}.Contains(mode)){
                    AddDrawingPoint(p);return;}
                if(mode=="parent")
                {
                    var wall=HitWall(e.GetPosition(canvas),out bool ambiguous);
                    if(wall==null){status.Text=ambiguous?"附近有多道墙，请放大后点击目标墙的独立墙段。":"请在当前楼层点选墙体的蓝色墙段。";return;}
                    if(parentTarget==null||!ArchitecturalTopology.SetOpeningWall(project.Items,parentTarget,wall))
                    {status.Text="所选墙与洞口方向、位置或范围不匹配，或墙段不唯一。请核对洞口两端，或选择对应墙体。";return;}
                    active.InventoryReviewed=false;Invalidate();SelectItem(parentTarget);status.Text="已关联所属墙，请核对后确认洞口。";return;
                }
                if(step==2)SelectItem(Hit(e.GetPosition(canvas)));
            });
        }
        private void Move(object sender,MouseEventArgs e)
        {
            var p=e.GetPosition(canvas);
            if(PointMode&&!panning&&!dragStart.HasValue)
            {if(!cursor.HasValue||(Screen(cursor.Value)-p).Length>2){snapChoice=0;snapExplicit=false;}cursor=World(p);hoverSnap=Capture(cursor.Value);PaintCapture();}
            if(panning){offsetX+=p.X-dragLast.X;offsetY+=p.Y-dragLast.Y;dragLast=p;Draw();return;}
            if(dragStart.HasValue){var q=World(p);scope=new[]{Math.Min(q.X,dragStart.Value.X),Math.Min(q.Y,dragStart.Value.Y),Math.Max(q.X,dragStart.Value.X),Math.Max(q.Y,dragStart.Value.Y)};Draw();}
        }
        private void Up(object sender,MouseButtonEventArgs e)
        {
            if(!dragStart.HasValue)return;dragStart=null;canvas.ReleaseMouseCapture();mode="inspect";
            if(scope==null||scope[2]-scope[0]<1||scope[3]-scope[1]<1){scope=null;status.Text="范围太小，请重新框选。";}
            else {basePoint=null;mode="base";status.Text="点选各层共用的轴网交点。";}Draw();
        }
        private ArchitecturalItem Hit(Point p)
        {
            if(active==null||!active.BaseX.HasValue||!active.BaseY.HasValue)return null;
            ArchitecturalItem best=null;double distance=9;
            foreach(var x in project.Items.Where(x=>x.SourceId==active.Id))
                try{var pts=GlobalPoints(x);for(int i=1;i<pts.Count;i++){double d=Distance(p,Screen(pts[i-1]),Screen(pts[i]));if(d<distance){distance=d;best=x;}}}catch{}
            return best;
        }
        private ArchitecturalItem HitWall(Point p,out bool ambiguous)
        {
            ambiguous=false;
            var hits=new List<KeyValuePair<ArchitecturalItem,double>>();
            foreach(var wall in project.Items.Where(w=>w.SourceId==active.Id&&w.Kind=="墙体"&&!w.Excluded))
            {
                List<Point> points;
                try{points=GlobalPoints(wall);}catch(InvalidOperationException){continue;}
                if(points.Count!=2)continue;
                double distance=Distance(p,Screen(points[0]),Screen(points[1]));
                if(distance<=Math.Max(9,wall.Thickness.GetValueOrDefault()*scale/2+2))
                    hits.Add(new KeyValuePair<ArchitecturalItem,double>(wall,distance));
            }
            var closest=hits.OrderBy(h=>h.Value).Take(2).ToList();
            ambiguous=closest.Count==2&&closest[1].Value-closest[0].Value<1.5;
            return closest.Count==0||ambiguous?null:closest[0].Key;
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
        private int visibleDrawingLabels;
        private void Draw()
        {
            bool drawing=UpdateDrawingGuide();
            UpdateLayerStatus();
            previousReview.Visibility=step==2 && !drawing && active!=null && reviewHistory.TryGetValue(active.Id,out var visited) &&
                visited.Any(id=>id!=selected?.Id)?Visibility.Visible:Visibility.Collapsed;
            if(step==1)primary.Content=CurrentScopeUnchanged()?"继续核对本层":"识别本层";
            if(pickBase!=null)pickBase.IsEnabled=scope?.Length==4;
            if(scopeStatus!=null)scopeStatus.Text="范围："+(scope?.Length==4?"已框选":"未框选")+"　基点："+(basePoint.HasValue?"已点选":"未点选");
            if(step==2 && !drawing)primary.Content=ReviewAction();
            canvas.Children.Clear();visibleDrawingLabels=0;if(canvas.ActualWidth<10)return;
            if(sheet?.Lines.Count>0)
            {
                var geo=new StreamGeometry();using(var c=geo.Open())foreach(var l in sheet.Lines){var a=Screen(new Point(l.X1,l.Y1));var b=Screen(new Point(l.X2,l.Y2));c.BeginFigure(a,false,false);c.LineTo(b,true,false);}geo.Freeze();
                canvas.Children.Add(new System.Windows.Shapes.Path{Data=geo,Stroke=step==2?Brushes.LightGray:Brushes.SlateGray,StrokeThickness=0.7,IsHitTestVisible=false});
                if(showText.IsChecked==true)
                    visibleDrawingLabels=DrawingTextVisual.DrawSheet(canvas,sheet.Labels,scale,offsetX,offsetY);
                showText.ToolTip=sheet.Labels==null||sheet.Labels.Count==0?"图纸没有可用的文字对象。":
                    "图纸共 "+sheet.Labels.Count+" 条文字。缩小时避让重叠文字，放大后查看细节。";
            }
            if(scope?.Length==4)Poly(new[]{new Point(scope[0],scope[1]),new Point(scope[2],scope[1]),new Point(scope[2],scope[3]),new Point(scope[0],scope[3]),new Point(scope[0],scope[1])},Brushes.SteelBlue,1.5,step==1);
            if(basePoint.HasValue){var p=Screen(basePoint.Value);var dot=new Ellipse{Width=10,Height=10,Fill=Brushes.Crimson,IsHitTestVisible=false};Canvas.SetLeft(dot,p.X-5);Canvas.SetTop(dot,p.Y-5);canvas.Children.Add(dot);}
            if(step==2&&active!=null)foreach(var x in project.Items.Where(x=>x.SourceId==active.Id&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)).OrderBy(x=>ArrangementEngine.IsArea(x.Kind)?-1:x.Kind=="门窗洞口"?1:0))try
            {
                var points=GlobalPoints(x);bool issue=ArchitecturalTopology.NeedsAttention(x,project.Items);var color=x==selected?Brushes.Crimson:x.Excluded?Brushes.DarkGray:issue?Brushes.DarkOrange:Brushes.SteelBlue;
                double width=(x.Kind=="墙体"||x.Kind=="待核墙线")?Math.Max(2,(x.Thickness??100)*scale):2;
                if(x.Kind=="门窗洞口"&&!x.Excluded&&!issue){var parent=project.Items.FirstOrDefault(w=>w.Id==x.ParentId);Poly(points,Brushes.White,Math.Max(4,(parent?.Thickness??100)*scale+1),false,false);Poly(points,Brushes.Teal,2,false,false);}
                else if(ArrangementEngine.IsArea(x.Kind)){
                    Poly(points,x==selected?Brushes.Crimson:Brushes.SeaGreen,2.5,true,false);
                    var center=Screen(new Point(points.Take(points.Count-1).Average(p=>p.X),points.Take(points.Count-1).Average(p=>p.Y)));
                    var areaLabel=new TextBlock{Text=x.Label,Foreground=Brushes.DarkGreen,Background=Brushes.White,FontSize=12,IsHitTestVisible=false};Canvas.SetLeft(areaLabel,center.X);Canvas.SetTop(areaLabel,center.Y);canvas.Children.Add(areaLabel);
                }else Poly(points,color,x==selected?Math.Max(3.5,width):width,false,issue);
                if(x.Kind=="门窗洞口"&&points.Count>=2)DrawingTextVisual.Draw(canvas,new DrawingLabel{Text=x.Label,X=(points[0].X+points[1].X)/2,Y=(points[0].Y+points[1].Y)/2,Height=120},scale,offsetX,offsetY,issue?Brushes.DarkOrange:Brushes.Teal);
            }catch{}
            if(step==2 && active!=null)DrawReviewMarks();
            if(polygon.Count>0)Poly(polygon,Brushes.MediumVioletRed,2.5,true);
            var legend=new TextBlock{Text=sheet==null?"打开原图后，在这里框选楼层并核对识别结果。":"滚轮缩放 · 中键平移",Background=Brushes.White,Padding=new Thickness(8),Foreground=Brushes.DimGray,IsHitTestVisible=false};
            if(sheet!=null && showText.IsChecked==true)
                legend.Text+=(sheet.Labels?.Count??0)==0?"  ·  未读到图纸文字":
                    visibleDrawingLabels==0?"  ·  当前视野内无文字":"  ·  显示 "+visibleDrawingLabels+" 条文字";
            Canvas.SetLeft(legend,10);Canvas.SetTop(legend,10);canvas.Children.Add(legend);
            RebuildCapture();canvas.Children.Add(interaction);
            if(cursor.HasValue&&PointMode)hoverSnap=Capture(cursor.Value);PaintCapture();
        }
    }
}
