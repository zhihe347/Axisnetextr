using System;
using System.Linq;
using Axisnetextr;
static class ElevationRecognitionChecks
{
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;}
    static DrawingLabel L(string text,double x=1000,double y=1000){return new DrawingLabel{Text=text,X=x,Y=y,Height=100,Width=500};}
    static System.Collections.Generic.List<ElevationCandidate> Read(DrawingSheet s,bool metres=true){return ElevationRecognition.Recognize(s,new double[]{0,0,10000,10000},new[]{"一层","二层","十一层"},metres);}
    static bool Invalid(params ElevationFloorEdit[] values){try{ElevationRecognition.Validate(values);return false;}catch(InvalidOperationException){return true;}}
    public static void Run()
    {
        var s=new DrawingSheet();s.Labels.Add(L("3600"));s.Labels.Add(L("C1518"));s.Labels.Add(L("+3.600"));Check(Read(s).Count==0,"unassociated dimensions and signed numbers excluded");
        s.Labels.Clear();s.Labels.Add(L("一层 结构底标高 ±0.000"));s.Labels.Add(L("二层 结构顶标高 +3.600",1000,4000));var r=Read(s);
        Check(r.Count==2&&r[0].Value==0&&r[1].Value==3600,"explicit floor elevations converted");Check(r[0].Floor=="一层"&&r[1].Floor=="二层","floor name association");Check(r.All(x=>x.Nature=="结构标高"),"explicit structural classification");
        s.Labels.Add(L("十一层 结构标高 33.000",1000,8000));Check(Read(s).Last().Floor=="十一层","long floor names not confused with one floor");
        s.Labels.Add(L("二层 建筑完成面标高 3.650",3000,4000));Check(Read(s).Any(x=>x.Nature=="建筑完成面"),"finished floor elevation separated");
        s.Labels.Add(L("平台标高 1.800",5000,2000));Check(Read(s).Any(x=>x.Nature=="局部或非楼层顶面"),"local platform excluded from ordinary level");
        s.Labels.Add(L("层高 3600 标高",6000,6000));Check(Read(s).All(x=>!x.Label.Text.StartsWith("层高")),"storey height not used as absolute elevation");
        s.Labels.Add(L("二层 结构顶标高 3.500",1000,4500));Check(Read(s).Any(x=>x.Reason.Contains("同层多值")),"conflicting same floor values flagged");
        s.Labels.Add(L("二层 结构顶标高 3.600",3000,4500));Check(Read(s).Any(x=>x.Reason.Contains("重复标注")),"duplicate provenance retained");
        Check(ElevationRecognition.Recognize(s,new double[]{900,3900,1100,4100},new[]{"二层"},true).Count==1,"region limits labels");
        s=new DrawingSheet();s.Labels.Add(L("结构标高 -450mm"));Check(Read(s).Single().Value==-450,"explicit millimetres override metres");s.Labels[0].Text="结构标高 3.6m";Check(Read(s,false).Single().Value==3600,"explicit metres override millimetres");
        s.Labels[0].Text="+3.600";
        s.Lines.Add(new DrawingStroke{X1=700,Y1=950,X2=1300,Y2=950});Check(Read(s).Count==0,"horizontal floor line alone insufficient");
        s.Lines.Add(new DrawingStroke{X1=700,Y1=950,X2=750,Y2=850});s.Lines.Add(new DrawingStroke{X1=750,Y1=850,X2=800,Y2=950});
        r=Read(s);Check(r.Count==1&&r[0].Reason.Contains("符号")&&r[0].Nature=="性质待核","connected elevation marker accepted without inferring nature");
        s.Lines[2].X1=900;Check(Read(s).Count==0,"disconnected slopes not marker");
        Check(Invalid(),"empty batch rejected");Check(Invalid(new ElevationFloorEdit{Id="a",Bottom=0,Top=0}),"zero height rejected");Check(Invalid(new ElevationFloorEdit{Id="a",Bottom=0,Top=double.NaN}),"nonfinite elevation rejected");Check(Invalid(new ElevationFloorEdit{Id="a",Bottom=0,Top=3000},new ElevationFloorEdit{Id="a",Bottom=3000,Top=6000}),"duplicate targets rejected");Check(!Invalid(new ElevationFloorEdit{Id="a",Bottom=-450,Top=3150}),"valid negative bottom accepted");
        Console.WriteLine("PASS "+count+" elevation recognition checks");
    }
}
