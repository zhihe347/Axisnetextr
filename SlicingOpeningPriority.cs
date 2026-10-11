using System;
using System.Collections.Generic;
using System.Linq;
using GuiDB;
using GuiMath;

namespace Axisnetextr
{
    public partial class Cmd_06_ModularSlicing
    {
        public partial class ModularSlicingPipeline
        {
            private Dictionary<string,List<double>> coordinatedOpeningCuts;
            private readonly Dictionary<string,List<double>[]> localOpeningPlanCache=new Dictionary<string,List<double>[]>();
            private Dictionary<string,List<double>[]> openingPlanCache=>BatchPreparation?.OpeningPaths??localOpeningPlanCache;

            // Only corresponding physical segments are coupled. Other segments of the same
            // original macro wall must not prevent this segment from preserving its opening.
            private Dictionary<string,List<double>> PlanIntactOpeningCuts(List<WholePanelRow> rows,double maximum)
            {
                var result=new Dictionary<string,List<double>>(StringComparer.Ordinal);
                var links=rows.ToDictionary(r=>r.Wall.UniqueId,r=>new HashSet<string>{r.Wall.UniqueId});
                var blocked=new HashSet<string>();
                var agent=_algorithm as P5C3OnlineAgentAlgorithm;
                if(agent!=null)foreach(var pair in agent.VerticalPairs)
                {
                    var lower=rows.Where(r=>r.OriginalUid==pair.Item1).ToList();
                    var upper=rows.Where(r=>r.OriginalUid==pair.Item2).ToList();
                    foreach(var a in lower.Concat(upper))
                    {
                        var peers=(a.OriginalUid==pair.Item1?upper:lower).Where(b=>MatchingOpeningSegment(a,b)).ToList();
                        if(peers.Count!=1){blocked.Add(a.Wall.UniqueId);continue;}
                        links[a.Wall.UniqueId].Add(peers[0].Wall.UniqueId);
                        links[peers[0].Wall.UniqueId].Add(a.Wall.UniqueId);
                    }
                }
                var remaining=new HashSet<string>(links.Keys);
                while(remaining.Count>0)
                {
                    var ids=new HashSet<string>();var queue=new Queue<string>();queue.Enqueue(remaining.First());
                    while(queue.Count>0){string id=queue.Dequeue();if(!ids.Add(id))continue;foreach(string peer in links[id])queue.Enqueue(peer);}
                    remaining.ExceptWith(ids);
                    var group=rows.Where(r=>ids.Contains(r.Wall.UniqueId)).OrderBy(r=>r.OriginalUid,StringComparer.Ordinal).ThenBy(r=>r.Start.X).ThenBy(r=>r.Start.Y).ToList();
                    if(ids.Any(blocked.Contains)||(!PreferWholePanels&&!group.Any(r=>r.Holes.Count>0)))continue;
                    if(group.Any(r=>r.Mandatory.Any(c=>c>0.5&&c<r.Length-0.5)))continue;
                    string key=maximum+"|"+string.Join(";",group.Select(r=>r.OriginalUid+":"+
                        r.Start.X.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+
                        r.Start.Y.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+
                        r.Direction.X.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+
                        r.Direction.Y.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+
                        r.Length.ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
                    if(!openingPlanCache.TryGetValue(key,out var cuts))
                    {
                        cuts=FindIntactOpeningPath(group,maximum);
                        openingPlanCache[key]=cuts;
                    }
                    if(cuts!=null)for(int i=0;i<group.Count;i++)result[group[i].Wall.UniqueId]=new List<double>(cuts[i]);
                }
                return result;
            }

            private bool MatchingOpeningSegment(WholePanelRow a,WholePanelRow b)
            {
                if(Math.Abs(a.Direction.X*b.Direction.X+a.Direction.Y*b.Direction.Y)<0.998)return false;
                double distance=Math.Abs((b.Start.X-a.Start.X)*a.Direction.Y-(b.Start.Y-a.Start.Y)*a.Direction.X);
                if(distance>50)return false;
                double origin=ProjectLength(a.Start,a.Direction,b.Start);
                double end=origin+b.Length*(a.Direction.X*b.Direction.X+a.Direction.Y*b.Direction.Y);
                double low=Math.Min(origin,end),high=Math.Max(origin,end);
                double tolerance=Math.Max(a.Wall.Thickness,b.Wall.Thickness)+SlicingConfig.CornerGap+1;
                return Math.Abs(low)<=tolerance&&Math.Abs(high-a.Length)<=tolerance;
            }

            // Shared global cut positions, with all openings protected by 400 mm limbs.
            // Width and gap checks apply independently to every storey. No path means that
            // the original validated Agent candidate remains the fallback, never an unsafe cut.
            private List<double>[] FindIntactOpeningPath(List<WholePanelRow> rows,double maximum)
            {
                var reference=rows[0];var direction=reference.Direction;
                var lows=new double[rows.Count];var highs=new double[rows.Count];
                var protectedRanges=new List<Tuple<double,double>>();
                double halfGap=10; // fixed 20 mm vertical joint
                for(int i=0;i<rows.Count;i++)
                {
                    var r=rows[i];double a=ProjectLength(reference.Start,direction,r.Start);
                    double b=a+r.Length*(r.Direction.X*direction.X+r.Direction.Y*direction.Y);
                    lows[i]=Math.Min(a,b);highs[i]=Math.Max(a,b);
                    foreach(var h in r.Holes)
                    {
                        var midpoint=new DbPt((h.ConPts[0].X+h.ConPts[1].X)/2,(h.ConPts[0].Y+h.ConPts[1].Y)/2,0);
                        double center=ProjectLength(reference.Start,direction,midpoint);
                        double half=Math.Max(h.OpeningWidth,GMath.Distance2D(h.ConPts[0],h.ConPts[1]))/2;
                        if(center-half<lows[i]+399.5||center+half>highs[i]-399.5)return null;
                        protectedRanges.Add(Tuple.Create(center-half-400-halfGap,center+half+400+halfGap));
                    }
                }
                double left=lows.Max(),right=highs.Min();
                if(right<=left)return null;
                if(rows.All(r=>r.Length>=SlicingConfig.MinWallWidth&&r.Length<=maximum+0.5))
                    return rows.Select(r=>new List<double>{0,r.Length}).ToArray();
                if(!protectedRanges.Any())return null; // extra whole-panel mode does not repartition plain walls
                // A 10 mm grid plus exact opening clearance boundaries avoids dependence on
                // the Agent's original midpoint cuts. Bound search work for unusually long walls.
                if(right-left>30000)return null;
                var possible=new SortedSet<double>();
                for(double x=Math.Ceiling(left/10)*10;x<right;x+=10)possible.Add(x);
                foreach(var range in protectedRanges){possible.Add(range.Item1);possible.Add(range.Item2);}
                var points=new List<double>{left};
                points.AddRange(possible.Where(x=>x>left+0.5&&x<right-0.5&&
                    !protectedRanges.Any(p=>x>p.Item1+0.01&&x<p.Item2-0.01)));
                points.Add(right);
                var count=Enumerable.Repeat(int.MaxValue,points.Count).ToArray();
                var previous=Enumerable.Repeat(-1,points.Count).ToArray();count[0]=0;
                for(int end=1;end<points.Count;end++)for(int start=end-1;start>=0;start--)
                {
                    if(points[end]-points[start]>maximum+Math.Abs(lows.Max()-lows.Min())+Math.Abs(highs.Max()-highs.Min())+1)break;
                    if(count[start]==int.MaxValue)continue;
                    bool valid=true;
                    for(int i=0;i<rows.Count;i++)
                    {
                        double span=(end==points.Count-1?highs[i]:points[end])-(start==0?lows[i]:points[start]);
                        double actual=span-(start>0?halfGap:0)-(end<points.Count-1?halfGap:0);
                        if(span>maximum+0.5||actual<SlicingConfig.MinWallWidth-0.5){valid=false;break;}
                    }
                    if(valid&&count[start]+1<count[end]){count[end]=count[start]+1;previous[end]=start;}
                }
                if(previous.Last()<0)return null;
                var common=new List<double>();
                for(int n=previous[points.Count-1];n>0;n=previous[n])common.Add(points[n]);
                var output=new List<double>[rows.Count];
                for(int i=0;i<rows.Count;i++)
                {
                    var r=rows[i];double origin=ProjectLength(reference.Start,direction,r.Start);
                    double sign=r.Direction.X*direction.X+r.Direction.Y*direction.Y;
                    output[i]=new List<double>{0,r.Length};output[i].AddRange(common.Select(x=>(x-origin)/sign));output[i].Sort();
                }
                return output;
            }
        }
    }
}
