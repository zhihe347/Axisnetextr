using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Axisnetextr
{
    public sealed partial class SlicingCostSettingsWindow
    {
        private static readonly Dictionary<string,string> CompleteCategories=new Dictionary<string,string>{{"wall","墙板"},{"slab","楼板"}};
        private static readonly Dictionary<string,string> CostCategories=new Dictionary<string,string>{{"material","材料"},{"mold","模具"},{"connection","连接"},{"transport","运输"},{"lifting","吊装"}};
        private void SelectColumn(DataGrid grid,string title,string property,IDictionary<string,string> choices,double width=150)
        {
            grid.Columns.Add(new DataGridComboBoxColumn{Header=title,ItemsSource=choices,DisplayMemberPath="Value",SelectedValuePath="Key",
                SelectedValueBinding=new Binding(property){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=width});
        }
        private void CompleteField(Panel panel,string title,object target,string property)
        {
            var line=new StackPanel{Margin=new Thickness(0,0,16,12)};var box=new TextBox{MinWidth=220};
            box.SetBinding(TextBox.TextProperty,new Binding(property){Source=target,UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,
                Converter=CostConverter,ConverterCulture=CultureInfo.CurrentCulture,ValidatesOnExceptions=true});profileFields.Add(box);
            line.Children.Add(new Label{Content=title,Target=box});line.Children.Add(box);panel.Children.Add(line);
        }
        private void AddCompleteTabs(TabControl sections)
        {
            if(Profile.Complete==null)Profile.Complete=new CompleteProjectConditions();var c=Profile.Complete;
            var tabs=new TabControl{Margin=new Thickness(12)};
            sections.Items.Add(new TabItem{Header="工程条件与成本",Content=tabs});
            var auxiliary=new StackPanel{Margin=new Thickness(14)};
            auxiliary.Children.Add(Note("对当前模型其他方向的接触逐边确认：选择辅助支承或仅几何接触，并填写工程依据。留空或缺少依据保持待核；模型或接触几何变更后需重新确认。"));
            var edgeReviews=Grid(auxiliaryReviewRows,false,300);Column(edgeReviews,"楼板源编号","SlabId",260,true);Column(edgeReviews,"边缘名称","EdgeName",120,true);Column(edgeReviews,"边缘坐标 mm","Coordinates",200,true);Column(edgeReviews,"接触墙源编号","WallIds",240,true);
            SelectColumn(edgeReviews,"工程确认","Decision",new Dictionary<string,string>{{"","未确认"},{"auxiliary","辅助支承"},{"contact_only","仅几何接触"}});
            Column(edgeReviews,"确认依据","Basis",360);auxiliary.Children.Add(edgeReviews);
            var production=ProductionTableSettings(c,false);
            var material=new StackPanel{Margin=new Thickness(0,8,0,0)};
            production.Children.Add(new Expander{Header="材料、重心与随板附件",Content=material,Margin=new Thickness(0,12,0,0)});
            material.Children.Add(Note("本组用于运输与吊装的质量及重心计算，请使用项目材料和工艺依据。"));
            CompleteField(material,"钢筋混凝土综合密度 t/m³",Profile,nameof(Profile.DensityTonM3));
            CompleteField(material,"综合密度依据",c,nameof(c.DensitySource));
            material.Children.Add(new TextBlock{Text="物理重心的质量分布模型（可沿用已有物理重心）"});
            var distribution=new ComboBox{ItemsSource=new Dictionary<string,string>{{"","未指定，优先读取已有物理重心"},{"uniform_net_volume","明确采用净实体内均匀综合密度，附件按实际位置"}},DisplayMemberPath="Value",SelectedValuePath="Key",MinWidth=420,HorizontalAlignment=HorizontalAlignment.Left};
            distribution.SetBinding(ComboBox.SelectedValueProperty,new Binding(nameof(c.MassDistributionModel)){Source=c,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});material.Children.Add(distribution);
            CompleteField(material,"质量分布模型的设计/计算依据",c,nameof(c.MassDistributionSource));
            var attach=new ComboBox{ItemsSource=new Dictionary<string,string>{{"site_installed","连接件在现场安装"},{"factory_attached","连接件随构件出厂"}},DisplayMemberPath="Value",SelectedValuePath="Key",Width=300,HorizontalAlignment=HorizontalAlignment.Left};
            attach.SetBinding(ComboBox.SelectedValueProperty,new Binding(nameof(c.ConnectionAttachmentStage)){Source=c,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
            material.Children.Add(new TextBlock{Text="连接件安装阶段（用于附件重量口径）"});material.Children.Add(attach);
            CompleteField(material,"安装阶段依据",c,nameof(c.AttachmentStageSource));
            CompleteField(material,"连接钢材密度 t/m³（需要计算随板附件重量时填写）",c,nameof(c.SteelDensityTonM3));
            CompleteField(material,"连接钢材密度依据",c,nameof(c.SteelDensitySource));
            tabs.Items.Add(Tab("生产",production));
            AddCompleteTransportTab(tabs);
            AddCompleteLiftingTab(tabs);
            tabs.Items.Add(Tab("辅助搭接",auxiliary));
            var economics=new StackPanel{Margin=new Thickness(14)};
            economics.Children.Add(Note("完整流程使用实际净量与有来源的人民币报价。计价声明决定本类费用如何计入；“已含其他项目”和“确认不计费”不会再叠加本类明细。未声明、缺少来源或缺少实际数量时保留待核。"));
            var coverage=Grid(c.CostCoverage,false,210);SelectColumn(coverage,"成本类别","Category",CostCategories);
            SelectColumn(coverage,"计价声明","Disposition",new Dictionary<string,string>{{"priced","按下方明细报价"},{"included_in_other_item","已包含在其他成本类别"},{"explicitly_zero","有依据确认不计费"},{"resource_tariffs","运输/吊装按实际资源报价"}});
            SelectColumn(coverage,"包含在哪类费用","IncludedIn",CostCategories);Column(coverage,"计价范围/确认依据","Source",300);economics.Children.Add(coverage);
            var quotes=Grid(c.CostItems,true,280);SelectColumn(quotes,"成本类别","Category",CostCategories);
            SelectColumn(quotes,"计费数量","QuantityKey",new Dictionary<string,string>{{"concrete_volume_m3","混凝土净体积 m³"},{"steel_connection_volume_m3","连接钢板净体积 m³"},{"panel_count","构件数量 块"},{"type_count","连接后构件类型 种"},{"connection_count","完整连接组件 套"},{"truck_trip_count","实际运输车次 车次"},{"special_transport_trip_count","实际特殊运输车次"},{"crane_shift_count","实际起重台班 台班"},{"crane_mobilization_count","实际起重设备进退场次数"},{"seam_length_m","实际接缝长度 m"}});
            Column(quotes,"综合单价 元/单位","UnitPrice",140);Column(quotes,"报价包含范围","Coverage",240);Column(quotes,"报价依据/版本","Source",240);economics.Children.Add(quotes);
            economics.Children.Add(Note("在明细表末行添加报价，类别和计费数量从下拉列表选择；构件数量、净量与连接数量由模型和求解结果自动提供。"));
            economics.Children.Add(Note("运输或吊装选择“按实际资源报价”时，本类直接计入资源方案的实际费用，不再叠加下方同类明细。统一按车次或台班计费时，资源选择使用该统一报价，避免优化与最终计价口径不同。"));
            foreach(var pair in new[]{Tuple.Create("生产工作量 aNp+bNt+cV",c.Production),Tuple.Create("安装工作量 aNp+bNn+cLj",c.Installation)})
            {
                economics.Children.Add(new TextBlock{Text=pair.Item1,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,8)});
                var fields=new WrapPanel();economics.Children.Add(fields);
                CompleteField(fields,"系数 a",pair.Item2,nameof(pair.Item2.A));CompleteField(fields,"系数 b",pair.Item2,nameof(pair.Item2.B));CompleteField(fields,"系数 c",pair.Item2,nameof(pair.Item2.C));
                CompleteField(fields,"标定价格 元/工作量单位",pair.Item2,nameof(pair.Item2.RmbPerWorkUnit));CompleteField(fields,"系数与标定依据",pair.Item2,nameof(pair.Item2.Source));
            }
            economics.Children.Add(Note("没有人民币标定时只输出工作量，不把工作量当金额。场地费用仍作为扩展项。"));
            tabs.Items.Add(Tab("成本",economics));
            sections.Items.Add(Tab("目标与停止",CompleteObjectives(c)));
        }

        private StackPanel ProductionTableSettings(CompleteProjectConditions conditions,bool preliminary)
        {
            var panel=new StackPanel{Margin=new Thickness(14)};
            panel.Children.Add(Note(preliminary?"按墙板、楼板各自的模台尺寸和四周预留检查单块适配。没有模台数据时可留空，初核结果显示待核。":
                "模台尺寸由项目输入。生产净距已包含边模占位，不再重复外扩；批次数量由实际构件自动生成，墙板和楼板分台。空白保留为待填写。"));
            var tables=Grid(conditions.ProductionTables,true,310);Column(tables,"模台名称","Name",130);
            SelectColumn(tables,"构件类别","Category",CompleteCategories,100);
            foreach(var pair in new[]{new[]{"长度 mm","LengthMm"},new[]{"宽度 mm","WidthMm"},new[]{"左预留 mm","LeftMm"},new[]{"右预留 mm","RightMm"},new[]{"前预留 mm","FrontMm"},new[]{"后预留 mm","BackMm"}})Column(tables,pair[0],pair[1],82);
            if(!preliminary)
            {
                Column(tables,"构件净距 mm","SpacingMm",105);
                Column(tables,"工厂参数来源","Source",0);
            }
            panel.Children.Add(tables);
            return panel;
        }

        private StackPanel CompleteObjectives(CompleteProjectConditions c)
        {
            var objectives=new StackPanel{Margin=new Thickness(14)};
            if(operation=="references")objectives.Children.Add(Note("单目标参考分别比较成本、类型系数和接缝长度。本次只可选设求解停止条件。"));
            if(operation==null||operation=="weighted"||operation=="sensitivity")
            {
                objectives.Children.Add(Note("三目标加权和权重比较共用一套归一化范围。可先运行单目标参考，再依据参考结果确定范围。"));
                var ranges=new WrapPanel();objectives.Children.Add(ranges);
                CompleteField(ranges,"成本归一化下界 元",c,nameof(c.CostMinRmb));CompleteField(ranges,"成本归一化上界 元",c,nameof(c.CostMaxRmb));
                CompleteField(ranges,"类型系数 Nt/Np 下界",c,nameof(c.TypeRatioMin));CompleteField(ranges,"类型系数 Nt/Np 上界",c,nameof(c.TypeRatioMax));
                CompleteField(ranges,"接缝长度下界 mm",c,nameof(c.SeamMinMm));CompleteField(ranges,"接缝长度上界 mm",c,nameof(c.SeamMaxMm));
                CompleteField(objectives,"归一化范围来源",c,nameof(c.NormalizationSource));
            }
            if(operation==null||operation=="weighted")
            {
                objectives.Children.Add(Note("三目标加权使用下方这组权重，三个值均非负且合计为 1。"));
                Fields(objectives,"成本权重",nameof(Profile.PhaseTwoCostWeight),"类型系数权重",nameof(Profile.PhaseTwoTypeWeight),
                    "接缝长度权重",nameof(Profile.PhaseTwoSeamWeight));
            }
            if(operation==null||operation=="sensitivity")
            {
                objectives.Children.Add(Note("权重比较可填写多组权重，每组非负且合计为 1。"));
                var scenarios=Grid(c.WeightScenarios,true,220);Column(scenarios,"方案名称","Name",160);
                Column(scenarios,"成本权重","CostWeight",120);Column(scenarios,"类型系数权重","TypeWeight",130);Column(scenarios,"接缝权重","SeamWeight",120);Column(scenarios,"比较依据/说明","Source",280);
                objectives.Children.Add(scenarios);
            }
            if(operation==null||operation=="pareto")
            {
                objectives.Children.Add(Note("阈值比较逐行填写允许的类型系数上限和接缝长度上限。"));
                var epsilon=Grid(c.EpsilonPairs,true,220);Column(epsilon,"类型系数上限 Nt/Np","TypeRatioLimit",200);Column(epsilon,"接缝长度上限 mm","SeamLimitMm",200);Column(epsilon,"阈值依据/说明","Source",300);objectives.Children.Add(epsilon);
            }
            var stop=new StackPanel{Margin=new Thickness(0,8,0,0)};
            stop.Children.Add(Note("留空时由求解器继续搜索。时间和反馈轮次由整次计算共用，连接时限用于每次连接校核。相对证明间隙 0.05 表示 5%。"));
            var limits=new WrapPanel();stop.Children.Add(limits);
            CompleteField(limits,"整次求解时限 秒",c,nameof(c.TotalSolveTimeLimitSeconds));CompleteField(limits,"整次反馈轮次上限",c,nameof(c.MaxFeedbackIterations));
            CompleteField(limits,"单次连接子问题时限 秒",c,nameof(c.ConnectionTimeLimitSeconds));CompleteField(limits,"目标证明相对间隙（0～1）",c,nameof(c.RelativeGapTarget));
            objectives.Children.Add(new Expander{Header="停止条件（可选）",Content=stop,IsExpanded=operation=="references",Margin=new Thickness(0,12,0,0)});
            return objectives;
        }
        private void AddCompleteLiftingTab(TabControl tabs)
        {
            var c=Profile.Complete;var panel=new StackPanel{Margin=new Thickness(14)};
            panel.Children.Add(Note("完整流程使用实际起重机位置、工况性能表、台班时间及报价。下方数据独立保存；原入口中的单一允许吊重不能替代完整性能表。空白保持待核，不使用预设设备或吊点。"));
            panel.Children.Add(Note("复核框的实心/横杠表示未填写，空框表示未确认，勾选表示已确认；勾选项仍需对应的复核依据。"));
            var cranes=Grid(c.CraneResources,true,240);Column(cranes,"设备名称","Name",160);Column(cranes,"回转中心X mm","CenterXmm",130);Column(cranes,"回转中心Y mm","CenterYmm",130);
            Column(cranes,"位置与性能表依据","Source",260);Column(cranes,"台班有效分钟","AvailableShiftMinutes",140);Column(cranes,"时间依据","ShiftTimeSource",220);
            Column(cranes,"元/台班","ShiftPriceRmb",110);Column(cranes,"进退场费用 元","MobilizationPriceRmb",140);Column(cranes,"报价依据","PricingSource",220);
            cranes.Columns.Add(new DataGridCheckBoxColumn{Header="报价含工况切换",IsThreeState=true,Binding=new Binding("ConfigurationChangesCovered"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=150});
            Column(cranes,"切换覆盖依据","ConfigurationChangesSource",220);Column(cranes,"互斥设备选项组（可空）","ExclusiveEquipmentGroup",200);panel.Children.Add(cranes);
            var chartLabel=new TextBlock{Text="选择一台设备后编辑其工况性能表",Margin=new Thickness(0,12,0,8),FontWeight=FontWeights.SemiBold};panel.Children.Add(chartLabel);
            var chart=Grid(new List<CompleteCraneChartCell>(),true,220);Column(chart,"工况标识","Configuration",160);Column(chart,"幅度下界 m","RadiusMinM",130);Column(chart,"幅度上界 m","RadiusMaxM",130);
            Column(chart,"额定起重量 t","RatedTon",150);Column(chart,"可用吊高 m","HeightM",130);Column(chart,"臂长 m","BoomLengthM",130);panel.Children.Add(chart);
            cranes.SelectionChanged+=(s,e)=>{
                if(!chart.CommitEdit(DataGridEditingUnit.Cell,true)||!chart.CommitEdit(DataGridEditingUnit.Row,true)||HasError(chart)){feedback.Text="请先修正当前设备性能表的输入，再切换设备。";return;}
                var selected=cranes.SelectedItem as CompleteCraneResource;
                chart.ItemsSource=selected==null?new List<CompleteCraneChartCell>():selected.Chart;chartLabel.Text=selected==null?"选择设备后编辑性能表":"性能表："+selected.Name;
            };
            panel.Children.Add(Note("吊装参数按明确适用范围绑定生成后的构件，不填写候选编号。源构件ID集合为空表示适用于本类全部源；非空时必须与合并墙的完整源集合一致。尺寸和重量上限及依据均须填写；超出或范围重叠时不自动选用。"));
            var profiles=Grid(c.LiftingProfiles,true,240);Column(profiles,"参数名称","Name",160);SelectColumn(profiles,"构件类别","Category",CompleteCategories);Column(profiles,"源构件ID集合（逗号分隔，可空）","SourceIds",280);
            Column(profiles,"实际分格宽上限 mm","MaxStripWidthMm",170);Column(profiles,"墙高/跨长上限 mm","MaxSpanMm",170);Column(profiles,"厚度上限 mm","MaxThicknessMm",130);Column(profiles,"重量上限 t","MaxMassTon",130);Column(profiles,"适用范围设计/工艺依据","Source",280);panel.Children.Add(profiles);
            var taskLabel=new TextBlock{Text="选择一组参数后编辑吊装条件",Margin=new Thickness(0,12,0,8),FontWeight=FontWeights.SemiBold};panel.Children.Add(taskLabel);
            var task=Grid(new List<CompleteLiftingProfile>(),false,190);
            foreach(var pair in new[]{new[]{"设备工况","Configuration"},new[]{"要求吊高 m","RequiredHeightM"},new[]{"吊具 t","RiggingTon"},new[]{"吊索 t","SlingTon"},new[]{"平衡梁 t","BeamTon"},new[]{"荷载系数","LoadFactor"},new[]{"荷载系数依据","LoadFactorSource"},new[]{"单件作业分钟","DurationMinutes"},new[]{"作业时长依据","DurationSource"},new[]{"吊点动力系数","PointDynamicFactor"},new[]{"吊点系数依据","PointDynamicFactorSource"},new[]{"实际吊索几何依据","RiggingGeometrySource"}})Column(task,pair[0],pair[1],170);
            task.Columns.Add(new DataGridCheckBoxColumn{Header="范围内安装可达已复核",IsThreeState=true,Binding=new Binding("PlacementReachabilityVerified"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=180});Column(task,"安装可达复核依据","PlacementReachabilitySource",260);panel.Children.Add(task);
            panel.Children.Add(Note("缺少模型吊点时，可按本参数组有依据的规则生成候选，候选仍须工程校核。点数由下方实际规则行决定，程序不预设数量或间距。无规则依据时留空。墙板U沿所选墙宽、V向上、W沿正法向；楼板U沿实际跨向、V沿横向、W向上，起点取程序读取的原生运输材料坐标。"));
            var candidateSettings=Grid(new CompleteLiftingProfile[0],false,160);
            SelectColumn(candidateSettings,"候选坐标口径","CandidateCoordinateModel",new Dictionary<string,string>{{"fraction","所选实体实际尺寸比例"},{"millimeters","设计给定的毫米坐标"}});Column(candidateSettings,"候选布置规则依据","CandidateRuleSource",420);panel.Children.Add(candidateSettings);
            var candidatePoints=Grid(new List<CompleteLiftingCandidateRule>(),true,200);Column(candidatePoints,"规则点名称","Name",190);Column(candidatePoints,"U","U",150);Column(candidatePoints,"V","V",150);Column(candidatePoints,"W","W",150);panel.Children.Add(candidatePoints);
            profiles.SelectionChanged+=(s,e)=>{
                if(!task.CommitEdit(DataGridEditingUnit.Cell,true)||!task.CommitEdit(DataGridEditingUnit.Row,true)||HasError(task)){feedback.Text="请先修正当前吊装条件，再切换参数组。";return;}
                if(!candidateSettings.CommitEdit(DataGridEditingUnit.Cell,true)||!candidateSettings.CommitEdit(DataGridEditingUnit.Row,true)||HasError(candidateSettings)
                    ||!candidatePoints.CommitEdit(DataGridEditingUnit.Cell,true)||!candidatePoints.CommitEdit(DataGridEditingUnit.Row,true)||HasError(candidatePoints)){feedback.Text="请先修正候选吊点规则，再切换参数组。";return;}
                var selected=profiles.SelectedItem as CompleteLiftingProfile;task.ItemsSource=selected==null?new CompleteLiftingProfile[0]:new[]{selected};taskLabel.Text=selected==null?"选择参数组后编辑条件":"吊装条件："+selected.Name;
                candidateSettings.ItemsSource=task.ItemsSource;candidatePoints.ItemsSource=selected==null?new List<CompleteLiftingCandidateRule>():selected.CandidatePoints;
            };
            panel.Children.Add(Note("生成候选只提供有来源的位置，不自动变成已校核吊点，不生成吊点反力或承载能力。模型已有吊点优先保留。实际构件范围外或墙洞中的规则点会报告问题；局部混凝土、锚固、吊具和实际吊索几何仍须校核。工况性能表仅按所填幅度区间查询，不作乐观插值。"));
            tabs.Items.Add(Tab("吊装设备",panel));
            AddReviewedLiftingTab(tabs);
        }
        private void AddReviewedLiftingTab(TabControl tabs)
        {
            var c=Profile.Complete;var panel=new StackPanel{Margin=new Thickness(14)};
            panel.Children.Add(Note("在计算报告中导出吊点工程校核模板，完成设计校核后导入本页。记录只适用于指定模型、构件、连接后类型及质量/重心；模型变化不会沿用旧校核。候选吊点不会自动变为已校核吊点。空白可保存，实际反力、锚固、吊具和安装条件仍会逐项检查。"));
            var reviews=Grid(c.ReviewedLiftingPanels,true,230);
            foreach(var pair in new[]{new[]{"校核名称","Name"},new[]{"模型指纹","SourceFingerprint"},new[]{"构件编号","PanelId"},new[]{"连接后类型","PostConnectionTypeId"},new[]{"实际质量 t","WeightTon"},new[]{"重心X mm","CenterXmm"},new[]{"重心Y mm","CenterYmm"},new[]{"重心Z mm","CenterZmm"},new[]{"工程校核依据","ReviewSource"},new[]{"吊索几何依据","RiggingGeometrySource"},new[]{"反力分析依据","ReactionAnalysisSource"}})Column(reviews,pair[0],pair[1],200);
            reviews.Columns.Add(new DataGridCheckBoxColumn{Header="工程校核已确认",IsThreeState=true,Binding=new Binding("Reviewed"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=170});
            reviews.Columns.Add(new DataGridCheckBoxColumn{Header="给定反力已复核",IsThreeState=true,Binding=new Binding("ReactionAnalysisVerified"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=170});
            var import=new Button{Content="导入吊点校核记录或计算报告",Margin=new Thickness(0,8,0,12),HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,7,12,7)};
            panel.Children.Add(import);panel.Children.Add(reviews);
            panel.Children.Add(Note("选择一条校核记录后编辑其吊点。坐标为当前模型的全局毫米坐标。已有已复核反力时填写实际反力及依据；否则由实际重心、吊索几何和有依据的动力系数求解，静不定布置不会按平均反力替代。"));
            var points=Grid(new List<CompleteReviewedLiftPoint>(),true,240);
            foreach(var pair in new[]{new[]{"吊点名称","Name"},new[]{"锚点X mm","AnchorXmm"},new[]{"锚点Y mm","AnchorYmm"},new[]{"锚点Z mm","AnchorZmm"},new[]{"吊索端X mm","SlingEndXmm"},new[]{"吊索端Y mm","SlingEndYmm"},new[]{"吊索端Z mm","SlingEndZmm"},new[]{"实际几何依据","GeometrySource"},new[]{"已复核反力 t（可空）","ActualReactionTon"},new[]{"锚固承载 t","AnchorCapacityTon"},new[]{"吊件承载 t","InsertCapacityTon"},new[]{"吊索承载 t","SlingCapacityTon"}})Column(points,pair[0],pair[1],175);
            points.Columns.Add(new DataGridCheckBoxColumn{Header="局部混凝土已校核",IsThreeState=true,Binding=new Binding("LocalConcreteCheck"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=180});panel.Children.Add(points);
            reviews.SelectionChanged+=(s,e)=>{
                if(!points.CommitEdit(DataGridEditingUnit.Cell,true)||!points.CommitEdit(DataGridEditingUnit.Row,true)||HasError(points)){feedback.Text="请先修正吊点数据再切换记录。";return;}
                var selected=reviews.SelectedItem as CompleteReviewedLiftPanel;points.ItemsSource=selected==null?new List<CompleteReviewedLiftPoint>():selected.Points;
            };
            import.Click+=(s,e)=>{
                try{
                    if(!reviews.CommitEdit(DataGridEditingUnit.Cell,true)||!reviews.CommitEdit(DataGridEditingUnit.Row,true)||HasError(reviews)
                        ||!points.CommitEdit(DataGridEditingUnit.Cell,true)||!points.CommitEdit(DataGridEditingUnit.Row,true)||HasError(points)){feedback.Text="请先修正当前记录。";return;}
                    var dialog=new Microsoft.Win32.OpenFileDialog{Filter="JSON文件|*.json"};if(dialog.ShowDialog(this)!=true)return;
                    var root=Newtonsoft.Json.Linq.JToken.Parse(System.IO.File.ReadAllText(dialog.FileName));
                    var rows=CompleteLiftingReviewImport.Read(root);
                    var updated=c.ReviewedLiftingPanels.ToList();
                    foreach(var row in rows){updated.RemoveAll(r=>r.Id==row.Id);updated.Add(row);}
                    var prior=c.ReviewedLiftingPanels;c.ReviewedLiftingPanels=updated;
                    try{c.ValidateEnteredValues();}catch{c.ReviewedLiftingPanels=prior;throw;}
                    reviews.ItemsSource=c.ReviewedLiftingPanels;reviews.SelectedIndex=-1;points.ItemsSource=new List<CompleteReviewedLiftPoint>();feedback.Text="已导入吊点记录；空白模板仍须填写实际工程校核数据。";
                }catch(Exception error){feedback.Text=error.Message;}
            };
            tabs.Items.Add(Tab("吊点校核",panel));
        }
    }
}
