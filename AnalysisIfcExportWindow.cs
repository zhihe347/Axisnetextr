using Microsoft.Win32;
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Files=System.IO.Path;

namespace Axisnetextr
{
    public sealed class AnalysisIfcExportWindow : Window
    {
        private readonly AnalysisIfcModelSummary summary;
        private readonly TextBlock validation = new TextBlock { Foreground=Brushes.Firebrick,TextWrapping=TextWrapping.Wrap };
        private readonly TextBlock count = new TextBlock {FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        private readonly CheckBox walls,slabs,plates,openings,bolts,materials;
        private readonly CheckBox byLevel;
        private readonly TextBox outputPath = new TextBox {MinHeight=34,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,10,3)};
        private readonly Button export;
        public AnalysisIfcExportOptions Options { get; private set; }
        public string FilePath { get; private set; }
        public bool IsConfirmed { get; private set; }

        public AnalysisIfcExportWindow(AnalysisIfcModelSummary value)
        {
            summary=value??throw new ArgumentNullException(nameof(value));
            WorkflowUi.Apply(this);
            Title="导出 IFC"; Width=680;Height=500; MinWidth=510;MinHeight=410;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ShowInTaskbar=false;
            var root=new DockPanel{Margin=new Thickness(20,15,20,15)};
            Content=root;
            var bottom=new DockPanel{Margin=new Thickness(0,10,0,0)};
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            var actions=new WrapPanel();
            DockPanel.SetDock(actions,Dock.Right);bottom.Children.Add(actions);
            export=WorkflowUi.Command(actions,"导出 IFC","export",Export,true);
            WorkflowUi.Command(actions,"取消",null,Close).IsCancel=true;
            bottom.Children.Add(count);
            var body=new StackPanel();
            root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            body.Children.Add(new TextBlock {Text="结构模型",FontSize=21,FontWeight=FontWeights.SemiBold});
            body.Children.Add(Hint("IFC4    /    毫米    /    采用模型当前实体"));
            var items=new UniformGrid {Columns=2,Margin=new Thickness(0,10,0,0)};
            body.Children.Add(items);
            CheckBox Add(string name,int? number,string help)
            {
                var box=new CheckBox{Content=name+(number.HasValue?"    "+number.Value.ToString("N0"):""),
                    IsEnabled=number==null||number>0, IsChecked=number==null||number>0, ToolTip=help,
                    Margin=new Thickness(1,7,12,7),VerticalContentAlignment=VerticalAlignment.Center};
                items.Children.Add(box);
                return box;
            }
            walls=Add("墙板",summary.WallCount,"IfcWall");
            openings=Add("门窗洞口",summary.OpeningCount,"IfcOpeningElement，随宿主墙导出");
            plates=Add("连接钢板",summary.PlateCount,"IfcPlate");
            bolts=Add("螺栓点位",summary.BoltCount,"IfcMechanicalFastener，随钢板导出");
            slabs=Add("楼板",summary.SlabCount,"IfcSlab");
            materials=Add("材料与结构属性",null,"导出材料及构件结构参数");
            body.Children.Add(Hint("洞口随墙板导出，螺栓点位随钢板导出。"));
            if(summary.StoreyCount>0)
            {
                byLevel=new CheckBox { Content="按模型楼层导出    "+summary.StoreyCount+" 层", IsChecked=true,
                    Margin=new Thickness(0,8,0,2), ToolTip="取消勾选后合为一个分析楼层。构件世界坐标保持不变。" };
                body.Children.Add(byLevel);
                if(summary.UnassignedCount>0)
                    body.Children.Add(Hint(summary.UnassignedCount+" 个构件的来源楼层待核。"));
            }
            if(summary.OrphanOpeningCount>0)
            {
                var issues=new Expander { Header=summary.OrphanOpeningCount+" 个洞口未找到唯一宿主，本次跳过",
                    Margin=new Thickness(0,5,0,0), Foreground=new SolidColorBrush(Color.FromRgb(147,72,15)),
                    Content=Hint(string.Join(Environment.NewLine,summary.OpeningIssues)) };
                body.Children.Add(issues);
            }
            WorkflowUi.SectionHeading(body,"输出文件");
            var line=new DockPanel{LastChildFill=true};
            body.Children.Add(line);
            var browse=new Button{Content="浏览",Margin=new Thickness(0,3,0,3)};
            WorkflowUi.Icon(browse,"open");browse.Click+=(s,e)=>Browse();
            DockPanel.SetDock(browse,Dock.Right);line.Children.Add(browse);line.Children.Add(outputPath);
            outputPath.Text=Files.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"EasyBIM_StructuralAnalysis.ifc");
            outputPath.TextChanged+=(s,e)=>UpdateSelection();
            foreach(var box in new[]{walls,slabs,plates,openings,bolts,materials})
            {box.Checked+=(s,e)=>UpdateSelection();box.Unchecked+=(s,e)=>UpdateSelection();}
            validation.Margin=new Thickness(0,6,0,0);body.Children.Add(validation);
            UpdateSelection();
        }
        private static TextBlock Hint(string text) => new TextBlock {Text=text,TextWrapping=TextWrapping.Wrap,
            Foreground=Brushes.SlateGray,Margin=new Thickness(0,5,0,0)};
        private static bool Picked(CheckBox box) => box.IsEnabled && box.IsChecked==true;
        private void UpdateSelection()
        {
            openings.IsEnabled=Picked(walls) && summary.OpeningCount>0;
            bolts.IsEnabled=Picked(plates) && summary.BoltCount>0;
            int n=(Picked(walls)?summary.WallCount:0)+(Picked(slabs)?summary.SlabCount:0)+
                (Picked(plates)?summary.PlateCount:0)+(Picked(openings)?summary.OpeningCount:0)+(Picked(bolts)?summary.BoltCount:0);
            count.Text="已选 "+n.ToString("N0")+" 个对象";
            validation.Text=summary.TotalCount==0?"模型中没有可导出的对象。":n==0?"选择要导出的构件。":
                string.IsNullOrWhiteSpace(outputPath.Text)?"请选择输出文件。":"";
            export.IsEnabled=validation.Text.Length==0;
        }
        private void Browse()
        {
            var dialog=new SaveFileDialog{Title="保存 IFC",Filter="IFC4 文件 (*.ifc)|*.ifc",AddExtension=true,
                DefaultExt=".ifc",OverwritePrompt=false};
            try
            {
                dialog.FileName=Files.GetFileName(outputPath.Text);
                string directory=Files.GetDirectoryName(outputPath.Text);
                if(Directory.Exists(directory))dialog.InitialDirectory=directory;
            }
            catch(ArgumentException){dialog.FileName="EasyBIM_StructuralAnalysis.ifc";}
            if(dialog.ShowDialog(this)==true)outputPath.Text=dialog.FileName;
        }
        private void Export()
        {
            UpdateSelection();
            if(!export.IsEnabled)return;
            try
            {
                string path=outputPath.Text.Trim();
                if(!Files.IsPathRooted(path) || string.IsNullOrWhiteSpace(Files.GetFileNameWithoutExtension(path)) ||
                    Files.GetFileName(path).IndexOfAny(Files.GetInvalidFileNameChars())>=0)throw new IOException("请填写完整的输出路径和文件名。");
                if(!path.EndsWith(".ifc",StringComparison.OrdinalIgnoreCase))path+=".ifc";
                path=Files.GetFullPath(path);
                if(!Directory.Exists(Files.GetDirectoryName(path)))throw new IOException("输出目录不存在。");
                if(File.Exists(path) && MessageBox.Show(this,"替换已有文件 "+Files.GetFileName(path)+"？","导出 IFC",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                Options=new AnalysisIfcExportOptions { ExportWalls=Picked(walls),ExportSlabs=Picked(slabs),ExportPlates=Picked(plates),
            ExportOpenings=Picked(openings),ExportBolts=Picked(bolts),ExportMaterials=Picked(materials),
            GroupByStorey=byLevel?.IsChecked==true };
                FilePath=path;IsConfirmed=true;Close();
            }
            catch(Exception ex){validation.Text=ex.Message;}
        }
    }
}
