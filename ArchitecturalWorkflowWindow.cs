using EBAPI.Core;
using GuiDB;
using Newtonsoft.Json;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
namespace Axisnetextr
{
    [CommandType("Complex","01A. 图纸整理与楼层对应")]
    public sealed class Cmd_DrawingPreparation : IExternalCommand
    { public Result Execute(ExternalCommandData d) { return new Cmd_ArchitecturalDrawingWizard().Execute(d); } }
    [CommandType("Complex","02A. 建筑信息提取与核对")]
    public sealed class Cmd_ArchitecturalInformation : IExternalCommand
    { public Result Execute(ExternalCommandData d) { return new Cmd_ArchitecturalDrawingWizard().Execute(d); } }
    [CommandType("Complex","03A. 结构候选布置与确认")]
    public sealed class Cmd_StructuralArrangement : IExternalCommand
    { public Result Execute(ExternalCommandData d) { return ArchitecturalWorkflowHost.Open(d,2); } }
    public static class ArchitecturalWorkflowHost
    {
        private sealed class State { public State(){} public ArchitecturalProject Project=new ArchitecturalProject(); }
        private static readonly ConditionalWeakTable<Document,State> States=new ConditionalWeakTable<Document,State>();
        public static ArchitecturalProject Current(Document d) {return States.GetOrCreateValue(d).Project;}
        public static void Set(Document d,ArchitecturalProject p){States.GetOrCreateValue(d).Project=p;StructuralLayoutHost.Invalidate(d);}
        public static Result Open(ExternalCommandData d,int stage)
        {
            d.UI.RunInMainThread(()=>{try{if(stage==2)WorkflowWindows.Open(d.Document,()=>new ArrangementWorkbench(d));else WorkflowWindows.Open(d.Document,()=>new ArchitecturalWorkflowWindow(d,stage));}catch(Exception e){MessageBox.Show(e.Message,"三阶段设计");}});
            return Result.Succeeded;
        }
    }
    public sealed class ArchitecturalWorkflowWindow:Window
    {
        private readonly ExternalCommandData data;
        private ArchitecturalProject project;
        private readonly TabControl tabs=new TabControl();
        private readonly DataGrid sources=Grid(),items=Grid(),choices=Grid();
        private readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
        private readonly TextBox review=new TextBox{AcceptsReturn=true,Height=65,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        private readonly Canvas preview=new Canvas{Background=Brushes.White,ClipToBounds=true};
        private readonly ComboBox newKind=new ComboBox{Width=110,ItemsSource=ArchitecturalWorkflow.Kinds,SelectedIndex=1,Margin=new Thickness(4)};
        private readonly ComboBox sourcePick=new ComboBox{Width=180,DisplayMemberPath="FloorName",Margin=new Thickness(4)};
        private bool binding;
        private static DataGrid Grid(){return new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,FontSize=13,RowHeight=30,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};}
        private static void Column(DataGrid g,string title,string path,double width=130,bool readOnly=false)
        {
            var style=new Style(typeof(TextBlock));style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(path)));
            g.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),Width=width,IsReadOnly=readOnly,ElementStyle=style});
        }
        private static void Check(DataGrid g,string title,string path)
        {g.Columns.Add(new DataGridCheckBoxColumn{Header=title,Binding=new Binding(path){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged}});}
        private static void Combo(DataGrid g,string title,string path,IEnumerable<string> values)
        {g.Columns.Add(new DataGridComboBoxColumn{Header=title,SelectedItemBinding=new Binding(path),ItemsSource=values,Width=125});}
        private void Button(Panel bar,string name,Action action)
        {
            var b=new Button{Content=name,Padding=new Thickness(10,7,10,7),Margin=new Thickness(4)};
            b.Click+=(s,e)=>{try{Commit();action();}catch(Exception ex){status.Text=ex.Message;MessageBox.Show(ex.Message,"三阶段设计");}};
            bar.Children.Add(b);
        }
        private DockPanel Page(string title,string hint,out WrapPanel bar)
        {
            var root=new DockPanel{Margin=new Thickness(10)};
            var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
            head.Children.Add(new TextBlock{Text=hint,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,4,4,12)});
            bar=new WrapPanel();head.Children.Add(bar);
            tabs.Items.Add(new TabItem{Header=title,Content=root});return root;
        }
        public ArchitecturalWorkflowWindow(ExternalCommandData d,int stage,ArchitecturalProject sample=null)
        {
            WorkflowUi.Apply(this);
            data=d;project=sample??ArchitecturalWorkflowHost.Current(d.Document);
            Title="建筑信息与结构方案";Width=1340;Height=870;MinWidth=1080;MinHeight=700;
            FontFamily=new FontFamily("Microsoft YaHei");FontSize=14;Background=Brushes.White;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            if(Application.Current!=null)Owner=Application.Current.MainWindow;
            var root=new DockPanel{Margin=new Thickness(12),Background=Brushes.White};Content=root;
            root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty,new FontFamily("Microsoft YaHei"));
            root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty,14.0);
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            header.Children.Add(new TextBlock{Text="图纸整理 → 建筑信息核对 → 候选布置与确认",FontSize=24,Margin=new Thickness(6)});
            var files=new WrapPanel();header.Children.Add(files);
            Button(files,"打开项目记录",Load);Button(files,"保存项目记录",Save);
            header.Children.Add(status);root.Children.Add(tabs);
            WrapPanel bar;
            var p1=Page("① 图纸与楼层","登记原始图纸、楼层和坐标依据。单位、标高留空表示未核定；一个平面来源对应一个楼层，同一 DWG 可登记多次。",out bar);
            Button(bar,"登记 DWG",AddDrawing);
            Button(bar,"移除选中图纸",()=>{var s=sources.SelectedItem as DrawingSource;if(s==null)return;if(project.Items.Any(x=>x.SourceId==s.Id))throw new InvalidOperationException("图纸已有要素关联，请先处理关联要素。");project.Sources.Remove(s);Rebind();});
            Check(sources,"对应已核对","MappingReviewed");Column(sources,"楼层","FloorName",90);
            Combo(sources,"图纸角色","DrawingRole",new[]{"平面","立面","剖面","详图","门窗表"});
            Column(sources,"毫米/图纸单位","MillimetresPerUnit",120);
            Column(sources,"结构底标高 mm","Bottom",125);Column(sources,"结构顶标高 mm","Top",125);
            Column(sources,"原图基点 X","BaseX",120);Column(sources,"原图基点 Y","BaseY",120);
            Column(sources,"对应与尺寸依据","Evidence",250);Column(sources,"原图路径","Path",300,true);
            Column(sources,"来源 ID","Id",240,true);p1.Children.Add(sources);
            var p2=Page("② 建筑信息","先选来源，再打开 DWG 框选本层。提取只生成建筑记录；板区、楼梯、空间和未识别洞口需补充。坐标为相对本层基点的毫米 XY 对。",out bar);
            bar.Children.Add(sourcePick);Button(bar,"从 DWG 提取",Extract);bar.Children.Add(newKind);
            Button(bar,"补充建筑要素",AddItem);Button(bar,"移除选中要素",()=>{var x=items.SelectedItem as ArchitecturalItem;if(x!=null){var source=project.Sources.FirstOrDefault(a=>a.Id==x.SourceId);if(source!=null)source.InventoryReviewed=false;project.Items.Remove(x);Rebind();}});
            Button(bar,"本层信息完整性核对",()=>{
                var s=sourcePick.SelectedItem as DrawingSource;if(s==null)throw new InvalidOperationException("请选择来源。");
                if(MessageBox.Show("已逐项检查墙体、门窗与无编号开口、板区及洞口、空间用途、楼梯、屋面和平台，且已在来源依据中记录不适用项与遗漏处理？","建筑信息完整性",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                s.InventoryReviewed=true;status.Text=s.FloorName+"：完整性核对已记录，仍需逐项确认。";
            });
            Button(bar,"确认建筑信息",()=>{CheckFiles();ArchitecturalWorkflow.ConfirmArchitecture(project);status.Text="建筑信息已确认，可生成候选布置。未知设计参数仍保留为空。";});
            Check(items,"已核对","Reviewed");Check(items,"排除","Excluded");Combo(items,"建筑类别","Kind",ArchitecturalWorkflow.Kinds);
            Column(items,"名称/用途","Label",130);Column(items,"XY 坐标（毫米）","Coordinates",260);
            Column(items,"厚度 mm","Thickness",85);Column(items,"高度 mm","Height",85);Column(items,"窗台 mm","Sill",85);
            Column(items,"所属墙 ID","ParentId",200);Column(items,"来源/核对依据","Evidence",260);Column(items,"图纸来源 ID","SourceId",245,true);Column(items,"要素 ID","Id",245,true);
            var split=new System.Windows.Controls.Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
            split.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
            split.Children.Add(items);System.Windows.Controls.Grid.SetColumn(preview,1);split.Children.Add(preview);p2.Children.Add(split);
            items.SelectionChanged+=(s,e)=>Draw();preview.SizeChanged+=(s,e)=>Draw();
            var p3=Page("③ 候选布置与确认","生成可修改的承重墙候选与矩形板区支承方向。建议依据为几何关系，不代表承载力通过。本页保存布置方案记录，结构模型生成及后续划分仍待接通。",out bar);
            Button(bar,"生成/重新生成候选",()=>{
                CheckFiles();
                if(project.Choices.Count>0&&MessageBox.Show("重新生成会替换当前候选及其人工修改，是否继续？","候选布置",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                ArchitecturalWorkflow.Generate(project);Rebind();status.Text="已生成 "+project.Choices.Count+" 项候选，均等待人工核对。";
            });
            Button(bar,"按所选方向匹配支承",()=>{
                var c=choices.SelectedItem as ArrangementChoice;if(c==null)return;
                var x=project.Items.First(t=>t.Id==c.ItemId);c.SupportIds=string.Join(";",ArchitecturalWorkflow.Supports(project,x,c.Direction));
                c.Accepted=false;project.ArrangementStamp=null;Rebind();
            });
            Button(bar,"确认布置方案",()=>{CheckFiles();ArchitecturalWorkflow.ConfirmArrangement(project);status.Text="布置方案已确认，可保存记录。尚未写入原生结构模型，不能据此直接划分。";});
            Check(choices,"已确认","Accepted");Column(choices,"建筑要素 ID","ItemId",225,true);
            Combo(choices,"结构角色","Role",new[]{"承重墙候选","非承重墙","结构板区候选","排除"});
            Combo(choices,"板跨方向","Direction",new[]{"X","Y","待定","待核"});
            Column(choices,"支承墙 ID","SupportIds",240);Column(choices,"自动建议依据","Basis",360,true);
            Column(choices,"修改/确认依据","ReviewNote",300);
            var foot=new StackPanel();DockPanel.SetDock(foot,Dock.Bottom);p3.Children.Add(foot);
            foot.Children.Add(new TextBlock{Text="跨层传力、洞口、基础及连接核对记录",Margin=new Thickness(0,8,0,4)});foot.Children.Add(review);p3.Children.Add(choices);
            review.TextChanged+=(s,e)=>{if(!binding)project.ArrangementStamp=null;};
            Rebind();
            if(stage==2)
            {
                var arrangement=(TabItem)tabs.Items[2];
                tabs.Items.Remove(arrangement);tabs.Items.Clear();tabs.Items.Add(arrangement);tabs.SelectedIndex=0;
                Title="结构布置";
                ((TextBlock)header.Children[0]).Text="结构布置 · 基于已核对的建筑信息";
                Button(files,"返回建筑图纸处理",()=>{Commit();if(data==null)return;ArchitecturalWorkflowHost.Set(data.Document,project);Close();new Cmd_ArchitecturalDrawingWizard().Execute(data);});
            }
            else tabs.SelectedIndex=stage;
            Closing+=(s,e)=>{try{Commit();if(data!=null)ArchitecturalWorkflowHost.Set(data.Document,project);}catch(Exception ex){e.Cancel=true;MessageBox.Show(ex.Message,"请完成当前编辑");}};
        }
        private void Commit()
        {
            foreach(var g in new[]{sources,items,choices})
                if(!g.CommitEdit(DataGridEditingUnit.Cell,true)||!g.CommitEdit(DataGridEditingUnit.Row,true))
                    throw new InvalidOperationException("当前表格存在无效输入，请修正后继续。");
            project.EngineeringReview=review.Text;
            if(project.ArchitectureStamp!=null&&project.ArchitectureStamp!=ArchitecturalWorkflow.Stamp(project))project.ArchitectureStamp=null;
            if(project.ArrangementStamp!=null&&project.ArrangementStamp!=ArchitecturalWorkflow.Stamp(project,true))project.ArrangementStamp=null;
        }
        private void Rebind()
        {
            binding=true;var selected=(sourcePick.SelectedItem as DrawingSource)?.Id;
            sources.ItemsSource=null;sources.ItemsSource=project.Sources;
            sourcePick.ItemsSource=null;sourcePick.ItemsSource=project.Sources.Where(s=>s.DrawingRole=="平面").ToList();
            sourcePick.SelectedItem=project.Sources.FirstOrDefault(s=>s.Id==selected)??project.Sources.FirstOrDefault(s=>s.DrawingRole=="平面");
            items.ItemsSource=null;items.ItemsSource=project.Items;
            choices.ItemsSource=null;choices.ItemsSource=project.Choices;
            review.Text=project.EngineeringReview??"";binding=false;Draw();
        }
        private static string FileHash(string path){using(var f=File.OpenRead(path))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant();}
        private void CheckFiles()
        {
            foreach(var s in project.Sources)if(!File.Exists(s.Path)||FileHash(s.Path)!=s.FileHash)
                throw new InvalidOperationException("图纸缺失或已变化，请重新登记并提取："+s.Path);
        }
        private void AddDrawing()
        {
            var d=new OpenFileDialog{Filter="建筑图纸 (*.dwg)|*.dwg",Multiselect=false};
            if(d.ShowDialog()!=true)return;
            project.Sources.Add(new DrawingSource{Path=d.FileName,FileHash=FileHash(d.FileName),FloorName="待指定楼层"});
            Rebind();status.Text="已登记原图。请填写楼层、单位和来源依据；平面基点可在提取时拾取。";
        }
        private void AddItem()
        {
            var s=sourcePick.SelectedItem as DrawingSource;if(s==null)throw new InvalidOperationException("请先登记并选择平面来源。");
            project.Items.Add(new ArchitecturalItem{SourceId=s.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(s),Kind=(string)newKind.SelectedItem,Evidence="待补充图纸依据"});
            s.InventoryReviewed=false;Rebind();
        }
        private void Extract()
        {
            if(data==null)throw new InvalidOperationException("离线预览不能读取宿主 DWG。");
            var s=sourcePick.SelectedItem as DrawingSource;
            if(s==null||!s.MappingReviewed||s.MillimetresPerUnit!=1||string.IsNullOrWhiteSpace(s.Evidence)||s.FloorName=="待指定楼层")
                throw new InvalidOperationException("请先核定平面来源、楼层和单位；现有提取器本轮仅接受已核定为毫米的图纸。");
            if(project.Items.Any(x=>x.SourceId==s.Id))throw new InvalidOperationException("该来源已有建筑记录。为避免覆盖人工核对，请另登记一次来源进行重新提取，再处理旧记录。");
            CheckFiles();
            PlugIn_BuildingSkeleton.IfCanceled=true;PlugIn_BuildingSkeleton.UpperFloorMode=false;
            PlugIn_BuildingSkeleton.ConvertedAxisLines.Clear();PlugIn_BuildingSkeleton.ConvertedWallLines.Clear();
            PlugIn_BuildingSkeleton.ExtractedTexts.Clear();PlugIn_BuildingSkeleton.ExtractedDoorGraphics.Clear();PlugIn_BuildingSkeleton.ExtractedWindowGraphics.Clear();
            var dialog=new PlugIn_BuildingSkeleton(data);dialog.ConfigureInformationMode(s.Path);
            data.UI.ShowWindow(dialog,true);
            if(PlugIn_BuildingSkeleton.IfCanceled)return;
            var extracted=dialog.ExportInformation(s);
            project.Items.AddRange(extracted);s.InventoryReviewed=false;
            Rebind();status.Text="提取 "+extracted.Count+" 条待核建筑记录，未创建结构墙板或楼板。请补充板区、空间及缺失信息。";
        }
        private void Save()
        {
            var d=new SaveFileDialog{Filter="项目记录 (*.json)|*.json",FileName="建筑信息与布置方案.json"};
            if(d.ShowDialog()!=true)return;
            File.WriteAllText(d.FileName,JsonConvert.SerializeObject(project,Formatting.Indented),new System.Text.UTF8Encoding(false));
            status.Text="已保存项目记录："+d.FileName;
        }
        private void Load()
        {
            var d=new OpenFileDialog{Filter="项目记录 (*.json)|*.json"};if(d.ShowDialog()!=true)return;
            if(new FileInfo(d.FileName).Length>20*1024*1024)throw new InvalidOperationException("项目记录超过 20 MB，请检查文件。");
            var p=JsonConvert.DeserializeObject<ArchitecturalProject>(File.ReadAllText(d.FileName),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None,MaxDepth=64});
            if(p==null||p.Version!=1||p.Sources==null||p.Items==null||p.Choices==null||p.Sources.Any(x=>x==null)||p.Items.Any(x=>x==null)||p.Choices.Any(x=>x==null))
                throw new InvalidOperationException("项目记录结构无效。");
            project=p;Rebind();status.Text="项目已载入；确认操作会重新核对源文件及阶段版本。";
        }
        private void Draw()
        {
            preview.Children.Clear();if(preview.ActualWidth<20)return;
            var selected=items.SelectedItem as ArchitecturalItem;
            var list=new List<Tuple<ArchitecturalItem,double[]>>();
            foreach(var x in project.Items.Where(x=>selected==null||x.SourceId==selected.SourceId))
                try{var g=ArchitecturalWorkflow.Points(x.Coordinates);if(g.Length>=4)list.Add(Tuple.Create(x,g));}catch{}
            if(list.Count==0)return;
            var xs=list.SelectMany(x=>x.Item2.Where((v,i)=>i%2==0));var ys=list.SelectMany(x=>x.Item2.Where((v,i)=>i%2==1));
            double minx=xs.Min(),maxx=xs.Max(),miny=ys.Min(),maxy=ys.Max();
            double scale=Math.Min((preview.ActualWidth-35)/Math.Max(1,maxx-minx),(preview.ActualHeight-65)/Math.Max(1,maxy-miny));
            if(scale<=0)return;
            foreach(var pair in list)
            {
                var x=pair.Item1;var g=pair.Item2;var line=new System.Windows.Shapes.Polyline{Stroke=x==selected?Brushes.Crimson:x.Excluded?Brushes.LightGray:x.Kind=="门窗洞口"?Brushes.DarkOrange:Brushes.SteelBlue,StrokeThickness=x==selected?3:1.5};
                for(int i=0;i<g.Length;i+=2)line.Points.Add(new Point(15+(g[i]-minx)*scale,45+(maxy-g[i+1])*scale));
                if(g.Length>=6)line.Points.Add(line.Points[0]);preview.Children.Add(line);
            }
            var label=new TextBlock{Text=selected==null?"建筑信息预览（多层叠合）；选中要素查看该层":"当前要素所在楼层 · 建筑信息预览",FontSize=12};
            Canvas.SetTop(label,8);Canvas.SetLeft(label,8);preview.Children.Add(label);
        }
    }
}
