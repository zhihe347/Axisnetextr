using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed partial class RebarWorkbenchWindow : Window
    {
        public RebarProject Project { get; private set; }
        public string ProjectPath { get; private set; }
        private readonly Func<RebarModelSnapshot> capture;
        private readonly Action openConnections;
        private readonly Func<RebarProject,string,string> generateDrawings;
        private readonly Func<RebarProject,string,Action<string>,Task<string>> generateDrawingsAsync;
        private readonly ListBox members = new ListBox { BorderThickness = new Thickness(0), DisplayMemberPath = "Name" };
        private readonly ComboBox floors = new ComboBox(), kinds = new ComboBox(), batches = new ComboBox { DisplayMemberPath = "Label", MinWidth = 250 };
        private readonly TextBox search = new TextBox();
        private readonly TextBlock summary = Text(""), feedback = Text(""), sourceInfo = Text(""), memberInfo = Text(""), forceInfo = Text(""), versionInfo = Text("");
        private readonly DataGrid mappings = Table(), forces = Table(), groups = Table(false), connections = Table(), sheets = Table(), issues = Table();
        private readonly TextBox steel = new TextBox { Width = 115 }, cover = new TextBox { Width = 85 }, draftNote = new TextBox { MinHeight = 55, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        private readonly CheckBox mappingReview = new CheckBox { Content = "已核对所填构件编号、局部轴及面层对应关系", Margin = new Thickness(0, 10, 0, 10) };
        private readonly Canvas preview = new Canvas { Background = Brushes.White, ClipToBounds = true, MinHeight = 170 };
        private readonly TabControl tabs = new TabControl();
        private readonly Grid shell = new Grid();
        private readonly TextBox connectionInfo = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 100 };
        private RebarMember selected;
        private RebarDraft editing;
        private bool updating, busy, dirty, draftDirty;
        private Button saveDraft;
        private sealed class MappingRow
        {
            public string ExternalId { get; set; }
            public string Kind { get; set; }
            public string ModelUid { get; set; }
            public string Axes { get; set; }
        }
        public RebarWorkbenchWindow(RebarProject project, Func<RebarModelSnapshot> captureModel = null, Action connectionsAction = null, string filePath = null, Func<RebarProject,string,string> drawingAction = null, Func<RebarProject,string,Action<string>,Task<string>> drawingAsyncAction = null)
        {
            generateDrawings=drawingAction;
            generateDrawingsAsync=drawingAsyncAction;
            Project = project; capture = captureModel; openConnections = connectionsAction; ProjectPath = filePath;
            WorkflowUi.Apply(this);
            Title = "配筋与结构出图"; Width = 1320; Height = 880; MinWidth = 1000; MinHeight = 680;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Microsoft YaHei"); FontSize = 13;
            Background = Brush("#F1F5F9"); Foreground = Brush("#0F172A");
            shell.Margin = new Thickness(12); shell.Background = Background;
            shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = shell;
            var header = new StackPanel();
            header.Children.Add(Text("配筋与结构出图", 20, true));
            
            header.Children.Add(summary);
            var toolbar = new WrapPanel { Margin = new Thickness(0, 12, 0, 12) };
            WorkflowUi.Icon(Button(toolbar, "打开方案", LoadProject),"open");
            WorkflowUi.Icon(Button(toolbar, "保存方案", () => SaveProject()),"save");
            WorkflowUi.Icon(Button(toolbar, "刷新模型", RefreshModel),"refresh");
            var conn = Button(toolbar, "连接布置", ReturnToConnections); conn.IsEnabled = openConnections != null;
            Button(toolbar, "设计依据", DesignBasis);
            header.Children.Add(toolbar); shell.Children.Add(header);
            var body = new Grid(); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(215) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) }); body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(body, 1); shell.Children.Add(body);
            var side = new DockPanel();
            var filters = new StackPanel(); filters.Children.Add(Text("楼层与构件", 16, true));
            filters.Children.Add(Labelled("楼层", floors)); kinds.ItemsSource = new[] { "全部类型", "墙板", "楼板" }; kinds.SelectedIndex = 0; filters.Children.Add(Labelled("构件类型", kinds));
            filters.Children.Add(Labelled("搜索编号 / 名称", search));
             DockPanel.SetDock(filters, Dock.Top); side.Children.Add(filters);
            side.Children.Add(members);
            location.SizeChanged += (s, e) => DrawLocation();
            body.Children.Add(Card(side)); Grid.SetColumn(tabs, 2); body.Children.Add(tabs);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310) });
            var modelPanel=BuildLocation3D();Grid.SetColumn(modelPanel,3);body.Children.Add(modelPanel);
            Width=1460;MinWidth=980;
            void AdjustView()
            {
                bool narrow=ActualWidth>0 && ActualWidth<1240;
                bool drawingTab=tabs.SelectedIndex==3;
                body.ColumnDefinitions[3].Width=new GridLength(narrow || drawingTab ? 0 : 282);
                modelPanel.Visibility=narrow || drawingTab ? Visibility.Collapsed : Visibility.Visible;
                body.ColumnDefinitions[0].Width=new GridLength(narrow ? 180 : 210);
            }
            SizeChanged+=(s,e)=>AdjustView();
            tabs.SelectionChanged+=(s,e)=>{if(e.Source==tabs){AdjustView(); UpdateDrawingScope();}};
            AddTab("内力接入", InputPage()); AddTab("配筋设计", DesignPage()); AddTab("连接与预埋", ProductionPage()); AddTab("结构出图", DrawingPage());
            var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) }; footer.Children.Add(versionInfo); footer.Children.Add(feedback); Grid.SetRow(footer, 2); shell.Children.Add(footer);
            floors.SelectionChanged += (s, e) => Filter(); kinds.SelectionChanged += (s, e) => Filter(); search.TextChanged += (s, e) => Filter();
            members.SelectionChanged += (s, e) => { if (!updating) SelectMember(members.SelectedItem as RebarMember); };
            batches.SelectionChanged += (s, e) => { if (!updating && batches.SelectedItem is RebarResultBatch) { Project.SelectedBatchId = ((RebarResultBatch)batches.SelectedItem).Id; dirty = true; UpdateBatch(); } };
            groups.CellEditEnding += (s, e) => { if (!updating) draftDirty = true; };
            steel.TextChanged += DraftChanged; cover.TextChanged += DraftChanged; draftNote.TextChanged += DraftChanged;
            mappings.CellEditEnding += (s, e) => mappingReview.IsChecked = false;
            preview.SizeChanged += (s, e) => DrawPreview();
            connections.SelectionChanged += (s, e) => { var c = connections.SelectedItem as RebarConnection; connectionInfo.Text = c == null ? "" : c.Number+" · "+c.Type; connectionInfo.ToolTip=c?.Parameters; };
            Loaded += (s, e) => ConnectionWindowSupport.FitToWorkArea(this);
            Activated += (s, e) => DetectChanges();
            Closing += (s, e) => { if (busy) { e.Cancel = true; return; } if (!ResolveUnsaved()) e.Cancel = true; };
            UpdateAll();
        }
        private void DraftChanged(object sender, TextChangedEventArgs args) { if (!updating && editing != null) draftDirty = true; }
        private void AddTab(string name, UIElement content) { tabs.Items.Add(new TabItem { Header = name, Content = content }); }
        private UIElement InputPage()
        {
            var root = new Grid { Margin = new Thickness(14) };
            foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star) }) root.RowDefinitions.Add(new RowDefinition { Height = h });
            var top = new StackPanel();
            var fileTools=new WrapPanel();
            WorkflowUi.Icon(Button(fileTools,"导入内力",async ()=>await Import(),true),"open");
            WorkflowUi.Icon(Button(fileTools,"导出模板",ExportTemplate),"export");
            top.Children.Add(fileTools); top.Children.Add(Labelled("结果批次", batches)); top.Children.Add(sourceInfo); root.Children.Add(top);
            var explain = Text("需要：来源模型及修订号、组合与极限状态、截面位置、单位宽度同时内力、局部坐标轴及正负面定义。\n本版接入板壳截面内力 Nx / Ny / Nxy / Mx / My / Mxy / Qx / Qy。整体截面 N/V/M、节点力或独立分量包络须由数据提供方另行整理。", 12);
            var inputHelp=new Expander{Header="导入格式说明",Content=explain,IsExpanded=false};Grid.SetRow(inputHelp,1);root.Children.Add(inputHelp);
            Column(mappings, "外部构件编号", "ExternalId", 145); Column(mappings, "类型", "Kind", 65);
            mappings.Columns.Add(new DataGridComboBoxColumn { Header = "对应 EasyBIM 构件", SelectedValueBinding = new Binding("ModelUid") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, SelectedValuePath = "Uid", DisplayMemberPath = "Name", Width = 220 });
            Column(mappings, "局部轴 / 面层", "Axes", 230); mappings.IsReadOnly = false;
            Grid.SetRow(mappings, 2); root.Children.Add(mappings);
            var mappingBar = new WrapPanel(); Button(mappingBar, "自动匹配构件", SuggestMappings); mappingBar.Children.Add(mappingReview); Button(mappingBar, "保存构件对应", ApplyMappings); Grid.SetRow(mappingBar, 3); root.Children.Add(mappingBar);
            var forcePanel = new DockPanel(); var title = new StackPanel(); title.Children.Add(Text("选中构件的内力记录", 15, true)); title.Children.Add(forceInfo); DockPanel.SetDock(title, Dock.Top); forcePanel.Children.Add(title);
            Column(forces, "组合", "Combination", 115); Column(forces, "状态", "LimitState", 135); Column(forces, "截面位置", "Section", 105); Column(forces, "分量", "Component", 55); Column(forces, "带符号值", "Value", 100, "0.###"); Column(forces, "单位", "Unit", 70);
            forcePanel.Children.Add(forces); Grid.SetRow(forcePanel, 4); root.Children.Add(forcePanel); root.MinHeight = 500; return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }
        private UIElement DesignPage()
        {
            var root = new DockPanel { Margin = new Thickness(14) };
            var top = new StackPanel(); top.Children.Add(Text("构件配筋草案", 17, true)); top.Children.Add(memberInfo);
            top.Children.Add(GlobalSettingsPanel());
            var bulk=new WrapPanel();Button(bulk,"锁定筛选构件",ConfirmFilteredDrafts);Button(bulk,"锁定全部构件",ConfirmAllDrafts);top.Children.Add(bulk);
            top.ToolTip="配筋草案，尚未完成结构验算。";
            steel.IsReadOnly=true;cover.IsReadOnly=true;
            Column(groups, "面层", "Face", 95); Column(groups, "方向", "Direction", 70);
            Column(groups, "直径 / mm", "Diameter", 95, null, false); Column(groups, "间距 / mm", "Spacing", 95, null, false);
            Column(groups, "面积 / mm²/m", "AreaPerMetre", 130, "0.0");
            groups.Columns.Add(new DataGridCheckBoxColumn { Header = "人工锁定", Binding = new Binding("Locked") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 85 });
            groups.Height = 206; top.Children.Add(groups); top.Children.Add(new Expander{Header="草案备注",Content=draftNote,IsExpanded=false});
            var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 8) }; saveDraft = WorkflowUi.Icon(Button(actions, "保存配筋", SaveDraft, true),"save"); Button(actions, "修订当前草案", RebaseDraft); Button(actions, "补建筛选草案", CreateMissingDrafts); top.Children.Add(actions);
            DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
            var note = Text("包络尺寸三视图示意：未表达洞口、企口、钢筋及加工尺寸，不作为生产图。墙板面 A/B 与内外侧的关系需在设计资料中确认。", 12); DockPanel.SetDock(note, Dock.Bottom); preview.ToolTip=note.Text;
            root.Children.Add(new Expander{Header="尺寸预览",Content=preview,IsExpanded=false});
            return new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }
        private UIElement ProductionPage()
        {
            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(115) }); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(Text("节点、钢板与生产资料", 17, true)); Column(connections, "楼层", "Floor", 120); Column(connections, "连接类型", "Type", 180); Column(connections, "钢板编号", "Number", 140);
            Grid.SetRow(connections, 1); root.Children.Add(connections); Grid.SetRow(connectionInfo, 2); root.Children.Add(connectionInfo);
            var list = new StackPanel(); list.Children.Add(Text("生产深化必需资料", 15, true));
            foreach (var line in new[] { "钢筋加工：钢筋编号、弯折形状、下料长度、数量、锚固/搭接与加工规则。", "预留预埋：洞口、孔槽、吊点、预埋件、模具尺寸及加工公差。", "钢板连接：钢板材料、厚度、孔位、焊接、防腐、零件编号与安装定位。", "阶段校核：脱模、翻转、吊装、运输、堆放/安装等适用阶段的输入与验算成果。", "以上资料尚未接入自动校核。节点方案调整请使用上方“返回连接布置”，并向外部计算方取得新结果。" }) list.Children.Add(Text(line, 12));
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var more=new Expander{Header="深化资料要求",Content=scroll,IsExpanded=false}; Grid.SetRow(more,3);root.Children.Add(more); return root;
        }
        private readonly TextBlock drawingScope=Text("");
        internal Func<Dictionary<string,int>> PreviewScales;
        internal void OpenPage(int page)
        {
            if (busy || page<0 || page>=tabs.Items.Count) return;
            tabs.SelectedIndex=page;
            if (page==3) UpdateDrawingScope();
        }
        private string DrawingFloor => floors.SelectedIndex<=0 ? null : floors.SelectedItem as string;
        private void UpdateDrawingScope()
        {
            if (Project?.Model?.Members == null) return;
            string floor=DrawingFloor;
            var scope=Project.Model.Members.Where(m=>floor==null || m.Floor==floor).ToList();
            var current=new HashSet<string>(Project.Drafts.Where(d=>d.ModelFingerprint==Project.Model.Fingerprint).Select(d=>d.MemberUid));
            int missing=scope.Count(m=>!current.Contains(m.Uid));
            drawingScope.Text=(floor??"全部楼层")+"    墙板 "+scope.Count(m=>m.Kind=="wall")+" 块    楼板 "+scope.Count(m=>m.Kind=="slab")+" 块    配筋缺失或过期 "+missing+" 件";
        }
        internal Func<RebarNativeDrawings.PreparedPreview, Action<string>, Task<string>> WritePreview { get; set; }

        private async void PreviewDrawings()
        {
            if(busy)return;
            busy=true;shell.IsEnabled=false;
            bool write=false;
            try
            {
                CommitDraftIfNeeded();
                RefreshSnapshot();
                string floor=DrawingFloor;
                var scales=PreviewScales?.Invoke();
                string stamp=Project.Model.Fingerprint;
                int revision=Project.Revision;
                SetStatus("正在生成平面标注与型号详图…");
                var copy = Project.CopyForDrawing();
                var prepared = await Task.Run(() => RebarNativeDrawings.PreparePreview(copy, floor, scales));
                var pages = prepared.Pages;
                if(pages.Count==0){SetStatus("所选楼层没有可出图的构件。");return;}
                var previewWindow=new DrawingPreviewWindow(pages,generateDrawingsAsync!=null || generateDrawings!=null){Owner=this};
                SetStatus("预览完成，共 "+pages.Count+" 项。");
                if(previewWindow.ShowDialog()==true)
                {
                    var latest=PreviewScales?.Invoke();
                    if(Project.Revision!=revision || Project.Model.Fingerprint!=stamp || floor!=DrawingFloor ||
                       (WritePreview == null && capture != null && capture().Fingerprint != stamp) ||
                       (scales!=null && (latest==null || scales.Any(x=>!latest.ContainsKey(x.Key)||latest[x.Key]!=x.Value))))
                        throw new InvalidOperationException("预览后模型、配筋或视图比例已变化，请重新预览。");
                    if (WritePreview == null) write = true;
                    else
                    {
                        var elapsed = System.Diagnostics.Stopwatch.StartNew();
                        string result = await WritePreview(prepared, ShowProgress);
                        dirty |= revision != Project.Revision;
                        SetStatus(result + "  用时 " + elapsed.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
                    }
                }
            }
            catch(Exception ex){SetStatus("图纸预览未完成。"+ex.GetBaseException().Message);}
            finally{busy=false;shell.IsEnabled=true;}
            if(write) GenerateNativeDrawings();
        }
        private UIElement DrawingPage()
        {
            var root=new DockPanel{Margin=new Thickness(14)};
            var top=new StackPanel();
            DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(Text("楼层图纸",17,true));
            top.Children.Add(drawingScope);
            top.Children.Add(Text("按左侧楼层出图。相同型号共用详图，数量按本次和全楼分别统计。",13));
            var actions=new WrapPanel{Margin=new Thickness(0,6,0,4)};
            WorkflowUi.Icon(Button(actions,"预览图纸",PreviewDrawings,true),"review");
            var generate=WorkflowUi.Icon(Button(actions,"生成图纸",GenerateNativeDrawings),"sheet");
            generate.IsEnabled=generateDrawings!=null||generateDrawingsAsync!=null;
            Button(actions,"更新目录",()=>Run(()=>{
                CommitDraftIfNeeded();RefreshSnapshot();RebarWorkflow.BuildSheetIndex(Project);
                dirty=true;UpdateSheets();SetStatus("图纸目录已更新。");
            }));
            WorkflowUi.Icon(Button(actions,"导出目录",ExportSheetIndex),"export");
            top.Children.Add(actions);
            Column(sheets,"图号","Number",88);Column(sheets,"类型","Kind",130);Column(sheets,"名称","Title",200);Column(sheets,"状态","State",166);
            sheets.Columns[2].Width=new DataGridLength(1,DataGridLengthUnitType.Star);sheets.Columns[2].MinWidth=155;
            foreach(DataGridTextColumn column in sheets.Columns.OfType<DataGridTextColumn>())
            {
                var style=new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
                style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(5,0,6,0)));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding((column.Binding as Binding).Path.Path)));
                column.ElementStyle=style;
            }
            Column(issues,"阶段","Stage",95);Column(issues,"对象","Target",130);Column(issues,"待处理事项","Message",515);
            issues.MaxHeight=190;
            var details=new Expander{Header="待核事项",Content=issues};
            DockPanel.SetDock(details,Dock.Bottom);root.Children.Add(details);root.Children.Add(sheets);
            return root;
        }
        private void Filter()
        {
            if (updating) return;
            var old = selected == null ? null : selected.Uid;
            var query = Project.Model.Members.Where(m => floors.SelectedIndex <= 0 || m.Floor == (string)floors.SelectedItem)
                .Where(m => kinds.SelectedIndex <= 0 || m.KindLabel == (string)kinds.SelectedItem)
                .Where(m => string.IsNullOrWhiteSpace(search.Text) || (m.Name + " " + m.Uid).IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            try { CommitDraftIfNeeded(); } catch (Exception ex) { SetStatus(ex.Message); return; }
            updating = true; members.ItemsSource = query; members.SelectedItem = query.FirstOrDefault(m => m.Uid == old) ?? query.FirstOrDefault(); updating = false;
            SelectMember(members.SelectedItem as RebarMember);
            UpdateDrawingScope();
            FilterSheetIndex();
        }
        private void SelectMember(RebarMember value)
        {
            if (selected != null && value != null && selected.Uid == value.Uid && editing != null) { ShowForces(); return; }
            try { CommitDraftIfNeeded(); }
            catch (Exception ex) { updating = true; members.SelectedItem = selected; updating = false; SetStatus(ex.Message); return; }
            selected = value; editing = value == null ? null : RebarWorkflow.EditDraft(Project, value); ShowDraft(); ShowForces();
        }
        private void ShowDraft()
        {
            updating = true;
            groups.ItemsSource = editing == null ? null : editing.Groups; steel.Text = editing == null ? "" : editing.SteelGrade;
            cover.Text = editing == null || !editing.Cover.HasValue ? "" : editing.Cover.Value.ToString(CultureInfo.InvariantCulture); draftNote.Text = editing == null ? "" : editing.Note;
            memberInfo.Text = selected == null ? "请选择墙板或楼板。" : selected.Floor + " · " + selected.Name + " · " + selected.Material + " · " + selected.Dimensions + " mm\n" + RebarWorkflow.ResultState(Project, selected)
                + (editing.ModelFingerprint == Project.Model.Fingerprint ? " · 配筋草案未验算" : " · 原草案已过期，请复核后建立修订草案");
            saveDraft.IsEnabled = editing != null; updating = false; draftDirty = false; DrawPreview(); DrawLocation();
        }
        private void ShowForces()
        {
            var data = selected == null ? null : RebarWorkflow.ForceMember(Project, selected.Uid);
            forces.ItemsSource = data == null ? null : data.Values;
            forceInfo.Text = selected == null ? "请选择构件。" : data == null ? selected.Name + "：尚未关联外部内力。" : selected.Name + " ← " + data.Uid + " · " + data.FaceDefinition;
        }
        private void UpdateAll()
        {
            LoadLayerSettings();globalGrade.Text=Project.GlobalSteelGrade;wallCoverBox.Text=Project.WallCover?.ToString(CultureInfo.InvariantCulture)??"";slabCoverBox.Text=Project.SlabCover?.ToString(CultureInfo.InvariantCulture)??"";
            RebarWorkflow.EnsureDisplayNumbers(Project);
            updating = true;
            string previousFloor = floors.SelectedItem as string;
            floors.ItemsSource = new[] { "全部楼层" }.Concat(Project.Model.Members.Select(m => m.Floor).Distinct()).ToList(); floors.SelectedItem = previousFloor; if (floors.SelectedIndex < 0) floors.SelectedIndex = 0;
            batches.ItemsSource = null; batches.ItemsSource = Project.Batches; batches.SelectedItem = RebarWorkflow.SelectedBatch(Project);
            connections.ItemsSource = Project.Model.Connections;
            updating = false; selected = null; editing = null; Filter(); UpdateBatch(); UpdateSheets();
        }
        private void UpdateBatch()
        {
            var batch = RebarWorkflow.SelectedBatch(Project); mappingReview.IsChecked = false;
            ((DataGridComboBoxColumn)mappings.Columns[2]).ItemsSource = Project.Model.Members;
            mappings.ItemsSource = batch == null ? null : batch.Members.Select(m => new MappingRow { ExternalId = m.Uid, Kind = m.Kind,
                ModelUid = batch.Mappings.Where(x => x.ExternalId == m.Uid).Select(x => x.ModelUid).FirstOrDefault(),
                Axes = "X(" + string.Join(",", m.LocalX) + ") Y(" + string.Join(",", m.LocalY) + ") Z(" + string.Join(",", m.LocalZ) + ") / " + m.FaceDefinition }).ToList();
            sourceInfo.Text = batch == null ? "尚未导入。支持标准 JSON 模板；计算软件不限。" : batch.SourceSoftware + " · 外部模型 " + batch.SourceModelId + " · 修订 " + batch.SourceRevision + "\n" + batch.SignConvention
                + (batch.ObservedModelFingerprint != Project.Model.Fingerprint ? "\n当前模型已改变，请取得新修订结果。" : "");
            ShowForces(); if (editing != null) memberInfo.Text = selected.Floor + " · " + selected.Name + " · " + selected.Dimensions + " mm\n" + RebarWorkflow.ResultState(Project, selected);
            UpdateSheets();
        }
        private IEnumerable<RebarSheet> ScopeSheets()
        {
            if (DrawingFloor==null) return Project.Sheets;
            var ids=new HashSet<string>(Project.Model.Members.Where(m=>m.Floor==DrawingFloor).SelectMany(m=>new[]{m.Uid,m.FloorId}));
            ids.UnionWith(Project.Model.Connections.Where(c=>c.Floor==DrawingFloor || ids.Contains(c.FloorId)).Select(c=>c.Uid));
            return Project.Sheets.Where(s=>ids.Contains(s.TargetUid));
        }
        private void FilterSheetIndex()
        {
            string draftFingerprint=RebarWorkflow.Hash(JsonConvert.SerializeObject(Project.Drafts));
            sheets.ItemsSource = ScopeSheets().Select(s => new { s.Number, s.Kind, s.Title, State = RebarWorkflow.SheetState(Project, s, draftFingerprint) }).ToList();
        }
        private void UpdateSheets()
        {
            FilterSheetIndex();
            UpdateDrawingScope();
            issues.ItemsSource = RebarWorkflow.Issues(Project);
            summary.Text = "墙板 " + Project.Model.Members.Count(m => m.Kind == "wall") + "  ·  楼板 " + Project.Model.Members.Count(m => m.Kind == "slab") + "  ·  连接钢板 " + Project.Model.Connections.Count + "  ·  外部结果 " + Project.Batches.Count + " 批";
            versionInfo.Text = "方案修订 " + Project.Revision + "  ·  " + (ProjectPath ?? "尚未保存项目记录") + (dirty ? "  ·  有未保存修改" : "");
        }
        private void ApplyMappings()
        {
            Run(() => { mappings.CommitEdit(DataGridEditingUnit.Cell, true); mappings.CommitEdit(DataGridEditingUnit.Row, true);
                if (mappingReview.IsChecked != true) throw new InvalidOperationException("请先核对构件、方向与面层关系，并勾选确认。");
                RefreshSnapshot(); RebarWorkflow.SetMappings(Project, ((IEnumerable<MappingRow>)mappings.ItemsSource ?? Enumerable.Empty<MappingRow>()).Select(x => new RebarMemberMap { ExternalId = x.ExternalId, ModelUid = x.ModelUid })); dirty = true; UpdateBatch(); SetStatus("构件对应已保存；数据完整性与规范设计仍需核对。"); });
        }
        private async Task Import()
        {
            if (busy) return;
            var dialog = new OpenFileDialog { Filter = "外部设计内力 (*.json)|*.json", Title = "导入外部结构计算数据" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                CommitDraftIfNeeded(); RefreshSnapshot(); string model = Project.Model.Fingerprint;
                busy = true; shell.IsEnabled = false; feedback.Text = "正在读取外部内力并检查单位、坐标与同时内力记录……";
                var batch = await Task.Run(() => { if (new FileInfo(dialog.FileName).Length > 32 * 1024 * 1024) throw new InvalidDataException("文件超过 32 MB，请拆分批次。"); return RebarWorkflow.ParseExternalForces(File.ReadAllText(dialog.FileName), dialog.FileName, model); });
                RebarWorkflow.Import(Project, batch); dirty = true; UpdateAll(); tabs.SelectedIndex = 0; SetStatus("已接入外部内力，请建立构件对应。同一文件重复导入不会重置旧结果的版本。");
            }
            catch (Exception ex) { SetStatus("导入未完成：" + ex.Message); }
            finally { busy = false; shell.IsEnabled = true; DetectChanges(); }
        }
        private void SaveDraft() { Run(() => { ReadDraft(); RefreshSnapshot(); RebarWorkflow.SaveDraft(Project, editing); draftDirty = false; dirty = true; groups.Items.Refresh(); UpdateSheets(); SetStatus("已保存配筋草案，待验算。"); }); }
        private void ReadDraft()
        {
            if (editing == null) throw new InvalidOperationException("请先选择构件。");
            if (!groups.CommitEdit(DataGridEditingUnit.Cell, true) || !groups.CommitEdit(DataGridEditingUnit.Row, true)) throw new InvalidOperationException("请修正钢筋表格中的输入错误。");
            editing.SteelGrade = steel.Text.Trim(); editing.Note = draftNote.Text;
            if (string.IsNullOrWhiteSpace(cover.Text)) editing.Cover = null;
            else { double value; if (!double.TryParse(cover.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !RebarWorkflow.Positive(value)) throw new InvalidOperationException("保护层请输入有效毫米数值。"); editing.Cover = value; }
            RebarWorkflow.ValidateDraft(editing);
        }
        private void CommitDraftIfNeeded()
        { if (!draftDirty || editing == null) return; ReadDraft(); RebarWorkflow.SaveDraft(Project, editing); dirty = true; draftDirty = false; }
        private void RebaseDraft()
        {
            Run(() => { if (selected == null) return; ReadDraft(); RefreshSnapshot();
                if (!Project.Model.Members.Any(m => m.Uid == selected.Uid)) throw new InvalidOperationException("构件已删除，不能建立修订草案。");
                editing.ModelFingerprint = Project.Model.Fingerprint; draftDirty = true; SetStatus("已保留原参数和锁定项，请复核配筋。"); ShowDraft(); draftDirty = true; });
        }
        private void RefreshSnapshot()
        {
            if (capture == null) return;
            var value = capture(); if (value.Fingerprint == Project.Model.Fingerprint)
            {
                // Refresh display/detail data added by newer plugin versions even when engineering input is unchanged.
                Project.Model=value;RebarWorkflow.EnsureDisplayNumbers(Project);return;
            }
            RebarWorkflow.Refresh(Project, value); dirty = true; UpdateSheets();
        }
        private void RefreshModel() { Run(() => { CommitDraftIfNeeded(); RefreshSnapshot(); UpdateAll(); SetStatus("模型快照已刷新；连接和模型变化会使旧结果及草案待更新。"); }); }
        private void DetectChanges()
        {
            if (busy || capture == null) return;
            try { string old = Project.Model.Fingerprint; RefreshSnapshot(); if (old != Project.Model.Fingerprint) { UpdateBatch(); SetStatus("模型或连接已变化。内力结果待更新，编辑中的草案已保留。"); } }
            catch (Exception ex) { SetStatus("模型核对失败：" + ex.Message); }
        }
        private void ReturnToConnections()
        { Run(() => { CommitDraftIfNeeded(); if (openConnections != null) openConnections(); SetStatus("已打开连接布置。修改承力连接后，请取得新的外部分析结果，再复核配筋。"); }); }
        private bool SaveProject()
        {
            try
            {
                CommitDraftIfNeeded(); RefreshSnapshot();
                string path = ProjectPath;
                if (string.IsNullOrWhiteSpace(path)) { var d = new SaveFileDialog { Filter = "配筋工作台记录 (*.json)|*.json", FileName = "配筋与生产深化方案.json" }; if (d.ShowDialog(this) != true) return false; path = d.FileName; }
                RebarWorkflow.Save(path, Project); ProjectPath = path; dirty = false; UpdateSheets(); SetStatus("方案已保存。"); return true;
            }
            catch (Exception ex) { SetStatus(ex.Message); return false; }
        }
        private bool ResolveUnsaved()
        {
            if (!dirty && !draftDirty) return true;
            var answer = MessageBox.Show(this, "方案有未保存内容，是否保存项目记录？", "配筋方案", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return false; if (answer == MessageBoxResult.Yes) return SaveProject(); return true;
        }
        private void LoadProject()
        {
            if (!ResolveUnsaved()) return;
            var dialog = new OpenFileDialog { Filter = "配筋工作台记录 (*.json)|*.json" }; if (dialog.ShowDialog(this) != true) return;
            Run(() => { var p = RebarWorkflow.Load(dialog.FileName); var model = capture == null ? Project.Model : capture(); bool changed = p.Model.Fingerprint != model.Fingerprint;
                RebarWorkflow.Refresh(p, model); Project = p; ProjectPath = dialog.FileName; dirty = changed; draftDirty = false; editing = null; selected = null; UpdateAll(); SetStatus(changed ? "模型已变化，原结果及草案待更新。" : "已恢复配筋工作台记录。"); });
        }
        private void ExportTemplate()
        {
            var d = new SaveFileDialog { Filter = "外部内力填写模板 (*.json)|*.json", FileName = "外部结构计算内力_填写模板.json" }; if (d.ShowDialog(this) != true) return;
            Run(() => { RefreshSnapshot(); File.WriteAllText(d.FileName, RebarExternalTemplate.Create(Project.Model), new UTF8Encoding(false)); SetStatus("模板已导出。内力和局部轴留待计算方填写。"); });
        }
        private void ExportSheetIndex()
        {
            if (!ScopeSheets().Any()) { SetStatus("当前楼层还没有图纸目录。"); return; }
            var d = new SaveFileDialog { Filter = "图纸目录 (*.csv)|*.csv", FileName = "图纸目录_草稿.csv" }; if (d.ShowDialog(this) != true) return;
            Run(() => { RefreshSnapshot(); var rows = new List<string> { "图号,类型,名称,对象UID,状态" };
                string draftFingerprint=RebarWorkflow.Hash(JsonConvert.SerializeObject(Project.Drafts));
                rows.AddRange(ScopeSheets().Select(s => string.Join(",", new[] { s.Number, s.Kind, s.Title, s.TargetUid, RebarWorkflow.SheetState(Project, s, draftFingerprint) }.Select(Csv))));
                File.WriteAllLines(d.FileName, rows, new UTF8Encoding(true)); SetStatus("已导出图纸目录 CSV。"); });
        }
        private static string Csv(string value) { string s = value ?? ""; if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s; return "\"" + s.Replace("\"", "\"\"") + "\""; }
        private void DesignBasis()
        {
            var window = new Window { Title = "设计依据与外部数据要求", Width = 950, Height = 740, MinWidth = 750, MinHeight = 580, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, FontFamily = FontFamily, FontSize = 13 };
            window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Axisnetextr;component/EconomicsTheme.xaml", UriKind.Relative) });
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Text("适用通用规范优先；专用体系依据按适用条件补充", 17, true));
            var table = Table(); Column(table, "标准", "Code", 150); Column(table, "名称", "Name", 285); Column(table, "采用方式", "Role", 140); Column(table, "状态", "State", 210); table.Height = 280; table.ItemsSource = RebarWorkflow.Sources(); panel.Children.Add(table);
            panel.Children.Add(Text("需向计算数据提供方收集", 16, true));
            panel.Children.Add(Text("① 软件/报告、源模型编号与修订号、构件编号及几何对应。\n② 已完成设计组合的 ULS 与适用 SLS 内力，同一组合/截面保留全部带符号分量。\n③ 单位宽度膜力/剪力（N/mm 或 kN/m）、弯矩（N 或 kN*m/m），局部右手轴与正负面定义。\n④ 材料等级、抗震等级/设防条件、环境与耐久性要求、保护层、钢筋等级、支承及连接条件。\n⑤ 洞口和边缘区域划分，以及脱模、吊装等适用阶段的独立验算成果。\n当前 JSON 接口接入板壳单位宽度内力；其他数据格式与整体截面内力须另行建立明确契约。", 12));
            var notes = new TextBox { Text = Project.DesignNotes, MinHeight = 80, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap }; panel.Children.Add(Labelled("项目设计条件 / 数据交接说明（不作为已通过的检查）", notes));
            var actions = new WrapPanel(); Button(actions, "保存说明", () => { Project.DesignNotes = notes.Text; RebarWorkflow.Changed(Project, "更新设计条件交接说明。"); dirty = true; UpdateSheets(); window.Close(); }, true); panel.Children.Add(actions);
            window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; window.ShowDialog();
        }
        private void DrawPreview()
        {
            preview.Children.Clear(); if (selected == null || preview.ActualWidth < 10 || preview.ActualHeight < 10) return;
            double cell = preview.ActualWidth / 3, availableHeight = Math.Max(50, preview.ActualHeight - 65);
            double[] ws = selected.Kind == "slab" ? new[] { selected.Width, selected.Width, selected.Height } : new[] { selected.Width, selected.Width, selected.Thickness };
            double[] hs = selected.Kind == "slab" ? new[] { selected.Thickness, selected.Height, selected.Thickness } : new[] { selected.Height, selected.Thickness, selected.Height };
            var labels = new[] { "正视包络", "俯视包络", "侧视包络" };
            double scale = Math.Min((cell - 28) / ws.Max(), availableHeight / hs.Max());
            for (int i = 0; i < 3; i++)
            {
                double width = Math.Max(2, ws[i] * scale), height = Math.Max(2, hs[i] * scale), left = cell*i + (cell-width)/2, top = 28 + (availableHeight-height)/2;
                var r = new Rectangle { Width = width, Height = height, Stroke = Brush("#2563EB"), Fill = Brush("#EFF6FF"), StrokeThickness = 1.5 }; Canvas.SetLeft(r, left); Canvas.SetTop(r, top); preview.Children.Add(r);
                var label = Text(labels[i] + "\n" + ws[i].ToString("0.#", CultureInfo.InvariantCulture) + " × " + hs[i].ToString("0.#", CultureInfo.InvariantCulture) + " mm", 12); Canvas.SetLeft(label, cell*i + 10); Canvas.SetTop(label, 0); preview.Children.Add(label);
            }
        }
        private void Run(Action action) { try { action(); } catch (Exception ex) { SetStatus(ex.Message); } }
        private void ShowProgress(string value) { feedback.Text = (value??"").Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??""; feedback.ToolTip=value; }
        private void SetStatus(string value) { ShowProgress(value); UpdateSheets(); }
        private Button Button(Panel parent, string label, Action action, bool primary = false)
        { var b = new Button { Content = label, Margin = new Thickness(0, 0, 8, 6) }; if (primary) b.Style = (Style)FindResource("EconomicsPrimary"); b.Click += (s, e) => action(); parent.Children.Add(b); return b; }
        private static TextBlock Text(string value, double size = 13, bool bold = false)
        { return new TextBlock { Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Brush(bold ? "#0F172A" : "#475569"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }; }
        private static StackPanel Labelled(string label, UIElement control) { var p = new StackPanel { Margin = new Thickness(0, 0, 12, 8) }; p.Children.Add(Text(label, 12)); p.Children.Add(control); return p; }
        private static Brush Brush(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }
        private static Border Card(UIElement child) { return new Border { Background = Brushes.White, BorderBrush = Brush("#E2E8F0"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(12), Child = child }; }
        private static DataGrid Table(bool readOnly = true) { return new DataGrid { AutoGenerateColumns = false, IsReadOnly = readOnly, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true, EnableColumnVirtualization = true }; }
        private static void Column(DataGrid grid, string header, string path, double width, string format = null, bool readOnly = true)
        { grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path) { StringFormat = format, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnExceptions = true }, Width = width, IsReadOnly = readOnly }); }
    }
    public static class RebarExternalTemplate
    {
        public static string Create(RebarModelSnapshot model)
        {
            var rows = new JArray();
            foreach (var m in model.Members)
            {
                var cases = new JArray();
                foreach (string state in new[] { "ULS", "SLS-characteristic" })
                {
                    var values = new JObject(); foreach (string name in RebarWorkflow.ForceNames) values[name] = JValue.CreateNull();
                    cases.Add(new JObject { ["CombinationId"] = "填写实际组合编号", ["LimitState"] = state, ["SectionId"] = "填写位置或区域编号", ["Values"] = values });
                }
                rows.Add(new JObject { ["ExternalId"] = "填写外部编号_" + m.Uid, ["Kind"] = m.Kind, ["EasyBimUidReference"] = m.Uid,
                    ["EasyBimNameReference"] = m.Name, ["FloorReference"] = m.Floor, ["ThicknessMmReference"] = m.Thickness, ["ConcreteReference"] = m.Material,
                    ["FaceDefinition"] = "填写局部正面/负面与墙板内外或楼板顶底的关系", ["LocalX"] = new JArray(null, null, null), ["LocalY"] = new JArray(null, null, null), ["LocalZ"] = new JArray(null, null, null), ["Cases"] = cases });
            }
            return new JObject { ["SchemaVersion"] = "easybim-external-forces/1.0", ["SourceSoftware"] = "填写计算软件与版本", ["SourceModelId"] = "填写源模型编号", ["SourceRevision"] = "填写修订号",
                ["ForceBasis"] = "shell-resultants-per-unit-width", ["ResultKind"] = "concurrent-design-combinations", ["MembraneAndShearUnit"] = "kN/m", ["BendingMomentUnit"] = "kN*m/m",
                ["SignConvention"] = "填写各内力的正负号及局部轴约定", ["Instructions"] = "空值不得替换为零占位。每个组合/截面的八个分量须属于同一设计状态；不能拼接各自包络最大值。按实际需要增加 ULS/SLS 组合及截面。参考字段仅供匹配，不代表源模型验证。",
                ["Components"] = rows }.ToString(Formatting.Indented);
        }
    }
}
