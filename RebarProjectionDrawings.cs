using System;
using System.Collections.Generic;
using System.Linq;
using EB3DDB;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        public static List<double[]> ReadSurfaceTriangles(Solid mesh)
        {
            if (mesh?.indexF == null || mesh.verticesF == null) return new List<double[]>();
            var result = new List<double[]>(mesh.indexF.Length / 3);
            for (int i = 0; i + 2 < mesh.indexF.Length; i += 3)
            {
                var t = new double[9];
                for (int j = 0; j < 3; j++)
                {
                    var v = mesh.verticesF[2 * mesh.indexF[i + j]];
                    t[3*j] = v.X; t[3*j+1] = -v.Y; t[3*j+2] = v.Z;
                }
                result.Add(t);
            }
            return result;
        }
        private static List<double[][]> LocalSurface(RebarMember m,List<double[]> triangles)
        {
            // 保留完整精度再判断共面和平行。过早按 0.001 mm 舍入会把孔壁三角形的对角线当成轮廓。
            var g = m.Geometry;
            double ux = g[3]-g[0], uy = g[4]-g[1];
            double length = Math.Sqrt(ux*ux + uy*uy);
            if (length < .001) throw new InvalidOperationException("构件定位轴线无效。" + m.Name);
            ux /= length; uy /= length;
            bool wall = m.Kind == "wall";
            double sign = !wall && g.Length >= 12 && (g[10]-g[1])*ux < (g[9]-g[0])*uy ? -1 : 1;
            double z0 = g[2] - GrooveLocal(m, g)[2];
            var result = new List<double[][]>(triangles.Count);
            foreach (var t in triangles)
            {
                var points = new double[3][];
                for (int i = 0; i < 3; i++)
                {
                    double px = t[3*i]-g[0], py = t[3*i+1]-g[1], z = t[3*i+2]-z0;
                    double u = px*ux + py*uy, v = py*ux - px*uy;
                    points[i] = wall ? new[] { u, z, m.Thickness/2-v } : new[] { u, v*sign, -z };
                }
                result.Add(points);
            }
            return result;
        }
        private static string PointKey(double[] q){return string.Join(",",q.Select(v=>Math.Round(v,3).ToString("F3",System.Globalization.CultureInfo.InvariantCulture)));}
        private static double Cross2(double ax,double ay,double bx,double by){return ax*by-ay*bx;}
        private static double[] ProjectPoint(double[] q,int view)
        {return view==0?new[]{q[0],q[1],q[2]}:view==1?new[]{q[0],q[2],-q[1]}:new[]{q[2],q[1],q[0]};}
        private sealed class ProjectEdge{public double[] A,B;public List<double[]> Normals=new List<double[]>();}
        private static double[] SurfaceNormal(double[][] tri)
        {
            var a=tri[0];var b=tri[1];var c=tri[2];var n=new[]{(b[1]-a[1])*(c[2]-a[2])-(b[2]-a[2])*(c[1]-a[1]),(b[2]-a[2])*(c[0]-a[0])-(b[0]-a[0])*(c[2]-a[2]),(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])};double len=Math.Sqrt(n.Sum(v=>v*v));return n.Select(v=>v/Math.Max(len,1e-9)).ToArray();
        }
        // 本插件用正十六边形切圆孔。识别两端都有实体顶点的环，剖切和投影均以实际孔壁为准。
        private sealed class Bore
        {
            public double X,Y,Radius;
            public bool OnWall(double[] p)
            {
                double dx=p[0]-X,dy=p[1]-Y;
                if(Math.Abs(dx)>Radius+.005||Math.Abs(dy)>Radius+.005) return false;
                double step=Math.PI/8;
                double local=Math.Atan2(dy,dx)/step;
                double normal=(Math.Floor(local)+.5)*step;
                return Math.Abs(dx*Math.Cos(normal)+dy*Math.Sin(normal)-Radius*Math.Cos(step/2))<.005;
            }
        }

        private static List<Bore> NativeBores(List<double[][]> mesh)
        {
            var result=new List<Bore>();
            const double unit=1000;
            var points=mesh.SelectMany(t=>t).GroupBy(p=>((long)Math.Round(p[0]*unit),(long)Math.Round(p[1]*unit)))
                .Select(g=>new { P=g.First(), Deep=g.Max(q=>q[2])-g.Min(q=>q[2])>.01 }).ToList();
            var vertices=new HashSet<(long,long)>(points.Select(q=>((long)Math.Round(q.P[0]*unit),(long)Math.Round(q.P[1]*unit))));
            bool Vertex(double x,double y)
            {
                long i=(long)Math.Round(x*unit),j=(long)Math.Round(y*unit);
                if(vertices.Contains((i,j)))return true;
                for(long u=i-1;u<=i+1;u++)
                    for(long v=j-1;v<=j+1;v++)if(vertices.Contains((u,v)))return true;
                return false;
            }
            foreach(int axis in new[]{0,1})
            foreach(var line in points.Where(q=>q.Deep).Select(q=>q.P).GroupBy(q=>Math.Round(q[1-axis],3)))
            {
                var ps=line.OrderBy(p=>p[axis]).ToArray();
                for(int i=0;i<ps.Length;i++)
                for(int j=i+1;j<ps.Length;j++)
                {
                    double r=(ps[j][axis]-ps[i][axis])/2;
                    if(r<.1)continue;
                    double x=(ps[i][0]+ps[j][0])/2,y=(ps[i][1]+ps[j][1])/2;
                    if(!Vertex(x-r,y)||!Vertex(x+r,y)||!Vertex(x,y-r)||!Vertex(x,y+r))continue;
                    if(result.Any(b=>Math.Abs(b.X-x)+Math.Abs(b.Y-y)+Math.Abs(b.Radius-r)<.005))continue;
                    int k=1;
                    for(;k<16;k++)
                    {
                        double a=k*Math.PI/8;
                        if(!Vertex(x+r*Math.Cos(a),y+r*Math.Sin(a)))break;
                    }
                    if(k==16)result.Add(new Bore{X=x,Y=y,Radius=r});
                }
            }
            return result;
        }

        // 侧视图保留轮廓母线。孔壁内部的网格棱线和斜三角边均不属于图纸轮廓。
        private static bool InsideBore(ProjectEdge edge,List<Bore> bores,int view)
        {
            if(Math.Abs(edge.A[2]-edge.B[2])<.001)return false;
            foreach(var hole in bores)
            {
                if(!hole.OnWall(edge.A)||!hole.OnWall(edge.B))continue;
                if(Math.Abs(edge.A[0]-edge.B[0])+Math.Abs(edge.A[1]-edge.B[1])>hole.Radius*.56+.01)continue;
                if(view==0)return true;
                int axis=view==1?0:1;
                double centre=axis==0?hole.X:hole.Y;
                bool IsEdge(double[] p)=>Math.Abs(Math.Abs(p[axis]-centre)-hole.Radius)<.003;
                return !(IsEdge(edge.A)&&IsEdge(edge.B));
            }
            return false;
        }

        private static double[] BoreSectionPoint(List<double[][]> mesh,double x,double y)
        {
                return ChooseBoreSection(NativeBores(mesh), x, y);
            }

            private static double[] ChooseBoreSection(List<Bore> holes, double x, double y)
            {
            // 优先穿过同列孔数最多的真实孔心。若板上没有完整孔环，沿用原有剖位。
            var chosen=holes.OrderByDescending(p=>holes.Count(q=>Math.Abs(q.X-p.X)<.01))
                .ThenByDescending(p=>holes.Count(q=>Math.Abs(q.Y-p.Y)<.01))
                .ThenBy(p=>Math.Abs(p.X-x)+Math.Abs(p.Y-y)).ThenBy(p=>p.X).ThenBy(p=>p.Y).FirstOrDefault();
            return chosen==null ? new[]{x,y} : new[]{chosen.X,chosen.Y};
        }

        public static void ProjectSurface(Sheet sheet,List<double[]> triangles,int view,double x,double y,bool forceHidden=false)
        {
            var local = new List<double[][]>(triangles.Count);
            foreach (var t in triangles)
                local.Add(new[] { new[] { t[0], t[1], t[2] }, new[] { t[3], t[4], t[5] }, new[] { t[6], t[7], t[8] } });
            ProjectModel(sheet, new ProjectionModel(local), view, x, y, forceHidden);
        }
        public static void DrawMeshSection(Sheet sheet,List<double[]> triangles,int axis,double at,double x,double y)
        {
            var strokes = new ContourLines();
            foreach(var tri in triangles)
            {
                var hits=new List<double[]>();
                for(int i=0;i<3;i++)
                {
                    int j=(i+1)%3;double da=tri[i*3+axis]-at,db=tri[j*3+axis]-at;if((da>0)==(db>0))continue;double t=da/(da-db);
                    double u=axis==0?tri[i*3+2]+t*(tri[j*3+2]-tri[i*3+2]):tri[i*3]+t*(tri[j*3]-tri[i*3]);
                    double v=axis==0?tri[i*3+1]+t*(tri[j*3+1]-tri[i*3+1]):tri[i*3+2]+t*(tri[j*3+2]-tri[i*3+2]);
                    var q=new[]{u,v};if(!hits.Any(p=>SameGroovePoint(p,q)))hits.Add(q);
                }
                    if (hits.Count == 2) strokes.Add(hits[0][0], hits[0][1], hits[1][0], hits[1][1]);
                }
                strokes.Emit(sheet, x, y);
        }
        private static void SectionMark(Sheet s,double x1,double y1,double x2,double y2,string number,bool vertical)
        {
            string old=s.LineRole;s.LineRole="剖切";double size=8*s.PlotScale;
            foreach(var q in new[]{new[]{x1,y1},new[]{x2,y2}})
            {s.Line(q[0],q[1],q[0]+(vertical?0:size),q[1]+(vertical?size:0));s.Line(q[0],q[1],q[0]+(vertical?size/2:0),q[1]+(vertical?0:size/2));s.Text(q[0]+size/2,q[1]-size/2,number,3.5*s.PlotScale);}
            s.LineRole=old;
        }
        private static List<double[]> Flatten(List<double[][]> t){return t.Select(tri=>tri.SelectMany(q=>q).ToArray()).ToList();}
        private static void DrawProjectedMember(Sheet s,RebarProject p,RebarMember m,string code,int count,Dictionary<string,string> plateCodes)
        {
            double w=m.Width,h=m.Height,t=m.Thickness;
            var local=LocalSurface(m,m.SurfaceTriangles);
            var mesh = Flatten(local);
            var model = new ProjectionModel(local);
            var faceView = new Sheet { PlotScale = s.PlotScale, LineRole = s.LineRole };
            ProjectModel(faceView, model, 0, 0, 0);
            var plates = new Dictionary<(string, bool), List<Primitive>>();
            void DrawFace(double shift)
            {
                foreach (var item in faceView.Items)
                    s.Items.Add(new Primitive { Kind = item.Kind, Role = item.Role, Hidden = item.Hidden, Size = item.Size,
                        X = item.X + shift, Y = item.Y, X2 = item.Kind == "line" ? item.X2 + shift : 0, Y2 = item.Y2 });
            }
            void DrawSteel(RebarConnection connection, bool hidden, double shift)
            {
                if (!plates.TryGetValue((connection.Uid, hidden), out var items))
                {
                    var plate = new Sheet { PlotScale = s.PlotScale, LineRole = "钢板" };
                    ProjectModel(plate, new ProjectionModel(LocalSurface(m, connection.SurfaceTriangles)), 0, 0, 0, hidden);
                    var clipped = new Sheet();
                    foreach (var line in plate.Items) AppendClippedLine(clipped, line, 0, 0, w, h);
                    items = clipped.Items;
                    plates.Add((connection.Uid, hidden), items);
                }
                foreach (var item in items)
                    s.Items.Add(new Primitive { Kind = item.Kind, Role = item.Role, Hidden = item.Hidden, Size = item.Size,
                        X = item.X + shift, Y = item.Y, X2 = item.Kind == "line" ? item.X2 + shift : 0, Y2 = item.Y2 });
            }
            s.Text(0,h+1100,code+"  "+m.Material+"  数量 "+count+"（全楼）",125);
            DrawFace(0);
            ViewTitle(s,0,-750,code+" 主视图 1:25",w);
            ProjectModel(s, model, 1, 0, -t-1500); ViewTitle(s,0,-t-2150,"俯视图 1:25",w);
            ProjectModel(s, model, 2, w+1600, 0); ViewTitle(s,w+1450,-750,"左视图 1:25",t+500);
            s.Dimension(0,-t-1500,w,-t-1500,-250);s.Dimension(0,-t-1500,0,-1500,-250,true);
            s.Dimension(w+1600,0,w+1600+t,0,-250);
            var connections=p.Model.Connections.Where(c=>c.FloorId==m.FloorId||(string.IsNullOrEmpty(c.FloorId)&&c.Floor==m.Floor)).ToList();
            var regions=connections.SelectMany(c=>GrooveRegions(m,c)).ToList();
            var pockets=NativePockets(m,local,regions);
            var features=regions.Concat(pockets).ToList();
            DrawFeatureDimensions(s,m,mesh,features);
            var cut=regions.FirstOrDefault() ?? pockets.OrderByDescending(r=>Math.Abs(Area2(r.Points))).FirstOrDefault();
            double cutX=cut==null?w/2:cut.Points.Average(q=>q[0]),cutY=cut==null?h/2:cut.Points.Average(q=>q[1]);
            var centre = ChooseBoreSection(model.Holes, cutX, cutY);
            cutX=Math.Max(1,Math.Min(w-1,centre[0]));cutY=Math.Max(1,Math.Min(h-1,centre[1]));
            SectionMark(s,0,cutY,w,cutY,"1",false);SectionMark(s,cutX,0,cutX,h,"2",true);
            DrawMeshSection(s,mesh,1,cutY,0,-2*t-3000);ViewTitle(s,0,-2*t-3650,"1—1 剖面图 1:25",w);
            DrawMeshSection(s,mesh,0,cutX,w+2*t+3000,0);ViewTitle(s,w+2*t+2850,-750,"2—2 剖面图 1:25",t+650);
            s.Dimension(0,-2*t-3000,0,-t-3000,-250,true);
            s.Dimension(w+2*t+3000,0,w+3*t+3000,0,-250);
            DrawPocketSchedule(s,m,pockets,pockets.Contains(cut)?cut:null);
            foreach(var region in regions)
            {
                bool visible=region.Face=="面 A"||region.Face=="顶面";string old=s.LineRole;s.LineRole="凹槽";
                for(int i=0;i<region.Points.Count;i++){var a=region.Points[i];var b=region.Points[(i+1)%region.Points.Count];if(visible)s.Line(a[0],a[1],b[0],b[1]);else s.HiddenLine(a[0],a[1],b[0],b[1]);}s.LineRole=old;
                double cx=region.Points.Average(q=>q[0]),cy=region.Points.Average(q=>q[1]);s.Line(cx,cy,cx+200,cy+200);s.Text(cx+220,cy+200,plateCodes[region.ConnectionUid]+" 深"+N(region.Depth),62.5);
            }
            foreach(var c in connections.Where(c=>regions.Any(r=>r.ConnectionUid==c.Uid)&&c.SurfaceTriangles.Count>0))
            {
                bool backOnly=regions.Where(r=>r.ConnectionUid==c.Uid).All(r=>r.Face=="面 B"||r.Face=="底面");
                DrawSteel(c, backOnly, 0);
            }
            var draft=p.Drafts.SingleOrDefault(d=>d.MemberUid==m.Uid);double rx=w+3*t+5500;
            if(draft==null||draft.ModelFingerprint!=p.Model.Fingerprint){s.Text(rx,h,draft==null?"配筋待补":"配筋草案已过期",75);return;}
            ValidateRebar(draft,m);
            if(m.Kind=="slab"&&!IsRectangularSlab(m))
            {
                s.Text(rx,h,"异形板布筋待核",75);
                return;
            }
            int face=0;
            foreach(var group in draft.Groups.GroupBy(g=>g.Face))
            {
                double px=rx+face*(w+t+2600); DrawFace(px);
                foreach(var region in regions)
                {
                    bool visible=region.Face==group.Key;string role=s.LineRole;s.LineRole="凹槽";
                    for(int i=0;i<region.Points.Count;i++){var a=region.Points[i];var b=region.Points[(i+1)%region.Points.Count];if(visible)s.Line(px+a[0],a[1],px+b[0],b[1]);else s.HiddenLine(px+a[0],a[1],px+b[0],b[1]);}s.LineRole=role;
                }
                foreach(var c in connections.Where(c=>regions.Any(r=>r.ConnectionUid==c.Uid)&&c.SurfaceTriangles.Count>0))
                {
                    bool hidden=regions.Where(r=>r.ConnectionUid==c.Uid).All(r=>r.Face!=group.Key);
                    DrawSteel(c, hidden, px);
                }
                if(draft.Cover.HasValue)foreach(var bar in group)DrawBars(s,m,bar,draft.Cover.Value,px,0);
                ViewTitle(s,px,-750,code+" "+group.Key+" 配筋图 1:25",w);
                int row=0;
                foreach(var bar in group)
                {
                    s.Text(px,-1100-140*row,BarMark(2*face+row)+" "+bar.Direction+" "+draft.SteelGrade+" Φ"+N(bar.Diameter.Value)+"@"+N(bar.Spacing.Value),75);
                    row++;
                }
                if(face==0&&draft.Groups.All(g=>g.CentreDepth.HasValue)&&draft.Cover.HasValue)
                {
                    SectionMark(s,px,cutY,px+w,cutY,"3",false);
                    SectionMark(s,px+cutX,0,px+cutX,h,"4",true);
                    DrawMeshSection(s,mesh,1,cutY,px,-t-2400);
                    DrawReinforcementSection(s,m,draft,1,cutY,px,-t-2400);
                    ViewTitle(s,px,-t-3050,"3—3 配筋剖面图 1:25",w);
                    DrawMeshSection(s,mesh,0,cutX,px+w+1100,0);
                    DrawReinforcementSection(s,m,draft,0,cutX,px+w+1100,0);
                    ViewTitle(s,px+w+850,-750,"4—4 配筋剖面图 1:25",t+600);
                }
                else if(face==0)s.Text(px,-1700,draft.Cover.HasValue?"筋层位置待补":"保护层未填写，钢筋位置待定",75);
                face++;
            }
        }
        // CentreDepth is measured from the group's own concrete face, never inferred from cover.
        public static void DrawReinforcementSection(Sheet s,RebarMember m,RebarDraft draft,int axis,double at,double x,double y)
        {
            if(axis!=0&&axis!=1)throw new ArgumentOutOfRangeException(nameof(axis));
            if(!draft.Cover.HasValue||draft.Groups.Any(g=>!g.CentreDepth.HasValue))throw new InvalidOperationException("配筋剖面缺少保护层或钢筋中心距本面。");
            ValidateRebar(draft,m);
            var depths=new Dictionary<RebarGroup,double>();
            foreach(var g in draft.Groups)
            {
                if(g.Face!="面 A"&&g.Face!="面 B"&&g.Face!="顶面"&&g.Face!="底面")throw new InvalidOperationException("无法识别钢筋所在面："+g.Face);
                double r=g.Diameter.Value/2,d=g.CentreDepth.Value;
                if(!RebarWorkflow.Finite(d)||d-r<draft.Cover.Value-0.001||d+r>m.Thickness-draft.Cover.Value+0.001)throw new InvalidOperationException(m.Name+" 钢筋中心位置不满足板厚及保护层要求。");
                depths[g]=(g.Face=="面 B"||g.Face=="底面")?m.Thickness-d:d;
            }
            for(int i=0;i<draft.Groups.Count;i++)for(int j=i+1;j<draft.Groups.Count;j++)
            {
                var a=draft.Groups[i];var b=draft.Groups[j];
                if(a.Direction!=b.Direction&&Math.Abs(depths[a]-depths[b])+0.001<(a.Diameter.Value+b.Diameter.Value)/2)throw new InvalidOperationException(m.Name+" 交叉钢筋在板厚内重叠，请调整中心距本面。");
            }
            foreach(var g in draft.Groups)
            {
                var bars=new Sheet();DrawBars(bars,m,g,draft.Cover.Value,0,0);double depth=depths[g],radius=g.Diameter.Value/2;
                foreach(var line in bars.Items.Where(v=>v.Kind=="line"))
                {
                    double start=axis==0?line.X:line.Y,end=axis==0?line.X2:line.Y2;
                    double u=axis==0?line.Y:line.X,v=axis==0?line.Y2:line.X2;
                    if(Math.Abs(end-start)>0.001)
                    {
                        if(at<Math.Min(start,end)||at>Math.Max(start,end))continue;
                        double pos=u+(v-u)*(at-start)/(end-start);
                        s.Circle(x+(axis==0?depth:pos),y+(axis==0?pos:depth),g.Diameter.Value);s.Items[s.Items.Count-1].Role="钢筋";
                    }
                    else if(Math.Abs(at-start)<radius)
                    {
                        double half=Math.Sqrt(radius*radius-(at-start)*(at-start));string role=s.LineRole;s.LineRole="钢筋";
                        foreach(double z in new[]{depth-half,depth+half})if(axis==0)s.Line(x+z,y+u,x+z,y+v);else s.Line(x+u,y+z,x+v,y+z);
                        s.LineRole=role;
                    }
                }
            }
        }
        private static void DrawPanelDimensions(Sheet s,RebarMember m,double x,double y)
        {
            var holes=m.Openings??new List<double[]>();var xs=new[]{0.0,m.Width}.Concat(holes.SelectMany(h=>new[]{h[0],h[2]})).Distinct().OrderBy(v=>v).ToArray();var ys=new[]{0.0,m.Height}.Concat(holes.SelectMany(h=>new[]{h[1],h[3]})).Distinct().OrderBy(v=>v).ToArray();
            for(int i=1;i<xs.Length;i++)s.Dimension(x+xs[i-1],y,x+xs[i],y,-250);
            for(int i=1;i<ys.Length;i++)s.Dimension(x,y+ys[i-1],x,y+ys[i],-250,true);
            if(xs.Length>2)s.Dimension(x,y,x+m.Width,y,-450);if(ys.Length>2)s.Dimension(x,y,x,y+m.Height,-450,true);
        }
        private static void AppendClippedLine(Sheet s,Primitive line,double minX,double minY,double maxX,double maxY)
        {
            if (line.Kind == "circle")
            {
                double r = line.Size / 2;
                if (line.X - r >= minX && line.X + r <= maxX && line.Y - r >= minY && line.Y + r <= maxY)
                {
                    s.Items.Add(line);
                    return;
                }
                // 剪裁边截断孔时，按真实十六条边剪裁，不能补成整孔。
                double ax = line.X + r, ay = line.Y;
                for (int i = 1; i <= 16; i++)
                {
                    double bx = line.X + r*Math.Cos(i*Math.PI/8), by = line.Y + r*Math.Sin(i*Math.PI/8);
                    AppendClippedLine(s, new Primitive { Kind = "line", Role = line.Role, Hidden = line.Hidden,
                        X = ax, Y = ay, X2 = bx, Y2 = by }, minX, minY, maxX, maxY);
                    ax = bx; ay = by;
                }
                return;
            }
            double dx=line.X2-line.X,dy=line.Y2-line.Y,lo=0,hi=1;
            var a=new[]{-dx,dx,-dy,dy};var b=new[]{line.X-minX,maxX-line.X,line.Y-minY,maxY-line.Y};
            for(int i=0;i<4;i++)
            {
                if(Math.Abs(a[i])<1e-10){if(b[i]<0)return;continue;}
                double t=b[i]/a[i];if(a[i]<0)lo=Math.Max(lo,t);else hi=Math.Min(hi,t);if(lo>=hi)return;
            }
            s.Items.Add(new Primitive{Kind="line",Role=line.Role,Hidden=line.Hidden,X=line.X+lo*dx,Y=line.Y+lo*dy,X2=line.X+hi*dx,Y2=line.Y+hi*dy});
        }
        private static void DrawFeatureDimensions(Sheet s,RebarMember m,List<double[]> mesh,List<GrooveRegion> regions)
        {
            var points=mesh.SelectMany(t=>Enumerable.Range(0,3).Select(i=>new[]{t[3*i],t[3*i+1]})).ToList();
            double left=points.Min(q=>q[0]),right=points.Max(q=>q[0]),bottom=points.Min(q=>q[1]),top=points.Max(q=>q[1]);
            var xs=new List<double>{left,right};var ys=new List<double>{bottom,top};
            foreach(var opening in m.Openings??new List<double[]>()){xs.Add(opening[0]);xs.Add(opening[2]);ys.Add(opening[1]);ys.Add(opening[3]);}
            foreach(var region in regions){xs.Add(region.Points.Min(q=>q[0]));xs.Add(region.Points.Max(q=>q[0]));ys.Add(region.Points.Min(q=>q[1]));ys.Add(region.Points.Max(q=>q[1]));}
            var xx=xs.Select(v=>Math.Round(v,2)).Distinct().OrderBy(v=>v).ToArray();var yy=ys.Select(v=>Math.Round(v,2)).Distinct().OrderBy(v=>v).ToArray();
            for(int i=1;i<xx.Length;i++)s.Dimension(xx[i-1],bottom,xx[i],bottom,-250);
            for(int i=1;i<yy.Length;i++)s.Dimension(left,yy[i-1],left,yy[i],-250,true);
            if(xx.Length>2)s.Dimension(left,bottom,right,bottom,-500);if(yy.Length>2)s.Dimension(left,bottom,left,top,-500,true);
        }
    }
}
