using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Axisnetextr
{
    public sealed partial class ArchitecturalDrawingWizard
    {
        private void AddProjectMenu(Panel toolbar)
        {
            var button=new Button{Content="项目与检查 ▾",Margin=new Thickness(3)};toolbar.Children.Add(button);var menu=new ContextMenu();button.ContextMenu=menu;
            Action<string,Action> add=(caption,action)=>{var item=new MenuItem{Header=caption};item.Click+=(a,b)=>Run(action);menu.Items.Add(item);};
            add("打开项目记录",Load);add("另存为",()=>{var old=projectPath;projectPath=null;Save();if(projectPath==null)projectPath=old;});add("恢复自动备份",RestoreRecovery);menu.Items.Add(new Separator());add("图纸清单与质量检查",ShowDrawingCatalog);add("识别疑点与处理建议",()=>BuildRecognitionProblemsWindow().ShowDialog());
            button.Click+=(a,b)=>{menu.PlacementTarget=button;menu.IsOpen=true;};
        }
        private sealed class RecognitionProblemRow
        {
            public string Floor {get;set;}
            public string Object {get;set;}
            public string Problem {get;set;}
            public string NextAction {get;set;}
            public string Evidence {get;set;}
            public string ItemId {get;set;}
            public string FloorId {get;set;}
        }
        private Window BuildRecognitionProblemsWindow()
        {
            var box=new Window{Title="识别疑点与建筑输入问题",Width=1120,Height=700,MinWidth=900,MinHeight=520,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var rows=new List<RecognitionProblemRow>();var errors=ArchitecturalWorkflow.Validate(project);var represented=new HashSet<string>();
            foreach(var item in project.Items.Where(x=>!x.Excluded&&!ArchitecturalWorkflow.ExcludedWithWall(project,x)))
            {
                var matches=errors.Where(x=>x.StartsWith(item.Id+"：",StringComparison.Ordinal)).ToList();foreach(var e in matches)represented.Add(e);
                string problem=string.Join("；",matches.Select(x=>x.Substring(item.Id.Length+1)).Concat(string.IsNullOrWhiteSpace(item.RecognitionIssue)?new string[0]:new[]{item.RecognitionIssue}).Distinct());if(problem.Length==0)continue;
                var floor=project.Sources.FirstOrDefault(x=>x.Id==item.SourceId);rows.Add(new RecognitionProblemRow{Floor=floor?.FloorName,Object=item.Label??item.Kind,Problem=problem,NextAction=item.Kind=="门窗洞口"?"核对所属墙、洞高与窗台；可用同编号尺寸或门窗表候选":item.Kind=="待核墙线"?"核对墙线来源和双边几何，必要时重画并说明依据":"定位对象，核对几何与属性后确认",Evidence=item.Evidence,ItemId=item.Id,FloorId=item.SourceId});
            }
            foreach(var error in errors.Where(x=>!represented.Contains(x))){var floor=project.Sources.FirstOrDefault(x=>error.StartsWith(x.FloorName+"：",StringComparison.Ordinal));rows.Add(new RecognitionProblemRow{Floor=floor?.FloorName,Object="楼层/项目",Problem=error,NextAction="核对楼层来源、标高、范围或完整性清单",FloorId=floor?.Id,Evidence=floor?.Evidence});}
            var root=new DockPanel{Margin=new Thickness(16)};box.Content=root;var note=new TextBlock{Text="共 "+rows.Count+" 项。双击返回对应楼层或对象；选择一行可查看识别依据。疑点不会因折叠或关闭页面而自动消失。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};DockPanel.SetDock(note,Dock.Top);root.Children.Add(note);var detail=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0),MaxHeight=120};DockPanel.SetDock(detail,Dock.Bottom);root.Children.Add(detail);
            var table=new DataGrid{ItemsSource=rows,IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false};root.Children.Add(table);foreach(var c in new[]{new[]{"楼层","Floor"},new[]{"对象","Object"},new[]{"问题","Problem"},new[]{"如何处理","NextAction"}})table.Columns.Add(new DataGridTextColumn{Header=c[0],Binding=new System.Windows.Data.Binding(c[1]),MinWidth=140,Width=new DataGridLength(c[1]=="Problem"||c[1]=="NextAction"?2:1,DataGridLengthUnitType.Star)});
            table.SelectionChanged+=(a,b)=>{var row=table.SelectedItem as RecognitionProblemRow;detail.Text=row==null?"":"依据："+(row.Evidence??"尚未记录")+"；对象标识："+(row.ItemId??"楼层/项目");};
            table.MouseDoubleClick+=(a,b)=>{var row=table.SelectedItem as RecognitionProblemRow;if(row==null)return;box.Close();var floor=project.Sources.FirstOrDefault(x=>x.Id==row.FloorId);if(floor!=null)SelectFloor(floor);var item=project.Items.FirstOrDefault(x=>x.Id==row.ItemId);if(item!=null){SelectItem(item);FocusItem(item);}status.Text=row.NextAction;};return box;
        }
        private Window BuildCalibrationWindow()
        {
            EnsureSheet();var target=sheet;var box=new Window{Title="图纸单位与坐标校准",Width=680,Height=720,MinWidth=600,MinHeight=540,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16)};box.Content=root;var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(feedback);var buttons=new WrapPanel();footer.Children.Add(buttons);var panel=new StackPanel();root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            panel.Children.Add(new TextBlock{Text="仅转换显示与识别缓存，原始 DWG 不修改。所有内部坐标统一为毫米。旋转角为逆时针正角；新坐标 = 单位系数 × 旋转(原坐标 − 校准原点)。随后各楼层仍需点选共同轴网基点。",TextWrapping=TextWrapping.Wrap});
            Func<string,string,TextBox> field=(caption,value)=>{panel.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,10,0,4)});var b=new TextBox{Text=value};panel.Children.Add(b);return b;};
            var units=new ComboBox{ItemsSource=new[]{"毫米：1","厘米：10","米：1000","英寸：25.4","自定义"},SelectedIndex=4,Margin=new Thickness(0,10,0,4)};panel.Children.Add(units);var factor=field("每图纸单位对应毫米数",target.UnitScale.ToString("R",System.Globalization.CultureInfo.InvariantCulture));units.SelectionChanged+=(a,b)=>{if(units.SelectedIndex<4)factor.Text=new[]{"1","10","1000","25.4"}[units.SelectedIndex];};
            var angle=field("校准旋转角度 °",target.RotationDegrees.ToString("R",System.Globalization.CultureInfo.InvariantCulture));var x=field("原始图纸坐标系中的原点 X",target.CalibrationOriginX.ToString("R",System.Globalization.CultureInfo.InvariantCulture));var y=field("原始图纸坐标系中的原点 Y",target.CalibrationOriginY.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            var measured=field("可选：原图一段已知距离的数值","");var actual=field("对应实际距离 mm","");var derive=new Button{Content="用已知距离计算单位系数",Margin=new Thickness(0,8,0,8)};panel.Children.Add(derive);
            Func<TextBox,double> number=b=>{double v;if(!double.TryParse(b.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out v)||!StructuralLayoutWorkflow.Finite(v))throw new InvalidOperationException("请填写有限数值："+b.Text);return v;};
            derive.Click+=(a,b)=>{try{double m=number(measured),v=number(actual);if(m<=0||v<=0)throw new InvalidOperationException("两段距离必须大于零。");factor.Text=(v/m).ToString("R",System.Globalization.CultureInfo.InvariantCulture);}catch(Exception ex){feedback.Text=ex.Message;}};
            var accept=new CheckBox{Content="已对照已知尺寸及轴网方向核对校准参数",Margin=new Thickness(0,10,0,10)};panel.Children.Add(accept);foreach(var t in new[]{factor,angle,x,y})t.TextChanged+=(a,b)=>accept.IsChecked=false;
            var apply=new Button{Content="应用校准并重新框选楼层",Margin=new Thickness(4)};WorkflowUi.Primary(apply);buttons.Children.Add(apply);apply.Click+=(a,b)=>{try{if(project.Sources.Any(f=>Same(f.Path,target.Path)))throw new InvalidOperationException("该图纸已经关联楼层，不能直接更换坐标系。请另建图纸来源后对照更新，避免移动已核对对象。");if(accept.IsChecked!=true)throw new InvalidOperationException("请先核对参数并勾选确认。");DrawingCalibration.Apply(target,number(factor),number(angle),number(x),number(y));sessions.Remove(target.Path);scope=new double[0];basePoint=null;project.WizardDraft=null;polygon.Clear();pageDrafts.Clear();coordinateEpoch++;undoArchitecture.Clear();redoArchitecture.Clear();mode="inspect";box.Close();ShowStep(0);Fit(false);ScheduleRecovery();status.Text="缓存已统一为毫米，请重新框选楼层并点选基点；原图未修改。";}catch(Exception ex){feedback.Text=ex.Message;}};
            var cancel=new Button{Content="取消",Margin=new Thickness(4)};cancel.Click+=(a,b)=>box.Close();buttons.Children.Add(cancel);return box;
        }
        private string onePickSource;
        private void BeginRegion(){BeginAdd("楼板区域");mode="region";status.Text="点击已识别逻辑墙围成的区域，先预览再点“完成当前绘制”。轮廓按墙中心线生成，实际板边须在结构步骤核定。";Draw();}
        private void PickRegion(Point p)
        {
            var lines=new List<DrawingStroke>();
            foreach(var w in project.Items.Where(x=>x.SourceId==active.Id&&x.Kind=="墙体"&&!x.Excluded))
            {var pts=GlobalPoints(w);if(pts.Count==2)lines.Add(new DrawingStroke{X1=pts[0].X,Y1=pts[0].Y,X2=pts[1].X,Y2=pts[1].Y});}
            var faces=PlanRegionRecognition.Faces(lines);var boundary=faces.Where(f=>PlanRegionRecognition.Contains(f,p.X,p.Y)).OrderBy(f=>PlanRegionRecognition.Area(f)).FirstOrDefault();
            if(boundary==null){status.Text="此处未找到闭合逻辑墙围边。请检查墙端断口，或改用选择顶点绘制；未自动跨越缺口。";return;}
            if(faces.Any(f=>f!=boundary&&PlanRegionRecognition.Area(f)<PlanRegionRecognition.Area(boundary)&&Enumerable.Range(0,f.Length/2).All(i=>PlanRegionRecognition.Contains(boundary,f[2*i],f[2*i+1])))){status.Text="该区域内部另有闭合围边，可能是洞口或独立墙体。请先明确内轮廓用途，再使用手工板区和洞口工具；未自动填满内部区域。";return;}
            polygon.Clear();for(int i=0;i<boundary.Length;i+=2)polygon.Add(new Point(boundary[i],boundary[i+1]));mode="regionPreview";
            status.Text="闭合板区预览："+(PlanRegionRecognition.Area(boundary)/1000000).ToString("0.##")+" m²，"+polygon.Count+" 个顶点。确认轮廓后点“完成当前绘制”；再次点击可换区域，Esc 取消。";Draw();
        }
        private void ShowDrawingCatalog()
        {
            var window=new Window{Title="图纸清单与质量检查",Width=1080,Height=720,MinWidth=900,MinHeight=600,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(window);if(IsVisible)window.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};window.Content=root;
            var table=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,Height=210,ItemsSource=project.Drawings};DockPanel.SetDock(table,Dock.Top);root.Children.Add(table);
            foreach(var pair in new[]{new[]{"图纸","Path"},new[]{"专业","Discipline"},new[]{"图种","DrawingRole"},new[]{"版本说明","RevisionLabel"}})table.Columns.Add(new DataGridTextColumn{Header=pair[0],Binding=new System.Windows.Data.Binding(pair[1]),IsReadOnly=pair[1]=="Path",MinWidth=120,Width=new DataGridLength(pair[1]=="Path"?3:1,DataGridLengthUnitType.Star)});
            var footer=new TextBlock{Text="专业、图种和版本说明可编辑，随项目保存。此处仅检查缓存线稿，不改动原始 DWG。双击可定位的检查项回到图纸。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            var list=new ListBox();root.Children.Add(list);
            table.SelectionChanged+=(s,e)=>{var selectedSheet=table.SelectedItem as DrawingSheet;if(selectedSheet==null)return;list.ItemsSource=DrawingQuality.Inspect(selectedSheet);footer.Text=selectedSheet.Lines.Count+" 条线、"+selectedSheet.Labels.Count+" 个文字；文件版本 "+selectedSheet.FileHash+"。专业等说明随项目保存，检查不修改原图。";};
            list.MouseDoubleClick+=(s,e)=>{var issue=list.SelectedItem as DrawingQualityIssue;var drawing=table.SelectedItem as DrawingSheet;if(issue==null||drawing==null||!issue.HasLocation)return;window.Close();selected=null;label=null;polygon.Clear();mode="inspect";active=project.Sources.FirstOrDefault(x=>Same(x.Path,drawing.Path));sheet=drawing;if(active!=null)SelectFloor(active);else{scope=new double[0];basePoint=null;axisLayerOverride=wallLayerOverride=null;ShowStep(0);}scale=.15;offsetX=canvas.ActualWidth/2-issue.X*scale;offsetY=canvas.ActualHeight/2+issue.Y*scale;Draw();status.Text=issue.Message;};
            table.SelectedItem=sheet??project.Drawings.FirstOrDefault();window.ShowDialog();
        }
        private void ExactPoint()
        {
            if(!PointMode)throw new InvalidOperationException("请先开始绘制或点选基点。");
            var box=new Window{Title="输入精确点坐标",Width=440,Height=350,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(box);if(IsVisible)box.Owner=this;
            var panel=new StackPanel{Margin=new Thickness(20)};box.Content=panel;panel.Children.Add(new TextBlock{Text="坐标单位与底图一致。默认按本层基点输入局部坐标。",TextWrapping=TextWrapping.Wrap});
            var local=new CheckBox{Content="相对本层共同基点",IsChecked=active!=null,Margin=new Thickness(0,8,0,8)};panel.Children.Add(local);panel.Children.Add(new TextBlock{Text="X"});var x=new TextBox();panel.Children.Add(x);panel.Children.Add(new TextBlock{Text="Y"});var y=new TextBox();panel.Children.Add(y);var error=new TextBlock{TextWrapping=TextWrapping.Wrap};panel.Children.Add(error);
            var add=new Button{Content="加入当前绘制",Margin=new Thickness(0,12,0,0)};panel.Children.Add(add);
            add.Click+=(s,e)=>{try{double px,py;if(!double.TryParse(x.Text,out px)||!double.TryParse(y.Text,out py)||!StructuralLayoutWorkflow.Finite(px)||!StructuralLayoutWorkflow.Finite(py))throw new InvalidOperationException("请输入有限数值坐标。");if(local.IsChecked==true){if(active?.BaseX==null||active.BaseY==null)throw new InvalidOperationException("尚未确定本层基点。");px+=active.BaseX.Value;py+=active.BaseY.Value;}var pt=new Point(px,py);if(mode=="base"){basePoint=pt;mode="inspect";}else AddDrawingPoint(pt);box.Close();Draw();}catch(Exception ex){error.Text=ex.Message;}};box.ShowDialog();
        }
        private void AddDrawingPoint(Point p)
        {
            if(polygon.Count>0&&(polygon.Last()-p).Length<.001)throw new InvalidOperationException("该点与上一点重合。");polygon.Add(p);snapChoice=0;snapExplicit=false;
            if(mode=="rectangle"&&polygon.Count==2){var a=polygon[0];var b=polygon[1];if(Math.Abs(a.X-b.X)<1||Math.Abs(a.Y-b.Y)<1){polygon.RemoveAt(1);throw new InvalidOperationException("矩形需要两个不同的对角点。");}polygon.Clear();polygon.AddRange(new[]{a,new Point(b.X,a.Y),b,new Point(a.X,b.Y)});FinishDrawing();return;}
            Draw();if((mode=="line"||mode=="editline")&&polygon.Count==2)FinishDrawing();
        }
    }
}
