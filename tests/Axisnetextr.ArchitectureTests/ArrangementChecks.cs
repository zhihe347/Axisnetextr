using System;
using System.Linq;
using Axisnetextr;

static class ArrangementChecks
{
    static int count;
    static void Check(bool condition,string name){if(!condition)throw new Exception(name);count++;Console.WriteLine("PASS arrangement: "+name);}
    static void Throws(Action action,string name){bool caught=false;try{action();}catch(InvalidOperationException){caught=true;}Check(caught,name);}
    static ArchitecturalProject Fixture()
    {
        var p=new ArchitecturalProject();var f=new DrawingSource{Id="f1",FloorName="1F",Path="test.dwg",FileHash="test",MillimetresPerUnit=1,BaseX=0,BaseY=0,Bottom=0,Top=3000,MappingReviewed=true,InventoryReviewed=true,Evidence="fixture"};p.Sources.Add(f);
        string[] shapes={"0,0;0,6000","4000,0;4000,6000","0,0;4000,0","0,6000;4000,6000","0,0;4000,0;4000,6000;0,6000"};
        for(int i=0;i<5;i++)p.Items.Add(new ArchitecturalItem{Id="a"+i,SourceId=f.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(f),Coordinates=shapes[i],Kind=i==4?"楼板区域":"墙体",Label="item"+i,Reviewed=true,Evidence="fixture",Thickness=999});
        ArchitecturalWorkflow.ConfirmArchitecture(p);return p;
    }
    static ArrangementScheme Ready(ArchitecturalProject p)
    {
        var s=ArrangementEngine.Create(p,"test");foreach(var m in s.Members){m.Thickness=m.Kind=="wall"?200:150;m.Material="C30";m.SeismicGrade=3;m.Note="fixture";m.Reviewed=true;}
        s.FoundationNote="fixture";s.DiaphragmNote="fixture";s.EngineeringNote="fixture";return s;
    }
    static ArrangementMember Slab(ArrangementScheme s){return s.Members.Single(m=>m.Kind=="slab");}
    static double Area(double[] g){return (g.Where((v,i)=>i%2==0).Max()-g.Where((v,i)=>i%2==0).Min())*(g.Where((v,i)=>i%2==1).Max()-g.Where((v,i)=>i%2==1).Min());}
    public static void Run()
    {
        var p=Fixture();var s=ArrangementEngine.Create(p,"base");
        Check(s.Members.All(m=>m.Thickness==null&&m.Material==null&&!m.Reviewed),"architectural thickness never becomes design thickness");
        Check(Slab(s).Direction=="X","short span proposed");
        var baseline=ArchitecturalWorkflow.Stamp(p);Slab(s).Coordinates="0,0;2000,0;2000,6000;0,6000";Check(ArchitecturalWorkflow.Stamp(p)==baseline,"design edit preserves architecture");
        s=Ready(p);Check(ArrangementEngine.Check(p,s,true).Count==0,"complete simple scheme validates");ArrangementEngine.Confirm(p,s);Check(s.ConfirmedStamp==ArrangementEngine.Stamp(s),"confirmation stamped");s.Members[0].Thickness=220;Check(s.ConfirmedStamp!=ArrangementEngine.Stamp(s),"parameter edit invalidates confirmation");
        s=Ready(p);s.Floors[0].OffsetX=123;Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"floor translation preserves same-floor support");
        Check(ArrangementEngine.Check(p,s,true).Any(e=>e.Message.Contains("调整")),"floor translation requires adjustment acceptance");
        s=Ready(p);s.Members[0].Included=false;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"excluded wall stops support");
        s=Ready(p);s.Members[0].Coordinates="0,0;0,3000";var part=new ArrangementMember{Kind="wall",Id="part",FloorId="f1",SourceIds=new System.Collections.Generic.List<string>{"a0"},Coordinates="0,3000;0,6000"};s.Members.Add(part);
        Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"two contiguous walls cover a slab edge");part.Coordinates="0,3100;0,6000";Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"gap cannot become support");
        part.Coordinates="0,3000;0,6000";part.Thickness=200;part.Material="C30";part.SeismicGrade=3;ArrangementEngine.MergeWalls(p,s,new System.Collections.Generic.List<ArrangementMember>{s.Members[0],part});Check(s.Members.Count==5&&ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"merge contiguous walls");
        s=Ready(p);s.Members[0].Locked=true;Throws(()=>ArrangementEngine.MergeWalls(p,s,new System.Collections.Generic.List<ArrangementMember>{s.Members[0],s.Members[1]}),"locked wall cannot merge");
        s=Ready(p);var child=ArrangementEngine.SplitSlab(s,Slab(s),3000,false);Check(s.Members.Count(m=>m.Kind=="slab")==2,"slab split creates two regions");Check(child.SourceIds.Single()=="a4","split preserves architectural source");Check(s.Members.Where(m=>m.Kind=="slab").All(m=>ArrangementEngine.Supports(p,s,m,"X").Complete),"parallel subdivisions retain support");Check(!s.AdjustmentsAccepted,"split requires adjustment acceptance");
        s=Ready(p);Throws(()=>ArrangementEngine.SplitSlab(s,Slab(s),0,true),"zero area split rejected");
        p=Fixture();p.Items.Add(new ArchitecturalItem{Id="door",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="门窗洞口",ParentId="a0",Coordinates="0,2000;0,3000",Height=2100,Sill=0,Reviewed=true,Evidence="fixture"});ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        s.IntegralWallPanels=false;ArrangementEngine.ProposeDirections(p,s,false);Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"non integral opening removes solid support interval");
        Check(Slab(s).Direction=="Y","alternative solid support direction selected");
        p.Items.Last().Sill=null;ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);Check(ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("洞口高度")),"unknown sill blocks build");
        p=Fixture();var upper=new DrawingSource{Id="f2",FloorName="2F",Path="test.dwg",FileHash="test",MillimetresPerUnit=1,BaseX=0,BaseY=0,Bottom=3000,Top=6000,MappingReviewed=true,InventoryReviewed=true,Evidence="fixture"};p.Sources.Add(upper);
        foreach(var a in p.Items.ToList())p.Items.Add(new ArchitecturalItem{Id="upper"+a.Id,SourceId="f2",SourceRevision=ArchitecturalWorkflow.SourceRevision(upper),Kind=a.Kind,Coordinates=a.Coordinates,Reviewed=true,Evidence="fixture"});ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        Check(ArrangementEngine.Check(p,s).Count==0,"aligned adjacent storeys validate");
        p.Items.Add(new ArchitecturalItem{Id="upper-only",SourceId="f2",SourceRevision=ArchitecturalWorkflow.SourceRevision(upper),
            Kind="墙体",Coordinates="2000,0;2000,6000",Reviewed=true,Evidence="fixture"});
        ArchitecturalWorkflow.ConfirmArchitecture(p);
        s=Ready(p);
        s.AdjustmentsAccepted=true;
        var upperWall=s.Members.Single(m=>m.SourceIds.Contains("upper-only"));
        Check(upperWall.Included&&ArrangementEngine.Check(p,s,true).Count==0,"an upper-only wall is included and can pass model confirmation");
        ArrangementEngine.Confirm(p,s);
        Check(ArrangementEngine.VerticalPaths(p,s).Single(row=>row.MemberId==upperWall.Id).Supports=="",
            "the optional report preserves the missing lower wall information");
        var lowerSlab=s.Members.Single(m=>m.Kind=="slab"&&m.FloorId=="f1");
        var upperSlab=s.Members.First(m=>m.Kind=="slab"&&m.FloorId=="f2");
        upperSlab.BearingReviewed=true;upperSlab.LoadsReviewed=true;
        Check(ArrangementEngine.SetSlabThickness(s,new[]{upperSlab},180)==1&&upperSlab.Thickness==180&&lowerSlab.Thickness==150&&
            !upperSlab.BearingReviewed&&!upperSlab.LoadsReviewed&&s.ConfirmedStamp==null,"changing one slab keeps other thicknesses and invalidates dependent reviews");
        upperSlab.Locked=true;
        Throws(()=>ArrangementEngine.SetSlabThickness(s,new[]{lowerSlab,upperSlab},200),"locked slab rejects the whole thickness selection");
        Check(lowerSlab.Thickness==150&&upperSlab.Thickness==180,"invalid batch cannot partially change slab thicknesses");
        upperSlab.Locked=false;
        Throws(()=>ArrangementEngine.SetSlabThickness(s,new[]{lowerSlab,upperSlab},3100),"local slab thickness cannot extend below the storey");
        s=Ready(p);p.Items[0].Coordinates="0,0;0,5900";Check(ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("建筑输入")),"source changes invalidate scheme");
        Check(!ArrangementEngine.SplitAlongFirstEdge(0,0,4000,0,"X",true),"confirmed X span overrides legacy long-edge decision");
        Check(ArrangementEngine.SplitAlongFirstEdge(0,0,4000,0,"Y",false),"Y span uses X slicing axis");
        Check(ArrangementEngine.SplitAlongFirstEdge(0,0,4000,0,null,true),"legacy slab direction preserved");
        Throws(()=>ArrangementEngine.SplitAlongFirstEdge(0,0,4000,10,"X",true),"rotated slab with axis direction rejected");
        Throws(()=>ArrangementEngine.SplitAlongFirstEdge(0,0,4000,0,"Z",true),"unknown direction rejected");
        p=Fixture();p.Items.Add(new ArchitecturalItem{Id="hole",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="楼板洞口",Coordinates="1000,1000;2000,1000;2000,2000;1000,2000",Reviewed=true,Evidence="fixture"});ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);Check(!ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("楼板洞口")),"automatic subdivision excludes floor opening");Check(Math.Abs(s.Members.Where(m=>m.Kind=="slab").Sum(m=>Area(ArrangementEngine.Geometry(s,m)))-23000000)<1,"subdivision preserves area minus opening");s.Members.First(m=>m.Kind=="slab").Coordinates=p.Items.First(a=>a.Id=="a4").Coordinates;Check(ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("楼板洞口")),"manual slab covering hole is still rejected");
        Check(!ArrangementEngine.Rectangle(new[]{0.0,0,4000,0,0,0,0,6000}),"repeated rectangle vertex rejected");
        p=Fixture();s=Ready(p);s.Members.Add(new ArrangementMember{Id="duplicate",FloorId="f1",SourceIds=new System.Collections.Generic.List<string>{"a0"},Kind="wall",Coordinates=s.Members[0].Coordinates,Thickness=200,Material="C30",SeismicGrade=3});Check(ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("重复墙段")),"overlapping walls rejected");
        p=Fixture();s=Ready(p);Check(ArrangementEngine.ProposeReducedWalls(p,s)>0,"geometric reduction can remove redundant unlocked wall");Check(!ArrangementEngine.Check(p,s).Any(e=>e.Blocking),"reduction preserves geometric constraints");Check(s.Members.Where(m=>!m.Included).All(m=>!m.Reviewed),"reduced walls require review");
        s=Ready(p);foreach(var m in s.Members)m.Locked=true;Check(ArrangementEngine.ProposeReducedWalls(p,s)==0,"wall reduction honors locks");
        s=Ready(p);Check(ArrangementEngine.FabricationEstimate(s).Contains("待输入"),"manufacturing estimate never invents limits");s.TransportWidthLimit=2500;s.TransportMassLimitKg=5000;s.DensityKgM3=2500;Check(ArrangementEngine.FabricationEstimate(s).Contains("理想均分"),"manufacturing estimate explicitly identified");var before=ArrangementEngine.Stamp(s);s.TransportMassLimitKg=4000;Check(before!=ArrangementEngine.Stamp(s),"manufacturing changes invalidate scheme stamp");
        s.TransportMassLimitKg=double.NaN;Check(ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("有限数值")),"nonfinite manufacturing parameter rejected");
        p=Fixture();ArchitecturalWorkflow.Generate(p);p.Choices[2].Role="非承重墙";p.Choices[2].ReviewNote="old choice";s=ArrangementEngine.Create(p,"migrated");Check(!s.Members[2].Included&&s.Members[2].Note=="old choice"&&!s.Members[2].Reviewed,"legacy choice imported without auto-confirmation");
        p.CandidateInputStamp="stale";s=ArrangementEngine.Create(p,"fresh");Check(s.Members.All(m=>m.Included),"stale legacy choices never imported");
        p=Fixture();p.Items.Last().Coordinates="0,0;4000,0;4000,6000";ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);Slab(s).Included=false;Check(ArrangementEngine.Check(p,s,true).Count==0,"unsupported slab can be explicitly excluded with review");
        p=Fixture();p.Items[0].Coordinates="0,0;0,2000";p.Items.Add(new ArchitecturalItem{Id="piece",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="墙体",Coordinates="0,3000;0,6000",Thickness=p.Items[0].Thickness,Reviewed=true,Evidence="fixture"});p.Items.Add(new ArchitecturalItem{Id="door",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="门窗洞口",ParentId="a0",Coordinates="0,2000;0,3000",Height=2100,Sill=0,Reviewed=true,Evidence="fixture"});ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);s.IntegralWallPanels=false;var fragments=s.Members.Where(m=>m.SourceIds.Contains("a0")||m.SourceIds.Contains("piece")).ToList();ArrangementEngine.MergeWalls(p,s,fragments);Check(fragments[0].SourceIds.Count==2&&ArrangementEngine.Openings(p,fragments[0]).Count==1,"logical wall preserves two fragments and opening association");Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"logical merge does not turn opening into solid support");
        var wallWithOpening=fragments[0];wallWithOpening.Included=false;
        Check(ArrangementEngine.VisibleOpenings(p,s,"f1").Count==0&&ArrangementEngine.Openings(p,wallWithOpening).Count==0,"excluded wall removes dependent openings from scheme");
        wallWithOpening.Included=true;Check(ArrangementEngine.VisibleOpenings(p,s,"f1").Count==1&&!p.Items.Single(a=>a.Id=="door").Excluded,"restoring wall restores opening without changing architecture");
        p.Items.Single(a=>a.Id=="a0").Excluded=true;var dependent=p.Items.Single(a=>a.Id=="door");dependent.Reviewed=false;
        Check(ArchitecturalWorkflow.ExcludedWithWall(p,dependent)&&!ArchitecturalWorkflow.Validate(p).Any(e=>e.StartsWith(dependent.Id+"：")),"architectural exclusion suppresses dependent opening checks");
        p.Items.Single(a=>a.Id=="a0").Excluded=false;Check(!ArchitecturalWorkflow.ExcludedWithWall(p,dependent)&&ArchitecturalWorkflow.Validate(p).Any(e=>e.StartsWith(dependent.Id+"：")),"restored architectural parent restores opening review requirement");
        p=Fixture();p.Items.Last().Coordinates="0,0;2000,0;4000,0;4000.00001,6000;0,6000;0,0";ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        Check(ArrangementEngine.Rectangle(ArrangementEngine.Geometry(s,Slab(s))),"closed collinear noisy boundary is normalized");
        Check(!ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("边界")||e.Message.Contains("支承缺口")),"normal CAD noise does not require redrawing");
        Check(ArrangementEngine.PrepareSlabs(p,s)==0,"boundary preparation is idempotent");
        p=Fixture();s=Ready(p);
        var sourceSlab=Slab(s);
        var strip=new ArrangementMember{Kind="slab",Name="legacy strip",FloorId=sourceSlab.FloorId,
            SourceIds=sourceSlab.SourceIds.ToList(),Coordinates="0,3000;4000,3000;4000,3000.000000001;0,3000.000000001"};
        s.Members.Add(strip);
        Check(!ArrangementEngine.LayoutMembers(p,s).Contains(strip)&&ArrangementEngine.Check(p,s,true).Count==0,
            "zero-area legacy partitions do not appear in the layout or hold up model confirmation");
        s.Members.Remove(strip);
        s.Members.Add(new ArrangementMember{Kind="wall",FloorId=sourceSlab.FloorId,Coordinates="0,3000;2000,3000"});
        s.Members.Add(new ArrangementMember{Kind="wall",FloorId=sourceSlab.FloorId,Coordinates="2000,3000.000000001;4000,3000.000000001"});
        ArrangementEngine.PrepareSlabs(p,s);
        var preparedSlabs=s.Members.Where(m=>m.Kind=="slab").ToList();
        Check(preparedSlabs.Count==2&&preparedSlabs.All(m=>ArrangementEngine.Rectangle(ArrangementEngine.Geometry(s,m))),
            "nearly coincident wall lines create one partition boundary and no narrow extra region");
        p=Fixture();p.Items.Last().Coordinates="0,0;4000,0;4000,2000;2000,2000;2000,6000;0,6000";ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        Check(s.Members.Count(m=>m.Kind=="slab")==2&&Math.Abs(s.Members.Where(m=>m.Kind=="slab").Sum(m=>Area(ArrangementEngine.Geometry(s,m)))-16000000)<1,"L footprint decomposes without filling missing corner");
        Check(s.Members.Where(m=>m.Kind=="slab").All(m=>m.SourceIds.SequenceEqual(new[]{"a4"})),"decomposed slabs retain original architectural source");
        Check(s.Members.Where(m=>m.Kind=="slab").Any(m=>!ArrangementEngine.Supports(p,s,m,"X").Complete&&!ArrangementEngine.Supports(p,s,m,"Y").Complete),"artificial partition is not a supporting wall");
        p=Fixture();s=Ready(p);Slab(s).Coordinates="100,0;3900,0;3900,6000;100,6000";
        Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"slab boundary at actual wall face finds bearing");
        Slab(s).Coordinates="150,0;3850,0;3850,6000;150,6000";var support=ArrangementEngine.Supports(p,s,Slab(s),"X");Check(!support.Complete&&support.MissingEdges.Count==2,"boundary outside wall footprint exposes both missing supports");
        Slab(s).Locked=true;Slab(s).Coordinates="0,0;4000,0;4000,2000;2000,2000;2000,6000;0,6000";Check(ArrangementEngine.PrepareSlabs(p,s)==0,"locked slab geometry is never automatically rewritten");
        Check(ArrangementEngine.BoundaryProblem(new[]{0.0,0,4000,6000,0,6000,4000,0})!=null,"self crossing footprint never auto fills bounding box");
        p=Fixture();var door=new ArchitecturalItem{Id="integral-door",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="门窗洞口",ParentId="a0",Coordinates="0,2000;0,3000",OpeningType="Door",Height=2100,Sill=0,Reviewed=true,Evidence="fixture"};p.Items.Add(door);ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        Check(s.IntegralWallPanels&&ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"integral panel carries slab above door without separate beam");
        Check(Slab(s).Direction=="X","integral panel retains short span over door");
        door.OpeningType="Window";door.Sill=900;door.Height=1500;Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"integral panel carries slab above window with known sill");
        door.Sill=null;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"window sill remains required");door.OpeningType="Door";door.Height=2100;
        door.Sill=null;Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete&&ArchitecturalTopology.OpeningSill(door)==0,"door only needs measured width and height");
        door.Height=null;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"unknown door head cannot establish concrete at bearing level");
        door.Height=2850;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"door reaching slab underside is not supporting concrete");
        door.Height=3000;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"full height opening never becomes solid bearing");
        door.Height=2100;s.IntegralWallPanels=false;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"non integral mode preserves opening gap");
        var modeStamp=ArrangementEngine.Stamp(s);s.IntegralWallPanels=true;Check(modeStamp!=ArrangementEngine.Stamp(s),"bearing system change invalidates approval");
        door.OpeningType=null;door.Label="无编号开口 1";Check(ArchitecturalTopology.OpeningSill(door)==0,"old unnumbered opening record follows authorized door rule");
        var typeStamp=ArchitecturalWorkflow.Stamp(p);door.OpeningType="Door";Check(typeStamp!=ArchitecturalWorkflow.Stamp(p),"door type participates in architectural fingerprint");
        var upperFloor=new DrawingSource{Id="f2",FloorName="2F",Path="test.dwg",FileHash="test",MillimetresPerUnit=1,BaseX=0,BaseY=0,Bottom=3000,Top=6000,MappingReviewed=true,InventoryReviewed=true,Evidence="fixture"};p.Sources.Add(upperFloor);
        foreach(var item in p.Items.Where(a=>a.Kind!="门窗洞口").ToList())p.Items.Add(new ArchitecturalItem{Id="up-"+item.Id,SourceId="f2",SourceRevision=ArchitecturalWorkflow.SourceRevision(upperFloor),Kind=item.Kind,Coordinates=item.Coordinates,Reviewed=true,Evidence="fixture"});ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        Check(!ArrangementEngine.Check(p,s).Any(e=>e.Message.Contains("下层实墙")),"integral lower wall head supports aligned upper wall across doorway");
        p=Fixture();door=new ArchitecturalItem{Id="unnumbered",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="门窗洞口",ParentId="a0",Coordinates="0,2000;0,3000",Label="无编号洞口1",Height=2100,Reviewed=true,Evidence="fixture"};p.Items.Add(door);ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"legacy unnumbered aperture uses same integral support as numbered door");
        door.Height=null;ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);var pending=ArrangementEngine.Supports(p,s,Slab(s),"X");
        Check(pending.CandidateComplete&&!pending.Complete&&pending.MissingEdges.Count==0&&pending.PendingOpeningIds.Contains(door.Id),"unknown door height is pending data rather than missing support");
        Check(Slab(s).Direction=="X"&&!ArrangementEngine.Check(p,s).Any(i=>i.Message.Contains("支承缺口")),"unnumbered aperture retains span proposal without false support gap");
        Check(ArrangementEngine.Check(p,s).Any(i=>i.Blocking&&i.Message.Contains("门洞高度")),"pending height still blocks native model generation");
        Throws(()=>ArrangementEngine.Confirm(p,s),"candidate support never bypasses required opening dimensions");
        door.Height=2900;ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);pending=ArrangementEngine.Supports(p,s,Slab(s),"X");Check(!pending.CandidateComplete&&pending.MissingEdges.Count>0,"known unnumbered opening above bearing level remains a real gap");
        door.Height=2100;door.OpeningType="Window";Check(!ArchitecturalTopology.IsDoor(door)&&ArchitecturalTopology.OpeningSill(door)==null,"explicit window type overrides legacy unnumbered label");
        p=Fixture();s=Ready(p);s.Members[0].Coordinates="0,100;0,5900";s.Members[1].Coordinates="4000,100;4000,5900";
        Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"perpendicular wall footprints cover corner end gaps");
        Check(ArrangementEngine.Supports(p,s,Slab(s),"X").WallIds.Contains(s.Members[2].Id),"actual transverse bearing wall appears in support explanation");
        s.Members[2].Included=false;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"excluded transverse wall cannot close corner gap");
        s.Members[2].Included=true;s.Members[0].Coordinates="0,150;0,5900";Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"real fifty millimetre clearance remains uncovered");
        Check(ArrangementEngine.ResolveWallJunctions(s)>0&&ArrangementEngine.Geometry(s,s.Members[0])[1]==150,"junction repair does not stretch across unmatched clearance");
        p=Fixture();s=Ready(p);s.Members[0].Coordinates="0,100;0,5900";s.Members[1].Coordinates="4000,100;4000,5900";s.Members[2].Coordinates="100,0;3900,0";s.Members[3].Coordinates="100,6000;3900,6000";
        Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"mutually trimmed L corners require explicit geometry repair");
        var architectureBefore=ArchitecturalWorkflow.Stamp(p);Check(ArrangementEngine.ResolveWallJunctions(s)==4&&ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"four face terminated walls form closed bearing after junction repair");
        Check(ArchitecturalWorkflow.Stamp(p)==architectureBefore&&!s.AdjustmentsAccepted&&s.ConfirmedStamp==null,"junction repair preserves architecture and invalidates approval");
        Check(ArrangementEngine.ResolveWallJunctions(s)==0,"junction repair is idempotent");
        p=Fixture();s=Ready(p);s.Members[0].Coordinates="0,100;0,5900";s.Members[0].Locked=true;var lockedCoordinates=s.Members[0].Coordinates;ArrangementEngine.ResolveWallJunctions(s);Check(s.Members[0].Coordinates==lockedCoordinates,"locked wall endpoints are never extended");
        p=Fixture();s=Ready(p);s.Members[0].Coordinates="0,0;0,2900";s.Members.Add(new ArrangementMember{Kind="wall",FloorId="f1",SourceIds=new System.Collections.Generic.List<string>{"a0"},Coordinates="0,3100;0,6000",Thickness=200});var tee=new ArrangementMember{Kind="wall",FloorId="f1",SourceIds=new System.Collections.Generic.List<string>{"a2"},Coordinates="0,3000;2000,3000",Thickness=200};s.Members.Add(tee);
        Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"T junction cross wall covers its full physical thickness");
        tee.Thickness=100;Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"thinner crossing wall does not fill larger source gap");
        tee.Thickness=200;tee.FloorId="elsewhere";Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"other floor cross wall cannot repair current support");
        tee.FloorId="f1";tee.SourceIds=new System.Collections.Generic.List<string>{"tee-source"};var teeOpening=new ArchitecturalItem{Id="tee-opening",SourceId="f1",Kind="门窗洞口",ParentId="tee-source",Coordinates="0,3000;500,3000",OpeningType="Door",Height=2900};p.Items.Add(teeOpening);
        Check(!ArrangementEngine.Supports(p,s,Slab(s),"X").CandidateComplete,"crossing wall opening at bearing level is not filled by wall thickness");
        teeOpening.Height=null;var pendingTee=ArrangementEngine.Supports(p,s,Slab(s),"X");Check(pendingTee.CandidateComplete&&!pendingTee.Complete&&pendingTee.PendingOpeningIds.Contains(teeOpening.Id),"unknown crossing opening retains pending dimension requirement");
        teeOpening.Height=2100;Check(ArrangementEngine.Supports(p,s,Slab(s),"X").Complete,"integral transverse wall above opening supplies junction support");
        p=Fixture();p.Items.Add(new ArchitecturalItem{Id="partition",SourceId="f1",SourceRevision=p.Items[0].SourceRevision,Kind="墙体",Coordinates="2000,0;2000,6000",Reviewed=true,Evidence="fixture"});ArchitecturalWorkflow.ConfirmArchitecture(p);s=Ready(p);
        var rooms=s.Members.Where(m=>m.Kind=="slab").ToList();
        Check(rooms.Count==2,"internal room wall divides the floor into two slabs");
        Check(rooms.All(m=>ArrangementEngine.Supports(p,s,m,"X").Complete),"room slabs retain actual wall supports");
        Check(Math.Abs(rooms.Sum(m=>Area(ArrangementEngine.Geometry(s,m)))-24000000)<1,"room subdivision preserves floor area");
        Check(ArrangementEngine.PrepareSlabs(p,s)==0,"room subdivision is idempotent");
        var constructionStamp=ArrangementEngine.Stamp(s);s.Members.First(m=>m.Kind=="wall").LapWidth+=10;
        Check(constructionStamp!=ArrangementEngine.Stamp(s),"wall construction edit invalidates model confirmation");
        p=Fixture();s=Ready(p);s.FoundationNote=null;s.DiaphragmNote=null;s.EngineeringNote=null;
        Check(!ArrangementEngine.Check(p,s,true).Any(i=>i.Blocking),"optional narrative records do not block geometry workflow");
        p=Fixture();s=Ready(p);
        foreach(var item in new[]{new ArchitecturalItem{Id="axis-v2",SourceId="f1",Kind="轴网",Coordinates="4000,6000;4000,0"},new ArchitecturalItem{Id="axis-v1",SourceId="f1",Kind="轴网",Coordinates="0,0;0,6000"},new ArchitecturalItem{Id="axis-h2",SourceId="f1",Kind="轴网",Coordinates="0,6000;4000,6000"},new ArchitecturalItem{Id="axis-h1",SourceId="f1",Kind="轴网",Coordinates="4000,0;0,0"}})p.Items.Add(item);
        var axisLabels=ArrangementEngine.AxisLabels(p,s);
        Check(axisLabels["axis-v1"]=="1"&&axisLabels["axis-v2"]=="2","vertical axes numbered left to right independent of endpoint direction");
        Check(axisLabels["axis-h1"]=="A"&&axisLabels["axis-h2"]=="B","horizontal axes lettered bottom to top independent of endpoint direction");
        s.Floors.Add(new ArrangementFloor{SourceId="f2",OffsetX=1000});
        p.Items.Add(new ArchitecturalItem{Id="axis-upper",SourceId="f2",Kind="轴网",Coordinates="3000,0;3000,6000"});
        axisLabels=ArrangementEngine.AxisLabels(p,s);
        Check(axisLabels["axis-upper"]=="2","same global axis retains number on partial upper floor with offset");
        Console.WriteLine("PASS "+count+" structural arrangement checks");
    }
}
