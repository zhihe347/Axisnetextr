using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Axisnetextr
{
    public static partial class RebarWorkflow
    {
        public static void ResolveLayerDepths(RebarProject p,RebarMember m,RebarDraft d)
        {
            if(!d.Cover.HasValue)return;
            if(!Finite(p.RebarLayerGap)||p.RebarLayerGap<0)throw new InvalidOperationException("筋层净距必须为非负毫米数。");
            foreach(var face in d.Groups.GroupBy(g=>g.Face))
            {
                string direction=m.Kind=="wall"?p.WallOuterDirection:face.Key=="顶面"?p.SlabTopOuterDirection:face.Key=="底面"?p.SlabBottomOuterDirection:"";
                if(string.IsNullOrEmpty(direction))continue; // Preserve legacy explicit depths until global order is chosen.
                var outer=face.SingleOrDefault(g=>g.Direction==direction);
                if(outer==null||!outer.Diameter.HasValue)throw new InvalidOperationException("筋层顺序与构件配筋方向不匹配。");
                foreach(var g in face)
                {
                    if(!g.Diameter.HasValue)continue;
                    double depth=d.Cover.Value+g.Diameter.Value/2+(g==outer?0:outer.Diameter.Value+p.RebarLayerGap);
                    if(depth+g.Diameter.Value/2>m.Thickness-d.Cover.Value)throw new InvalidOperationException(m.Name+" 板厚无法容纳当前保护层及筋层。");
                    g.CentreDepth=depth;
                }
            }
            if(d.Groups.All(g=>g.CentreDepth.HasValue&&g.Diameter.HasValue))
            {
                var extents=d.Groups.GroupBy(g=>g.Face).Select(face=>face.Max(g=>g.CentreDepth.Value+g.Diameter.Value/2)).ToList();
                if(extents.Count==2&&extents.Sum()>m.Thickness+0.001)throw new InvalidOperationException(m.Name+" 两面的筋层在板厚内重叠，请核对保护层、直径和筋层净距。");
            }
        }
        public static void ApplyLayerSettings(RebarProject p,string wall,string top,string bottom,double gap)
        {
            if(!new[]{"水平","竖向"}.Contains(wall)||!new[]{"X","Y"}.Contains(top)||!new[]{"X","Y"}.Contains(bottom)||!Finite(gap)||gap<0)throw new InvalidOperationException("请选择墙板、楼板顶面和底面的外层方向，并填写非负筋层净距。");
            // Only drafts are mutated. Do not serialize/copy the whole project's meshes.
            var trial=new RebarProject { Model=p.Model, Drafts=Clone(p.Drafts), WallOuterDirection=wall, SlabTopOuterDirection=top, SlabBottomOuterDirection=bottom, RebarLayerGap=gap };
            foreach(var d in trial.Drafts){var m=trial.Model.Members.FirstOrDefault(v=>v.Uid==d.MemberUid);if(m!=null)ResolveLayerDepths(trial,m,d);}
            p.WallOuterDirection=wall;p.SlabTopOuterDirection=top;p.SlabBottomOuterDirection=bottom;p.RebarLayerGap=gap;p.Drafts=trial.Drafts;
            Changed(p,"更新全局筋层顺序并自动计算中心位置；保留直径、间距和锁定状态。");
        }
        public static void ApplyGlobalSettings(RebarProject p,string grade,double wallCover,double slabCover)
        {
            if(string.IsNullOrWhiteSpace(grade)||!Positive(wallCover)||!Positive(slabCover))throw new InvalidOperationException("请填写统一钢筋等级和两类保护层。");
            if(p.Model.Members.Any(m=>2*(m.Kind=="wall"?wallCover:slabCover)>=m.Thickness))throw new InvalidOperationException("保护层已占满某构件板厚，请核对。");
            var next=Clone(p.Drafts);
            foreach(var d in next){var m=p.Model.Members.SingleOrDefault(v=>v.Uid==d.MemberUid);if(m==null)continue;d.SteelGrade=grade.Trim();d.Cover=m.Kind=="wall"?wallCover:slabCover;ResolveLayerDepths(p,m,d);}
            p.GlobalSteelGrade=grade.Trim();p.WallCover=wallCover;p.SlabCover=slabCover;p.Drafts=next;
            Changed(p,"统一更新钢筋等级及墙板/楼板保护层；保留直径间距锁定及旧草案版本。");
        }
        public static string ConfirmFiltered(RebarProject p,IEnumerable<string> ids)
        {
            if(string.IsNullOrWhiteSpace(p.GlobalSteelGrade)||!p.WallCover.HasValue||!p.SlabCover.HasValue)throw new InvalidOperationException("请先保存全局钢筋与保护层设置。");
            int count=0;var skipped=new List<string>();
            foreach(var id in ids.Distinct())
            {
                var m=p.Model.Members.SingleOrDefault(v=>v.Uid==id);if(m==null)continue;
                try{var d=EditDraft(p,m);if(d.ModelFingerprint!=p.Model.Fingerprint)throw new InvalidOperationException("草案过期");foreach(var g in d.Groups)g.Locked=true;SaveDraft(p,d);count++;}
                catch(Exception ex){skipped.Add(m.Name+"："+ex.Message);}
            }
            return "已确认并锁定 "+count+" 个构件的配筋输入；未确认 "+skipped.Count+" 个。此操作不代表结构验算通过。\n"+string.Join("\n",skipped);
        }
    }
    public sealed partial class RebarWorkbenchWindow
    {
        private readonly ComboBox globalGrade=new ComboBox{Width=135,IsEditable=true,ItemsSource=new[]{"HPB300","HRB400","HRB400E","HRB500","HRB500E"}};
        private readonly TextBox wallCoverBox=new TextBox{Width=70},slabCoverBox=new TextBox{Width=70};
        private readonly ComboBox wallOuter=new ComboBox{Width=85,ItemsSource=new[]{"水平","竖向"}},slabTopOuter=new ComboBox{Width=75,ItemsSource=new[]{"X","Y"}},slabBottomOuter=new ComboBox{Width=75,ItemsSource=new[]{"X","Y"}};
        private readonly TextBox layerGap=new TextBox{Width=65,ToolTip="交叉的两方向钢筋之间的净距；0 表示贴合。"};
        private void LoadLayerSettings(){wallOuter.SelectedItem=Project.WallOuterDirection;slabTopOuter.SelectedItem=Project.SlabTopOuterDirection;slabBottomOuter.SelectedItem=Project.SlabBottomOuterDirection;layerGap.Text=Project.RebarLayerGap.ToString(CultureInfo.InvariantCulture);}
        private readonly Viewport3D location3D=new Viewport3D();
        private readonly TextBlock modelInfo=Text("请选择构件",12);
        private double azimuth=-45,elevation=25,zoom=1;private Point? drag;
        private Point3D locationCenter; private double locationSpan=1000;
        private UIElement GlobalSettingsPanel()
        {
            var panel=new WrapPanel();globalGrade.Text=Project.GlobalSteelGrade;wallCoverBox.Text=Project.WallCover?.ToString(CultureInfo.InvariantCulture)??"";slabCoverBox.Text=Project.SlabCover?.ToString(CultureInfo.InvariantCulture)??"";
            panel.Children.Add(Labelled("全局钢筋等级",globalGrade));panel.Children.Add(Labelled("墙板保护层 mm",wallCoverBox));panel.Children.Add(Labelled("楼板保护层 mm",slabCoverBox));
            Button(panel,"应用全局设置",()=>Run(()=>{CommitDraftIfNeeded();RefreshSnapshot();double w,b;if(!double.TryParse(wallCoverBox.Text,out w)||!double.TryParse(slabCoverBox.Text,out b))throw new InvalidOperationException("保护层请输入有效毫米数值。");RebarWorkflow.ApplyGlobalSettings(Project,globalGrade.Text,w,b);dirty=true;editing=selected==null?null:RebarWorkflow.EditDraft(Project,selected);ShowDraft();UpdateSheets();SetStatus("全局设置已应用，所有草案同步；已出图需重新生成。");}));
            LoadLayerSettings();var layers=new WrapPanel();layers.Children.Add(Labelled("墙板靠表面方向",wallOuter));layers.Children.Add(Labelled("楼板顶面靠表面方向",slabTopOuter));layers.Children.Add(Labelled("楼板底面靠表面方向",slabBottomOuter));layers.Children.Add(Labelled("筋层净距 mm",layerGap));
            Button(layers,"应用到全部构件",()=>Run(()=>{CommitDraftIfNeeded();double gap;if(!double.TryParse(layerGap.Text,out gap))throw new InvalidOperationException("筋层净距请输入毫米数。");RebarWorkflow.ApplyLayerSettings(Project,wallOuter.SelectedItem as string,slabTopOuter.SelectedItem as string,slabBottomOuter.SelectedItem as string,gap);dirty=true;editing=selected==null?null:RebarWorkflow.EditDraft(Project,selected);ShowDraft();UpdateSheets();SetStatus("筋层位置已自动计算，直径、间距和锁定状态保留。");}));
            var stack=new StackPanel();stack.Children.Add(panel);stack.Children.Add(new Expander{Header="全局筋层顺序",Content=layers,Margin=new Thickness(0,6,0,6)});return stack;
        }
        private void ConfirmFilteredDrafts(){Run(()=>{CommitDraftIfNeeded();RefreshSnapshot();string report=RebarWorkflow.ConfirmFiltered(Project,members.Items.Cast<RebarMember>().Select(m=>m.Uid));dirty=true;editing=selected==null?null:RebarWorkflow.EditDraft(Project,selected);ShowDraft();UpdateSheets();SetStatus(report);});}
        private void ConfirmAllDrafts(){Run(()=>{CommitDraftIfNeeded();RefreshSnapshot();string report=RebarWorkflow.ConfirmFiltered(Project,Project.Model.Members.Select(m=>m.Uid));dirty=true;editing=selected==null?null:RebarWorkflow.EditDraft(Project,selected);ShowDraft();UpdateSheets();SetStatus(report);});}
        private UIElement BuildLocation3D()
        {
            var panel=new DockPanel{Margin=new Thickness(12,0,0,0)};var head=new StackPanel();head.Children.Add(Text("构件三维位置",16,true));head.Children.Add(modelInfo);location3D.ToolTip="蓝色为选中构件；拖动旋转，滚轮缩放。定位包络不代替构造详图。";Button(head,"恢复视角",()=>{azimuth=-45;elevation=25;zoom=1;UpdateLocationCamera();});DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
            var border=new Border{Background=Brushes.White,Child=location3D};panel.Children.Add(border);
            border.MouseLeftButtonDown+=(s,e)=>{drag=e.GetPosition(border);border.CaptureMouse();};border.MouseLeftButtonUp+=(s,e)=>{drag=null;border.ReleaseMouseCapture();};
            border.MouseMove+=(s,e)=>{if(!drag.HasValue)return;var pt=e.GetPosition(border);azimuth+=(pt.X-drag.Value.X)*0.5;elevation=Math.Max(-80,Math.Min(80,elevation+(pt.Y-drag.Value.Y)*0.4));drag=pt;UpdateLocationCamera();};border.MouseWheel+=(s,e)=>{zoom=Math.Max(0.3,Math.Min(5,zoom*(e.Delta>0?0.9:1.1)));UpdateLocationCamera();e.Handled=true;};return Card(panel);
        }
        private void DrawLocation3D()
        {
            location3D.Children.Clear();var root=new Model3DGroup();root.Children.Add(new AmbientLight(Colors.White));var all=new List<Point3D>();
            foreach(var m in Project.Model.Members.OrderBy(v=>v.Uid==selected?.Uid?1:0))
            {
                var g=m.Geometry;if(g==null||g.Length<6)continue;var basePts=new List<Point3D>();
                double z=g[2];
                if(m.Kind=="wall"){double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy);if(len<1)continue;double nx=-dy/len*m.Thickness/2,ny=dx/len*m.Thickness/2;basePts.Add(new Point3D(g[0]+nx,g[1]+ny,z));basePts.Add(new Point3D(g[3]+nx,g[4]+ny,z));basePts.Add(new Point3D(g[3]-nx,g[4]-ny,z));basePts.Add(new Point3D(g[0]-nx,g[1]-ny,z));}
                else {for(int i=0;i<Math.Min(12,g.Length);i+=3)basePts.Add(new Point3D(g[i],g[i+1],g[i+2]-m.Thickness));}
                if(basePts.Count<3)continue;int n=basePts.Count;var mesh=new MeshGeometry3D();foreach(var pt in basePts)mesh.Positions.Add(pt);foreach(var pt in basePts)mesh.Positions.Add(new Point3D(pt.X,pt.Y,pt.Z+(m.Kind=="wall"?m.Height:m.Thickness)));
                Action<int,int,int> tri=(ia,ib,ic)=>{mesh.TriangleIndices.Add(ia);mesh.TriangleIndices.Add(ib);mesh.TriangleIndices.Add(ic);};for(int i=1;i<n-1;i++){tri(0,i+1,i);tri(n,n+i,n+i+1);}for(int i=0;i<n;i++){int j=(i+1)%n;tri(i,j,n+j);tri(i,n+j,n+i);}all.AddRange(mesh.Positions);
                var color=m.Uid==selected?.Uid?Color.FromRgb(37,99,235):Color.FromArgb(45,120,140,160);var material=new DiffuseMaterial(new SolidColorBrush(color));root.Children.Add(new GeometryModel3D(mesh,material){BackMaterial=material});
            }
            if(all.Count==0)return;var center=new Point3D((all.Min(p=>p.X)+all.Max(p=>p.X))/2,(all.Min(p=>p.Y)+all.Max(p=>p.Y))/2,(all.Min(p=>p.Z)+all.Max(p=>p.Z))/2);double span=Math.Max(all.Max(p=>p.X)-all.Min(p=>p.X),Math.Max(all.Max(p=>p.Y)-all.Min(p=>p.Y),all.Max(p=>p.Z)-all.Min(p=>p.Z)));locationCenter=center;locationSpan=Math.Max(span,1000);UpdateLocationCamera();
            location3D.Children.Add(new ModelVisual3D{Content=root});modelInfo.Text=selected==null?"请选择构件":selected.Name+" · "+selected.KindLabel+"\n"+selected.Dimensions+" mm";
        }
        private void UpdateLocationCamera()
        {
            double a=azimuth*Math.PI/180,e=elevation*Math.PI/180;
            var direction=new Vector3D(Math.Cos(a)*Math.Cos(e),Math.Sin(a)*Math.Cos(e),Math.Sin(e));
            location3D.Camera=new OrthographicCamera(locationCenter+direction*(locationSpan*3),-direction,new Vector3D(0,0,1),locationSpan*1.8*zoom){FarPlaneDistance=locationSpan*20};
        }    }
}
