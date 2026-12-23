using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Axisnetextr
{
    public static partial class RebarNativeDrawings
    {
        public sealed class DrawingPage
        {
            public string Code { get; internal set; }
            public string Title { get; internal set; }
            public string Floor { get; internal set; }
            public string FloorId { get; internal set; }
            public string Specification { get; internal set; }
            public string State { get; internal set; }
            public int Quantity { get; internal set; }
            public int Total { get; internal set; }
            public double PlotScale { get; internal set; }
            public bool Plan { get; internal set; }
            public string[] TargetIds { get; internal set; }
            public List<Primitive> Items { get; internal set; } = new List<Primitive>();
            public List<BarDiagramRow> Bars { get; internal set; } = new List<BarDiagramRow>();
            public string ListName => Code + "   " + Title;
            public override string ToString() => ListName;
        }

        // Model coordinates are Y-up. Text positions refer to the local baseline,
        // so vertical and rotated strings can extend on either side of the anchor.
        internal static double[] InkBounds(Primitive p)
        {
            if (p.Kind=="line") return new[]{Math.Min(p.X,p.X2),Math.Min(p.Y,p.Y2),Math.Max(p.X,p.X2),Math.Max(p.Y,p.Y2)};
            if (p.Kind=="circle") return new[]{p.X-p.Size/2,p.Y-p.Size/2,p.X+p.Size/2,p.Y+p.Size/2};
            double w=(p.Text??"").Sum(c => c>127 ? 1.06 : .68)*p.Size;
            double u=Math.Cos(p.Angle), v=Math.Sin(p.Angle);
            double x=p.X+u*w/2-v*p.Size*.5, y=p.Y+v*w/2+u*p.Size*.5;
            double rx=Math.Abs(u)*w/2+Math.Abs(v)*p.Size*.8, ry=Math.Abs(v)*w/2+Math.Abs(u)*p.Size*.8;
            return new[]{x-rx,y-ry,x+rx,y+ry};
        }
        internal static double[] DrawingBounds(IEnumerable<Primitive> items)
        {
            var r = new[]{double.PositiveInfinity,double.PositiveInfinity,double.NegativeInfinity,double.NegativeInfinity};
            foreach (var item in items)
            {
                var bounds=InkBounds(item);
                r[0]=Math.Min(r[0],bounds[0]);r[1]=Math.Min(r[1],bounds[1]);
                r[2]=Math.Max(r[2],bounds[2]);r[3]=Math.Max(r[3],bounds[3]);
            }
            return double.IsInfinity(r[0]) ? new[]{0d,0d,1d,1d} : r;
        }

        public static List<DrawingPage> Preview(RebarProject project,string floorName,Dictionary<string,int> scales=null)
            => PreparePreview(project.CopyForDrawing(), floorName, scales).Pages;

        internal sealed class PreparedPreview
        {
            internal RebarProject Project;
            internal List<Sheet> Sheets;
            internal List<DrawingPage> Pages;
            internal Dictionary<string, int> Scales;
        }

        internal static PreparedPreview PreparePreview(RebarProject copy, string floorName, Dictionary<string, int> scales)
        {
            var pages = new List<DrawingPage>();
            var sheets = BuildWithScales(copy, floorName, scales);
            foreach (var sheet in sheets)
            {
                if (sheet.AtModelCoordinates)
                {
                    var floor = copy.Model.Members.Where(m => m.FloorId == sheet.FloorId).ToList();
                    var page = new DrawingPage { Code=sheet.Title, Title="结构平面", Floor=sheet.Title, FloorId=sheet.FloorId,
                        Specification="墙板 "+floor.Count(m => m.Kind=="wall")+" 块，楼板 "+floor.Count(m => m.Kind=="slab")+" 块",
                        State="编号与尺寸", Plan=true, PlotScale=sheet.PlotScale, Quantity=1, Total=1,
                        TargetIds=floor.Select(m => m.Uid).ToArray() };
                    // The host plan already has the solids. Add reference strokes only to the detached preview.
                    foreach (var member in floor)
                    {
                        var g=member.Geometry;
                        int edges=member.Kind=="wall"?1:4;
                        for (int i=0;i<edges;i++)
                        {
                            int a=i*3,b=(i+1)%4*3;
                            page.Items.Add(new Primitive { Kind="line", Role=edges==1?"墙体底图":"板边底图",
                                X=g[a],Y=g[a+1],X2=g[b],Y2=g[b+1] });
                        }
                    }
                    page.Items.AddRange(sheet.Items);
                    pages.Add(page);
                }
                else
                {
                    var items=sheet.Items.ToLookup(p => p.DrawingCode);
                    foreach(var page in sheet.Pages)
                    {
                        if(page.Items.Count==0) page.Items=items[page.Code].ToList();
                        pages.Add(page);
                    }
                }
            }
            return new PreparedPreview { Project = copy, Sheets = sheets, Pages = pages, Scales = scales };
        }

        private static string DrawingState(RebarProject project, RebarMember member)
        {
            var draft=project.Drafts.FirstOrDefault(d => d.MemberUid==member.Uid);
            if (draft==null) return "配筋待补";
            if (draft.ModelFingerprint!=project.Model.Fingerprint) return "配筋草案已过期";
            if (!draft.Cover.HasValue) return "保护层待补";
            if (draft.Groups.Count==0 || draft.Groups.Any(g=>!g.Diameter.HasValue || !g.Spacing.HasValue)) return "配筋参数待补";
            if (member.Kind=="slab" && !IsRectangularSlab(member)) return "异形板布筋待核";
            if (draft.Groups.Any(g=>!g.CentreDepth.HasValue)) return "筋层位置待补";
            return "配筋草图";
        }

        // Native output packs details on one sheet. Convert a detail at its own
        // paper scale into sheet coordinates before arranging the blocks.
        private static void AppendScaledDetail(Sheet sheet,Sheet source)
        {
            double factor=sheet.PlotScale/source.PlotScale;
            var page=source.Pages.Single();
            page.Items.AddRange(source.Items);
            sheet.Pages.Add(page);
            foreach(var v in source.Items)
                sheet.Items.Add(new Primitive { DrawingCode=v.DrawingCode, IsBarTable=v.IsBarTable, Kind=v.Kind, Role=v.Role, Text=v.Text,
                    X=v.X*factor,Y=v.Y*factor,X2=v.X2*factor,Y2=v.Y2*factor,Size=v.Size*factor,
                    Angle=v.Angle,Hidden=v.Hidden });
        }

        private static void FinishDetail(Sheet sheet,int first,DrawingPage page)
        {
            DrawBarTable(sheet,first,page);
            var block=sheet.Items.GetRange(first,sheet.Items.Count-first);
            if (block.Count==0) throw new InvalidOperationException(page.Code+" 未生成详图。");
            page.FloorId=sheet.FloorId;
            page.PlotScale=sheet.PlotScale;
            if (block.Any(p=>p.Text=="尺寸待补")) page.State="尺寸待补";
            if (block.Any(p=>p.Text=="孔径待补")) page.State="孔径待补";
            var bounds=DrawingBounds(block);
            double u=sheet.PlotScale, pad=7*u, x=bounds[0]-pad, y=bounds[1]-pad;
            double titleHeight=13*u;
            string[] cells={page.Code+"  "+page.Title, page.Specification, "本次 "+page.Quantity+" / 全楼 "+page.Total,
                "1:"+N(page.PlotScale)+"   mm", page.State};
            var widths=cells.Select(t=>Math.Max(36*u,(t??"").Sum(ch=>ch>127 ? 1.12 : .72)*3.3*u+9*u)).ToArray();
            double total=Math.Max(bounds[2]-x+pad,widths.Sum());
            widths[1]+=total-widths.Sum();
            string role=sheet.LineRole;
            sheet.LineRole="图框";
            sheet.Rect(x,y-titleHeight,total,bounds[3]-y+pad+titleHeight);
            sheet.Line(x,y,x+total,y);
            for(int i=0;i<cells.Length;i++)
            {
                if(i>0)sheet.Line(x,y,x,y-titleHeight);
                sheet.Text(x+3*u,y-8.2*u,cells[i],3.2*u);
                x+=widths[i];
            }
            sheet.LineRole=role;
            for(int i=first;i<sheet.Items.Count;i++)sheet.Items[i].DrawingCode=page.Code;
            sheet.Pages.Add(page);
        }
    }
}
