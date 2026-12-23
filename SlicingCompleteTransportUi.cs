using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Axisnetextr
{
    public sealed partial class SlicingCostSettingsWindow
    {
        private void TransportFlag(DataGrid grid,string title,string property)
        {grid.Columns.Add(new DataGridCheckBoxColumn{Header=title,IsThreeState=true,Binding=new Binding(property){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=160});}
        private void TransportColumns(DataGrid grid,string[][] fields)
        {foreach(var field in fields)Column(grid,field[0],field[1],170);}
        private bool TransportCanSwitch(params DataGrid[] values)
        {
            foreach(var grid in values)if(!grid.CommitEdit(DataGridEditingUnit.Cell,true)||!grid.CommitEdit(DataGridEditingUnit.Row,true)||HasError(grid))
            {feedback.Text="请先修正当前运输参数，再切换设备或范围。";return false;}
            return true;
        }
        private static CompleteContinuousVehicle TransportVehicleDraft(SlicingTruck reference)
        {
            return new CompleteContinuousVehicle{Name=reference.Name+"（参考草稿）",
                Source="项目运输参考数据，须以实际车型资料复核。"+reference.Source,PayloadTon=reference.PayloadTon,
                DeckHeightMm=reference.DeckHeightMm,TripPriceRmb=reference.TripPrice,PermitStatus="pending"};
        }
        private void AddCompleteTransportTab(TabControl tabs)
        {
            var c=Profile.Complete;var panel=new StackPanel{Margin=new Thickness(14)};
            panel.Children.Add(Note("本页用于详细装载校核。只做划分、搭接和单块模台检查时，在主面板选择「划分与工程初核」，本页可以留空。"));
            panel.Children.Add(Note("有参考运输条件时可以先带入草稿。详细参数在取得实际车型和装载资料后再补。"));
            var vehicles=Grid(c.ContinuousVehicles,true,200);
            Column(vehicles,"车型名称","Name",230);SelectColumn(vehicles,"装载类别","Category",CompleteCategories,115);
            Column(vehicles,"允许净载重 t","PayloadTon",140);Column(vehicles,"车板高度 mm","DeckHeightMm",150);
            Column(vehicles,"元/车次","TripPriceRmb",110);panel.Children.Add(vehicles);
            var reference=new WrapPanel();var savedTruck=new ComboBox{ItemsSource=Profile.Trucks,DisplayMemberPath="Name",MinWidth=220,Margin=new Thickness(0,0,8,0)};
            if(Profile.Trucks.Count==1)savedTruck.SelectedIndex=0;
            var copy=new Button{Content="带入参考值",Padding=new Thickness(10,5,10,5)};reference.Children.Add(savedTruck);reference.Children.Add(copy);panel.Children.Add(reference);
            copy.Click+=(s,e)=>{
                var source=savedTruck.SelectedItem as SlicingTruck;if(source==null){feedback.Text="先选择一条已录入的运输条件。";return;}
                if(!TransportCanSwitch(vehicles))return;
                var draft=TransportVehicleDraft(source);
                var existing=c.ContinuousVehicles.FirstOrDefault(v=>v.Name==draft.Name);
                if(existing==null){c.ContinuousVehicles.Add(draft);vehicles.Items.Refresh();}
                vehicles.SelectedItem=existing??draft;
                feedback.Text=existing!=null?"已选中同名草稿。":"已带入净载重、车板高度和参考车次价。实际车型资料待核。";
            };
            var details=new StackPanel{Margin=new Thickness(0,8,0,0)};
            panel.Children.Add(new Expander{Header="详细装载参数",Content=details,Margin=new Thickness(0,12,0,0)});
            details.Children.Add(Note("X从车前端沿车长，Y从车身中心向侧方，Z从地面向上，坐标单位mm。复核勾选需有对应依据。"));
            var mode=new ComboBox{ItemsSource=new Dictionary<string,string>{{"continuous","连续位置、旋转与实际支承"},{"certified_slots","已有认证装载位置"}},DisplayMemberPath="Value",SelectedValuePath="Key",MinWidth=350,HorizontalAlignment=HorizontalAlignment.Left};
            mode.SetBinding(ComboBox.SelectedValueProperty,new Binding(nameof(c.TransportModel)){Source=c,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});details.Children.Add(mode);
            var label=new TextBlock{Text="选择车型后填写实际车辆资料",Margin=new Thickness(0,12,0,4),FontWeight=FontWeights.SemiBold};details.Children.Add(label);
            var dimensions=Grid(new CompleteContinuousVehicle[0],false,130);
            TransportColumns(dimensions,new[]{new[]{"车长 mm","LengthMm"},new[]{"车宽 mm","WidthMm"},new[]{"车高 mm","HeightMm"},new[]{"车辆自重 t","TareTon"},new[]{"架体 t","RackTon"},new[]{"辅助质量 t","AuxiliaryTon"},new[]{"允许总质量 t","MaxGrossTon"}});
            Column(dimensions,"实际车辆依据","Source",270);details.Children.Add(dimensions);
            var space=Grid(new CompleteContinuousVehicle[0],false,180);
            TransportColumns(space,new[]{new[]{"车板高度 mm","DeckHeightMm"},new[]{"构件侧向净距 mm","CargoClearanceMm"},new[]{"装载X下界","LoadXmin"},new[]{"装载X上界","LoadXmax"},new[]{"装载Y下界","LoadYmin"},new[]{"装载Y上界","LoadYmax"},new[]{"装载Z上界","LoadZmax"},new[]{"支承车板X下界","DeckXmin"},new[]{"支承车板X上界","DeckXmax"},new[]{"支承车板Y下界","DeckYmin"},new[]{"支承车板Y上界","DeckYmax"}});
            TransportFlag(space,"车板支承已校核","DeckSupportVerified");Column(space,"车板支承依据","DeckSupportSource",260);details.Children.Add(space);
            var stability=Grid(new CompleteContinuousVehicle[0],false,180);
            TransportColumns(stability,new[]{new[]{"基础重心X mm","BaseCgX"},new[]{"基础重心Y mm","BaseCgY"},new[]{"基础重心Z mm","BaseCgZ"},new[]{"整车重心X下界","CgXmin"},new[]{"整车重心X上界","CgXmax"},new[]{"整车重心Y下界","CgYmin"},new[]{"整车重心Y上界","CgYmax"},new[]{"整车重心Z上界","CgZmax"}});
            TransportFlag(stability,"稳定范围已校核","StabilityVerified");Column(stability,"稳定范围依据","StabilitySource",260);TransportFlag(stability,"固定措施已确认","RestraintVerified");Column(stability,"固定措施依据","RestraintSource",260);details.Children.Add(stability);
            var permission=Grid(new CompleteContinuousVehicle[0],false,180);
            TransportColumns(permission,new[]{new[]{"车型自身长度限值 mm","TypeLengthLimitMm"},new[]{"车型自身宽度限值 mm","TypeWidthLimitMm"},new[]{"车型自身高度限值 mm","TypeHeightLimitMm"}});Column(permission,"适用车型限值依据","VehicleLimitSource",260);
            SelectColumn(permission,"许可条件","PermitStatus",new Dictionary<string,string>{{"ordinary_only","本项目仅普通运输"},{"pending","许可尚待确认"},{"confirmed","超限许可条件已确认"}});
            Column(permission,"许可条件依据","PermitSource",240);TransportFlag(permission,"实际路线已复核","RouteVerified");Column(permission,"路线复核依据","RouteSource",240);
            Column(permission,"特殊运输附加元/车次","SpecialPriceRmb",170);Column(permission,"静力轴荷模型依据","AxleModelSource",260);details.Children.Add(permission);
            details.Children.Add(Note("基础重心及基础轴荷均包含车辆自重、架体和辅助设备一次。每轴组实际荷载=基础轴荷+Σ构件重量×(a+b×构件重心X+c×构件重心Y)。a无量纲，b/c单位1/mm；影响函数必须来自该车实际静力模型，不能默认各轴均分。运输动力系数不直接乘车辆法定总质量。"));
            var axles=Grid(new List<CompleteVehicleAxle>(),true,200);Column(axles,"轴组名称","Name",160);
            TransportColumns(axles,new[]{new[]{"基础轴荷 t","BaseLoadTon"},new[]{"允许轴荷 t","MaxTon"},new[]{"a 常数","Constant"},new[]{"b X系数 1/mm","XCoefficient"},new[]{"c Y系数 1/mm","YCoefficient"}});details.Children.Add(axles);
            details.Children.Add(Note("墙板架体：同架两侧成对，车长方向中心与靠放深度镜像；不同尺寸可配对。两侧总质量差按项目限值校核。倾角为偏离竖直方向0～10°；半底距为架体两侧靠放基面至Y=0距离，深度沿靠放面的法线计。支脚支承范围为X与|Y|的实际区域；架体几何依据须确认该连续范围内的靠放、支脚和固定措施。"));
            var rack=Grid(new CompleteWallRack[0],false,180);
            TransportColumns(rack,new[]{new[]{"倾角 °","TiltDegrees"},new[]{"半底距 mm","HalfBaseYmm"},new[]{"架底地面标高 mm","BaseElevationMm"},new[]{"靠放法向深度上限 mm","NormalDepthMaxMm"},new[]{"板间法向净距 mm","NormalClearanceMm"},new[]{"板边净距 mm","EdgeClearanceMm"},new[]{"架体总承载 t","TotalCapacityTon"},new[]{"单侧承载 t","SideCapacityTon"},new[]{"两侧质量差限值 t","MaxSideMassDifferenceTon"}});
            Column(rack,"实际架体依据","Source",260);Column(rack,"承载依据","CapacitySource",260);Column(rack,"质量差限值依据","BalanceSource",260);details.Children.Add(rack);
            var rackSpace=Grid(new CompleteWallRack[0],false,180);
            TransportColumns(rackSpace,new[]{new[]{"支脚X下界","FootXmin"},new[]{"支脚X上界","FootXmax"},new[]{"支脚|Y|下界","FootAbsYmin"},new[]{"支脚|Y|上界","FootAbsYmax"},new[]{"架体外廓X下界","EnvelopeXmin"},new[]{"架体外廓X上界","EnvelopeXmax"},new[]{"架体外廓Y下界","EnvelopeYmin"},new[]{"架体外廓Y上界","EnvelopeYmax"},new[]{"架体外廓Z上界","EnvelopeZmax"}});
            TransportFlag(rackSpace,"实际几何已复核","GeometryVerified");Column(rackSpace,"连续靠放区域几何依据","GeometrySource",280);TransportFlag(rackSpace,"支脚支承已校核","SupportVerified");Column(rackSpace,"支脚支承依据","SupportSource",260);TransportFlag(rackSpace,"架体固定已复核","RestraintVerified");details.Children.Add(rackSpace);
            vehicles.SelectionChanged+=(s,e)=>{
                if(!TransportCanSwitch(dimensions,space,stability,permission,axles,rack,rackSpace))return;
                var selected=vehicles.SelectedItem as CompleteContinuousVehicle;var rows=selected==null?new CompleteContinuousVehicle[0]:new[]{selected};
                dimensions.ItemsSource=rows;space.ItemsSource=rows;stability.ItemsSource=rows;permission.ItemsSource=rows;axles.ItemsSource=selected==null?new List<CompleteVehicleAxle>():selected.Axles;
                rack.ItemsSource=selected==null?new CompleteWallRack[0]:new[]{selected.Rack};rackSpace.ItemsSource=rack.ItemsSource;
                label.Text=selected==null?"选择车型后填写参数":"当前车型："+selected.Name;
            };
            details.Children.Add(Note("运输设计范围绑定源构件集合及实际分格宽、跨长/高度、厚度和重量。范围外不外推，重叠或未完整填写的范围保持待核。垫木位置必须有设计依据，不预设道数、间距或叠层数。"));
            var profiles=Grid(c.TransportProfiles,true,220);Column(profiles,"设计名称","Name",170);SelectColumn(profiles,"构件类别","Category",CompleteCategories);Column(profiles,"完整源构件ID集合（可空）","SourceIds",280);
            TransportColumns(profiles,new[]{new[]{"实际分格宽上限 mm","MaxStripWidthMm"},new[]{"跨长/墙高上限 mm","MaxSpanMm"},new[]{"厚度上限 mm","MaxThicknessMm"},new[]{"实际重量上限 t","MaxMassTon"}});Column(profiles,"适用范围依据","Source",270);details.Children.Add(profiles);
            var design=Grid(new CompleteTransportProfile[0],false,180);TransportFlag(design,"运输支承已校核通过","SupportAnalysisVerified");Column(design,"支承计算依据","SupportDesignSource",260);TransportFlag(design,"与脱模/吊点已协调","SupportCoordinationVerified");TransportFlag(design,"固定措施已确认","RestraintVerified");TransportFlag(design,"柔性保护已确认","SoftProtectionVerified");
            TransportColumns(design,new[]{new[]{"垫木厚度 mm","PaddingMm"},new[]{"可承受上部质量 t","MaxSuperimposedTon"}});Column(design,"含运输工况的承载依据","CapacitySource",270);TransportFlag(design,"支承及固定允许旋转90°","RotationAllowed");
            SelectColumn(design,"垫木坐标口径","PadCoordinateModel",new Dictionary<string,string>{{"fraction","设计给定的实际长宽比例"},{"millimeters","设计给定的毫米坐标"}});details.Children.Add(design);
            var wallDesign=Grid(new CompleteTransportProfile[0],false,180);
            wallDesign.Columns.Add(new DataGridComboBoxColumn{Header="墙板饰面法向",ItemsSource=new Dictionary<int,string>{{1,"源墙正法向一侧"},{-1,"源墙负法向一侧"}},DisplayMemberPath="Value",SelectedValuePath="Key",SelectedValueBinding=new Binding("FinishedFaceSign"){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged},Width=200});
            TransportFlag(wallDesign,"倾斜底边支承已校核","InclinedBaseSupportVerified");Column(wallDesign,"墙板自身支承能力 t","SupportCapacityTon",200);details.Children.Add(wallDesign);
            var padLabel=new TextBlock{Text="选择设计范围后填写垫木支承面",Margin=new Thickness(0,10,0,0)};details.Children.Add(padLabel);
            var pads=Grid(new List<CompleteTransportPad>(),true,180);TransportColumns(pads,new[]{new[]{"长向U起点","U0"},new[]{"横向V起点","V0"},new[]{"长向U终点","U1"},new[]{"横向V终点","V1"}});details.Children.Add(pads);
            profiles.SelectionChanged+=(s,e)=>{
                if(!TransportCanSwitch(design,wallDesign,pads))return;
                var selected=profiles.SelectedItem as CompleteTransportProfile;design.ItemsSource=selected==null?new CompleteTransportProfile[0]:new[]{selected};pads.ItemsSource=selected==null?new List<CompleteTransportPad>():selected.Pads;
                wallDesign.ItemsSource=design.ItemsSource;
                padLabel.Text=selected==null?"选择设计范围后填写垫木支承面":"垫木支承面："+selected.Name;
            };
            details.Children.Add(Note("楼板运输坐标U沿实际跨长、V沿横向、上表面朝上；毫米坐标从运输姿态矩形起点计，比例由实际长宽换算。重心从已选实体及有依据的质量模型自动转换，不需要逐候选输入。所有范围、支承能力和垫木数据均须有来源。"));
            details.Children.Add(Note("墙板垫木坐标U沿源墙宽方向、V沿厚度正法向，自源墙负法向面起算；不是墙高。墙体正法向为源墙起点至终点的左法向。程序通过刚体转动保证所选饰面向外，按实际物理重心校核，不假定重心居中。倾斜底边支承设计须覆盖所填垫木范围。墙板支承能力与饰面数据不代替楼板叠放承载及旋转许可。"));
            tabs.Items.Add(Tab("运输",panel));
        }
    }
}
