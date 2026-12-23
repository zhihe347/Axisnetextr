using System;
using System.Linq;
using Axisnetextr;
static class EngineeringChecks
{
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;}
    static ArchitecturalProject Sample()
    {
        var p=new ArchitecturalProject();var f=new DrawingSource{Id="f",FloorName="1F",BaseX=0,BaseY=0,Bottom=0,Top=3000,MillimetresPerUnit=1,Path="test",FileHash="a",MappingReviewed=true,InventoryReviewed=true,Evidence="test"};p.Sources.Add(f);
        foreach(var x in new[]{new[]{"w1","墙体","0,0;0,4000"},new[]{"w2","墙体","3000,0;3000,4000"},new[]{"s","楼板区域","0,0;3000,0;3000,4000;0,4000"}})p.Items.Add(new ArchitecturalItem{Id=x[0],Kind=x[1],Coordinates=x[2],SourceId="f",SourceRevision=ArchitecturalWorkflow.SourceRevision(f),Label=x[0],Reviewed=true,Evidence="test"});
        p.Items.Add(new ArchitecturalItem{Id="door",Kind="门窗洞口",OpeningType="Door",Coordinates="0,1000;0,2000",ParentId="w1",Height=2100,Sill=0,SourceId="f",SourceRevision=ArchitecturalWorkflow.SourceRevision(f),Label="door",Reviewed=true,Evidence="test"});
        ArchitecturalWorkflow.ConfirmArchitecture(p);return p;
    }
    static ArrangementScheme Scheme(ArchitecturalProject p){var s=ArrangementEngine.Create(p,"test");foreach(var m in s.Members){m.Thickness=m.Kind=="wall"?200:150;m.Material="C30";m.SeismicGrade=3;m.Reviewed=true;m.Note="test";}return s;}
    public static void Run()
    {
        var p=Sample();var s=Scheme(p);var slab=s.Members.Single(x=>x.Kind=="slab");var wall=s.Members.First(x=>x.Kind=="wall");var r=ArrangementEngine.Supports(p,s,slab,"X");
        Check(r.Edges.Count==2&&r.Edges.All(x=>x.CoveredLength==4000),"each bearing edge exposes union coverage");
        Check(r.Edges.All(x=>x.WidthKnown&&Math.Abs(x.MinimumContactWidth.Value-100)<.001),"slab to wall centre gives half wall physical contact");
        slab.RequiredBearing=120;Check(ArrangementEngine.BearingIssues(p,s,slab).Count==2,"insufficient bearing detected independently of line coverage");
        slab.RequiredBearing=80;Check(ArrangementEngine.BearingIssues(p,s,slab).Count==0,"adequate bearing geometry passes");
        slab.Coordinates="100,0;2900,0;2900,4000;100,4000";r=ArrangementEngine.Supports(p,s,slab,"X");Check(r.CandidateComplete&&r.Edges.All(x=>x.MinimumContactWidth==0),"touching wall face distinguished from physical overlap");Check(ArrangementEngine.BearingIssues(p,s,slab).Count==2,"touching alone fails requested bearing");
        slab.Coordinates="0,0;3000,0;3000,4000;0,4000";slab.BoundaryRole="PhysicalComponent";slab.BearingReviewed=true;Check(ArrangementEngine.BearingIssues(p,s,slab).Count==1,"construction review cannot omit connection and installation basis");
        slab.ConnectionType="Simple";slab.InstallationSupport="TemporaryRequired";slab.ConnectionBasis="approved detail";Check(ArrangementEngine.BearingIssues(p,s,slab).Count==0,"complete structured construction inputs accepted");Check(ArrangementEngine.BearingStatus(p,s,slab).Contains("验算未执行"),"construction review never claims analysis passed");
        ArrangementEngine.SetWallRole(p,s,wall,"NonBearing");Check(!wall.Included&&!slab.Reviewed&&!slab.BearingReviewed&&!ArrangementEngine.Supports(p,s,slab,"X").CandidateComplete,"nonbearing role removes support and invalidates dependent slab");
        wall.Included=true;Check(!ArrangementEngine.Supports(p,s,slab,"X").CandidateComplete,"included nonbearing wall still cannot support slab");
        s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");slab.Direction="Y";slab.DirectionLocked=true;ArrangementEngine.ProposeDirections(p,s,false);Check(slab.Direction=="Y","locked direction not silently replaced");
        s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");var before=ArrangementEngine.Stamp(s);slab.RequiredBearing=80;Check(before!=ArrangementEngine.Stamp(s),"bearing parameters participate in confirmation fingerprint");
        p.Items.Last().Height=2200;ArchitecturalWorkflow.ConfirmArchitecture(p);var changes=ArrangementEngine.InputChanges(p,s);Check(changes.Count==1&&changes[0].CanRefresh&&changes[0].AffectedIds.Contains(slab.Id),"opening dimension diff finds parent wall and nearby slab");var geometry=slab.Coordinates;var unrelated=s.Members.Single(x=>x.SourceIds.Contains("w2"));ArrangementEngine.RefreshInputParameters(p,s);Check(!slab.Reviewed&&unrelated.Reviewed&&slab.Coordinates==geometry,"refresh preserves geometry and unrelated review");Check(s.InputStamp==ArchitecturalWorkflow.Stamp(p)&&ArrangementEngine.InputChanges(p,s).Count==0,"refresh establishes new baseline");
        p.Items[0].Coordinates="0,0;0,3500";ArchitecturalWorkflow.ConfirmArchitecture(p);before=s.InputStamp;bool blocked=false;try{ArrangementEngine.RefreshInputParameters(p,s);}catch(InvalidOperationException){blocked=true;}Check(blocked&&s.InputStamp==before,"geometry conflict does not partially update snapshot");
        p=Sample();s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");slab.RequiredBearing=80;slab.ConnectionBasis="detail";slab.ConnectionType="Simple";slab.InstallationSupport="TemporaryRequired";slab.BearingReviewed=true;var child=ArrangementEngine.SplitSlab(s,slab,2000,false);Check(child.RequiredBearing==80&&child.ConnectionType=="Simple"&&!child.BearingReviewed&&!slab.BearingReviewed,"split preserves requirements but requires renewed review");
        p=Sample();s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");
        slab.LevelOffset=-900;Check(!ArrangementEngine.Supports(p,s,slab,"X").Complete,"lowered slab sees opening at its actual bearing elevation");
        Check(ArrangementEngine.SlabTop(s,slab)==2100,"slab creation elevation includes local offset");
        slab.LevelOffset=500;Check(!ArrangementEngine.Supports(p,s,slab,"X").CandidateComplete,"wall cannot support slab above wall top");
        slab.LevelOffset=-3000;Check(ArrangementEngine.SlabDesignIssues(s,slab).Count>0,"slab below floor base rejected");
        slab.LevelOffset=double.NaN;Check(ArrangementEngine.SlabDesignIssues(s,slab).Count>0,"nonfinite slab level rejected");
        slab.LevelOffset=0;slab.SuperimposedDeadLoad=-1;Check(ArrangementEngine.SlabDesignIssues(s,slab).Count>0,"negative load rejected");
        slab.SuperimposedDeadLoad=null;slab.LoadsReviewed=true;Check(ArrangementEngine.SlabDesignIssues(s,slab).Count>0,"unknown loads cannot be marked reviewed");
        slab.SuperimposedDeadLoad=1;slab.LiveLoad=2;slab.UseCategory="test use";slab.LoadBasis="test values only";Check(ArrangementEngine.SlabDesignIssues(s,slab).Count==0,"explicit documented loads accepted as input records");
        slab.RequiredBearing=80;slab.ConnectionType="Simple";slab.InstallationSupport="TemporaryRequired";slab.ConnectionBasis="test";slab.BearingReviewed=true;Check(ArrangementEngine.BearingIssues(p,s,slab).Any(x=>x.Message.Contains("参考边界")),"reference footprint cannot be declared a reviewed physical bearing");
        slab.LevelOffset=-100;child=ArrangementEngine.SplitSlab(s,slab,2000,false);Check(child.LevelOffset==-100&&child.LiveLoad==2&&child.BoundaryRole=="LayoutRegion","subregions preserve level and loads without inventing actual component edges");
        p=Sample();s=Scheme(p);s.StructuralSystem="Other";Check(ArrangementEngine.Check(p,s).Any(x=>x.Blocking&&x.Message.Contains("仅支持墙板")),"unsupported structure system cannot reuse wall-panel assumptions");s.StructuralSystem="WallPanel";
        var stages=ArrangementEngine.Stages(p,s);Check(stages.Any(x=>x.Stage=="结构与连接验算"&&x.Status=="未接收计算结果"),"stage report never equates geometric readiness with analysis completion");
        var paths=ArrangementEngine.VerticalPaths(p,s);Check(paths.Count==3&&paths.Any(x=>x.Status=="基础边界待核定"),"load path ends at explicit unresolved foundation");
        var upper=new ArrangementFloor{SourceId="upper",Name="2F",Bottom=3000,Top=6000};s.Floors.Add(upper);var uw=new ArrangementMember{FloorId="upper",Kind="wall",Coordinates="0,0;0,4000",Name="upper wall",Thickness=200};s.Members.Add(uw);
        paths=ArrangementEngine.VerticalPaths(p,s);Check(paths.Single(x=>x.MemberId==uw.Id).Status=="上下层投影匹配","aligned lower wall appears in vertical route");s.Members.First(x=>x.SourceIds.Contains("w1")).StructuralRole="NonBearing";
        Check(ArrangementEngine.VerticalPaths(p,s).Single(x=>x.MemberId==uw.Id).Status=="需核对转换或错位","nonbearing lower wall cannot close vertical route");
        p=Sample();s=Scheme(p);var sourceWall=p.Items.Single(x=>x.Id=="w2");var memberWall=s.Members.Single(x=>x.SourceIds.Contains("w2"));var memberId=memberWall.Id;sourceWall.Coordinates="3000,0;3000,3500";ArchitecturalWorkflow.ConfirmArchitecture(p);ArrangementEngine.RefreshInputGeometry(p,s);
        Check(memberWall.Id==memberId&&memberWall.Coordinates==sourceWall.Coordinates&&memberWall.Thickness==200&&!memberWall.Reviewed,"unmodified source geometry refresh preserves member identity and design values");
        Check(s.InputStamp==ArchitecturalWorkflow.Stamp(p)&&!s.Members.Single(x=>x.Kind=="slab").Reviewed,"geometry refresh renews source stamp and invalidates affected slab");
        p=Sample();s=Scheme(p);memberWall=s.Members.Single(x=>x.SourceIds.Contains("w2"));memberWall.Coordinates="3000,0;3000,3000";p.Items.Single(x=>x.Id=="w2").Coordinates="3000,0;3000,3500";ArchitecturalWorkflow.ConfirmArchitecture(p);before=ArrangementEngine.Stamp(s);blocked=false;try{ArrangementEngine.RefreshInputGeometry(p,s);}catch(InvalidOperationException){blocked=true;}Check(blocked&&before==ArrangementEngine.Stamp(s),"manual geometry conflict aborts entire associative update");
        p=Sample();s=Scheme(p);p.Items.RemoveAll(x=>x.Id=="w2");ArchitecturalWorkflow.ConfirmArchitecture(p);ArrangementEngine.RefreshInputGeometry(p,s);Check(!s.Members.Any(x=>x.SourceIds.Contains("w2")),"deleted untouched source removes only associated member");
        var added=new ArchitecturalItem{Id="newwall",SourceId="f",SourceRevision=ArchitecturalWorkflow.SourceRevision(p.Sources[0]),Kind="墙体",Coordinates="0,4000;3000,4000",Label="added",Reviewed=true,Evidence="test"};p.Items.Add(added);ArchitecturalWorkflow.ConfirmArchitecture(p);ArrangementEngine.RefreshInputGeometry(p,s);var newMember=s.Members.Single(x=>x.SourceIds.Contains("newwall"));Check(!newMember.Reviewed&&!newMember.Thickness.HasValue,"new source member remains unreviewed with no invented design thickness");
        p=Sample();s=Scheme(p);var aperture=p.Items.Single(x=>x.Id=="door");before=ArchitecturalWorkflow.Stamp(p);aperture.OpeningBaseOffset=800;
        Check(ArchitecturalTopology.OpeningSill(aperture)==800&&ArchitecturalWorkflow.Stamp(p)!=before,"explicit raised door base propagates to sill and source stamp");slab=s.Members.Single(x=>x.Kind=="slab");Check(!ArrangementEngine.Supports(p,s,slab,"X").Complete,"raised opening top participates in slab bearing elevation check");
        aperture.OpeningBaseOffset=-1;Check(ArchitecturalWorkflow.Validate(p).Any(x=>x.Contains("尺寸无效")),"negative door base outside current wall extent is rejected");aperture.OpeningBaseOffset=double.NaN;Check(ArchitecturalWorkflow.Validate(p).Any(x=>x.Contains("有限")),"nonfinite door base rejected");
        p=Sample();s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");var edgeReview=ArrangementEngine.InspectEdges(p,s,slab);Check(edgeReview.Count==4&&edgeReview.Count(x=>x.RequiredForDirection)==2,"four-edge review distinguishes required span supports from other contacts");
        slab.BearingReviewed=true;slab.LoadsReviewed=true;wall=s.Members.First(x=>x.Kind=="wall");
        ArrangementEngine.ApplyParameters(s,new[]{wall},240,null,null,null,true);
        Check(!slab.BearingReviewed&&!slab.Reviewed&&slab.LoadsReviewed,"batch wall thickness invalidates dependent bearing but preserves unchanged load inputs");
        slab.LoadsReviewed=true;ArrangementEngine.ApplyParameters(s,new[]{slab},null,180,null,null,true);
        Check(!slab.LoadsReviewed,"batch slab thickness requires renewed load review");
        p=Sample();p.Items.Add(new ArchitecturalItem{Id="room",SourceId="f",SourceRevision=ArchitecturalWorkflow.SourceRevision(p.Sources[0]),Kind="空间",Coordinates="0,0;3000,0;3000,4000;0,4000",Label="办公室",Evidence="test",Reviewed=true});
        ArchitecturalWorkflow.ConfirmArchitecture(p);s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");slab.LoadsReviewed=true;slab.LiveLoad=2;
        p.Items.Single(x=>x.Id=="room").Label="储藏室";ArchitecturalWorkflow.ConfirmArchitecture(p);
        Check(ArrangementEngine.InputChanges(p,s).Single().Type=="用途或说明变化","room name change is a load-relevant change rather than harmless metadata");
        ArrangementEngine.RefreshInputParameters(p,s);
        Check(!slab.LoadsReviewed&&slab.LiveLoad==2,"changed room use requires review without guessing replacement loads");
        p=Sample();s=Scheme(p);slab=s.Members.Single(x=>x.Kind=="slab");slab.Direction=null;
        Check(ArrangementEngine.RefreshAutomaticDirections(p,s)==1&&slab.Direction=="X","automatic span chooses supported direction without manual input");
        slab.Reviewed=true;slab.BearingReviewed=true;
        Check(ArrangementEngine.RefreshAutomaticDirections(p,s)==0&&slab.Reviewed&&slab.BearingReviewed,"unchanged automatic recommendation preserves review");
        slab.Direction="Y";slab.DirectionLocked=true;
        Check(ArrangementEngine.RefreshAutomaticDirections(p,s)==0&&slab.Direction=="Y","automatic refresh preserves explicit manual choice");
        slab.DirectionLocked=false;s.Members.Where(m=>m.Kind=="wall").ToList().ForEach(m=>m.Included=false);
        Check(ArrangementEngine.RefreshAutomaticDirections(p,s)==1&&slab.Direction==null,"missing supports clear stale automatic direction instead of guessing");
        CantileverChecks();
        Console.WriteLine("PASS "+count+" engineering workflow checks");
    }

    static void CantileverChecks()
    {
        var p=Sample();
        var s=Scheme(p);
        var slab=s.Members.Single(m=>m.Kind=="slab");
        s.Members.Single(m=>m.SourceIds.Contains("w2")).Included=false;
        Check(!ArrangementEngine.Supports(p,s,slab,"X").CandidateComplete,"ordinary slab still requires both opposite edges");
        var ordinaryStamp=ArrangementEngine.Stamp(s);
        slab.CantileverRootEdge="XMin";
        slab.RequiredBearing=80;
        Check(ordinaryStamp!=ArrangementEngine.Stamp(s),"cantilever root participates in scheme confirmation");
        ArrangementEngine.RefreshAutomaticDirections(p,s);
        var support=ArrangementEngine.Supports(p,s,slab,slab.Direction);
        Check(support.Complete&&support.MissingEdges.Count==0&&support.WallIds.Count==1,"cantilever uses only the declared supported root");
        Check(!ArrangementEngine.Check(p,s).Any(issue=>issue.MemberId==slab.Id&&issue.Blocking),"continuous root and free edge pass the layout gate");
        var edges=ArrangementEngine.InspectEdges(p,s,slab);
        Check(edges.Count(e=>e.RequiredForDirection)==1&&edges.Single(e=>e.RequiredForDirection).IsCantileverRoot&&edges.Count(e=>e.IsCantileverFreeEdge)==1,"four-edge report distinguishes the root from the free edge");
        Check(!ArrangementEngine.Supports(p,s,slab,"Y").CandidateComplete,"a different axis cannot substitute for the declared root");
        slab.BoundaryRole="PhysicalComponent";
        slab.BearingReviewed=true;
        slab.ConnectionType="Simple";
        slab.InstallationSupport="TemporaryRequired";
        slab.ConnectionBasis="fixture";
        Check(ArrangementEngine.BearingIssues(p,s,slab).Count==1,"a simple connection cannot be reviewed as a cantilever root");
        slab.ConnectionType="Continuous";
        Check(ArrangementEngine.BearingIssues(p,s,slab).Count==0,"only the root enters cantilever bearing width checks");
        slab.RequiredBearing=120;
        Check(ArrangementEngine.BearingIssues(p,s,slab).Count==1,"insufficient bearing at the root still blocks layout");
        slab.RequiredBearing=80;
        var opening=p.Items.Single(m=>m.Id=="door");
        opening.Height=null;
        support=ArrangementEngine.Supports(p,s,slab,"X");
        Check(support.CandidateComplete&&!support.Complete&&support.PendingOpeningIds.Contains(opening.Id),"unknown aperture at root remains pending");
        opening.Height=2900;
        support=ArrangementEngine.Supports(p,s,slab,"X");
        Check(!support.CandidateComplete&&support.MissingEdges.Count==1&&support.MissingEdges[0][0]==0,"real gap at the root is highlighted");
        opening.Height=2100;
        slab.CantileverRootEdge="XMax";
        Check(ArrangementEngine.Check(p,s).Any(issue=>issue.MemberId==slab.Id&&issue.Blocking&&issue.Message.Contains("悬挑根边")),"an unsupported selected root still blocks layout");
        slab.CantileverRootEdge="XMin";
        var freeRegion=ArrangementEngine.SplitSlab(s,slab,1500,true);
        Check(slab.CantileverRootEdge=="XMin"&&freeRegion.CantileverRootEdge==null,"a subdivision does not inherit a root across a new partition line");
    }
}
