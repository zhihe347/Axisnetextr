using System;
using System.Linq;
using Axisnetextr;
class Program {
 static int n;
 static void Check(bool x,string label){if(!x)throw new Exception(label);n++;Console.WriteLine("PASS "+label);}
 static ArchitecturalProject Sample(){
 var p=new ArchitecturalProject();
 var s=new DrawingSource{Id="floor1",Path="fixture.dwg",FileHash="fixture",FloorName="首层",MillimetresPerUnit=1,BaseX=0,BaseY=0,MappingReviewed=true,InventoryReviewed=true,Evidence="测试图纸依据"};
 p.Sources.Add(s);
 string[] ids={"left","right","bottom","top","slab"};
 string[] xy={"0,0;0,6000","4000,0;4000,6000","0,0;4000,0","0,6000;4000,6000","0,0;4000,0;4000,6000;0,6000"};
 for(int i=0;i<5;i++)p.Items.Add(new ArchitecturalItem{Id=ids[i],SourceId=s.Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(s),Kind=i<4?"墙体":"楼板区域",Coordinates=xy[i],Reviewed=true,Evidence="已核对的测试几何"});
 return p;
 }
 static void Ready(ArchitecturalProject p){ArchitecturalWorkflow.ConfirmArchitecture(p);ArchitecturalWorkflow.Generate(p);foreach(var c in p.Choices){c.Accepted=true;c.ReviewNote="仅测试夹具";}p.EngineeringReview="仅测试确认，不是工程结果";}
 static void Main(){try{RunAll();}catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}}
 static void RunAll(){
 var p=Sample();
 Check(!ArchitecturalWorkflow.ArchitectureCurrent(p),"draft cannot generate");
 Check(ArchitecturalWorkflow.Validate(p).Count==0,"reviewed architectural fixture valid with unknown design parameters");
 Ready(p);
 Check(p.Choices.Single(x=>x.ItemId=="slab").Direction=="X","shorter geometric direction proposed");
 Check(p.Choices.Single(x=>x.ItemId=="slab").SupportIds=="left;right","opposing walls recorded");
 Check(ArchitecturalWorkflow.ValidateArrangement(p).Count==0,"reviewed geometric arrangement valid");
 ArchitecturalWorkflow.ConfirmArrangement(p);Check(p.ArrangementStamp==ArchitecturalWorkflow.Stamp(p,true),"arrangement stamped");
 p.Choices[0].Role="非承重墙";
 Check(ArchitecturalWorkflow.ValidateArrangement(p).Any(e=>e.Contains("支承墙")),"excluded support blocks approval");
 p=Sample();Ready(p);p.Items[0].Coordinates="0,0;0,5999.99";
 Check(!ArchitecturalWorkflow.ArchitectureCurrent(p),"geometry edit invalidates architectural confirmation");
 Check(ArchitecturalWorkflow.ValidateArrangement(p).Any(e=>e.Contains("失效")),"geometry edit invalidates proposal");
 p=Sample();p.Sources[0].BaseX=1;
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("来源")),"base change invalidates extracted coordinates");
 p=Sample();p.Sources[0].FileHash="new";
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("来源")),"source revision invalidates extracted objects");
 p=Sample();p.Sources[0].InventoryReviewed=false;
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("遗漏")),"missing architectural inventory blocks confirmation");
 p=Sample();p.Items[0].Coordinates="0,0;0,3000";
 Check(ArchitecturalWorkflow.Supports(p,p.Items.Last(),"X").Count==0,"partial edge does not count as full support");
 p=Sample();p.Items[1].SourceId="another-floor";
 Check(ArchitecturalWorkflow.Supports(p,p.Items.Last(),"X").Count==0,"other-floor wall cannot support this slab");
 p=Sample();p.Items.Last().Coordinates="0,0;4000,6000;4000,0;0,6000";
 Check(ArchitecturalWorkflow.Supports(p,p.Items.Last(),"X").Count==0,"self-crossing polygon cannot pass rectangle check");
 p=Sample();p.Items.Last().Coordinates="0,0;4000,0;4000,6000";
 Check(ArchitecturalWorkflow.Supports(p,p.Items.Last(),"X").Count==0,"non-rectangle gets no automatic support");
 p=Sample();ArchitecturalWorkflow.ConfirmArchitecture(p);ArchitecturalWorkflow.Generate(p);
 Check(p.Choices.All(x=>!x.Accepted),"generated proposals never auto-approved");
 p=Sample();Ready(p);p.Choices.Clear();
 Check(ArchitecturalWorkflow.ValidateArrangement(p).Any(e=>e.Contains("覆盖")),"missing choices block confirmation");
 p=Sample();p.Items[0].Coordinates="NaN,0;0,1";
 Check(ArchitecturalWorkflow.Validate(p).Count>0,"nonfinite coordinates rejected");
 p=Sample();p.Items.Add(new ArchitecturalItem{Id="opening",Kind="门窗洞口",SourceId=p.Sources[0].Id,SourceRevision=ArchitecturalWorkflow.SourceRevision(p.Sources[0]),Coordinates="0,1;0,2",Reviewed=true,Evidence="test"});
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("所属建筑墙")),"unassociated opening cannot be confirmed");
 p=Sample();Ready(p);ArchitecturalWorkflow.ConfirmArrangement(p);p.Choices[0].ReviewNote="changed";
 Check(p.ArrangementStamp!=ArchitecturalWorkflow.Stamp(p,true),"review edit invalidates arrangement stamp");
 p=Sample();p.Sources[0].Bottom=double.NaN;
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("有限数值")),"nonfinite floor elevation rejected");
 p=Sample();p.Sources[0].Bottom=3500;p.Sources[0].Top=0;
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("高于")),"reversed floor elevations rejected");
 p=Sample();p.Sources[0].DrawingRole="立面";
 Check(ArchitecturalWorkflow.Validate(p).Any(e=>e.Contains("平面来源")),"elevation drawing cannot be used as a plan");
 p=Sample();Ready(p);p.Sources[0].Scope=new[]{0.0,0,4000,6000};
 Check(!ArchitecturalWorkflow.ArchitectureCurrent(p),"scope edit invalidates confirmed extraction");
 p=Sample();Ready(p);p.WizardDraft=new DrawingSource{FloorName="unfinished"};
 Check(ArchitecturalWorkflow.ArchitectureCurrent(p),"uncommitted floor draft preserves existing reviewed input");
 Check(!ArchitecturalWorkflow.ValidScope(new[]{0.0,0,double.NaN,1}),"nonfinite scope rejected");
 Check(!ArchitecturalWorkflow.ValidScope(new[]{5.0,0,1,10}),"reversed scope rejected");

 var lines=new System.Collections.Generic.List<DrawingStroke>();
 for(int i=0;i<50;i++)lines.Add(new DrawingStroke{X1=-100,Y1=1+i*.01,X2=100,Y2=1+i*.01});
 lines.Add(new DrawingStroke{X1=-100,Y1=0,X2=100,Y2=0});
 lines.Add(new DrawingStroke{X1=0,Y1=-100,X2=0,Y2=100});
 var snap=DrawingPrecision.Snap(lines,.1,.1,2,true,true);
 Check(snap!=null&&snap.Kind=="交点"&&snap.X==0&&snap.Y==0,"intersection after more than forty nearby lines");
 Check(DrawingPrecision.Snap(lines,.1,.1,2,false,false)==null,"disabled capture returns no point");
 var edge=new DrawingStroke{X1=129813.232559,Y1=203123.205381,X2=130813.232559,Y2=203123.205381};
 snap=DrawingPrecision.Snap(new[]{edge},edge.X1+.1,edge.Y1+.1,1,true,true);
 Check(snap!=null&&snap.X==edge.X1&&snap.Y==edge.Y1&&snap.Kind=="端点","endpoint preserves original double coordinates");
 Check(DrawingPrecision.Snap(new[]{new DrawingStroke{X1=0,Y1=0,X2=1,Y2=0},new DrawingStroke{X1=2,Y1=-1,X2=2,Y2=1}},2,0,3,true,false)==null,"line extensions are not actual intersections");
 Check(DrawingPrecision.Walls(new[]{edge}).Count==0,"unpaired long line is not a wall");
 var pair=new[]{new DrawingStroke{X1=0,Y1=0,X2=1000,Y2=0},new DrawingStroke{X1=100,Y1=200,X2=900,Y2=200}};
 var traces=DrawingPrecision.Walls(pair);
 Check(traces.Count==1&&traces[0].Line.X1==100&&traces[0].Line.X2==900&&traces[0].Thickness==200,"wall centerline uses actual overlap without endpoint expansion");
 traces=DrawingPrecision.Walls(new[]{new DrawingStroke{X1=0,Y1=0,X2=50,Y2=0},new DrawingStroke{X1=0,Y1=100,X2=50,Y2=100}});
 Check(traces.Count==1&&traces[0].NeedsReview,"real fifty millimetre short trace retained for review");
 var gap=new[]{new DrawingStroke{X1=0,Y1=0,X2=1000,Y2=0},new DrawingStroke{X1=0,Y1=200,X2=1000,Y2=200},new DrawingStroke{X1=1100,Y1=0,X2=2000,Y2=0},new DrawingStroke{X1=1100,Y1=200,X2=2000,Y2=200}};
 traces=DrawingPrecision.Walls(gap);
 Check(traces.Count==2&&traces[0].Line.X2==1000&&traces[1].Line.X1==1100,"one hundred millimetre gap is not merged");
 Check(DrawingPrecision.WallLayer("drawing$0$A-Wall")&&!DrawingPrecision.WallLayer("A-Wall-Patt")&&!DrawingPrecision.WallLayer("FF-FURN"),"wall source excludes hatching and furniture");
 Check(DrawingPrecision.AxisLayer("A-Grid")&&!DrawingPrecision.AxisLayer("A-Anno-Dims"),"axis source excludes dimensions");
 p=Sample();p.Items[0].Kind="待核墙线";
 Check(ArchitecturalWorkflow.Validate(p).Count>0,"unresolved wall trace blocks confirmation");
 Console.WriteLine("PASS "+n+" architecture workflow checks");
 ArrangementChecks.Run();
 TopologyChecks.Run();
 FloorSyncChecks.Run();
 CornerPanelChecks.Run();
 WorkflowEditingChecks.Run();
 DrawingInteractionChecks.Run();
 ElevationRecognitionChecks.Run();
 EngineeringChecks.Run();
 RegionChecks.Run();
 }
}
