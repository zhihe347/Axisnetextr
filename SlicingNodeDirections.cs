using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GuiDB;
using GuiMath;

namespace Axisnetextr
{
    public partial class Cmd_06_ModularSlicing
    {
        public partial class ModularSlicingPipeline
        {
            public string NodeDirectionReport { get; private set; }
            private sealed class DirectionNode
            {
                public DbPt Point;
                public double Elevation;
                public bool HasX,HasY;
                public bool IsJoint => HasX && HasY;
            }
            private sealed class DirectionWall
            {
                public EbWallPanel Wall,Original;
                public int Start,End;
                public Tuple<double,double>[] Adjustments=new Tuple<double,double>[4];
                public double[] Cuts;
                public bool HasAgentSolution;
                public double Origin;
                public List<EbWallHole> Holes;
            }
            private sealed class DirectionCollision
            {
                public DirectionWall A,B;
                public bool[] States=new bool[16];
            }
            private static int DirectionState(DirectionWall wall,bool[] choices)
                =>(choices[wall.Start]?1:0)+(choices[wall.End]?2:0);
            private bool DirectionOverlap(DirectionWall a,int sa,DirectionWall b,int sb)
            {
                Func<DirectionWall,int,DbPt[]> corners=(w,state)=>
                {
                    var p=w.Wall.ConPts[0];var q=w.Wall.ConPts[1];var d=GetDir(p,q);var adjustment=w.Adjustments[state];
                    double half=w.Wall.Thickness/2;
                    var s=new DbPt(p.X-d.X*adjustment.Item1,p.Y-d.Y*adjustment.Item1,0);
                    var e=new DbPt(q.X+d.X*adjustment.Item2,q.Y+d.Y*adjustment.Item2,0);
                    return new[]{new DbPt(s.X-d.Y*half,s.Y+d.X*half,0),new DbPt(e.X-d.Y*half,e.Y+d.X*half,0),
                        new DbPt(e.X+d.Y*half,e.Y-d.X*half,0),new DbPt(s.X+d.Y*half,s.Y-d.X*half,0)};
                };
                var ac=corners(a,sa);var bc=corners(b,sb);
                foreach(var w in new[]{a,b})
                {
                    var d=GetDir(w.Wall.ConPts[0],w.Wall.ConPts[1]);
                    foreach(var axis in new[]{d,new DbPt(-d.Y,d.X,0)})
                    {
                        var ap=ac.Select(p=>p.X*axis.X+p.Y*axis.Y).ToArray();var bp=bc.Select(p=>p.X*axis.X+p.Y*axis.Y).ToArray();
                        if(Math.Min(ap.Max(),bp.Max())-Math.Max(ap.Min(),bp.Min())<=SlicingConfig.P1GeometryToleranceMm)return false;
                    }
                }
                return true;
            }

            // Bounded coordinate descent over node decisions. This ranks geometric proxies,
            // not structural resistance or money. Actual node/geometry/resource gates still run.
            private Dictionary<string,Tuple<double,double>> PlanNodeDirections(
                Dictionary<double,List<Tuple<EbWallPanel,EbWallPanel>>> floors,
                HashSet<string> outer,double maximumWidth,double gap)
            {
                if(BatchPreparation==null)openingPlanCache.Clear();
                var nodes=new List<DirectionNode>();var walls=new List<DirectionWall>();
                foreach(var floor in floors.OrderBy(f=>f.Key))
                foreach(var tuple in floor.Value.OrderBy(t=>t.Item2.UniqueId,StringComparer.Ordinal)
                    .ThenBy(t=>Math.Min(t.Item1.ConPts[0].X,t.Item1.ConPts[1].X))
                    .ThenBy(t=>Math.Min(t.Item1.ConPts[0].Y,t.Item1.ConPts[1].Y)))
                {
                    var wall=tuple.Item1;var direction=GetDir(wall.ConPts[0],wall.ConPts[1]);
                    var row=new DirectionWall{Wall=wall,Original=tuple.Item2};
                    var ends=new[]{GetAxisStart(wall),GetAxisEnd(wall)};
                    for(int end=0;end<2;end++)
                    {
                        int index=nodes.FindIndex(n=>Math.Abs(n.Elevation-floor.Key)<1 && GMath.Distance2D(n.Point,ends[end])<10);
                        if(index<0){index=nodes.Count;nodes.Add(new DirectionNode{Point=ends[end],Elevation=floor.Key});}
                        if(Math.Abs(direction.X)>Math.Abs(direction.Y))nodes[index].HasX=true;else nodes[index].HasY=true;
                        if(end==0)row.Start=index;else row.End=index;
                    }
                    for(int state=0;state<4;state++)row.Adjustments[state]=NodeAdjustments(wall,outer.Contains(tuple.Item2.UniqueId),floor.Value,outer,(state&1)!=0,(state&2)!=0);
                    var agent=_algorithm as P5C3OnlineAgentAlgorithm;
                    row.Cuts=agent==null?new double[0]:agent.GetWallCutsForNodePlanning(tuple.Item2.UniqueId);
                    row.HasAgentSolution=agent!=null && !agent.IsMilp;
                    row.Holes=nodePlanningHoles.Where(h=>OpeningBelongsToWall(h,wall)).ToList();
                    row.Origin=ProjectLength(tuple.Item2.ConPts[0],GetDir(tuple.Item2.ConPts[0],tuple.Item2.ConPts[1]),wall.ConPts[0]);
                    walls.Add(row);
                }
                // Precompute rectangle intersections once, not once per optimization trial.
                // This also catches incompatible unequal-thickness junctions under the retained templates.
                var collisions=new List<DirectionCollision>();
                for(int i=0;i<walls.Count;i++)for(int j=i+1;j<walls.Count;j++)
                {
                    if(Math.Abs(walls[i].Wall.BotBaseElev-walls[j].Wall.BotBaseElev)>=1)continue;
                    var pair=new DirectionCollision{A=walls[i],B=walls[j]};
                    for(int a=0;a<4;a++)for(int b=0;b<4;b++)pair.States[a*4+b]=DirectionOverlap(pair.A,a,pair.B,b);
                    if(pair.States.Any(x=>x))collisions.Add(pair);
                }
                var verticalPairs=new List<Tuple<int,int>>();
                for(int i=0;i<nodes.Count;i++)if(nodes[i].IsJoint)
                {
                    int next=Enumerable.Range(0,nodes.Count).Where(j=>nodes[j].IsJoint && nodes[j].Elevation>nodes[i].Elevation+1 && GMath.Distance2D(nodes[j].Point,nodes[i].Point)<10)
                        .OrderBy(j=>nodes[j].Elevation).DefaultIfEmpty(-1).First();
                    if(next>=0)verticalPairs.Add(Tuple.Create(i,next));
                }
                var coupledPairs=verticalPairs.Concat(walls.Where(w=>w.Start!=w.End&&nodes[w.Start].IsJoint&&nodes[w.End].IsJoint)
                    .Select(w=>Tuple.Create(Math.Min(w.Start,w.End),Math.Max(w.Start,w.End)))).Distinct().ToList();
                var coupledSets=coupledPairs.Select(p=>Enumerable.Range(0,nodes.Count).Where(n=>nodes[n].IsJoint&&
                    (GMath.Distance2D(nodes[n].Point,nodes[p.Item1].Point)<10||GMath.Distance2D(nodes[n].Point,nodes[p.Item2].Point)<10)).ToArray())
                    .Where(s=>s.Length>2).GroupBy(s=>string.Join(",",s)).Select(g=>g.First()).ToList();
                Func<bool[],double[]> score=choice=>
                {
                    double invalid=collisions.Count(p=>p.States[DirectionState(p.A,choice)*4+DirectionState(p.B,choice)]),deficit=0,panels=0,openingCuts=0;
                    var wholeRows=walls.Select(w=> {
                        var a=w.Adjustments[DirectionState(w,choice)];var d=GetDir(w.Wall.ConPts[0],w.Wall.ConPts[1]);
                        double length=GMath.Distance2D(w.Wall.ConPts[0],w.Wall.ConPts[1])+a.Item1+a.Item2;
                        return new WholePanelRow{Wall=w.Wall,OriginalUid=w.Original.UniqueId,Direction=d,
                            Start=new DbPt(w.Wall.ConPts[0].X-d.X*a.Item1,w.Wall.ConPts[0].Y-d.Y*a.Item1,w.Wall.BotBaseElev),
                            Length=length,Mandatory=new List<double>{0,length},Holes=w.Holes};
                    }).ToList();
                    var intact=PlanIntactOpeningCuts(wholeRows,maximumWidth);
                    var records=new List<FinalWallCutRecord>();
                    var types=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var wall in walls)
                    {
                        var a=wall.Adjustments[(choice[wall.Start]?1:0)+(choice[wall.End]?2:0)];
                        double length=GMath.Distance2D(wall.Wall.ConPts[0],wall.Wall.ConPts[1]);
                        double start=-a.Item1,end=length+a.Item2;
                        var bounds=new List<double>{start};
                        // Same boundary-cut acceptance as ApplyModulusSplitsAsync: a service
                        // cut close to a mandatory junction is not an extra tiny panel.
                        foreach(double cut in wall.Cuts.Select(c=>c-wall.Origin).Where(c=>c>start+0.5 && c<end-0.5).OrderBy(c=>c))
                            if(cut-bounds.Last()+0.5>=SlicingConfig.MinWallWidth && end-cut+0.5>=SlicingConfig.MinWallWidth)bounds.Add(cut);
                        bounds.Add(end);bounds.Sort();
                        if(end<=start){invalid++;deficit+=SlicingConfig.MinWallWidth+start-end;continue;}
                        var direction=GetDir(wall.Wall.ConPts[0],wall.Wall.ConPts[1]);
                        var physicalStart=new DbPt(wall.Wall.ConPts[0].X+direction.X*start,wall.Wall.ConPts[0].Y+direction.Y*start,wall.Wall.BotBaseElev);
                        var localBounds=bounds.Select(c=>c-start).ToList();
                        if(wall.HasAgentSolution&&intact.TryGetValue(wall.Wall.UniqueId,out var intactBounds))
                            localBounds=new List<double>(intactBounds);
                        records.Add(new FinalWallCutRecord{OriginalWallUid=wall.Original.UniqueId,PhysicalStart=physicalStart,
                            Direction=direction,CutBoundariesMm=new List<double>(localBounds)});
                        openingCuts+=OpeningCutCount(localBounds,physicalStart,direction,wall.Holes);
                        bounds=localBounds.Select(c=>c+start).ToList();
                        for(int k=1;k<bounds.Count;k++)
                        {
                            double width=bounds[k]-bounds[k-1]-(k>1?gap/2:0)-(k<bounds.Count-1?gap/2:0);
                            double lack=Math.Max(0,SlicingConfig.MinWallWidth-width-SlicingConfig.P1GeometryToleranceMm);
                            if(lack>0){invalid++;deficit+=lack;}
                            if(wall.HasAgentSolution && width>maximumWidth+0.5){invalid++;deficit+=width-maximumWidth;}
                            panels+=Math.Max(1,Math.Ceiling((width-0.5)/maximumWidth));
                            types.Add(Math.Round(width,1).ToString(System.Globalization.CultureInfo.InvariantCulture)+"/"+wall.Wall.Thickness+"/"+(wall.Wall.TopBaseElev-wall.Wall.BotBaseElev));
                        }
                    }
                    double mismatch=verticalPairs.Count(p=>choice[p.Item1]!=choice[p.Item2]);
                    var online=_algorithm as P5C3OnlineAgentAlgorithm;
                    if(online!=null && !online.IsMilp)try{ValidateOnlineFinalVerticalSeams(online,records);}catch(InvalidOperationException){invalid++;}
                    if (_algorithm is ExperimentReplay1)
                    {
                        double dimensionError = walls.Sum(w => {
                            var a = w.Adjustments[DirectionState(w,choice)];
                            return ExperimentReplay1.WallLengthError(GMath.Distance2D(w.Wall.ConPts[0],w.Wall.ConPts[1])+a.Item1+a.Item2);
                        });
                        return new[]{invalid,dimensionError,deficit,mismatch};
                    }
                    return new[]{invalid,deficit,openingCuts,panels,mismatch,(double)types.Count};
                };
                Func<double[],double[],bool> better=(a,b)=>
                {
                    for(int i=0;i<a.Length;i++){if(a[i]<b[i]-0.0001)return true;if(a[i]>b[i]+0.0001)return false;}return false;
                };
                bool[] best=null;double[] bestScore=null;
                // Multiple starting points escape some local minima. None is a global direction rule.
                // Candidate seeds vary equal-score decisions without changing the safety gates.
                int seed=(_algorithm as P5C3OnlineAgentAlgorithm)?.CandidateSeed??0;
                for(int trial=0;trial<4;trial++)
                {
                    var random=new Random(unchecked(173+seed*17+trial*7919));
                    var choice=nodes.Select(n=>n.IsJoint?(trial==0?true:trial==1?false:random.Next(2)==0):n.HasX).ToArray();
                    var value=score(choice);
                    for(int sweep=0;sweep<12;sweep++)
                    {
                        bool changed=false;
                        for(int n=0;n<nodes.Count;n++)if(nodes[n].IsJoint)
                        {
                            choice[n]=!choice[n];var candidate=score(choice);
                            if(better(candidate,value)){value=candidate;changed=true;}else choice[n]=!choice[n];
                        }
                        // Move aligned floors or both ends of a wall together across a tie.
                        foreach(var pair in coupledPairs)
                        {
                            choice[pair.Item1]=!choice[pair.Item1];choice[pair.Item2]=!choice[pair.Item2];var candidate=score(choice);
                            if(better(candidate,value)){value=candidate;changed=true;}
                            else{choice[pair.Item1]=!choice[pair.Item1];choice[pair.Item2]=!choice[pair.Item2];}
                        }
                        foreach(var set in coupledSets)
                        {
                            foreach(int n in set)choice[n]=!choice[n];var candidate=score(choice);
                            if(better(candidate,value)){value=candidate;changed=true;}
                            else foreach(int n in set)choice[n]=!choice[n];
                        }
                        if(!changed)break;
                    }
                    if(best==null||better(value,bestScore)||(seed!=0&&value.SequenceEqual(bestScore)&&trial==3)){best=(bool[])choice.Clone();bestScore=value;}
                }
                var report=new StringBuilder("节点级方向选择：硬约束→避免切穿洞口→减少分板→跨层协调→尺寸复用。先尝试节点换向与跨层同步整板，再搜索洞口外切缝；未找到完整洞口可行方案时才保留原中切候选。有限几何搜索，非承载力验证或全局最优证明。\n");
                for(int n=0;n<nodes.Count;n++)if(nodes[n].IsJoint)
                    report.AppendLine("标高 "+nodes[n].Elevation.ToString("0.#")+" mm，节点 ("+nodes[n].Point.X.ToString("0.#")+", "+nodes[n].Point.Y.ToString("0.#")+")："+(best[n]?"X":"Y")+"向主导（保留节点构造与几何限制）");
                NodeDirectionReport=report.ToString();
                if(bestScore[0]>0)throw new InvalidOperationException("本次节点方向搜索未找到同时满足无重叠、墙板宽度和跨层竖缝一致的组合；这不代表不存在其他可行组合。\n"+NodeDirectionReport);
                return walls.ToDictionary(w=>w.Wall.UniqueId,w=>w.Adjustments[(best[w.Start]?1:0)+(best[w.End]?2:0)]);
            }
        }
    }
}
