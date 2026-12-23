using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Axisnetextr
{
    public sealed class ElevationCandidate
    {
        public DrawingLabel Label { get; set; }
        public double Value { get; set; }
        public string Floor { get; set; }
        public string Nature { get; set; }
        public string Role { get; set; }
        public string Reason { get; set; }
        public string Display { get { return Value.ToString("0.###")+" mm · "+(Floor??"楼层待定")+" · "+Nature+" · "+Role+" · "+Reason; } }
    }
    public sealed class ElevationFloorEdit
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public double? Bottom { get; set; }
        public double? Top { get; set; }
        public string Evidence { get; set; }
    }
    public static class ElevationRecognition
    {
        private static double Dist(double x,double y,double a,double b){return Math.Sqrt((x-a)*(x-a)+(y-b)*(y-b));}
        // A bounded search around text: a horizontal leader must connect to two sloping
        // sides meeting at a tip. Mere numeric text or a long floor line is insufficient.
        private static bool Marker(DrawingSheet sheet,DrawingLabel label)
        {
            double h=DrawingAnnotations.TextHeight(label),w=DrawingAnnotations.TextWidth(label),tol=h*.15;
            var near=sheet.Lines.Where(l=>Math.Min(l.X1,l.X2)<label.X+w/2+3*h&&Math.Max(l.X1,l.X2)>label.X-w/2-3*h&&Math.Min(l.Y1,l.Y2)<label.Y+2*h&&Math.Max(l.Y1,l.Y2)>label.Y-3*h).ToList();
            var leaders=near.Where(l=>Math.Abs(l.Y1-l.Y2)<tol&&Math.Abs(l.X2-l.X1)>h*.6&&Math.Abs(l.X2-l.X1)<w+8*h&&Math.Abs(l.Y1-label.Y)<2*h).ToList();
            var sides=near.Where(l=>Math.Abs(l.X2-l.X1)>h*.15&&Math.Abs(l.Y2-l.Y1)>h*.2&&Dist(l.X1,l.Y1,l.X2,l.Y2)<3*h).ToList();
            for(int i=0;i<sides.Count;i++)for(int j=i+1;j<sides.Count;j++)
            {
                var a=sides[i];var b=sides[j];
                var ap=new[]{new[]{a.X1,a.Y1},new[]{a.X2,a.Y2}};var bp=new[]{new[]{b.X1,b.Y1},new[]{b.X2,b.Y2}};
                for(int u=0;u<2;u++)for(int v=0;v<2;v++)if(Dist(ap[u][0],ap[u][1],bp[v][0],bp[v][1])<tol)
                {
                    var p=ap[1-u];var q=bp[1-v];var tip=ap[u];
                    if(Math.Abs(p[1]-q[1])>tol||(p[0]-tip[0])*(q[0]-tip[0])>=0)continue;
                    if(leaders.Any(l=>Math.Abs(l.Y1-p[1])<tol&&Math.Min(l.X1,l.X2)<=Math.Max(p[0],q[0])+tol&&Math.Max(l.X1,l.X2)>=Math.Min(p[0],q[0])-tol))return true;
                }
            }
            return false;
        }
        public static List<ElevationCandidate> Recognize(DrawingSheet sheet,double[] scope,IEnumerable<string> floors,bool metres)
        {
            var result=new List<ElevationCandidate>();if(sheet==null||scope==null||scope.Length!=4)return result;
            var labels=sheet.Labels.Where(l=>l!=null&&l.X>=scope[0]&&l.Y>=scope[1]&&l.X<=scope[2]&&l.Y<=scope[3]).ToList();
            var names=floors.Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().OrderByDescending(n=>n.Length).ToList();
            foreach(var l in labels)
            {
                string text=l.Text??"";double h=DrawingAnnotations.TextHeight(l);
                bool explicitLevel=Regex.IsMatch(text,@"标高|结构面|完成面|板顶|板底");
                if(Regex.IsMatch(text,@"层高|窗台|洞高|门高|窗高|尺寸"))continue;
                string numeric=text;foreach(var name in names)numeric=numeric.Replace(name,"");
                numeric=Regex.Replace(numeric,@"(?:地下)?[一二三四五六七八九十百零〇\d]+层","");
                var values=DrawingAnnotations.Numbers(numeric,metres);if(values.Count!=1)continue;
                bool marker=Marker(sheet,l);if(!explicitLevel&&!marker)continue;
                var contexts=labels.Where(x=>Math.Abs(x.Y-l.Y)<h*1.5&&Math.Abs(x.X-l.X)<h*14).Select(x=>x.Text??"").ToList();
                var matching=names.Where(n=>contexts.Any(t=>Regex.IsMatch(t,@"(?<![一二三四五六七八九十百零〇0-9A-Za-z])"+Regex.Escape(n)+@"(?![0-9A-Za-z])"))).ToList();
                string context=string.Join(" ",contexts);
                string nature=Regex.IsMatch(text,@"建筑|完成面")?"建筑完成面":Regex.IsMatch(text,@"结构")?"结构标高":"性质待核";
                if(Regex.IsMatch(context,@"平台|休息|降板|局部|女儿墙|檐口|窗台|板底"))nature="局部或非楼层顶面";
                result.Add(new ElevationCandidate{Label=l,Value=values[0],Floor=matching.Count==1?matching[0]:null,Nature=nature,Role=text.Contains("底标高")?"底":text.Contains("顶标高")?"顶":"标高",Reason=marker?"标高符号与引线":"明确标高文字"});
            }
            foreach(var r in result)
            {
                if(r.Floor!=null&&result.Any(x=>x!=r&&x.Floor==r.Floor&&x.Nature==r.Nature&&x.Role==r.Role&&Math.Abs(x.Value-r.Value)>.01))r.Reason+="；同层多值待核";
                if(result.Any(x=>x!=r&&x.Floor==r.Floor&&x.Nature==r.Nature&&x.Role==r.Role&&Math.Abs(x.Value-r.Value)<.01))r.Reason+="；重复标注";
            }
            return result.OrderBy(x=>x.Value).ToList();
        }
        public static void Validate(IEnumerable<ElevationFloorEdit> edits)
        {
            var list=edits.ToList();if(list.Count==0)throw new InvalidOperationException("请至少选择一个楼层。");
            if(list.GroupBy(x=>x.Id).Any(g=>g.Count()>1))throw new InvalidOperationException("楼层重复。");
            foreach(var f in list)if(!f.Bottom.HasValue||!f.Top.HasValue||!StructuralLayoutWorkflow.Finite(f.Bottom.Value)||!StructuralLayoutWorkflow.Finite(f.Top.Value)||f.Top<=f.Bottom)throw new InvalidOperationException(f.Name+"：底、顶标高须有效，且顶标高高于底标高。");
        }
    }
}
