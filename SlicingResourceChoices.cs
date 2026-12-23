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
        private readonly List<ComboBox> choiceFields=new List<ComboBox>();
        private static string[] Choices(string property)
        {
            switch(property)
            {
                case "DensityTonM3":return new[]{"2.4","2.5","2.6"};
                case "RiggingTon":return new[]{"0.1","0.2","0.3","0.5","1"};
                case "LiftFactor":return new[]{"1","1.1","1.2","1.3","1.5"};
                case "WorkingRadiusM":return new[]{"8","10","12","16","20","24","30"};
                case "WorkingHeightM":return new[]{"6","9","12","15","18","24","30","36"};
                case "WallPanelsPerProductionDay":case "SlabPanelsPerProductionDay":return new[]{"10","20","30","40","60"};
                case "InstallationShiftsPerDay":return new[]{"1","1.5","2"};
                case "FactoryMinimumDays":case "SiteMinimumDays":return new[]{"0","1","3","7","15","30"};
                case "FactoryDailyCost":case "SiteDailyCost":return new[]{"0","500","1000","2000","3000","5000"};
                default:return null;
            }
        }
        private ComboBox ChoiceField(string property)
        {
            var box=new ComboBox{IsEditable=true,ItemsSource=Choices(property),MinWidth=110};
            box.SetBinding(ComboBox.TextProperty,new Binding(property){Source=Profile,Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.LostFocus,Converter=CostConverter,ValidatesOnExceptions=true});choiceFields.Add(box);return box;
        }
        private void UpdateChoices(){foreach(var c in choiceFields)c.GetBindingExpression(ComboBox.TextProperty)?.UpdateTarget();foreach(var t in profileFields)t.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();}
        private void AddTruckChoices(Panel panel,DataGrid grid)
        {
            var bar=new WrapPanel();panel.Children.Add(bar);
            var type=new ComboBox{ItemsSource=new[]{"平板半挂（常规模板）","专用运输架（超宽模板）","自定义车型"},SelectedIndex=0,Width=230,Margin=new Thickness(0,8,8,0)};bar.Children.Add(type);
            Button(bar,"添加车型",()=>{
                if(!Commit())return;
                bool special=type.SelectedIndex==1;
                var t=new SlicingTruck{Name=type.SelectedItem.ToString(),TransportMode=special?"超宽运输":"常规运输",RouteStatus="待确认",Source="可修改的装载估算模板，非指定车型认证参数"};
                if(type.SelectedIndex!=2){t.LongMm=12000;t.ShortMm=special?4200:2500;t.ThickMm=300;t.PayloadTon=25;t.Slots=4;}
                Profile.Trucks.Add(t);grid.Items.Refresh();grid.SelectedItem=t;feedback.Text="已添加模板，请核对可装尺寸、载重与每车块数，填写车价并选择路线状态。";
            });
            panel.Children.Add(Note("自动比较时，两种模式各选可用车型；不必预先决定最终模式。模板可修改，车价按本项目填写。"));
        }
        private void AddCraneChoices(Panel panel,DataGrid grid)
        {
            var bar=new WrapPanel();panel.Children.Add(bar);
            decimal[] radius={8,10,12,16,20,24};decimal[] capacity={7,6.5m,6,5.2m,4.3m,3.2m};
            var labels=radius.Select((r,i)=>"LTM 1050-3.1  半径 "+r+" m / "+capacity[i]+" t").Concat(new[]{"自定义设备工况"}).ToArray();
            var select=new ComboBox{ItemsSource=labels,SelectedIndex=2,Width=310,Margin=new Thickness(0,8,8,0)};bar.Children.Add(select);
            Button(bar,"添加工况",()=>{
                if(!Commit())return;int i=select.SelectedIndex;var c=new SlicingCrane{Name=labels[i]};
                if(i<radius.Length){c.RadiusM=radius[i];c.HeightM=(decimal)Math.Floor(Math.Sqrt(38*38-(double)(radius[i]*radius[i]))-5);c.AllowableTon=capacity[i];c.Name+="，38 m 臂/9 t 配重（初选）";c.Source="Liebherr LTM1050-3.1厂家手册12页；38m主臂/9t配重/360度。高度为几何估算扣5m余量，需核对吊钩及现场路径。";}
                Profile.Cranes.Add(c);grid.Items.Refresh();grid.SelectedItem=c;feedback.Text="已添加初选工况；填写每台班块数、台班费和进退场费，可修改设备参数。";
            });
            panel.Children.Add(Note("半径按现场站位选择，高度包含吊具净空。型号工况用于初选，保留自定义。"));
        }
        private void AddScheduleChoices(Panel panel)
        {
            var bar=new WrapPanel();panel.Children.Add(bar);var combo=new ComboBox{ItemsSource=new[]{"小批量（估算情景）","常规批量（估算情景）","双班作业（估算情景）"},SelectedIndex=1,Width=240,Margin=new Thickness(0,8,8,0)};bar.Children.Add(combo);
            Button(bar,"填入情景",()=>{if(!Commit())return;int i=combo.SelectedIndex;Profile.WallPanelsPerProductionDay=i==0?10:i==1?20:40;Profile.SlabPanelsPerProductionDay=i==0?20:i==1?40:60;Profile.InstallationShiftsPerDay=i==2?2:1;Profile.FactoryDailyCost=i==0?500:i==1?1000:2000;Profile.SiteDailyCost=i==0?500:i==1?1000:1500;Profile.FactoryMinimumDays=0;Profile.SiteMinimumDays=0;Profile.ScheduleSource="敏感性分析情景：人工假设，可修改；不是规范定额或市场报价";UpdateChoices();feedback.Text="已填入估算情景，可在下拉框选择或直接修改。";});
            panel.Children.Add(Note("情景用于费用试算，可修改；不与已计入报价的费用重复。"));
        }
    }
}
