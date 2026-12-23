using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
namespace Axisnetextr
{
    public static class DrawingCalibration
    {
        public static string Identity(DrawingSheet s){return string.Join("|",new[]{s.UnitScale,s.RotationDegrees,s.CalibrationOriginX,s.CalibrationOriginY}.Select(x=>x.ToString("R",CultureInfo.InvariantCulture)));}
        public static double[] Point(double x,double y,double unit,double degrees,double ox,double oy)
        {
            if(!new[]{x,y,unit,degrees,ox,oy}.All(StructuralLayoutWorkflow.Finite)||unit<=0)throw new InvalidOperationException("校准参数须为有限值，单位换算系数须大于零。");
            double a=degrees*Math.PI/180,dx=x-ox,dy=y-oy;return new[]{unit*(dx*Math.Cos(a)-dy*Math.Sin(a)),unit*(dx*Math.Sin(a)+dy*Math.Cos(a))};
        }
        public static void Apply(DrawingSheet sheet,double unit,double degrees,double ox,double oy)
        {
            Point(0,0,unit,degrees,ox,oy);
            var originalLines=sheet.OriginalLines??sheet.Lines;var originalLabels=sheet.OriginalLabels??sheet.Labels;
            var lines=new List<DrawingStroke>();var labels=new List<DrawingLabel>();
            foreach(var line in originalLines){var a=Point(line.X1,line.Y1,unit,degrees,ox,oy);var b=Point(line.X2,line.Y2,unit,degrees,ox,oy);if(!a.Concat(b).All(StructuralLayoutWorkflow.Finite))throw new InvalidOperationException("校准后坐标超出有效范围。");lines.Add(new DrawingStroke{Layer=line.Layer,X1=a[0],Y1=a[1],X2=b[0],Y2=b[1]});}
            foreach(var label in originalLabels){var a=Point(label.X,label.Y,unit,degrees,ox,oy);double h=label.Height*unit,w=label.Width*unit;if(!a.Concat(new[]{h,w}).All(StructuralLayoutWorkflow.Finite))throw new InvalidOperationException("校准后文字尺寸超出有效范围。");labels.Add(new DrawingLabel{X=a[0],Y=a[1],Height=h,Width=w,Text=label.Text});}
            var originalProblems=sheet.OriginalImportProblems??sheet.ImportProblems??new List<DrawingImportProblem>();var problems=new List<DrawingImportProblem>();
            foreach(var issue in originalProblems)
            {
                var point=issue.HasLocation?Point(issue.X,issue.Y,unit,degrees,ox,oy):new double[2];double[] bounds=null;
                if(issue.Bounds!=null&&issue.Bounds.Length==4&&issue.Bounds.All(StructuralLayoutWorkflow.Finite)){var r=issue.Bounds;var corners=new[]{Point(r[0],r[1],unit,degrees,ox,oy),Point(r[0],r[3],unit,degrees,ox,oy),Point(r[2],r[1],unit,degrees,ox,oy),Point(r[2],r[3],unit,degrees,ox,oy)};bounds=new[]{corners.Min(x=>x[0]),corners.Min(x=>x[1]),corners.Max(x=>x[0]),corners.Max(x=>x[1])};}
                if(!point.All(StructuralLayoutWorkflow.Finite)||(bounds!=null&&!bounds.All(StructuralLayoutWorkflow.Finite)))throw new InvalidOperationException("校准后导入问题的位置超出范围。");
                problems.Add(new DrawingImportProblem{Message=issue.Message,Layer=issue.Layer,BlocksRecognition=issue.BlocksRecognition,HasLocation=issue.HasLocation,X=point[0],Y=point[1],Bounds=bounds});
            }
            // Commit only after the whole transformation has validated. Every recalibration
            // starts from original cache data, never from the preceding transformed result.
            sheet.OriginalImportProblems=originalProblems;sheet.ImportProblems=problems;sheet.OriginalLines=originalLines;sheet.OriginalLabels=originalLabels;sheet.Lines=lines;sheet.Labels=labels;sheet.UnitScale=unit;sheet.RotationDegrees=degrees;sheet.CalibrationOriginX=ox;sheet.CalibrationOriginY=oy;sheet.MillimetresConfirmed=true;
        }
    }
}
