using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;

namespace Axisnetextr
{
    public sealed class SlicingFloorConstruction
    {
        public double ElevationMm { get; set; }
        public double LapWidthMm { get; set; } = 100;
        public double LapDepthMm { get; set; } = 150;
        public double ParapetHeightMm { get; set; } = 600;
        public double ThicknessMm { get; set; } = 200;
        public double HeightMm { get; set; } = 3000;
        public bool IsGround { get; set; }
        public bool OverrideRabbets { get; set; }
        public double RabbetTopWidth { get; set; } = 50;
        public double RabbetBottomWidth { get; set; } = 30;
        public double RabbetDepth { get; set; } = 30;
        public double BottomRabbetTopWidth { get; set; } = 50;
        public double BottomRabbetBottomWidth { get; set; } = 30;
        public double BottomRabbetDepth { get; set; } = 30;
        public string Label { get; set; }
        public SlicingFloorConstruction Copy() { return (SlicingFloorConstruction)MemberwiseClone(); }
        public void Validate()
        {
            if(new[]{LapWidthMm,LapDepthMm,ParapetHeightMm}.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||v<=0))
                throw new InvalidOperationException("构造尺寸必须为有限的正数。");
            if(LapDepthMm>=HeightMm)throw new InvalidOperationException("搭接深度不能大于或等于层高。");
            if(LapWidthMm>=ThicknessMm)throw new InvalidOperationException("搭接宽度不能大于或等于墙厚。");
            if(OverrideRabbets)
            {
                if(new[]{RabbetTopWidth,RabbetBottomWidth,RabbetDepth,BottomRabbetTopWidth,BottomRabbetBottomWidth,BottomRabbetDepth}.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||v<=0))throw new InvalidOperationException("企口尺寸必须为有限的正数。");
                if(Math.Max(RabbetTopWidth,RabbetBottomWidth)+LapWidthMm>=ThicknessMm||Math.Max(BottomRabbetTopWidth,BottomRabbetBottomWidth)>=ThicknessMm)throw new InvalidOperationException("企口与搭接尺寸超出墙厚，请减小尺寸。");
                if(RabbetDepth>=HeightMm||BottomRabbetDepth>=HeightMm)throw new InvalidOperationException("企口高度不能大于或等于墙高。");
            }
        }
    }

    public sealed class SlicingConstructionWindow : Window
    {
        public List<SlicingFloorConstruction> Floors { get; private set; }
        private readonly ListBox floorList = new ListBox { DisplayMemberPath="Label", BorderThickness=new Thickness(0) };
        private readonly TextBox width = new TextBox(), depth = new TextBox(), parapet = new TextBox();
        private readonly CheckBox overrideRabbets=new CheckBox{Content="本层统一企口尺寸"};
        private readonly Dictionary<string,TextBox> rabbetFields=new Dictionary<string,TextBox>();
        private readonly TextBlock error = new TextBlock { Foreground=Brushes.Firebrick, TextWrapping=TextWrapping.Wrap };
        private readonly TextBlock rules = new TextBlock { TextWrapping=TextWrapping.Wrap, LineHeight=23 };
        private readonly ComboBox kind = new ComboBox { ItemsSource=new[]{"外墙（有上层墙）","外墙（屋面收口）","内墙"}, SelectedIndex=0 };
        private readonly ConstructionSectionPreview preview = new ConstructionSectionPreview();
        private SlicingFloorConstruction current;
        private bool loading;
        public SlicingConstructionWindow(IEnumerable<SlicingFloorConstruction> floors)
        {
            Floors=floors.Select(f=>f.Copy()).ToList();
            Title="逐层构造设置";Width=960;Height=670;MinWidth=820;MinHeight=600;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=new SolidColorBrush(Color.FromRgb(241,245,249));
            FontFamily=new FontFamily("Microsoft YaHei");FontSize=13;
            Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Axisnetextr;component/EconomicsTheme.xaml",UriKind.Relative)});
            WorkflowUi.Apply(this);
            var root=new Grid{Margin=new Thickness(16),Background=Background};Content=root;
            root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});root.RowDefinitions.Add(new RowDefinition());root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var title=new StackPanel{Margin=new Thickness(0,0,0,16)};
            title.Children.Add(new TextBlock{Text="逐层构造",FontSize=25,FontWeight=FontWeights.SemiBold});
            title.Children.Add(new TextBlock{Text="选择楼层，调整尺寸；构造按实际上下层关系自动启用。",Foreground=Brushes.SlateGray,Margin=new Thickness(0,6,0,0)});root.Children.Add(title);
            var body=new Grid();Grid.SetRow(body,1);root.Children.Add(body);
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(165)});body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(225)});
            floorList.ItemsSource=Floors;body.Children.Add(Card(floorList,0));
            var visual=new Grid();visual.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});visual.RowDefinitions.Add(new RowDefinition());visual.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            visual.Children.Add(kind);Grid.SetRow(preview,1);visual.Children.Add(preview);
            var controls=new StackPanel{Orientation=Orientation.Horizontal};
            foreach(var label in new[]{"等轴测","正视","放大","缩小"}){var b=new Button{Content=label,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,6,4,0)};b.Click+=(s,e)=>preview.ChangeView((string)((Button)s).Content);controls.Children.Add(b);}
            Grid.SetRow(controls,2);visual.Children.Add(controls);body.Children.Add(Card(visual,1));
            var edit=new StackPanel();edit.Children.Add(new TextBlock{Text="本层尺寸（mm）",FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,16)});
            AddField(edit,"内侧搭接宽度",width);AddField(edit,"搭接深度 / 内墙降高",depth);AddField(edit,"屋面女儿墙高度",parapet);
            edit.Children.Add(new TextBlock{Text="女儿墙高度仅用于本层无上层墙的外墙。",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray,Margin=new Thickness(0,4,0,12)});
            var rabbets=new StackPanel();rabbets.Children.Add(overrideRabbets);
            string[] keys={"RabbetTopWidth","RabbetBottomWidth","RabbetDepth","BottomRabbetTopWidth","BottomRabbetBottomWidth","BottomRabbetDepth"};
            string[] labels={"顶部梯形上宽","顶部梯形下宽","顶部梯形深度","底部梯形上宽","底部梯形下宽","底部梯形深度"};
            for(int i=0;i<keys.Length;i++){var box=new TextBox();rabbetFields.Add(keys[i],box);AddField(rabbets,labels[i],box);box.TextChanged+=(s,e)=>{if(loading)return;overrideRabbets.IsChecked=true;if(ReadCurrent())Draw();};}
            rabbets.Children.Add(new TextBlock{Text="修改即采用本层尺寸；取消勾选可保留原墙尺寸。",TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray});
            edit.Children.Add(new Expander{Header="外侧企口尺寸（mm）",Content=rabbets,Margin=new Thickness(0,0,0,12)});
            overrideRabbets.Click+=(s,e)=>{if(ReadCurrent())Draw();};
            var copy=new Button{Content="复制尺寸到所有楼层",Margin=new Thickness(0,0,0,12)};copy.Click+=(s,e)=>{if(!ReadCurrent())return;foreach(var f in Floors){f.LapWidthMm=current.LapWidthMm;f.LapDepthMm=current.LapDepthMm;f.ParapetHeightMm=current.ParapetHeightMm;f.OverrideRabbets=current.OverrideRabbets;foreach(var key in rabbetFields.Keys)typeof(SlicingFloorConstruction).GetProperty(key).SetValue(f,typeof(SlicingFloorConstruction).GetProperty(key).GetValue(current));}error.Text="已复制；保存时将检查所有楼层。";};edit.Children.Add(copy);
            edit.Children.Add(rules);edit.Children.Add(error);body.Children.Add(Card(new ScrollViewer{Content=edit,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},2));
            var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};Grid.SetRow(footer,2);root.Children.Add(footer);
            WorkflowWindows.ViewButton(footer,this);
            var cancel=new Button{Content="取消"};cancel.Click+=(s,e)=>Close();footer.Children.Add(cancel);
            var save=new Button{Content="保存构造设置",Style=(Style)FindResource("EconomicsPrimary")};footer.Children.Add(save);
            save.Click+=(s,e)=>{if(!ReadCurrent())return;try{foreach(var f in Floors)f.Validate();WorkflowWindows.Accept(this);}catch(Exception ex){error.Text=ex.Message;}};
            floorList.SelectionChanged+=(s,e)=>{if(loading)return;var next=floorList.SelectedItem as SlicingFloorConstruction;if(current!=null&&!ReadCurrent()){loading=true;floorList.SelectedItem=current;loading=false;return;}current=next;LoadCurrent();};
            foreach(var box in new[]{width,depth,parapet})box.TextChanged+=(s,e)=>{if(!loading&&ReadCurrent())Draw();};
            kind.SelectionChanged+=(s,e)=>Draw();
            floorList.SelectedIndex=0;
        }
        private static Border Card(UIElement child,int column){var b=new Border{Child=child,Background=Brushes.White,BorderBrush=new SolidColorBrush(Color.FromRgb(226,232,240)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(12),Margin=new Thickness(column==0?0:10,0,0,0)};Grid.SetColumn(b,column);return b;}
        private static void AddField(Panel panel,string label,TextBox box){panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,5)});box.Margin=new Thickness(0,0,0,12);panel.Children.Add(box);}
        private void LoadCurrent(){if(current==null)return;loading=true;width.Text=current.LapWidthMm.ToString(CultureInfo.CurrentCulture);depth.Text=current.LapDepthMm.ToString(CultureInfo.CurrentCulture);parapet.Text=current.ParapetHeightMm.ToString(CultureInfo.CurrentCulture);overrideRabbets.IsChecked=current.OverrideRabbets;foreach(var row in rabbetFields){row.Value.Text=Convert.ToString(typeof(SlicingFloorConstruction).GetProperty(row.Key).GetValue(current),CultureInfo.CurrentCulture);row.Value.IsEnabled=true;}loading=false;error.Text="";Draw();}
        private bool ReadCurrent()
        {
            if(current==null)return false;
            double w,d,h;if(!double.TryParse(width.Text,out w)||!double.TryParse(depth.Text,out d)||!double.TryParse(parapet.Text,out h)){error.Text="请填写完整的尺寸数值。";return false;}
            var draft=current.Copy();draft.LapWidthMm=w;draft.LapDepthMm=d;draft.ParapetHeightMm=h;
            draft.OverrideRabbets=overrideRabbets.IsChecked==true;
            if(draft.OverrideRabbets)foreach(var row in rabbetFields){double value;if(!double.TryParse(row.Value.Text,out value)){error.Text="请填写完整的企口尺寸。";return false;}typeof(SlicingFloorConstruction).GetProperty(row.Key).SetValue(draft,value);}
            try{draft.Validate();}catch(Exception ex){error.Text=ex.Message;return false;}
            current.LapWidthMm=w;current.LapDepthMm=d;current.ParapetHeightMm=h;current.OverrideRabbets=draft.OverrideRabbets;foreach(var key in rabbetFields.Keys)typeof(SlicingFloorConstruction).GetProperty(key).SetValue(current,typeof(SlicingFloorConstruction).GetProperty(key).GetValue(draft));error.Text="";return true;
        }
        private void Draw(){if(current==null)return;preview.Update(current,kind.SelectedIndex);rules.Text=kind.SelectedIndex==2?"内墙不设外墙凹槽、企口和女儿墙；新布置内墙按本层搭接深度降高。":(current.IsGround?"首层不设底部企口。":"非首层保留底部企口。")+(kind.SelectedIndex==1?"屋面以女儿墙替代顶部企口。":"有上层墙时设置顶部企口。");}
    }

    public sealed class ConstructionSectionPreview : Grid
    {
        private readonly Viewport3D viewport=new Viewport3D();
        private readonly Model3DGroup scene=new Model3DGroup();
        private readonly TextBlock caption=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray,Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false};
        private double yaw=-35,pitch=18,zoom=1,centerZ=1500,scale=4200;
        private Point? drag;
        public ConstructionSectionPreview()
        {
            Background=new SolidColorBrush(Color.FromRgb(248,250,252));ClipToBounds=true;MinHeight=260;
            RowDefinitions.Add(new RowDefinition());RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Children.Add(viewport);Grid.SetRow(caption,1);Children.Add(caption);viewport.Children.Add(new ModelVisual3D{Content=scene});
            viewport.SizeChanged+=(s,e)=>Camera();
            MouseLeftButtonDown+=(s,e)=>{drag=e.GetPosition(this);CaptureMouse();};MouseLeftButtonUp+=(s,e)=>{drag=null;ReleaseMouseCapture();};
            LostMouseCapture+=(s,e)=>drag=null;
            MouseMove+=(s,e)=>{if(!drag.HasValue)return;var p=e.GetPosition(this);yaw+=(p.X-drag.Value.X)*0.5;pitch=Math.Max(-70,Math.Min(70,pitch+(p.Y-drag.Value.Y)*0.4));drag=p;Camera();};
            MouseWheel+=(s,e)=>{zoom=Math.Max(0.4,Math.Min(3,zoom*(e.Delta>0?1.12:1/1.12)));Camera();e.Handled=true;};
        }
        public void ChangeView(string label){if(label=="正视"){yaw=0;pitch=0;zoom=1;}else if(label=="等轴测"){yaw=-35;pitch=18;zoom=1;}else zoom=Math.Max(0.4,Math.Min(3,zoom*(label=="放大"?1.15:1/1.15)));Camera();}
        private void Camera(){double y=yaw*Math.PI/180,p=pitch*Math.PI/180;var look=new Vector3D(Math.Cos(y)*Math.Cos(p),Math.Sin(y)*Math.Cos(p),Math.Sin(p));var center=new Point3D(0,0,centerZ);double aspect=viewport.ActualHeight>1?viewport.ActualWidth/viewport.ActualHeight:1;viewport.Camera=new OrthographicCamera(center+look*10000,-look,new Vector3D(0,0,1),scale*Math.Max(1,aspect)/zoom);}
        public void Update(SlicingFloorConstruction f,int kind)
        {
            scene.Children.Clear();scene.Children.Add(new AmbientLight(Color.FromRgb(170,180,195)));scene.Children.Add(new DirectionalLight(Colors.White,new Vector3D(-2,-3,-4)));
            double t=f.ThicknessMm,h=Math.Max(f.LapDepthMm+100,Math.Min(f.HeightMm,900)),top=h+(kind==1?f.ParapetHeightMm:0),len=1200;
            var poly=new List<Point>();
            // The extrusion follows EbWallPanel.CalSolid's right-side notch profile.
            poly.Add(new Point(0,0));
            if(kind!=2){poly.Add(new Point(0,h-f.LapDepthMm));poly.Add(new Point(f.LapWidthMm,h-f.LapDepthMm));poly.Add(new Point(f.LapWidthMm,top));}
            else poly.Add(new Point(0,h-f.LapDepthMm));
            if(kind==0){poly.Add(new Point(t-f.RabbetTopWidth,top));poly.Add(new Point(t-f.RabbetBottomWidth,top-f.RabbetDepth));poly.Add(new Point(t,top-f.RabbetDepth));}
            else poly.Add(new Point(t,kind==2?h-f.LapDepthMm:top));
            if(!f.IsGround&&kind!=2){poly.Add(new Point(t,-f.BottomRabbetDepth));poly.Add(new Point(t-f.BottomRabbetBottomWidth,-f.BottomRabbetDepth));poly.Add(new Point(t-f.BottomRabbetTopWidth,0));}
            else poly.Add(new Point(t,0));
            // Ear clipping keeps concave notch end faces out of the removed material.
            Extrude(poly,len,Color.FromRgb(100,149,207));
            centerZ=top/2;scale=Math.Max(top*1.35,2200);
            caption.Text="墙身缩短示意（拖动旋转，滚轮缩放）\n"+(kind==2?"内墙降高 "+f.LapDepthMm+" mm":"内侧搭接 "+f.LapWidthMm+" × "+f.LapDepthMm+" mm"+(kind==1?"\n女儿墙 "+f.ParapetHeightMm+" mm":"，外侧设企口"))+"\n采用本层最小墙厚；实际逐墙校验。";Camera();
        }
        private void Extrude(List<Point> poly,double length,Color color)
        {
            var mesh=ExtrudedSectionMesh(poly,(p,end)=>new Point3D(end?length/2:-length/2,p.X,p.Y));
            var mat=new DiffuseMaterial(new SolidColorBrush(color));scene.Children.Add(new GeometryModel3D(mesh,mat){BackMaterial=mat});
        }
        internal static MeshGeometry3D ExtrudedSectionMesh(List<Point> poly,Func<Point,bool,Point3D> position)
        {
            var mesh=new MeshGeometry3D();int n=poly.Count;
            foreach(bool end in new[]{false,true})foreach(var p in poly)mesh.Positions.Add(position(p,end));
            for(int i=0;i<n;i++){int j=(i+1)%n;Tri(mesh,i,j,j+n);Tri(mesh,i,j+n,i+n);}
            var indices=Enumerable.Range(0,n).ToList();double area=0;for(int i=0;i<n;i++){var a=poly[i];var b=poly[(i+1)%n];area+=a.X*b.Y-b.X*a.Y;}double sign=area>=0?1:-1;
            while(indices.Count>2){bool found=false;for(int i=0;i<indices.Count;i++){int a=indices[(i+indices.Count-1)%indices.Count],b=indices[i],c=indices[(i+1)%indices.Count];if(Cross(poly[a],poly[b],poly[c])*sign<=1e-8)continue;if(indices.Any(k=>k!=a&&k!=b&&k!=c&&Inside(poly[k],poly[a],poly[b],poly[c],sign)))continue;Tri(mesh,a,b,c);Tri(mesh,c+n,b+n,a+n);indices.RemoveAt(i);found=true;break;}if(!found)break;}
            mesh.Freeze();return mesh;
        }
        private static double Cross(Point a,Point b,Point c){return(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);}
        private static bool Inside(Point p,Point a,Point b,Point c,double s){return Cross(a,b,p)*s>=-1e-8&&Cross(b,c,p)*s>=-1e-8&&Cross(c,a,p)*s>=-1e-8;}
        private static void Tri(MeshGeometry3D m,int a,int b,int c)
        {
            // Independent face vertices prevent WPF from averaging normals across
            // sharp edges and making a planar wall end look rounded or dented.
            var pa=m.Positions[a];var pb=m.Positions[b];var pc=m.Positions[c];int start=m.Positions.Count;
            m.Positions.Add(pa);m.Positions.Add(pb);m.Positions.Add(pc);
            m.TriangleIndices.Add(start);m.TriangleIndices.Add(start+1);m.TriangleIndices.Add(start+2);
        }
    }

    public partial class PlugIn_SlicingPanel
    {
        private List<SlicingFloorConstruction> _floorConstruction=new List<SlicingFloorConstruction>();
        private void btnConstruction_Click(object sender,RoutedEventArgs e)
        {
            if(_isGenerating)return;
            if(doc==null){txtState.Text="请连接模型后设置实际楼层构造。";return;}
            HashSet<string> ids;string token,reason;
            if(!StructuralLayoutHost.TryGetSlicingInput(doc,chkDirectExistingModel.IsChecked==true,out ids,out token,out reason)){txtState.Text=reason;return;}
            var walls=new List<EbWallPanel>();var views=doc.GetViews(ViewFilter.FloorView);
            if(views!=null)foreach(var v in views){var view=doc.GetViewByUniqueId(v.UniqueId);if(view!=null)walls.AddRange(doc.GetElements(view).OfType<EbWallPanel>().Where(w=>ids.Contains(w.UniqueId)));}
            if(doc.ActiveView2D!=null)walls.AddRange(doc.GetElements(doc.ActiveView2D).OfType<EbWallPanel>().Where(w=>ids.Contains(w.UniqueId)));
            walls=walls.GroupBy(w=>w.UniqueId).Select(g=>g.First()).ToList();
            if(walls.Count==0){txtState.Text="当前输入未找到墙板楼层。";return;}
            var floors=walls.GroupBy(w=>Math.Round(w.BotBaseElev)).OrderBy(g=>g.Key).Select((g,i)=>{
                var sample=g.First();var saved=_floorConstruction.FirstOrDefault(item=>Math.Abs(item.ElevationMm-g.Key)<0.5);
                var f=saved?.Copy()??new SlicingFloorConstruction();f.ElevationMm=g.Key;f.Label="第 "+(i+1)+" 层\n标高 "+(g.Key/1000).ToString("0.###")+" m";f.IsGround=i==0;f.ThicknessMm=g.Min(w=>w.Thickness);f.HeightMm=g.Min(w=>w.TopBaseElev-w.BotBaseElev);
                if(saved==null||!saved.OverrideRabbets){f.RabbetTopWidth=sample.RabbetTopWidth;f.RabbetBottomWidth=sample.RabbetBottomWidth;f.RabbetDepth=sample.RabbetDepth;f.BottomRabbetTopWidth=sample.BottomRabbetTopWidth;f.BottomRabbetBottomWidth=sample.BottomRabbetBottomWidth;f.BottomRabbetDepth=sample.BottomRabbetDepth;}return f;
            }).ToList();
            var window=new SlicingConstructionWindow(floors){Owner=this};
            WorkflowWindows.ShowEditor(this,window,()=>{
                _floorConstruction=window.Floors.Select(f=>f.Copy()).ToList();InvalidateCandidates();
                txtConstructionSummary.Text="已设置 "+_floorConstruction.Count+" 个楼层，生成候选时逐层应用。";
            });
        }
    }
}
