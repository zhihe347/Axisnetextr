using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Newtonsoft.Json;
namespace Axisnetextr
{
    public sealed partial class ArrangementWorkbench
    {
        private void CaptureWorkspaceView(){project.Structure.Session=new ArrangementViewState{SchemeId=scheme?.Id,FloorId=Floor?.SourceId,MemberId=selected?.Id,Scale=scale,X=ox,Y=oy};}
        private void RestoreWorkspaceView()
        {
            var view=project.Structure.Session;
            if(view==null || (scheme!=null && view.SchemeId!=scheme.Id))return;
            var target=project.Structure.Schemes.FirstOrDefault(x=>x.Id==view.SchemeId);if(target==null)return;schemes.SelectedItem=target;var floor=target.Floors.FirstOrDefault(x=>x.SourceId==view.FloorId);if(floor!=null)floors.SelectedItem=floor;var member=target.Members.FirstOrDefault(x=>x.Id==view.MemberId&&x.FloorId==Floor?.SourceId);if(member!=null)members.SelectedItem=member;
            if(view.Scale<=0||!new[]{view.Scale,view.X,view.Y}.All(StructuralLayoutWorkflow.Finite)){Fit();return;}
            scale=view.Scale;ox=view.X;oy=view.Y;Draw();
        }
        private readonly System.Windows.Threading.DispatcherTimer schemeRecoveryTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
        private bool schemeRecoveryPending;
        private void ScheduleSchemeRecovery(){schemeRecoveryPending=true;schemeRecoveryTimer.Stop();schemeRecoveryTimer.Start();}
        private void FlushSchemeRecovery()
        {
            schemeRecoveryTimer.Stop();if(!schemeRecoveryPending)return;
            try{CaptureWorkspaceView();WorkflowProjectFiles.SaveRecovery(project);schemeRecoveryPending=false;}catch(Exception ex){status.Text="自动备份未写入："+ex.Message+"。请保存项目。";}
        }
        private void RestoreSchemeRecovery()
        {
            schemeRecoveryTimer.Stop();string expected=WorkflowProjectFiles.RecoveryPath(project);var dialog=new Microsoft.Win32.OpenFileDialog{Filter="自动备份 (*.autosave.json)|*.autosave.json|项目记录 (*.json)|*.json",FileName=expected};
            if(dialog.ShowDialog()!=true){if(schemeRecoveryPending)schemeRecoveryTimer.Start();return;}var original=string.Equals(expected,dialog.FileName,StringComparison.OrdinalIgnoreCase)?projectPath:null;LoadPath(dialog.FileName);schemeRecoveryPending=false;projectPath=original;WorkflowProjectFiles.Remember(project,original);status.Text="已恢复备份，检查后保存项目。";
        }
        private void AddReviewMenu(Panel toolbar)
        {
            var button=new Button{Content="更多检查 ▾",Margin=new Thickness(4),Padding=new Thickness(10,7,10,7)};toolbar.Children.Add(button);var menu=new ContextMenu();button.ContextMenu=menu;
            Action<string,Action> add=(caption,action)=>{var item=new MenuItem{Header=caption};item.Click+=(a,b)=>Run(()=>{SaveEditor();action();});menu.Items.Add(item);};
            add("几何整理预览",()=>WorkflowWindows.ShowChild(this,BuildRepairWindow()));add("逐层传力路线",()=>WorkflowWindows.ShowChild(this,BuildVerticalPathWindow()));add("来源变化与关联更新",ReviewSourceChanges);menu.Items.Add(new Separator());add("恢复自动备份",RestoreSchemeRecovery);button.Click+=(a,b)=>{menu.PlacementTarget=button;menu.IsOpen=true;};
        }
        private void RememberScheme(string value){undoSchemes.Push(value);redoSchemes.Clear();ScheduleSchemeRecovery();}
        private void RedoScheme()
        {
            Need();if(redoSchemes.Count==0){status.Text="没有可重做的方案编辑。";return;}
            var next=JsonConvert.DeserializeObject<ArrangementScheme>(redoSchemes.Peek());if(next.Id!=scheme.Id){status.Text="请先切换到对应方案。";return;}
            undoSchemes.Push(JsonConvert.SerializeObject(scheme));redoSchemes.Pop();next.ConfirmedStamp=null;project.Structure.Schemes[project.Structure.Schemes.FindIndex(x=>x.Id==scheme.Id)]=next;scheme=next;selected=null;name=null;BindSchemes();status.Text="已重做方案编辑；宿主模型未改变。";
        }
        private ComboBox structuralRole;
        private ComboBox slabSupport;
        private CheckBox directionLock;
        private static readonly string[] Roles={"拟承重墙","非承重墙（保留建筑记录）","待判定"};
        private static readonly string[] RoleValues={"Bearing","NonBearing","Unknown"};
        private static readonly string[] SlabSupportLabels={"普通板（两端支承）","悬挑板 · 左边为根边（X 起边）","悬挑板 · 右边为根边（X 终边）","悬挑板 · 下边为根边（Y 起边）","悬挑板 · 上边为根边（Y 终边）"};
        private static readonly string[] CantileverRootValues={null,"XMin","XMax","YMin","YMax"};
        private void EngineeringEditor()
        {
            structuralRole=null;directionLock=null;slabSupport=null;
            if(selected.Kind=="wall")
            {
                structuralRole=Pick(editor,"结构角色",Roles,Roles[Math.Max(0,Array.IndexOf(RoleValues,selected.StructuralRole))]);
                structuralRole.SelectionChanged+=(s,e)=>{if(reviewed!=null)reviewed.IsChecked=false;};
            }
            else
            {
                int supportIndex=Array.IndexOf(CantileverRootValues,selected.CantileverRootEdge);
                slabSupport=Pick(editor,"支承形式与根边",SlabSupportLabels,supportIndex>=0?SlabSupportLabels[supportIndex]:null);
                slabSupport.IsEnabled=!selected.Locked;
                editor.Children.Add(new TextBlock{Text=(selected.CantileverDirection!=null?"悬挑方向：":selected.DirectionLocked?"人工跨向：":"自动推荐跨向：")+(selected.Direction=="X"?"X 向":selected.Direction=="Y"?"Y 向":"待补齐支承条件"),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,6)});
                var explanation=WorkflowUi.Group(editor,"查看推荐依据");explanation.Children.Add(new TextBlock{Text=ArrangementEngine.DirectionReason(project,scheme,selected),TextWrapping=TextWrapping.Wrap});
                var manual=WorkflowUi.Group(editor,"手动调整跨向（按需）",selected.DirectionLocked);
                directionLock=new CheckBox{Content="使用人工跨向",IsChecked=selected.DirectionLocked,Margin=new Thickness(0,8,0,8)};manual.Children.Add(directionLock);
                direction=Pick(manual,"方向",new[]{"X","Y"},selected.Direction);direction.IsEnabled=selected.DirectionLocked&&!selected.Locked;directionLock.IsEnabled=!selected.Locked;
                directionLock.Checked+=(s,e)=>{direction.IsEnabled=!selected.Locked;reviewed.IsChecked=false;};directionLock.Unchecked+=(s,e)=>{direction.IsEnabled=false;reviewed.IsChecked=false;};
                direction.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;
                Action updateManual=()=>{directionLock.IsEnabled=slabSupport.SelectedIndex==0&&!selected.Locked;direction.IsEnabled=directionLock.IsEnabled&&directionLock.IsChecked==true;};
                updateManual();
                slabSupport.SelectionChanged+=(s,e)=>{updateManual();reviewed.IsChecked=false;};
                Button(editor,"板边界、局部标高与用途荷载",()=>WorkflowWindows.ShowChild(this,BuildSlabConditionsWindow(selected)));
                Button(editor,"逐边支承与构造条件",()=>WorkflowWindows.ShowChild(this,BuildBearingWindow(selected)));
            }
        }
        private Window BuildVerticalPathWindow()
        {
            Need();var box=new Window{Title="逐层几何传力路线",Width=1120,Height=680,MinWidth=900,MinHeight=480,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16)};box.Content=root;var note=new TextBlock{Text="查看楼板同层支承和墙体层间投影。双击对象可返回平面定位。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);
            var table=new DataGrid{ItemsSource=ArrangementEngine.VerticalPaths(project,scheme),IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false};root.Children.Add(table);
            foreach(var c in new[]{new[]{"楼层","Floor"},new[]{"对象","Member"},new[]{"对应支承","Supports"},new[]{"状态","Status"},new[]{"判断依据","Detail"}})table.Columns.Add(new DataGridTextColumn{Header=c[0],Binding=new System.Windows.Data.Binding(c[1]),MinWidth=140,Width=new DataGridLength(c[1]=="Detail"?2:1,DataGridLengthUnitType.Star)});
            table.MouseDoubleClick+=(a,b)=>{var row=table.SelectedItem as VerticalPathRow;if(row==null)return;box.Close();LocateIssue(new ArrangementIssue{MemberId=row.MemberId,FloorId=row.FloorId,Message=row.Status+"；"+row.Detail});};return box;
        }
        private Window BuildRepairWindow()
        {
            Need();var originalStamp=ArrangementEngine.Stamp(scheme);var sourceId=scheme.Id;var draft=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(scheme));
            ArrangementEngine.ResolveWallJunctions(draft);ArrangementEngine.PrepareSlabs(project,draft);ArrangementEngine.ProposeDirections(project,draft,false);
            var changes=draft.Members.Where(m=>{var old=scheme.Members.FirstOrDefault(x=>x.Id==m.Id);return old==null||old.Coordinates!=m.Coordinates||old.Direction!=m.Direction;}).ToList();
            var box=new Window{Title="几何整理预览",Width=960,Height=720,MinWidth=800,MinHeight=500,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16)};box.Content=root;var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var error=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(error);var buttons=new WrapPanel();footer.Children.Add(buttons);var body=new StackPanel();root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            body.Children.Add(new TextBlock{Text="预览墙交接对齐、正交板区分区和跨向建议，共 "+changes.Count+" 个对象发生变化。原始建筑证据保持不变；锁定对象不自动调整。几何核对容差为 1 mm，鼠标捕捉使用屏幕距离，二者分别处理。",TextWrapping=TextWrapping.Wrap});
            var table=new DataGrid{IsReadOnly=true,AutoGenerateColumns=true,ColumnWidth=new DataGridLength(180),CanUserAddRows=false,MaxHeight=300,Margin=new Thickness(0,12,0,12),ItemsSource=changes.Select(m=>new{对象=m.Name,处理=scheme.Members.Any(x=>x.Id==m.Id)?"修改":"新增分区",原坐标=scheme.Members.FirstOrDefault(x=>x.Id==m.Id)?.Coordinates,建议坐标=m.Coordinates,建议跨向=m.Direction}).ToList()};body.Children.Add(table);
            body.Children.Add(new TextBlock{Text="整理形成的板区分割线仅用于区域划分，不代表实际拼缝或新增支承。应用后需重新核对支承和构造。",TextWrapping=TextWrapping.Wrap});
            var accept=new Button{Content="应用以上整理",IsEnabled=changes.Count>0,Margin=new Thickness(4)};WorkflowUi.Primary(accept);buttons.Children.Add(accept);accept.Click+=(a,b)=>{try{if(scheme.Id!=sourceId||ArrangementEngine.Stamp(scheme)!=originalStamp)throw new InvalidOperationException("方案已发生变化，请重新生成预览。");RememberScheme(JsonConvert.SerializeObject(scheme));foreach(var m in draft.Members){m.BearingReviewed=false;}draft.ConfirmedStamp=null;project.Structure.Schemes[project.Structure.Schemes.FindIndex(x=>x.Id==sourceId)]=draft;scheme=draft;selected=null;name=null;box.Close();BindSchemes();RefreshIssues();Fit();status.Text="已应用预览中的整理，可撤销；支承构造需重新核对。";}catch(Exception ex){error.Text=ex.Message;}};
            var cancel=new Button{Content="取消，保留当前方案",Margin=new Thickness(4)};cancel.Click+=(a,b)=>box.Close();buttons.Children.Add(cancel);return box;
        }
        private void EditSelectedSlabThickness()
        {
            Need();
            var selection=members.SelectedItems.Cast<ArrangementMember>().ToList();
            if(selection.Count==0||selection.Any(m=>m.Kind!="slab"))
                throw new InvalidOperationException("请在平面点选板区，或在左侧按 Ctrl 多选板区。");
            WorkflowWindows.ShowChild(this,BuildSlabThicknessWindow(selection));
        }
        private Window BuildSlabThicknessWindow(IReadOnlyList<ArrangementMember> selection)
        {
            var box=Dialog("设置选中板区厚度",450);
            box.Height=350;
            var panel=(StackPanel)((ScrollViewer)box.Content).Content;
            panel.Children.Add(new TextBlock{Text=string.Join("、",selection.Select(s=>s.Name)),TextWrapping=TextWrapping.Wrap});
            var current=selection.Select(s=>s.Thickness).Distinct().ToList();
            var value=Field(panel,"板厚 mm",current.Count==1?N(current[0]):"");
            var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)};
            panel.Children.Add(feedback);
            var apply=new Button{Content="应用板厚",IsDefault=true,MinHeight=34,Margin=new Thickness(0,8,0,0)};
            WorkflowUi.Primary(apply);
            panel.Children.Add(apply);
            apply.Click+=(sender,args)=>{
                try
                {
                    double? parsed=Number(value);
                    if(!parsed.HasValue)throw new InvalidOperationException("请输入板厚。");
                    string before=JsonConvert.SerializeObject(scheme);
                    int changed=ArrangementEngine.SetSlabThickness(scheme,selection,parsed.Value);
                    if(changed>0)RememberScheme(before);
                    box.Close();
                    showSlabThickness.IsChecked=true;
                    Edit();RefreshIssues();Draw();
                    status.Text="已选 "+selection.Count+" 个板区，板厚 "+N(parsed)+" mm。";
                }
                catch(InvalidOperationException error){feedback.Text=error.Message;}
            };
            return box;
        }
        private Window BuildSlabConditionsWindow(ArrangementMember slab)
        {
            var box=new Window{Title=slab.Name+" · 板区设计条件",Width=720,Height=740,MinWidth=620,MinHeight=540,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16)};box.Content=root;var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var error=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(error);var buttons=new WrapPanel();footer.Children.Add(buttons);
            var body=new StackPanel();root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            body.Children.Add(new TextBlock{Text="建筑轮廓保留在建筑步骤。本方案可记录板区参考边界或已核定的实际构件边界；分区线不自动成为支承、拼缝或分析约束。",TextWrapping=TextWrapping.Wrap});
            var roles=new[]{"板区参考边界","已核定的实际构件边界"};var role=Pick(body,"当前边界含义",roles,slab.BoundaryRole=="PhysicalComponent"?roles[1]:roles[0]);
            var offset=Field(body,"板顶相对本层结构顶标高的偏移 mm（降板为负）",N(slab.LevelOffset));
            var level=new TextBlock{TextWrapping=TextWrapping.Wrap};body.Children.Add(level);Action update=()=>{double v;if(double.TryParse(offset.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out v)&&StructuralLayoutWorkflow.Finite(v)){var f=scheme.Floors.First(x=>x.SourceId==slab.FloorId);level.Text="结构板顶："+N(f.Top+v)+" mm；板底："+N(f.Top+v-slab.Thickness)+" mm。此处不包含建筑面层厚度。";}};offset.TextChanged+=(a,b)=>update();update();
            var use=Field(body,"使用用途（如餐厅、卫生间、设备区）",slab.UseCategory);var dead=Field(body,"附加恒载 kN/m²（不含构件自重，未知留空）",N(slab.SuperimposedDeadLoad));var live=Field(body,"活载 kN/m²（未知留空）",N(slab.LiveLoad));var basis=Field(body,"荷载来源、适用区域及设备等特殊说明",slab.LoadBasis,true);
            var reviewedLoads=new CheckBox{Content="已核对上述荷载输入",IsChecked=slab.LoadsReviewed,Margin=new Thickness(0,8,0,8)};body.Children.Add(reviewedLoads);
            foreach(var field in new[]{use,dead,live,basis})field.TextChanged+=(a,b)=>reviewedLoads.IsChecked=false;
            body.Children.Add(new TextBlock{Text="这些荷载作为前处理交接记录保存，尚未自动写入计算模型的荷载工况。集中荷载、设备作用及施工阶段荷载须在计算步骤落实；本页不会默认填入规范值。",TextWrapping=TextWrapping.Wrap});
            var save=new Button{Content="保存板区条件",Margin=new Thickness(4)};WorkflowUi.Primary(save);buttons.Children.Add(save);save.Click+=(a,b)=>{
                try{
                    if(slab.Locked)throw new InvalidOperationException("该板区已锁定，请先解锁再修改设计条件。");
                    var draft=JsonConvert.DeserializeObject<ArrangementMember>(JsonConvert.SerializeObject(slab));var value=Number(offset);if(!value.HasValue)throw new InvalidOperationException("请填写板顶偏移，未降板填 0。");draft.LevelOffset=value.Value;draft.BoundaryRole=role.SelectedIndex==1?"PhysicalComponent":"LayoutRegion";draft.UseCategory=use.Text;draft.SuperimposedDeadLoad=Number(dead);draft.LiveLoad=Number(live);draft.LoadBasis=basis.Text;draft.LoadsReviewed=reviewedLoads.IsChecked==true;
                    var errors=ArrangementEngine.SlabDesignIssues(scheme,draft);if(errors.Count>0)throw new InvalidOperationException(string.Join("\n",errors.Select(x=>x.Message)));
                    RememberScheme(JsonConvert.SerializeObject(scheme));bool geometry=slab.LevelOffset!=draft.LevelOffset||slab.BoundaryRole!=draft.BoundaryRole;
                    slab.LevelOffset=draft.LevelOffset;slab.BoundaryRole=draft.BoundaryRole;slab.UseCategory=draft.UseCategory;slab.SuperimposedDeadLoad=draft.SuperimposedDeadLoad;slab.LiveLoad=draft.LiveLoad;slab.LoadBasis=draft.LoadBasis;slab.LoadsReviewed=draft.LoadsReviewed;slab.Reviewed=false;if(geometry)slab.BearingReviewed=false;scheme.ConfirmedStamp=null;box.Close();Edit();RefreshIssues();Draw();
                }catch(Exception ex){error.Text=ex.Message;}
            };
            var cancel=new Button{Content="取消",Margin=new Thickness(4)};cancel.Click+=(a,b)=>box.Close();buttons.Children.Add(cancel);return box;
        }
        private Window BuildBearingWindow(ArrangementMember slab)
        {
            var box=new Window{Title=slab.Name+" · 逐边支承",Width=1000,Height=740,MinWidth=880,MinHeight=620,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};box.Content=root;
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(feedback);
            var buttons=new WrapPanel();footer.Children.Add(buttons);
            var body=new StackPanel();root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            body.Children.Add(new TextBlock{Text=ArrangementEngine.BearingStatus(project,scheme,slab),FontSize=18,TextWrapping=TextWrapping.Wrap});
            body.Children.Add(new TextBlock{Text=(slab.BoundaryRole=="PhysicalComponent"?"当前轮廓已标记为实际构件边界。":"当前轮廓为板区参考边界。")+"表中的搁置尺寸依据该轮廓与墙实体交叠计算；若实际构件边尚未确定，应先修正构件边界再核对。未自动生成分析约束，也未执行承载验算。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)});
            var support=ArrangementEngine.Supports(project,scheme,slab,slab.Direction);
            var allEdges=ArrangementEngine.InspectEdges(project,scheme,slab);body.Children.Add(new TextBlock{Text="当前跨向："+(slab.Direction??"未定")+"。四边均列出几何接触。"+(slab.CantileverDirection==null?"搁置核对采用当前跨向的两条支承边。红线表示当前跨向缺口。":"搁置核对采用指定的悬挑根边。红线表示根边支承缺口。"),TextWrapping=TextWrapping.Wrap});
            var table=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,MaxHeight=250};body.Children.Add(table);
            foreach(var c in new[]{new[]{"板边","Name"},new[]{"用途","Role"},new[]{"总长 mm","Length"},new[]{"已覆盖 mm","CoveredLength"},new[]{"最小搁置 mm","MinimumContactWidth"},new[]{"尺寸完整","WidthStatus"}})table.Columns.Add(new DataGridTextColumn{Header=c[0],Binding=new System.Windows.Data.Binding(c[1]){StringFormat=c[1]=="Name"||c[1]=="Role"||c[1]=="WidthStatus"?null:"0.##"},MinWidth=130,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            table.ItemsSource=allEdges;
            foreach(var edge in allEdges)body.Children.Add(new TextBlock{Text=edge.Name+" → "+string.Join("、",edge.Spans.Select(x=>scheme.Members.First(w=>w.Id==x.WallId).Name).Distinct()),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)});
            var segments=new DataGrid{IsReadOnly=true,AutoGenerateColumns=true,ColumnWidth=new DataGridLength(150),CanUserAddRows=false,MaxHeight=230,ItemsSource=allEdges.SelectMany(edge=>edge.Spans.Select(span=>new{板边=edge.Name,起点=span.Start,终点=span.End,接触宽度=span.ContactWidth,支承墙=scheme.Members.First(w=>w.Id==span.WallId).Name})).ToList()};body.Children.Add(new Expander{Header="分段支承明细（图纸坐标 mm）",Content=segments});
            var displaySupport=new ArrangementSupport{Edges=allEdges,MissingEdges=support.MissingEdges};
            var preview=new Canvas{Height=180,Background=Brushes.WhiteSmoke,ClipToBounds=true};body.Children.Add(preview);Action redraw=()=>DrawBearingPreview(preview,slab,displaySupport,table.SelectedItem as BearingEdge);preview.SizeChanged+=(s,e)=>redraw();table.SelectionChanged+=(s,e)=>redraw();
            var minimum=Field(body,"要求的有效搁置长度 mm（按本项目构造依据填写）",N(slab.RequiredBearing));
            var connectionValues=new[]{"Unknown","Simple","Continuous","Elastic","Custom"};var connectionLabels=new[]{"待核定","简支","连续","弹性","其他"};var connection=Pick(body,"连接类型（仅记录设计条件）",connectionLabels,connectionLabels[Math.Max(0,Array.IndexOf(connectionValues,slab.ConnectionType))]);

            var installationValues=new[]{"Unknown","TemporaryRequired","NoTemporaryRequired"};var installationLabels=new[]{"待核定","需要临时支撑","经核定无需临时支撑"};var installation=Pick(body,"安装阶段支撑",installationLabels,installationLabels[Math.Max(0,Array.IndexOf(installationValues,slab.InstallationSupport))]);

            var basis=Field(body,"构造、连接及安装阶段依据",slab.ConnectionBasis,true);var check=new CheckBox{Content="已核对上述构造条件（不代表验算通过）",IsChecked=slab.BearingReviewed,Margin=new Thickness(0,8,0,8)};body.Children.Add(check);
            minimum.TextChanged+=(s,e)=>check.IsChecked=false;basis.TextChanged+=(s,e)=>check.IsChecked=false;connection.SelectionChanged+=(s,e)=>check.IsChecked=false;installation.SelectionChanged+=(s,e)=>check.IsChecked=false;
            var save=new Button{Content="保存构造条件",Margin=new Thickness(4)};WorkflowUi.Primary(save);buttons.Children.Add(save);
            save.Click+=(sender,args)=>{
                try{
                    var draft=JsonConvert.DeserializeObject<ArrangementMember>(JsonConvert.SerializeObject(slab));draft.RequiredBearing=Number(minimum);draft.ConnectionType=connectionValues[connection.SelectedIndex];draft.InstallationSupport=installationValues[installation.SelectedIndex];draft.ConnectionBasis=basis.Text;draft.BearingReviewed=check.IsChecked==true;
                    var issues=ArrangementEngine.BearingIssues(project,scheme,draft);if(draft.BearingReviewed&&issues.Count>0)throw new InvalidOperationException(string.Join("\n",issues.Select(i=>i.Message)));
                    if(draft.RequiredBearing.HasValue&&draft.RequiredBearing<=0)throw new InvalidOperationException("要求搁置长度必须大于零。");
                    RememberScheme(JsonConvert.SerializeObject(scheme));slab.RequiredBearing=draft.RequiredBearing;slab.ConnectionType=draft.ConnectionType;slab.InstallationSupport=draft.InstallationSupport;slab.ConnectionBasis=draft.ConnectionBasis;slab.BearingReviewed=draft.BearingReviewed;scheme.ConfirmedStamp=null;
                    box.Close();Edit();RefreshIssues();Draw();
                }catch(Exception ex){feedback.Text=ex.Message;}
            };
            var cancel=new Button{Content="取消",Margin=new Thickness(4)};cancel.Click+=(s,e)=>box.Close();buttons.Children.Add(cancel);return box;
        }
        private void DrawBearingPreview(Canvas target,ArrangementMember slab,ArrangementSupport support,BearingEdge selectedEdge)
        {
            target.Children.Clear();var g=ArrangementEngine.Geometry(scheme,slab);if(g.Length<6||target.ActualWidth<20)return;
            double x0=g.Where((v,i)=>i%2==0).Min(),x1=g.Where((v,i)=>i%2==0).Max(),y0=g.Where((v,i)=>i%2==1).Min(),y1=g.Where((v,i)=>i%2==1).Max();double k=Math.Min((target.ActualWidth-60)/Math.Max(1,x1-x0),(target.Height-35)/Math.Max(1,y1-y0));
            Func<double,double,Point> point=(x,y)=>new Point(30+(x-x0)*k,15+(y1-y)*k);
            Action<double[],Brush,double> line=(z,color,width)=>{var a=point(z[0],z[1]);var b=point(z[2],z[3]);target.Children.Add(new Line{X1=a.X,Y1=a.Y,X2=b.X,Y2=b.Y,Stroke=color,StrokeThickness=width});};
            for(int i=0;i<g.Length;i+=2)line(new[]{g[i],g[i+1],g[(i+2)%g.Length],g[(i+3)%g.Length]},Brushes.SlateGray,1);
            foreach(var edge in support.Edges)line(edge.Coordinates,edge==selectedEdge?Brushes.RoyalBlue:Brushes.Teal,4);
            foreach(var gap in support.MissingEdges)line(gap,Brushes.Crimson,5);
        }
        private void ReviewSourceChanges()
        {
            Need();var box=Dialog("来源变化与关联更新",850);var panel=(StackPanel)((ScrollViewer)box.Content).Content;
            var changes=ArrangementEngine.InputChanges(project,scheme);panel.Children.Add(new TextBlock{Text="尺寸与说明可更新来源依据。几何关联更新仅处理未手工修改的独立来源对象；锁定、合并、分区、跨层或整体图纸变化会阻止更新并保留当前方案。",TextWrapping=TextWrapping.Wrap});
            foreach(var c in changes){panel.Children.Add(new TextBlock{Text=c.ToString(),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)});foreach(var id in c.AffectedIds){var m=scheme.Members.First(x=>x.Id==id);panel.Children.Add(new TextBlock{Text="  "+m.Name,Foreground=Brushes.DimGray});}}
            var error=new TextBlock{TextWrapping=TextWrapping.Wrap};panel.Children.Add(error);
            var geometry=new Button{Content="关联更新未修改的源几何",Margin=new Thickness(4)};panel.Children.Add(geometry);geometry.Click+=(sender,args)=>{try{var before=JsonConvert.SerializeObject(scheme);int n=ArrangementEngine.RefreshInputGeometry(project,scheme);RememberScheme(before);box.Close();BindSchemes();RefreshIssues();Draw();status.Text="已关联更新 "+n+" 项来源变化，受影响对象需重新核对。";}catch(Exception ex){error.Text=ex.Message;}};

            var apply=new Button{Content="更新尺寸与说明，保留布置",Margin=new Thickness(4)};panel.Children.Add(apply);
            apply.Click+=(s,e)=>{try{var before=JsonConvert.SerializeObject(scheme);int count=ArrangementEngine.RefreshInputParameters(project,scheme);RememberScheme(before);box.Close();BindMembers();RefreshIssues();status.Text="已更新 "+count+" 项来源变化，相关对象已取消核对。";}catch(Exception ex){error.Text=ex.Message;}};
            WorkflowWindows.ShowChild(this,box);
        }
    }
}
