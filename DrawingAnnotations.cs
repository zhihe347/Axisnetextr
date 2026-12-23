using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Axisnetextr
{
    public sealed class OpeningScheduleCandidate
    {
        public string Code {get;set;}
        public double? Width {get;set;}
        public double? Height {get;set;}
        public double? Sill {get;set;}
        public string Evidence {get;set;}
        public string Issue {get;set;}
        public DrawingLabel Anchor {get;set;}
    }
    public static class DrawingAnnotations
    {
        public static List<double> Numbers(string text, bool metres)
        {
            var values=new List<double>();
            string cleaned=Regex.Replace(text??"",@"(?<![A-Za-z0-9])[A-Za-z]{1,5}\d+(?:['’]\d+)?"," ");
            foreach(Match m in Regex.Matches(cleaned,@"(?<![A-Za-z0-9.])(?<n>[+\-±]?\d+(?:\.\d+)?)\s*(?<u>mm|毫米|m|米)?(?![A-Za-z0-9.])",RegexOptions.IgnoreCase))
            {
                double value;if(!double.TryParse(m.Groups["n"].Value.Replace("±",""),NumberStyles.Float,CultureInfo.InvariantCulture,out value))continue;
                string unit=m.Groups["u"].Value.ToLowerInvariant();bool useMetres=unit=="m"||unit=="米"||(unit.Length==0&&metres);
                value*=useMetres?1000:1;if(StructuralLayoutWorkflow.Finite(value)&&!values.Contains(value))values.Add(value);
            }
            return values;
        }
        // Only explicit same-label annotations are suggestions. No floor-wide default sill is inferred.
        public static double? Suggest(IEnumerable<DrawingLabel> labels,string code,bool sill)
        {
            if(string.IsNullOrWhiteSpace(code))return null;
            string key=sill?@"(?:窗台高度|窗台高|窗台|台高)":@"(?:洞口高度|洞高|门高|窗高|(?<!台)高度|(?<![A-Za-z])H)";
            var values=new List<double>();
            foreach(var label in labels.Where(l=>l!=null&&Regex.IsMatch(l.Text??"",@"(?<![A-Za-z0-9])"+Regex.Escape(code)+@"(?![A-Za-z0-9])",RegexOptions.IgnoreCase)))
            {
                foreach(Match match in Regex.Matches(label.Text,key+@"\s*[:=：]?\s*(?<v>\d+(?:\.\d+)?\s*(?:mm|毫米|m|米)?)",RegexOptions.IgnoreCase))
                    values.AddRange(Numbers(match.Groups["v"].Value,false));
            }
            var distinct=values.Distinct().ToList();return distinct.Count==1?(double?)distinct[0]:null;
        }
        public static List<OpeningScheduleCandidate> ScheduleCandidates(DrawingSheet sheet,string code)
        {
            var result=new List<OpeningScheduleCandidate>();if(sheet==null||string.IsNullOrWhiteSpace(code))return result;
            var labels=sheet.Labels.Where(x=>x!=null&&StructuralLayoutWorkflow.Finite(x.X)&&StructuralLayoutWorkflow.Finite(x.Y)).ToList();
            Func<string,string> clean=t=>Regex.Replace(t??"",@"\s|[()（）]|mm|毫米|m|米","",RegexOptions.IgnoreCase);
            var heads=labels.Where(x=>new[]{"编号","门窗编号","门编号","窗编号"}.Contains(clean(x.Text))).ToList();
            foreach(var row in labels.Where(x=>string.Equals((x.Text??"").Trim(),code.Trim(),StringComparison.OrdinalIgnoreCase)))
            {
                var header=heads.Where(h=>h.Y>row.Y&&Math.Abs(h.X-row.X)<=Math.Max(TextHeight(h),TextHeight(row))*1.5).OrderBy(h=>h.Y-row.Y).FirstOrDefault();if(header==null)continue;
                var columns=labels.Where(h=>Math.Abs(h.Y-header.Y)<=Math.Max(TextHeight(h),TextHeight(header))*.6).OrderBy(h=>h.X).ToList();
                var candidate=new OpeningScheduleCandidate{Code=code,Anchor=row,Evidence="门窗表同编号同行候选；"+sheet.Path+"；版本 "+sheet.FileHash+"；行位置 "+row.X.ToString("0.##",CultureInfo.InvariantCulture)+","+row.Y.ToString("0.##",CultureInfo.InvariantCulture)};
                var messages=new List<string>();
                foreach(var kind in new[]{"Width","Height","Sill"})
                {
                    string[] names=kind=="Width"?new[]{"宽","宽度","洞口宽","洞口宽度"}:kind=="Height"?new[]{"高","高度","洞口高","洞口高度"}:new[]{"窗台","窗台高","窗台高度"};
                    var matches=columns.Where(col=>names.Contains(clean(col.Text))).ToList();if(matches.Count!=1){if(matches.Count>1)messages.Add("重复列标题："+kind);continue;}
                    var h=matches[0];int n=columns.IndexOf(h);double left=n==0?h.X-Math.Max(500,TextWidth(h)):(columns[n-1].X+h.X)/2,right=n==columns.Count-1?h.X+Math.Max(500,TextWidth(h)):(h.X+columns[n+1].X)/2;
                    var cells=labels.Where(t=>t!=row&&Math.Abs(t.Y-row.Y)<=Math.Max(TextHeight(t),TextHeight(row))*.6&&t.X>left&&t.X<right).ToList();
                    if(cells.Count!=1){if(cells.Count>1)messages.Add("同行数值不唯一："+h.Text);continue;}
                    if(!Regex.IsMatch(cells[0].Text??"",@"^\s*\d+(?:\.\d+)?\s*(?:mm|毫米|m|米)?\s*$",RegexOptions.IgnoreCase))continue;
                    bool metres=Regex.IsMatch(h.Text??"",@"(?:[（(]\s*m\s*[)）]|(?<!毫)米)",RegexOptions.IgnoreCase);var values=Numbers(cells[0].Text,metres);if(values.Count!=1)continue;double value=values[0];
                    if((kind=="Sill"&&value<0)||(kind!="Sill"&&value<=0)){messages.Add("表格尺寸无效："+h.Text);continue;}
                    if(kind=="Width")candidate.Width=value;else if(kind=="Height")candidate.Height=value;else candidate.Sill=value;
                }
                candidate.Issue=string.Join("；",messages);if(candidate.Height.HasValue||candidate.Sill.HasValue||messages.Count>0)result.Add(candidate);
            }
            if(result.Select(x=>x.Height+"|"+x.Sill+"|"+x.Width).Distinct().Count()>1)foreach(var item in result)item.Issue=(item.Issue??"")+"；同编号存在不同尺寸，须按楼层/版本核对";
            return result;
        }
        public static double TextHeight(DrawingLabel text)
        {return StructuralLayoutWorkflow.Finite(text.Height)&&text.Height>0?text.Height:200;}
        public static double TextWidth(DrawingLabel text)
        {return StructuralLayoutWorkflow.Finite(text.Width)&&text.Width>0?text.Width:TextHeight(text)*Math.Max(1,(text.Text??"").Length)*0.65;}
    }
}
