using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Axisnetextr
{
    internal sealed class LayoutTrialResult
    {
        internal string Fingerprint, Summary;
        internal List<PartitionConflict> Findings;
        internal LayoutTrialPlan Before,After;
    }

    public sealed class LayoutFeedbackWindow : Window
    {
        private sealed class Row : INotifyPropertyChanged
        {
            public LayoutChange Item { get; set; }
            internal Action<Row> Change;
            public bool Chosen
            {
                get => ticked;
                set { if (ticked != value) { Mark(value); Change?.Invoke(this); } }
            }
            private bool ticked;
            internal void Mark(bool value)
            {
                ticked = value;
                PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Chosen)));
            }
            public event PropertyChangedEventHandler PropertyChanged;
        }
        private LayoutAssessment study;
        private List<Row> rows;
        private readonly DataGrid table = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, CanUserAddRows = false };
        private readonly LayoutPlanView oldPlan = new LayoutPlanView();
        private readonly LayoutPlanView newPlan = new LayoutPlanView { Revised = true, DetailView=true };
        private readonly TextBlock caption = Label("",15,true), reason = Label(""), original = Label(""), revised = Label(""),
            effect = Label(""), notice = Label(""), count = Label("",13,true), limitsText = Label("",13);
        private readonly TextBox spanLimit = new TextBox { MinWidth=82, Margin=new Thickness(6,0,8,0),
            ToolTip="填项目允许的最大跨度，单位 mm。留空时按划分程序上限 9000 mm 筛选。" };
        private readonly Button accept, trial, cancel, suggest, clear, recalculate;
        private readonly StackPanel top;
        private string tested;
        private bool dirty;
        private LayoutTrialResult comparison;
        private CancellationTokenSource running;
        internal Func<FeedbackLimits,LayoutAssessment> Analyze;
        internal Func<LayoutAssessment,List<LayoutChange>,CancellationToken,Action<string>,Task<LayoutTrialResult>> Test;
        internal Action<LayoutAssessment,List<LayoutChange>,string> Commit;
        internal string ReadOnlyReason;
        internal bool FromPartition;
        internal bool Accepted { get; private set; }
        private bool closeRequested;
        public List<LayoutChange> Selected => rows.Where(r => r.Chosen).Select(r => r.Item).ToList();

        public LayoutFeedbackWindow(LayoutAssessment assessment)
        {
            WorkflowUi.Apply(this);
            Title = "布置研判";
            Width = 1200; Height = 790; MinWidth = 880; MinHeight = 590;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var root = new DockPanel { Margin = new Thickness(16,12,16,12), Background=Brushes.White };
            Content = root;
            top = new StackPanel();
            DockPanel.SetDock(top,Dock.Top); root.Children.Add(top);
            var header = new DockPanel { Margin = new Thickness(0,0,0,8) };
            top.Children.Add(header);
            var profile = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(profile,Dock.Right); header.Children.Add(profile);
            profile.Children.Add(Label("限跨 / mm",13));
            profile.Children.Add(spanLimit);
            recalculate = WorkflowUi.Command(profile,"更新建议","refresh",RefreshStudy);
            header.Children.Add(Label("布置研判",21,true));
            limitsText.Foreground = Color("#475569");
            limitsText.Margin = new Thickness(0,0,0,12);
            top.Children.Add(limitsText);

            var bottom = new DockPanel { Margin = new Thickness(0,10,0,0) };
            DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom);
            var actions = new WrapPanel();
            DockPanel.SetDock(actions,Dock.Right); bottom.Children.Add(actions);
            trial = WorkflowUi.Command(actions,"计算对比","compare",RunTrial);
            accept = WorkflowUi.Command(actions,"生成调整方案","check",Accept,true);
            WorkflowWindows.ViewButton(actions,this);
            cancel = WorkflowUi.Command(actions,"关闭",null,Cancel);
            notice.Foreground = Color("#384F61");
            notice.Margin = new Thickness(0,0,10,0);
            bottom.Children.Add(new ScrollViewer {Content=notice,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                MaxHeight=104,VerticalAlignment=VerticalAlignment.Center});
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.36,GridUnitType.Star), MinWidth = 312 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.64,GridUnitType.Star) });
            root.Children.Add(body);
            var left = new DockPanel { Margin = new Thickness(0,0,14,0) };
            body.Children.Add(left);
            var tools = new DockPanel { Margin = new Thickness(0,0,0,6) };
            DockPanel.SetDock(tools,Dock.Top); left.Children.Add(tools);
            var choices = new WrapPanel();
            DockPanel.SetDock(choices,Dock.Right); tools.Children.Add(choices);
            suggest = WorkflowUi.Command(choices,"选取建议",null,SelectSuggested);
            clear = WorkflowUi.Command(choices,"取消勾选",null,() => { foreach(var row in rows) row.Mark(false); Changed(null); });
            tools.Children.Add(count);
            var check = new FrameworkElementFactory(typeof(CheckBox));
            check.SetBinding(ToggleButton.IsCheckedProperty,new Binding("Chosen") { Mode=BindingMode.TwoWay,
                UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged });
            check.SetBinding(IsEnabledProperty,new Binding("Item.CanApply"));
            check.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Item.Title"));
            check.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            check.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            var selectable=new BooleanToVisibilityConverter();
            check.SetBinding(VisibilityProperty,new Binding("Item.CanApply") {Converter=selectable});
            var cell=new FrameworkElementFactory(typeof(Grid));
            cell.AppendChild(check);
            var marker=new FrameworkElementFactory(typeof(TextBlock));
            marker.SetBinding(TextBlock.TextProperty,new Binding("Item.ReviewMark"));
            var markerStyle=new Style(typeof(TextBlock));
            markerStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty,Color("#795121")));
            void MarkColor(string status,string ink)
            {
                var t=new DataTrigger { Binding=new Binding("Item.ReviewChange"),Value=status };
                t.Setters.Add(new Setter(TextBlock.ForegroundProperty,Color(ink)));
                markerStyle.Triggers.Add(t);
            }
            MarkColor("已消除","#05645B");
            MarkColor("新增","#A12D18");
            MarkColor("保留","#385676");
            marker.SetValue(StyleProperty,markerStyle);
            marker.SetValue(TextBlock.FontSizeProperty,12.0);
            marker.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            marker.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            marker.SetBinding(ToolTipProperty,new Binding("Item.ReviewChange") {TargetNullValue="仅供复核"});
            marker.SetBinding(VisibilityProperty,new Binding("Item.ReviewOnly") {Converter=selectable});
            cell.AppendChild(marker);
            table.Columns.Add(new DataGridTemplateColumn { Header="状态", CellTemplate=new DataTemplate { VisualTree=cell },Width=48,CanUserSort=false });
            void Column(string name,string path,double width)
            {
                var label = new FrameworkElementFactory(typeof(TextBlock));
                label.SetBinding(TextBlock.TextProperty,new Binding("Item."+path));
                label.SetBinding(ToolTipProperty,new Binding(path=="Member" ? "Item.MemberId" : "Item."+path));
                label.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
                if (path=="Title") label.SetValue(TextBlock.FontSizeProperty,13.0);
                label.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
                label.SetValue(MarginProperty,new Thickness(6,0,3,0));
                table.Columns.Add(new DataGridTemplateColumn {Header=name,CellTemplate=new DataTemplate { VisualTree=label },
                    SortMemberPath="Item."+path,MinWidth=width==0 ? 70 : width,
                    Width=width==0 ? new DataGridLength(1,DataGridLengthUnitType.Star) : new DataGridLength(width) });
            }
            Column("楼层","Floor",49); Column("构件","Member",0); Column("处理方式","Title",105);
            table.SizeChanged+=(s,e)=>{
                double available=e.NewSize.Width-48-49-105-SystemParameters.VerticalScrollBarWidth-6;
                table.Columns[2].Width=new DataGridLength(Math.Max(70,available));
            };
            table.SelectionChanged += (s,e) => ShowRow();
            table.PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Space && table.SelectedItem is Row row && row.Item.CanApply)
                { row.Chosen = !row.Chosen; e.Handled=true; }
            };
            left.Children.Add(table);
            var right = new Grid();
            Grid.SetColumn(right,1); body.Children.Add(right);
            right.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            right.RowDefinitions.Add(new RowDefinition {Height=new GridLength(1,GridUnitType.Star)});
            right.RowDefinitions.Add(new RowDefinition {Height=new GridLength(0.96,GridUnitType.Star),MaxHeight=181});
            var heading = new DockPanel {Margin=new Thickness(0,4,0,8)};
            var zoom = new CheckBox { Content="局部放大",Margin=new Thickness(8,0,0,0) };
            zoom.Click += (s,e) => { oldPlan.Local = newPlan.Local = zoom.IsChecked == true; Redraw(); };
            DockPanel.SetDock(zoom,Dock.Right); heading.Children.Add(zoom); heading.Children.Add(caption);
            right.Children.Add(heading);
            var plans = new UniformGrid { Columns=2 };
            Grid.SetRow(plans,1); right.Children.Add(plans);
            plans.Children.Add(Plan("原布置",oldPlan,"#944217",true));
            plans.Children.Add(Plan("调整预览",newPlan,"#006C70",false));
            var info = new StackPanel();
            void Detail(string text,TextBlock field)
            {
                var line = new DockPanel { Margin=new Thickness(0,6,0,0) };
                var title = Label(text,13,true); title.Width=74; title.Foreground=Color("#475569");
                title.VerticalAlignment=VerticalAlignment.Top;
                line.Children.Add(title); line.Children.Add(field); info.Children.Add(line);
            }
            Detail("原因",reason); Detail("原布置",original); Detail("调整后",revised); Detail("需复核",effect);
            var scroll = new ScrollViewer {Content=info,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            Grid.SetRow(scroll,2); right.Children.Add(scroll);
            Bind(assessment);
            spanLimit.TextChanged += (s,e) => { dirty = true; ClearTrial(); notice.Text = "限跨已改，更新建议后可试排。"; SetButtons(); };
            spanLimit.KeyDown += (s,e) => { if (e.Key == Key.Enter) { RefreshStudy(); e.Handled = true; } };
            PreviewKeyDown += (s,e) => { if (e.Key == Key.Escape) { Cancel(); e.Handled = true; } };
            Loaded += (s,e) => { SetButtons(); if (ReadOnlyReason != null) notice.Text=ReadOnlyReason; };
            Closing += (s,e) => {
                if (running != null) { e.Cancel=true; closeRequested=true; running.Cancel(); WorkflowWindows.ViewModel(this); }
            };
            Closed+=(s,e)=>running?.Cancel();
        }

        private static Brush Color(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);
        private static TextBlock Label(string value,double size=14,bool bold=false) => new TextBlock {
            Text=value, FontSize=size, FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal, VerticalAlignment=VerticalAlignment.Center,
            TextWrapping=TextWrapping.Wrap,LineHeight=size+7 };
        private TextBlock rightTitle;
        private Border Plan(string title,LayoutPlanView plan,string ink,bool left)
        {
            var panel = new DockPanel();
            var name = Label(title,13,true); name.Foreground=Color(ink); name.Padding=new Thickness(10,6,10,6);
            if (!left) rightTitle=name;
            name.Background=Color("#F3F7FA"); DockPanel.SetDock(name,Dock.Top); panel.Children.Add(name);
            panel.Children.Add(plan);
            return new Border { Child=panel, BorderBrush=Color("#D5E0E8"), BorderThickness=new Thickness(1),
                Margin=left ? new Thickness(0,0,4,0) : new Thickness(4,0,0,0) };
        }
        private void Bind(LayoutAssessment assessment)
        {
            var keep = rows?.Where(r=>r.Chosen).Select(r=>r.Item).ToList();
            bool Same(LayoutChange x,LayoutChange y) => x.Kind==y.Kind && x.MemberId==y.MemberId &&
                x.SecondId==y.SecondId && x.Direction==y.Direction && x.Cuts.SequenceEqual(y.Cuts);
            study = assessment;
            var limits = study.Limits;
            limitsText.Text = study.Baseline.Name + (string.IsNullOrEmpty(limits.OperationLabel) ? "" : "    "+limits.OperationLabel) +
                "    楼板名义宽 " + limits.SlabMinimum + "–" + limits.MaximumSlabWidth + " mm    限跨 " + limits.SpanLimit +
                " mm    拼缝 " + limits.Joint + " mm    靠墙侧预留 " + limits.EndGap + " mm    安装缝 " + limits.InstallationGap + " mm" +
                (limits.TablesPending ? "    模台待补" : "");
            spanLimit.Text=limits.MaximumSpan?.ToString("0.##",CultureInfo.CurrentCulture) ?? "";
            dirty = false;
            comparison=null;
            rows = study.Options.Select(o => new Row {Item=o,Change=Changed}).ToList();
            table.ItemsSource = rows;
            if (keep == null) SelectSuggested();
            else
            {
                foreach (var row in rows)
                    row.Mark(row.Item.CanApply && keep.Any(k=>Same(k,row.Item)));
                Changed(null);
                int expired=keep.Count-Selected.Count;
                if (expired>0 && ReadOnlyReason==null)
                    notice.Text="已取消 "+expired+" 项不再符合条件的选择，其余勾选保留。";
            }
            table.SelectedItem = rows.FirstOrDefault(r=>r.Chosen) ?? rows.FirstOrDefault();
            ShowRow();
        }
        private void RefreshStudy()
        {
            try
            {
                var old = study.Limits;
                double? span = null;
                if (!string.IsNullOrWhiteSpace(spanLimit.Text))
                {
                    if (!double.TryParse(spanLimit.Text,out double v) || !StructuralLayoutWorkflow.Finite(v) || v <= 0)
                        throw new ArgumentException("限跨应为正数，留空按划分程序上限筛选。");
                    span = v;
                }
                var limits = old.WithSpan(span);
                if (Analyze != null) Bind(Analyze(limits));
                else Bind(ArrangementFeedback.Analyze(study.Project,study.Baseline,limits,null,study.NativeToMember,study.Live));
            }
            catch (Exception error) { notice.Text=error.Message; }
        }
        private void SelectSuggested()
        {
            var picks = new HashSet<LayoutChange>(study.Suggested());
            foreach (var row in rows) row.Mark(picks.Contains(row.Item));
            Changed(null);
        }
        private void ClearTrial()
        {
            tested=null;
            if(comparison==null) return;
            comparison=null;
            oldPlan.Trial=newPlan.Trial=null;
            var selected=table.SelectedItem as Row;
            table.ItemsSource=rows;
            table.SelectedItem=selected!=null && rows.Contains(selected) ? selected : rows.FirstOrDefault();
            ShowRow();
        }
        private void Changed(Row current)
        {
            ClearTrial();
            if (current != null)
            {
                if (current.Chosen)
                    foreach (var row in rows.Where(r => r!=current && r.Chosen && r.Item.Affected.Intersect(current.Item.Affected).Any()))
                        row.Mark(false);
                table.SelectedItem=current;
            }
            notice.Text = ReadOnlyReason ?? (rows.Count==0 ? "未发现可调整的分格或支承问题。" :
                Selected.Count > 0 ? (study.Live ? "计算后可查看板数和分缝。仅采用时修改勾选的楼板跨向。" : "调整另存为新方案，保留原方案。") :
                rows.Any(r => r.Item.CanApply) ? "勾选需要调整的构件。图中显示当前行的变化。" : "本次问题需人工复核，保留原布置。");
            SetButtons();
            ShowRow();
        }
        private void SetButtons()
        {
            bool idle=running==null;
            var selection = Selected;
            bool directions = selection.Count>0 && selection.All(c => c.Kind=="direction");
            count.Text="已选 "+selection.Count+" 项";
            recalculate.IsEnabled=idle && dirty;
            table.IsEnabled=top.IsEnabled=idle;
            suggest.IsEnabled=idle && rows.Any(r=>r.Item.CanApply && r.Item.IsRepair);
            clear.IsEnabled=idle && selection.Count>0;
            int directionsChosen = selection.Count(c=>c.Kind=="direction");
            trial.Content=tested!=null ? "已计算" : study.Limits.WeightedSlabs ? "加权试算" : "计算对比";
            trial.Visibility=Test==null || !rows.Any(r=>r.Item.Kind=="direction") ? Visibility.Collapsed : Visibility.Visible;
            suggest.Visibility=rows.Any(r=>r.Item.CanApply && r.Item.IsRepair)?Visibility.Visible:Visibility.Collapsed;
            clear.Visibility=accept.Visibility=rows.Any(r=>r.Item.CanApply)?Visibility.Visible:Visibility.Collapsed;
            trial.IsEnabled=idle && !dirty && directions && tested==null && Test!=null;
            trial.ToolTip=tested!=null ? "勾选或限跨变化后可重新计算。" : directions ? "按本次选择对比整栋分板结果，保留当前模型。" :
                "可对比楼板跨向。板区分合和墙体调整需先转入布置方案。";
            if(!study.Live && FromPartition && !directions && selection.Count>0 && !dirty && idle && ReadOnlyReason==null)
                notice.Text=(directionsChosen>0 ? "已选 "+directionsChosen+" 项改向和 "+(selection.Count-directionsChosen)+" 项布置调整。" : "板区或墙体有变化。")+"转入方案后统一划分。";
            accept.Content=study.Live ? "采用跨向" : FromPartition ? "转入调整方案" : "生成调整方案";
            accept.IsEnabled=idle && !dirty && selection.Count>0 && ReadOnlyReason==null && (!study.Live || tested!=null);
            cancel.Content=idle ? "关闭" : "停止试排";
        }
        private void ShowRow()
        {
            var selected=(table.SelectedItem as Row)?.Item;
            string floor=int.TryParse(selected?.Floor,out _)?selected.Floor+" 层":selected?.Floor;
            caption.Text = selected == null ? "楼层平面" : floor+"    "+selected.Member+"    "+selected.Title;
            reason.Text=selected?.Cause ?? "未发现需要调整的项目。";
            original.Text=selected?.Before ?? "—"; revised.Text=selected?.After ?? "—"; effect.Text=selected?.Impact ?? "—";
            oldPlan.Study=newPlan.Study=study;
            oldPlan.Focused=newPlan.Focused=selected;
            oldPlan.Layout=newPlan.Layout=study.Baseline;
            bool review = selected != null && !selected.CanApply;
            bool candidate = selected?.CanApply==true && !Selected.Contains(selected);
            bool compared=comparison!=null && !candidate;
            newPlan.Revised = !review;
            rightTitle.Text = review ? "复核位置" : candidate ? "单项预览 · 未选" :
                compared && comparison.After.Available ? "试排结果" : "调整预览";
            rightTitle.Foreground = Color(review ? "#944217" : "#006C70");
            oldPlan.Trial=comparison?.Before;
            newPlan.Trial=compared ? comparison.After : null;
            if (selected!=null)
            {
                if (selected.ComparisonDirection!=null && comparison==null)
                {
                    // Explain why this alternative was excluded without making it selectable.
                    var diagram=ArrangementFeedback.Copy(study.Baseline);
                    diagram.Members.Single(m=>m.Id==selected.MemberId).Direction=selected.ComparisonDirection;
                    newPlan.Layout=diagram;
                    rightTitle.Text="备选跨向 · 未采用";
                }
                else if(selected.CanApply || compared)
                {
                    try { newPlan.Layout=study.Preview(candidate ? new List<LayoutChange>{selected} : Selected); }
                    catch(Exception error) { notice.Text=error.Message; accept.IsEnabled=false; }
                }
                if(comparison!=null)
                {
                    string before=comparison.Before.Dimensions(study,selected.MemberId);
                    string after=compared ? comparison.After.Dimensions(study,selected.MemberId) : "";
                    if(before.Length>0)original.Text=WithWidths(original.Text,before);
                    if(after.Length>0)revised.Text=WithWidths(revised.Text,after);
                }
            }
            Redraw();
        }
        private static string WithWidths(string text,string widths)
        {
            int estimate=text.IndexOf(" · 估计 ",StringComparison.Ordinal);
            return (estimate<0?text:text.Substring(0,estimate))+"\n"+widths;
        }
        private void Redraw() { oldPlan.InvalidateVisual(); newPlan.InvalidateVisual(); }
        private async void RunTrial()
        {
            if (running!=null || Test==null) return;
            running = new CancellationTokenSource();
            ClearTrial(); SetButtons();
            try
            {
                var result = await Test(study,Selected,running.Token,message => notice.Text=message);
                running.Token.ThrowIfCancellationRequested();
                ShowResult(result);
            }
            catch (OperationCanceledException) { notice.Text="试排已停止，原布置未变。"; }
            catch (Exception error) { notice.Text=error.Message; }
            finally { running.Dispose(); running=null; SetButtons(); if(closeRequested)Close(); }
        }
        private void ShowResult(LayoutTrialResult result)
        {
            notice.Text=result.Summary + (ReadOnlyReason==null ? "" : "\n"+ReadOnlyReason);
            tested=result.Fingerprint;
            comparison=result;
            var active=table.SelectedItem as Row;
            var extra=ArrangementFeedback.ReviewRows(study,result.Findings??new List<PartitionConflict>()).Select(item=>{
                if(item.ReviewChange==null)item.After="本次试排需复核";
                return new Row {Item=item};
            }).ToList();
            var picked=new HashSet<string>(Selected.SelectMany(c=>c.Affected));
            var display=rows.Where(r=>r.Item.CanApply || (r.Item.KeepAfterTrial && !picked.Contains(r.Item.MemberId)))
                .OrderByDescending(r=>r.Chosen).ToList();
            display.InsertRange(display.Count(r=>r.Chosen),extra);
            table.ItemsSource=display;
            table.SelectedItem=active!=null&&active.Chosen ? active : display.FirstOrDefault();
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            ShowRow();
            SetButtons();
        }
        private void Accept()
        {
            if (!accept.IsEnabled) return;
            try { Commit?.Invoke(study,Selected,tested); Accepted=true; Close(); }
            catch (Exception error) { notice.Text=error.Message; }
        }
        private void Cancel() { if (running!=null) running.Cancel(); else Close(); }
    }
}
