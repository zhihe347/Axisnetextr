using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EBAPI.Core;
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
    }
    // Plain CAD entities only: no wall/slab copies are added to the structural model.
    public static class RebarNativeDrawings
    {
        public sealed class Primitive
        {
            public string Kind,Text;
            public double X,Y,X2,Y2,Size;
        }
        public sealed class Sheet
        {
            public string FloorId,Title;
            public List<Primitive> Items=new List<Primitive>();
            private readonly List<Tuple<int,bool>> blocks=new List<Tuple<int,bool>>();
            public void BeginBlock(bool fullRow=false){blocks.Add(Tuple.Create(Items.Count,fullRow));}
            public void ArrangeBlocks()
            {
                double x=0,y=0,rowHeight=0;
                for(int b=0;b<blocks.Count;b++)
                {
                    var items=Items.Skip(blocks[b].Item1).Take((b+1<blocks.Count?blocks[b+1].Item1:Items.Count)-blocks[b].Item1).ToList();
                    if(items.Count==0)continue;
                    double minX=items.Min(t=>t.Kind=="line"?Math.Min(t.X,t.X2):t.X-(t.Kind=="circle"?t.Size/2:0));
                    double minY=items.Min(t=>t.Kind=="line"?Math.Min(t.Y,t.Y2):t.Y-(t.Kind=="circle"?t.Size/2:t.Kind=="text"?t.Size:0));
                    double maxX=items.Max(t=>t.Kind=="line"?Math.Max(t.X,t.X2):t.X+(t.Kind=="circle"?t.Size/2:t.Kind=="text"?t.Size*(t.Text??"").Sum(c=>c>127?1.1:0.7):0));
                    double maxY=items.Max(t=>t.Kind=="line"?Math.Max(t.Y,t.Y2):t.Y+(t.Kind=="circle"?t.Size/2:t.Kind=="text"?t.Size*1.5:0));
                    double width=maxX-minX,height=maxY-minY;
                    if(x>0&&(blocks[b].Item2||x+width>30000)){y-=rowHeight+1000;x=0;rowHeight=0;}
                    double dx=x-minX,dy=y-maxY;
                    foreach(var t in items){t.X+=dx;t.Y+=dy;if(t.Kind=="line"){t.X2+=dx;t.Y2+=dy;}}
                    rowHeight=Math.Max(rowHeight,height);x+=width+1000;
                    if(blocks[b].Item2){y-=rowHeight+1000;x=0;rowHeight=0;}
                }
                blocks.Clear();
            }
            public void Line(double x,double y,double a,double b){Items.Add(new Primitive{Kind="line",X=x,Y=y,X2=a,Y2=b});}
            public void Text(double x,double y,string text,double height=100){Items.Add(new Primitive{Kind="text",X=x,Y=y,Text=text,Size=height});}
            public void Circle(double x,double y,double diameter){Items.Add(new Primitive{Kind="circle",X=x,Y=y,Size=diameter});}
            public void Rect(double x,double y,double w,double h){Line(x,y,x+w,y);Line(x+w,y,x+w,y+h);Line(x+w,y+h,x,y+h);Line(x,y+h,x,y);}
            public void Dim(double x,double y,double length){Line(x,y,x+length,y);Line(x,y-50,x,y+50);Line(x+length,y-50,x+length,y+50);Text(x+length/2,y+60,N(length),70);}
        }
        private static string N(double x){return x.ToString("0.##",CultureInfo.InvariantCulture);}
        public static List<Sheet> Build(RebarProject p,string floorName)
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
                    s.Rect(0,y-h,m.Width,h);s.Dim(0,y-h-180,m.Width);
                    if(m.Kind=="wall")foreach(var opening in m.Openings??new List<double[]>()){s.Rect(opening[0],y-h+opening[1],opening[2]-opening[0],opening[3]-opening[1]);s.Dim(opening[0],y-h+opening[1]-100,opening[2]-opening[0]);}
                    s.Text(0,y+180,"正视包络",80);
                    double x=m.Width+700;
                    s.Rect(x,y-(m.Kind=="wall"?h:m.Thickness),m.Kind=="wall"?m.Thickness:m.Height,m.Kind=="wall"?h:m.Thickness);s.Text(x,y+180,"侧视包络",80);
                    double planH=m.Kind=="wall"?m.Thickness:m.Height;
                    double planY=y-h-900;s.Rect(0,planY-planH,m.Width,planH);s.Text(0,planY+180,"俯视包络",80);
                    var draft=p.Drafts.FirstOrDefault(d=>d.MemberUid==m.Uid);
                    double textY=y-300;double textX=x+(m.Kind=="wall"?m.Thickness:m.Height)+500;
                    if(draft==null||draft.ModelFingerprint!=p.Model.Fingerprint)s.Text(textX,textY,draft==null?"缺少配筋草案：未绘制钢筋":"配筋草案已过期：未采用旧配筋");
                    else
                    {
                        ValidateRebar(draft,m);
                        s.Text(textX,textY,"配筋草案参数（未验算）  "+draft.SteelGrade+"  保护层 "+(draft.Cover.HasValue?N(draft.Cover.Value):"待补"));
                        foreach(var group in draft.Groups){textY-=180;s.Text(textX,textY,group.Face+" / "+group.Direction+"  D"+N(group.Diameter.Value)+" @ "+N(group.Spacing.Value)+"  As="+N(group.AreaPerMetre.Value)+" mm2/m");}
                        textY-=180;s.Text(textX,textY,"下料长度、锚固、搭接、洞口附加筋：待补");
                        if(draft.Cover.HasValue&&(m.Kind=="wall"||IsRectangularSlab(m)))
                        {
                            int faceIndex=0;
                            foreach(var face in draft.Groups.GroupBy(g=>g.Face))
                            {
                                double bx=textX+faceIndex*(m.Width+700),by=planY-planH-m.Height-700;
                                s.Text(bx,by+(m.Kind=="wall"?m.Height:m.Height)+180,face.Key+" 分布筋中心线示意",85);
                                s.Rect(bx,by,m.Width,m.Height);
                                foreach(var group in face)DrawBars(s,m,group,draft.Cover.Value,bx,by);
                                faceIndex++;
                            }
                            planY-=m.Height+900;
                        }
                        else if(m.Kind=="slab"&&!IsRectangularSlab(m))s.Text(textX,textY-200,"非矩形板：配筋图待按实际边界深化，不绘制矩形替代网格");
                    }
                    y=planY-planH-1500;
                }
                s.BeginBlock(true);
                s.Text(0,y,"03 连接钢板尺寸草图（实际参数；弯折、焊缝、安装详图待补）",150);y-=900;
                int plateIndex=0;
                foreach(var c in floorConnections)
                {
                    s.BeginBlock();
                    var j=JObject.Parse(c.Parameters);string id="P-"+(++plateIndex).ToString("D3");
                    s.Text(0,y,id+" "+c.Type+"  UID "+c.Uid,110);
                    double width=(double?)(j["PlateWidth"]??j["BaseHeight"])??0;
                    double length=(double?)(j["PlateHeight"]??j["LegLength"])??0;
                    if(j["BaseWidth"]!=null)length=2*(double)j["BaseWidth"]+((double?)j["CenterGap"]??0);
                    var sizes=j.Properties().Where(t=>t.Value.Type==JTokenType.Float||t.Value.Type==JTokenType.Integer).Where(t=>t.Name.Contains("Length")||t.Name.Contains("Width")||t.Name.Contains("Height")||t.Name.Contains("Thickness")||t.Name.Contains("Diameter")||t.Name.Contains("Edge")||t.Name.Contains("Gap"));
                    double rowY=y-200;
                    foreach(var property in sizes){s.Text(1500,rowY,property.Name+" = "+property.Value,85);rowY-=140;}
                    // Rectangular plates are depicted at real dimensions. L plates use separate leg rectangles,
                    // explicitly not an invented developed blank or bend allowance.
                    double l1=(double?)(j["Leg1Length"]??j["WallLegLength"])??0,l2=(double?)(j["Leg2Length"]??j["SlabLegLength"])??0;
                    if(l1>0&&l2>0)
                    {
                        double breadth=(double?)(j["PlateWidth"]??j["PlateHeight"])??0;
                        if(breadth>0){DrawPlate(s,j,0,y-300-l1,breadth,l1,j["Leg1Length"]!=null?"corner":"leg");DrawPlate(s,j,breadth+150,y-300-l2,breadth,l2,j["Leg1Length"]!=null?"corner":"leg");s.Text(0,y-180,"两肢正投影，非展开下料图",70);}
                    }
                    else if(width>0&&length>0){DrawPlate(s,j,0,y-300-length,width,length,j["BaseWidth"]!=null?"slab":j["LeftBolt"]!=null?"straight":"cover");}
                    else s.Text(0,y-300,"当前类型仅列参数，轮廓待补");
                    s.Text(0,Math.Min(rowY,y-500-Math.Max(length,Math.Max(l1,l2)))-200,"孔位取模型几何参数；材质、弯折展开、加工公差、焊缝及配对关系待审核",85);
                    y=Math.Min(rowY,y-500-Math.Max(length,Math.Max(l1,l2)))-800;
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
        private static void DrawBars(Sheet s,RebarMember m,RebarGroup group,double cover,double x,double y)
        {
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
                foreach(var a in intervals)if(vertical)s.Line(x+pos,y+a.Item1,x+pos,y+a.Item2);else s.Line(x+a.Item1,y+pos,x+a.Item2,y+pos);
            }
        }
        public static float NativeTextHeight(double modelHeight,int viewScale)
        {
            if(viewScale<=0||!RebarWorkflow.Finite(modelHeight)||modelHeight<=0)throw new InvalidOperationException("文字高度或视图比例无效");
            // GuiDB uses paper text size: CalSolid multiplies Height by ViewSc * 1.5.
            return (float)(modelHeight/(viewScale*1.5));
        }
        public static List<DbElement> ToNative(Sheet sheet,double dx,double dy,int viewScale=100)
        {
            var elements=new List<DbElement>();
            foreach(var p in sheet.Items)
            {
                if(new[]{p.X,p.Y,p.X2,p.Y2,p.Size}.Any(v=>!RebarWorkflow.Finite(v)))throw new InvalidOperationException("图纸坐标无效");
                if(p.Kind=="line")elements.Add(new GuiDB.Line(new DbPt(p.X+dx,p.Y+dy),new DbPt(p.X2+dx,p.Y2+dy)));
                else if(p.Kind=="circle")elements.Add(new GuiDB.Circle(new DbPt(p.X+dx,p.Y+dy),p.Size));
                else elements.Add(new GuiDB.Text(p.Text,new DbPt(p.X+dx,p.Y+dy),0){ViewSc=viewScale,Height=NativeTextHeight(p.Size,viewScale),WidthSc=1});
            }
            return elements;
        }
        public static string Generate(ExternalCommandData data,RebarProject p,string floor)
        {
            if(RebarWorkbenchHost.Capture(data.Document).Fingerprint!=p.Model.Fingerprint)throw new InvalidOperationException("模型已变化，请刷新后生成。");
            var sheets=Build(p,floor);if(sheets.Count==0)throw new InvalidOperationException("所选楼层没有构件。");
            var ready=new List<Tuple<View,List<DbElement>>>();
            foreach(var sheet in sheets)
            {
                var view=data.Document.GetViewByUniqueId(sheet.FloorId);if(view==null)throw new InvalidOperationException("楼层视图已不存在："+sheet.Title);
                var existing=data.Document.GetElements(view).ToList();
                double right=existing.Count==0?0:existing.Max(e=>e.EleArea.MaxX);
                ready.Add(Tuple.Create(view,ToNative(sheet,right+5000,0,view.ViewScale)));
            }
            var added=new List<DbElement>();
            using(new Transaction("生成楼层二维图纸草稿"))
            {
                bool prior=TransManager.TransClose;
                try{TransManager.TransClose=true;foreach(var row in ready)foreach(var element in row.Item2){data.Document.AddElement(element,row.Item1);added.Add(element);}}
                catch{foreach(var element in added.AsEnumerable().Reverse())data.Document.RemoveElement(element);throw;}
                finally{TransManager.TransClose=prior;}
            }
            if(p.DrawingRuns==null)p.DrawingRuns=new List<RebarDrawingRun>();
            p.DrawingRuns.Add(new RebarDrawingRun{ModelFingerprint=p.Model.Fingerprint,DraftFingerprint=RebarWorkflow.Hash(Newtonsoft.Json.JsonConvert.SerializeObject(p.Drafts)),GeneratedAt=DateTime.UtcNow.ToString("o"),FloorIds=sheets.Select(s=>s.FloorId).ToList(),ElementIds=added.Select(e=>e.UniqueId).ToList()});
            RebarWorkflow.BuildSheetIndex(p);
            data.UI.RedrawAllViews();RebarWorkflow.Changed(p,"生成二维草稿："+string.Join("、",sheets.Select(s=>s.Title))+"；"+added.Count+" 个可编辑图元，原图保留。");
            return "已在 "+sheets.Count+" 个楼层二维视图右侧生成 "+added.Count+" 个可编辑图元。缩放至全图查看。图纸为草稿，企口详图、锚固与下料等待补项已保留提示。";
        }
        private static bool IsRectangularSlab(RebarMember m)
        {
            var g=m.Geometry;if(g.Length!=12&&g.Length!=15)return false;
            double ax=g[3]-g[0],ay=g[4]-g[1],bx=g[6]-g[3],by=g[7]-g[4];
            return Math.Abs(ax*bx+ay*by)<0.001*Math.Max(1,m.Width*m.Height)&&Math.Abs(g[9]-(g[0]+bx))<0.1&&Math.Abs(g[10]-(g[1]+by))<0.1;
        }
        private static void DrawPlate(Sheet s,JObject j,double x,double y,double w,double h,string kind)
        {
            s.Rect(x,y,w,h);s.Dim(x,y-130,w);s.Text(x+w+60,y+h/2,N(h),65);
            double d=(double?)j["BoltDiameter"]??0,e=(double?)j["EdgeDist"]??0;
            if(d<=0){s.Text(x,y-280,"缺少孔径，孔位未绘制",60);return;}
            var holes=new List<Tuple<double,double>>();
            if(kind=="corner"){holes.Add(Tuple.Create(w/4,h-40));holes.Add(Tuple.Create(3*w/4,h-40));}
            else if(kind=="straight")
            {
                double left=(double?)j["LeftW"]??w/2,lb=(double?)j["LeftBolt"]??0,rb=(double?)j["RightBolt"]??0;
                var offsets=j["CustomZOffsets"] as JArray;
                var ys=offsets!=null&&offsets.Count>0?offsets.Select(t=>(double)t+h/2):new[]{h/4,3*h/4};
                foreach(var py in ys){holes.Add(Tuple.Create(left-lb,py));holes.Add(Tuple.Create(left+rb,py));}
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
            int holeIndex=0;
            foreach(var hole in holes)
            {
                if(hole.Item1<d/2||hole.Item1>w-d/2||hole.Item2<d/2||hole.Item2>h-d/2)throw new InvalidOperationException("钢板孔位越界，已停止生成该批图纸。");
                s.Circle(x+hole.Item1,y+hole.Item2,d);s.Text(x+w+60,y+h-(holeIndex++)*65,"孔"+holeIndex+" ("+N(hole.Item1)+","+N(hole.Item2)+")",45);
            }
            s.Text(x,y-270,holes.Count+" 孔 D"+N(d)+"；坐标自左下角",65);
        }
    }
}
