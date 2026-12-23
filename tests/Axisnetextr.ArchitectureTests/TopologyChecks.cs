using System;
using System.Linq;
using System.Collections.Generic;
using Axisnetextr;
static class TopologyChecks
{
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;}
    static DrawingSource Source(){return new DrawingSource{Id="floor",BaseX=10000,BaseY=20000};}
    static ArchitecturalItem Wall(string geometry,double thickness=200,string kind="墙体")
    {return new ArchitecturalItem{SourceId="floor",Kind=kind,Coordinates=geometry,Thickness=thickness};}
    static DrawingLabel Label(string text,double x=1500,double y=200)
    {return new DrawingLabel{Text=text,X=x+10000,Y=y+20000};}
    public static void Run()
    {
        var r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new[]{Label("M1021")});
        var w=r.Single(x=>x.Kind=="墙体");var o=r.Single(x=>x.Kind=="门窗洞口");
        Check(w.Coordinates=="0,0,3000,0"&&w.SolidSegments.Count==2,"logical wall retains source solids");
        Check(o.ParentId==w.Id&&o.Coordinates=="1000,0,2000,0"&&!ArchitecturalTopology.NeedsAttention(o),"opening uses wall gap not label centre");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new DrawingLabel[0]);
        Check(r.Count==2,"unmarked gap is not filled");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0",100)},new[]{Label("M1021")});
        Check(r.Count(x=>x.Kind=="墙体")==2&&r.Where(x=>x.Kind=="门窗洞口").All(ArchitecturalTopology.NeedsAttention),"different thickness cannot auto bridge");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new[]{Label("M1021"),Label("C1021")});
        Check(r.Count(x=>x.Kind=="墙体")==2&&r.Where(x=>x.Kind=="门窗洞口").All(ArchitecturalTopology.NeedsAttention),"conflicting marks remain visible");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("1200,0,3000,0"),Wall("1100,-1000,1100,1000")},new DrawingLabel[0]);
        Check(r.Count==2&&r.Any(x=>x.Coordinates=="0,0,3000,0"),"perpendicular wall footprint bridges junction");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,100,0",100,"待核墙线"),Wall("1000,0,3000,0",100)},new[]{Label("M0921",500)});
        Check(r.Count==2&&r.All(x=>!ArchitecturalTopology.NeedsAttention(x)),"real short jamb connected by unique door evidence");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,4000,0")},new[]{Label("M1021")});
        Check(r.Single(x=>x.Kind=="门窗洞口").RecognitionIssue.Contains("文字投影"),"text alone requires review");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2050.000000005,0,3000,0")},new[]{Label("M10'21")});
        Check(r.Count==2&&!ArchitecturalTopology.NeedsAttention(r.Single(x=>x.Kind=="门窗洞口")),"floating point tolerance preserves measured special door width");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,4000,0")},new[]{Label("C20")});
        Check(r.Count==2&&ArchitecturalTopology.NeedsAttention(r.Single(x=>x.Kind=="门窗洞口")),"incomplete door window label is never silently dropped");
        var caps=new[]{new DrawingStroke{X1=11000,Y1=19900,X2=11000,Y2=20100},new DrawingStroke{X1=12000,Y1=19900,X2=12000,Y2=20100}};
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new DrawingLabel[0],caps);
        Check(r.Count==2&&r.Single(x=>x.Kind=="门窗洞口").ParentId==r.Single(x=>x.Kind=="墙体").Id,"unnumbered jamb opening belongs to logical wall");
        Check(r.Single(x=>x.Kind=="门窗洞口").Height==null&&r.Single(x=>x.Kind=="门窗洞口").Sill==0,"unnumbered door has floor level sill and unknown height");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new DrawingLabel[0],caps.Take(1));
        Check(r.Count==2&&r.All(x=>x.Kind=="墙体"),"one cap cannot establish unnumbered opening");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0"),Wall("1500,-1000,1500,1000")},new DrawingLabel[0],caps);
        Check(r.All(x=>x.Kind=="墙体"),"crossing obstruction prevents gap linkage");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new[]{Label("M1521")},caps);
        Check(r.Where(x=>x.Kind=="门窗洞口").All(ArchitecturalTopology.NeedsAttention),"conflicting numbered opening cannot become automatic unnumbered gap");
        Func<ArchitecturalItem[]> nearby=()=>new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0"),Wall("700,100,700,200",100),Wall("700,1100,700,2000",100)};
        r=ArchitecturalTopology.Reconstruct(Source(),nearby(),new[]{Label("M0921",1040,460)},caps);
        Check(r.Count(x=>x.Kind=="门窗洞口")==2&&r.Any(x=>(x.Label??"").StartsWith("无编号")&&x.Coordinates=="1000,0,2000,0"),"nearby label assigned to perpendicular door does not suppress unnumbered opening");
        r=ArchitecturalTopology.Reconstruct(Source(),nearby().Reverse(),new[]{Label("M0921",1040,460)},caps);
        Check(r.Count(x=>x.Kind=="门窗洞口")==2,"numbered ownership resolved independent of wall enumeration order");
        Check(ArchitecturalTopology.IsDoor(new ArchitecturalItem{Kind="门窗洞口",Label="C1",OpeningType="Door",Sill=900}),"explicit door type overrides label and stale sill");
        Check(!ArchitecturalTopology.IsDoor(new ArchitecturalItem{Kind="门窗洞口",Label="M1",OpeningType="Window",Sill=0}),"explicit floor level window remains a window");
        foreach(var name in new[]{"无编号洞口","无编号洞口1","无编号门洞（2）","无编号开口 3"," 无编号洞口：4 "})Check(ArchitecturalTopology.IsDoor(new ArchitecturalItem{Kind="门窗洞口",Label=name}),"legacy door naming: "+name);
        Check(!ArchitecturalTopology.IsDoor(new ArchitecturalItem{Kind="楼板洞口",Label="无编号洞口1"}),"floor holes never inherit wall door rules");
        var corner=new[]{Wall("100,0,2000,0"),Wall("0,100,0,2000")};corner[0].Reviewed=true;
        Check(ArchitecturalTopology.RepairJunctions(corner)==2,"architectural L corner filled at recognition stage");
        Check(corner[0].Coordinates=="0,0,2000,0"&&corner[1].Coordinates=="0,0,0,2000","L corner meets common axis intersection");
        Check(corner[0].SolidSegments.Single()=="100,0,2000,0"&&!corner[0].Reviewed,"junction retains source segment and requests floor review");
        Check(ArchitecturalTopology.RepairJunctions(corner)==0,"architectural junction repair is idempotent");
        var cross=new[]{Wall("-2000,0,-100,0"),Wall("100,0,2000,0"),Wall("0,-2000,0,-100"),Wall("0,100,0,2000")};
        Check(ArchitecturalTopology.RepairJunctions(cross)==4,"four truncated cross junction arms are all filled");
        Check(cross.All(x=>{var g=ArchitecturalWorkflow.Points(x.Coordinates);return g[0]==0&&g[1]==0||g[2]==0&&g[3]==0;}),"cross junction contains continuous centre geometry");
        corner=new[]{Wall("150,0,2000,0"),Wall("0,100,0,2000")};ArchitecturalTopology.RepairJunctions(corner);Check(corner[0].Coordinates=="150,0,2000,0","real clearance is not filled as corner");
        corner=new[]{Wall("100,0,2000,0"),Wall("0,100,0,2000")};corner[1].Excluded=true;Check(ArchitecturalTopology.RepairJunctions(corner)==0,"excluded architectural wall is not restored");
        corner=new[]{Wall("100,0,2000,0"),Wall("0,100,0,2000")};corner[1].SourceId="another-floor";Check(ArchitecturalTopology.RepairJunctions(corner)==0,"architectural junction repair respects floor boundaries");
        var terminating=Wall("-2000,0,-100,0");var crossing=Wall("0,-2000,0,2000");var opening=new ArchitecturalItem{SourceId="floor",Kind="门窗洞口",ParentId=crossing.Id,Coordinates="0,-500,0,500"};
        Check(ArchitecturalTopology.RepairJunctions(new[]{terminating,crossing,opening})==0,"known perpendicular doorway blocks architectural infill");
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("100,0,2000,0"),Wall("0,100,0,2000")},new DrawingLabel[0]);Check(r.All(x=>x.SolidSegments.Count==1),"new recognition automatically repairs L corners");
        var splitCaps=new[]{new DrawingStroke{X1=11000,Y1=19900,X2=11000,Y2=20000},new DrawingStroke{X1=11000,Y1=20000,X2=11000,Y2=20100},new DrawingStroke{X1=12000,Y1=19900,X2=12000,Y2=20100}};
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new DrawingLabel[0],splitCaps);
        Check(r.Count(x=>x.Kind=="门窗洞口")==1,"segmented jamb cap retains unnumbered door");
        splitCaps[1].Y1=20020;
        r=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new DrawingLabel[0],splitCaps);
        Check(r.All(x=>x.Kind!="门窗洞口"),"real break in jamb cap is not filled");
        var manual=new System.Collections.Generic.List<ArchitecturalItem>{Wall("0,0,1000,0"),Wall("2000,0,3000,0")};
        var original=manual[0].Id;var door=new ArchitecturalItem{Coordinates="1000,0,2000,0"};
        ArchitecturalTopology.AttachDoor(Source(),manual,door);
        Check(manual.Count==2&&manual[0].Coordinates=="0,0,3000,0"&&door.ParentId==original,"manual door merges split walls and keeps parent identity");
        Check(door.OpeningType=="Door"&&door.Sill==0&&door.Height==null,"manual door only needs measured width and entered height");
        Check(manual[0].SolidSegments.Count==2,"manual merge retains original solid evidence");
        OpeningCodesAndHosts();
        JunctionFragmentChecks();
        Console.WriteLine("PASS "+count+" topology regression checks");
    }

    private static void OpeningCodesAndHosts()
    {
        foreach(var mark in new[]{"BLM1024","dym－10’21","TLM1021","JM1021","DK1024","dk－10’24"})
        {
            var result=ArchitecturalTopology.Reconstruct(Source(),new[]{Wall("0,0,1000,0"),Wall("2000,0,3000,0")},new[]{Label(mark)});
            var opening=result.Single(x=>x.Kind=="门窗洞口");
            Check(opening.OpeningType=="Door"&&opening.Sill==0&&opening.ParentId==result.Single(x=>x.Kind=="墙体").Id&&
                opening.Coordinates=="1000,0,2000,0"&&opening.Height==(mark.EndsWith("24",StringComparison.Ordinal)?2400:2100),"door code, height and measured gap: "+mark);
        }
        var jambs=new[]{new DrawingStroke{X1=11000,Y1=19900,X2=11000,Y2=20100},
            new DrawingStroke{X1=12000,Y1=19900,X2=12000,Y2=20100}};
        var atJunction=ArchitecturalTopology.Reconstruct(Source(),
            new[]{Wall("0,0,1000,0"),Wall("2140,0,4000,0"),Wall("2070,100,2070,1600",140)},
            new[]{Label("DK1024")},jambs).Single(x=>x.Kind=="门窗洞口");
        Check(atJunction.Coordinates=="1000,0,2000,0"&&atJunction.Height==2400&&!ArchitecturalTopology.NeedsAttention(atJunction),
            "door at a wall junction uses the near face and measured caps instead of counting the crossing thickness");
        var source=Source();source.FileHash="fixture";source.Scope=new double[]{9900,19900,14500,21000};
        var sheet=new DrawingSheet{FileHash="fixture",Labels=new List<DrawingLabel>{Label("DYM12"),Label("BLM1024",3700,400)}};
        var openings=new List<ArchitecturalItem>();
        Check(ArchitecturalTopology.RecoverOpenings(source,openings,sheet)==2&&openings.All(o=>o.OpeningType=="Door"&&o.ParentId==null&&ArchitecturalTopology.NeedsAttention(o)),
            "supplemental pass preserves incomplete and unmatched marked doors for review");
        Check(ArchitecturalTopology.RecoverOpenings(source,openings,sheet)==0&&openings.Count==2,"supplemental pass is idempotent");

        var first=Wall("0,0,4000,0");var parallel=Wall("0,120,4000,120");var crossing=Wall("1500,-1000,1500,1000");
        var shortWall=Wall("2000,0,3000,0");var excluded=Wall("0,0,4000,0");excluded.Excluded=true;
        var upstairs=Wall("0,0,4000,0");upstairs.SourceId="upstairs";
        var window=new ArchitecturalItem{Kind="门窗洞口",SourceId=source.Id,OpeningType="Window",Height=1400,Sill=900,Coordinates="1000,0,2000,0"};
        var items=new List<ArchitecturalItem>{first,parallel,crossing,shortWall,excluded,upstairs,window};
        Check(!ArchitecturalTopology.SetOpeningWall(items,window,crossing)&&!ArchitecturalTopology.SetOpeningWall(items,window,shortWall)&&
            !ArchitecturalTopology.SetOpeningWall(items,window,excluded)&&!ArchitecturalTopology.SetOpeningWall(items,window,upstairs)&&window.ParentId==null,
            "manual association rejects perpendicular, short, excluded and other-floor walls without changing the opening");
        ArchitecturalTopology.RedrawOpening(items,window,"1000,60,2000,60");
        Check(window.ParentId==null,"ambiguous redraw leaves ownership pending");
        Check(ArchitecturalTopology.SetOpeningWall(items,window,first)&&window.ParentId==first.Id&&window.Coordinates=="1000,0,2000,0"&&window.Sill==900,
            "manual selection projects the opening onto the chosen wall while preserving window dimensions");
        parallel.Coordinates="0,80,4000,80";
        Check(!ArchitecturalTopology.SetOpeningWall(items,window,parallel)&&window.ParentId==first.Id,"manual pick cannot steal the opening from a wall on its exact centreline");
        parallel.Coordinates="0,120,4000,120";
        ArchitecturalTopology.RedrawOpening(items,window,"2000,120,1000,120");
        Check(window.ParentId==parallel.Id&&window.OpeningType=="Window"&&window.Height==1400,"redraw prefers its exact wall axis and preserves type and height");
        ArchitecturalTopology.RedrawOpening(items,window,"1000,6000,2000,6000");
        Check(window.ParentId==null,"redraw drops stale parent when no wall matches");
        window.ParentId=parallel.Id;
        Check(ArchitecturalTopology.NeedsAttention(window,items)&&ArchitecturalTopology.OpeningHostIssue(window,items)!=null,"legacy off-wall link is flagged before confirmation");

        first=Wall("1000,0,0,0");var second=Wall("3000,0,2000,0");
        window.Coordinates="1000,0,2000,0";window.ParentId=null;
        items=new List<ArchitecturalItem>{first,second,crossing,window};
        Check(!ArchitecturalTopology.SetOpeningWall(items,window,second)&&items.Contains(second),"intersecting wall prevents a false split-wall join");
        items.Remove(crossing);
        items.Add(Wall("0,80,3000,80"));
        Check(ArchitecturalTopology.SetOpeningWall(items,window,second)&&first.SolidSegments.Count==2&&window.ParentId==first.Id&&
            window.OpeningType=="Window"&&window.Sill==900&&!items.Contains(second),"aligned jambs take precedence over a nearby complete wall and preserve window type");
    }

    private static void JunctionFragmentChecks()
    {
        var horizontal=Wall("100,0,2400,0");
        var vertical=Wall("0,100,0,2200");
        var cap=Wall("125,-100,125,100",450,"待核墙线");
        var separate=Wall("1000,800,1000,940",220,"待核墙线");
        var result=ArchitecturalTopology.Reconstruct(Source(),new[]{horizontal,vertical,cap,separate},new DrawingLabel[0]);
        Check(!result.Contains(cap)&&result.Contains(separate)&&horizontal.Coordinates=="0,0,2400,0",
            "covered L-junction cap is omitted while a distinct short wall remains");
        cap.Kind="墙体";
        cap.Evidence="双边线重合区段中心线";
        var door=new ArchitecturalItem{SourceId="floor",Kind="门窗洞口",ParentId=horizontal.Id,Coordinates="250,0,1250,0"};
        Check(ArchitecturalTopology.RemoveRecognizedJunctionFragments(new[]{horizontal,vertical,cap,door})==0&&!cap.Excluded,
            "cleanup does not assume a known aperture is solid wall");
        Check(ArchitecturalTopology.RemoveRecognizedJunctionFragments(new[]{horizontal,vertical,cap})==1&&cap.Excluded&&
            ArchitecturalTopology.RemoveRecognizedJunctionFragments(new[]{horizontal,vertical,cap})==0,
            "old recognized artifacts can be cleaned without deleting source records");
    }
}
