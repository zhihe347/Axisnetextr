using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using EBAPI.Core;
using GuiDB;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class SlicingGeometryRow
    {
        public string Id {get;set;}
        public string Floor {get;set;}
        public string FloorName {get;set;}
        public string Kind {get;set;}
        public double[] Points {get;set;}
        public double[] Bottom {get;set;}
        public double[] Top {get;set;}
        public double Thickness {get;set;}
        public double[][] WallSection {get;set;}
    }
    public sealed class SlicingSlabLayout
    {
        public string SourceId {get;set;}
        public string FloorId {get;set;}
        public string WidthAxis {get;set;}
        public double[] WidthsMm {get;set;}
        public double[] CutPositionsMm {get;set;}
    }
    public partial class PlugIn_SlicingPanel
    {
        private bool _reviewOnly;
        private JObject _importedComparison;
        private string _selectedTechnicalDetails;
        internal static string SchemeName(int index){var names=new[]{"一","二","三","四","五","六","七","八","九","十","十一","十二","十三","十四","十五","十六"};return "方案"+(index>=0&&index<names.Length?names[index]:(index+1).ToString());}
        internal static string GeometryKey(SlicingGeometryRow row)
        {
            Func<double,string> n=v=>Math.Round(v,3).ToString("R",System.Globalization.CultureInfo.InvariantCulture);
            var vertices=new List<string>();var points=row.Points??new double[0];
            for(int i=0;i+1<points.Length;i+=2)vertices.Add(n(points[i])+","+n(points[i+1])+","+(row.Bottom!=null&&row.Bottom.Length>i/2?n(row.Bottom[i/2]):"?")+","+(row.Top!=null&&row.Top.Length>i/2?n(row.Top[i/2]):"?"));
            string section=row.WallSection==null?"":"|"+string.Join(";",row.WallSection.Select(p=>string.Join(",",p.Select(n))));
            return row.Floor+"|"+row.Kind+"|"+n(row.Thickness)+"|"+string.Join(";",vertices.OrderBy(v=>v,StringComparer.Ordinal))+section;
        }
        internal static string GeometrySignature(IEnumerable<SlicingGeometryRow> rows){return string.Join(";",rows.Select(GeometryKey).OrderBy(k=>k,StringComparer.Ordinal));}
        private void ShowTechnicalDetails_Click(object sender,RoutedEventArgs e)
        {
            var row=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            bool integer=row?.IntegerWorkflow==true||_integerRunReport!=null;
            if(row!=null)
            {
                var report=(_importedComparison?["integer_calculation_report"] as JObject)?["result"] as JObject;
                var archivedTrial=report?["adaptive_wall_modulus"] as JObject;
                if(!(archivedTrial?["geometry_result"] is JObject trialGeometry)
                    ||ConstraintModelApplication.GeometrySchemeId(trialGeometry)!=row.SchemeId)archivedTrial=null;
                var quote=row.ComparisonQuote??(archivedTrial?["comparison_quote"] as JObject)??ArchivedComparisonQuote(row);
                var pricingStatus=row.PricingStatus??(archivedTrial!=null?
                    ConstraintOptimizationWorkbench.DescribeAdaptivePricing(archivedTrial):null);
                var window=CreateCostDetailsWindow(row.Name,quote,row.Estimate,_selectedTechnicalDetails,integer,
                    pricingStatus);
                if(window!=null)
                {
                    if(IsVisible)window.Owner=this;
                    WorkflowWindows.ShowChild(this,window);return;
                }
            }
            TextReview(integer?"整数划分与搭接明细":"成本计算明细",_selectedTechnicalDetails??"请先选择一个方案。");
        }
        private JObject ArchivedComparisonQuote(SlicingCandidatePreview row)
        {
            var archived=_importedComparison?["integer_calculation_report"]?["result"];
            if(archived?["result"] is JObject study)
            {
                foreach(var solution in ConstraintOptimizationWorkbench.CompleteSolutionRows(study,(string)archived["operation"]))
                {
                    var reports=solution.Candidate["engineering"]?["reports"];
                    var detail=reports?["partition_connections"]??reports?["native_connections"];
                    if(detail?["geometry_result"] is JObject geometry&&ConstraintModelApplication.GeometrySchemeId(geometry)==row.SchemeId)
                        return reports["comparison_cost"] as JObject;
                }
            }
            return null;
        }
        private string _appliedModelToken;
        private List<SlicingGeometryRow> CaptureCandidateGeometry(Cmd_06_ModularSlicing.SchemeData data,bool wallSections=false)
        {
            var rows=new List<SlicingGeometryRow>();
            foreach(var item in data.ElementsWithView)
            {
                var wall=item.Item1 as EbWallPanel;var slab=item.Item1 as EbSlab;
                if(wall==null&&slab==null)continue;
                var pts=wall!=null?wall.ConPts.Take(2).ToList():slab.ConPts;
                if(pts==null)continue;
                var row=new SlicingGeometryRow{Id=item.Item1.UniqueId,Floor=item.Item2,FloorName=doc?.GetViewByUniqueId(item.Item2)?.ViewName??item.Item2,Kind=wall!=null?"墙板":"楼板",Points=(wallSections&&slab!=null?pts.Take(4):pts).SelectMany(p=>new[]{p.X,p.Y}).ToArray(),Thickness=wall!=null?wall.Thickness:slab.Thickness,
                    Bottom=wall!=null?new[]{wall.BotBaseElev+wall.BotStartOffset,wall.BotBaseElev+wall.BotEndOffset}:pts.Select(p=>slab.Elevation-slab.Thickness).ToArray(),
                    Top=wall!=null?new[]{wall.TopBaseElev+wall.TopStartOffset+(wall.HasParapetWall?wall.ParapetWallHeight:0),wall.TopBaseElev+wall.TopEndOffset+(wall.HasParapetWall?wall.ParapetWallHeight:0)}:pts.Select(p=>slab.Elevation).ToArray()};
                if(wallSections&&wall!=null)
                {
                    var section=wall.BuildUncutProfile(out double length,out var direction);
                    if(section!=null)row.WallSection=section.Select(p=>new[]{-(p.X-pts[0].X)*direction.Y+(p.Y-pts[0].Y)*direction.X,p.Z}).ToArray();
                }
                if(wallSections&&slab!=null){row.Bottom=row.Bottom.Take(4).ToArray();row.Top=row.Top.Take(4).ToArray();}
                rows.Add(row);
            }
            return rows;
        }
        private void ReviewInput_Click(object sender,RoutedEventArgs e)
        {
            if(doc==null){txtState.Text="尚未连接模型，不能读取实际划分范围。";return;}
            try
            {
                HashSet<string> ids;string token,reason;
                if(!StructuralLayoutHost.TryGetSlicingInput(doc,chkDirectExistingModel.IsChecked==true,out ids,out token,out reason)){txtState.Text=reason;return;}
                var all=StructuralLayoutHost.Capture(doc);var rows=all.Where(x=>ids.Contains(x.Id)).ToList();
                var text="实际来源："+(token.StartsWith("existing-model:")?"当前已有模型":"已核对的结构布置及绑定对象")+"\n";
                text+=string.Join("\n",rows.GroupBy(x=>x.FloorName).Select(g=>g.Key+"：墙 "+g.Count(x=>x.Kind=="wall")+"，板 "+g.Count(x=>x.Kind=="slab")+"，洞口 "+g.Count(x=>x.Kind=="opening")));
                text+="\n未纳入对象："+all.Count(x=>!ids.Contains(x.Id))+" 个。\n\n未纳入清单（标识 / 楼层 / 类别）：\n"+string.Join("\n",all.Where(x=>!ids.Contains(x.Id)).Select(x=>x.Id+" / "+x.FloorName+" / "+x.Kind));
                text+="\n\n检查通过表示输入范围有效，不代表结构承载力验算通过。";
                TextReview("本次划分范围",text);
            }catch(Exception ex){txtState.Text="范围检查失败："+ex.Message;}
        }
        private void TextReview(string title,string text)
        {
            var window=new Window{Title=title,Width=850,Height=620,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(window);if(IsVisible)window.Owner=this;
            window.Content=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(16)};WorkflowWindows.ShowChild(this,window);
        }
        private void ReviewRules_Click(object sender,RoutedEventArgs e)
        {
            if(IsIntegerMode)
            {
                TextReview("整数划分与工程初核",
                    "项目参数会读入已经保存的接缝和模台尺寸。运输、吊装估算可在资源估算页选填。\n\n"+
                    "生成候选时，程序先尽量减少非模数楼板，再分别按常用板宽和少板两个目标选分缝。\n\n"+
                    "初核检查楼板净搭接 40–100 mm 和单块模台适配。发现明确冲突时程序自动换缝复算，缺资料的检查项保留待核。\n\n"+
                    "成本、连接后类型比例和接缝长度的优化，以及连接、运输和吊装的详细校核，可从「更多求解方式」进入。");
                return;
            }
            TextReview("规则与算法能力",SlicingUserGuide.Text);
        }
        private async void StopCandidates_Click(object sender,RoutedEventArgs e)
        {
            if(!_isGenerating)return;
            var generation=_generationCancellation;string requestId=_activeAgent?.ActiveRequestId;
            _stopAfterCurrent=true;generation?.Cancel();
            txtState.Text="正在停止当前任务…";txtLoadingProgress.Text="正在停止…";
            bool stopped=_activeAgent!=null?await _activeAgent.CancelActiveAsync():true;
            if(!stopped&&ReferenceEquals(generation,_generationCancellation))txtState.Text="已停止等待，后台停止尚未确认，请勿重复生成。";
        }
        private void ImportComparison_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating)return;
            var picker=new OpenFileDialog{Filter="方案比较记录 (*.json)|*.json"};if(picker.ShowDialog()!=true)return;
            try
            {
                if(new FileInfo(picker.FileName).Length>64*1024*1024)throw new InvalidOperationException("文件超过64 MB。");
                LoadComparisonRecord(File.ReadAllText(picker.FileName));
            }catch(Exception ex){txtState.Text="导入失败："+ex.Message;}
        }
        private void LoadComparisonRecord(string json)
        {
                var root=JObject.Parse(json);if((string)root["schema"]!="easybim-economic-comparison-v1")throw new InvalidOperationException("不是支持的方案比较记录。");
                var candidates=root["candidates"]?.ToObject<List<SlicingCandidatePreview>>();if(candidates==null||candidates.Any(c=>c==null))throw new InvalidOperationException("候选记录无效。");
                if(candidates.Any(c=>c.Geometry!=null&&c.Geometry.Any(g=>g==null)))throw new InvalidOperationException("几何记录无效。");
                foreach(var candidate in candidates)
                {
                    candidate.Name=SchemeName(candidates.IndexOf(candidate));
                    if(candidate.Estimate==null)continue;
                    if(candidate.Estimate.Items==null||candidate.Estimate.Items.Any(i=>i==null))throw new InvalidOperationException("费用明细记录无效。");
                    // Total has a private setter: reconstruct it from the frozen items, never current quotations.
                    candidate.Estimate.Validate();
                    candidate.Amount=candidate.Estimate.CanRank?candidate.Estimate.Total.Value.ToString("N2"):"—";
                    if(!candidate.Estimate.CanRank){candidate.Rank=0;candidate.State="历史费用记录待核对";}
                }
                if(candidates.Any(c=>c.Quantities!=null&&(c.Quantities.Quantities==null||c.Quantities.Quantities.Any(q=>q==null))))throw new InvalidOperationException("工程量明细记录无效。");
                _reviewOnly=true;_importedComparison=root;_integerRunReport=null;_pendingSchemes.Clear();_pendingSchemes.AddRange(candidates);_candidateLog=(string)root["generation_log"]??"";
                gridCostSchemes.ItemsSource=null;gridCostSchemes.ItemsSource=_pendingSchemes;gridCostSchemes.SelectedItem=_pendingSchemes.FirstOrDefault();tabEconomics.IsSelected=true;
                txtEconomicsState.Text="历史记录复核：显示导出时的估算与几何，不能直接应用。当前模型和项目设置未被覆盖。";ShowSelectedCost();
        }
        private void CompareGeometry_Click(object sender,RoutedEventArgs e)
        {if(_pendingSchemes.Count==0){txtState.Text="请先生成候选或导入比较记录。";return;}WorkflowWindows.ShowChild(this,BuildThreeDimensionalComparison());}
        private Window BuildGeometryComparison(SlicingCandidatePreview first,SlicingCandidatePreview second,string floorId,bool differencesOnly)
        {
            var window=new Window{Title="候选划分对比",Width=1100,Height=760,MinWidth=850,MinHeight=600,WindowStartupLocation=WindowStartupLocation.CenterOwner};WorkflowUi.Apply(window);if(IsVisible)window.Owner=this;
            var root=new DockPanel{Margin=new Thickness(16)};window.Content=root;var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            top.Children.Add(new TextBlock{Text="同层同坐标叠加：蓝色为方案A，橙色虚线为方案B。显示构件平面控制轮廓，不代表节点实体或受力验算。",TextWrapping=TextWrapping.Wrap});
            var bar=new WrapPanel();top.Children.Add(bar);
            var a=new ComboBox{ItemsSource=_pendingSchemes,DisplayMemberPath="Name",SelectedItem=first,MinWidth=200,Margin=new Thickness(4)};
            var b=new ComboBox{ItemsSource=_pendingSchemes,DisplayMemberPath="Name",SelectedItem=second,MinWidth=200,Margin=new Thickness(4)};
            var floors=_pendingSchemes.SelectMany(c=>c.Geometry??new List<SlicingGeometryRow>()).GroupBy(g=>g.Floor)
                .Select(g=>Tuple.Create(g.Key,FloorLabel(g.First().FloorName??g.Key))).ToList();
            var floor=new ComboBox{ItemsSource=floors,DisplayMemberPath="Item2",SelectedValuePath="Item1",SelectedIndex=0,MinWidth=150,Margin=new Thickness(4)};
            if(floors.Any(f=>f.Item1==floorId))floor.SelectedValue=floorId;
            bar.Children.Add(new TextBlock{Text="A",VerticalAlignment=VerticalAlignment.Center});bar.Children.Add(a);bar.Children.Add(new TextBlock{Text="B",VerticalAlignment=VerticalAlignment.Center});bar.Children.Add(b);bar.Children.Add(floor);
            var showA=new CheckBox{Content="显示 A",IsChecked=true,Margin=new Thickness(5)};var showB=new CheckBox{Content="显示 B",IsChecked=true,Margin=new Thickness(5)};bar.Children.Add(showA);bar.Children.Add(showB);
            var onlyChanges=new CheckBox{Content="只看差异",IsChecked=differencesOnly,Margin=new Thickness(5)};bar.Children.Add(onlyChanges);
            WorkflowWindows.ViewButton(bar,window);
            var note=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};top.Children.Add(note);var canvas=new Canvas{Background=Brushes.White,ClipToBounds=true};root.Children.Add(canvas);
            Action draw=()=>{
                canvas.Children.Clear();var ca=a.SelectedItem as SlicingCandidatePreview;var cb=b.SelectedItem as SlicingCandidatePreview;if(ca==null||cb==null)return;
                note.Text=ComparisonCostDifference(ca,cb);
                string selectedFloor=(floor.SelectedItem as Tuple<string,string>)?.Item1;
                var ga=(ca.Geometry??new List<SlicingGeometryRow>()).Where(g=>g.Floor==selectedFloor).ToList();var gb=(cb.Geometry??new List<SlicingGeometryRow>()).Where(g=>g.Floor==selectedFloor).ToList();var all=ga.Concat(gb).Where(g=>g.Points!=null&&g.Points.Length>=4&&g.Points.Length%2==0&&g.Points.All(StructuralLayoutWorkflow.Finite)).ToList();
                if(all.Count==0){note.Text+="\n本层没有可显示轮廓；旧记录可能未保存几何。";return;}
                double x0=all.Min(g=>g.Points.Where((v,i)=>i%2==0).Min()),x1=all.Max(g=>g.Points.Where((v,i)=>i%2==0).Max()),y0=all.Min(g=>g.Points.Where((v,i)=>i%2==1).Min()),y1=all.Max(g=>g.Points.Where((v,i)=>i%2==1).Max());double scale=Math.Max(.00001,Math.Min(Math.Max(1,canvas.ActualWidth-40)/Math.Max(1,x1-x0),Math.Max(1,canvas.ActualHeight-40)/Math.Max(1,y1-y0)));
                Action<List<SlicingGeometryRow>,Brush,bool> paint=(rows,color,dashed)=>{foreach(var g in rows.Where(all.Contains)){var line=new System.Windows.Shapes.Polyline{Stroke=color,StrokeThickness=2};if(dashed)line.StrokeDashArray=new DoubleCollection{4,3};for(int i=0;i<g.Points.Length;i+=2)line.Points.Add(new Point(20+(g.Points[i]-x0)*scale,20+(y1-g.Points[i+1])*scale));if(g.Kind=="楼板")line.Points.Add(line.Points[0]);line.ToolTip=g.Kind+" / "+g.Id;canvas.Children.Add(line);}};
                if(onlyChanges.IsChecked==true)
                {
                    var changedA=UnmatchedGeometry(ga,gb);var changedB=UnmatchedGeometry(gb,ga);
                    ga=changedA;gb=changedB;
                    if(ga.Count+gb.Count==0)note.Text+="\n本层两方案的板体外形相同。";
                }
                if(showA.IsChecked==true)paint(ga,Brushes.RoyalBlue,false);if(showB.IsChecked==true)paint(gb,Brushes.DarkOrange,true);
            };
            a.SelectionChanged+=(s,e)=>draw();b.SelectionChanged+=(s,e)=>draw();floor.SelectionChanged+=(s,e)=>draw();showA.Click+=(s,e)=>draw();showB.Click+=(s,e)=>draw();onlyChanges.Click+=(s,e)=>draw();canvas.SizeChanged+=(s,e)=>draw();window.Loaded+=(s,e)=>draw();return window;
        }
        private void ClearAppliedComponents()
        {
            if(_isGenerating||doc==null||ui==null)return;
            var data=_lastPipeline?.LastSchemeData;
            if(!_applied||data==null||string.IsNullOrEmpty(_appliedModelToken)){txtState.Text="只能清理本窗口本次应用且未变化的划分对象；不能按当前视图批量删除，也不提供原模型恢复。";return;}
            try
            {
                if(_appliedModelToken!=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc)))throw new InvalidOperationException("模型已变化，不能自动清理；请使用宿主的对象管理核对。");
                var known=new HashSet<string>(data.ElementsWithView.Select(t=>t.Item1.UniqueId));
                var targets=data.ElementsWithView.Select(t=>doc.GetViewByUniqueId(t.Item2)).Where(v=>v!=null).GroupBy(v=>v.UniqueId).Select(g=>g.First()).SelectMany(v=>doc.GetElements(v)).Where(e=>known.Contains(e.UniqueId)).GroupBy(e=>e.UniqueId).Select(g=>g.First()).ToList();
                if(targets.Count==0){txtState.Text="没有找到本次生成对象，未执行清理。";return;}
                if(MessageBox.Show(this,"将删除本次划分生成的 "+targets.Count+" 个对象。不会恢复划分前的模型，也不清理后续另行生成的节点。请确认已备份工程。是否继续？","清理本次划分对象",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
                ui.RunInMainThread(()=>{try{if(_appliedModelToken!=StructuralLayoutWorkflow.InputFingerprint(StructuralLayoutHost.Capture(doc)))throw new InvalidOperationException("模型已改变，清理取消。");using(new Transaction("清理本次划分对象")){bool previous=TransManager.TransClose;try{TransManager.TransClose=true;foreach(var item in targets)doc.RemoveElement(item);}finally{TransManager.TransClose=previous;}}StructuralLayoutHost.Invalidate(doc);InvalidateCandidates();_applied=false;_lastPipeline=null;_appliedModelToken=null;UpdateClearAction();txtState.Text="已清理本次划分对象，未恢复原模型。";ui.RedrawAllViews();}catch(Exception ex){txtState.Text="清理失败："+ex.Message;}});
            }catch(Exception ex){txtState.Text=ex.Message;}
        }
    }
}
