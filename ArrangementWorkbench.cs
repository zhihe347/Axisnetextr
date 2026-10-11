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
    public sealed class ArrangementWorkbench : Window
    {
        private readonly ExternalCommandData data;
        private ArchitecturalProject project;
        private ArrangementScheme scheme;
        private ArrangementMember selected;
        private readonly ComboBox schemes=new ComboBox{MinWidth=210,Margin=new Thickness(4)};
        private readonly ComboBox floors=new ComboBox{MinWidth=180,DisplayMemberPath="Name",Margin=new Thickness(4)};
        private readonly ListBox members=new ListBox{SelectionMode=SelectionMode.Extended};
        private readonly ListBox problems=new ListBox{MaxHeight=155};
        private readonly Canvas canvas=new Canvas{Background=Brushes.White,ClipToBounds=true,Focusable=true};
        private readonly StackPanel editor=new StackPanel{Margin=new Thickness(14)};
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
        private readonly TextBlock summary=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
        private readonly CheckBox overlay=new CheckBox{Content="叠加相邻楼层",Margin=new Thickness(10),VerticalAlignment=VerticalAlignment.Center};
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
            data=d;project=sample??ArchitecturalWorkflowHost.Current(d.Document);if(project.Structure==null)project.Structure=new ArrangementWorkspace();
            Title="结构布置 · 墙板方案工作台";Width=1420;Height=900;MinWidth=1100;MinHeight=740;FontFamily=new FontFamily("Microsoft YaHei");FontSize=14;Background=Brushes.White;
            if(Application.Current!=null)Owner=Application.Current.MainWindow;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var root=new DockPanel{Margin=new Thickness(14),Background=Brushes.White};Content=root;
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(new TextBlock{Text="结构布置",FontSize=25,FontWeight=FontWeights.SemiBold,Margin=new Thickness(6)});
            top.Children.Add(new TextBlock{Text="先统一参数，再看图判断：保留哪些墙、板往哪里跨、还有哪些问题。正常对象整案确认。",Foreground=Brushes.DimGray,Margin=new Thickness(6)});
            var bar=new WrapPanel();top.Children.Add(bar);
            Button(bar,"① 参数与楼层标高",()=>{if(scheme==null)Generate();Conditions();});Button(bar,"② 生成布置",Generate);Button(bar,"③ 看布置依据",Explain);

            bar.Children.Add(schemes);bar.Children.Add(floors);Button(bar,"适合窗口",Fit);bar.Children.Add(overlay);
            var tools=new WrapPanel();top.Children.Add(new Expander{Header="更多操作 · 修改、备选与项目记录",Content=tools,Margin=new Thickness(6)});
            Button(tools,"返回建筑图纸",()=>{if(data==null)return;Close();new Cmd_ArchitecturalDrawingWizard().Execute(data);});Button(tools,"打开记录",Load);Button(tools,"保存记录",Save);
            Button(tools,"复制方案",()=>Copy(false));Button(tools,"方向备选",()=>Copy(true));Button(tools,"减墙候选",Reduced);Button(tools,"比较方案",Compare);Button(tools,"批量参数",Batch);Button(tools,"合并选中墙",Merge);
            Button(tools,"沿 X 切板区",()=>BeginSplit("X"));Button(tools,"沿 Y 切板区",()=>BeginSplit("Y"));Button(tools,"检查问题",RefreshIssues);Button(tools,"进入划分预览",OpenSlicing);
            var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var commands=new WrapPanel();bottom.Children.Add(commands);Button(commands,"已核对，同步楼层并生成模型",Adopt);Button(commands,"保存当前方案",Save);Button(commands,"关闭",Close);
            bottom.Children.Add(summary);bottom.Children.Add(problems);bottom.Children.Add(status);
            var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(210)});grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(310)});root.Children.Add(grid);
            var left=new DockPanel();left.Children.Add(members);grid.Children.Add(left);Grid.SetColumn(canvas,1);grid.Children.Add(canvas);
            var scroll=new ScrollViewer{Content=editor,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Grid.SetColumn(scroll,2);grid.Children.Add(scroll);
            schemes.SelectionChanged+=(s,e)=>Run(()=>{if(binding)return;SaveEditor();scheme=schemes.SelectedItem as ArrangementScheme;project.Structure.SelectedId=scheme?.Id;BindFloors();});
            floors.SelectionChanged+=(s,e)=>Run(()=>{if(binding)return;SaveEditor();BindMembers();Fit();});
            members.SelectionChanged+=(s,e)=>Run(()=>{if(binding)return;SaveEditor();selected=members.SelectedItem as ArrangementMember;Edit();Draw();});
            overlay.Checked+=(s,e)=>Draw();overlay.Unchecked+=(s,e)=>Draw();canvas.SizeChanged+=(s,e)=>Fit();
            canvas.MouseWheel+=(s,e)=>{var q=e.GetPosition(canvas);double factor=e.Delta>0?1.15:1/1.15;scale*=factor;ox=q.X-(q.X-ox)*factor;oy=q.Y-(q.Y-oy)*factor;Draw();e.Handled=true;};
            canvas.MouseDown+=(s,e)=>Run(()=>Down(e));canvas.MouseMove+=(s,e)=>{if(pan.HasValue&&e.MiddleButton==MouseButtonState.Pressed){var q=e.GetPosition(canvas);ox+=q.X-pan.Value.X;oy+=q.Y-pan.Value.Y;pan=q;Draw();}};
            canvas.MouseUp+=(s,e)=>{pan=null;canvas.ReleaseMouseCapture();};PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){action=null;status.Text="已取消绘图操作。";}};
            problems.SelectionChanged+=(s,e)=>Run(()=>LocateIssue(problems.SelectedItem as ArrangementIssue));
            Closing+=(s,e)=>{try{SaveEditor();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);}catch(Exception ex){e.Cancel=true;MessageBox.Show(ex.Message,"请修正输入");}};
            BindSchemes();status.Text="蓝色为结构墙，绿色为板区，箭头为跨度方向；橙色虚线为相邻层。滚轮缩放，中键平移。";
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
        private void Run(Action a){try{a();}catch(Exception ex){status.Text=ex.Message;MessageBox.Show(this,ex.Message,"结构布置");}}
        private void Button(Panel p,string text,Action a){var b=new Button{Content=text,Padding=new Thickness(10,7,10,7),Margin=new Thickness(4),MinHeight=34};b.Click+=(s,e)=>Run(()=>{SaveEditor();a();});p.Children.Add(b);}
        private TextBox Field(Panel p,string caption,string value,bool multiline=false)
        {p.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,8,0,4),TextWrapping=TextWrapping.Wrap});var t=new TextBox{Text=value??"",Padding=new Thickness(6),MinHeight=32,AcceptsReturn=multiline,TextWrapping=TextWrapping.Wrap};if(multiline)t.MinHeight=65;p.Children.Add(t);return t;}
        private ComboBox Pick(Panel p,string caption,IEnumerable<string> options,string value)
        {p.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,8,0,4)});var b=new ComboBox{ItemsSource=options,SelectedItem=value,MinHeight=32};p.Children.Add(b);return b;}
        private void Need(){if(scheme==null)throw new InvalidOperationException("请先生成或选择候选方案。");}
        private void Adopt()
        {
            Need();var issues=ArrangementEngine.Check(project,scheme);if(issues.Any(e=>e.Blocking)){RefreshIssues();status.Text="请先处理下方明确的问题；无需逐对象勾选。";return;}
            foreach(var m in scheme.Members){m.Reviewed=true;if(string.IsNullOrWhiteSpace(m.Note))m.Note="用户对照建筑底图、支承关系及方案问题清单完成整案核对。";}
            if(!string.IsNullOrWhiteSpace(scheme.AdjustmentNote))scheme.AdjustmentsAccepted=true;
            BindMembers();Confirm();if(data!=null){ArrangementModelHost.SynchronizeFloors(data.Document,scheme);Confirm();}Build();
        }
        private void Explain()
        {
            Need();var box=Dialog("布置依据 · 可以核对什么",780);var panel=(StackPanel)((ScrollViewer)box.Content).Content;
            panel.Children.Add(new TextBlock{Text="当前是几何布置建议。以下逐层列出实际支承、跨度和未解决问题；没有给出承载力通过结论。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
            panel.Children.Add(new TextBlock{Text=scheme.IntegralWallPanels?"支承体系：整体预制墙板。门窗洞顶低于板底时，洞顶连续墙体计入支承，不要求另设独立过梁。":"支承体系：未采用整体墙板，墙洞投影不计入支承。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
            foreach(var f in scheme.Floors)
            {
                panel.Children.Add(new TextBlock{Text=f.Name,FontSize=20,FontWeight=FontWeights.Bold,Margin=new Thickness(0,12,0,6)});
                foreach(var slab in scheme.Members.Where(m=>m.FloorId==f.SourceId&&m.Kind=="slab"&&m.Included))
                {
                    var support=ArrangementEngine.Supports(project,scheme,slab,slab.Direction);var g=ArrangementEngine.Geometry(scheme,slab);int axis=slab.Direction=="X"?0:1;
                    string span=g.Length==8?(g.Where((v,i)=>i%2==axis).Max()-g.Where((v,i)=>i%2==axis).Min()).ToString("0.##")+" mm":"未确定";
                    panel.Children.Add(new TextBlock{Text=slab.Name+"：跨度方向 "+(slab.Direction??"未定")+"，几何跨度 "+span+"\n支承墙："+string.Join("、",support.WallIds.Select(id=>scheme.Members.First(m=>m.Id==id).Name))+"\n"+(support.Complete?"两侧墙板在支承标高处几何连续；还需承载及连接验证。":support.CandidateComplete?"整体墙板支承路线已匹配，待补洞口尺寸后确认；无需重画板区。":"支承不完整，不能据此采用。"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,12)});
                }
                string excluded=string.Join("、",scheme.Members.Where(m=>m.FloorId==f.SourceId&&!m.Included).Select(m=>m.Name));if(excluded.Length>0)panel.Children.Add(new TextBlock{Text="未纳入："+excluded,TextWrapping=TextWrapping.Wrap});
            }
            foreach(var issue in ArrangementEngine.Check(project,scheme))panel.Children.Add(new TextBlock{Text=issue.ToString(),TextWrapping=TextWrapping.Wrap,Foreground=Brushes.DarkOrange,Margin=new Thickness(0,4,0,4)});
            box.ShowDialog();
        }
        private void BindSchemes()
        {binding=true;schemes.ItemsSource=null;schemes.ItemsSource=project.Structure.Schemes;scheme=project.Structure.Schemes.FirstOrDefault(x=>x.Id==project.Structure.SelectedId)??project.Structure.Schemes.FirstOrDefault();schemes.SelectedItem=scheme;project.Structure.SelectedId=scheme?.Id;binding=false;BindFloors();}
        private void BindFloors()
        {binding=true;var id=Floor?.SourceId;floors.ItemsSource=null;floors.ItemsSource=scheme?.Floors;floors.SelectedItem=scheme?.Floors.FirstOrDefault(x=>x.SourceId==id)??scheme?.Floors.FirstOrDefault();binding=false;BindMembers();RefreshIssues();Fit();}
        private void BindMembers()
        {binding=true;var id=selected?.Id;members.ItemsSource=null;members.ItemsSource=scheme?.Members.Where(m=>m.FloorId==Floor?.SourceId).ToList();selected=scheme?.Members.FirstOrDefault(m=>m.Id==id&&m.FloorId==Floor?.SourceId);members.SelectedItem=selected;binding=false;Edit();}
        private void Edit()
        {
            editor.Children.Clear();name=null;saveConstruction=null;if(selected==null){editor.Children.Add(new TextBlock{Text="点击图上的墙或板区查看属性。也可在左侧按 Ctrl 多选墙，再合并为逻辑墙。",TextWrapping=TextWrapping.Wrap});return;}
            editor.Children.Add(new TextBlock{Text=selected.Kind=="wall"?"结构墙":"结构板区",FontSize=19,FontWeight=FontWeights.SemiBold});
            name=Field(editor,"名称",selected.Name);included=new CheckBox{Content="纳入结构方案",IsChecked=selected.Included,Margin=new Thickness(0,10,0,6)};editor.Children.Add(included);
            locked=new CheckBox{Content="锁定几何及候选调整",IsChecked=selected.Locked};editor.Children.Add(locked);
            thickness=Field(editor,"结构厚度 mm（独立于建筑识别值）",N(selected.Thickness));
            if(selected.Kind=="wall")
            {
                editor.Children.Add(new TextBlock{Text="墙板构造在构件智能划分时按楼层和内外侧统一生成。首层、标准层、屋面层分别处理，搭接朝内、企口朝外。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10),Foreground=Brushes.DimGray});
            }
            material=Pick(editor,"材料等级",Enum.GetNames(typeof(ConcreteStrength)),selected.Material);
            grade=null;direction=null;if(selected.Kind=="wall")grade=Pick(editor,"抗震等级（需有设计依据）",new[]{"1","2","3","4"},selected.SeismicGrade?.ToString());
            else direction=Pick(editor,"板跨方向",new[]{"X","Y"},selected.Direction);
            var detail=new StackPanel();editor.Children.Add(new Expander{Header="高级 · 坐标与逐项记录",Content=detail,Margin=new Thickness(0,10,0,0)});coordinates=Field(detail,"本层坐标 mm · x,y; x,y",selected.Coordinates,true);coordinates.IsReadOnly=selected.Locked;
            note=Field(detail,"选择或排除依据",selected.Note,true);reviewed=new CheckBox{Content="已核对本对象",IsChecked=selected.Reviewed,Margin=new Thickness(0,10,0,6)};detail.Children.Add(reviewed);
            thickness.TextChanged+=(s,e)=>reviewed.IsChecked=false;coordinates.TextChanged+=(s,e)=>reviewed.IsChecked=false;
            material.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;if(grade!=null)grade.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;if(direction!=null)direction.SelectionChanged+=(s,e)=>reviewed.IsChecked=false;
            included.Checked+=(s,e)=>reviewed.IsChecked=false;included.Unchecked+=(s,e)=>reviewed.IsChecked=false;
            Button(editor,"应用修改并检查",()=>{SaveEditor();BindMembers();RefreshIssues();Draw();});
            if(selected.Kind=="wall")foreach(var opening in ArrangementEngine.Openings(project,selected))
            {
                var target=opening;editor.Children.Add(new TextBlock{Text="洞口 · "+target.Label,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,0)});
                var openingHeight=Field(editor,"洞高 mm",N(target.Height));var openingSill=ArchitecturalTopology.IsDoor(target)?null:Field(editor,"窗台高 mm",N(target.Sill));
                Button(editor,"应用洞口尺寸并检查",()=>{
                    if(!ArchitecturalWorkflow.ArchitectureCurrent(project))throw new InvalidOperationException("建筑来源已改变，请先返回建筑图纸核对。");
                    var h=Number(openingHeight);var si=openingSill==null?0:Number(openingSill);var floor=scheme.Floors.Single(f=>f.SourceId==target.SourceId);
                    if(!h.HasValue||h<=0||!si.HasValue||si<0||!floor.Top.HasValue||!floor.Bottom.HasValue||h+si>floor.Top-floor.Bottom)throw new InvalidOperationException("请填写有效洞口尺寸，且洞顶不得超过层高。");
                    target.Height=h;target.Sill=si;target.Reviewed=true;project.ArchitectureStamp=ArchitecturalWorkflow.Stamp(project);project.ArrangementStamp=null;scheme.InputStamp=ArchitecturalWorkflow.Stamp(project);scheme.ConfirmedStamp=null;BindMembers();RefreshIssues();Draw();
                });
            }
            if(selected.Kind=="slab")try{var r=ArrangementEngine.Supports(project,scheme,selected,selected.Direction);editor.Children.Add(new TextBlock{Text="支承："+(r.Complete?"几何连续":r.CandidateComplete?"路线已匹配，待补洞口尺寸":"未完整匹配")+"\n"+string.Join("、",r.WallIds.Select(id=>scheme.Members.First(x=>x.Id==id).Name)),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});}catch{}
            else editor.Children.Add(new TextBlock{Text="关联洞口："+ArrangementEngine.Openings(project,selected).Count+"；建筑来源："+selected.SourceIds.Count,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});
        }
        private static string N(double? n){return n.HasValue?n.Value.ToString("R",CultureInfo.InvariantCulture):"";}
        private static double? Number(TextBox t){if(string.IsNullOrWhiteSpace(t.Text))return null;double n;if(!double.TryParse(t.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!StructuralLayoutWorkflow.Finite(n))throw new InvalidOperationException("请输入有限数值："+t.Text);return n;}
        private void SaveEditor()
        {
            if(binding||selected==null||name==null)return;
            double? t=Number(thickness);ArchitecturalWorkflow.Points(coordinates.Text);bool geometryChanged=selected.Coordinates!=coordinates.Text;
            if(selected.Locked&&(geometryChanged||selected.Included!=(included.IsChecked==true)))throw new InvalidOperationException("对象已锁定；先取消锁定并应用，再修改几何或纳入状态。");
            string before=ArrangementEngine.Stamp(scheme);
            saveConstruction?.Invoke();
            selected.Name=name.Text;selected.Thickness=t;selected.Material=material.SelectedItem as string;selected.Direction=direction?.SelectedItem as string;selected.SeismicGrade=grade?.SelectedItem==null?(int?)null:int.Parse((string)grade.SelectedItem,CultureInfo.InvariantCulture);
            selected.Included=included.IsChecked==true;selected.Locked=locked.IsChecked==true;selected.Coordinates=coordinates.Text;selected.Note=note.Text;selected.Reviewed=reviewed.IsChecked==true;
            if(geometryChanged)scheme.AdjustmentsAccepted=false;
            if(before!=ArrangementEngine.Stamp(scheme))scheme.ConfirmedStamp=null;
        }
        private void Generate()
        {
            if(data!=null)ArrangementModelHost.VerifyFiles(project);
            if(scheme!=null&&scheme.InputStamp==ArchitecturalWorkflow.Stamp(project)&&ArchitecturalWorkflow.ArchitectureCurrent(project))
            {int junctions=ArrangementEngine.ResolveWallJunctions(scheme);int prepared=ArrangementEngine.PrepareSlabs(project,scheme);ArrangementEngine.ProposeDirections(project,scheme,false);BindMembers();RefreshIssues();Fit();status.Text="已对齐 "+junctions+" 面交接墙，整理 "+prepared+" 个板区并更新跨度建议，保留设计参数、墙体选择及锁定对象。分区线不代表新增支承。";return;}
            var s=ArrangementEngine.Create(project,"方案 "+(project.Structure.Schemes.Count+1));
            if(data!=null){var views=ArrangementModelHost.Floors(data.Document);foreach(var f in s.Floors){var matches=views.Where(v=>v.ViewName==f.Name).ToList();if(matches.Count==1){f.ViewId=matches[0].UniqueId;f.Bottom=matches[0].BotLevel;f.Top=matches[0].TopLevel;}}}
            project.Structure.Schemes.Add(s);project.Structure.SelectedId=s.Id;selected=null;BindSchemes();
        }
        private void Copy(bool alternate)
        {Need();var copy=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(scheme));copy.Id=Guid.NewGuid().ToString();copy.Name=scheme.Name+(alternate?" · 方向备选":" · 副本");copy.ConfirmedStamp=null;if(alternate)ArrangementEngine.ProposeDirections(project,copy,true);project.Structure.Schemes.Add(copy);project.Structure.SelectedId=copy.Id;selected=null;BindSchemes();}
        private void Reduced()
        {Need();var copy=JsonConvert.DeserializeObject<ArrangementScheme>(JsonConvert.SerializeObject(scheme));copy.Id=Guid.NewGuid().ToString();copy.Name=scheme.Name+" · 减墙几何候选";int n=ArrangementEngine.ProposeReducedWalls(project,copy);if(n==0){status.Text="当前约束下没有可建议减少的墙。";return;}project.Structure.Schemes.Add(copy);project.Structure.SelectedId=copy.Id;selected=null;BindSchemes();status.Text="提出 "+n+" 面墙的排除建议，均待核对。需另行评价抗侧力及荷载，不代表结构最优方案。";}
        private void OpenSlicing()
        {Need();if(data==null)throw new InvalidOperationException("离线预览不能运行划分。");HashSet<string> ids;string reason;if(!ArrangementModelHost.TrySelection(data.Document,project,out ids,out reason))throw new InvalidOperationException(reason);Close();new Cmd_06_ModularSlicing().Execute(data);}
        private void RefreshIssues()
        {
            if(scheme==null){problems.ItemsSource=null;summary.Text="尚未生成候选。建筑信息须先核对完成。";return;}
            var issues=ArrangementEngine.Check(project,scheme);
            foreach(var suffix in new[]{"结构厚度未核定。","材料等级未核定。","抗震等级须显式填写 1–4。"})
            {var group=issues.Where(i=>i.Message.EndsWith(suffix,StringComparison.Ordinal)).ToList();if(group.Count==0)continue;issues.RemoveAll(i=>group.Contains(i));issues.Insert(0,new ArrangementIssue{Message="统一设计条件："+group.Count+" 个构件"+suffix});}
            problems.ItemsSource=issues;summary.Text=scheme.Name+" · "+scheme.Floors.Count+" 层 · "+scheme.Members.Count(m=>m.Included&&m.Kind=="wall")+" 面墙 · "+scheme.Members.Count(m=>m.Included&&m.Kind=="slab")+" 个板区 · "+issues.Count(i=>i.Blocking)+" 项需处理 · "+issues.Count(i=>!i.Blocking)+" 项提示";
        }
        private void Confirm(){Need();if(data!=null)ArrangementModelHost.VerifyFiles(project);ArrangementEngine.Confirm(project,scheme);RefreshIssues();status.Text="方案已确认。可生成模型；结构计算及连接深化仍由后续步骤完成。";}
        private void Build(){Need();if(data==null)throw new InvalidOperationException("离线预览不写入模型。");status.Text=ArrangementModelHost.Build(data,project,scheme);}
        private void Compare(){Need();var box=Dialog("方案比较",720);var p=(StackPanel)((ScrollViewer)box.Content).Content;foreach(var s in project.Structure.Schemes)p.Children.Add(new TextBlock{Text=ArrangementEngine.Summary(project,s)+"\n"+ArrangementEngine.FabricationEstimate(s),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,12,5,12)});box.ShowDialog();}
        private Window Dialog(string title,double width=570){return new Window{Title=title,Owner=IsVisible?this:null,Width=width,Height=680,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily,FontSize=14,Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new StackPanel{Margin=new Thickness(20)}}};}
        private void Conditions(){BuildConditionsWindow().ShowDialog();}
        private Window BuildConditionsWindow()
        {
            Need();var box=Dialog("楼层与设计条件",660);var p=(StackPanel)((ScrollViewer)box.Content).Content;var title=Field(p,"方案名称",scheme.Name);var integral=new CheckBox{Content="整体预制墙板：洞顶连续墙体参与支承",IsChecked=scheme.IntegralWallPanels,Margin=new Thickness(0,10,0,0)};p.Children.Add(integral);
            p.Children.Add(new TextBlock{Text="统一应用到全楼未锁定构件；留空保持原值。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)});
            var wall=Field(p,"结构墙厚 mm",null);var slab=Field(p,"板厚 mm",null);var mat=Pick(p,"材料等级",Enum.GetNames(typeof(ConcreteStrength)),null);var gr=Pick(p,"墙抗震等级",new[]{"1","2","3","4"},null);
            p.Children.Add(new TextBlock{Text="标高单位为 mm。保存同步或生成模型时，会创建／复用匹配标高的建模楼层；原楼层及已有内容保留。也可直接采用所选宿主楼层标高。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});var rows=new List<Tuple<ArrangementFloor,TextBox,TextBox,TextBox,TextBox,ComboBox>>();var views=data==null?new List<View>():ArrangementModelHost.Floors(data.Document);
            foreach(var f in scheme.Floors)
            {
                p.Children.Add(new TextBlock{Text=f.Name,FontSize=18,Margin=new Thickness(0,16,0,0)});
                var levels=new UniformGrid{Columns=2};p.Children.Add(levels);var lower=new StackPanel{Margin=new Thickness(0,0,8,0)};var upper=new StackPanel();levels.Children.Add(lower);levels.Children.Add(upper);
                var b=Field(lower,"底标高 mm",N(f.Bottom));var t=Field(upper,"顶标高 mm（楼板顶）",N(f.Top));var offsets=new StackPanel();p.Children.Add(new Expander{Header="楼层对齐偏移",Content=offsets});var x=Field(offsets,"偏移 X mm",N(f.OffsetX));var y=Field(offsets,"偏移 Y mm",N(f.OffsetY));
                p.Children.Add(new TextBlock{Text="对应宿主楼层",Margin=new Thickness(0,8,0,4)});var pick=new ComboBox{ItemsSource=views,DisplayMemberPath="ViewName",SelectedItem=views.FirstOrDefault(v=>v.UniqueId==f.ViewId),MinHeight=32};p.Children.Add(pick);rows.Add(Tuple.Create(f,b,t,x,y,pick));var hostLevels=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0),Foreground=Brushes.DimGray};p.Children.Add(hostLevels);Action showHost=()=>{var v=pick.SelectedItem as View;hostLevels.Text=v==null?"尚未映射：保存同步时自动匹配或创建。":"宿主当前标高："+v.BotLevel+" ～ "+v.TopLevel+" mm";};pick.SelectionChanged+=(sender,args)=>showHost();showHost();Button(p,"采用所选楼层标高",()=>{var v=pick.SelectedItem as View;if(v==null)throw new InvalidOperationException("请先选择对应宿主楼层。");b.Text=N(v.BotLevel);t.Text=N(v.TopLevel);});
            }
            var advanced=new StackPanel();p.Children.Add(new Expander{Header="可选 · 运输及吊装预估",Content=advanced,Margin=new Thickness(0,12,0,0)});
            var transport=Field(advanced,"运输控制宽度 mm（用于预估）",N(scheme.TransportWidthLimit));var mass=Field(advanced,"单块吊装控制重量 kg（用于预估）",N(scheme.TransportMassLimitKg));var density=Field(advanced,"材料密度 kg/m³（用于预估）",N(scheme.DensityKgM3));
            var records=new StackPanel();p.Children.Add(new Expander{Header="可选 · 设计说明与自动调整记录",Content=records});var foundation=Field(records,"基础与底部边界依据",scheme.FoundationNote,true);var diaphragm=Field(records,"全预制楼板支承、板缝及面内传力假定",scheme.DiaphragmNote,true);var engineering=Field(records,"方案核对记录（与结构验算结果分开）",scheme.EngineeringNote,true);var adjustment=Field(records,"几何调整/板区拆分记录",scheme.AdjustmentNote,true);var accepted=new CheckBox{Content="已核对并接受本方案的几何调整",IsChecked=scheme.AdjustmentsAccepted,Margin=new Thickness(0,10,0,5)};records.Children.Add(accepted);
            Action commit=()=>{var wallValue=Number(wall);var slabValue=Number(slab);if(wallValue<=0||slabValue<=0)throw new InvalidOperationException("厚度必须大于零。");var widthValue=Number(transport);var massValue=Number(mass);var densityValue=Number(density);if(widthValue<=0||massValue<=0||densityValue<=0)throw new InvalidOperationException("装配预估参数必须大于零。");var parsed=rows.Select(r=>new{Row=r,B=Number(r.Item2),T=Number(r.Item3),X=Number(r.Item4),Y=Number(r.Item5)}).ToList();if(parsed.Any(r=>!r.X.HasValue||!r.Y.HasValue||!r.B.HasValue||!r.T.HasValue||r.T<=r.B))throw new InvalidOperationException("所有楼层须填写有效标高和偏移。");foreach(var r in parsed){r.Row.Item1.Bottom=r.B;r.Row.Item1.Top=r.T;r.Row.Item1.OffsetX=r.X.Value;r.Row.Item1.OffsetY=r.Y.Value;r.Row.Item1.ViewId=(r.Row.Item6.SelectedItem as View)?.UniqueId;}foreach(var member in scheme.Members.Where(m=>!m.Locked)){var value=member.Kind=="wall"?wallValue:slabValue;if(value.HasValue)member.Thickness=value;if(mat.SelectedItem!=null)member.Material=(string)mat.SelectedItem;if(member.Kind=="wall"&&gr.SelectedItem!=null)member.SeismicGrade=int.Parse((string)gr.SelectedItem);if(value.HasValue||mat.SelectedItem!=null||gr.SelectedItem!=null)member.Reviewed=false;}scheme.IntegralWallPanels=integral.IsChecked==true;scheme.TransportWidthLimit=widthValue;scheme.TransportMassLimitKg=massValue;scheme.DensityKgM3=densityValue;scheme.Name=title.Text;scheme.FoundationNote=foundation.Text;scheme.DiaphragmNote=diaphragm.Text;scheme.EngineeringNote=engineering.Text;scheme.AdjustmentNote=adjustment.Text;scheme.AdjustmentsAccepted=accepted.IsChecked==true;scheme.ConfirmedStamp=null;};
            var scroller=(ScrollViewer)box.Content;var root=new DockPanel{Background=Brushes.White};var actions=new WrapPanel{Margin=new Thickness(12)};DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);box.Content=null;root.Children.Add(scroller);box.Content=root;Button(actions,"保存并同步建模楼层",()=>{commit();if(data==null)throw new InvalidOperationException("离线预览不能同步宿主楼层。");int count=ArrangementModelHost.SynchronizeFloors(data.Document,scheme);box.Close();BindSchemes();status.Text="标高与建模楼层已同步，新建 "+count+" 个匹配楼层；原楼层保留。现在可核对并生成模型。";});
            Button(actions,"仅保存条件，暂不同步",()=>{commit();box.Close();BindSchemes();});return box;
        }
        private void Batch()
        {
            Need();var box=Dialog("当前楼层批量参数");var p=(StackPanel)((ScrollViewer)box.Content).Content;p.Children.Add(new TextBlock{Text="只更新当前楼层未锁定对象。空白字段保持原值；应用后需重新核对对象。",TextWrapping=TextWrapping.Wrap});
            var wall=Field(p,"结构墙厚 mm",null);var slab=Field(p,"板厚 mm",null);var mat=Pick(p,"材料",Enum.GetNames(typeof(ConcreteStrength)),null);var gr=Pick(p,"墙抗震等级",new[]{"1","2","3","4"},null);
            Button(p,"应用到当前楼层",()=>{var w=Number(wall);var b=Number(slab);if(w<=0||b<=0)throw new InvalidOperationException("厚度必须大于零。");foreach(var m in scheme.Members.Where(m=>m.FloorId==Floor?.SourceId&&!m.Locked)){var t=m.Kind=="wall"?w:b;if(t.HasValue)m.Thickness=t;if(mat.SelectedItem!=null)m.Material=(string)mat.SelectedItem;if(m.Kind=="wall"&&gr.SelectedItem!=null)m.SeismicGrade=int.Parse((string)gr.SelectedItem);m.Reviewed=false;}scheme.ConfirmedStamp=null;box.Close();BindMembers();RefreshIssues();});box.ShowDialog();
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
                ArrangementEngine.SplitSlab(scheme,selected,action=="X"?x-Floor.OffsetX:y-Floor.OffsetY,action=="X");action=null;BindMembers();RefreshIssues();Draw();return;
            }
            var candidates=scheme.Members.Where(m=>m.FloorId==Floor.SourceId).ToList();ArrangementMember hit=null;
            foreach(var m in candidates.Where(m=>m.Kind=="wall")){var g=ArrangementEngine.Geometry(scheme,m);if(g.Length==4&&Distance(x,y,g)<8/scale){hit=m;break;}}
            if(hit==null)foreach(var m in candidates.Where(m=>m.Kind=="slab")){var g=ArrangementEngine.Geometry(scheme,m);if(ArrangementEngine.Rectangle(g)&&x>=g.Where((v,i)=>i%2==0).Min()&&x<=g.Where((v,i)=>i%2==0).Max()&&y>=g.Where((v,i)=>i%2==1).Min()&&y<=g.Where((v,i)=>i%2==1).Max()){hit=m;break;}}
            members.SelectedItem=hit;
        }
        private static double Distance(double x,double y,double[] g){double dx=g[2]-g[0],dy=g[3]-g[1],d=dx*dx+dy*dy;double t=d==0?0:Math.Max(0,Math.Min(1,((x-g[0])*dx+(y-g[1])*dy)/d));return Math.Sqrt(Math.Pow(x-g[0]-t*dx,2)+Math.Pow(y-g[1]-t*dy,2));}
        private void Fit()
        {
            if(scheme==null||Floor==null||canvas.ActualWidth<20)return;var points=new List<double[]>();foreach(var m in scheme.Members.Where(m=>m.FloorId==Floor.SourceId))try{points.Add(ArrangementEngine.Geometry(scheme,m));}catch{}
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
            foreach(var m in scheme.Members.OrderBy(m=>m.Kind=="wall"?1:0))try
            {
                bool same=m.FloorId==Floor.SourceId;var f=scheme.Floors.First(x=>x.SourceId==m.FloorId);bool adjacent=f.Top.HasValue&&Floor.Bottom.HasValue&&Math.Abs(f.Top.Value-Floor.Bottom.Value)<=1||f.Bottom.HasValue&&Floor.Top.HasValue&&Math.Abs(f.Bottom.Value-Floor.Top.Value)<=1;
                if(!same&&(overlay.IsChecked!=true||!adjacent))continue;var g=ArrangementEngine.PanelGeometry(scheme,m);Brush color=!same?Brushes.DarkOrange:m==selected?Brushes.Crimson:!m.Included?Brushes.Silver:supportIds.Contains(m.Id)?Brushes.DarkViolet:m.Kind=="wall"?Brushes.SteelBlue:Brushes.SeaGreen;
                double width=m.Kind=="wall"?Math.Max(m==selected||supportIds.Contains(m.Id)?4:2.5,(m.Thickness??project.Items.FirstOrDefault(a=>m.SourceIds.Contains(a.Id))?.Thickness??100)*scale):1.5;
                Line(g,color,width,m.Kind=="slab",!same||!m.Included,m.Kind=="slab"&&same&&m.Included);
                if(same&&m.Kind=="slab"&&m.Included&&ArrangementEngine.Rectangle(g)&&(m.Direction=="X"||m.Direction=="Y"))
                {double x=g.Where((v,i)=>i%2==0).Average(),y=g.Where((v,i)=>i%2==1).Average(),r=25/scale;bool horizontal=m.Direction=="X";Line(horizontal?new[]{x-r,y,x+r,y}:new[]{x,y-r,x,y+r},color,2);Line(horizontal?new[]{x+r-7/scale,y+5/scale,x+r,y,x+r-7/scale,y-5/scale}:new[]{x-5/scale,y+r-7/scale,x,y+r,x+5/scale,y+r-7/scale},color,2);var t=new TextBlock{Text=m.Name+" · "+m.Direction,Foreground=color,Background=Brushes.White,FontSize=12};var pt=Screen(x,y);Canvas.SetLeft(t,pt.X+8);Canvas.SetTop(t,pt.Y+8);canvas.Children.Add(t);}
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
        private void Save(){var dialog=new SaveFileDialog{Filter="项目记录 (*.json)|*.json",FileName="建筑与结构布置.json"};if(dialog.ShowDialog()!=true)return;File.WriteAllText(dialog.FileName,JsonConvert.SerializeObject(project,Formatting.Indented),new System.Text.UTF8Encoding(false));status.Text="已保存建筑信息、方案与原生模型映射。";}
        private void Load()
        {
            var dialog=new OpenFileDialog{Filter="项目记录 (*.json)|*.json"};if(dialog.ShowDialog()!=true)return;if(new FileInfo(dialog.FileName).Length>40*1024*1024)throw new InvalidOperationException("项目文件超过 40 MB。");
            var p=JsonConvert.DeserializeObject<ArchitecturalProject>(File.ReadAllText(dialog.FileName),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None,MaxDepth=64});
            if(p==null||p.Version!=1||p.Sources==null||p.Items==null||p.Drawings==null||p.Sources.Any(x=>x==null)||p.Items.Any(x=>x==null))throw new InvalidOperationException("项目记录无效。");
            if(p.Structure==null)p.Structure=new ArrangementWorkspace();if(p.Structure.Version!=1||p.Structure.Schemes==null||p.Structure.Bindings==null||p.Structure.Schemes.Any(x=>x==null||x.Floors==null||x.Members==null||x.Floors.Any(f=>f==null)||x.Members.Any(m=>m==null||m.SourceIds==null)))throw new InvalidOperationException("结构方案记录无效。");
            project=p;selected=null;name=null;BindSchemes();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);
        }
    }
}
