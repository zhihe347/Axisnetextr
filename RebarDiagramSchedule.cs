using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        public sealed class BarDiagramRow
        {
            public string Mark {get;internal set;}
            public string Face {get;internal set;}
            public string Direction {get;internal set;}
            public string Grade {get;internal set;}
            public double Diameter {get;internal set;}
            public double Spacing {get;internal set;}
            public double? CentreDepth {get;internal set;}
            public int Positions {get;internal set;}
            public int Segments {get;internal set;}
            public double LineLength {get;internal set;}
        }

        private static string BarMark(int index)=>index<4?"①②③④"[index].ToString():(index+1).ToString(CultureInfo.InvariantCulture);

        // A lock is a review choice, not a separate fabrication type. Count it
        // over the members on this issue, even if the representative is unlocked.
        private static void DrawLockNote(Sheet sheet,int first,List<RebarMember> members,
            ILookup<string,RebarDraft> byMember,string fingerprint)
        {
            var drafts=members.Select(m=>byMember[m.Uid].SingleOrDefault()).ToList();
            if(drafts.Any(d=>d==null||d.ModelFingerprint!=fingerprint))return;
            var labels=new List<string>();
            int index=0;
            foreach(var g in drafts[0].Groups.GroupBy(g=>g.Face).SelectMany(face=>face))
            {
                int n=drafts.Count(d=>d.Groups.Any(v=>v.Face==g.Face && v.Direction==g.Direction && v.Locked));
                if(n>0)labels.Add(BarMark(index)+" "+g.Face+" "+g.Direction+"  "+n+"/"+drafts.Count+" 件");
                index++;
            }
            if(labels.Count==0)return;
            var box=DrawingBounds(sheet.Items.Skip(first));
            double u=sheet.PlotScale;
            sheet.Text(box[0],box[1]-8*u,"人工锁定（本次）    "+string.Join("    ",labels),2.8*u);
        }

        internal static List<BarDiagramRow> BarTable(RebarProject project,RebarMember member)
        {
            var result=new List<BarDiagramRow>();
            var draft=project.Drafts.SingleOrDefault(d=>d.MemberUid==member.Uid);
            if(draft==null || draft.ModelFingerprint!=project.Model.Fingerprint || !draft.Cover.HasValue ||
                member.Kind=="slab"&&!IsRectangularSlab(member))return result;
            ValidateRebar(draft,member);
            // Use the same clipped centrelines as the reinforcement diagram.
            // One bar position can have more than one visible run around openings.
            int index=0;
            foreach(var group in draft.Groups.GroupBy(g=>g.Face).SelectMany(g=>g))
            {
                var lines=new Sheet();
                DrawBars(lines,member,group,draft.Cover.Value,0,0);
                var bars=lines.Items.Where(p=>p.Kind=="line"&&p.Role=="钢筋").ToList();
                bool vertical=group.Direction=="竖向"||group.Direction=="Y";
                string mark=BarMark(index++);
                if(bars.Count==0)continue;
                result.Add(new BarDiagramRow {
                    Mark=mark,Face=group.Face,Direction=group.Direction,Grade=draft.SteelGrade,
                    Diameter=group.Diameter.Value,Spacing=group.Spacing.Value,CentreDepth=group.CentreDepth,
                    Positions=bars.Select(p=>vertical?p.X:p.Y).Distinct().Count(), Segments=bars.Count,
                    LineLength=bars.Sum(p=>Math.Abs(p.X2-p.X)+Math.Abs(p.Y2-p.Y))
                });
            }
            return result;
        }

        private static void DrawBarTable(Sheet s,int first,DrawingPage page)
        {
            int start=s.Items.Count;
            var rows=page.Bars;
            if(rows==null||rows.Count==0)return;
            var data=new List<string[]> {new[]{"编号","面别","方向","钢级","直径 / 间距","中心距本面","排数","图示段数","图示总长"}};
            data.AddRange(rows.Select(b=>new[]{b.Mark,b.Face,b.Direction,string.IsNullOrEmpty(b.Grade)?"待补":b.Grade,
                "Φ"+N(b.Diameter)+"@"+N(b.Spacing),b.CentreDepth.HasValue?N(b.CentreDepth.Value):"待补",
                b.Positions.ToString(),b.Segments.ToString(),N(b.LineLength)}));
            double u=s.PlotScale,height=2.7*u,dy=6.4*u;
            var widths=Enumerable.Range(0,data[0].Length).Select(i=>data.Max(line=>line[i].Sum(c=>c>127?1.08:0.71))*height+6*u).ToList();
            var box=DrawingBounds(s.Items.Skip(first));
            double x=box[0]+5*u,y=box[1]-18*u;
            var previous=s.LineRole;
            s.LineRole="图框";
            s.Text(x,y+4*u,"单件配筋明细    mm",3.2*u);
            double end=x+widths.Sum();
            for(int i=0;i<=data.Count;i++)s.Line(x,y-dy*i,end,y-dy*i);
            double left=x;
            for(int i=0;i<widths.Count;i++)
            {
                s.Line(left,y,left,y-dy*data.Count);
                for(int j=0;j<data.Count;j++)s.Text(left+2.5*u,y-dy*(j+.69),data[j][i],height);
                left+=widths[i];
            }
            s.Line(end,y,end,y-dy*data.Count);
            s.LineRole=previous;
            s.Text(x,y-dy*data.Count-6*u,"长度按图示直段中心线计。锚固、弯折、搭接及洞边附加筋另计。",height);
            for(int i=start;i<s.Items.Count;i++)s.Items[i].IsBarTable=true;
        }
    }
}
