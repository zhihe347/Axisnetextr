using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using EBAPI.Core;
using GuiDB;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace Axisnetextr
{
    public sealed partial class ArrangementWorkbench : Window
    {
        private readonly ExternalCommandData data;
        private ArchitecturalProject project;
        private string projectPath;
        private readonly Stack<string> undoSchemes=new Stack<string>();
        private readonly Stack<string> redoSchemes=new Stack<string>();
        private ArrangementScheme scheme;
        private ArrangementMember selected;
        private readonly ComboBox schemes=new ComboBox{MinWidth=210,Margin=new Thickness(4)};
        private readonly ComboBox floors=new ComboBox{MinWidth=180,DisplayMemberPath="Name",Margin=new Thickness(4)};
        private readonly ListBox members=new ListBox{SelectionMode=SelectionMode.Extended};
        private readonly ListBox problems=new ListBox{MaxHeight=100,MinHeight=0};
        private static readonly Brush HighlightInk = new SolidColorBrush(Color.FromRgb(9,98,141));
        private static readonly Brush SupportInk = new SolidColorBrush(Color.FromRgb(0,116,113));
        private static readonly Brush ModelInk = new SolidColorBrush(Color.FromRgb(71,96,119));
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true,Focusable=true};
        private readonly StackPanel editor=new StackPanel{Margin=new Thickness(14)};
        private readonly StackPanel editorActions=new StackPanel{Margin=new Thickness(14,4,14,8)};
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
        private readonly TextBlock summary=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
        private readonly CheckBox overlay=new CheckBox{Content="叠加相邻楼层",Margin=new Thickness(10),VerticalAlignment=VerticalAlignment.Center};
        private readonly CheckBox showSlabThickness=new CheckBox{Content="显示板厚",Margin=new Thickness(10),VerticalAlignment=VerticalAlignment.Center};
        private TextBox name,thickness,coordinates,note;
        private ComboBox material,direction,grade;
        private CheckBox included,locked,reviewed;
        private bool binding;
        private Action saveConstruction;
        private double scale=1,ox=30,oy=30;
        private Point? pan;
        private string action;
        private ArrangementFloor Floor {get{return floors.SelectedItem as ArrangementFloor;}}
        public ArrangementWorkbench(ExternalCommandData d,ArchitecturalProject sample=null)
        {
            WorkflowUi.Apply(this);
            data=d;project=sample??ArchitecturalWorkflowHost.Current(d.Document);if(project.Structure==null)project.Structure=new ArrangementWorkspace();
            projectPath=WorkflowProjectFiles.PathFor(project);Title="结构布置";Width=1340;Height=860;MinWidth=980;MinHeight=640;FontFamily=new FontFamily("Microsoft YaHei");FontSize=14;Background=Brushes.White;
            if(Application.Current!=null)Owner=Application.Current.MainWindow;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var root=new DockPanel{Margin=new Thickness(14),Background=Brushes.White};Content=root;
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            var bar = new WrapPanel {Margin=new Thickness(0,0,0,4)};
            top.Children.Add(bar);
            Button(bar,"楼层与参数",()=>{if(scheme==null)Generate();Conditions();},"settings");
            Button(bar,"生成布置",Generate,"layout");
    
            Button(bar,"检查结果",Handoff,"check");
            Button(bar,"保存项目",Save,"save");
            Button(bar,"撤销",UndoScheme,"undo");
            Button(bar,"重做",RedoScheme,"redo");
            var context=new WrapPanel();top.Children.Add(context);WorkflowUi.CommandBand(context,"方案").Children.Add(schemes);WorkflowUi.CommandBand(context,"楼层").Children.Add(floors);var viewTools=WorkflowUi.CommandBand(context,"视图");Button(viewTools,"全图",Fit,"fit");
            Button(viewTools,"整理本层轴网",()=>{Need();status.Text=ArrangementModelHost.RefreshGrid(data,project,scheme,Floor);},"layout");
            viewTools.Children.Add(overlay);viewTools.Children.Add(showSlabThickness);
            var tools=WorkflowUi.Group(top,"编辑与方案比较");
            var toolSection=(Expander)top.Children[top.Children.Count-1];toolSection.Content=null;toolSection.Content=new ScrollViewer{Content=tools,MaxHeight=140,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            var files=WorkflowUi.CommandBand(tools,"项目文件");Button(files,"返回建筑信息",()=>{if(data==null)return;Close();if(!IsVisible)new Cmd_ArchitecturalDrawingWizard().Execute(data);});Button(files,"打开项目",Load);Button(files,"另存为",()=>{var old=projectPath;projectPath=null;Save();if(projectPath==null)projectPath=old;});
            var edits=WorkflowUi.CommandBand(tools,"布置编辑");Button(edits,"批量参数",Batch);Button(edits,"合并选中墙",Merge);Button(edits,"沿 X 切板区",()=>BeginSplit("X"));Button(edits,"沿 Y 切板区",()=>BeginSplit("Y"));
            var alternatives=WorkflowUi.CommandBand(tools,"方案比较");Button(alternatives,"复制方案",()=>Copy(false));Button(alternatives,"方向备选",()=>Copy(true));Button(alternatives,"减墙候选",Reduced);Button(alternatives,"比较方案",Compare);
            var checks=WorkflowUi.CommandBand(tools,"检查工具");Button(checks,"检查板区",ReviewPartition,"review");Button(checks,"查看支承依据",Explain);Button(checks,"检查问题",RefreshIssues);AddReviewMenu(checks);
            var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var commands=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            Button(commands,"生成模型",Adopt,"layout");
            Button(commands,"进入构件划分",OpenSlicing,"next");
            WorkflowUi.Primary((Button)commands.Children[1]);
            WorkflowWindows.ViewButton(commands,this);
            WorkflowUi.Command(commands,"关闭",null,Close);
            bottom.Children.Add(summary);bottom.Children.Add(problems);
            var footer=new DockPanel{Margin=new Thickness(0,4,0,0)};
            DockPanel.SetDock(commands,Dock.Right);footer.Children.Add(commands);
            footer.Children.Add(new ScrollViewer{Content=status,MaxHeight=62,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            bottom.Children.Add(footer);
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(210)});grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(310)});root.Children.Add(grid);
            var left=new DockPanel();var listHeader=new StackPanel();DockPanel.SetDock(listHeader,Dock.Top);left.Children.Add(listHeader);
            listHeader.Children.Add(new TextBlock{Text="当前楼层构件",FontWeight=FontWeights.SemiBold,Margin=new Thickness(8)});
            Button(listHeader,"设置选中板区厚度",EditSelectedSlabThickness);
            left.Children.Add(members);grid.Children.Add(left);Grid.SetColumn(canvas,1);grid.Children.Add(canvas);
            var propertyArea=new DockPanel();DockPanel.SetDock(editorActions,Dock.Bottom);propertyArea.Children.Add(editorActions);var scroll=new ScrollViewer{Content=editor,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};propertyArea.Children.Add(scroll);Grid.SetColumn(propertyArea,2);grid.Children.Add(propertyArea);
            schemes.SelectionChanged+=(s,e)=>Run(()=>{if(binding)return;SaveEditor();scheme=schemes.SelectedItem as ArrangementScheme;project.Structure.SelectedId=scheme?.Id;BindFloors();});
            floors.SelectionChanged+=(s,e)=>Run(()=>{if(binding)return;SaveEditor();BindMembers();Fit();});
            members.SelectionChanged+=(s,e)=>Run(()=>{if(binding)return;SaveEditor();selected=members.SelectedItem as ArrangementMember;Edit();Draw();});
            overlay.Checked+=(s,e)=>Draw();overlay.Unchecked+=(s,e)=>Draw();showSlabThickness.Checked+=(s,e)=>Draw();showSlabThickness.Unchecked+=(s,e)=>Draw();canvas.SizeChanged+=(s,e)=>Fit();
            canvas.MouseWheel+=(s,e)=>{var q=e.GetPosition(canvas);double factor=e.Delta>0?1.15:1/1.15;scale*=factor;ox=q.X-(q.X-ox)*factor;oy=q.Y-(q.Y-oy)*factor;Draw();e.Handled=true;};
            canvas.MouseDown+=(s,e)=>Run(()=>Down(e));canvas.MouseMove+=(s,e)=>{if(pan.HasValue&&e.MiddleButton==MouseButtonState.Pressed){var q=e.GetPosition(canvas);ox+=q.X-pan.Value.X;oy+=q.Y-pan.Value.Y;pan=q;Draw();}};
            canvas.MouseUp+=(s,e)=>{pan=null;canvas.ReleaseMouseCapture();};PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){action=null;status.Text="已取消绘图操作。";}};
            problems.SelectionChanged+=(s,e)=>Run(()=>LocateIssue(problems.SelectedItem as ArrangementIssue));
            schemeRecoveryTimer.Tick+=(s,e)=>FlushSchemeRecovery();
            Closing+=(s,e)=>{try{SaveEditor();ScheduleSchemeRecovery();FlushSchemeRecovery();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);}catch(Exception ex){e.Cancel=true;MessageBox.Show(ex.Message,"请修正输入");}};
            BindSchemes();
            Loaded+=(s,e)=>{
                if(scheme==null && ArchitecturalWorkflow.ArchitectureCurrent(project))Run(Generate);
                RestoreWorkspaceView();
            };
            status.Text="蓝线为墙，绿色为板区，箭头为跨向。滚轮缩放，中键平移。";
        }
        private void LocateIssue(ArrangementIssue issue)
        {
            if(issue==null)return;SaveEditor();
            var f=scheme?.Floors.FirstOrDefault(x=>x.SourceId==issue.FloorId);if(f!=null)floors.SelectedItem=f;
            var m=scheme?.Members.FirstOrDefault(x=>x.Id==issue.MemberId);
            if(m==null){if(issue.Message.Contains("建筑")&&data!=null){Close();new Cmd_ArchitecturalDrawingWizard().Execute(data);}else Conditions();return;}
            members.SelectedItem=m;members.ScrollIntoView(m);selected=m;Edit();
            var g=ArrangementEngine.Geometry(scheme,m);var xs=g.Where((v,i)=>i%2==0).ToList();var ys=g.Where((v,i)=>i%2==1).ToList();
            scale=Math.Max(.0001,Math.Min((canvas.ActualWidth-100)/Math.Max(1200,xs.Max()-xs.Min()+600),(canvas.ActualHeight-100)/Math.Max(1200,ys.Max()-ys.Min()+600)));
            ox=canvas.ActualWidth/2-(xs.Max()+xs.Min())/2*scale;oy=canvas.ActualHeight/2+(ys.Max()+ys.Min())/2*scale;Draw();
            editor.BringIntoView();thickness?.Focus();status.Text="已定位："+issue.Message+" 可在右侧直接修改。";
        }
        private void Run(Action a){try{var old=project;var before=scheme==null?null:ArrangementEngine.Stamp(scheme);a();if(old==project&&before!=(scheme==null?null:ArrangementEngine.Stamp(scheme)))ScheduleSchemeRecovery();}catch(Exception ex){status.Text=ex.Message;status.ToolTip=ex.Message;
            var active=OwnedWindows.OfType<Window>().FirstOrDefault(w=>w.IsVisible&&w.IsActive);
            if(active!=null)MessageBox.Show(active,ex.Message,"结构布置");}}
        private void Button(Panel p,string text,Action a,string icon=null)
        {
            var b=new Button{Content=text,Padding=new Thickness(10,7,10,7),Margin=new Thickness(4),MinHeight=34};
            if(icon!=null)WorkflowUi.Icon(b,icon);
            if(text=="保存并同步建模楼层"||text=="应用修改并检查")WorkflowUi.Primary(b);
            b.Click+=(s,e)=>Run(()=>{
                bool track=new[]{"合并选中墙","应用修改并检查","应用到当前楼层","仅保存条件，暂不同步"}.Contains(text);
                var before=track&&scheme!=null?JsonConvert.SerializeObject(scheme):null;
                SaveEditor();a();
                if(before!=null&&before!=JsonConvert.SerializeObject(scheme))RememberScheme(before);
            });p.Children.Add(b);
        }
        private void UndoScheme()
        {
            Need();
            if(undoSchemes.Count==0){status.Text="没有可撤销的方案编辑。支持撤销重新布置、参数应用、合并墙与板区切分；已生成模型不在撤销范围内。";return;}
            var previous=JsonConvert.DeserializeObject<ArrangementScheme>(undoSchemes.Peek());
            if(previous.Id!=scheme.Id){status.Text="请切换到上次编辑的方案后再撤销。";return;}
            redoSchemes.Push(JsonConvert.SerializeObject(scheme));undoSchemes.Pop();int index=project.Structure.Schemes.FindIndex(x=>x.Id==scheme.Id);
            previous.ConfirmedStamp=null;project.Structure.Schemes[index]=previous;scheme=previous;selected=null;name=null;BindSchemes();status.Text="已撤销上次方案编辑；请重新核对。宿主模型未改变。";
        }
        private TextBox Field(Panel p,string caption,string value,bool multiline=false)
        {p.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,8,0,4),TextWrapping=TextWrapping.Wrap});var t=new TextBox{Text=value??"",Padding=new Thickness(6),MinHeight=32,AcceptsReturn=multiline,TextWrapping=TextWrapping.Wrap};if(multiline)t.MinHeight=65;p.Children.Add(t);return t;}
        private ComboBox Pick(Panel p,string caption,IEnumerable<string> options,string value)
        {p.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,8,0,4)});var b=new ComboBox{ItemsSource=options,SelectedItem=value,MinHeight=32};p.Children.Add(b);return b;}
        private void Need(){if(scheme==null)throw new InvalidOperationException("请先生成或选择候选方案。");}
        private void Adopt()
        {
            Need();var issues=ArrangementEngine.Check(project,scheme);if(issues.Any(e=>e.Blocking)){RefreshIssues();status.Text="请处理下方影响建模的问题。";return;}
            var layoutMembers=ArrangementEngine.LayoutMembers(project,scheme).ToList();
            string review="方案："+scheme.Name+"\n纳入 "+layoutMembers.Count(m=>m.Included&&m.Kind=="wall")+" 面墙、"+layoutMembers.Count(m=>m.Included&&m.Kind=="slab")+" 个板区。\n将匹配或创建建模楼层，并写入当前方案构件。";
            review+=project.Structure.Bindings.Count>0?"\n已有本项目模型；是否可替换由模型来源与变更检查确定。":"\n当前项目尚无已关联的生成模型。";
            if(data!=null)
            {
                var floorPlan=ArrangementEngine.PlanFloorSync(scheme,ArrangementModelHost.Floors(data.Document).Select(v=>new ArrangementHostFloor{Id=v.UniqueId,Name=v.ViewName,Bottom=v.BotLevel,Top=v.TopLevel}));
                review+="\n\n楼层变更：\n"+string.Join("\n",floorPlan.Select(f=>(f.ExistingId==null?"新建：":"复用：")+f.Name+"，"+f.Bottom+" ～ "+f.Top+" mm"));
            }
            if(layoutMembers.Any(m=>m.OpeningOffsets?.Count>0))
                review+="\n\n本次模型采用调整后的洞口位置，原建筑底图保留。请核对门窗使用空间及墙板连接。";
            if(MessageBox.Show(this,review,"生成结构模型",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            foreach(var m in layoutMembers){m.Reviewed=true;if(string.IsNullOrWhiteSpace(m.Note))m.Note="随方案确认生成模型。";}
            if(!string.IsNullOrWhiteSpace(scheme.AdjustmentNote))scheme.AdjustmentsAccepted=true;
            if(data!=null)ArrangementModelHost.SynchronizeFloors(data.Document,scheme);
            // Adoption updates the selected member's review and note. Refresh the
            // controls before any closing/selection handler can write stale values back.
            Edit();
            Confirm();Build();
        }
        private void Handoff()
        {
            Need();var box=Dialog("检查与后续交接",780);var p=(StackPanel)((ScrollViewer)box.Content).Content;
            var issues=ArrangementEngine.Check(project,scheme);
            var stages=new DataGrid{ItemsSource=ArrangementEngine.Stages(project,scheme),IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,MinHeight=240,MaxHeight=360};
            foreach(var c in new[]{new[]{"阶段","Stage"},new[]{"状态","Status"},new[]{"依据与待办","Detail"}})stages.Columns.Add(new DataGridTextColumn{Header=c[0],Binding=new System.Windows.Data.Binding(c[1]),MinWidth=160,Width=new DataGridLength(c[1]=="Detail"?3:1,DataGridLengthUnitType.Star)});p.Children.Add(stages);
            p.Children.Add(new TextBlock{Text="当前阶段："+(issues.Any(x=>x.Blocking)?"存在建模前必须处理的问题":"几何与建模参数检查未发现阻断项"),FontSize=19,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
            foreach(var issue in issues)p.Children.Add(new TextBlock{Text=issue.ToString(),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});
            p.Children.Add(new TextBlock{Text="建筑交接记录 · 特殊要求仍须落实到方案",FontSize=18,Margin=new Thickness(0,20,0,8)});
            foreach(var source in project.Sources.Where(x=>x.DrawingRole=="平面"))
            {
                p.Children.Add(new TextBlock{Text=source.FloorName,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,4)});
                if(source.Inventory==null||source.Inventory.Count==0)p.Children.Add(new TextBlock{Text="旧记录仅有文字核对依据："+source.Evidence,TextWrapping=TextWrapping.Wrap});
                else foreach(var item in source.Inventory.Where(x=>x!=null))p.Children.Add(new TextBlock{Text=item.Category+" · "+item.State+"："+item.Note,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)});
            }
            p.Children.Add(new TextBlock{Text="后续阶段待核定\n构件划分：实际分块、拼缝、运输与吊装限制。\n连接设计：节点形式、安装空间与接缝传力。\n结构计算：荷载、边界、连接假定及计算结果。\n配筋与生产：有效内力、构造及生产条件。\n这些状态尚未由下游模块回传；不能根据本页几何检查判定完成。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,20,0,0)});
            WorkflowWindows.ShowChild(this,box);
        }
        private void Explain()
        {
            Need();var box=Dialog("布置依据 · 可以核对什么",780);var panel=(StackPanel)((ScrollViewer)box.Content).Content;
            panel.Children.Add(new TextBlock{Text="当前是几何布置建议。以下逐层列出实际支承、跨度和未解决问题；没有给出承载力通过结论。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
            panel.Children.Add(new TextBlock{Text=scheme.IntegralWallPanels?"支承体系：整体预制墙板。门窗洞顶低于板底时，洞顶连续墙体计入支承，不要求另设独立过梁。":"支承体系：未采用整体墙板，墙洞投影不计入支承。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
            foreach(var f in scheme.Floors)
            {
                panel.Children.Add(new TextBlock{Text=f.Name,FontSize=20,FontWeight=FontWeights.Bold,Margin=new Thickness(0,12,0,6)});
                foreach(var slab in ArrangementEngine.LayoutMembers(project,scheme).Where(m=>m.FloorId==f.SourceId&&m.Kind=="slab"&&m.Included))
                {
                    var support=ArrangementEngine.Supports(project,scheme,slab,slab.Direction);var g=ArrangementEngine.Geometry(scheme,slab);int axis=slab.Direction=="X"?0:1;
                    string span=g.Length==8?(g.Where((v,i)=>i%2==axis).Max()-g.Where((v,i)=>i%2==axis).Min()).ToString("0.##")+" mm":"未确定";
                    string supportLocation=slab.CantileverDirection==null?"两侧墙板":"悬挑根边墙板";
                    panel.Children.Add(new TextBlock{Text=slab.Name+"：跨度方向 "+(slab.Direction??"未定")+"，几何跨度 "+span+"\n支承墙："+string.Join("、",support.WallIds.Select(id=>scheme.Members.First(m=>m.Id==id).Name))+"\n"+(support.Complete?supportLocation+"在支承标高处几何连续；还需承载及连接验证。":support.CandidateComplete?"整体墙板支承路线已匹配，待补洞口尺寸后确认；无需重画板区。":"支承不完整，不能据此采用。"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,12)});
                }
                string excluded=string.Join("、",ArrangementEngine.LayoutMembers(project,scheme).Where(m=>m.FloorId==f.SourceId&&!m.Included).Select(m=>m.Name));if(excluded.Length>0)panel.Children.Add(new TextBlock{Text="未纳入："+excluded,TextWrapping=TextWrapping.Wrap});
            }
            foreach(var issue in ArrangementEngine.Check(project,scheme))panel.Children.Add(new TextBlock{Text=issue.ToString(),TextWrapping=TextWrapping.Wrap,Foreground=Brushes.DarkOrange,Margin=new Thickness(0,4,0,4)});
            WorkflowWindows.ShowChild(this,box);
        }
        private void BindSchemes()
        {binding=true;schemes.ItemsSource=null;schemes.ItemsSource=project.Structure.Schemes;scheme=project.Structure.Schemes.FirstOrDefault(x=>x.Id==project.Structure.SelectedId)??project.Structure.Schemes.FirstOrDefault();schemes.SelectedItem=scheme;project.Structure.SelectedId=scheme?.Id;binding=false;BindFloors();}
        private void BindFloors()
        {binding=true;var id=Floor?.SourceId;floors.ItemsSource=null;floors.ItemsSource=scheme?.Floors;floors.SelectedItem=scheme?.Floors.FirstOrDefault(x=>x.SourceId==id)??scheme?.Floors.FirstOrDefault();binding=false;BindMembers();RefreshIssues();Fit();}
        private void BindMembers()
        {binding=true;var id=selected?.Id;var visible=scheme==null?null:ArrangementEngine.LayoutMembers(project,scheme).Where(m=>m.FloorId==Floor?.SourceId).ToList();members.ItemsSource=null;members.ItemsSource=visible;selected=visible?.FirstOrDefault(m=>m.Id==id);members.SelectedItem=selected;binding=false;Edit();}
        private void Edit()
        {
            if(scheme!=null&&scheme.InputStamp==ArchitecturalWorkflow.Stamp(project)&&ArrangementEngine.RefreshAutomaticDirections(project,scheme)>0)ScheduleSchemeRecovery();
            editor.Children.Clear();editorActions.Children.Clear();name=null;saveConstruction=null;if(selected==null){editor.Children.Add(new TextBlock{Text="点击图上的墙或板区查看属性。也可在左侧按 Ctrl 多选墙，再合并为逻辑墙。",TextWrapping=TextWrapping.Wrap});return;}
            editor.Children.Add(new TextBlock{Text=selected.Kind=="wall"?"结构墙":"结构板区",FontSize=19,FontWeight=FontWeights.SemiBold});
            name=Field(editor,"名称",selected.Name);included=new CheckBox{Content="纳入结构方案",IsChecked=selected.Included,Margin=new Thickness(0,10,0,6)};editor.Children.Add(included);
            locked=new CheckBox{Content="锁定几何及候选调整",IsChecked=selected.Locked};editor.Children.Add(locked);
            thickness=Field(editor,selected.Kind=="slab"?"本板区厚度 mm":"结构厚度 mm（独立于建筑识别值）",N(selected.Thickness));
            thickness.IsReadOnly=selected.Kind=="slab"&&selected.Locked;
            if(selected.Kind=="wall")
            {
                editor.Children.Add(new TextBlock{Text="搭接、企口和屋面收口在构件划分中按层设置。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10),Foreground=Brushes.DimGray});
            }
            material=Pick(editor,"材料等级",Enum.GetNames(typeof(ConcreteStrength)),selected.Material);
            grade=null;direction=null;if(selected.Kind=="wall")grade=Pick(editor,"抗震等级（需有设计依据）",new[]{"1","2","3","4"},selected.SeismicGrade?.ToString());
            var detail=WorkflowUi.Group(editor,"高级 · 坐标与逐项记录");coordinates=Field(detail,"本层坐标 mm · x,y; x,y",selected.Coordinates,true);coordinates.IsReadOnly=selected.Locked;
            note=Field(detail,"选择或排除依据",selected.Note,true);reviewed=new CheckBox{Content="已核对本对象",IsChecked=selected.Reviewed,Margin=new Thickness(0,10,0,6)};detail.Children.Add(reviewed);
            thickness.TextChanged+=(s,e)=>reviewed.IsChecked=false;coordinates.TextChanged+=(s,e)=>reviewed.IsChecked=false;
            material.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;if(grade!=null)grade.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;if(direction!=null)direction.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;
            included.Checked+=(s,e)=>reviewed.IsChecked=false;included.Unchecked+=(s,e)=>reviewed.IsChecked=false;
            EngineeringEditor();
            Button(editorActions,"应用修改并检查",()=>{SaveEditor();BindMembers();RefreshIssues();Draw();});
            if(selected.Kind=="wall")foreach(var opening in ArrangementEngine.Openings(project,selected))
            {
                var target=project.Items.Single(o=>o.Id==opening.Id);
                string offset="";
                if(selected.OpeningOffsets!=null && selected.OpeningOffsets.TryGetValue(target.Id,out var shift))
                    offset="   "+PlacementEdit.DeltaText(shift[0],shift[1]);
                editor.Children.Add(new TextBlock{Text="洞口 · "+target.Label+offset,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,0)});
                var openingHeight=Field(editor,"洞高 mm",N(target.Height));var openingSill=Field(editor,ArchitecturalTopology.IsDoor(target)?"门洞底相对本层结构底标高 mm":"窗台高 mm",N(ArchitecturalTopology.OpeningSill(target)));
                Button(editor,"应用洞口尺寸并检查",()=>{
                    if(!ArchitecturalWorkflow.ArchitectureCurrent(project)||scheme.InputStamp!=ArchitecturalWorkflow.Stamp(project))throw new InvalidOperationException("建筑来源已改变，请先完成建筑核对与当前方案的关联更新。");
                    if(MessageBox.Show(this,"这将修改建筑洞口尺寸，并使其他基于旧尺寸的方案需要重新核对。当前方案也将取消确认。是否继续？","建筑信息变更",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                    var h=Number(openingHeight);var si=openingSill==null?0:Number(openingSill);var floor=scheme.Floors.Single(f=>f.SourceId==target.SourceId);
                    if(!h.HasValue||h<=0||!si.HasValue||si<0||!floor.Top.HasValue||!floor.Bottom.HasValue||h+si>floor.Top-floor.Bottom)throw new InvalidOperationException("请填写有效洞口尺寸，且洞顶不得超过层高。");
                    target.Height=h;if(ArchitecturalTopology.IsDoor(target)){target.OpeningBaseOffset=si.Value;target.Sill=0;}else target.Sill=si;target.Reviewed=true;foreach(var dependent in ArrangementEngine.AdjacentSlabs(scheme,selected)){dependent.Reviewed=false;dependent.BearingReviewed=false;}project.ArchitectureStamp=ArchitecturalWorkflow.Stamp(project);project.ArrangementStamp=null;scheme.InputStamp=ArchitecturalWorkflow.Stamp(project);scheme.InputSnapshot=ArrangementEngine.Snapshot(project);scheme.ConfirmedStamp=null;BindMembers();RefreshIssues();Draw();
                });
            }
            if(selected.Kind=="slab")try{var r=ArrangementEngine.Supports(project,scheme,selected,selected.Direction);editor.Children.Add(new TextBlock{Text="支承："+ArrangementEngine.BearingStatus(project,scheme,selected)+"\n"+string.Join("、",r.WallIds.Select(id=>scheme.Members.First(x=>x.Id==id).Name)),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});}catch{}
            else editor.Children.Add(new TextBlock{Text="关联洞口："+ArrangementEngine.Openings(project,selected).Count+"；建筑来源："+selected.SourceIds.Count,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});
        }
        private static string N(double? n){return n.HasValue?n.Value.ToString("R",CultureInfo.InvariantCulture):"";}
        private static double? Number(TextBox t){if(string.IsNullOrWhiteSpace(t.Text))return null;double n;if(!double.TryParse(t.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!StructuralLayoutWorkflow.Finite(n))throw new InvalidOperationException("请输入有限数值："+t.Text);return n;}
        private void SaveEditor()
        {
            if(binding||selected==null||name==null)return;
            double? t=Number(thickness);ArchitecturalWorkflow.Points(coordinates.Text);bool geometryChanged=selected.Coordinates!=coordinates.Text;
            bool slabThicknessChanged=selected.Kind=="slab"&&selected.Thickness!=t;
            if(selected.Locked&&(geometryChanged||selected.Included!=(included.IsChecked==true)))throw new InvalidOperationException("对象已锁定；先取消锁定并应用，再修改几何或纳入状态。");
            if(slabThicknessChanged)
            {
                if(selected.Locked)throw new InvalidOperationException("板区已锁定，请先解锁。");
                if(t.HasValue)ArrangementEngine.ValidateSlabThickness(scheme,selected,t.Value);
            }
            string before=ArrangementEngine.Stamp(scheme);
            string oldEngineering=selected.Coordinates+"|"+selected.Thickness+"|"+selected.Material+"|"+selected.Direction+"|"+selected.Included+"|"+selected.StructuralRole;
            string oldRoot=selected.CantileverRootEdge;
            var related=selected.Kind=="wall"?ArrangementEngine.AdjacentSlabs(scheme,selected).ToList():new List<ArrangementMember>();
            if(structuralRole!=null)ArrangementEngine.SetWallRole(project,scheme,selected,RoleValues[Math.Max(0,structuralRole.SelectedIndex)]);
            saveConstruction?.Invoke();
            selected.Name=name.Text;selected.Thickness=t;selected.Material=material.SelectedItem as string;selected.SeismicGrade=grade?.SelectedItem==null?(int?)null:int.Parse((string)grade.SelectedItem,CultureInfo.InvariantCulture);
            if(slabSupport?.IsEnabled==true&&slabSupport.SelectedIndex>=0)selected.CantileverRootEdge=CantileverRootValues[slabSupport.SelectedIndex];
            bool rootChanged=oldRoot!=selected.CantileverRootEdge;
            if(directionLock!=null)
            {
                if(selected.CantileverDirection!=null)
                {
                    selected.Direction=selected.CantileverDirection;
                    selected.DirectionLocked=false;
                }
                else
                {
                    selected.DirectionLocked=directionLock.IsChecked==true;
                    if(selected.DirectionLocked)selected.Direction=direction?.SelectedItem as string;
                    else if(rootChanged)selected.Direction=null;
                }
            }
            selected.Included=included.IsChecked==true&&selected.StructuralRole!="NonBearing";selected.Locked=locked.IsChecked==true;selected.Coordinates=coordinates.Text;selected.Note=note.Text;selected.Reviewed=reviewed.IsChecked==true;
            if(slabThicknessChanged){selected.Reviewed=false;selected.LoadsReviewed=false;}
            if(rootChanged)selected.Reviewed=false;
            if(scheme.InputStamp==ArchitecturalWorkflow.Stamp(project))ArrangementEngine.RefreshAutomaticDirections(project,scheme);
            if(rootChanged||oldEngineering!=selected.Coordinates+"|"+selected.Thickness+"|"+selected.Material+"|"+selected.Direction+"|"+selected.Included+"|"+selected.StructuralRole)
            {selected.BearingReviewed=false;if(selected.Kind=="wall")related.AddRange(ArrangementEngine.AdjacentSlabs(scheme,selected));foreach(var dependent in related.Distinct()){dependent.Reviewed=false;dependent.BearingReviewed=false;}}
            if(geometryChanged)scheme.AdjustmentsAccepted=false;
            if(before!=ArrangementEngine.Stamp(scheme)){scheme.ConfirmedStamp=null;ScheduleSchemeRecovery();}
        }
        private void Generate()
        {
            if(data!=null)ArrangementModelHost.VerifyFiles(project);
            if(scheme!=null&&scheme.InputStamp==ArchitecturalWorkflow.Stamp(project)&&ArchitecturalWorkflow.ArchitectureCurrent(project))
            {if(IsVisible)WorkflowWindows.ShowChild(this,BuildRepairWindow());else status.Text="现有方案已保留，请打开几何整理预览后应用变化。";return;}
            var s=ArrangementEngine.Create(project,"方案 "+(project.Structure.Schemes.Count+1));
            if(data!=null){var views=ArrangementModelHost.Floors(data.Document);foreach(var f in s.Floors){var matches=views.Where(v=>v.ViewName==f.Name).ToList();if(matches.Count==1){f.ViewId=matches[0].UniqueId;if(!f.Bottom.HasValue)f.Bottom=matches[0].BotLevel;if(!f.Top.HasValue)f.Top=matches[0].TopLevel;}}}
            project.Structure.Schemes.Add(s);project.Structure.SelectedId=s.Id;selected=null;BindSchemes();
        }
        private void Copy(bool alternate)
        {Need();var copy=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(scheme));copy.Id=Guid.NewGuid().ToString();copy.Name=scheme.Name+(alternate?" · 方向备选":" · 副本");copy.ConfirmedStamp=null;if(alternate){ArrangementEngine.ProposeDirections(project,copy,true);foreach(var slab in copy.Members.Where(m=>m.Kind=="slab"&&m.Direction!=null&&m.CantileverDirection==null))slab.DirectionLocked=true;}project.Structure.Schemes.Add(copy);project.Structure.SelectedId=copy.Id;selected=null;BindSchemes();}
        private void Reduced()
        {Need();var copy=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(scheme));copy.Id=Guid.NewGuid().ToString();copy.Name=scheme.Name+" · 减墙几何候选";int n=ArrangementEngine.ProposeReducedWalls(project,copy);if(n==0){status.Text="当前约束下没有可建议减少的墙。";return;}project.Structure.Schemes.Add(copy);project.Structure.SelectedId=copy.Id;selected=null;BindSchemes();status.Text="提出 "+n+" 面墙的排除建议，均待核对。需另行评价抗侧力及荷载，不代表结构最优方案。";}
        private void OpenSlicing()
        {
            if(data==null)throw new InvalidOperationException("离线预览不能运行划分。");
            if (scheme==null && !ArchitecturalWorkflow.ArchitectureCurrent(project))
            {
                Close();
                if (!IsVisible) new Cmd_06_ModularSlicing().Execute(data);
                return;
            }
            Need();
            ArchitecturalWorkflowHost.Set(data.Document,project);
            if(!ArrangementModelHost.TrySelection(data.Document,project,out var ids,out var reason))
            {
                Adopt();
                if(!ArrangementModelHost.TrySelection(data.Document,project,out ids,out reason))return;
            }
            CloseForPartition();
        }
        private void RefreshIssues()
        {
            if(scheme==null){problems.ItemsSource=null;problems.Visibility=Visibility.Collapsed;summary.Text="打开项目或核对建筑平面。已有原生模型可直接进入构件划分。";return;}
            var issues=ArrangementEngine.Check(project,scheme);
            foreach(var suffix in new[]{"结构厚度未核定。","材料等级未核定。","抗震等级须显式填写 1–4。"})
            {var group=issues.Where(i=>i.Message.EndsWith(suffix,StringComparison.Ordinal)).ToList();if(group.Count==0)continue;issues.RemoveAll(i=>group.Contains(i));issues.Insert(0,new ArrangementIssue{Message="统一设计条件："+group.Count+" 个构件"+suffix});}
            var layoutMembers=ArrangementEngine.LayoutMembers(project,scheme).ToList();
            problems.Visibility=issues.Count>0 ? Visibility.Visible : Visibility.Collapsed;
            problems.ItemsSource=issues;summary.Text=scheme.Name+" · "+scheme.Floors.Count+" 层 · "+layoutMembers.Count(m=>m.Included&&m.Kind=="wall")+" 面墙 · "+layoutMembers.Count(m=>m.Included&&m.Kind=="slab")+" 个板区 · "+issues.Count(i=>i.Blocking)+" 项需处理 · "+issues.Count(i=>!i.Blocking)+" 项提示";
        }
        private void Confirm(){Need();if(data!=null)ArrangementModelHost.VerifyFiles(project);ArrangementEngine.Confirm(project,scheme);RefreshIssues();status.Text="方案已确认。可生成模型；结构计算及连接深化仍由后续步骤完成。";}
        private void Build(){Need();if(data==null)throw new InvalidOperationException("离线预览不写入模型。");status.Text=ArrangementModelHost.Build(data,project,scheme);undoSchemes.Clear();redoSchemes.Clear();}
        private void Compare(){Need();var box=Dialog("方案比较",720);var p=(StackPanel)((ScrollViewer)box.Content).Content;foreach(var s in project.Structure.Schemes)p.Children.Add(new TextBlock{Text=ArrangementEngine.Summary(project,s)+"\n"+ArrangementEngine.FabricationEstimate(s),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,12,5,12)});WorkflowWindows.ShowChild(this,box);}
        private Window Dialog(string title,double width=570){var window=new Window{Title=title,Owner=IsVisible?this:null,Width=width,Height=680,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily,FontSize=14,Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new StackPanel{Margin=new Thickness(20)}}};WorkflowUi.Apply(window);return window;}
        private void Conditions(){WorkflowWindows.ShowChild(this,BuildConditionsWindow());}
        private Window BuildConditionsWindow()
        {
            Need();
            var box=Dialog("楼层与设计条件",660);
            box.Height=Math.Min(740,360+152*scheme.Floors.Count);
            var p=(StackPanel)((ScrollViewer)box.Content).Content;
            p.Margin=new Thickness(18,6,18,12);
            StackPanel[] Columns(int number)
            {
                var wrap=new Grid();
                p.Children.Add(wrap);
                var columns=new StackPanel[number];
                for(int i=0;i<number;i++)
                {
                    wrap.ColumnDefinitions.Add(new ColumnDefinition());
                    var field=new StackPanel{Margin=new Thickness(i==0?0:5,0,i+1==number?0:5,0)};
                    Grid.SetColumn(field,i);
                    wrap.Children.Add(field);
                    columns[i]=field;
                }
                return columns;
            }
            var head=Columns(2);
            var title=Field(head[0],"方案名称",scheme.Name);
            var systemNames=new[]{"墙板承重体系","待确定","其他体系（当前引擎不支持）"};
            var systemValues=new[]{"WallPanel","Unknown","Other"};
            var system=Pick(head[1],"结构体系",systemNames,systemNames[Math.Max(0,Array.IndexOf(systemValues,scheme.StructuralSystem))]);
            string Common(IEnumerable<string> values)
            {
                var options=values.Distinct().Take(2).ToList();
                return options.Count==1?options[0]:null;
            }
            var defaults=Columns(4);
            var walls=scheme.Members.Where(m=>m.Kind=="wall" && m.Included && !m.Locked).ToList();
            var slabs=scheme.Members.Where(m=>m.Kind=="slab" && m.Included && !m.Locked).ToList();
            var wall=Field(defaults[0],"墙厚 / mm",Common(walls.Select(m=>N(m.Thickness))));
            var slab=Field(defaults[1],"板厚 / mm",Common(slabs.Select(m=>N(m.Thickness))));
            var mat=Pick(defaults[2],"混凝土等级",Enum.GetNames(typeof(ConcreteStrength)),Common(walls.Concat(slabs).Select(m=>m.Material)));
            var gr=Pick(defaults[3],"墙抗震等级",new[]{"1","2","3","4"},Common(walls.Select(m=>m.SeismicGrade?.ToString())));
            var integral=new CheckBox{Content="洞顶连续墙体参与支承",IsChecked=scheme.IntegralWallPanels,
                Margin=new Thickness(0,12,0,0),ToolTip="适用于整体预制墙板"};
            var overwrite=new CheckBox{Content="覆盖已设参数",Margin=new Thickness(0,12,0,0),ToolTip="锁定的构件始终保持原值。"};
            var flags=Columns(2);
            flags[0].Children.Add(integral);flags[1].Children.Add(overwrite);
            p.Children.Add(new TextBlock{Text="默认只补齐缺项，留空保留原值。",Foreground=Brushes.SlateGray,Margin=new Thickness(0,6,0,2)});
            var pickedEvidence=new List<string>();
            var rows=new List<Tuple<ArrangementFloor,TextBox,TextBox,TextBox,TextBox,ComboBox>>();
            var views=data==null?new List<View>():ArrangementModelHost.Floors(data.Document);
            var floorHeader=new DockPanel{Margin=new Thickness(0,12,0,0)};p.Children.Add(floorHeader);
            var floorTools=new WrapPanel();DockPanel.SetDock(floorTools,Dock.Right);floorHeader.Children.Add(floorTools);
            floorHeader.Children.Add(new TextBlock{Text="楼层标高",FontWeight=FontWeights.SemiBold,FontSize=17,VerticalAlignment=VerticalAlignment.Center});
            Button(floorTools,"从立面或剖面拾取",()=>{
                    var initial=project.Drawings.FirstOrDefault();
                    var picker=new ElevationReviewWindow(project.Drawings,initial,rows.Select(r=>new ElevationFloorEdit{Id=r.Item1.SourceId,Name=r.Item1.Name,Bottom=Number(r.Item2),Top=Number(r.Item3)}),()=>{
                        var file=new OpenFileDialog{Filter="建筑参考图纸 (*.dwg)|*.dwg"};if(file.ShowDialog()!=true)return null;
                        if(data==null)throw new InvalidOperationException("离线预览不能读取 DWG。");
                        var loaded=DrawingSession.Read(data.Document,file.FileName).Sheet;var old=project.Drawings.FirstOrDefault(drawing=>string.Equals(drawing.Path,loaded.Path,StringComparison.OrdinalIgnoreCase));
                        if(old!=null&&old.FileHash!=loaded.FileHash)throw new InvalidOperationException("图纸版本已变化，请另存新文件再登记。");if(old==null)project.Drawings.Add(loaded);return old??loaded;
                    },edits=>{foreach(var edit in edits){var row=rows.Single(r=>r.Item1.SourceId==edit.Id);row.Item2.Text=N(edit.Bottom);row.Item3.Text=N(edit.Top);pickedEvidence.Add(edit.Name+"："+edit.Evidence);}});
                    WorkflowWindows.ShowChild(box,picker);
                });
            foreach(var f in scheme.Floors)
            {
                var floorName=int.TryParse(f.Name,out _)?f.Name+" 层":f.Name;
                var levels=new UniformGrid{Columns=2};p.Children.Add(levels);
                var lower=new StackPanel{Margin=new Thickness(0,0,5,0)};var upper=new StackPanel{Margin=new Thickness(5,0,0,0)};
                levels.Children.Add(lower);levels.Children.Add(upper);
                var b=Field(lower,floorName+"  底标高 / mm",N(f.Bottom));
                var t=Field(upper,"顶标高（楼板顶）/ mm",N(f.Top));
                var offsets=new StackPanel();
                if(scheme.Floors.Count>1 || f.OffsetX!=0 || f.OffsetY!=0)
                    p.Children.Add(new Expander{Header="楼层对齐偏移",Content=offsets,IsExpanded=f.OffsetX!=0||f.OffsetY!=0});
                var x=Field(offsets,"偏移 X / mm",N(f.OffsetX));var y=Field(offsets,"偏移 Y / mm",N(f.OffsetY));
                var pick=new ComboBox{ItemsSource=views,DisplayMemberPath="ViewName",SelectedItem=views.FirstOrDefault(v=>v.UniqueId==f.ViewId),MinHeight=32};
                rows.Add(Tuple.Create(f,b,t,x,y,pick));
                if(views.Count>0)
                {
                    var host=Columns(2);
                    host[0].Children.Add(new TextBlock{Text="建模楼层",Margin=new Thickness(0,8,0,4)});
                    host[0].Children.Add(pick);
                    var hostLevels=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,8,0,0),Foreground=Brushes.DimGray};
                    host[1].Children.Add(hostLevels);
                    Button(host[1],"采用该层标高",()=>{var v=pick.SelectedItem as View;if(v==null)return;b.Text=N(v.BotLevel);t.Text=N(v.TopLevel);});
                    var copy=host[1].Children.OfType<Button>().Last();
                    Action showHost=()=>{
                        var v=pick.SelectedItem as View;
                        hostLevels.Text=v==null?"按标高自动匹配或新建":v.BotLevel+" ～ "+v.TopLevel+" mm";
                        copy.Visibility=v==null?Visibility.Collapsed:Visibility.Visible;
                    };
                    pick.SelectionChanged+=(sender,args)=>showHost();showHost();
                }
            }
            Action commit=()=>{
                var wallValue=Number(wall);var slabValue=Number(slab);
                if(wallValue<=0||slabValue<=0)throw new InvalidOperationException("厚度必须大于零。");
                var parsed=rows.Select(r=>new{Row=r,B=Number(r.Item2),T=Number(r.Item3),X=Number(r.Item4),Y=Number(r.Item5)}).ToList();
                if(parsed.Any(r=>!r.X.HasValue||!r.Y.HasValue||!r.B.HasValue||!r.T.HasValue||r.T<=r.B))
                    throw new InvalidOperationException("楼层标高应完整，顶标高须高于底标高。");
                var prior=ArrangementEngine.Stamp(scheme);
                foreach(var r in parsed)
                {
                    var level=r.Row.Item1;
                    if(level.Bottom!=r.B||level.Top!=r.T||level.OffsetX!=r.X.Value||level.OffsetY!=r.Y.Value)
                        foreach(var m in scheme.Members.Where(m=>m.FloorId==level.SourceId))
                        {m.Reviewed=false;m.BearingReviewed=false;m.LoadsReviewed=false;}
                    if(level.OffsetX!=r.X.Value||level.OffsetY!=r.Y.Value)scheme.AdjustmentsAccepted=false;
                    level.Bottom=r.B;level.Top=r.T;level.OffsetX=r.X.Value;level.OffsetY=r.Y.Value;
                    if(data!=null)level.ViewId=(r.Row.Item6.SelectedItem as View)?.UniqueId;
                }
                ArrangementEngine.ApplyParameters(scheme,scheme.Members,wallValue,slabValue,mat.SelectedItem as string,
                    gr.SelectedItem==null?(int?)null:int.Parse((string)gr.SelectedItem),overwrite.IsChecked==true);
                scheme.StructuralSystem=systemValues[Math.Max(0,system.SelectedIndex)];
                if(scheme.IntegralWallPanels!=(integral.IsChecked==true))
                    foreach(var m in scheme.Members.Where(m=>m.Kind=="slab")){m.Reviewed=false;m.BearingReviewed=false;}
                scheme.IntegralWallPanels=integral.IsChecked==true;
                scheme.Name=title.Text;
                // Notes, approvals and transport data belong to the stored project.
                // They are never cleared by saving an unrelated floor edit.
                if(pickedEvidence.Count>0)scheme.EngineeringNote+="\n标高拾取："+string.Join("\n",pickedEvidence);
                if(prior!=ArrangementEngine.Stamp(scheme))scheme.ConfirmedStamp=null;
            };
            var scroller=(ScrollViewer)box.Content;var root=new DockPanel{Background=Brushes.White};var actions=new WrapPanel{Margin=new Thickness(12)};DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);box.Content=null;root.Children.Add(scroller);box.Content=root;Button(actions,"保存并同步建模楼层",()=>{if(data==null)throw new InvalidOperationException("离线预览不能同步宿主楼层。");commit();int count=ArrangementModelHost.SynchronizeFloors(data.Document,scheme);box.Close();BindSchemes();status.Text="标高与建模楼层已同步，新建 "+count+" 个匹配楼层；原楼层保留。现在可核对并生成模型。";});
            Button(actions,"仅保存条件，暂不同步",()=>{commit();box.Close();BindSchemes();});
            WorkflowWindows.ViewButton(actions,box);return box;
        }
        private void Batch()
        {
            Need();var box=Dialog("当前楼层批量参数");var p=(StackPanel)((ScrollViewer)box.Content).Content;p.Children.Add(new TextBlock{Text="默认只补齐当前楼层缺失参数。锁定对象和未填写字段保持原值。",TextWrapping=TextWrapping.Wrap});
            var wall=Field(p,"结构墙厚 mm",null);var slab=Field(p,"板厚 mm",null);var mat=Pick(p,"材料",Enum.GetNames(typeof(ConcreteStrength)),null);var gr=Pick(p,"墙抗震等级",new[]{"1","2","3","4"},null);
            var overwrite=new CheckBox{Content="覆盖已有参数（仍保留锁定对象）",Margin=new Thickness(0,10,0,0)};p.Children.Add(overwrite);
            Button(p,"应用到当前楼层",()=>{var w=Number(wall);var b=Number(slab);if(w<=0||b<=0)throw new InvalidOperationException("厚度必须大于零。");ArrangementEngine.ApplyParameters(scheme,scheme.Members.Where(m=>m.FloorId==Floor?.SourceId),w,b,mat.SelectedItem as string,gr.SelectedItem==null?(int?)null:int.Parse((string)gr.SelectedItem),overwrite.IsChecked==true);scheme.ConfirmedStamp=null;box.Close();BindMembers();RefreshIssues();});WorkflowWindows.ShowChild(this,box);
        }
        private void Merge(){Need();var list=members.SelectedItems.Cast<ArrangementMember>().ToList();ArrangementEngine.MergeWalls(project,scheme,list);selected=null;BindMembers();RefreshIssues();Fit();}
        private void BeginSplit(string axis){if(selected==null||selected.Kind!="slab"||selected.Locked)throw new InvalidOperationException("请先选择未锁定板区。");action=axis;status.Text="点击板区内切分位置（捕捉到建筑端点/交点）；Esc 取消。也可在属性中输入精确坐标。";}
        private Point Screen(double x,double y){return new Point(ox+x*scale,oy-y*scale);}
        private void Down(MouseButtonEventArgs e)
        {
            var q=e.GetPosition(canvas);if(e.ChangedButton==MouseButton.Middle){pan=q;canvas.CaptureMouse();return;}if(e.ChangedButton!=MouseButton.Left||scheme==null||Floor==null)return;
            SaveEditor();double x=(q.X-ox)/scale,y=(oy-q.Y)/scale;
            if(action!=null&&selected!=null)
            {
                var lines=project.Items.Where(a=>a.SourceId==Floor.SourceId&&!a.Excluded).SelectMany(a=>{var g=ArchitecturalWorkflow.Points(a.Coordinates);var r=new List<DrawingStroke>();for(int i=0;i+3<g.Length;i+=2)r.Add(new DrawingStroke{X1=g[i]+Floor.OffsetX,Y1=g[i+1]+Floor.OffsetY,X2=g[i+2]+Floor.OffsetX,Y2=g[i+3]+Floor.OffsetY});return r;}).ToList();
                var snap=DrawingPrecision.Snap(lines,x,y,8/scale,true,true);if(snap!=null){x=snap.X;y=snap.Y;}
                var before=JsonConvert.SerializeObject(scheme);ArrangementEngine.SplitSlab(scheme,selected,action=="X"?x-Floor.OffsetX:y-Floor.OffsetY,action=="X");RememberScheme(before);action=null;BindMembers();RefreshIssues();Draw();return;
            }
            var candidates=ArrangementEngine.LayoutMembers(project,scheme).Where(m=>m.FloorId==Floor.SourceId).ToList();ArrangementMember hit=null;
            foreach(var m in candidates.Where(m=>m.Kind=="wall")){var g=ArrangementEngine.Geometry(scheme,m);if(g.Length==4&&Distance(x,y,g)<8/scale){hit=m;break;}}
            if(hit==null)foreach(var m in candidates.Where(m=>m.Kind=="slab")){var g=ArrangementEngine.Geometry(scheme,m);if(ArrangementEngine.Rectangle(g)&&x>=g.Where((v,i)=>i%2==0).Min()&&x<=g.Where((v,i)=>i%2==0).Max()&&y>=g.Where((v,i)=>i%2==1).Min()&&y<=g.Where((v,i)=>i%2==1).Max()){hit=m;break;}}
            members.SelectedItem=hit;
        }
        private static double Distance(double x,double y,double[] g){double dx=g[2]-g[0],dy=g[3]-g[1],d=dx*dx+dy*dy;double t=d==0?0:Math.Max(0,Math.Min(1,((x-g[0])*dx+(y-g[1])*dy)/d));return Math.Sqrt(Math.Pow(x-g[0]-t*dx,2)+Math.Pow(y-g[1]-t*dy,2));}
        private void Fit()
        {
            if(scheme==null||Floor==null||canvas.ActualWidth<20)return;var points=new List<double[]>();foreach(var m in ArrangementEngine.LayoutMembers(project,scheme).Where(m=>m.FloorId==Floor.SourceId))try{points.Add(ArrangementEngine.Geometry(scheme,m));}catch{}
            if(points.Count==0)return;var xs=points.SelectMany(g=>g.Where((v,i)=>i%2==0)).ToList();var ys=points.SelectMany(g=>g.Where((v,i)=>i%2==1)).ToList();if(xs.Count==0)return;
            scale=Math.Max(.0001,Math.Min((canvas.ActualWidth-70)/Math.Max(1,xs.Max()-xs.Min()),(canvas.ActualHeight-70)/Math.Max(1,ys.Max()-ys.Min())));ox=35-xs.Min()*scale;oy=35+ys.Max()*scale;Draw();
        }
        private void Line(double[] g,Brush color,double width,bool closed=false,bool dashed=false,bool fill=false)
        {var line=new System.Windows.Shapes.Polyline{Stroke=color,StrokeThickness=width};if(dashed)line.StrokeDashArray=new DoubleCollection{5,4};for(int i=0;i+1<g.Length;i+=2)line.Points.Add(Screen(g[i],g[i+1]));if(closed&&line.Points.Count>0)line.Points.Add(line.Points[0]);if(fill)line.Fill=new SolidColorBrush(Color.FromArgb(22,40,150,100));canvas.Children.Add(line);}
        private void Draw()
        {
            canvas.Children.Clear();if(scheme==null||Floor==null)return;
            var sheet=project.Drawings.FirstOrDefault(d=>d.Path==project.Sources.FirstOrDefault(s=>s.Id==Floor.SourceId)?.Path);var source=project.Sources.FirstOrDefault(s=>s.Id==Floor.SourceId);
            if(sheet!=null&&source!=null&&source.BaseX.HasValue&&source.BaseY.HasValue)foreach(var l in sheet.Lines){if(source.Scope!=null&&source.Scope.Length==4&&(l.X1<source.Scope[0]||l.X1>source.Scope[2]||l.Y1<source.Scope[1]||l.Y1>source.Scope[3]))continue;Line(new[]{l.X1-source.BaseX.Value+Floor.OffsetX,l.Y1-source.BaseY.Value+Floor.OffsetY,l.X2-source.BaseX.Value+Floor.OffsetX,l.Y2-source.BaseY.Value+Floor.OffsetY},Brushes.LightGray,.6);}
            var supportIds=new HashSet<string>();if(selected?.Kind=="slab")try{supportIds=new HashSet<string>(ArrangementEngine.Supports(project,scheme,selected,selected.Direction).WallIds);}catch{}
            foreach(var m in ArrangementEngine.LayoutMembers(project,scheme).OrderBy(m=>m.Kind=="wall"?1:0))try
            {
                bool same=m.FloorId==Floor.SourceId;var f=scheme.Floors.First(x=>x.SourceId==m.FloorId);bool adjacent=f.Top.HasValue&&Floor.Bottom.HasValue&&Math.Abs(f.Top.Value-Floor.Bottom.Value)<=1||f.Bottom.HasValue&&Floor.Top.HasValue&&Math.Abs(f.Bottom.Value-Floor.Top.Value)<=1;
                if(!same&&(overlay.IsChecked!=true||!adjacent))continue;var g=ArrangementEngine.PanelGeometry(scheme,m);Brush color=!same?Brushes.SandyBrown:m==selected?HighlightInk:!m.Included?Brushes.Silver:supportIds.Contains(m.Id)?SupportInk:m.Kind=="wall"?ModelInk:Brushes.CadetBlue;
                double width=m.Kind=="wall"?Math.Max(m==selected||supportIds.Contains(m.Id)?4:2.5,(m.Thickness??project.Items.FirstOrDefault(a=>m.SourceIds.Contains(a.Id))?.Thickness??100)*scale):1.5;
                Line(g,color,width,m.Kind=="slab",!same||!m.Included,m.Kind=="slab"&&same&&m.Included);
                bool directionKnown=m.Direction=="X"||m.Direction=="Y";
                if(same&&m.Kind=="slab"&&m.Included&&ArrangementEngine.Rectangle(g)&&(directionKnown||showSlabThickness.IsChecked==true))
                {
                    double x=g.Where((v,i)=>i%2==0).Average(),y=g.Where((v,i)=>i%2==1).Average(),r=25/scale;
                    if(directionKnown)
                    {
                        double sign=m.CantileverDirection!=null&&m.CantileverRootEdge.EndsWith("Max",StringComparison.Ordinal)?-1:1;
                        double dx=m.Direction=="X"?sign:0,dy=m.Direction=="Y"?sign:0;
                        double tx=x+dx*r,ty=y+dy*r,bx=tx-dx*7/scale,by=ty-dy*7/scale,wing=5/scale;
                        Line(new[]{x-dx*r,y-dy*r,tx,ty},color,2);
                        Line(new[]{bx-dy*wing,by+dx*wing,tx,ty,bx+dy*wing,by-dx*wing},color,2);
                    }
                    string label=showSlabThickness.IsChecked==true?(m.Thickness.HasValue?N(m.Thickness)+" mm":"板厚待填写"):m.Name+" · "+(m.CantileverDirection==null?"":"悬挑 ")+m.Direction;
                    var t=new TextBlock{Text=label,ToolTip=m.Name,Foreground=color,Background=Brushes.White,FontSize=12};var pt=Screen(x,y);Canvas.SetLeft(t,pt.X+8);Canvas.SetTop(t,pt.Y+8);canvas.Children.Add(t);
                }
            }catch{}
            foreach(var a in ArrangementEngine.VisibleOpenings(project,scheme,Floor.SourceId).Concat(project.Items.Where(a=>a.SourceId==Floor.SourceId&&!a.Excluded&&a.Kind=="楼板洞口")))try
            {
                var g=ArchitecturalWorkflow.Points(a.Coordinates);for(int i=0;i<g.Length;i+=2){g[i]+=Floor.OffsetX;g[i+1]+=Floor.OffsetY;}
                var wall=scheme.Members.FirstOrDefault(m=>m.Kind=="wall"&&m.FloorId==Floor.SourceId&&m.Included&&m.SourceIds.Contains(a.ParentId));
                bool linked=a.Kind=="门窗洞口"&&wall!=null&&!ArchitecturalTopology.NeedsAttention(a);
                if(linked)Line(g,Brushes.White,Math.Max(4,(wall.Thickness??project.Items.FirstOrDefault(w=>w.Id==a.ParentId)?.Thickness??100)*scale+1));
                Line(g,linked?Brushes.Teal:Brushes.DarkOrange,2,a.Kind=="楼板洞口",!linked);
                if(a.Kind=="门窗洞口"){var label=new TextBlock{Text=a.Label,Foreground=linked?Brushes.Teal:Brushes.DarkOrange,Background=Brushes.White,FontSize=11};var pt=Screen((g[0]+g[2])/2,(g[1]+g[3])/2);Canvas.SetLeft(label,pt.X+5);Canvas.SetTop(label,pt.Y+5);canvas.Children.Add(label);}
            }catch{}
            if(selected?.Kind=="slab"&&selected.Included)try{foreach(var dir in selected.Direction=="X"||selected.Direction=="Y"?new[]{selected.Direction}:new[]{"X","Y"})foreach(var edge in ArrangementEngine.Supports(project,scheme,selected,dir).MissingEdges)Line(edge,Brushes.Red,4,false,true);}catch{}
        }
        private void Save(){if(string.IsNullOrWhiteSpace(projectPath)){var dialog=new SaveFileDialog{Filter="项目记录 (*.json)|*.json",FileName="建筑与结构项目.json"};if(dialog.ShowDialog()!=true)return;projectPath=dialog.FileName;}CaptureWorkspaceView();WorkflowProjectFiles.Save(project,projectPath);status.Text="已保存建筑信息、方案与原生模型映射。";}
        private void Load()
        {
            var dialog=new OpenFileDialog{Filter="项目记录 (*.json)|*.json"};if(dialog.ShowDialog()!=true)return;LoadPath(dialog.FileName);
        }
        private void LoadPath(string path)
        {
            if(new FileInfo(path).Length>64*1024*1024)throw new InvalidOperationException("项目文件超过 64 MB。");
            var p=JsonConvert.DeserializeObject<ArchitecturalProject>(File.ReadAllText(path),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None,MaxDepth=64});
            if(p==null||p.Version!=1||p.Sources==null||p.Items==null||p.Drawings==null||p.Sources.Any(x=>x==null)||p.Items.Any(x=>x==null))throw new InvalidOperationException("项目记录无效。");
            if(p.Structure==null)p.Structure=new ArrangementWorkspace();if(p.Structure.Version!=1||p.Structure.Schemes==null||p.Structure.Bindings==null||p.Structure.Schemes.Any(x=>x==null||x.Floors==null||x.Members==null||x.Floors.Any(f=>f==null)||x.Members.Any(m=>m==null||m.SourceIds==null)))throw new InvalidOperationException("结构方案记录无效。");
            project=p;undoSchemes.Clear();redoSchemes.Clear();projectPath=path;WorkflowProjectFiles.Remember(project,projectPath);selected=null;name=null;BindSchemes();RestoreWorkspaceView();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);
        }
    }
}
