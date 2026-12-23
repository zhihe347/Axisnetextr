using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    public sealed class RebarDrawingRun
    {
        public string ModelFingerprint {get;set;}
        public string DraftFingerprint {get;set;}
        public string GeneratedAt {get;set;}
        public List<string> FloorIds {get;set;}=new List<string>();
        public List<string> ElementIds {get;set;}=new List<string>();
        public Dictionary<string,string> DetailCodes {get;set;}
        public Dictionary<string,string> NodeCodes {get;set;}
        public List<string> PlanFloorIds {get;set;}
        public Dictionary<string,string> DetailLocations {get;set;}
        public Dictionary<string,string> NodeLocations {get;set;}
    }
    // Plain CAD entities only: no wall/slab copies are added to the structural model.
    public static partial class RebarNativeDrawings
    {
        private const string DrawingTag="easybim-native-drawing/2:";
        public sealed class Primitive
        {
            public string Kind,Text,Role;
            internal string DrawingCode;
            internal bool IsBarTable;
            public double X,Y,X2,Y2,Size,Angle;
            public bool Hidden;
        }
        public sealed class Sheet
        {
            public bool AtModelCoordinates;
            public double PlotScale=25;
            public string FloorId,Title;
            public string LineRole="轮廓";
            public List<Primitive> Items=new List<Primitive>();
            internal List<DrawingPage> Pages = new List<DrawingPage>();
            private readonly List<double[]> dimensionTextBounds=new List<double[]>();
            private readonly List<Tuple<int,bool>> blocks=new List<Tuple<int,bool>>();
            public void BeginBlock(bool fullRow=false){blocks.Add(Tuple.Create(Items.Count,fullRow));dimensionTextBounds.Clear();}
            public int RemoveDuplicateLines()
            {
                var seen = new HashSet<(string, bool, long, long, long, long)>();
                int before = Items.Count;
                long Mm(double value) => (long)Math.Round(value * 1000);
                Items.RemoveAll(p =>
                {
                    if (!AtModelCoordinates && p.Kind == "circle" && (p.Role == "钢板" || p.Role == "轮廓"))
                        return !seen.Add((p.Role, p.Hidden, Mm(p.X), Mm(p.Y), Mm(p.Size), long.MinValue));
                    if (p.Kind != "line") return false;
                    long ax = Mm(p.X), ay = Mm(p.Y), bx = Mm(p.X2), by = Mm(p.Y2);
                    bool forward = ax < bx || (ax == bx && ay <= by);
                    return !seen.Add(forward ? (p.Role,p.Hidden,ax,ay,bx,by) : (p.Role,p.Hidden,bx,by,ax,ay));
                });
                return before - Items.Count;
            }
            public void ArrangeBlocks()
            {
                double x=0,y=0,rowHeight=0;
                for(int b=0;b<blocks.Count;b++)
                {
                    int start = blocks[b].Item1;
                    var items = Items.GetRange(start, (b+1 < blocks.Count ? blocks[b+1].Item1 : Items.Count) - start);
                    if(items.Count==0)continue;
                    var bounds=DrawingBounds(items);
                    double minX=bounds[0],minY=bounds[1],maxX=bounds[2],maxY=bounds[3];
                    double width=maxX-minX,height=maxY-minY;
                    if(x>0&&(blocks[b].Item2||x+width>30000)){y-=rowHeight+1000;x=0;rowHeight=0;}
                    double dx=x-minX,dy=y-maxY;
                    foreach(var t in items){t.X+=dx;t.Y+=dy;if(t.Kind=="line"){t.X2+=dx;t.Y2+=dy;}}
                    rowHeight=Math.Max(rowHeight,height);x+=width+1000;
                    if(blocks[b].Item2){y-=rowHeight+1000;x=0;rowHeight=0;}
                }
                blocks.Clear();
            }
            public void Line(double x,double y,double a,double b){Items.Add(new Primitive{Kind="line",Role=LineRole,X=x,Y=y,X2=a,Y2=b});}
            public void Text(double x,double y,string text,double height=100){Items.Add(new Primitive{Kind="text",Role="文字",X=x,Y=y,Text=text,Size=height});}
            public void Circle(double x,double y,double diameter){Items.Add(new Primitive{Kind="circle",Role="孔位",X=x,Y=y,Size=diameter});}
            public void Rect(double x,double y,double w,double h){Line(x,y,x+w,y);Line(x+w,y,x+w,y+h);Line(x+w,y+h,x,y+h);Line(x,y+h,x,y);}
            public void Dim(double x,double y,double length){AlignedDimension(x,y,x+length,y,0);}
            public void HiddenLine(double x,double y,double a,double b)
            {
                double dx=a-x,dy=b-y,length=Math.Sqrt(dx*dx+dy*dy);if(length<0.01)return;
                Items.Add(new Primitive{Kind="line",Role=LineRole,X=x,Y=y,X2=a,Y2=b,Hidden=true});
            }
            public void AlignedDimension(double x1,double y1,double x2,double y2,double offset)
            {
                double dx=x2-x1,dy=y2-y1,length=Math.Sqrt(dx*dx+dy*dy);if(length<0.01)return;
                double ux=dx/length,uy=dy/length,nx=-uy,ny=ux,sgn=offset<0?-1:1;
                double ox=nx*offset,oy=ny*offset,gap=PlotScale,extension=2*PlotScale,tick=2.5*PlotScale/2/Math.Sqrt(2),height=2.5*PlotScale;
                int start=Items.Count;
                if(Math.Abs(offset)>gap){Line(x1+nx*sgn*gap,y1+ny*sgn*gap,x1+ox+nx*sgn*extension,y1+oy+ny*sgn*extension);Line(x2+nx*sgn*gap,y2+ny*sgn*gap,x2+ox+nx*sgn*extension,y2+oy+ny*sgn*extension);}
                Line(x1+ox,y1+oy,x2+ox,y2+oy);
                foreach(var q in new[]{new[]{x1+ox,y1+oy},new[]{x2+ox,y2+oy}})Line(q[0]-(ux+nx)*tick,q[1]-(uy+ny)*tick,q[0]+(ux+nx)*tick,q[1]+(uy+ny)*tick);
                double angle=Math.Atan2(uy,ux);if(angle>Math.PI/2||angle<=-Math.PI/2)angle+=Math.PI;
                string label=N(length);double width=label.Length*height*0.65,tx=(x1+x2)/2+ox,ty=(y1+y2)/2+oy;
                if(length<width+2*PlotScale){tx=x2+ox+ux*(width/2+2*PlotScale);ty=y2+oy+uy*(width/2+2*PlotScale);Line(x2+ox,y2+oy,tx,ty);}
                double vx=Math.Cos(angle),vy=Math.Sin(angle);
                double initialX=tx,initialY=ty,halfX=Math.Abs(vx)*width/2+Math.Abs(vy)*height,halfY=Math.Abs(vy)*width/2+Math.Abs(vx)*height;
                for(int attempt=0;attempt<30;attempt++)
                {
                    var bounds=new[]{tx-halfX-PlotScale,ty-halfY-PlotScale,tx+halfX+PlotScale,ty+halfY+PlotScale};
                    if(!dimensionTextBounds.Any(r=>bounds[0]<r[2]&&bounds[2]>r[0]&&bounds[1]<r[3]&&bounds[3]>r[1])){dimensionTextBounds.Add(bounds);break;}
                    tx+=nx*sgn*4*PlotScale;ty+=ny*sgn*4*PlotScale;
                    if(attempt==29)throw new InvalidOperationException("尺寸数字过密，需要局部放大详图。");
                }
                if(Math.Abs(tx-initialX)+Math.Abs(ty-initialY)>0.01)Line(initialX,initialY,tx,ty);
                Text(tx-vx*width/2-vy*PlotScale,ty-vy*width/2+vx*PlotScale,label,height);Items.Last().Angle=angle;
                for(int i=start;i<Items.Count;i++)Items[i].Role="尺寸";
            }
            public void Dimension(double x1,double y1,double x2,double y2,double offset,bool vertical=false)
            {
                AlignedDimension(x1,y1,x2,y2,vertical?-offset:offset);
            }
        }
        private static string N(double x){return x.ToString("0.##",CultureInfo.InvariantCulture);}
        private static List<Sheet> BuildLegacy(RebarProject p,string floorName)
        {
            RebarWorkflow.EnsureDisplayNumbers(p);
            var output=new List<Sheet>();
            foreach(var floor in p.Model.Members.Where(m=>string.IsNullOrWhiteSpace(floorName)||m.Floor==floorName).GroupBy(m=>m.FloorId))
            {
                var rows=floor.ToList();
                if(rows.Any(m=>m.Geometry.Length<(m.Kind=="wall"?6:9)))throw new InvalidOperationException("构件定位坐标不足，请刷新模型："+floor.First().Floor);
                var s=new Sheet{FloorId=floor.Key,Title=floor.First().Floor};output.Add(s);
                s.BeginBlock(true);
                double minX=rows.Min(m=>m.Geometry.Where((v,i)=>i%3==0).Min()),minY=rows.Min(m=>m.Geometry.Where((v,i)=>i%3==1).Min());
                double maxX=rows.Max(m=>m.Geometry.Where((v,i)=>i%3==0).Max()),maxY=rows.Max(m=>m.Geometry.Where((v,i)=>i%3==1).Max());
                s.Text(0,maxY-minY+1500,s.Title+" · 布置、构件、连接及明细 · 草稿",180);
                s.Text(0,maxY-minY+1100,"生成时间 "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"；方案修订 "+p.Revision+"；单位 mm；未完成设计与加工审核");
                s.Text(0,maxY-minY+900,"图层：轮廓青 / 钢筋绿 / 尺寸黄 / 文字灰 / 钢板紫 / 孔位红",80);
                s.Text(0,maxY-minY+700,"01 构件布置（模型 XY 投影，轴网与洞口见原模型）",150);
                foreach(var m in rows)
                {
                    var g=m.Geometry;var pts=new List<Tuple<double,double>>();
                    if(m.Kind=="wall")
                    {
                        double dx=g[3]-g[0],dy=g[4]-g[1],len=Math.Sqrt(dx*dx+dy*dy);
                        if(len<0.001)throw new InvalidOperationException("墙板轴线长度为零："+m.Name);
                        double nx=-dy/len*m.Thickness/2,ny=dx/len*m.Thickness/2;
                        pts.Add(Tuple.Create(g[0]+nx,g[1]+ny));pts.Add(Tuple.Create(g[3]+nx,g[4]+ny));pts.Add(Tuple.Create(g[3]-nx,g[4]-ny));pts.Add(Tuple.Create(g[0]-nx,g[1]-ny));
                    }
                    else for(int i=0;i+2<g.Length;i+=3)pts.Add(Tuple.Create(g[i],g[i+1]));
                    for(int i=0;i<pts.Count;i++){var a=pts[i];var b=pts[(i+1)%pts.Count];s.Line(a.Item1-minX,a.Item2-minY,b.Item1-minX,b.Item2-minY);}
                    s.Text(pts.Average(t=>t.Item1)-minX,pts.Average(t=>t.Item2)-minY,m.Name,100);
                }
                var floorConnections=p.Model.Connections.Where(c=>string.IsNullOrEmpty(c.FloorId)?c.Floor==s.Title:c.FloorId==floor.Key).ToList();
                for(int i=0;i<floorConnections.Count;i++){var c=floorConnections[i];if(c.Geometry.Length>=3){double cx=c.Geometry[0]-minX,cy=c.Geometry[1]-minY;s.Circle(cx,cy,120);s.Text(cx+80,cy+80,"P-"+(i+1).ToString("D3"),65);}}
                double y=-2500;
                s.BeginBlock(true);
                s.Text(0,y,"02 构件尺寸与配筋草图（单位 mm；分布筋示意，不代替加工形状）",150);y-=1000;
                foreach(var m in rows)
                {
                    s.BeginBlock();
                    double h=m.Kind=="wall"?m.Height:m.Thickness;
                    s.Text(0,y+500,m.Name+"  "+m.Material+"  "+m.Dimensions+" mm",130);
                    if(m.Kind=="wall")DrawPanelFace(s,m,0,y-h,true);
                    else {s.Rect(0,y-h,m.Width,h);s.Dimension(0,y-h,m.Width,y-h,-250);s.Dimension(0,y-h,0,y,-350,true);}
                    s.Text(0,y+180,"正视包络",80);
                    double x=m.Width+1100;
                    s.Rect(x,y-(m.Kind=="wall"?h:m.Thickness),m.Kind=="wall"?m.Thickness:m.Height,m.Kind=="wall"?h:m.Thickness);s.Text(x,y+180,"侧视包络",80);
                    double planH=m.Kind=="wall"?m.Thickness:m.Height;
                    double planY=y-h-900;s.Rect(0,planY-planH,m.Width,planH);s.Text(0,planY+180,"俯视包络",80);
                    s.Dimension(0,planY-planH,m.Width,planY-planH,-250);s.Dimension(0,planY-planH,0,planY,-350,true);
                    var draft=p.Drafts.FirstOrDefault(d=>d.MemberUid==m.Uid);
                    double textY=y-300;double textX=x+(m.Kind=="wall"?m.Thickness:m.Height)+500;
                    if(draft==null||draft.ModelFingerprint!=p.Model.Fingerprint)s.Text(textX,textY,draft==null?"缺少配筋草案：未绘制钢筋":"配筋草案已过期：未采用旧配筋");
                    else
                    {
                        ValidateRebar(draft,m);
                        s.Text(textX,textY,"配筋草案参数（未验算）  "+draft.SteelGrade+"  保护层 "+(draft.Cover.HasValue?N(draft.Cover.Value):"待补"));
                        foreach(var group in draft.Groups){textY-=180;s.Text(textX,textY,group.Face+" / "+group.Direction+"  D"+N(group.Diameter.Value)+" @ "+N(group.Spacing.Value)+"  As="+N(group.AreaPerMetre.Value)+" mm2/m"+(group.Locked?" [人工锁定]":""));}
                        textY-=180;s.Text(textX,textY,"下料长度、锚固、搭接、洞口附加筋：待补");
                        if(draft.Cover.HasValue&&(m.Kind=="wall"||IsRectangularSlab(m)))
                        {
                            int faceIndex=0;
                            foreach(var face in draft.Groups.GroupBy(g=>g.Face))
                            {
                                double bx=textX+faceIndex*(m.Width+1800),by=planY-planH-m.Height-1100;
                                s.Text(bx,by+(m.Kind=="wall"?m.Height:m.Height)+180,face.Key+" 分布筋中心线示意",85);
                                DrawPanelFace(s,m,bx,by,true);
                                foreach(var group in face)DrawBars(s,m,group,draft.Cover.Value,bx,by);
                                int labelIndex=0;
                                foreach(var group in face){s.Text(bx,by-850-labelIndex*150,face.Key+" / "+group.Direction+"  "+draft.SteelGrade+"  D"+N(group.Diameter.Value)+" @ "+N(group.Spacing.Value)+(group.Locked?" [人工锁定]":""),75);labelIndex++;}
                                if(m.Kind=="wall"&&(m.Openings?.Count??0)>0)s.Text(bx,by-1250,"洞口边界为轮廓线；洞边附加筋及锚固参数待设计补齐",70);
                                faceIndex++;
                            }
                            planY-=m.Height+900;
                        }
                        else if(!draft.Cover.HasValue)s.Text(textX,textY-200,"保护层未填写：已列出锁定参数，暂不推定钢筋定位；请填写保护层后重新生成",85);
                        else if(m.Kind=="slab"&&!IsRectangularSlab(m))s.Text(textX,textY-200,"非矩形板：配筋图待按实际边界深化，不绘制矩形替代网格");
                    }
                    y=planY-planH-1500;
                    s.BeginBlock();DrawConstruction(s,m);
                }
                s.BeginBlock(true);
                s.Text(0,y,"03 连接钢板尺寸草图（实际参数；弯折、焊缝、安装详图待补）",150);y-=900;
                int plateIndex=0;
                foreach(var c in floorConnections)
                {
                    s.BeginBlock();
                    int detailStart=s.Items.Count;
                    s.LineRole="钢板";
                    var j=JObject.Parse(c.Parameters);string id="P-"+(++plateIndex).ToString("D3");
                    s.Text(0,y,id+" "+c.Type+"  UID "+c.Uid,110);
                    double width=(double?)(j["PlateWidth"]??j["BaseHeight"])??0;
                    double length=(double?)(j["PlateHeight"]??j["LegLength"])??0;
                    if(j["BaseWidth"]!=null)length=2*(double)j["BaseWidth"]+((double?)j["CenterGap"]??0);
                    var sizes=j.Properties().Where(t=>t.Value.Type==JTokenType.Float||t.Value.Type==JTokenType.Integer).Where(t=>t.Name.Contains("Length")||t.Name.Contains("Width")||t.Name.Contains("Height")||t.Name.Contains("Thickness")||t.Name.Contains("Diameter")||t.Name.Contains("Edge")||t.Name.Contains("Gap"));
                    double rowY=y-200;
                    foreach(var property in sizes){s.Text(5000,rowY,property.Name+" = "+property.Value,85);rowY-=140;}
                    // Rectangular plates are depicted at real dimensions. L plates use separate leg rectangles,
                    // explicitly not an invented developed blank or bend allowance.
                    double l1=(double?)(j["Leg1Length"]??j["WallLegLength"])??0,l2=(double?)(j["Leg2Length"]??j["SlabLegLength"])??0;
                    if(l1>0&&l2>0)
                    {
                        double breadth=(double?)(j["PlateWidth"]??j["PlateHeight"])??0;
                        if(breadth>0){DrawPlate(s,j,0,y-300-l1,breadth,l1,j["Leg1Length"]!=null?"corner":"leg");DrawPlate(s,j,breadth+2200,y-300-l2,breadth,l2,j["Leg1Length"]!=null?"corner":"leg");s.Text(0,y-180,"两肢正投影，非展开下料图",70);}
                    }
                    else if(width>0&&length>0){DrawPlate(s,j,0,y-300-length,width,length,j["BaseWidth"]!=null?"slab":j["LeftBolt"]!=null?"straight":"cover");}
                    else s.Text(0,y-300,"当前类型仅列参数，轮廓待补");
                    double detailBottom=s.Items.Skip(detailStart).Min(t=>t.Kind=="line"?Math.Min(t.Y,t.Y2):t.Y);
                    s.Text(0,detailBottom-250,"孔位取模型几何参数；材质、弯折展开、加工公差、焊缝及配对关系待审核",85);
                    y=detailBottom-800;
                }
                s.BeginBlock(true);
                s.Text(0,y,"04 材料与加工信息表（数量按模型；未提供的加工量不推定）",150);y-=350;
                s.Text(0,y,"构件编号 | 类型 | 混凝土 | 外包尺寸 mm | 数量",100);y-=220;
                foreach(var m in rows){s.Text(0,y,m.Name+" | "+m.KindLabel+" | "+m.Material+" | "+m.Dimensions+" | 1");y-=180;}
                y-=200;s.Text(0,y,"钢板：本层 "+plateIndex+" 块，逐件参数见第03区；螺栓规格/数量、钢筋下料/重量、焊缝与防腐待补。",100);
                if(s.Items.Count>100000)throw new InvalidOperationException("楼层图元过多，请分层生成。");
                s.ArrangeBlocks();
            }
            return output;
        }
        private static void ValidateRebar(RebarDraft d,RebarMember m)
        {RebarWorkflow.ValidateDraft(d);if(d.Cover.HasValue&&2*d.Cover.Value>=m.Thickness)throw new InvalidOperationException(m.Name+" 保护层无效");}
        public static void DrawPanelFace(Sheet s,RebarMember m,double x,double y,bool dimensions)
        {
            if(m.Kind=="slab"&&!IsRectangularSlab(m))
            {
                var points=Enumerable.Range(0,4).Select(i=>LocalPoint(m,new[]{m.Geometry[3*i],m.Geometry[3*i+1],m.Geometry[3*i+2]})).ToList();
                double sign=points.Sum(v=>v[1])<0?-1:1;
                for(int i=0;i<4;i++){var a=points[i];var b=points[(i+1)%4];s.Line(x+a[0],y+sign*a[1],x+b[0],y+sign*b[1]);}
                s.Text(x,y-400,"异形板：按实际边界深化配筋",65);
                return;
            }
            var holes=m.Kind=="wall"?(m.Openings??new List<double[]>()):new List<double[]>();
            foreach(var h in holes)if(h.Length!=4||h.Any(v=>!RebarWorkflow.Finite(v))||h[0]<0||h[1]<0||h[2]>m.Width||h[3]>m.Height||h[2]<=h[0]||h[3]<=h[1])throw new InvalidOperationException("洞口尺寸超出构件："+m.Name);
            s.Line(x,y,x,y+m.Height);s.Line(x,y+m.Height,x+m.Width,y+m.Height);s.Line(x+m.Width,y+m.Height,x+m.Width,y);
            var bottom=new List<Tuple<double,double>>{Tuple.Create(0.0,m.Width)};
            foreach(var h in holes.Where(h=>h[1]<0.01))bottom=bottom.SelectMany(a=>new[]{Tuple.Create(a.Item1,Math.Min(a.Item2,h[0])),Tuple.Create(Math.Max(a.Item1,h[2]),a.Item2)}).Where(a=>a.Item2>a.Item1).ToList();
            foreach(var a in bottom)s.Line(x+a.Item1,y,x+a.Item2,y);
            int index=0;
            foreach(var h in holes)
            {
                s.Line(x+h[0],y+h[1],x+h[0],y+h[3]);s.Line(x+h[0],y+h[3],x+h[2],y+h[3]);s.Line(x+h[2],y+h[3],x+h[2],y+h[1]);
                if(h[1]>0.01)s.Line(x+h[0],y+h[1],x+h[2],y+h[1]);
                s.Text(x+h[0]+80,y+(h[1]+h[3])/2,"洞口 "+(++index),65);
            }
            if(!dimensions)return;
            var xs=new[]{0.0,m.Width}.Concat(holes.SelectMany(h=>new[]{h[0],h[2]})).Distinct().OrderBy(v=>v).ToArray();
            var ys=new[]{0.0,m.Height}.Concat(holes.SelectMany(h=>new[]{h[1],h[3]})).Distinct().OrderBy(v=>v).ToArray();
            for(int i=1;i<xs.Length;i++)s.Dimension(x+xs[i-1],y,x+xs[i],y,-220);
            for(int i=1;i<ys.Length;i++)s.Dimension(x,y+ys[i-1],x,y+ys[i],-220,true);
            if(xs.Length>2)s.Dimension(x,y,x+m.Width,y,-520);
            if(ys.Length>2)s.Dimension(x,y,x,y+m.Height,-550,true);
        }
        private static void DrawConstruction(Sheet s,RebarMember m)
        {
            s.Text(0,500,m.Name+" 构造截面与模型尺寸",110);
            if(string.IsNullOrWhiteSpace(m.DetailParameters)){s.Text(0,250,"缺少构造快照，请刷新模型；不推定企口尺寸",85);return;}
            var j=JObject.Parse(m.DetailParameters);
            double ty=180;
            var names=new Dictionary<string,string>{{"Thickness","板厚"},{"Elevation","板顶标高"},{"HasNotch","启用内侧搭接"},{"LapWidth","搭接宽度"},{"LapDepth","搭接深度"},{"HasRabbet","启用顶部企口"},{"RabbetTopWidth","顶部企口上宽"},{"RabbetBottomWidth","顶部企口下宽"},{"RabbetDepth","顶部企口深度"},{"HasBottomRabbet","启用底部企口"},{"BottomRabbetTopWidth","底部企口上宽"},{"BottomRabbetBottomWidth","底部企口下宽"},{"BottomRabbetDepth","底部企口高度"},{"HasParapetWall","启用女儿墙"},{"ParapetWallHeight","女儿墙高度"},{"TopStartOffset","顶部起点偏移"},{"TopEndOffset","顶部终点偏移"},{"BotStartOffset","底部起点偏移"},{"BotEndOffset","底部终点偏移"}};
            foreach(var kv in names)if(j[kv.Key]!=null){s.Text(1100,ty,kv.Value+"："+j[kv.Key]+(j[kv.Key].Type==JTokenType.Boolean?"":" mm"),80);ty-=150;}
            if(m.Kind!="wall"){s.Rect(0,-m.Thickness,700,m.Thickness);s.Text(0,-m.Thickness-200,"板厚截面（横向截短）",75);s.Text(0,-m.Thickness-350,"槽口、支座等未建模细节不推定",75);return;}
            Func<string,double> n=k=>(double?)j[k]??0;
            Func<string,bool> on=k=>(bool?)j[k]==true;
            double h=m.Height+n("TopStartOffset")-n("BotStartOffset"),top=h+(on("HasParapetWall")?n("ParapetWallHeight"):0),t=m.Thickness;
            var pts=new List<Tuple<double,double>>();Action<double,double> add=(x,z)=>pts.Add(Tuple.Create(x,z));
            add(0,0);
            if(on("HasNotch")){add(0,h-n("LapDepth"));add(n("LapWidth"),h-n("LapDepth"));add(n("LapWidth"),top);}else add(0,top);
            if(on("HasRabbet")){add(t-n("RabbetTopWidth"),top);add(t-n("RabbetBottomWidth"),top-n("RabbetDepth"));add(t,top-n("RabbetDepth"));}else add(t,top);
            if(on("HasBottomRabbet")){add(t,-n("BottomRabbetDepth"));add(t-n("BottomRabbetBottomWidth"),-n("BottomRabbetDepth"));add(t-n("BottomRabbetTopWidth"),0);}else add(t,0);
            // Same start-section profile as EbWallPanel.CalSolid; normalize inside to left.
            for(int i=0;i<pts.Count;i++){var a=pts[i];var b=pts[(i+1)%pts.Count];s.Line(a.Item1,a.Item2-top,b.Item1,b.Item2-top);}
            s.Text(0,200,"内侧 → 外侧；起点截面",75);
            s.Dim(0,-top-350,t);
            s.Text(0,-top-600,"按模型构造参数绘制；连接切槽及钢筋锚固另需深化",70);
        }
        private static void DrawBars(Sheet s,RebarMember m,RebarGroup group,double cover,double x,double y)
        {
            if(m.Kind=="slab"&&!IsRectangularSlab(m))return;
            bool vertical=group.Direction=="竖向"||group.Direction=="Y";
            if(!vertical&&group.Direction!="水平"&&group.Direction!="X"){s.Text(x,y-250,"方向未识别："+group.Direction);return;}
            double inset=cover+group.Diameter.Value/2,span=vertical?m.Width:m.Height,length=vertical?m.Height:m.Width;
            if(inset*2>=Math.Min(span,length))throw new InvalidOperationException(m.Name+" 保护层无法容纳分布筋");
            int count=(int)Math.Floor((span-2*inset)/group.Spacing.Value)+1;
            if(count>1000)throw new InvalidOperationException(m.Name+" 钢筋线数过多，请核对间距");
            for(int i=0;i<count;i++)
            {
                double pos=inset+i*group.Spacing.Value;
                var intervals=new List<Tuple<double,double>>{Tuple.Create(inset,length-inset)};
                foreach(var hole in m.Kind=="wall"?(m.Openings??new List<double[]>()):new List<double[]>())
                {
                    if(pos<(vertical?hole[0]:hole[1])-inset||pos>(vertical?hole[2]:hole[3])+inset)continue;
                    double lo=(vertical?hole[1]:hole[0])-inset,hi=(vertical?hole[3]:hole[2])+inset;
                    intervals=intervals.SelectMany(a=>new[]{Tuple.Create(a.Item1,Math.Min(a.Item2,lo)),Tuple.Create(Math.Max(a.Item1,hi),a.Item2)}).Where(a=>a.Item2>a.Item1).ToList();
                }
                foreach(var a in intervals){if(vertical)s.Line(x+pos,y+a.Item1,x+pos,y+a.Item2);else s.Line(x+a.Item1,y+pos,x+a.Item2,y+pos);s.Items[s.Items.Count-1].Role="钢筋";}
            }
        }
        public static float NativeTextHeight(double modelHeight,int viewScale)
        {
            if(viewScale<=0||!RebarWorkflow.Finite(modelHeight)||modelHeight<=0)throw new InvalidOperationException("文字高度或视图比例无效");
            // GuiDB uses paper text size: CalSolid multiplies Height by ViewSc * 1.5.
            return (float)(modelHeight/(viewScale*1.5));
        }
        public static int RoleColor(string role)
        {
            switch(role){case "图框":return 8;case "平面引线":return 4;case "平面编号":return 3;case "轮廓":return 4;case "钢筋":return 3;case "尺寸":return 2;case "钢板":return 6;case "剖切":return 7;case "剖面填充":return 8;case "孔位":return 1;case "凹槽":return 5;default:return 9;}
        }
        public static List<DbElement> ToNative(Sheet sheet,double dx,double dy,int viewScale=100,Dictionary<string,int> layers=null,int hiddenStyle=4)
        {
            var elements=new List<DbElement>();
            double scale=sheet.AtModelCoordinates?1:viewScale/sheet.PlotScale;
            foreach(var p in sheet.Items)
                elements.Add(ConvertPrimitive(sheet, p, dx, dy, scale, viewScale, layers, hiddenStyle));
            return elements;
        }
        // Keep annotations independent. Geometry is packed into local, single-layer native
        // blocks: the SDK's view insertion scans an ever-growing List for every entity.
        // Blocks retain the original child entities (including hidden styles), not a bitmap.
        public static List<Sheet> NativeGeometryBatches(Sheet sheet)
        {
            var output=new List<Sheet>();
            var loose=new Sheet{FloorId=sheet.FloorId,Title=sheet.Title,PlotScale=sheet.PlotScale,AtModelCoordinates=sheet.AtModelCoordinates};
            output.Add(loose);
            var active=new Dictionary<Tuple<string,bool,double,double>,Sheet>();
            foreach(var p in sheet.Items)
            {
                if(sheet.AtModelCoordinates || (p.Kind!="line"&&p.Kind!="circle") ||
                    p.Role=="尺寸" || p.Role=="文字" || p.Role=="平面引线" || p.Role=="平面编号")
                {loose.Items.Add(p);continue;}
                // Spatial tiles prevent an entire floor becoming one difficult-to-edit block.
                var key=Tuple.Create(p.Role??"",p.Hidden,Math.Floor(p.X/2000),Math.Floor(p.Y/2000));
                Sheet batch;
                if(!active.TryGetValue(key,out batch)||batch.Items.Count>=1024)
                {
                    batch=new Sheet{FloorId=sheet.FloorId,Title=sheet.Title,PlotScale=sheet.PlotScale};
                    active[key]=batch;output.Add(batch);
                }
                batch.Items.Add(p);
            }
            return output;
        }
        private static List<DbElement> ToNativePacked(Sheet sheet,double dx,double dy,View view,Dictionary<string,int> layers,int hiddenStyle)
        {
            var result=new List<DbElement>();int blocks=0;
            var batches=NativeGeometryBatches(sheet);
            foreach(var batch in batches)
            {
                var children=ToNative(batch,dx,dy,view.ViewScale,layers,hiddenStyle);
                if(children.Count<8 || ReferenceEquals(batch,batches[0]))
                {result.AddRange(children);continue;}
                // Register the definition so project save/reopen retains all child geometry.
                // A zero insertion point preserves all model coordinates without a second move.
                var block=new ElementBlock(new DbPt(0,0),children,"EB详图-"+batch.Items[0].Role+"-"+Guid.NewGuid().ToString("N"),true,view);
                block.IfShowBorder=false;block.ifCanEdit=true;
                block.LayerId=children[0].LayerId;
                block.CustomParam=DrawingTag+sheet.FloorId+":图块:"+batch.Items[0].Role;
                result.Add(block);blocks++;
            }
            DrawingTiming("图块组织 "+sheet.Title+" 原始图元 "+sheet.Items.Count+" 顶层对象 "+result.Count+" 图块 "+blocks,0);
            return result;
        }
        public static async System.Threading.Tasks.Task<string> GenerateAsync(ExternalCommandData data,RebarProject p,string floor,Action<string> progress)
        {
            // Host APIs are used only on the calling UI thread. Worker gets detached DTOs.
            var scales=p.Model.Members.Select(m=>m.FloorId).Distinct().ToDictionary(id=>id,id=>data.Document.GetViewByUniqueId(id)?.ViewScale??100);
            progress?.Invoke("计算视图、凹槽与尺寸标注");
            var copy = p.CopyForDrawing();
            var sheets=await System.Threading.Tasks.Task.Run(()=>BuildWithScales(copy,floor,scales));
                return await WriteCheckedAsync(data, p, copy, sheets, scales, progress);
            }

            internal static async System.Threading.Tasks.Task<string> WriteCheckedAsync(ExternalCommandData data,
                RebarProject p, RebarProject copy, List<Sheet> sheets, Dictionary<string,int> scales, Action<string> progress)
            {
                progress?.Invoke("核对模型和出图比例");
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                int revision = copy.Revision;
                if (p.Revision != revision || scales == null ||
                    scales.Any(x => data.Document.GetViewByUniqueId(x.Key)?.ViewScale != x.Value) ||
                    !SameDrawingModel(copy.Model, RebarWorkbenchHost.Capture(data.Document)))
                    throw new InvalidOperationException("模型、方案或视图比例已变化，请刷新后出图。");
            progress?.Invoke("写入 EasyBIM 图元");
            int runCount=copy.DrawingRuns?.Count??0;
            string result = GeneratePrepared(data, copy, sheets, progress);
            if((copy.DrawingRuns?.Count??0)==runCount && copy.Revision==revision)return result;
            PublishDrawingRecords(copy,p);
            return result;
        }
        public static string Generate(ExternalCommandData data,RebarProject p,string floor)
        {
            if(!SameDrawingModel(p.Model,RebarWorkbenchHost.Capture(data.Document)))throw new InvalidOperationException("构件或实体已变化，请刷新后生成。");
            var scales=p.Model.Members.Select(m=>m.FloorId).Distinct().ToDictionary(id=>id,id=>data.Document.GetViewByUniqueId(id)?.ViewScale??100);
            var copy = p.CopyForDrawing();
            var sheets=BuildWithScales(copy,floor,scales);
            string result=GeneratePrepared(data,copy,sheets);
            if(copy.Revision!=p.Revision)PublishDrawingRecords(copy,p);
            return result;
        }
        private static void PublishDrawingRecords(RebarProject copy,RebarProject p)
        {
            p.DrawingTypeNumbers=copy.DrawingTypeNumbers;
            p.DisplayNumbers=copy.DisplayNumbers;
            p.DrawingRuns=copy.DrawingRuns;
            p.Sheets=copy.Sheets;
            p.NextSheetNumber=copy.NextSheetNumber;
            p.Revision=copy.Revision;
            p.History=copy.History;
            p.Drafts=copy.Drafts;
        }
        private static string GeneratePrepared(ExternalCommandData data, RebarProject p, List<Sheet> sheets, Action<string> progress = null)
        {
            var definitions=new HashSet<string>(BlockData.GetAllBlockNames(true,false));
            try{return GeneratePreparedCore(data,p,sheets,progress);}
            catch
            {
                // Preparation may fail before any drawing entity is inserted. Do not leave
                // newly registered definitions behind; existing user definitions are untouched.
                var live=new HashSet<string>(sheets.Select(s=>s.FloorId).Distinct().SelectMany(id=>data.Document.GetElements(data.Document.GetViewByUniqueId(id))).OfType<ElementBlock>().Select(b=>b.Name));
                foreach(var name in BlockData.GetAllBlockNames(true,false).Where(n=>!definitions.Contains(n)&&!live.Contains(n)&&n.StartsWith("EB详图-",StringComparison.Ordinal)).ToList())
                {var definition=BlockData.Get(name);if(definition!=null)BlockData.DelData(definition);}
                throw;
            }
        }
        private static string GeneratePreparedCore(ExternalCommandData data, RebarProject p, List<Sheet> sheets, Action<string> progress)
        {
            if(sheets.Count==0)throw new InvalidOperationException("所选楼层没有构件。");
            var recorded=new HashSet<string>((p.DrawingRuns??new List<RebarDrawingRun>()).SelectMany(r=>r.ElementIds??new List<string>()));
            var old=new List<Tuple<View,DbElement>>();
            foreach(var sheet in sheets.GroupBy(s=>s.FloorId).Select(g=>g.First())){var v=data.Document.GetViewByUniqueId(sheet.FloorId);if(v==null)throw new InvalidOperationException("楼层视图已不存在："+sheet.Title);old.AddRange(data.Document.GetElements(v).Where(e=>recorded.Contains(e.UniqueId)||(e.CustomParam??"").StartsWith(DrawingTag,StringComparison.Ordinal)).Select(e=>Tuple.Create(v,e)));}
            foreach(var row in old)recorded.Add(row.Item2.UniqueId);
            var previous=new HashSet<string>(old.Select(r=>r.Item1.UniqueId));
            bool orphan=false;
            foreach(var sheet in sheets.GroupBy(s=>s.FloorId).Select(g=>g.First()))
            {
                var view=data.Document.GetViewByUniqueId(sheet.FloorId);
                if(data.Document.GetElements(view).OfType<GuiDB.Text>().Any(t=>!recorded.Contains(t.UniqueId)&&
                    (t.TextStr??"").StartsWith("02 构件尺寸与配筋草图",StringComparison.Ordinal)))
                {
                    orphan=true;
                    previous.Add(sheet.FloorId);
                }
            }
            bool replace=false;
            if(previous.Count>0)
            {
                string floors=string.Join("、",sheets.Where(s=>previous.Contains(s.FloorId)).Select(s=>s.Title).Distinct());
                var dialog=new DrawingUpdateWindow(floors,old.Count,sheets.Sum(s=>s.Pages.Count),orphan);
                var owner=System.Windows.Application.Current?.Windows.OfType<RebarWorkbenchWindow>().FirstOrDefault(w=>w.IsVisible);
                if(owner!=null)dialog.Owner=owner;
                if(dialog.ShowDialog()!=true)return "已取消出图。";
                replace=dialog.Replace;
                if(!SameDrawingModel(p.Model,RebarWorkbenchHost.Capture(data.Document)))
                    throw new InvalidOperationException("模型已变化，请刷新后出图。");
            }
            sheets=ForUpdate(sheets,previous,replace);
            if(sheets.Count==0)return "平面标注已保留，本次没有新增详图。";
            var layers=new Dictionary<string,int>();
            foreach(var role in new[]{"轮廓","钢筋","尺寸","文字","钢板","孔位","凹槽","剖切","剖面填充","平面引线","平面编号","图框"})
            {
                string name="EB-构件图-"+role;int id=data.Document.GetLayer(name)?.LayerId??0;
                if(id==0)id=data.Document.AddLayer(new Layer(name,RoleColor(role),0,0,LayerType.CurProject));
                layers.Add(role,id);
            }
            var ready=new List<Tuple<View,List<DbElement>>>();
            foreach(var sheet in sheets)
            {
                var view=data.Document.GetViewByUniqueId(sheet.FloorId);if(view==null)throw new InvalidOperationException("楼层视图已不存在："+sheet.Title);
                var existing=data.Document.GetElements(view).Where(e=>!replace||!recorded.Contains(e.UniqueId)).ToList();
                double right=existing.Count==0?0:existing.Max(e=>Math.Max(e.EleArea.MaxX,e.ConPts.Count==0?e.EleArea.MaxX:e.ConPts.Max(pt=>pt.X)));
                if(!sheet.AtModelCoordinates)
                {
                    var annotations=sheets.Where(s=>s.FloorId==sheet.FloorId&&s.AtModelCoordinates).SelectMany(s=>s.Items).ToList();
                    if(annotations.Count>0)right=Math.Max(right,DrawingBounds(annotations)[2]);
                }
                int hiddenStyle=4;var styles=view.Project._lineStyleMgr;
                if(sheet.Items.Any(i=>i.Hidden) && styles.GetName(hiddenStyle)!="HIDDEN")
                {
                    hiddenStyle=Enumerable.Range(0,1024).FirstOrDefault(i=>styles.GetName(i)=="HIDDEN");
                    if(hiddenStyle==0)throw new InvalidOperationException("当前项目缺少 HIDDEN 虚线线型，请加载该线型后生成。");
                }
                var timer=System.Diagnostics.Stopwatch.StartNew();
                string phase = sheet.Title + "  " + (sheet.AtModelCoordinates ? "平面标注" : "构件详图");
                var native = ToEditable(sheet, sheet.AtModelCoordinates ? 0 : right+5000, 0, view.ViewScale, layers, hiddenStyle,
                    (n, total) =>
                    {
                        progress?.Invoke($"{phase}  转换 {n}/{total}");
                        ConnectionPlacementUi.Render();
                    });
                ready.Add(Tuple.Create(view,native));
                DrawingTiming($"创建图元 {phase}  明细 {sheet.Items.Count}  可编辑图元 {native.Count}", timer.ElapsedMilliseconds);
            }
            var added=new List<DbElement>();
            var removed=new List<Tuple<View,DbElement>>();
            using(new Transaction("生成楼层二维图纸草稿"))
            {
                bool prior=TransManager.TransClose;
                try
                {
                    TransManager.TransClose=true;
                    foreach(var row in ready)
                    {
                        var timer = System.Diagnostics.Stopwatch.StartNew();
                        int blockSize = 1024;
                        for (int start = 0; start < row.Item2.Count;)
                        {
                            int length = Math.Min(blockSize, row.Item2.Count-start);
                            var chunk = row.Item2.GetRange(start, length);
                            long before = timer.ElapsedMilliseconds;
                            data.Document.AddElements(chunk, row.Item1);
                            long elapsed = timer.ElapsedMilliseconds - before;
                            added.AddRange(chunk);
                            start += length;
                            progress?.Invoke($"{row.Item1.ViewName}  写入 {start}/{row.Item2.Count}");
                            ConnectionPlacementUi.Render();
                            if (elapsed > 250) blockSize = Math.Max(128, blockSize / 2);
                            else if (elapsed < 60) blockSize = Math.Min(4096, blockSize * 2);
                        }
                        DrawingTiming("批量写入 "+row.Item1.ViewName+" 数量 "+row.Item2.Count,timer.ElapsedMilliseconds);
                        var actualIds=new HashSet<string>(data.Document.GetElements(row.Item1).Select(e=>e.UniqueId));
                        int missing=row.Item2.Count(e=>!actualIds.Contains(e.UniqueId));
                        if(missing>0)throw new InvalidOperationException("图纸写入不完整："+row.Item1.ViewName+"，缺少 "+missing+" 个图元；本次生成将回退。");
                        DrawingTiming("完整性核对 "+row.Item1.ViewName+" 预期 "+row.Item2.Count+" 已写入 "+row.Item2.Count,timer.ElapsedMilliseconds);
                    }
                    if(replace)foreach(var group in old.GroupBy(r=>r.Item1))
                    {
                        var timer=System.Diagnostics.Stopwatch.StartNew();
                        var oldElements = group.Select(r => r.Item2).ToList();
                        for (int i = 0; i < oldElements.Count; i += 1024)
                        {
                            int n = Math.Min(1024, oldElements.Count - i);
                            data.Document.RemoveElements(oldElements.GetRange(i, n));
                            progress?.Invoke($"{group.Key.ViewName}  替换旧图 {i+n}/{oldElements.Count}");
                            ConnectionPlacementUi.Render();
                        }
                        var remaining=new HashSet<string>(data.Document.GetElements(group.Key).Select(e=>e.UniqueId));
                        if(group.Any(r=>remaining.Contains(r.Item2.UniqueId)))throw new InvalidOperationException(group.Key.ViewName+" 的旧图元未能完整替换。");
                        removed.AddRange(group);
                        DrawingTiming("批量替换旧图 "+group.Key.ViewName+" 数量 "+group.Count(),timer.ElapsedMilliseconds);
                    }
                }
                catch
                {
                    // SDK batch calls can fail part way through. Inspect actual membership,
                    // rather than assuming the entire last batch succeeded or failed.
                    if(replace)foreach(var group in old.GroupBy(r=>r.Item1))
                    {
                        var present=new HashSet<string>(data.Document.GetElements(group.Key).Select(e=>e.UniqueId));
                        var missing=group.Where(r=>!present.Contains(r.Item2.UniqueId)).Select(r=>r.Item2).ToList();
                        if(missing.Count>0)data.Document.AddElements(missing,group.Key);
                    }
                    foreach(var group in ready.GroupBy(r=>r.Item1))
                    {
                        var intended=new HashSet<string>(group.SelectMany(r=>r.Item2).Select(e=>e.UniqueId));
                        var inserted=data.Document.GetElements(group.Key).Where(e=>intended.Contains(e.UniqueId)).ToList();
                        if(inserted.Count>0)data.Document.RemoveElements(inserted);
                    }
                    throw;
                }
                finally{TransManager.TransClose=prior;}
            }
            if(p.DrawingRuns==null)p.DrawingRuns=new List<RebarDrawingRun>();
            var run=DescribeRun(sheets);
            run.ModelFingerprint=p.Model.Fingerprint;
            run.DraftFingerprint=RebarWorkflow.Hash(Newtonsoft.Json.JsonConvert.SerializeObject(p.Drafts));
            run.GeneratedAt=DateTime.UtcNow.ToString("o");
            run.ElementIds=added.Select(e=>e.UniqueId).ToList();
            if(replace) RetireDrawings(p.DrawingRuns,run,previous,new HashSet<string>(removed.Select(r=>r.Item2.UniqueId)));
            p.DrawingRuns.Add(run);
            var finishTimer=System.Diagnostics.Stopwatch.StartNew();RebarWorkflow.BuildSheetIndex(p);DrawingTiming("更新图纸目录",finishTimer.ElapsedMilliseconds);
            finishTimer.Restart();data.UI.RedrawAllViews();DrawingTiming("刷新视图",finishTimer.ElapsedMilliseconds);
            string update=replace?"已替换 "+removed.Count+" 个原图元。":previous.Count>0?"原图及原平面标注已保留。":"";
            string result="已生成 "+run.PlanFloorIds.Count+" 层平面标注、"+sheets.Sum(s=>s.Pages.Count)+" 种详图，共 "+added.Count+" 个可编辑图元。"+update;
            RebarWorkflow.Changed(p,result);
            return result;
        }
        private static void DrawingTiming(string stage,long milliseconds)
        {try{System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(),"EasyBIM-drawing-generation.log"),DateTime.Now.ToString("s")+" "+stage+" 耗时 "+milliseconds+"ms"+Environment.NewLine);}catch{}}
        private static bool IsRectangularSlab(RebarMember m)
        {
            var g=m.Geometry;if(g.Length!=12&&g.Length!=15)return false;
            double ax=g[3]-g[0],ay=g[4]-g[1],bx=g[6]-g[3],by=g[7]-g[4];
            return Math.Abs(ax*bx+ay*by)<0.001*Math.Max(1,m.Width*m.Height)&&Math.Abs(g[9]-(g[0]+bx))<0.1&&Math.Abs(g[10]-(g[1]+by))<0.1;
        }
        private static void DrawPlate(Sheet s,JObject j,double x,double y,double w,double h,string kind)
        {
            double u=s.PlotScale;
            if (!(w>0) || !(h>0)) { s.Text(x,y,"尺寸待补",3*u); return; }
            s.Rect(x,y,w,h);
            double d=(double?)j["BoltDiameter"]??0,e=(double?)j["EdgeDist"]??0;
            if(d<=0)
            {
                s.Dimension(x,y,x+w,y,-8*u);
                s.Dimension(x,y,x,y+h,-8*u,true);
                s.Text(x,y-16*u,"孔径待补",3*u);
                return;
            }
            var holes=new List<Tuple<double,double>>();
            if(kind=="corner"){holes.Add(Tuple.Create(w/4,h-EbLShapedPlate.BoltEndDistance));holes.Add(Tuple.Create(3*w/4,h-EbLShapedPlate.BoltEndDistance));}
            else if(kind=="straight")
            {
                double left=(double?)j["LeftW"]??w/2,lb=(double?)j["LeftBolt"]??0,rb=(double?)j["RightBolt"]??0;
                var offsets=j["CustomZOffsets"] as JArray;
                var ys=offsets!=null&&offsets.Count>0?offsets.Select(t=>(double)t+h/2):new[]{h/4,3*h/4};
                var rightOffsets=j["CustomRightZOffsets"] as JArray;
                if (rightOffsets == null || rightOffsets.Count == 0)
                {
                    foreach (var py in ys) { holes.Add(Tuple.Create(left-lb,py)); holes.Add(Tuple.Create(left+rb,py)); }
                }
                else
                {
                    foreach (var py in ys) holes.Add(Tuple.Create(left-lb,py));
                    foreach (var py in rightOffsets) holes.Add(Tuple.Create(left+rb,(double)py+h/2));
                }
            }
            else if(kind=="slab")
            {
                double b=(double)j["BaseWidth"],gap=(double?)j["CenterGap"]??0;
                double[] ys=(int?)j["BoltNumPerSide"]==2?new[]{b/2,h-b/2}:new[]{e,b-e,b+gap+e,h-e};
                foreach(double px in new[]{e,w-e})foreach(double py in ys)holes.Add(Tuple.Create(px,py));
            }
            else
            {
                var custom=j["CustomZOffsets"] as JArray;
                var ys=kind=="cover"&&custom!=null&&custom.Count>0?custom.Select(t=>(double)t+h/2):new[]{e,h-e};
                foreach(double px in new[]{e,w-e})foreach(double py in ys)holes.Add(Tuple.Create(px,py));
            }
            var ordered=holes.OrderBy(p=>p.Item2).ThenBy(p=>p.Item1).ToList();
            for(int i=0;i<ordered.Count;i++)
            {
                var hole=ordered[i];
                double hx=hole.Item1,hy=hole.Item2;
                if(!RebarWorkflow.Finite(hx) || !RebarWorkflow.Finite(hy) ||
                    hx<d/2 || hx>w-d/2 || hy<d/2 || hy>h-d/2)
                    throw new InvalidOperationException("钢板孔位超出轮廓。请核对孔径和边距。");
                if(ordered.Take(i).Any(q=>Math.Pow(hx-q.Item1,2)+Math.Pow(hy-q.Item2,2)<d*d-1e-6))
                    throw new InvalidOperationException("钢板孔位重叠。请核对孔距和孔径。");
                s.Circle(x+hx,y+hy,d);
                double labelX=hx+d/2+1.8*u, labelY=hy+1.2*u;
                if(labelX+4*u<w && labelY+3*u<h && !ordered.Any(q=>q!=hole && q.Item1+d/2>labelX &&
                    q.Item1-d/2<labelX+4*u && q.Item2+d/2>labelY && q.Item2-d/2<labelY+3*u))
                    s.Text(x+labelX,y+labelY,(i+1).ToString("00"),2.3*u);
                string oldRole=s.LineRole;
                s.LineRole="尺寸";
                double r=d/2+u;
                s.Line(x+hx-r,y+hy,x+hx+r,y+hy);
                s.Line(x+hx,y+hy-r,x+hx,y+hy+r);
                s.LineRole=oldRole;
            }
            var xs=new[]{0.0,w}.Concat(holes.Select(p=>p.Item1)).Distinct().OrderBy(v=>v).ToArray();
            var ysAll=new[]{0.0,h}.Concat(holes.Select(p=>p.Item2)).Distinct().OrderBy(v=>v).ToArray();
            // Short pitches are tabulated. Never push one dimension through its neighbour.
            bool Legible(double[] points) => points.Skip(1).Zip(points,(b,a)=>b-a)
                .All(delta=>delta>=u*(N(delta).Length*1.7+3.5));
            bool chainX=Legible(xs), chainY=Legible(ysAll);
            if(chainX)for(int i=1;i<xs.Length;i++)s.Dimension(x+xs[i-1],y,x+xs[i],y,-8*u);
            if(chainY)for(int i=1;i<ysAll.Length;i++)s.Dimension(x,y+ysAll[i-1],x,y+ysAll[i],-8*u,true);
            s.Dimension(x,y,x+w,y,-(chainX?16:8)*u);
            s.Dimension(x,y,x,y+h,-(chainY?16:8)*u,true);
            double thickness=(double?)j["PlateThickness"]??0;
            double side=x+w+16*u;
            if(thickness>0)
            {
                s.Rect(side,y,thickness,h);
                s.Text(side-4*u,y+h+5*u,"t = "+N(thickness),2.8*u);
            }
            double tableX=side+Math.Max(0,thickness)+19*u, top=y+h;
            double row=6.6*u;
            double colA=13*u, colB=Math.Max(17,N(w).Length*2+5)*u, colC=Math.Max(17,N(h).Length*2+5)*u;
            double bottom=top-row*(ordered.Count+1), right=tableX+colA+colB+colC;
            s.Text(tableX,top+5*u,holes.Count+" 孔  Ø"+N(d)+"    左下角为原点",2.8*u);
            string role=s.LineRole;
            s.LineRole="图框";
            foreach(double a in new[]{tableX,tableX+colA,tableX+colA+colB,right})s.Line(a,top,a,bottom);
            for(int i=0;i<=ordered.Count+1;i++)s.Line(tableX,top-row*i,right,top-row*i);
            s.LineRole=role;
            void Cell(int i,double offset,string label) => s.Text(tableX+offset+2*u,top-row*(i+.68),label,2.65*u);
            Cell(0,0,"孔号");Cell(0,colA,"X");Cell(0,colA+colB,"Y");
            for(int i=0;i<ordered.Count;i++)
            {
                Cell(i+1,0,(i+1).ToString("00"));
                Cell(i+1,colA,N(ordered[i].Item1));
                Cell(i+1,colA+colB,N(ordered[i].Item2));
            }
            s.Text(tableX,bottom-6.5*u,"加工孔径及配合间隙待核",2.65*u);
        }
    }
}
