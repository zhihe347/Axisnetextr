using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using EBAPI.Core;
using GuiDB;
using GuiMath;
using Newtonsoft.Json;

namespace Axisnetextr
{
    public static class SlicingQuantityCollector
    {
        public static object CaptureDiagnostic(Cmd_06_ModularSlicing.SchemeData scheme)
        {
            // Export the actual post-split geometry only when node preview fails.
            // A relationship graph alone cannot reproduce corner trims or construction details.
            var names=new HashSet<string>(("ParentElementUid SegmentId TopBaseElev BotBaseElev TopStartOffset TopEndOffset BotStartOffset BotEndOffset "
                +"Thickness HasNotch NotchSide LapWidth LapDepth HasRabbet RabbetTopWidth RabbetBottomWidth RabbetDepth "
                +"HasBottomRabbet BottomRabbetTopWidth BottomRabbetBottomWidth BottomRabbetDepth HasParapetWall ParapetWallHeight "
                +"Elevation LayoutSpanDirection IsDoor OpeningWidth OpeningHeight SillHeight WallThickness").Split(' '));
            return new {schema="easybim-node-preview-input-v1",elements=scheme.ElementsWithView
                .Where(row=>row.Item1 is EbWallPanel||row.Item1 is EbSlab||row.Item1 is EbWallHole)
                .Select(row=>new {type=row.Item1.GetType().Name,id=row.Item1.UniqueId,view_id=row.Item2,
                    points=row.Item1.ConPts.Select(p=>new[]{p.X,p.Y,p.Z}).ToArray(),
                    properties=row.Item1.GetType().GetProperties().Where(p=>names.Contains(p.Name)&&p.CanRead&&p.GetIndexParameters().Length==0)
                        .ToDictionary(p=>p.Name,p=>p.GetValue(row.Item1,null))}).ToArray()};
        }
        public static SlicingQuantitySnapshot Collect(Document document, Cmd_06_ModularSlicing.SchemeData scheme,
            SlicingCostProfile profile, double wallGap, double slabGap,Action<string> progress=null)
        {
            var model = new ConnectionModelAccess(document, scheme.ElementsWithView);
            return Collect(model,profile,wallGap,slabGap,progress);
        }
        public static SlicingQuantitySnapshot Collect(ConnectionModelAccess model,SlicingCostProfile profile,double wallGap,double slabGap,Action<string> progress=null)
        {
            if(!model.IsPreview)throw new InvalidOperationException("工程量预计算只能使用独立候选副本。");
            profile.Nodes.Validate();
            var p = profile.Nodes;
            var reports = new List<string>();
            progress?.Invoke("L 型连接节点预计算");
            reports.Add(new Cmd_08_LBoltLayout.LBoltEngine(model).ExecuteLayout(p.CornerLeg,p.VerticalHeight,p.PlateThickness,p.BoltDiameter,p.GrooveExtension,p.GrooveDepth));
            progress?.Invoke("直板连接节点预计算");
            reports.Add(new Cmd_07_BoltLayout.BoltEngine(model).ExecuteLayout(p.VerticalWidth,p.VerticalHeight,p.PlateThickness,p.GrooveExtension,p.GrooveDepth,p.BoltDiameter));
            progress?.Invoke("楼板连接节点预计算");
            reports.Add(new Cmd_09_SlabBoltLayout.SlabBoltEngine(model).ExecuteLayout(p.SlabWidth,p.SlabHeight,p.PlateThickness,p.BoltDiameter,p.EdgeDistance,p.SlabBoltCount,p.SlabGap,p.GrooveExtension,p.GrooveDepth,true));
            progress?.Invoke("墙板与楼板复合节点预计算");
            reports.Add(new Cmd_10_WallSlabJoint.WallSlabEngine(model).ExecuteLayout(p.CompositeStraightWidth,p.CompositeStraightHeight,p.CompositeLWidth,p.CompositeLeg,p.PlateThickness,p.BoltDiameter,p.EdgeDistance,p.GrooveExtension,p.GrooveDepth,p.HoleDepth,true,false));
            progress?.Invoke("汇总工程量");
            var elements = model.Elements;
            var connected = elements.Where(e => e is EbLShapedPlate || e is EbStraightPlate || e is EbSlabPlate || e is EbVerticalLPlate || e is EbCoverPlate).ToList();
            model.RequireNodeOwners(connected);
            var result=CollectResolved(elements,model.NodeOwnerIds,profile,wallGap,slabGap);
            result.NodeReport=string.Join("\n",reports);
            result.NodeConfiguration=JsonConvert.SerializeObject(p);
            return result;
        }

        internal static SlicingQuantitySnapshot CollectResolved(IEnumerable<DbElement> elements,
            Func<DbElement,IEnumerable<string>> ownerIds,SlicingCostProfile profile,double wallGap,double slabGap,
            IReadOnlyDictionary<string,string> resolvedTypes=null)
        {
            var walls = elements.OfType<EbWallPanel>().ToList();
            var slabs = elements.OfType<EbSlab>().ToList();
            var holes = elements.OfType<EbWallHole>().ToList();
            var nodes = elements.Where(e => e is EbLShapedPlate || e is EbStraightPlate || e is EbSlabPlate || e is EbVerticalLPlate || e is EbCoverPlate).ToList();
            var nodesByOwner=nodes.SelectMany(n=>ownerIds(n).Select(id=>new{Id=id,Node=n})).ToLookup(x=>x.Id,x=>x.Node,StringComparer.Ordinal);
            var result = new SlicingQuantitySnapshot();
            var elevations=walls.Select(w=>Math.Min(WallBottom(w,0),WallBottom(w,1))).Concat(slabs.Select(s=>s.Elevation-s.Thickness)).ToList();
            if(elevations.Count>0)result.MinimumLiftHeightM=(walls.Select(w=>Math.Max(WallTop(w,0),WallTop(w,1))).Concat(slabs.Select(s=>s.Elevation)).Max()-elevations.Min())/1000;
            result.Add("wall-work", walls.Count, "通过划分校验后的墙板实际数量");
            result.Add("slab-work", slabs.Count, "通过划分校验后的楼板实际数量");
            // Gross working areas, deliberately not concrete net volumes or reinforcement quantities.
            result.WallGrossAreaM2=(decimal)walls.Sum(w=>Distance(w.ConPts[0],w.ConPts[1])*
                ((WallTop(w,0)-WallBottom(w,0))+(WallTop(w,1)-WallBottom(w,1)))/2/1e6);
            result.SlabGrossAreaM2=(decimal)slabs.Sum(s=>PolygonArea(s.ConPts.Take(4).ToList())/1e6);
            var wallTypes = new HashSet<string>(StringComparer.Ordinal);
            foreach(var w in walls)
            {
                var a=w.ConPts[0]; var b=w.ConPts[1];
                double bottom=w.BotBaseElev + Math.Min(w.BotStartOffset,w.BotEndOffset) - (w.HasBottomRabbet?w.BottomRabbetDepth:0);
                result.Cargo.Add(TransportCargo(w));
                if(resolvedTypes!=null){wallTypes.Add(resolvedTypes[w.UniqueId]);continue;}
                string shape=WallShape(w);
                var hosted=holes.Where(h=>Hosted(h,w)).Select(h=>N(Project(h.ConPts[0],a,b))+","+N(Project(h.ConPts[1],a,b))+","+Properties(h,"OpeningHeight","SillHeight","IsDoor")).OrderBy(x=>x,StringComparer.Ordinal);
                wallTypes.Add(shape+"|holes="+string.Join(";",hosted)+"|nodes="+LocalNodes(nodesByOwner[w.UniqueId],a,b,bottom));
            }
            var slabTypes=new HashSet<string>(StringComparer.Ordinal);
            foreach(var s in slabs)
            {
                var a=s.ConPts[0];var b=s.ConPts[1];
                result.Cargo.Add(TransportCargo(s));
                if(resolvedTypes!=null){slabTypes.Add(resolvedTypes[s.UniqueId]);continue;}
                string corners=string.Join(";",s.ConPts.Take(4).Select(v=>N(Project(v,a,b))+","+N(Cross(v,a,b))));
                slabTypes.Add(corners+"|"+Properties(s,"Thickness","MaterialStrength","TopRebarDiaX","TopRebarSpacingX","TopRebarDiaY","TopRebarSpacingY","BotRebarDiaX","BotRebarSpacingX","BotRebarDiaY","BotRebarSpacingY")+"|nodes="+LocalNodes(nodesByOwner[s.UniqueId],a,b,s.Elevation));
            }
            result.Add("wall-type",wallTypes.Count,"完整尺寸、构造、洞口、配筋及连接预埋位置特征逐项区分；不按板宽共模");
            result.Add("slab-type",slabTypes.Count,"完整局部轮廓、厚度、配筋及连接位置特征逐项区分；不自动共模");
            result.Add("wall-joint",(decimal)WallSeams(walls,holes,wallGap),"同一原墙新增相邻分板竖缝的有效高度，扣除洞口区间；m");
            result.Add("slab-joint",(decimal)SlabSeams(slabs,slabGap),"同一原楼板新增相邻分板边的实际重叠长度；m");
            result.Add("node-L",nodes.OfType<EbLShapedPlate>().Count(),"复用竖缝 L 型钢板布置规则，逐片统计");
            result.Add("node-straight",nodes.OfType<EbStraightPlate>().Count(e=>string.IsNullOrWhiteSpace(Assembly(e))),"复用竖缝直钢板布置规则，逐片统计，不含复合节点内钢板");
            result.Add("node-slab",nodes.OfType<EbSlabPlate>().Count(e=>string.IsNullOrWhiteSpace(Assembly(e))),"复用楼板平钢板布置规则，经过墙板连接区域冲突剔除，逐片统计");
            var assemblies=nodes.Where(e=>!string.IsNullOrWhiteSpace(Assembly(e))).GroupBy(Assembly);
            foreach(var g in assemblies.GroupBy(a=>string.Join("+",a.GroupBy(e=>e.GetType().Name).OrderBy(x=>x.Key).Select(x=>x.Key+"×"+x.Count()))))
            {
                string key="assembly:"+g.Key;
                string label=g.Key.Replace("EbVerticalLPlate","L板").Replace("EbStraightPlate","直板").Replace("EbCoverPlate","盖板").Replace("EbSlabPlate","平板");
                profile.Add(key,"复合节点（"+label+"）","组","一组完整节点（"+label+"）的钢板、螺栓和施工综合费，不重复计入单片连接");
                result.Add(key,g.Count(),"复用墙—楼板—墙节点算法，按 LayoutAssemblyId 去重，再按组内连接组成分类");
            }
            return result;
        }
        private static string Assembly(DbElement e)
        { return Convert.ToString(e.GetType().GetProperty("LayoutAssemblyId")?.GetValue(e),CultureInfo.InvariantCulture); }
        private static SlicingCargo Cargo(string id,string kind,double a,double b,double thickness)
        { return new SlicingCargo { Id=id,Kind=kind,PanelLengthMm=a,PanelHeightMm=b,LongSideMm=Math.Max(a,b),ShortSideMm=Math.Min(a,b),ThicknessMm=thickness,EnvelopeVolumeM3=a*b*thickness/1e9 }; }
        internal static SlicingCargo TransportCargo(DbElement panel)
        {
            if(panel is EbWallPanel wall)
            {
                double top=Math.Max(WallTop(wall,0),WallTop(wall,1));
                double bottom=Math.Min(WallBottom(wall,0),WallBottom(wall,1))-(wall.HasBottomRabbet?wall.BottomRabbetDepth:0);
                return Cargo(wall.UniqueId,"墙板",Distance(wall.ConPts[0],wall.ConPts[1]),top-bottom,wall.Thickness);
            }
            var slab=(EbSlab)panel;
            return Cargo(slab.UniqueId,"楼板",Distance(slab.ConPts[0],slab.ConPts[1]),Distance(slab.ConPts[1],slab.ConPts[2]),slab.Thickness);
        }
        private static double WallTop(EbWallPanel w,int end)
        { return w.TopBaseElev+(end==0?w.TopStartOffset:w.TopEndOffset)+(w.HasParapetWall?w.ParapetWallHeight:0); }
        private static double WallBottom(EbWallPanel w,int end)
        { return w.BotBaseElev+(end==0?w.BotStartOffset:w.BotEndOffset); }
        private static string WallShape(EbWallPanel w)
        {
            return Properties(w,"WallLength","Thickness","TopStartOffset","TopEndOffset","BotStartOffset","BotEndOffset","HasNotch","HasRabbet","HasBottomRabbet","HasParapetWall","MaterialStrength","VerticalRebarDia","VerticalRebarSpacing","HorizontalRebarDia","HorizontalRebarSpacing","BoundaryRebarDia","BoundaryRebarCount","StirrupDia","StirrupSpacing")
                +"|height="+N(w.TopBaseElev-w.BotBaseElev)
                +(w.HasNotch?"|"+Properties(w,"NotchSide","LapWidth","LapDepth"):"")
                +(w.HasRabbet?"|"+Properties(w,"RabbetTopWidth","RabbetBottomWidth","RabbetDepth"):"")
                +(w.HasBottomRabbet?"|"+Properties(w,"BottomRabbetTopWidth","BottomRabbetBottomWidth","BottomRabbetDepth"):"")
                +(w.HasParapetWall?"|"+Properties(w,"ParapetWallHeight"):"");
        }
        internal static string LocalNodes(IEnumerable<DbElement> nodes,DbPt a,DbPt b,double z)
        {
            return string.Join(";",nodes.Where(e=>e.ConPts!=null&&e.ConPts.Count>0)
                .Select(e=>e.GetType().Name+":"+N(Project(e.ConPts[0],a,b))+","+N(Cross(e.ConPts[0],a,b))+","+N(e.ConPts[0].Z-z)+":"+Properties(e,"PlateWidth","PlateHeight","PlateThickness","BoltDiameter","Leg1Length","Leg2Length","WallLegLength","SlabLegLength","LegLength","EdgeDist","BaseWidth","BaseHeight","BoltNumPerSide","CenterGap","LeftW","RightW","LeftBolt","RightBolt","GapStart","GapEnd","CornerOffset1","CornerOffset2","Gap1Start","Gap1End","Gap2Start","Gap2End","GrooveExtension","GrooveExt","GrooveDepth","HoleDepth","BoltHoleDepth")+"|orientation="+NodeOrientation(e,a,b))
                .OrderBy(x=>x,StringComparer.Ordinal));
        }
        private static string NodeOrientation(DbElement e,DbPt a,DbPt b)
        {
            var center=e.ConPts[0];
            return string.Join(";",e.ConPts.Skip(1).Select(p=>
                N(Project(p,a,b)-Project(center,a,b))+","+N(Cross(p,a,b)-Cross(center,a,b))+","+
                N(e is EbStraightPlate?0:p.Z-center.Z)));
        }
        private static string Properties(object obj,params string[] names)
        {
            return string.Join("|",names.Select(name=>{var value=obj.GetType().GetProperty(name)?.GetValue(obj);return name+"="+(value is double?N((double)value):Convert.ToString(value,CultureInfo.InvariantCulture));}));
        }
        private static string N(double v) { return v.ToString("0.######",CultureInfo.InvariantCulture); }
        private static double PolygonArea(IList<DbPt> points)
        {
            if(points.Count<3)return 0;
            double sum=0;var origin=points[0];
            for(int i=0;i<points.Count;i++){var a=points[i];var b=points[(i+1)%points.Count];sum+=(a.X-origin.X)*(b.Y-origin.Y)-(b.X-origin.X)*(a.Y-origin.Y);}
            return Math.Abs(sum)/2;
        }
        private static double Distance(DbPt a,DbPt b) { return Math.Sqrt((b.X-a.X)*(b.X-a.X)+(b.Y-a.Y)*(b.Y-a.Y)); }
        private static double Project(DbPt p,DbPt a,DbPt b) { var d=Distance(a,b);return ((p.X-a.X)*(b.X-a.X)+(p.Y-a.Y)*(b.Y-a.Y))/d; }
        private static double Cross(DbPt p,DbPt a,DbPt b) { var d=Distance(a,b);return ((p.Y-a.Y)*(b.X-a.X)-(p.X-a.X)*(b.Y-a.Y))/d; }
        private static bool Hosted(EbWallHole h,EbWallPanel w)
        {
            if(h.ConPts==null||h.ConPts.Count<2||Math.Abs(h.ConPts[0].Z-w.BotBaseElev)>1)return false;
            var a=w.ConPts[0];var b=w.ConPts[1];
            return Math.Abs(Cross(h.ConPts[0],a,b))<=w.Thickness/2+1&&Math.Abs(Cross(h.ConPts[1],a,b))<=w.Thickness/2+1
                && Math.Max(Project(h.ConPts[0],a,b),Project(h.ConPts[1],a,b))>0&&Math.Min(Project(h.ConPts[0],a,b),Project(h.ConPts[1],a,b))<w.WallLength;
        }
        private static double WallSeams(List<EbWallPanel> walls,List<EbWallHole> holes,double gap)
        {
            double total=0;
            foreach(var group in walls.GroupBy(w=>w.ParentElementUid))
            {
                if(string.IsNullOrWhiteSpace(group.Key))throw new InvalidOperationException("墙板缺少原构件标识，不能统计新增接缝。");
                var rows=group.ToList();
                for(int i=0;i<rows.Count;i++)for(int j=i+1;j<rows.Count;j++)
                {
                    var a=rows[i];var b=rows[j];var pairs=from x in a.ConPts.Take(2) from y in b.ConPts.Take(2) select Tuple.Create(x,y,Distance(x,y));
                    var pair=pairs.OrderBy(x=>x.Item3).First();if(pair.Item3>gap+1)continue;
                    int endA=Distance(pair.Item1,a.ConPts[0])<1?0:1,endB=Distance(pair.Item2,b.ConPts[0])<1?0:1;
                    double low=Math.Max(WallBottom(a,endA),WallBottom(b,endB)),high=Math.Min(WallTop(a,endA),WallTop(b,endB));
                    var center=new DbPt((pair.Item1.X+pair.Item2.X)/2,(pair.Item1.Y+pair.Item2.Y)/2,low);
                    var intervals=new List<Tuple<double,double>>();
                    foreach(var h in holes.Where(h=>Hosted(h,a)||Hosted(h,b)))
                    {
                        double x=Project(center,h.ConPts[0],h.ConPts[1]);
                        if(x>=-gap&&x<=Distance(h.ConPts[0],h.ConPts[1])+gap)
                            intervals.Add(Tuple.Create(Math.Max(low,h.ConPts[0].Z+h.SillHeight),Math.Min(high,h.ConPts[0].Z+h.SillHeight+h.OpeningHeight)));
                    }
                    double filled=Math.Max(0,high-low),end=low;
                    foreach(var interval in intervals.OrderBy(x=>x.Item1))
                    { if(interval.Item2>Math.Max(end,interval.Item1)){filled-=interval.Item2-Math.Max(end,interval.Item1);end=interval.Item2;} }
                    total+=Math.Max(0,filled)/1000;
                }
            }
            return total;
        }
        private static double SlabSeams(List<EbSlab> slabs,double gap)
        {
            double total=0;
            foreach(var group in slabs.GroupBy(s=>s.ParentElementUid))
            {
                if(string.IsNullOrWhiteSpace(group.Key))throw new InvalidOperationException("楼板缺少原构件标识，不能统计新增接缝。");
                var rows=group.ToList();
                for(int i=0;i<rows.Count;i++)for(int j=i+1;j<rows.Count;j++)
                {
                    double best=0;
                    for(int x=0;x<4;x++)for(int y=0;y<4;y++)
                    {
                        var a=rows[i].ConPts[x];var b=rows[i].ConPts[(x+1)%4];var c=rows[j].ConPts[y];var d=rows[j].ConPts[(y+1)%4];
                        if(Distance(a,b)<1||Math.Abs(Cross(c,a,b))>gap+1||Math.Abs(Cross(d,a,b))>gap+1)continue;
                        double l=Math.Max(0,Math.Min(Project(c,a,b),Project(d,a,b))),r=Math.Min(Distance(a,b),Math.Max(Project(c,a,b),Project(d,a,b)));
                        best=Math.Max(best,r-l);
                    }
                    total+=best/1000;
                }
            }
            return total;
        }
    }
}
