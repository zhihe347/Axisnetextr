using System;
using System.Linq;
using Axisnetextr;
static class DrawingInteractionChecks
{
    static int count;
    static void Check(bool value,string name){if(!value)throw new Exception(name);count++;}
    public static void Run()
    {
        Check(DrawingAnnotations.Numbers("C0921 M10'21",false).Count==0,"opening codes not dimensions");
        Check(DrawingAnnotations.Numbers("±0.000",true).Single()==0,"zero elevation");
        Check(DrawingAnnotations.Numbers("-0.450",true).Single()==-450,"negative elevation converts metres");
        Check(DrawingAnnotations.Numbers("+3.600m",false).Single()==3600,"explicit metre overrides default");
        Check(DrawingAnnotations.Numbers("3600mm",true).Single()==3600,"explicit millimetre overrides default");
        Check(DrawingAnnotations.Numbers("窗台 900 洞高 1800",false).Count==2,"multiple numbers preserved for user choice");
        var labels=new[]{new DrawingLabel{Text="C1518 窗台高度900 洞高1800"}};
        Check(DrawingAnnotations.Suggest(labels,"C1518",true)==900,"explicit same-code sill suggestion");
        Check(DrawingAnnotations.Suggest(labels,"C1518",false)==1800,"sill is never mistaken for opening height");
        Check(!DrawingAnnotations.Suggest(labels,"C15",true).HasValue,"partial opening code rejected");
        Check(!DrawingAnnotations.Suggest(labels.Concat(new[]{new DrawingLabel{Text="C1518 窗台1200"}}),"C1518",true).HasValue,"conflicting annotations not auto selected");
        Check(!DrawingAnnotations.Suggest(new[]{new DrawingLabel{Text="窗台900"}},"C1518",true).HasValue,"unassociated sill not assigned by proximity");
        Check(DrawingAnnotations.TextHeight(new DrawingLabel{Height=double.NaN})==200,"old or corrupt text height uses finite fallback");
        var lines=new[]{new DrawingStroke{X1=-100,Y1=0,X2=100,Y2=0},new DrawingStroke{X1=0,Y1=-100,X2=0,Y2=100},new DrawingStroke{X1=2,Y1=-100,X2=2,Y2=100}};
        var points=DrawingPrecision.SnapCandidates(lines,1,0,8,true,true);
        Check(points.Count==2&&points.Any(p=>p.X==0)&&points.Any(p=>p.X==2),"dense intersections exposed as separate choices");
        Check(DrawingPrecision.SnapCandidates(lines.Concat(lines),1,0,8,true,true).Count==2,"duplicate line geometry does not duplicate choices");
        Check(DrawingPrecision.SnapCandidates(lines,0,0,8,false,false).Count==0,"disabled snap returns no candidates");
        var schedule=new DrawingSheet{Path="schedule.dwg",FileHash="v1"};
        Func<string,double,double,DrawingLabel> cell=(text,x,y)=>new DrawingLabel{Text=text,X=x,Y=y,Height=100,Width=300};
        schedule.Labels.AddRange(new[]{cell("编号",0,1000),cell("宽度",1000,1000),cell("高度",2000,1000),cell("窗台高度",3000,1000),cell("C1518",0,500),cell("1500",1000,500),cell("1800",2000,500),cell("900",3000,500)});
        var candidates=DrawingAnnotations.ScheduleCandidates(schedule,"C1518");Check(candidates.Count==1&&candidates[0].Height==1800&&candidates[0].Sill==900&&candidates[0].Width==1500,"header aligned table row yields distinct width height and sill");
        Check(candidates[0].Evidence.Contains("v1")&&candidates[0].Anchor.X==0,"table candidate carries version and location");
        Check(DrawingAnnotations.ScheduleCandidates(schedule,"C15").Count==0,"partial schedule code never matches");
        schedule.Labels.Add(cell("2100",2000,500));candidates=DrawingAnnotations.ScheduleCandidates(schedule,"C1518");Check(!candidates[0].Height.HasValue&&candidates[0].Issue.Contains("不唯一"),"ambiguous same-row height is not silently chosen");schedule.Labels.RemoveAt(schedule.Labels.Count-1);
        schedule.Labels[2].Text="高度(m)";schedule.Labels[6].Text="1.8";Check(DrawingAnnotations.ScheduleCandidates(schedule,"C1518")[0].Height==1800,"table column unit controls bare numeric cell");
        schedule.Labels.RemoveRange(0,4);Check(DrawingAnnotations.ScheduleCandidates(schedule,"C1518").Count==0,"plan proximity without table headers yields no schedule candidate");
        var provenance=DrawingPrecision.SnapCandidates(new[]{new DrawingStroke{Layer="A-GRID",X1=-10,Y1=0,X2=10,Y2=0},new DrawingStroke{Layer="WALL",X1=0,Y1=-10,X2=0,Y2=10}},0,0,1,true,true);Check(provenance.Single().Sources.Contains("A-GRID")&&provenance.Single().Sources.Contains("WALL"),"intersection reports both participating source layers");
        Console.WriteLine("PASS "+count+" drawing interaction checks");
    }
}
