using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace Axisnetextr
{
    public sealed partial class SlicingCostSettingsWindow : Window
    {
        private sealed class CostValueConverter : IValueConverter
        {
            public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
            { return System.Convert.ToString(value,culture); }
            public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)
            {
                string text=(value as string)??"";
                var type=Nullable.GetUnderlyingType(targetType)??targetType;
                if(type==typeof(string))return text;
                if(string.IsNullOrWhiteSpace(text)&&Nullable.GetUnderlyingType(targetType)!=null)return null;
                if(type==typeof(decimal))return decimal.Parse(text.Trim(),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,culture);
                if(type==typeof(int))return int.Parse(text.Trim(),NumberStyles.Integer,culture);
                return System.Convert.ChangeType(text,type,culture);
            }
        }
        private static readonly IValueConverter CostConverter=new CostValueConverter();
        public SlicingCostProfile Profile { get; private set; }
        private readonly List<DataGrid> grids = new List<DataGrid>();
        private readonly List<TextBox> profileFields = new List<TextBox>();
        private readonly List<Tuple<System.Reflection.PropertyInfo,TextBox>> nodeFields = new List<Tuple<System.Reflection.PropertyInfo,TextBox>>();
        private readonly TextBlock feedback = new TextBlock { Foreground=Brushes.Firebrick, TextWrapping=TextWrapping.Wrap };
        private readonly bool geometryStage;
        private readonly string operation;
        private bool GeometryOnly=>geometryStage&&operation=="geometry";
        private bool PreliminaryReview=>operation=="review";
        private bool WeightedPartition=>operation=="weighted_partition"||operation=="weight_grid";
        private bool RankedComparison=>operation=="ranked"||operation=="ga_ranked"||WeightedPartition;
        private readonly decimal? initialCostArea;
        private readonly Newtonsoft.Json.Linq.JObject auxiliaryReviewSource;
        public SlicingCostSettingsWindow(SlicingCostProfile profile):this(profile,false){}
        public SlicingCostSettingsWindow(SlicingCostProfile profile, bool geometryStage):this(profile,geometryStage,null){}
        private List<CompleteAuxiliaryEdgeReview> auxiliaryReviewRows=new List<CompleteAuxiliaryEdgeReview>();
        public SlicingCostSettingsWindow(SlicingCostProfile profile, bool geometryStage, Newtonsoft.Json.Linq.JObject auxiliarySource)
            :this(profile,geometryStage,auxiliarySource,null){}

        internal SlicingCostSettingsWindow(SlicingCostProfile profile, bool geometryStage, Newtonsoft.Json.Linq.JObject auxiliarySource,string operation)
        {
            this.geometryStage=geometryStage;
            this.operation=operation;
            auxiliaryReviewSource=auxiliarySource==null?null:(Newtonsoft.Json.Linq.JObject)auxiliarySource.DeepClone();
            Profile=JsonConvert.DeserializeObject<SlicingCostProfile>(JsonConvert.SerializeObject(profile),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
            if(RankedComparison&&Profile.ProjectCostTable==null)Profile.ProjectCostTable=new SlicingProjectCostInputs();
            if(RankedComparison)
            {
                SlicingProjectCostTable.FillModelArea(Profile.ProjectCostTable,auxiliarySource);
                initialCostArea=Profile.ProjectCostTable.AccountingAreaM2;
            }
            if(auxiliarySource!=null&&!GeometryOnly&&!RankedComparison)auxiliaryReviewRows=CompleteConstraintSourceCapture.SynchronizeAuxiliaryReviews(Profile,auxiliarySource);
            Title=GeometryOnly?"几何预览参数":PreliminaryReview?"项目参数（划分与工程初核）":RankedComparison?"整数划分项目参数":geometryStage?"完整工程与优化参数":"项目成本与施工条件";
            Width=GeometryOnly?700:PreliminaryReview?960:1080;
            Height=GeometryOnly?425:PreliminaryReview?640:780;
            MinWidth=GeometryOnly?600:PreliminaryReview?820:900;
            MinHeight=GeometryOnly?340:PreliminaryReview?460:580;
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source=new Uri("/Axisnetextr;component/EconomicsTheme.xaml",UriKind.Relative) });
            FontFamily=new FontFamily("Microsoft YaHei");FontSize=13;Foreground=Ink;Background=Surface;WindowStartupLocation=WindowStartupLocation.CenterOwner;
            WorkflowUi.Apply(this);
            var root=new DockPanel{Margin=new Thickness(16),Background=Background};Content=root;
            var heading=new StackPanel{Margin=new Thickness(0,0,0,16)};DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
            heading.Children.Add(new TextBlock{Text=Title,FontSize=25,FontWeight=FontWeights.SemiBold});
            heading.Children.Add(Note(GeometryOnly?"核对下方三项缝宽即可生成预览。模台、报价、设备和目标权重留到工程校核及优化时填写。":
                PreliminaryReview?"已有项目参数会自动带入。生成候选只需核对接缝尺寸，模台和资源资料可留空，缺项会在初核结果中提示。":
                operation=="weighted_partition"?"按成本、板型和墙板竖缝比较方案，权重随本项目保存。":
                operation=="weight_grid"?"按多组权重比较分板方案，分析成本、板型和竖缝的变化。":
                RankedComparison?"按报价表计算含税方案费用，再比较构件类型数和墙板竖缝总长。":
                operation=="references"?"单目标参考需要实际工程条件及计价依据。权重和归一化范围可以留空。":
                operation=="weighted"?"三目标加权需要实际工程条件、计价依据、目标权重和归一化范围。":
                operation=="sensitivity"?"权重比较需要实际工程条件、计价依据、共同归一化范围和待比较的权重组。":
                operation=="pareto"?"阈值比较需要实际工程条件、计价依据和待比较的阈值。权重和归一化范围可以留空。":
                geometryStage?"先核对划分构造。工程校核和方案优化所需的资料按用途放在后两页，可分阶段填写。":
                "填写报价与可用设备，为候选方案提供统一的比较依据。"));
            var bottom=new StackPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);bottom.Children.Add(feedback);
            var bar=new DockPanel();bottom.Children.Add(bar);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(actions,Dock.Right);bar.Children.Add(actions);
            WorkflowWindows.ViewButton(actions,this);
            Button(actions,"取消",()=>Close());Button(actions,"保存设置",()=>{if(Commit())WorkflowWindows.Accept(this);},true);
            var files=new StackPanel{Orientation=Orientation.Horizontal};bar.Children.Add(files);
            Button(files,"导入参数",Import);Button(files,"导出参数",Export);
            if(!geometryStage&&!PreliminaryReview)Button(files,"补齐参考价",()=>{if(!Commit())return;Profile.FillMissingReferencePrices();foreach(var grid in grids)grid.Items.Refresh();feedback.Text="已为可匹配的空白项目补充参考单价及估算来源。";});
            var construction=BuildConstructionSettings();
            if(GeometryOnly){root.Children.Add(new ScrollViewer{Content=construction,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});return;}
            var tabs=new TabControl();root.Children.Add(tabs);
            if(geometryStage&&!RankedComparison)
            {
                tabs.Items.Add(Tab("划分构造",construction));
                AddCompleteTabs(tabs);
                tabs.SelectedIndex=0;
                return;
            }
            if(PreliminaryReview)
            {
                if(Profile.Complete==null)Profile.Complete=new CompleteProjectConditions();
                tabs.Items.Add(Tab("接缝尺寸",construction));
                tabs.Items.Add(Tab("单块模台",ProductionTableSettings(Profile.Complete,true)));
            }
            else
            {
            if(RankedComparison)
            {
                if(Profile.Complete==null)Profile.Complete=new CompleteProjectConditions();
                construction.Children.Add(CompleteObjectives(Profile.Complete));
                tabs.Items.Add(Tab("划分构造",construction));
                tabs.Items.Add(Tab("单块模台",ProductionTableSettings(Profile.Complete,true)));
                tabs.Items.Add(Tab("综合报价",BuildProjectCostTableSettings()));
            }
            else
            {
            var quotes=new StackPanel{Margin=new Thickness(14)};
            quotes.Children.Add(Note("本页用于当前算法的差异费用比较。空白为未填写，0须有明确计价依据。"));
            Fields(quotes,"项目名称",nameof(Profile.Project),"报价日期 / 版本",nameof(Profile.QuoteDate));
            var q=Grid(Profile.Quotes,false,350);
            Column(q,"成本项目","Name",200,true);Column(q,"单位","Unit",60,true);Column(q,"计价方式","PricingMode",100,true);Column(q,"综合单价 / 元","Price",120);
            q.BeginningEdit+=(s,e)=>{var selected=e.Row.Item as SlicingQuote;if(selected?.UseBreakdown==true&&(e.Column.Header as string)=="综合单价 / 元"){e.Cancel=true;feedback.Text="此项正在使用明细计算，原综合单价不参与计费；请点击下方“单价组成”修改或切回综合报价。";}};
            var detail=new FrameworkElementFactory(typeof(TextBlock));detail.SetBinding(TextBlock.TextProperty,new Binding("Coverage"){StringFormat="计价范围：{0}"});detail.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);detail.SetValue(TextBlock.MarginProperty,new Thickness(16,10,16,12));detail.SetValue(TextBlock.ForegroundProperty,Muted);
            q.RowDetailsTemplate=new DataTemplate{VisualTree=detail};q.RowDetailsVisibilityMode=DataGridRowDetailsVisibilityMode.VisibleWhenSelected;
            quotes.Children.Add(q);
            Button(quotes,"单价组成 / 切换计价方式",()=>{if(!Commit())return;var selected=q.SelectedItem as SlicingQuote;if(selected==null){feedback.Text="请先选择一个成本项目。";return;}var editor=CreateBreakdownWindow(selected);WorkflowWindows.ShowEditor(this,editor,()=>{q.Items.Refresh();feedback.Text="已更新单价组成。";});});
            quotes.Children.Add(Note("先选择项目，再展开单价组成。明细计算与综合报价二选一；毛面积仅用于对应作业量，不代替混凝土净体积或钢筋清单。"));
            tabs.Items.Add(Tab("综合报价",quotes));
            Fields(construction,"成本权重",nameof(Profile.PhaseTwoCostWeight),"构件类型系数权重",nameof(Profile.PhaseTwoTypeWeight),
                "接缝总长度权重",nameof(Profile.PhaseTwoSeamWeight));
            construction.Children.Add(Note("三个权重均由项目确定且合计为1。新优化参数留空时保存为待填写，不从旧模式或测试案例复制。"));
            tabs.Items.Add(Tab("划分构造",construction));
            }
            }
            var resourceTabs=PreliminaryReview||RankedComparison?new TabControl{Margin=new Thickness(12)}:tabs;
            var logistics=new StackPanel{Margin=new Thickness(14)};
            logistics.Children.Add(Note("选择车型，核对装载上限和车价。"));
            logistics.Children.Add(Note("墙板可选平放或竖直插架运输；楼板固定平放。两类构件分车计费，不混装。所有尺寸以 mm 填写，净载重须已扣除支架及垫块重量。"));
            var orientation=new ComboBox{ItemsSource=new[]{"立式架","平放"},SelectedItem=Profile.WallTransportOrientation,Width=180,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,8)};
            logistics.Children.Add(new TextBlock{Text="墙板运输方式（楼板始终平放）"});logistics.Children.Add(orientation);
            orientation.SelectionChanged+=(sender,args)=>Profile.WallTransportOrientation=(string)orientation.SelectedItem;
            logistics.Children.Add(Note("立式架按墙板长度沿车长、板高竖直建模，不自动旋转或倾斜。总高=车台离地高度+架底垫高+墙板包络高度；车宽占用=支架固定占宽+各板厚度+板间净距。倾斜靠架需另行核对，不能直接套用本模型。"));
            if(!PreliminaryReview&&!RankedComparison)
            {
                Fields(logistics,"MILP 楼板最小分格宽度 / mm",nameof(Profile.MilpSlabMinimumWidthMm),
                    "MILP 楼板最大分格宽度 / mm",nameof(Profile.MilpSlabMaximumWidthMm));
                logistics.Children.Add(Note("分格宽度按接缝中心线计，请填写项目或厂家的制作限制；推荐板宽不等于硬性上下限。"));
            }
            Field(logistics,"钢筋混凝土综合密度（t/m³）",nameof(Profile.DensityTonM3));
            logistics.Children.Add(Note("单位换算示例：2500 kg/m³ = 2.5 t/m³；车辆 12 m 应填 12000 mm。示例不是项目默认值。"));
            if(!PreliminaryReview&&!RankedComparison)logistics.Children.Add(Note("MILP 求解需要制作宽度、密度、车辆及吊装资源。保存设置用于当前划分窗口；关闭前可导出参数，下次打开后导入。"));
            var t=Grid(Profile.Trucks,true,290);
            t.Columns.Add(new DataGridComboBoxColumn{Header="运输模式",ItemsSource=new[]{"待指定","常规运输","超宽运输"},SelectedItemBinding=new Binding("TransportMode"),Width=95});
            t.Columns.Add(new DataGridComboBoxColumn{Header="本项目路线",ItemsSource=new[]{"待确认","已确认可用","不可用"},SelectedItemBinding=new Binding("RouteStatus"),Width=100});
            AddTruckChoices(logistics,t);
            if(!RankedComparison)t.InitializingNewItem+=(s,e)=>{var row=e.NewItem as SlicingTruck;if(row!=null){row.TripPrice=1800;row.Source="参考估算：单程100 km、往返200 km×6元/km+调度600元=1800元/车次；不含超限护送等专项费，需按路线改价；装载能力另行核实";}};
            Column(t,"车型","Name",110);Column(t,"可用车长 mm","LongMm",85);Column(t,"可用车宽 mm","ShortMm",85);Column(t,"平放单槽厚度 mm","ThickMm",95);Column(t,"净载重 t","PayloadTon",80);Column(t,"平放每车块数","Slots",90);
            Column(t,"元/车次","TripPrice",90);
            if(RankedComparison)logistics.Children.Add(Note("按车次计费时，综合报价采用可用车型的估算车次及本表每车单价。"));
            Column(t,"车台离地 mm","DeckHeightMm",90);Column(t,"架底垫高 mm","RackBaseHeightMm",90);
            Column(t,"允许总高 mm","MaxLoadedHeightMm",90);Column(t,"架体固定占宽 mm","RackFixedWidthMm",100);
            Column(t,"板间净距 mm","RackGapMm",90);Column(t,"每架墙板数","RackSlots",90);
            logistics.Children.Add(t);logistics.Children.Add(Note("在表格末行添加车型；选中行后按 Delete 删除。"));resourceTabs.Items.Add(Tab(PreliminaryReview?"运输":"运输资源",logistics));
            var lifting=new StackPanel{Margin=new Thickness(14)};
            lifting.Children.Add(Note("允许吊重请填实际工作范围内的最小值，不是设备标称吨位。"));
            Fields(lifting,"吊具重量 / t",nameof(Profile.RiggingTon),"吊装计算系数 / ≥1",nameof(Profile.LiftFactor),"最大工作半径 / m",nameof(Profile.WorkingRadiusM),"所需吊装高度 / m",nameof(Profile.WorkingHeightM));
            var c=Grid(Profile.Cranes,true,240);AddCraneChoices(lifting,c);
            if(!RankedComparison)c.InitializingNewItem+=(s,e)=>{var row=e.NewItem as SlicingCrane;if(row!=null){row.ShiftPrice=2200;row.MobilizationPrice=1000;row.Source="参考估算：台班价参照北京造价协会2025年2月50t汽车吊2200元/台班；进退场1000元为占位假设，若台班已含则改0；非本设备实时报价，性能另行核实";}};
            Column(c,"设备","Name",100);Column(c,"半径 m","RadiusM",70);Column(c,"高度 m","HeightM",70);Column(c,"允许吊重 t","AllowableTon",85);Column(c,"块/台班","PanelsPerShift",75);
            if(RankedComparison)lifting.Children.Add(Note("吊装设备参数用于校核各方案的吊装能力。"));
            else{Column(c,"元/台班","ShiftPrice",85);Column(c,"进退场 元","MobilizationPrice",85);}
            lifting.Children.Add(c);lifting.Children.Add(Note("在表格末行添加设备；选中行后按 Delete 删除。"));resourceTabs.Items.Add(Tab(PreliminaryReview?"吊装":"吊装资源",lifting));
            if(PreliminaryReview)
            {
                tabs.Items.Add(new TabItem{Header="资源估算（选填）",Content=resourceTabs});
                tabs.SelectedIndex=0;return;
            }
            if(RankedComparison)
            {
                tabs.Items.Add(new TabItem{Header="运输与吊装",Content=resourceTabs});
                tabs.SelectedIndex=0;return;
            }
            var schedule=new StackPanel{Margin=new Thickness(14)};
            var useSchedule=new CheckBox{Content="计入工期相关场地费用",IsChecked=Profile.UseScheduleCosts,Margin=new Thickness(0,8,0,8)};
            useSchedule.Checked+=(s,e)=>Profile.UseScheduleCosts=true;useSchedule.Unchecked+=(s,e)=>Profile.UseScheduleCosts=false;schedule.Children.Add(useSchedule);
            schedule.Children.Add(Note("选择情景后，可在每项下拉框中选值或自行输入。"));
            var scheduleInputs=new StackPanel{IsEnabled=Profile.UseScheduleCosts};schedule.Children.Add(scheduleInputs);AddScheduleChoices(scheduleInputs);
            useSchedule.Checked+=(s,e)=>scheduleInputs.IsEnabled=true;useSchedule.Unchecked+=(s,e)=>scheduleInputs.IsEnabled=false;
            Fields(scheduleInputs,"墙板生产能力（块/天）",nameof(Profile.WallPanelsPerProductionDay),"楼板生产能力（块/天）",nameof(Profile.SlabPanelsPerProductionDay),
                "每天安装台班数",nameof(Profile.InstallationShiftsPerDay),"最低现场计费天数",nameof(Profile.SiteMinimumDays),
                "生产场地费用（元/天）",nameof(Profile.FactoryDailyCost),"现场日常费用（元/天）",nameof(Profile.SiteDailyCost),
                "最低生产计费天数",nameof(Profile.FactoryMinimumDays));
            resourceTabs.Items.Add(Tab("工期与场地",schedule));
            var nodes=new StackPanel{Margin=new Thickness(14)};
            nodes.Children.Add(Note("通常可保留默认值。修改后需重新生成候选；应用时与节点布置保持一致。尺寸单位：mm。"));
            string[] names={"L板肢长","竖缝直板宽度","竖缝钢板高度","钢板厚度","螺栓直径","凹槽外扩","凹槽深度","楼板平板单侧宽度","楼板平板高度","退边距","楼板每侧螺栓数（2/4）","楼板连接默认缝宽","复合节点直板宽度","复合节点直板高度","复合节点 L 板宽度","复合节点 L 板肢长","孔深"};
            var sections=new System.Windows.Controls.Primitives.UniformGrid[4];
            string[] titles={"通用尺寸","竖向拼缝","楼板拼缝","墙—楼板复合节点"};
            for(int j=0;j<4;j++){
                sections[j]=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,12,0,4)};
                nodes.Children.Add(new Expander{Header=titles[j],IsExpanded=j==0,Content=sections[j],FontWeight=FontWeights.SemiBold});
            }
            var props=typeof(SlicingNodeDimensions).GetProperties();
            for(int i=0;i<props.Length;i++)
            {
                var prop=props[i];
                int section=i<=2?1:(i==7||i==8||i==10||i==11?2:(i>=12&&i<=15?3:0));
                var line=new StackPanel{Margin=new Thickness(0,0,20,14)};
                var box=new TextBox{Text=Convert.ToString(prop.GetValue(Profile.Nodes),CultureInfo.CurrentCulture)};
                System.Windows.Documents.TextElement.SetFontWeight(line,FontWeights.Normal);
                line.Children.Add(new Label{Content=names[i],Target=box,Padding=new Thickness(0,0,0,6)});
                line.Children.Add(box);sections[section].Children.Add(line);nodeFields.Add(Tuple.Create(prop,box));
            }
            tabs.Items.Add(Tab("节点构造",nodes));
        }
        private sealed class ProjectQuoteLine
        {
            private readonly SlicingProjectCostInputs inputs;
            private readonly SlicingProjectCostTable.Rate rate;
            private readonly Newtonsoft.Json.Linq.JToken measured;
            private readonly System.Reflection.PropertyInfo projectField;
            public ProjectQuoteLine(SlicingProjectCostInputs inputs,SlicingProjectCostTable.Rate rate,Newtonsoft.Json.Linq.JToken measured=null)
            {
                this.inputs=inputs;this.rate=rate;this.measured=measured;
                if(rate.ProjectField!=null&&rate.ProjectField!=nameof(SlicingProjectCostInputs.MoldSteelTon))
                    projectField=typeof(SlicingProjectCostInputs).GetProperty(rate.ProjectField);
            }
            public string Number=>rate.Number;
            public string DisplayNumber=>SlicingProjectCostTable.DisplayNumber(Number);
            public string Label=>rate.Label;
            private bool TripTransport => Number=="6.2"&&inputs.UsesTripTransport;
            public string Unit=>TripTransport?"车次":rate.Unit;
            public bool PriceEditable=>rate.Unit!=null&&!TripTransport;
            public decimal? UnitPrice=>PriceEditable?rate.UnitPrice:(decimal?)null;
            public decimal? ProjectUnitPrice
            {
                get=>TripTransport?null:inputs.UnitPriceOverrides!=null&&inputs.UnitPriceOverrides.TryGetValue(Number,out var price)?price:(decimal?)null;
                set
                {
                    if(!PriceEditable)return;
                    if(inputs.UnitPriceOverrides==null)inputs.UnitPriceOverrides=new Dictionary<string,decimal>();
                    if(value.HasValue)inputs.UnitPriceOverrides[Number]=value.Value;
                    else inputs.UnitPriceOverrides.Remove(Number);
                }
            }
            public string ModelQuantity
            {
                get
                {
                    var quantity=(string)measured?["Unit"]==Unit?(decimal?)measured?["Quantity"]:null;
                    if(quantity.HasValue)return quantity.Value.ToString("0.######");
                    if(TripTransport)return "求解后取装载车次";
                    if(Number=="2.6"||Number=="2.7"||Number=="4.3")return inputs.AccountingAreaM2?.ToString("0.######");
                    if(Number=="2.2"&&inputs.AccountingAreaM2.HasValue&&!inputs.RebarTon.HasValue)return (inputs.AccountingAreaM2.Value*.051m).ToString("0.######")+"（估）";
                    if(Number=="6.2"&&inputs.AccountingAreaM2.HasValue&&!inputs.TransportPricedM3.HasValue)return inputs.AccountingAreaM2.Value.ToString("0.######")+"（估）";
                    if(Number=="3.1a"||Number=="3.1b")
                        return inputs.MoldSteelKgPerM2.HasValue?"求解后按尺寸取量":inputs.MoldSteelTon?.ToString("0.######")??
                            (inputs.AccountingAreaM2 is decimal area?$"{SlicingProjectCostTable.EstimateReferenceMoldSteelTon(area):0.######}（估）":"按计价面积估算");
                    if(measured==null&&(Number=="2.1"||Number=="2.3"||Number=="2.4"||Number=="3.3"))return "求解后取量";
                    return null;
                }
            }
            public decimal? ProjectAmount=>(string)measured?["Unit"]==Unit?(decimal?)measured?["Amount"]:null;
            public string Basis=>TripTransport?"按装载估算车次及运输资源中的车型单价计价":rate.Basis;
            public bool Editable=>projectField!=null&&!TripTransport;
            public decimal? ProjectQuantity
            {
                get=>!Editable?null:(decimal?)projectField.GetValue(inputs);
                set{if(Editable)projectField.SetValue(inputs,value);}
            }
        }

        private StackPanel BuildProjectCostTableSettings()
        {
            var panel=new StackPanel{Margin=new Thickness(14)};
            var input=Profile.ProjectCostTable;
            var byTrip=new CheckBox{Content="构件运输按车型和车次计费",IsChecked=input.UsesTripTransport,Margin=new Thickness(0,4,0,6)};
            panel.Children.Add(byTrip);
            panel.Children.Add(Note("划分方案按材料、模具、人工和构件运输等费用比较。用量取当前模型、项目填报值或有来源的估算量。"));
            var project=new WrapPanel();panel.Children.Add(project);
            CompleteField(project,"计价面积 / m²",input,nameof(input.AccountingAreaM2));
            CompleteField(project,"连接钢板计重密度（t/m³）",input,nameof(input.ConnectionSteelDensityTonM3));
            panel.Children.Add(Note($"同类别同尺寸共用一套模具。默认按每平方米计价面积 {1000*SlicingProjectCostTable.ReferenceMoldSteelTonPerM2:0.00} kg 估算，各方案采用同一用钢量。填写模具展开面积用钢指标后，按各方案的模具展开面积计价。"));
            var moldFields=new WrapPanel();
            CompleteField(moldFields,"按模具展开面积用钢（kg/m²）",input,nameof(input.MoldSteelKgPerM2));
            CompleteField(moldFields,"已核模具用钢总量 / t",input,nameof(input.MoldSteelTon));
            panel.Children.Add(new Expander{Header="实际模具用钢（选填）",Content=moldFields,Margin=new Thickness(0,4,0,8),
                IsExpanded=input.MoldSteelKgPerM2.HasValue||input.MoldSteelTon.HasValue});
            if(!string.IsNullOrWhiteSpace(input.AccountingAreaSource))panel.Children.Add(Note(input.AccountingAreaSource+"，可按项目计价面积修改。"));
            var rows=new List<ProjectQuoteLine>();
            var sections=new Dictionary<string,string>{{"2","材料费"},{"3","模具费"},{"4","人工费"},{"6","综合费用"}};
            var last=auxiliaryReviewSource?["last_project_quote"];
            var measured=(last?["selected"]?["Items"] as Newtonsoft.Json.Linq.JArray??new Newtonsoft.Json.Linq.JArray())
                .ToDictionary(r=>(string)r["Number"],r=>r);
            if(measured.Count>0)panel.Children.Add(Note("项目工程量及合价取上次同一模型的求解结果。修改项目参数后重新生成。"));
            foreach(var rate in SlicingProjectCostTable.Rates)
            {
                string section=rate.Number.Split('.')[0];
                if(sections.TryGetValue(section,out var entry))
                {
                    rows.Add(new ProjectQuoteLine(input,new SlicingProjectCostTable.Rate{Number=section,Label=entry}));
                    sections.Remove(section);
                }
                measured.TryGetValue(rate.Number,out var amount);
                rows.Add(new ProjectQuoteLine(input,rate,amount));
            }
            rows.Add(new ProjectQuoteLine(input,new SlicingProjectCostTable.Rate{Number="6.4",Label="税金",ReferenceContent="3% / 6% / 9% / 13%",Basis="按本次计入的费用分组计算"}));
            rows.Add(new ProjectQuoteLine(input,new SlicingProjectCostTable.Rate{Number="7.1",Label="税前综合单价",Basis="生成方案后按计价面积折算"}));
            rows.Add(new ProjectQuoteLine(input,new SlicingProjectCostTable.Rate{Number="7.2",Label="含税综合单价",Basis="生成方案后按计价面积折算"}));
            var rates=Grid(rows,false,350);
            byTrip.Checked+=(sender,args)=>{input.TransportByTrip=true;rates.Items.Refresh();};
            byTrip.Unchecked+=(sender,args)=>{input.TransportByTrip=false;rates.Items.Refresh();};
            Column(rates,"编号",nameof(ProjectQuoteLine.DisplayNumber),58,true);Column(rates,"科目","Label",133,true);Column(rates,"单位","Unit",68,true);
            Column(rates,"参考单价 / 元","UnitPrice",98,true);Column(rates,"项目单价 / 元（选填）","ProjectUnitPrice",138);
            Column(rates,"本项目用量","ModelQuantity",120,true);
            Column(rates,"项目填报（选填）","ProjectQuantity",135);Column(rates,"税前合价 / 元","ProjectAmount",130,true);
            Column(rates,"取量说明","Basis",0,true);
            rates.BeginningEdit+=(sender,args)=>{
                var binding=(args.Column as DataGridBoundColumn)?.Binding as Binding;
                if(!(args.Row.Item is ProjectQuoteLine line)||
                    (binding?.Path?.Path==nameof(ProjectQuoteLine.ProjectUnitPrice)?!line.PriceEditable:!line.Editable))args.Cancel=true;
            };
            panel.Children.Add(rates);
            return panel;
        }

        private static void AddRemainderLimit(WrapPanel row,PartitionPreference values)
        {
            var box=new ComboBox { Name="wallRemainderLimit", ItemsSource=new[]{1,2,3,4},
                Width=74,SelectedItem=values.WallRemainderLimit, VerticalAlignment=VerticalAlignment.Center,
                ToolTip="按名义宽 300 mm 判定。同一连续墙分段计算时合计，接缝扣减不计入余尺。",
                Margin=new Thickness(0,0,0,12) };
            box.SelectionChanged+=(s,e)=>{if(box.SelectedItem is int n)values.WallRemainderLimit=n;};
            row.Children.Add(new Label { Content="每面连续墙余尺上限 / 块",Target=box,Margin=new Thickness(row.Children.Count==0?0:16,0,0,0) });
            row.Children.Add(box);
        }

        private StackPanel BuildConstructionSettings()
        {
            var panel=new StackPanel{Margin=new Thickness(14)};
            if(RankedComparison)
            {
                if (operation=="weighted_partition")
                {
                    var values=Profile.PartitionTargets??(Profile.PartitionTargets=new PartitionPreference());
                    panel.Children.Add(new TextBlock{Text="三目标权重",FontSize=17,FontWeight=FontWeights.SemiBold});
                    var row=new WrapPanel();
                    CompleteField(row,"成本 / %",values,nameof(values.CostPercent));
                    CompleteField(row,"板型 / %",values,nameof(values.TypePercent));
                    CompleteField(row,"墙板竖缝 / %",values,nameof(values.SeamPercent));
                    foreach(var cell in row.Children.OfType<StackPanel>())
                        foreach(var edit in cell.Children.OfType<TextBox>())edit.MinWidth=150;
                    panel.Children.Add(row);
                    panel.Children.Add(Note("三项合计 100%。允许某一项为 0。"));
                    var count=new ComboBox{ItemsSource=new[]{1,2,3,4},SelectedItem=values.SchemeCount,Width=100,
                        VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,0,12)};
                    count.SelectionChanged+=(s,e)=>{ if(count.SelectedItem is int n)values.SchemeCount=n; };
                    var choices=new WrapPanel();
                    choices.Children.Add(new Label{Content="最多保留方案 / 套",Target=count});
                    choices.Children.Add(count);
                    panel.Children.Add(choices);
                    AddRemainderLimit(choices,values);
                    panel.Children.Add(new TextBlock{Text="构造尺寸",FontSize=17,FontWeight=FontWeights.SemiBold,
                        Margin=new Thickness(0,6,0,6)});
                }
                if (operation=="weight_grid")
                {
                    var controls=new WrapPanel();
                    AddRemainderLimit(controls,Profile.PartitionTargets??(Profile.PartitionTargets=new PartitionPreference()));
                    panel.Children.Add(controls);
                }
                var construction=Profile.RankedConstruction??(Profile.RankedConstruction=new RankedSlicingConstruction());
                CompleteField(panel,"墙板拐角缝 / mm",construction,nameof(construction.PhaseTwoWallCornerGapMm));
                CompleteField(panel,"墙板普通竖缝 / mm",construction,nameof(construction.PhaseTwoWallVerticalGapMm));
                CompleteField(panel,"楼板拼缝 / mm",construction,nameof(construction.PhaseTwoSlabGapMm));
                CompleteField(panel,"墙板—楼板安装预留 / mm",construction,nameof(construction.WallSlabInstallationGapMm));
                CompleteField(panel,"楼板宽向与墙相邻外边安装缝 / mm",construction,nameof(construction.PhaseTwoSlabWidthEndGapMm));
                CompleteField(panel,"同一源楼板的最大名义板宽 ÷ 最小名义板宽上限（选填）",construction,nameof(construction.SlabMaxWidthRatio));
                panel.Children.Add(Note("每块源楼板最多允许 1 块非模数余尺板，其余板的名义宽度须为 300 mm 的整数倍。"));
            }
            else
            {
                Fields(panel,"墙板竖向接缝 gv / mm",nameof(Profile.PhaseTwoWallVerticalGapMm),
                    "楼板拼缝 gs / mm",nameof(Profile.PhaseTwoSlabGapMm),
                    "墙板—楼板安装预留 gws / mm",nameof(Profile.WallSlabInstallationGapMm));
                panel.Children.Add(Note(PreliminaryReview?"墙板—楼板净搭接按 40–100 mm 校核。安装预留用于计算净搭接宽度。":
                    "按项目已有构造填写。安装预留 gws 用于计算净搭接宽度，与楼板拼缝 gs 分别填写。"));
            }
            panel.Children.Add(Note("上下层墙板水平缝由模型中的墙顶和墙底标高读取。"));
            return panel;
        }
        private bool Commit()
        {
            try
            {
                foreach(var grid in grids) { if(!grid.CommitEdit(DataGridEditingUnit.Cell,true)||!grid.CommitEdit(DataGridEditingUnit.Row,true))throw new InvalidOperationException("请修正表格中的无效数值。"); }
                // Preserve intermediate edits such as "2."; explicitly flush even fields on hidden tabs.
                foreach(var box in profileFields)box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                foreach(var box in choiceFields)box.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
                if(profileFields.Any(Validation.GetHasError)||choiceFields.Any(Validation.GetHasError))throw new InvalidOperationException("请输入有效数值，空白可保留为待填写。");
                if(HasError((DependencyObject)Content))throw new InvalidOperationException("请输入有效数值，空白可保留为待填写。");
                foreach(var row in nodeFields)row.Item1.SetValue(Profile.Nodes,Convert.ChangeType(row.Item2.Text,row.Item1.PropertyType,CultureInfo.CurrentCulture));
                if(!geometryStage&&!PreliminaryReview)
                {
                    Profile.Nodes.Validate();
                    if(Profile.Quotes.Any(q=>q.Price<0))throw new InvalidOperationException("报价不能为负。");
                }
                else if(geometryStage&&!GeometryOnly&&!RankedComparison)Profile.Complete?.ValidateEnteredValues();
                if(operation=="weighted_partition")Profile.EffectiveTargets.Validate();
                if(operation=="weight_grid")Profile.EffectiveTargets.ValidateRemainderLimit();
                if(RankedComparison&&new[]{Profile.RankedConstruction.PhaseTwoWallCornerGapMm,Profile.RankedConstruction.PhaseTwoWallVerticalGapMm,
                    Profile.RankedConstruction.PhaseTwoSlabGapMm,Profile.RankedConstruction.WallSlabInstallationGapMm,
                    Profile.RankedConstruction.PhaseTwoSlabWidthEndGapMm}.Any(value=>value<0))
                    throw new InvalidOperationException("项目接缝及安装预留不能为负。");
                if(RankedComparison&&Profile.RankedConstruction.SlabMaxWidthRatio<1)
                    throw new InvalidOperationException("楼板名义板宽比上限须不小于 1。");
                if(!RankedComparison&&Profile.WallSlabInstallationGapMm<0)throw new InvalidOperationException("墙板—楼板水平安装预留缝不能为负。");
                if(RankedComparison&&Profile.ProjectCostTable.AccountingAreaM2!=initialCostArea)
                    Profile.ProjectCostTable.AccountingAreaSource="项目录入";
                if(RankedComparison)
                {
                    var invalidRates=SlicingProjectCostTable.Missing(Profile.ProjectCostTable)
                        .Where(issue=>issue.StartsWith("项目报价单价无效",StringComparison.Ordinal)).ToList();
                    if(invalidRates.Count>0)throw new InvalidOperationException(string.Join("、",invalidRates));
                }
                if(!RankedComparison&&(Profile.PhaseTwoWallVerticalGapMm<0||Profile.PhaseTwoSlabGapMm<0))
                    throw new InvalidOperationException("接缝宽度不能为负。");
                var weights=new[]{Profile.PhaseTwoCostWeight,Profile.PhaseTwoTypeWeight,Profile.PhaseTwoSeamWeight};
                if(!geometryStage&&!PreliminaryReview&&weights.Any(w=>w.HasValue)&&(!weights.All(w=>w.HasValue)||weights.Any(w=>w<0)||weights.Sum(w=>w.GetValueOrDefault())!=1m))
                    throw new InvalidOperationException("请完整填写三个非负权重，且合计为1。");
                Profile.Schema=Profile.UseScheduleCosts||Profile.Quotes.Any(q=>q.UseBreakdown)?"easybim-difference-cost-v2":"easybim-difference-cost-v1";
                feedback.Text="";
                return true;
            }
            catch(Exception e){feedback.Text=e is FormatException?"请输入有效数值，或从下拉列表选择。":e.Message;return false;}
        }
        private static bool HasError(DependencyObject obj)
        { if(Validation.GetHasError(obj))return true;for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)if(HasError(VisualTreeHelper.GetChild(obj,i)))return true;return false; }
        private void Export()
        {
            if(!Commit())return;var dialog=new SaveFileDialog{Filter="项目成本参数 (*.json)|*.json",FileName="项目成本参数.json"};
            if(dialog.ShowDialog(this)==true)try{System.IO.File.WriteAllText(dialog.FileName,JsonConvert.SerializeObject(Profile,Formatting.Indented),System.Text.Encoding.UTF8);}catch(Exception e){feedback.Text=e.Message;}
        }
        private void Import()
        {
            var dialog=new OpenFileDialog{Filter="项目成本参数 (*.json)|*.json"};if(dialog.ShowDialog(this)!=true)return;
            try
            {
                var p=JsonConvert.DeserializeObject<SlicingCostProfile>(System.IO.File.ReadAllText(dialog.FileName),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
                if(p==null||(p.Schema!="easybim-difference-cost-v1"&&p.Schema!="easybim-difference-cost-v2")||p.Quotes==null||p.Nodes==null||p.Trucks==null||p.Cranes==null)throw new InvalidOperationException("参数文件格式不正确。");
                p.Nodes.Validate();if(p.Quotes.Any(q=>q==null||string.IsNullOrWhiteSpace(q.Key)||q.Price<0)||p.Quotes.GroupBy(q=>q.Key).Any(g=>g.Count()>1))throw new InvalidOperationException("报价项目缺失、重复或无效。");
                p=PrepareImport(Profile,p);
                var next=new SlicingCostSettingsWindow(p,geometryStage,auxiliaryReviewSource,operation){Owner=this};WorkflowWindows.ShowEditor(this,next,()=>{Profile=next.Profile;WorkflowWindows.Accept(this);});
            }catch(Exception e){feedback.Text=e.Message;}
        }
        private static SlicingCostProfile PrepareImport(SlicingCostProfile current,SlicingCostProfile imported)
        {
            // Work on an isolated copy: cancelling the preview must not change the current project.
            var result=JsonConvert.DeserializeObject<SlicingCostProfile>(JsonConvert.SerializeObject(imported),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
            var definitions=new SlicingCostProfile();
            foreach(var q in current.Quotes.Where(q=>q.Key.StartsWith("assembly:",StringComparison.Ordinal)))
                definitions.Add(q.Key,q.Name,q.Unit,q.Coverage);
            foreach(var q in result.Quotes)
            {
                var target=definitions.Quotes.FirstOrDefault(x=>x.Key==q.Key);
                if(target==null&&q.Key.StartsWith("assembly:",StringComparison.Ordinal))
                    target=definitions.Add(q.Key,q.Name,q.Unit,q.Coverage);
                if(target!=null){target.Price=q.Price;target.Source=q.Source;target.UseBreakdown=q.UseBreakdown;target.Components=q.Components;}
            }
            // Absent prices remain blank instead of inheriting another project's quotation.
            result.Quotes=definitions.Quotes;
            return result;
        }
        private Window CreateBreakdownWindow(SlicingQuote quote)
        {
            var draft=JsonConvert.DeserializeObject<SlicingQuote>(JsonConvert.SerializeObject(quote),new JsonSerializerSettings{ObjectCreationHandling=ObjectCreationHandling.Replace});
            var rows=new System.Collections.ObjectModel.ObservableCollection<SlicingCostComponent>(draft.Components??new List<SlicingCostComponent>());
            var window=new Window{Title=quote.Name+"单价组成",Width=1180,Height=720,MinWidth=880,MinHeight=560,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            WorkflowUi.Apply(window);if(IsVisible)window.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16),Background=window.Background};window.Content=root;
            var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(new TextBlock{Text=quote.Name+"（按"+quote.Unit+"计价）",FontSize=22,FontWeight=FontWeights.SemiBold});
            var enabled=new CheckBox{Content="使用明细计算（替代原综合单价）",IsChecked=draft.UseBreakdown,Margin=new Thickness(0,12,0,8)};top.Children.Add(enabled);
            top.Children.Add(Note("计价数量取候选的块数、类型数、拼缝长度或节点套数。消耗量是每计价单位所需的材料数量或人工小时。面积计量按每平方米填写消耗量。"));
            top.Children.Add(Help("分摊、残值与计价边界","每行费用 = 候选计量数量 × 消耗量 × 单价 × (1+损耗率) ÷ 分摊份数。分摊份数默认1；人工及一次性费用通常保持1。按类型计价的模具应填本项目分摊份额的依据，不能直接将构件使用次数填作类型费的分母。模具套数填写在消耗量，购置、加工、维保和残值分别列行。残值只能在模具类型费用中抵减。\n墙板毛面积为单面外轮廓面积，楼板毛面积为平面外轮廓面积，均未扣洞口；仅供工序工作量使用。净材料量和配筋量不能由毛面积直接推断。\n"+quote.Coverage+"。填写综合包价的项目不要再拆出其已包含的人工或材料重复计费。"));
            var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var status=Note("");bottom.Children.Add(status);var actions=new WrapPanel();bottom.Children.Add(actions);
            var grid=new DataGrid{ItemsSource=rows,AutoGenerateColumns=false,CanUserAddRows=true,CanUserDeleteRows=true,RowHeaderWidth=0,Margin=new Thickness(0,10,0,10),Background=Brushes.White};root.Children.Add(grid);
            Column(grid,"组成项目","Name",145);Column(grid,"单位","Unit",60);
            grid.Columns.Add(new DataGridComboBoxColumn{Header="计量依据",ItemsSource=SlicingCostBreakdown.Drivers,SelectedItemBinding=new Binding("Driver"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=120});
            Column(grid,"单位消耗量","Consumption",95);Column(grid,"单价 / 元","UnitPrice",95);Column(grid,"损耗 %","LossPercent",75);Column(grid,"分摊份数","Allocation",85);
            grid.Columns.Add(new DataGridCheckBoxColumn{Header="残值抵减",Binding=new Binding("Credit"),Width=80});
            Action update=()=>{
                draft.UseBreakdown=enabled.IsChecked==true;draft.Components=rows.ToList();
                if(!draft.UseBreakdown){status.Text="使用原综合报价："+(quote.Price?.ToString("0.####")??"待填写")+" 元/"+quote.Unit+"。明细保留但不参与计算。";return;}
                var error=SlicingCostBreakdown.Validate(draft);if(error!=null){status.Text="待完善："+error;return;}
                if(rows.Any(r=>r.Driver!="计价数量")){status.Text="已配置面积计量，将在各候选中按实际毛面积计算；综合单价不再叠加。";return;}
                var item=SlicingCostBreakdown.Build(draft,new SlicingMeasuredQuantity{Key=quote.Key,Quantity=1,Basis="每计价单位"},new SlicingQuantitySnapshot());
                status.Text=item.CalculationIssue??("明细合计："+item.Amount?.ToString("0.####")+" 元/"+quote.Unit+"，不叠加原综合报价。");
            };
            Func<bool> commit=()=>{if(!grid.CommitEdit(DataGridEditingUnit.Cell,true)||!grid.CommitEdit(DataGridEditingUnit.Row,true)||HasError(grid)){status.Text="请修正明细中的无效数值。";return false;}update();return true;};
            Button(actions,"添加常用组成",()=>{
                if(!commit())return;
                if(rows.Count>0){status.Text="已有组成未改动；可在末行继续添加，或选中行按 Delete 删除。";return;}
                var names=quote.Key.EndsWith("-type",StringComparison.Ordinal)?new[]{"模具购置","模具加工与换型","使用维保","残值回收"}:
                    quote.Key.EndsWith("-work",StringComparison.Ordinal)?new[]{"生产基本作业人工","基本安装人工"}:new[]{"材料及加工","安装人工"};
                foreach(var name in names)rows.Add(new SlicingCostComponent{Name=name,Unit=name.Contains("人工")?"工时":"项",Credit=name=="残值回收"});
                enabled.IsChecked=true;update();
            });
            Button(actions,"计算 / 检查",()=>commit());
            Button(actions,"取消",()=>window.Close());
            Button(actions,"保存组成",()=>{
                if(!commit())return;
                // Allow a deliberately incomplete draft; evaluation will list the missing inputs and forbid ranking.
                quote.UseBreakdown=draft.UseBreakdown;quote.Components=rows.ToList();WorkflowWindows.Accept(window);
            },true);
            enabled.Click+=(s,e)=>update();update();return window;
        }
        private void Fields(Panel panel,params string[] entries)
        {
            var fields=new System.Windows.Controls.Primitives.UniformGrid{Columns=2,Margin=new Thickness(0,8,0,0)};
            for(int i=0;i<entries.Length;i+=2){
                var cell=new StackPanel{Margin=new Thickness(0,0,20,12)};
                var box=new TextBox();box.SetBinding(TextBox.TextProperty,new Binding(entries[i+1]){Source=Profile,UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,Converter=CostConverter,ConverterCulture=CultureInfo.CurrentCulture,ValidatesOnExceptions=true});if(Choices(entries[i+1])==null)profileFields.Add(box);
                cell.Children.Add(new Label{Content=entries[i],Target=box,Padding=new Thickness(0,0,0,6)});cell.Children.Add(Choices(entries[i+1])!=null?(UIElement)ChoiceField(entries[i+1]):box);fields.Children.Add(cell);
            }
            panel.Children.Add(fields);
        }
        private void Field(Panel panel,string label,string path)
        {
            var line=new DockPanel{Margin=new Thickness(0,5,0,5)};line.Children.Add(new TextBlock{Text=label,Width=250,VerticalAlignment=VerticalAlignment.Center});
            var box=new TextBox{Width=260,Padding=new Thickness(7),HorizontalAlignment=HorizontalAlignment.Left};box.SetBinding(TextBox.TextProperty,new Binding(path){Source=Profile,UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,Converter=CostConverter,ConverterCulture=CultureInfo.CurrentCulture,ValidatesOnExceptions=true});if(Choices(path)==null)profileFields.Add(box);line.Children.Add(Choices(path)!=null?(UIElement)ChoiceField(path):box);panel.Children.Add(line);
        }
        private DataGrid Grid(object rows,bool editableRows,double height)
        { var g=new DataGrid{ItemsSource=(System.Collections.IEnumerable)rows,AutoGenerateColumns=false,CanUserAddRows=editableRows,CanUserDeleteRows=editableRows,RowHeaderWidth=0,Margin=new Thickness(0,12,0,8),Background=Brushes.White};ScrollViewer.SetVerticalScrollBarVisibility(g,ScrollBarVisibility.Disabled);grids.Add(g);return g; }
        private static void Column(DataGrid grid,string title,string path,double width,bool readOnly=false)
        {
            var style=new Style(typeof(TextBlock));style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(4,5,4,5)));
            if(path=="Source")
            {
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.NoWrap));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(path)));
            }
            grid.Columns.Add(new DataGridTextColumn{Header=title,MinWidth=width==0?150:width,Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),IsReadOnly=readOnly,ElementStyle=style,Binding=new Binding(path){UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,Converter=CostConverter,ConverterCulture=CultureInfo.CurrentCulture,ValidatesOnExceptions=true}});
        }
        private static TabItem Tab(string label,UIElement content){return new TabItem{Header=label,Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};}
        private static TextBlock Note(string text){return new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Foreground=Muted,LineHeight=22,Margin=new Thickness(0,8,0,8)};}
        private static readonly Brush Surface=new SolidColorBrush(Color.FromRgb(241,245,249));
        private static readonly Brush Ink=new SolidColorBrush(Color.FromRgb(15,23,42));
        private static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(71,85,105));
        private static Expander Help(string title,string text){return new Expander{Header=title,Content=Note(text)};}
        private static void Button(Panel panel,string label,Action action,bool primary=false){var button=new Button{Content=label,Padding=new Thickness(16,8,16,8),Margin=new Thickness(0,8,10,0)};if(primary)button.SetResourceReference(StyleProperty,"EconomicsPrimary");button.Click+=(s,e)=>action();panel.Children.Add(button);}
    }
}
