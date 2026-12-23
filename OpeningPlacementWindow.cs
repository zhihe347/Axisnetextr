using System;
using System.Collections.Generic;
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
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    internal sealed class PlacementWindow : Window
    {
        private sealed class Row : System.ComponentModel.INotifyPropertyChanged
        {
            internal PlacementEdit Edit;
            internal Action Changed;
            internal string Error, Shift, Location;
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            internal void Refresh()
            {
                PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(null));
            }
            private bool chosen=true;
            public bool Chosen
            {
                get=>chosen;
                set{if(chosen==value)return;chosen=value;Refresh();Changed?.Invoke();}
            }
            public string ObjectName=>Edit.Subject;
            public string Movement=>Error!=null?"待输入":Edit.Movement+(Edit.Manual?"  ·  手动":"");
            public string Description=>Edit.Description;
        }

        private readonly WrapPanel inputs=new WrapPanel{Margin=new Thickness(0,0,0,3)};
        private readonly TextBox shiftBox=Input("相对原位置的有符号位移，单位 mm");
        private readonly TextBox locationBox=Input("调整后的模型坐标，单位 mm");
        private readonly TextBlock shiftLabel=Label("",13),locationLabel=Label("",13),inputMessage=Label("",13);
        private bool filling;
        private static TextBox Input(string tip)
        {
            var box=new TextBox{Width=104,MinHeight=30,FontSize=14,ToolTip=tip,
                Padding=new Thickness(6,3,6,3),Margin=new Thickness(6,0,12,3),
                VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Right};
            box.GotKeyboardFocus+=(s,e)=>box.SelectAll();
            return box;
        }
        private static string Millimetres(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
        private bool ValidSelection=>!rows.Any(r=>r.Chosen && r.Error!=null);
        private void LoadInput(Row row)
        {
            filling=true;
            try
            {
                inputs.Visibility=inputMessage.Visibility=row==null?Visibility.Collapsed:Visibility.Visible;
                if(row==null)return;
                var edit=row.Edit;
                shiftLabel.Text=edit.InputLabel+" "+edit.AxisName+" / mm";
                locationLabel.Text=edit.PointLabel+" "+edit.AxisName+" / mm";
                shiftBox.Text=row.Shift??Millimetres(edit.Delta);
                locationBox.Text=row.Location??Millimetres(edit.Coordinate+edit.Delta);
                SetHint(row);
            }
            finally {filling=false;}
        }
        private void SetHint(Row row)
        {
            var edit=row.Edit;
            inputMessage.Text=row.Error??("建议 "+edit.SuggestedText+"    正值向"+(edit.MainAxis==0?"右":"上")+
                "，负值向"+(edit.MainAxis==0?"左":"下")+"。");
            inputMessage.Foreground=Brush(row.Error==null?"#475569":"#AD341B");
        }
        private void EditValue(bool coordinate)
        {
            if(filling || !(table.SelectedItem is Row row))return;
            string raw=(coordinate?locationBox.Text:shiftBox.Text).Trim().Replace('−','-').Replace('－','-').Replace('。','.');
            double mm;
            var style=NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint;
            row.Error=double.TryParse(raw,style,CultureInfo.InvariantCulture,out mm) ?
                row.Edit.SetValue(mm,coordinate) : "请输入毫米数，可带负号和小数。";
            filling=true;
            try
            {
                if(coordinate)shiftBox.Text=row.Error==null?Millimetres(row.Edit.Delta):"";
                else locationBox.Text=row.Error==null?Millimetres(row.Edit.Coordinate+row.Edit.Delta):"";
                row.Shift=shiftBox.Text;
                row.Location=locationBox.Text;
            }
            finally {filling=false;}
            row.Refresh();
            if(!row.Chosen)row.Chosen=true;
            else SelectChanged();
        }
        private void RestoreValue()
        {
            if(!(table.SelectedItem is Row row))return;
            row.Edit.Restore();
            row.Error=row.Shift=row.Location=null;
            row.Refresh();
            LoadInput(row);
            SelectChanged();
        }

        private readonly PlacementReview review;
        private readonly LayoutFeedbackSource model;
        private readonly string root,output,mode;
        private readonly Action verify;
        private readonly TextBlock heading=Label("",20,true), subtitle=Label("",13), count=Label("",14,true),
            name=Label("",17,true), detail=Label("",14), distance=Label("",15,true), note=Label("",13),
            progress=Label("",14), summary=Label("",14), report=Label("",13);
        private readonly DataGrid table=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,
            CanUserSortColumns=false,CanUserResizeRows=false,IsReadOnly=true,HeadersVisibility=DataGridHeadersVisibility.Column,
            SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,
            RowHeight=43,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Brush("#E4EBF0")};
        private readonly Button calculate,accept,stop,scope;
        private readonly ProgressBar bar=new ProgressBar{Height=3,Visibility=Visibility.Hidden,Margin=new Thickness(0,0,0,8)};
        private readonly PlacementDiagram diagram;
        private readonly List<Row> rows=new List<Row>();
        private CancellationTokenSource active;
        private PlacementResult suggestion;
        private string approved;
        private bool closed,searching,allowStructure=true;
        private readonly string cannotSave;
        private readonly int problemCount;
        internal PlugIn_SlicingPanel.LayoutRunReview Calculation;
        internal ArrangementScheme AcceptedDraft {get;private set;}
        internal List<PlacementEdit> Selected=>rows.Where(x=>x.Chosen).Select(x=>x.Edit).ToList();

        public PlacementWindow(LayoutFeedbackSource input,PlacementReview session,string serviceRoot,
            string directory,string operation,Action unchanged,int failed)
        {
            root=serviceRoot; output=directory; verify=unchanged;mode=operation;
            review=session;model=input;problemCount=failed;
            cannotSave=model.Blocked ?? (model.Live?"当前模型未关联原布置方案。可按图中坐标调整原模型。":null);
            Title="划分调整";
            Width=1190;Height=790;MinWidth=920;MinHeight=630;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            WorkflowUi.Apply(this);
            var page=new DockPanel{Margin=new Thickness(18,14,18,12),Background=Brushes.White};Content=page;
            var head=new DockPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(head,Dock.Top);page.Children.Add(head);
            var tools=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(tools,Dock.Right);head.Children.Add(tools);
            scope=WorkflowUi.Command(tools,"仅移洞口","layout",SwitchScope);
            scope.ToolTip="保持所有墙线及板区不变，重新查找门窗位置。";
            WorkflowWindows.ViewButton(tools,this);
            heading.Text="构件划分  /  调整布置";
            var labels=new StackPanel();labels.Children.Add(heading);labels.Children.Add(subtitle);head.Children.Add(labels);
            subtitle.Text=problemCount+" 组墙段无法分缝    "+mode;
            subtitle.Foreground=Brush("#52657A");subtitle.Margin=new Thickness(0,5,8,0);
            DockPanel.SetDock(bar,Dock.Top);page.Children.Add(bar);
            var bottom=new DockPanel{Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(bottom,Dock.Bottom);page.Children.Add(bottom);
            var actions=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(actions,Dock.Right);bottom.Children.Add(actions);
            stop=WorkflowUi.Command(actions,"停止","stop",()=>active?.Cancel());
            calculate=WorkflowUi.Command(actions,"试排所选","partition",Calculate);
            accept=WorkflowUi.Command(actions,"生成调整方案","check",Accept,true);
            WorkflowUi.Command(actions,"关闭",null,Close);
            var status=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
            progress.Foreground=Brush("#155B78");report.Foreground=Brush("#475569");
            status.Children.Add(progress);status.Children.Add(report);
            bottom.Children.Add(new ScrollViewer{Content=status,MaxHeight=102,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            var main=new Grid();main.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(0.375,GridUnitType.Star),MinWidth=345});
            main.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(0.625,GridUnitType.Star)});
            page.Children.Add(main);
            var side=new DockPanel{Margin=new Thickness(0,0,16,0)};main.Children.Add(side);
            count.Margin=new Thickness(0,4,0,12);DockPanel.SetDock(count,Dock.Top);side.Children.Add(count);
            var mark=new FrameworkElementFactory(typeof(CheckBox));
            mark.SetBinding(ToggleButton.IsCheckedProperty,new Binding("Chosen"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
            mark.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            mark.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            mark.SetValue(ToolTipProperty,"计入本次调整");
            table.Columns.Add(new DataGridTemplateColumn{Header="",Width=34,CellTemplate=new DataTemplate{VisualTree=mark}});
            void Column(string title,string path,double fraction,double min)
            {
                var text=new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty,new Binding(path));
                text.SetBinding(ToolTipProperty,new Binding(path));
                text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
                text.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
                text.SetValue(MarginProperty,new Thickness(4,0,3,0));
                table.Columns.Add(new DataGridTemplateColumn{Header=title,MinWidth=min,
                    Width=new DataGridLength(fraction,DataGridLengthUnitType.Star),CellTemplate=new DataTemplate{VisualTree=text}});
            }
            Column("构件","ObjectName",1.7,107);Column("移动量","Movement",1.1,91);Column("原因","Description",1,79);
            table.FontSize=13;table.SelectionChanged+=(s,e)=>{LoadInput(table.SelectedItem as Row);ShowSelected();};
            table.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Space&&table.SelectedItem is Row row)
                {row.Chosen=!row.Chosen;table.Items.Refresh();e.Handled=true;}};
            side.Children.Add(table);
            var right=new DockPanel();Grid.SetColumn(right,1);main.Children.Add(right);
            name.Margin=new Thickness(0,2,0,8);DockPanel.SetDock(name,Dock.Top);right.Children.Add(name);
            detail.Margin=new Thickness(0,0,0,9);DockPanel.SetDock(detail,Dock.Top);right.Children.Add(detail);
            inputs.Children.Add(shiftLabel);inputs.Children.Add(shiftBox);
            inputs.Children.Add(locationLabel);inputs.Children.Add(locationBox);
            WorkflowUi.Command(inputs,"恢复建议","undo",RestoreValue);
            DockPanel.SetDock(inputs,Dock.Top);right.Children.Add(inputs);
            inputMessage.Margin=new Thickness(0,0,0,8);DockPanel.SetDock(inputMessage,Dock.Top);right.Children.Add(inputMessage);
            shiftBox.TextChanged+=(s,e)=>EditValue(false);
            locationBox.TextChanged+=(s,e)=>EditValue(true);
            LoadInput(null);
            var legend=new StackPanel{Margin=new Thickness(0,10,0,0)};
            distance.Foreground=Brush("#006960");legend.Children.Add(distance);
            note.Foreground=Brush("#475569");note.Margin=new Thickness(0,5,0,0);legend.Children.Add(note);
            summary.Margin=new Thickness(0,9,0,0);legend.Children.Add(summary);
            var scroller=new ScrollViewer{Content=legend,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=142};
            DockPanel.SetDock(scroller,Dock.Bottom);right.Children.Add(scroller);
            diagram=new PlacementDiagram(input);
            right.Children.Add(new Border{BorderBrush=Brush("#D5E1EB"),BorderThickness=new Thickness(1),Background=Brush("#F7FAFC"),Child=diagram});
            progress.Text="已有划分记录。点击“查找建议”检查可调整位置。";
            accept.ToolTip="先试排所选调整，通过后另存为布置方案。已试排的相同输入直接使用结果。";
            calculate.ToolTip="只看试排结果，暂不生成方案。";
            PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){Close();e.Handled=true;}};
            Closed+=(s,e)=>{closed=true;active?.Cancel();};
            Buttons();
        }

        private static TextBlock Label(string text,double size,bool bold=false)=>new TextBlock{
            Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            VerticalAlignment=VerticalAlignment.Center};
        internal static Brush Brush(string hex)
        {
            var b=(Brush)new BrushConverter().ConvertFromString(hex);b.Freeze();return b;
        }
        private JObject partitionSuggestions;

        internal void ShowPartitionSuggestions(JObject raw)
        {
            if(raw==null)return;
            try
            {
                verify();
                var value=review.FromPartition(raw);
                if(value==null)
                {
                    progress.Text="构件或划分条件已变，请重新查找建议。";
                    return;
                }
                partitionSuggestions=(JObject)raw.DeepClone();
                Present(value);
            }
            catch(InvalidOperationException ex){progress.Text=ex.Message;}
        }

        internal void FocusEdit(string id)
        {
            var row=rows.FirstOrDefault(r=>r.Edit.Id==id);
            if(row==null)return;
            table.SelectedItem=row;
            if(table.IsLoaded)table.ScrollIntoView(row);
            else table.Loaded+=(s,e)=>{if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);};
        }

        private void SwitchScope()
        {
            if(active!=null || closed)return;
            allowStructure=!allowStructure;
            if(allowStructure && partitionSuggestions!=null)
            {
                ShowPartitionSuggestions(partitionSuggestions);
                return;
            }
            Search();
        }

        private void Buttons()
        {
            bool busy=active!=null;
            bar.Visibility=busy?Visibility.Visible:Visibility.Hidden;bar.IsIndeterminate=busy;
            stop.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
            scope.IsEnabled=!busy;
            scope.Content=allowStructure?"仅移洞口":"考虑墙体联动";
            scope.ToolTip=allowStructure?"固定墙线和板区边界，重新查找洞口位置。":"允许试算墙端及内墙交点变化，模型保持原样。";
            calculate.Visibility=!busy&&approved==null?Visibility.Visible:Visibility.Collapsed;
            calculate.Content=suggestion==null?"查找建议":"试排所选";
            calculate.IsEnabled=!busy&&ValidSelection&&(suggestion==null || Selected.Count>0);
            if(suggestion!=null && rows.Count==0)calculate.Visibility=Visibility.Collapsed;
            accept.Visibility=cannotSave==null && rows.Count>0?Visibility.Visible:Visibility.Collapsed;
            accept.IsEnabled=!busy&&ValidSelection&&Selected.Count>0&&Calculation!=null&&cannotSave==null;
            count.Text=rows.Count==0?"调整项目":"已选 "+Selected.Count+" / "+rows.Count+" 项";
        }
        private void SelectChanged()
        {
            approved=null;
            if(!searching)active?.Cancel();
            progress.Text=!ValidSelection?"请修改标为待输入的数值。":Selected.Count==0?"未选择调整项。":"数值或选项已更改。生成方案时将按新位置试排。";
            report.Text=cannotSave??"";
            Buttons();ShowSelected();
        }
        private void ShowSelected()
        {
            var row=table.SelectedItem as Row;
            var item=row?.Edit;
            if(row!=null)SetHint(row);
            diagram.Pick(row?.Error!=null?null:item,row?.Chosen==true?Selected:new List<PlacementEdit>{item},row?.Chosen==true);
            if(item==null){LoadInput(null);name.Text="调整位置";detail.Text=note.Text=distance.Text="";return;}
            var floor=int.TryParse(item.Floor,out _) ? item.Floor+" 层":item.Floor;
            name.Text=floor+"    "+item.Subject+"    "+(row.Error!=null?"待输入":item.Movement)+(row.Chosen?"":"  ·  未选");
            detail.Text=(item.Kind=="opening"?"洞口中心  ":item.Kind=="junction"?"墙轴线  ":"墙端  ")+item.Position
                +(item.Kind=="opening"?"      洞宽 "+PlacementEdit.N(item.Width)+" mm":"");
            if(row.Error!=null){detail.Text="原坐标  "+item.AxisName+" = "+PlacementEdit.N(item.Coordinate)+" mm";distance.Text=note.Text="";return;}
            distance.Foreground=Brush(item.After+1e-6<item.Minimum?"#AD341B":"#006960");
            distance.Text=item.Distance+(item.After+1e-6<item.Minimum?"，需重新分缝":"");
            if(!row.Chosen)
            {
                distance.Foreground=Brush("#93500F");
                distance.Text="此项未勾选，试排保留原位。";
                note.Text="右图是勾选后的预览。若要采用该位置，请勾选左侧项目。";
                return;
            }
            if(approved!=null && item.Kind=="opening")
            {
                var checkedHole=(Calculation?.Report?["result"]?["placement_preview"]?["opening_placements"] as JArray)?
                    .OfType<JObject>().FirstOrDefault(h=>(string)h["opening_id"]==item.Id);
                if(checkedHole?["actual_piers_mm"] is JArray piers && piers.Count==2)
                {
                    distance.Foreground=Brush("#006960");
                    distance.Text="试排洞边净距 "+PlacementEdit.N((double)piers[0])+" / "+PlacementEdit.N((double)piers[1])+
                        " mm，要求 "+PlacementEdit.N((double)checkedHole["strict_clearance_mm"])+" mm";
                }
            }
            note.Text=item.Kind=="opening"?(item.Coupled?"相交墙需要共用同一节点分法。":"按门窗原宽平移。")+"洞高、窗台和门槛标高保持原值。":
                item.Kind=="wall_end"?"按原墙方向调整端点，另一端固定。":
                "仅移洞口无法满足交点两侧的板宽。同步调整 "+item.LinkedNames+"，需核对支承和建筑净距。";
        }
        private void Present(PlacementResult value)
        {
            suggestion=value;approved=null;
            table.ItemsSource=null;rows.Clear();
            rows.AddRange(value.Edits.Select(e=>new Row{Edit=e,Changed=SelectChanged}));
            table.ItemsSource=rows;
            table.SelectedItem=rows.FirstOrDefault();
            int holes=rows.Count(x=>x.Edit.Kind=="opening"),structural=rows.Count-holes;
            subtitle.Text=mode+"    "+problemCount+" 组墙段无法分缝    "+holes+" 处洞口"+
                (structural==0?"":"    "+structural+" 处墙体联动");
            progress.Text=value.Explanation;
            if(rows.Count>0 && value.Status=="compatible" && cannotSave==null)
                progress.Text="可修改移动量或目标坐标。生成方案时自动检查所选调整。";
            report.Text=cannotSave??"";
            summary.Text=structural>0 && cannotSave==null?"原方案保留。请在结构布置中核对墙端、交点和板区边界。":
                "试算不修改原布置。";
            if(rows.Count==0 || cannotSave!=null)summary.Text="";
            if(!string.IsNullOrEmpty(value.Unresolved))
                summary.Text=value.Unresolved+(!allowStructure && value.Shortages?.Count>0?"点“考虑墙体联动”可试算墙端调整。":"");
            ShowSelected();Buttons();
        }
        private async void Search()
        {
            if(active!=null || closed)return;
            searching=true;active=new CancellationTokenSource();
            suggestion=null;approved=null;report.Text=summary.Text="";
            table.ItemsSource=null;rows.Clear();ShowSelected();
            progress.Text="检查墙板分缝…"; Buttons();
            try
            {
                verify();
                var value=await review.Search(root,output,allowStructure,active.Token,text=>progress.Text=text);
                active.Token.ThrowIfCancellationRequested();
                verify();
                Present(value);
            }
            catch(OperationCanceledException){progress.Text="查找已停止。";}
            catch(Exception ex){progress.Text=ex.GetBaseException().Message;}
            finally {active.Dispose();active=null;searching=false;Buttons();}
        }
        private string AdjustmentIssue()
        {
            var failed=Calculation?.Report?["result"]?["preparation"]?["issues"] as JArray;
            if(failed==null)return null;
            var walls=new HashSet<string>();
            foreach(var issue in failed.OfType<JObject>().Where(i=>(string)i["reason"]=="no_compact_geometry_path"))
            {
                if(issue["source_ids"] is JArray ids)walls.UnionWith(ids.Values<string>());
                if(issue["element_id"]!=null)walls.Add((string)issue["element_id"]);
            }
            var row=rows.Where(r=>walls.Contains(r.Edit.Host??r.Edit.Id) || r.Edit.Targets.Any(t=>walls.Contains(t.Id)))
                .OrderBy(r=>r.Chosen?1:0).ThenBy(r=>r.Edit.Manual?0:1).FirstOrDefault();
            if(row==null)return null;
            FocusEdit(row.Edit.Id);
            string action=!row.Chosen?"未勾选，可勾选后再试排。":
                row.Edit.Manual?"移动后仍无法分缝，可修改数值或恢复建议。":"所在墙段仍无法分缝，请核对联动项。";
            return row.Edit.Subject+" "+action;
        }

        private void Reviewed(LayoutTrialResult result)
        {
            approved=result.Fingerprint;
            progress.Text=approved==null?AdjustmentIssue()??"所选位置未通过试排。":"调整后可以划分。";
            report.Text=result.Summary+(cannotSave==null?"":"\n"+cannotSave);
            Buttons();ShowSelected();
        }
        private void Calculate()=>RunTrial(false);

        private async void RunTrial(bool generate)
        {
            if(active!=null||closed||approved!=null)return;
            if(suggestion==null){Search();return;}
            if(!ValidSelection||Selected.Count==0||Calculation==null)return;
            active=new CancellationTokenSource();approved=null;
            progress.Text="试排所选调整…";report.Text="";Buttons();
            try
            {
                verify();
                var trial=review.Trial(Selected);
                var outcome=await Calculation.ReviewPlacement(trial.Source,active.Token,message=>progress.Text=message);
                review.CheckSource();
                active.Token.ThrowIfCancellationRequested();verify();
                if(outcome.Fingerprint!=null && outcome.Fingerprint!=trial.Fingerprint)
                    throw new InvalidOperationException("划分结果与所选调整不符。");
                if(!string.IsNullOrWhiteSpace(trial.SpanChanges))outcome.Summary=trial.SpanChanges+"\n"+outcome.Summary;
                Reviewed(outcome);
            }
            catch(OperationCanceledException){progress.Text=ValidSelection?"复算已停止，模型未改变。":"请补齐调整数值。";}
            catch(Exception ex){progress.Text=ex.GetBaseException().Message;}
            finally {active.Dispose();active=null;Buttons();}
            if(generate && approved!=null && !closed)Accept();
        }
        private void Accept()
        {
            if(!accept.IsEnabled || closed || active!=null || !ValidSelection || Selected.Count==0)return;
            if(approved==null){RunTrial(true);return;}
            try
            {
                verify();
                if(model.Live || model.Blocked!=null || Calculation==null)
                    throw new InvalidOperationException(model.Blocked??"需先复算已关联的布置方案。");
                var actual=review.Trial(Selected);
                Calculation.RequireDraft(approved,actual.Source);
                AcceptedDraft=actual.Draft;
                Close();
            }
            catch(Exception ex){progress.Text=ex.GetBaseException().Message;}
        }
    }

    // The two plans always share the same origin and scale. Changes below the
    // screen resolution are dimensioned numerically rather than exaggerated.
    internal sealed class PlacementDiagram : FrameworkElement
    {
        private readonly Dictionary<string,LayoutInputElement> elements;
        private PlacementEdit item;
        private List<PlacementEdit> picked;
        private bool included;
        private static readonly Brush Ink=PlacementWindow.Brush("#293E51"), Old=PlacementWindow.Brush("#A84618"),
            Good=PlacementWindow.Brush("#04766D"), Wall=PlacementWindow.Brush("#75899C"),
            Line=PlacementWindow.Brush("#CDDBE6"), Sky=PlacementWindow.Brush("#E8F1F8"),
            Base=PlacementWindow.Brush("#F7FAFC"), White=Brushes.White;
        private static readonly Typeface Font=new Typeface("Microsoft YaHei UI, Microsoft YaHei");
        public PlacementDiagram(LayoutFeedbackSource source)
        {
            elements=source.Snapshot["source_elements"].ToObject<List<LayoutInputElement>>().ToDictionary(x=>x.Id);
            ClipToBounds=true;
        }
        internal void Pick(PlacementEdit focus,List<PlacementEdit> selection,bool chosen)
        {
            item=focus;picked=selection;included=chosen;
            InvalidateVisual();
        }
        private void Text(DrawingContext dc,string text,Brush ink,double x,double y,double height=13,bool centered=false)
        {
            var t=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Font,height,ink,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t,new Point(centered?x-t.Width/2:x,y));
        }
        private Point At(LayoutInputElement e,int v,bool after)
        {
            var p=new Point(e.Geometry[3*v],e.Geometry[3*v+1]);
            if(after)foreach(var c in picked)
                if(c.Targets.Any(t=>t.Id==e.Id&&t.Vertices.Contains(v)))p+=new Vector(c.Dx,c.Dy);
            return p;
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width=ActualWidth,height=ActualHeight;
            if(width<200 || height<120)return;
            if(item==null)
            {
                Text(dc,"选择构件查看调整位置",Wall,width/2,height/2-10,14,true);return;
            }
            var focus=elements[item.Id];
            var floor=elements.Values.Where(e=>e.FloorId==focus.FloorId && e.Geometry?.Length>=6).ToList();
            var walls=floor.Where(e=>e.Kind=="wall").ToList();
            var holes=floor.Where(e=>e.Kind=="opening").ToList();
            var target=elements[item.Host??item.Id];
            bool opening=item.Kind=="opening";
            double footer=height<210?42:opening?130:70;
            double top=height-footer;
            double w=width/2;
            var start=At(target,0,false);var end=At(target,1,false);
            Point center=new Point((start.X+end.X)/2,(start.Y+end.Y)/2);
            if(item.Kind=="wall_end")center=At(target,item.Targets[0].Vertices[0],false);
            double rangeX=item.Kind=="wall_end"?2400:Math.Max(2300,Math.Abs(start.X-end.X)+1200);
            double rangeY=item.Kind=="wall_end"?2400:Math.Max(2200,Math.Abs(start.Y-end.Y)+1200);
            rangeX+=2*Math.Abs(item.Dx);rangeY+=2*Math.Abs(item.Dy);
            double zoom=Math.Min((w-20)/rangeX,(top-60)/rangeY);
            zoom=Math.Max(.0001,zoom);
            for(int pass=0;pass<2;pass++)
            {
                bool after=pass==1;
                Brush paint=after?Good:Old;
                double x=pass*w;
                dc.PushClip(new RectangleGeometry(new Rect(x,32,w,Math.Max(0,top-32))));
                dc.DrawRectangle(White,null,new Rect(x,32,w,Math.Max(0,top-32)));
                Point Project(Point p)=>new Point(x+w/2+(p.X-center.X)*zoom,(top+32)/2-(p.Y-center.Y)*zoom);
                foreach(var slab in floor.Where(e=>e.Kind=="slab" && e.Geometry.Length==15))
                {
                    var g=new StreamGeometry();
                    using(var path=g.Open())
                    {
                        path.BeginFigure(Project(At(slab,0,after)),true,true);
                        for(int i=1;i<4;i++)path.LineTo(Project(At(slab,i,after)),true,true);
                    }
                    dc.DrawGeometry(item.Targets.Any(t=>t.Id==slab.Id)?Sky:Base,new Pen(Line,1),g);
                }
                foreach(var e in walls.OrderBy(e=>e==target))
                {
                    bool active=e==focus;
                    var stroke=new Pen(active?paint:e==target?Ink:Wall,Math.Max(3.5,zoom*132));
                    dc.DrawLine(stroke,Project(At(e,0,after)),Project(At(e,1,after)));
                }
                foreach(var e in holes.OrderBy(e=>e==focus))
                {
                    var a=Project(At(e,0,after));var b=Project(At(e,1,after));
                    dc.DrawLine(new Pen(White,Math.Max(5,zoom*155)),a,b);
                    dc.DrawLine(new Pen(e==focus?paint:Line,e==focus?5:2),a,b);
                    if(e==focus)
                    {
                        foreach(var pt in new[]{a,b})dc.DrawEllipse(paint,null,pt,3.8,3.8);
                    }
                }
                var marker=Project(At(focus,item.Kind=="wall_end"?item.Targets[0].Vertices[0]:0,after));
                if(item.Kind!="wall_end")
                {
                    var q=Project(At(focus,1,after));
                    marker=new Point((marker.X+q.X)/2,(marker.Y+q.Y)/2);
                }
                dc.DrawEllipse(White,new Pen(paint,2),marker,6.5,6.5);
                dc.DrawEllipse(paint,null,marker,2.6,2.6);
                string axis=item.AxisName;
                var coordinate=item.Coordinate+(after?item.Delta:0);
                dc.Pop();
                Text(dc,after?(included?"调整后":"未选 · 预览"):"原布置",paint,x+12,6,14);
                Text(dc,axis+" = "+PlacementEdit.N(coordinate),Ink,x+w-66,6,13,true);
            }
            dc.DrawLine(new Pen(Line,1),new Point(w,0),new Point(w,top));
            dc.DrawLine(new Pen(Line,1),new Point(0,top),new Point(width,top));
            if(!opening||footer<100)
            {
                Text(dc,item.Description+"   "+item.Movement,Good,width/2,top+(footer-20)/2,14,true);return;
            }
            double left=Math.Min(0,item.Panels.Min(b=>b[0])),right=Math.Max(item.Length,item.Panels.Max(b=>b[1]));
            double scale=(width-200)/(right-left);
            if(scale<=0 || double.IsInfinity(scale))return;
            double X(double mm)=>78+(mm-left)*scale;
            double d=item.Dx*item.Axis[0]+item.Dy*item.Axis[1];
            Text(dc,"沿墙展开  ·  按候选板边比较洞边净距",Ink,12,top+9);
            for(int i=0;i<2;i++)
            {
                Brush paint=i==0?Old:Good;
                double y=top+54+39*i;
                Text(dc,i==0?"原位":included?"调整后":"预览",paint,13,y-10);
                foreach(var panel in item.Panels)
                {
                    double a=X(panel[0]),b=X(panel[1]);
                    if(b-a>0)dc.DrawRectangle(Sky,new Pen(Wall,1),new Rect(a,y-8,b-a,16));
                    if(b<X(right)-.01)
                        dc.DrawLine(new Pen(Ink,1),new Point(b,y-13),new Point(b,y+13));
                }
                double pos=item.Left+d*i;
                var rect=new Rect(X(pos),y-9,Math.Max(1,item.Width*scale),18);
                dc.DrawRectangle(paint,null,rect);
                Text(dc,PlacementEdit.N(i==0?item.Before:item.After)+" mm",paint,width-61,y-10,14,true);
            }
        }
    }
}
