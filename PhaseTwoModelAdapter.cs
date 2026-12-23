using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Axisnetextr
{
    /// <summary>Read-only adapter of existing reviewed support segments.
    /// Does not infer support walls, directions, support category or gaps.</summary>
    public static class PhaseTwoModelAdapter
    {
        public static JObject WallSnapshot(EbWallPanel wall,string floorId,string connectedGroupId,
            string directionId,double verticalGapMm,IEnumerable<double> candidatePositions,
            IEnumerable<EbWallHole> hostedOpenings)
        {
            if(wall==null||candidatePositions==null||hostedOpenings==null)throw new ArgumentNullException();
            if(string.IsNullOrWhiteSpace(floorId)||string.IsNullOrWhiteSpace(connectedGroupId)||string.IsNullOrWhiteSpace(directionId))
                throw new InvalidOperationException("需要已有楼层、连通组和方向身份，不能临时推断。");
            if(wall.ConPts.Count!=3)throw new InvalidOperationException("源墙体不是两端点加标记点的直墙，需完整几何适配。");
            if(wall.TopStartOffset!=0||wall.TopEndOffset!=0||wall.BotStartOffset!=0||wall.BotEndOffset!=0)
                throw new InvalidOperationException("源墙体存在端部标高偏移，需完整几何适配，不能按矩形摘要忽略。");
            var a=wall.ConPts[0];var b=wall.ConPts[1];double dx=b.X-a.X,dy=b.Y-a.Y,length=Math.Sqrt(dx*dx+dy*dy);
            if(!Finite(length)||length<=0||!Finite(wall.Thickness)||wall.Thickness<=0||!Finite(wall.TopBaseElev)||!Finite(wall.BotBaseElev)||wall.TopBaseElev<=wall.BotBaseElev||!Finite(verticalGapMm)||verticalGapMm<0)
                throw new InvalidOperationException("源墙体尺寸或接缝宽度无效。");
            double ux=dx/length,uy=dy/length;var openings=new JArray();
            foreach(var hole in hostedOpenings)
            {
                if(hole.ConPts.Count<2)throw new InvalidOperationException("关联洞口端点不完整。");
                double hx=(hole.ConPts[0].X+hole.ConPts[1].X)/2,hy=(hole.ConPts[0].Y+hole.ConPts[1].Y)/2;
                double center=(hx-a.X)*ux+(hy-a.Y)*uy;
                openings.Add(new JArray(center-hole.OpeningWidth/2,hole.SillHeight,center+hole.OpeningWidth/2,hole.SillHeight+hole.OpeningHeight));
            }
            var positions=candidatePositions.ToArray();
            if(positions.Any(v=>!Finite(v)||v<=0||v>=length))throw new InvalidOperationException("候选位置超出原墙体。");
            return new JObject{
                ["schema"]="easybim-source-wall-v1",["group_id"]=wall.UniqueId,["category"]="wall",
                ["floor_id"]=floorId,["connected_group_id"]=connectedGroupId,["direction_id"]=directionId,
                ["length_mm"]=length,["actual_span_mm"]=wall.TopBaseElev-wall.BotBaseElev,["thickness_mm"]=wall.Thickness,
                ["base_elevation_mm"]=wall.BotBaseElev,["seam_gap_mm"]=verticalGapMm,
                ["candidate_positions_mm"]=new JArray(positions),["openings"]=openings,["source_ids"]=new JArray(wall.UniqueId),
                ["origin_xy_mm"]=new JArray(a.X,a.Y),["width_axis_xy"]=new JArray(ux,uy),
                ["world_from_local"]=new JArray(ux,-uy,uy,ux,a.X+uy*wall.Thickness/2,a.Y-ux*wall.Thickness/2),
                ["construction"]=JObject.FromObject(new{material=wall.MaterialStrength.ToString(),wall.WallCategory,wall.IsPrefab,
                    wall.VerticalRebarDia,wall.VerticalRebarSpacing,wall.HorizontalRebarDia,wall.HorizontalRebarSpacing,
                    wall.BoundaryRebarDia,wall.BoundaryRebarCount,wall.StirrupDia,wall.StirrupSpacing,
                    wall.HasNotch,wall.NotchSide,wall.LapWidth,wall.LapDepth,wall.HasParapetWall,wall.ParapetWallHeight,
                    wall.HasRabbet,wall.RabbetTopWidth,wall.RabbetBottomWidth,wall.RabbetDepth,
                    wall.HasBottomRabbet,wall.BottomRabbetTopWidth,wall.BottomRabbetBottomWidth,wall.BottomRabbetDepth}),
                ["read_only"]=true};
        }

        private static bool Finite(double value){return !double.IsNaN(value)&&!double.IsInfinity(value);}

        public static JObject SupportSnapshot(ArrangementMember slab, ArrangementSupport support,
            SlicingCostProfile profile)
        {
            if(slab==null||support==null||profile==null)throw new ArgumentNullException();
            if(slab.Id!=support.SlabId)throw new InvalidOperationException("楼板与支承数据身份不一致。");
            if(profile.WallSlabInstallationGapMm<0)throw new InvalidOperationException("安装预留缝不能为负。");
            var rows=new JArray();int edgeIndex=0;
            foreach(var edge in support.Edges)
            {
                if(slab.CantileverDirection!=null&&!edge.IsCantileverRoot){edgeIndex++;continue;}
                int spanIndex=0;
                foreach(var span in edge.Spans)
                {
                    string id=slab.Id+":"+edgeIndex.ToString(CultureInfo.InvariantCulture)+":"+spanIndex.ToString(CultureInfo.InvariantCulture);
                    rows.Add(new JObject{
                        ["support_id"]=id,["wall_id"]=span.WallId,
                        ["source_relation_id"]="arrangement:"+id,
                        ["relation_status"]=slab.BearingReviewed?"confirmed":"candidate",
                        ["effective_interval_mm"]=new JArray(span.Start,span.End),
                        ["bearing_before_gap_mm"]=span.ContactWidth.HasValue?(JToken)new JValue(span.ContactWidth.Value):JValue.CreateNull(),
                        ["installation_gap_mm"]=profile.WallSlabInstallationGapMm.HasValue?(JToken)new JValue(profile.WallSlabInstallationGapMm.Value):JValue.CreateNull(),
                        ["source_basis"]="existing ArrangementSupport.Edges.Spans; ContactWidth before installation-gap deduction"
                    });
                    spanIndex++;
                }
                edgeIndex++;
            }
            var snapshot=new JObject{["slab_id"]=slab.Id,["span_direction"]=slab.Direction,
                ["support_segments"]=rows,["read_only"]=true};
            if(slab.CantileverDirection!=null)snapshot["cantilever_root_edge"]=slab.CantileverRootEdge;
            return snapshot;
        }
    }
}
