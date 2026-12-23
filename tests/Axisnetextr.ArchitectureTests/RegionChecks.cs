using System;
using System.Linq;
using Axisnetextr;
static class RegionChecks
{
    static int count;static void Check(bool ok,string msg){if(!ok)throw new Exception(msg);count++;}
    static DrawingStroke L(double a,double b,double c,double d){return new DrawingStroke{X1=a,Y1=b,X2=c,Y2=d,Layer="A-WALL"};}
    public static void Run()
    {
        var square=new[]{L(0,0,4000,0),L(4000,0,4000,3000),L(4000,3000,0,3000),L(0,3000,0,0)};
        var faces=PlanRegionRecognition.Faces(square);Check(faces.Count==1&&PlanRegionRecognition.Area(faces[0])==12000000,"closed wall loop forms one face");
        Check(PlanRegionRecognition.Pick(square,1000,1000)!=null&&PlanRegionRecognition.Pick(square,5000,1000)==null,"inside picks face and outside does not invent slab");
        Check(PlanRegionRecognition.Faces(square.Take(3)).Count==0,"open wall does not auto close");
        faces=PlanRegionRecognition.Faces(square.Concat(new[]{L(2000,-100,2000,3100)}));Check(faces.Count==2&&faces.Sum(PlanRegionRecognition.Area)==12000000,"crossing wall splits faces with preserved total area");
        Check(PlanRegionRecognition.Faces(square.Concat(square)).Count==1,"duplicate reversed edges do not duplicate room");
        Check(PlanRegionRecognition.Faces(square.Concat(new[]{L(0,1000,1000,1000)})).Count==1,"dangling partition does not create artificial room");
        var triangle=new[]{L(0,0,3000,0),L(3000,0,1000,2000),L(1000,2000,0,0)};Check(PlanRegionRecognition.Faces(triangle).Count==1,"nonorthogonal boundary preserved rather than bounding rectangle");
        var sheet=new DrawingSheet();sheet.Lines.AddRange(square.Concat(new[]{square[0],L(1,1,1.1,1.1)}));var quality=DrawingQuality.Inspect(sheet);Check(quality.Count(x=>x.Message.Contains("重复"))==1&&quality.Any(x=>x.Message.Contains("碎线")),"drawing audit exposes duplicate and short lines");Check(sheet.Lines.Count==6,"audit preserves source geometry");
        var raw=new DrawingSheet();raw.Lines.Add(L(10,20,13,20));raw.Labels.Add(new DrawingLabel{X=11,Y=20,Height=.2,Width=1,Text="D1"});
        DrawingCalibration.Apply(raw,1000,90,10,20);Check(Math.Abs(raw.Lines[0].X2)<1e-8&&Math.Abs(raw.Lines[0].Y2-3000)<1e-8,"unit and rotation transform around explicit original origin");
        Check(raw.Labels[0].Height==200&&raw.Labels[0].Width==1000&&Math.Abs(raw.Labels[0].Y-1000)<1e-8,"annotation anchor and size use same calibration");
        Check(raw.OriginalLines[0].X1==10&&raw.OriginalLabels[0].Height==.2,"original geometry and text remain recoverable");
        DrawingCalibration.Apply(raw,1000,90,10,20);Check(Math.Abs(raw.Lines[0].Y2-3000)<1e-8,"repeated calibration never multiplies prior scaling");
        var before=raw.Lines;bool reject=false;try{DrawingCalibration.Apply(raw,-1,0,0,0);}catch(InvalidOperationException){reject=true;}Check(reject&&object.ReferenceEquals(before,raw.Lines),"invalid calibration cannot partially replace geometry");
        DrawingCalibration.Apply(raw,1,0,0,0);Check(raw.Lines[0].X2==13&&raw.Labels[0].Height==.2,"identity calibration restores original coordinates");
        var source=new DrawingSource();var revision=ArchitecturalWorkflow.SourceRevision(source);source.CalibrationIdentity="1000|90|10|20";Check(revision!=ArchitecturalWorkflow.SourceRevision(source),"calibration becomes source provenance");
        var importProblem=new DrawingImportProblem{Bounds=new[]{0.0,0,200,200},X=0,Y=0,HasLocation=true,Layer="A-WALL",Message="unread block",BlocksRecognition=true};
        Check(DrawingQuality.Intersects(importProblem,new[]{150.0,150,300,300})&&!DrawingQuality.Intersects(importProblem,new[]{300.0,300,500,500}),"block diagnostic uses extent overlap rather than only its anchor");
        raw.ImportProblems.Add(importProblem);raw.OriginalImportProblems=null;DrawingCalibration.Apply(raw,10,90,0,0);Check(Math.Abs(raw.ImportProblems[0].Bounds[0]+2000)<1e-8&&Math.Abs(raw.ImportProblems[0].Bounds[3]-2000)<1e-8,"calibration transforms diagnostic extents with source geometry");
        Check(DrawingQuality.Inspect(raw).Any(x=>x.Message.Contains("unread block")),"unread blocks remain visible in drawing quality list");
        Console.WriteLine("PASS "+count+" region and drawing audit checks");
    }
}
