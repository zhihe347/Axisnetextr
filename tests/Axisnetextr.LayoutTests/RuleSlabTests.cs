using System;
using System.Collections.Generic;
using System.Linq;
using Axisnetextr;
using Seam=Axisnetextr.RuleSlabPartition.WallSeam;

internal static class RuleSlabTests
{
    private static void Check(bool ok,string text)
    {
        if(!ok)throw new Exception(text);
    }
    private static Seam At(string floor,double x,double y,double dx=1,double dy=0) =>
        new Seam { Floor=floor, X=x, Y=y, DirX=dx, DirY=dy, Thickness=180 };

    // Independent exhaustive search of subsets of projected stations. Every
    // run must fit an integral number of pieces, including its end half gaps.
    private static int MaxHits(double length,double gap, double[] tests, int bestCount)
    {
        var at=tests.Distinct().OrderBy(x=>x).ToArray();
        int best=-1;
        for(int mask=0;mask<(1<<at.Length);mask++)
        {
            double prev=0;
            int pieces=0,hits=0;
            for(int j=0;j<=at.Length;j++)
            {
                if(j!=at.Length && (mask & (1<<j))==0)continue;
                double end=j==at.Length?length:at[j];
                double net=end-prev-(prev>0?gap/2:0)-(end<length?gap/2:0);
                int n=1;
                while(2500*n+gap*(n-1)<net-1e-6)n++;
                if(net+1e-6<900*n+gap*(n-1)){pieces=int.MaxValue;break;}
                pieces+=n;
                if(end<length)hits+=tests.Count(t=>t==end);
                prev=end;
            }
            if(pieces==bestCount)best=Math.Max(best,hits);
        }
        return best;
    }
    internal static void Run()
    {
        var projected=RuleSlabPartition.Projections("2F",new[]{10d,30,6010,30,10,4530,6010,4530},
            new[]{ At("2F",1310,35),At("2F",3160,4450,-1),At("2F",3210,640),
                At("1F",1870,30),At("2F",10,30),At("2F",4330,30,0,1),At("2F",4880,121) },.5);
        Check(projected.SequenceEqual(new[]{1300d,3150}),"Only same-storey seams along the two actual slab edges");
        var rotated=RuleSlabPartition.Projections("1",new[]{0d,0,3000,4000,-4000,3000,-1000,7000},
            new[]{At("1",-2500,5000,-.6,-.8),At("1",1200,1600,.6,.8),At("1",1200,1600,.8,-.6)},.5);
        Check(rotated.SequenceEqual(new[]{2500d,2000}),"Oblique and reversed reference walls");
        var tail=RuleSlabPartition.Solve(5180,900,2500,10,new[]{2010d,4400});
        Check(tail.Count==4 && tail.Contains(2010) && !tail.Contains(4400),"Eliminate a short terminal piece without an over-wide neighbour");
        var different=RuleSlabPartition.Solve(5000,900,2500,15.5,new[]{1000d,2499,2500,2501,4100});
        Check(different.SequenceEqual(new[]{0d,2500,5000}),"Equal hits prefer balanced widths");
        var repeated=RuleSlabPartition.Solve(4700,900,2500,10,new[]{2290d,2350,2290});
        Check(repeated.SequenceEqual(new[]{0d,2290,4700}),"A cut matching both wall edges counts twice");
        bool rejected=false;
        try{RuleSlabPartition.Solve(899.9,900,2500,10,new double[0]);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"A narrow slab cannot become a valid full-width panel");
        Console.WriteLine("PASS edge association by floor and orientation, terminal width, ties, double-sided alignment, infeasibility");
        var rng=new Random(717);
        for(int test=0;test<600;test++)
        {
            double length=900+rng.Next(1,13000)+.75;
            double gap=(test%5)*4.25;
            var candidates=Enumerable.Range(0,7).Select(_=>(double)rng.Next(1,(int)length)).ToArray();
            var cuts=RuleSlabPartition.Solve(length,900,2500,gap,candidates);
            int n=cuts.Count-1;
            double sum=(n-1)*gap;
            for(int i=0;i<n;i++)
            {
                double width=RuleSlabPartition.PieceWidth(cuts,i,gap);
                Check(width>=900-1e-6 && width<=2500+1e-6,"Net width test "+test);
                sum+=width;
            }
            Check(Math.Abs(sum-length)<1e-6 && cuts[0]==0 && cuts[n]==length,"Coverage test "+test);
            Check(n==1 || 2500*(n-1)+gap*(n-2)<length-1e-6,"Minimum count test "+test);
            int hits=candidates.Count(x=>cuts.Any(c=>Math.Abs(x-c)<1e-6));
            Check(hits==MaxHits(length,gap,candidates,n),"Alignment objective test "+test);
            Check(cuts.SequenceEqual(RuleSlabPartition.Solve(length,900,2500,gap,candidates.Reverse())),"Order-independent test "+test);
        }
        Console.WriteLine("PASS 600 fixed-seed slab layouts checked against exhaustive seam subsets, net width, coverage and order invariance");
    }
}
