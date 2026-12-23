using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public partial class PlugIn_SlicingPanel
    {
        internal static bool HasVolume(SlicingGeometryRow g){if(g?.Kind=="墙板"&&g.Points?.Length>4&&g.Bottom?.Length==2&&g.Top?.Length==2)g.Points=g.Points.Take(4).ToArray();return g!=null&&g.Points!=null&&g.Points.Length>=4&&g.Points.Length%2==0&&g.Bottom!=null&&g.Top!=null&&g.Bottom.Length==g.Points.Length/2&&g.Top.Length==g.Bottom.Length&&g.Points.Concat(g.Bottom).Concat(g.Top).All(StructuralLayoutWorkflow.Finite)&&g.Top.Where((z,i)=>z<=g.Bottom[i]).Count()==0&&g.Thickness>0&&StructuralLayoutWorkflow.Finite(g.Thickness);}
        internal static MeshGeometry3D VolumeMesh(SlicingGeometryRow g,Point3D origin)
        {
            var mesh=new MeshGeometry3D();if(!HasVolume(g))return mesh;
            var xy=new List<Point>();var bot=g.Bottom.ToList();var top=g.Top.ToList();
            for(int i=0;i<g.Points.Length;i+=2)xy.Add(new Point(g.Points[i],g.Points[i+1]));
            if(g.Kind=="墙板")
            {
                var d=xy[1]-xy[0];if(d.Length<.001)return mesh;double nx=-d.Y/d.Length*g.Thickness/2,ny=d.X/d.Length*g.Thickness/2;var a=xy[0];var b=xy[1];
                if(g.WallSection?.Length>=3&&g.WallSection.All(p=>p?.Length==2&&p.All(StructuralLayoutWorkflow.Finite)))
                    return ConstructionSectionPreview.ExtrudedSectionMesh(g.WallSection.Select(p=>new Point(p[0],p[1])).ToList(),(p,end)=>{
                        var at=end?b:a;
                        return new Point3D(at.X+nx*2*p.X/g.Thickness-origin.X,at.Y+ny*2*p.X/g.Thickness-origin.Y,p.Y-origin.Z);
                    });
                xy=new List<Point>{new Point(a.X+nx,a.Y+ny),new Point(b.X+nx,b.Y+ny),new Point(b.X-nx,b.Y-ny),new Point(a.X-nx,a.Y-ny)};
                bot=new List<double>{g.Bottom[0],g.Bottom[1],g.Bottom[1],g.Bottom[0]};top=new List<double>{g.Top[0],g.Top[1],g.Top[1],g.Top[0]};
            }
            int n=xy.Count;if(n<3)return mesh;
            for(int layer=0;layer<2;layer++)for(int i=0;i<n;i++)mesh.Positions.Add(new Point3D(xy[i].X-origin.X,xy[i].Y-origin.Y,(layer==0?bot[i]:top[i])-origin.Z));
            Action<int,int,int> tri=(a,b,c)=>{mesh.TriangleIndices.Add(a);mesh.TriangleIndices.Add(b);mesh.TriangleIndices.Add(c);};
            for(int i=1;i<n-1;i++){tri(0,i+1,i);tri(n,n+i,n+i+1);}for(int i=0;i<n;i++){int j=(i+1)%n;tri(i,j,n+j);tri(i,n+j,n+i);}mesh.Freeze();return mesh;
        }
        private static decimal? DisplayedComparisonCost(SlicingCandidatePreview candidate)
        {
            if(candidate.ComparisonCostRmb is double value&&StructuralLayoutWorkflow.Finite(value))return Math.Round((decimal)value,2,MidpointRounding.AwayFromZero);
            return decimal.TryParse(candidate.Amount,NumberStyles.Number,CultureInfo.CurrentCulture,out decimal amount)?amount:(decimal?)null;
        }
        internal static string ComparisonCostDifference(SlicingCandidatePreview a,SlicingCandidatePreview b)
        {
            bool partialA=(string)a.ComparisonQuote?["state"]=="partial";
            bool partialB=(string)b.ComparisonQuote?["state"]=="partial";
            if(partialA||partialB)
            {
                var fields=new[]{"scope","missing","unpriced_items","reference_rows"};
                if(!partialA||!partialB||fields.Any(field=>!JToken.DeepEquals(a.ComparisonQuote[field],b.ComparisonQuote[field])))
                    return "计价范围不同，费用差额待比较";
            }
            var delta=DisplayedComparisonCost(b)-DisplayedComparisonCost(a);
            if(a==b||!delta.HasValue)return "费用差额待比较";
            if(partialA)return delta.Value==0?"两方案已计价小计相同":
                $"已计价小计 B 比 A {(delta.Value>0?"高":"低")} {Math.Abs(delta.Value):N2} 元";
            if(delta.Value==0)return "两方案同价（价差 0.00 元）";
            return $"方案 B 比 A {(delta.Value>0?"高":"低")} {Math.Abs(delta.Value):N2} 元";
        }
        internal static List<SlicingGeometryRow> UnmatchedGeometry(IEnumerable<SlicingGeometryRow> rows,IEnumerable<SlicingGeometryRow> other)
        {
            var remaining=other.GroupBy(GeometryKey).ToDictionary(g=>g.Key,g=>g.Count());
            var differences=new List<SlicingGeometryRow>();
            foreach(var row in rows)
            {
                string key=GeometryKey(row);
                if(remaining.TryGetValue(key,out int count)&&count>0)remaining[key]=count-1;
                else differences.Add(row);
            }
            return differences;
        }
        internal static string SlabChangeText(SlicingSlabLayout a,SlicingSlabLayout b)
        {
            if(a==null||b==null)return "板体范围有变化";
            if(!string.Equals(a.WidthAxis,b.WidthAxis,StringComparison.OrdinalIgnoreCase))return "划分方向变化";
            if(a.WidthsMm.Length!=b.WidthsMm.Length)return "板块数量变化";
            if(a.CutPositionsMm==null||b.CutPositionsMm==null||a.CutPositionsMm.Length!=b.CutPositionsMm.Length)return "板宽变化";
            var offsets=a.CutPositionsMm.Zip(b.CutPositionsMm,(x,y)=>Math.Round(y-x,3)).ToArray();
            var changed=Enumerable.Range(0,offsets.Length).Where(i=>offsets[i]!=0).ToArray();
            if(changed.Length==1)return $"第 {changed[0]+1} 道拼缝移动 {Math.Abs(offsets[changed[0]]):0.###} mm";
            return changed.Length>1?$"{changed.Length} 道拼缝位置变化":"板宽变化";
        }
        private static bool SameSlabLayout(SlicingSlabLayout a,SlicingSlabLayout b)
        {
            return a!=null&&b!=null&&string.Equals(a.WidthAxis,b.WidthAxis,StringComparison.OrdinalIgnoreCase)
                &&a.WidthsMm.Select(x=>Math.Round(x,3)).SequenceEqual(b.WidthsMm.Select(x=>Math.Round(x,3)))
                &&(a.CutPositionsMm??Array.Empty<double>()).Select(x=>Math.Round(x,3))
                    .SequenceEqual((b.CutPositionsMm??Array.Empty<double>()).Select(x=>Math.Round(x,3)));
        }
        private static string FloorLabel(string name)=>int.TryParse(name,out _)?name+" 层":name;

        private Window BuildThreeDimensionalComparison()
        {
            var selected=gridCostSchemes.SelectedItem as SlicingCandidatePreview;
            Window window=null;
            window=CreateThreeDimensionalComparison(_pendingSchemes,selected,
                (a,b,floor,differencesOnly)=>WorkflowWindows.ShowChild(window,BuildGeometryComparison(a,b,floor,differencesOnly)));
            if(IsVisible)window.Owner=this;
            return window;
        }
        internal static Window CreateThreeDimensionalComparison(IReadOnlyList<SlicingCandidatePreview> candidates,SlicingCandidatePreview selected,
            Action<SlicingCandidatePreview,SlicingCandidatePreview,string,bool> showPlan)
        {
            var window=new Window{Title="划分方案对比",Width=1280,Height=820,MinWidth=950,MinHeight=660,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            WorkflowUi.Apply(window);
            var panelA=Brushes.RoyalBlue;var panelB=Brushes.DarkOrange;
            var textA=Brushes.MidnightBlue;var textB=Brushes.SaddleBrown;
            var root=new DockPanel{Margin=new Thickness(16),Background=Brushes.White};window.Content=root;
            var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            var toolbar=new WrapPanel();header.Children.Add(toolbar);
            var first=new ComboBox{ItemsSource=candidates,DisplayMemberPath="Name",SelectedIndex=0,Width=170,Margin=new Thickness(4)};
            var second=new ComboBox{ItemsSource=candidates,DisplayMemberPath="Name",SelectedIndex=Math.Min(1,candidates.Count-1),Width=170,Margin=new Thickness(4)};
            if(selected!=null&&candidates.Skip(1).Contains(selected))second.SelectedItem=selected;
            toolbar.Children.Add(new TextBlock{Text="方案 A",Foreground=textA,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});toolbar.Children.Add(first);
            toolbar.Children.Add(new TextBlock{Text="方案 B",Foreground=textB,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)});toolbar.Children.Add(second);
            var floorOptions=candidates.SelectMany(c=>c.Geometry??new List<SlicingGeometryRow>()).Where(g=>g!=null&&!string.IsNullOrWhiteSpace(g.Floor))
                .GroupBy(g=>g.Floor).OrderBy(g=>g.SelectMany(row=>row.Bottom??Array.Empty<double>()).DefaultIfEmpty(0).Min())
                .Select(g=>Tuple.Create(g.Key,FloorLabel(g.First().FloorName??g.Key))).ToList();
            var floors=new[]{Tuple.Create("","整栋")}.Concat(floorOptions).ToList();
            var floor=new ComboBox{ItemsSource=floors,DisplayMemberPath="Item2",SelectedValuePath="Item1",SelectedIndex=0,Width=100,Margin=new Thickness(8,4,4,4)};toolbar.Children.Add(floor);
            var diff=new CheckBox{Content="只看差异",Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Center};toolbar.Children.Add(diff);
            var flat=new Button{Content="二维叠加",Margin=new Thickness(4)};toolbar.Children.Add(flat);
            var reset=new Button{Content="恢复视角",Margin=new Thickness(4)};toolbar.Children.Add(reset);
            WorkflowWindows.ViewButton(toolbar,window);

            var cost=new TextBlock{FontSize=20,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,5)};
            var overview=new StackPanel();overview.Children.Add(cost);
            var floorChanges=new WrapPanel();overview.Children.Add(floorChanges);
            var slabChanges=new StackPanel();
            overview.Children.Add(new ScrollViewer{Content=slabChanges,MaxHeight=120,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            header.Children.Add(new Border{Child=overview,Background=Brushes.AliceBlue,CornerRadius=new CornerRadius(8),Padding=new Thickness(12,9,12,9),Margin=new Thickness(0,8,0,8)});
            header.Children.Add(new TextBlock{Text="灰色为相同板体，蓝色为 A 的变化，橙色为 B 的变化。拖动同步旋转，滚轮缩放。预览省略洞口和节点细节。",
                Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,0,2,8)});

            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition());root.Children.Add(body);
            var views=new List<Viewport3D>();double yaw=.8,pitch=.55,zoom=1,extent=1000;Point? drag=null;
            Action camera=()=>{var d=new Vector3D(Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(yaw)*Math.Cos(pitch),Math.Sin(pitch));foreach(var v in views){double aspect=v.ActualHeight>1?v.ActualWidth/v.ActualHeight:1;v.Camera=new OrthographicCamera(new Point3D(d.X*extent*3,d.Y*extent*3,d.Z*extent*3),-d,new Vector3D(0,0,1),extent*zoom*1.65*Math.Max(1,aspect)){NearPlaneDistance=.01,FarPlaneDistance=extent*15};}};
            Action draw=()=>{
                var a=first.SelectedItem as SlicingCandidatePreview;var b=second.SelectedItem as SlicingCandidatePreview;
                if(a==null||b==null)return;
                string floorId=(floor.SelectedItem as Tuple<string,string>)?.Item1??"";
                var allA=(a.Geometry??new List<SlicingGeometryRow>()).Where(HasVolume).ToList();
                var allB=(b.Geometry??new List<SlicingGeometryRow>()).Where(HasVolume).ToList();
                var changedA=UnmatchedGeometry(allA,allB);var changedB=UnmatchedGeometry(allB,allA);
                cost.Text=candidates.Count==1?"当前只有一个可查看方案":ComparisonCostDifference(a,b);
                DrawLayoutDifferences(floorChanges,slabChanges,floorOptions,floorId,changedA,changedB,a,b,
                    id=>floor.SelectedValue=id,textA,textB,allA.Count>0&&allB.Count>0);
                Func<SlicingGeometryRow,bool> inScope=g=>floorId.Length==0||g.Floor==floorId;
                var shownA=allA.Where(inScope).ToList();var shownB=allB.Where(inScope).ToList();
                var frame=shownA.Concat(shownB).ToList();Point3D origin=new Point3D();
                if(frame.Count>0)
                {
                    double xmin=frame.Min(g=>g.Points.Where((v,i)=>i%2==0).Min()),xmax=frame.Max(g=>g.Points.Where((v,i)=>i%2==0).Max());
                    double ymin=frame.Min(g=>g.Points.Where((v,i)=>i%2==1).Min()),ymax=frame.Max(g=>g.Points.Where((v,i)=>i%2==1).Max());
                    double zmin=frame.Min(g=>g.Bottom.Min()),zmax=frame.Max(g=>g.Top.Max());
                    origin=new Point3D((xmin+xmax)/2,(ymin+ymax)/2,(zmin+zmax)/2);
                    extent=Math.Max(1,Math.Max(xmax-xmin,Math.Max(ymax-ymin,zmax-zmin))+frame.Max(g=>g.Thickness));
                }
                body.Children.Clear();views.Clear();
                var left=ComparisonView(a,"A",shownA,changedA,panelA,textA,origin,diff.IsChecked==true,views,camera);
                body.Children.Add(left);
                if(a!=b)
                {
                    var right=ComparisonView(b,"B",shownB,changedB,panelB,textB,origin,diff.IsChecked==true,views,camera);
                    Grid.SetColumn(right,1);body.Children.Add(right);
                }
                else Grid.SetColumnSpan(left,2);
                camera();
            };
            body.MouseLeftButtonDown+=(s,e)=>{drag=e.GetPosition(body);body.CaptureMouse();};body.MouseMove+=(s,e)=>{if(!drag.HasValue||e.LeftButton!=MouseButtonState.Pressed)return;var p=e.GetPosition(body);yaw+=(p.X-drag.Value.X)*.008;pitch=Math.Max(-1.4,Math.Min(1.4,pitch+(p.Y-drag.Value.Y)*.008));drag=p;camera();};body.MouseLeftButtonUp+=(s,e)=>{drag=null;body.ReleaseMouseCapture();};body.LostMouseCapture+=(s,e)=>drag=null;body.MouseWheel+=(s,e)=>{zoom=Math.Max(.15,Math.Min(8,zoom*(e.Delta>0?.85:1/.85)));camera();e.Handled=true;};
            bool changing=false;
            Action<ComboBox,ComboBox,SelectionChangedEventArgs> change=(current,other,e)=>{
                if(changing)return;
                changing=true;
                try
                {
                    if(candidates.Count>1&&ReferenceEquals(current.SelectedItem,other.SelectedItem))
                        other.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:candidates.First(c=>!ReferenceEquals(c,current.SelectedItem));
                    draw();
                }
                finally{changing=false;}
            };
            first.SelectionChanged+=(s,e)=>change(first,second,e);second.SelectionChanged+=(s,e)=>change(second,first,e);
            floor.SelectionChanged+=(s,e)=>draw();diff.Click+=(s,e)=>draw();reset.Click+=(s,e)=>{yaw=.8;pitch=.55;zoom=1;camera();};
            flat.IsEnabled=floorOptions.Count>0&&showPlan!=null;
            flat.Click+=(s,e)=>showPlan((SlicingCandidatePreview)first.SelectedItem,(SlicingCandidatePreview)second.SelectedItem,
                (floor.SelectedItem as Tuple<string,string>)?.Item1,diff.IsChecked==true);
            second.IsEnabled=candidates.Count>1;diff.IsEnabled=candidates.Count>1;draw();return window;
        }

        private static void DrawLayoutDifferences(WrapPanel floorChanges,StackPanel slabChanges,List<Tuple<string,string>> floors,string floorId,
            List<SlicingGeometryRow> changedA,List<SlicingGeometryRow> changedB,SlicingCandidatePreview a,SlicingCandidatePreview b,
            Action<string> selectFloor,Brush textA,Brush textB,bool haveGeometry)
        {
            floorChanges.Children.Clear();slabChanges.Children.Clear();
            if(a==b||!haveGeometry)
            {
                floorChanges.Children.Add(new TextBlock{Text=a==b?"按楼层查看板体":"几何数据不足，无法比较两方案的板体位置。"});
                return;
            }
            var changes=changedA.Concat(changedB).ToLookup(g=>g.Floor);
            foreach(var floor in floors.Where(f=>changes.Contains(f.Item1)))
            {
                string types=string.Join("、",changes[floor.Item1].Select(g=>g.Kind).Distinct().OrderBy(k=>k));
                var button=new Button{Content=$"{floor.Item2}（{types}变化）",Margin=new Thickness(0,0,6,5),Padding=new Thickness(8,3,8,3)};
                if(floor.Item1==floorId)WorkflowUi.Primary(button);
                button.Click+=(s,e)=>selectFloor(floor.Item1);floorChanges.Children.Add(button);
            }
            if(floorChanges.Children.Count==0)
            {
                floorChanges.Children.Add(new TextBlock{Text="两方案的板体外形和位置相同"});return;
            }
            if(floorId.Length>0&&!changes.Contains(floorId))
            {
                slabChanges.Children.Add(new TextBlock{Text="所选楼层的板体外形和位置相同。",Margin=new Thickness(0,2,0,0)});return;
            }
            var layoutA=(a.SlabLayouts??new List<SlicingSlabLayout>()).Where(x=>x?.WidthsMm?.Length>0).ToLookup(x=>x.FloorId);
            var layoutB=(b.SlabLayouts??new List<SlicingSlabLayout>()).Where(x=>x?.WidthsMm?.Length>0).ToLookup(x=>x.FloorId);
            foreach(var floor in floors.Where(f=>changes.Contains(f.Item1)&&(floorId.Length==0||floorId==f.Item1)))
            {
                var ids=layoutA[floor.Item1].Concat(layoutB[floor.Item1]).Select(x=>x.SourceId).Distinct().OrderBy(id=>id,StringComparer.Ordinal).ToList();
                for(int index=0;index<ids.Count;index++)
                {
                    string id=ids[index];
                    var slabA=layoutA[floor.Item1].FirstOrDefault(x=>x.SourceId==id);
                    var slabB=layoutB[floor.Item1].FirstOrDefault(x=>x.SourceId==id);
                    if(SameSlabLayout(slabA,slabB))continue;
                    string label=floor.Item2+"楼板"+(ids.Count>1?$" {index+1}":"");
                    slabChanges.Children.Add(new TextBlock{Text=$"{label}  {SlabChangeText(slabA,slabB)}",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,5,0,1)});
                    var widths=new WrapPanel();
                    widths.Children.Add(new TextBlock{Text="A   "+SlabWidths(slabA),Foreground=textA,Margin=new Thickness(0,0,18,0)});
                    widths.Children.Add(new TextBlock{Text="B   "+SlabWidths(slabB),Foreground=textB});
                    slabChanges.Children.Add(widths);
                }
            }
        }
        private static string SlabWidths(SlicingSlabLayout layout)=>layout==null?"—":string.Join(" / ",layout.WidthsMm.Select(w=>w.ToString("0.###")))+" mm";

        private static Border ComparisonView(SlicingCandidatePreview candidate,string side,List<SlicingGeometryRow> rows,List<SlicingGeometryRow> changes,
            Brush highlight,Brush textColor,Point3D origin,bool differencesOnly,List<Viewport3D> views,Action camera)
        {
            var result=new DockPanel();var heading=new StackPanel{Margin=new Thickness(12,10,12,4)};DockPanel.SetDock(heading,Dock.Top);result.Children.Add(heading);
            heading.Children.Add(new TextBlock{Text=$"{side}  {candidate.Name}",Foreground=textColor,FontWeight=FontWeights.SemiBold,FontSize=17,TextWrapping=TextWrapping.Wrap});
            var metrics=new List<string>();
            var amount=DisplayedComparisonCost(candidate);
            string costLabel=(string)candidate.ComparisonQuote?["state"]=="partial"?"已计价小计":
                candidate.ComparisonEstimate?"含税估算":"比较费用";
            metrics.Add(amount.HasValue?$"{costLabel} {amount.Value:N2} 元":"费用待核对");
            int? trips=candidate.ComparisonTrips??(candidate.ResourceEstimate?.Feasible==true?(int?)candidate.ResourceEstimate.Trips:null);
            if(trips.HasValue)metrics.Add($"{trips.Value} 车次");
            if(candidate.ComparisonTypeCount.HasValue)metrics.Add($"{candidate.ComparisonTypeCount.Value} 种类型");
            if(candidate.ComparisonWallSeamMm.HasValue)metrics.Add($"竖缝 {candidate.ComparisonWallSeamMm.Value/1000:0.###} m");
            heading.Children.Add(new TextBlock{Text=string.Join("，",metrics),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)});
            var unmatched=new HashSet<SlicingGeometryRow>(changes);var shownChanges=rows.Where(unmatched.Contains).ToList();
            string count=rows.Count==0?"所选楼层没有可显示的板体":$"{rows.Count(g=>g.Kind=="墙板")} 块墙板，{rows.Count(g=>g.Kind=="楼板")} 块楼板";
            if(shownChanges.Count>0)count+="，变化 "+string.Join("、",shownChanges.GroupBy(g=>g.Kind).OrderBy(g=>g.Key).Select(g=>$"{g.Count()} 块{g.Key}"));
            heading.Children.Add(new TextBlock{Text=count,Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap});
            if(rows.Count==0||differencesOnly&&shownChanges.Count==0)
                result.Children.Add(new TextBlock{Text=rows.Count==0?"暂无三维预览":"所选范围无差异板体",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.SlateGray});
            else
            {
                var v=new Viewport3D();views.Add(v);result.Children.Add(v);v.SizeChanged+=(s,e)=>camera();
                var group=new Model3DGroup();group.Children.Add(new AmbientLight(Color.FromRgb(160,160,160)));group.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-1,-1,-2)));
                var shared=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(180,190,200)));var different=new DiffuseMaterial(highlight);
                foreach(var row in differencesOnly?shownChanges:rows)
                {
                    var material=unmatched.Contains(row)?different:shared;
                    group.Children.Add(new GeometryModel3D(VolumeMesh(row,origin),material){BackMaterial=material});
                }
                v.Children.Add(new ModelVisual3D{Content=group});
            }
            return new Border{Child=result,Margin=new Thickness(3),Background=Brushes.WhiteSmoke,BorderBrush=Brushes.LightGray,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8)};
        }
    }
}
