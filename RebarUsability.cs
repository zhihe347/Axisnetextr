using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Axisnetextr
{
    public static partial class RebarWorkflow
    {
        public static void ClassifyMemberSides(RebarModelSnapshot model)
        {
            foreach(var floor in model.Members.Where(m=>m.Kind=="wall"&&m.Geometry.Length>=6).GroupBy(m=>m.FloorId))
            {
                var walls=floor.ToList();
                Func<double,double,bool> exposed=(x,y)=>
                {
                    for(int ray=0;ray<8;ray++)
                    {
                        double rx=Math.Cos(ray*Math.PI/4),ry=Math.Sin(ray*Math.PI/4);bool hit=false;
                        foreach(var wall in walls)
                        {
                            var g=wall.Geometry;double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy),det=rx*dy-ry*dx;
                            if(len<1||Math.Abs(det)<0.0001)continue;
                            double ax=g[0]-x,ay=g[1]-y,t=(ax*dy-ay*dx)/det,u=(ax*ry-ay*rx)/det;
                            // Close normal assembly gaps for classification only.
                            double tolerance=(wall.Thickness/2+20)/len;
                            if(t>1&&u>=-tolerance&&u<=1+tolerance){hit=true;break;}
                        }
                        if(!hit)return true;
                    }
                    return false;
                };
                foreach(var wall in walls)
                {
                    var g=wall.Geometry;double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy);
                    if(len<1){wall.IsExterior=null;continue;}
                    double x=(g[0]+g[3])/2,y=(g[1]+g[4])/2,offset=wall.Thickness/2+100;
                    wall.IsExterior=exposed(x-dy/len*offset,y+dx/len*offset)||exposed(x+dy/len*offset,y-dx/len*offset);
                }
            }
        }
        public static string MemberPrefix(RebarMember m)
        {
            if(m.Kind!="wall")return "LB";
            string side=m.IsExterior.HasValue?(m.IsExterior.Value?"W":"N"):"";
            bool door=(m.Openings??new List<double[]>()).Any(h=>h.Length==4&&h[1]<=1);
            bool window=(m.Openings??new List<double[]>()).Any(h=>h.Length==4&&h[1]>1);
            return side+(door?"M":"")+(window?"C":"")+"Q";
        }
        public static void EnsureDisplayNumbers(RebarProject p)
        {
            if(p.DisplayNumbers==null)p.DisplayNumbers=new Dictionary<string,string>();
            var used=new HashSet<string>(p.DisplayNumbers.Values);
            foreach(var m in p.Model.Members.OrderBy(x=>x.FloorId,StringComparer.Ordinal)
                .ThenBy(x=>x.Geometry.Length>1?x.Geometry[1]:0).ThenBy(x=>x.Geometry.Length>0?x.Geometry[0]:0).ThenBy(x=>x.Uid,StringComparer.Ordinal))
            {
                string code;
                string prefix=MemberPrefix(m)+"-";
                if(!p.DisplayNumbers.TryGetValue(m.Uid,out code)||!code.StartsWith(prefix,StringComparison.Ordinal))
                {
                    int number=1;
                    while(used.Contains(prefix+number.ToString("D3")))number++;
                    code=prefix+number.ToString("D3");used.Add(code);p.DisplayNumbers[m.Uid]=code;
                }
                m.Name=m.Floor+" · "+code;
            }
            foreach(var c in p.Model.Connections.OrderBy(c=>c.FloorId).ThenBy(c=>c.Uid))
            {
                string code=RebarNativeDrawings.TypeCode(p,RebarNativeDrawings.PlateTypeKey(c),"GB");
                p.DisplayNumbers[c.Uid]=code;
                c.Number=code;
            }
        }
        public static string CreateMissingDrafts(RebarProject p,IEnumerable<string> ids)
        {
            int added=0,kept=0;var errors=new List<string>();
            foreach(string id in ids.Distinct())
            {
                var m=p.Model.Members.SingleOrDefault(x=>x.Uid==id);
                if(m==null){errors.Add(id+"：构件已不存在");continue;}
                if(p.Drafts.Any(d=>d.MemberUid==id)){kept++;continue;}
                try
                {
                    var d=EditDraft(p,m);d.Note="来源：模型已有配筋参数；未按内力设计，未完成规范验算。";
                    SaveDraft(p,d);added++;
                }
                catch(Exception ex){errors.Add(m.Name+"："+ex.Message);}
            }
            return "建立草案 "+added+" 个；保留已有草案 "+kept+" 个；异常 "+errors.Count+" 个。未执行设计验算。\n"+string.Join("\n",errors);
        }
    }
    public sealed partial class RebarWorkbenchWindow
    {
        private async void GenerateNativeDrawings()
        {
            if(busy||(generateDrawings==null&&generateDrawingsAsync==null))return;
            busy=true;shell.IsEnabled=false;
            var elapsed=System.Diagnostics.Stopwatch.StartNew();string phase="读取模型";
            string log=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"EasyBIM-drawing-generation.log");
            Action<string> record=message=>{try{System.IO.File.AppendAllText(log,DateTime.Now.ToString("s")+" "+elapsed.ElapsedMilliseconds+"ms "+message+Environment.NewLine);}catch{}};
            record("开始出图；插件 "+typeof(RebarWorkbenchWindow).Assembly.Location);
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            timer.Tick+=(s,e)=>ShowProgress(phase+" · 已用 "+elapsed.Elapsed.ToString(@"mm\:ss"));timer.Start();
            try{
                ShowProgress(phase);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                CommitDraftIfNeeded();RefreshSnapshot();
                string floor=floors.SelectedItem as string;
                int revision=Project.Revision;
                string result=generateDrawingsAsync!=null?await generateDrawingsAsync(Project,floor=="全部楼层"?null:floor,v=>{phase=v;ShowProgress(v);record(v);}):generateDrawings(Project,floor=="全部楼层"?null:floor);
                dirty|=revision!=Project.Revision;SetStatus(result+" 用时 "+elapsed.Elapsed.ToString(@"mm\:ss"));
                record("完成："+result);
            }
            catch(Exception ex){record("失败："+ex);SetStatus("出图失败（"+phase+"）："+ex.Message+"\n诊断日志："+log);}
            finally{timer.Stop();busy=false;shell.IsEnabled=true;}
        }
        private void SuggestMappings()
        {
            Run(()=>{
                mappings.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell,true);mappings.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row,true);
                var batch=RebarWorkflow.SelectedBatch(Project);
                if(batch==null)throw new InvalidOperationException("请先导入内力。");
                RefreshSnapshot();
                if(batch.ObservedModelFingerprint!=Project.Model.Fingerprint)throw new InvalidOperationException("结果所关联模型已变化，请取得修订结果。");
                var rows=((IEnumerable<MappingRow>)mappings.ItemsSource).ToList();
                var proposals=rows.Where(r=>string.IsNullOrWhiteSpace(r.ModelUid)).Select(r=>new{Row=r,Source=batch.Members.Single(m=>m.Uid==r.ExternalId)})
                    .Select(x=>new{ x.Row, Target=Project.Model.Members.SingleOrDefault(m=>m.Kind==x.Source.Kind&&m.Uid==(string.IsNullOrWhiteSpace(x.Source.EasyBimUidReference)?x.Source.Uid:x.Source.EasyBimUidReference))}).Where(x=>x.Target!=null).ToList();
                int count=0;
                foreach(var p in proposals)if(proposals.Count(x=>x.Target.Uid==p.Target.Uid)==1&&!rows.Any(r=>r.ModelUid==p.Target.Uid)){p.Row.ModelUid=p.Target.Uid;count++;}
                mappings.Items.Refresh();mappingReview.IsChecked=false;
                SetStatus("已预填 "+count+" 个唯一 UID 对应；已有对应保留。请统一核对局部轴与面层后勾选保存，未匹配或重复项需单独处理。");
            });
        }
        private readonly Canvas location=new Canvas{Background=Brushes.White,ClipToBounds=true};
        private readonly TextBlock locationInfo=Text("选择构件查看位置",11);
        private void OpenLocation()
        {
            DrawLocation3D();location3D.Focus();
        }
        private void CreateMissingDrafts()
        {
            Run(()=>{
                CommitDraftIfNeeded();RefreshSnapshot();
                var ids=members.Items.Cast<RebarMember>().Select(m=>m.Uid).ToList();
                string report=RebarWorkflow.CreateMissingDrafts(Project,ids);
                dirty=true;editing=null;selected=null;UpdateAll();SetStatus(report);
            });
        }
        private void DrawLocation()
        {
            DrawLocation3D();
            location.Children.Clear();locationInfo.Text="请选择构件。";
            if(selected==null||location.ActualWidth<10||location.ActualHeight<10)return;
            var rows=Project.Model.Members.Where(m=>m.FloorId==selected.FloorId&&m.Geometry.Length>=6).ToList();
            var points=rows.SelectMany(m=>Enumerable.Range(0,m.Geometry.Length/3).Select(i=>new Point(m.Geometry[i*3],m.Geometry[i*3+1]))).ToList();
            if(points.Count==0){locationInfo.Text="当前快照缺少位置坐标，请刷新模型。";return;}
            double minX=points.Min(p=>p.X),maxX=points.Max(p=>p.X),minY=points.Min(p=>p.Y),maxY=points.Max(p=>p.Y);
            double scale=Math.Min((location.ActualWidth-24)/Math.Max(1,maxX-minX),(location.ActualHeight-24)/Math.Max(1,maxY-minY));
            Func<double,double,Point> project=(x,y)=>new Point(12+(x-minX)*scale,location.ActualHeight-12-(y-minY)*scale);
            foreach(var m in rows.OrderBy(m=>m.Kind=="slab"?0:1).ThenBy(m=>m.Uid==selected.Uid?1:0))
            {
                bool active=m.Uid==selected.Uid;
                var polygon=new Polygon{Stroke=active?Brushes.RoyalBlue:Brushes.SlateGray,StrokeThickness=active?3:1,Fill=active?new SolidColorBrush(Color.FromArgb(80,37,99,235)):Brushes.Transparent,ToolTip=m.Name};
                var g=m.Geometry;
                if(m.Kind=="wall")
                {
                    double dx=g[3]-g[0],dy=g[4]-g[1],length=Math.Sqrt(dx*dx+dy*dy);
                    if(length<0.001)continue;
                    double nx=-dy/length*m.Thickness/2,ny=dx/length*m.Thickness/2;
                    polygon.Points=new PointCollection{project(g[0]+nx,g[1]+ny),project(g[3]+nx,g[4]+ny),project(g[3]-nx,g[4]-ny),project(g[0]-nx,g[1]-ny)};
                }
                else for(int i=0;i+2<g.Length;i+=3)polygon.Points.Add(project(g[i],g[i+1]));
                polygon.MouseLeftButtonDown+=(s,e)=>{if(members.Items.Contains(m)){members.SelectedItem=m;members.ScrollIntoView(m);}else SetStatus("该构件不在当前筛选结果中，请切换构件类型或清空搜索。");e.Handled=true;};
                location.Children.Add(polygon);
            }
            var geo=selected.Geometry;
            if(geo.Length<3){locationInfo.Text=selected.Name+"：缺少定位坐标，请刷新模型。";return;}
            locationInfo.Text=selected.Name+"\n模型 XY 平面：X 向右，Y 向上\n起点 X="+geo[0].ToString("0")+"，Y="+geo[1].ToString("0")+" mm\n示意外轮廓，不含洞口。";
        }
    }
}
