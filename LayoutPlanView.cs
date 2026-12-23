using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Axisnetextr
{
    // Both views use the extents of the original floor, even for excluded walls.
    internal sealed class LayoutPlanView : FrameworkElement
    {
        internal LayoutAssessment Study;
        internal ArrangementScheme Layout;
        internal LayoutChange Focused;
        internal LayoutTrialPlan Trial;
        internal bool Revised;
        internal bool DetailView;
        internal bool Local;
        internal string FloorId;
        private static Brush Ink(string hex)
        {
            var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }
        private static readonly Brush Line = Ink("#465D70"), Pale = Ink("#E2EAF1"), Neutral = Ink("#EAF0F4"),
            Before = Ink("#A64616"), After = Ink("#006C70"), OldArea = Ink("#FAE6D6"), NewArea = Ink("#D3EEED");
        internal LayoutPlanView()
        {
            ClipToBounds = true;
            SnapsToDevicePixels = true;
        }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White,null,new Rect(RenderSize));
            if (Study == null || Layout == null || ActualWidth < 50 || ActualHeight < 50) return;
            string floor = FloorId ?? Focused?.FloorId ?? Layout.Floors.FirstOrDefault()?.SourceId;
            var members = Layout.Members.Where(m => m.FloorId == floor && (m.Included || m.Id == Focused?.SecondId)).ToList();
            bool Highlight(string id) => Focused != null && (Focused.MemberId == id || Focused.SecondId == id || Focused.Children.Contains(id));
            var original = Study.Baseline.Members.Where(m => m.FloorId == floor).ToList();
            bool detail = Focused?.CanApply == false && DetailView;
            var extents = ((detail || Local) && original.Any(m => Highlight(m.Id)) ? original.Where(m => Highlight(m.Id)) : original)
                .Select(m => ArrangementEngine.Geometry(Study.Baseline, m)).ToArray();
            if (extents.Length == 0) return;
            var xs = extents.SelectMany(g => g.Where((v,i) => i%2==0)).ToArray();
            var ys = extents.SelectMany(g => g.Where((v,i) => i%2!=0)).ToArray();
            if (xs.Length == 0 || ys.Length == 0) return;
            double scale = Math.Min((ActualWidth-42)/Math.Max(1000,xs.Max()-xs.Min()), (ActualHeight-48)/Math.Max(1000,ys.Max()-ys.Min()));
            double cx = (xs.Min()+xs.Max())/2, cy = (ys.Min()+ys.Max())/2;
            double? markX=null,markY=null;
            if (Focused?.Point?.Length==2 && Focused.FloorId==floor)
            {
                markX=Focused.Point[0];markY=Focused.Point[1];
                if (detail) { cx=markX.Value;cy=markY.Value;scale=Math.Max(scale,Math.Min(ActualHeight,ActualWidth)/3000); }
            }
            else if (Focused?.Station != null)
            {
                var wall = original.FirstOrDefault(w => w.Id == Focused.MemberId && w.Kind=="wall");
                if (wall != null)
                {
                    var line = Study.Live ? ArrangementEngine.Geometry(Study.Baseline,wall) : ArrangementEngine.PanelGeometry(Study.Baseline,wall);
                    double dx=line[2]-line[0],dy=line[3]-line[1],len=Math.Sqrt(dx*dx+dy*dy);
                    if (len>0 && Focused.Station >= 0 && Focused.Station<=len)
                    {
                        markX=line[0]+dx*Focused.Station.Value/len;
                        markY=line[1]+dy*Focused.Station.Value/len;
                        if (detail) { cx=markX.Value; cy=markY.Value; scale=Math.Max(scale,Math.Min(ActualHeight,ActualWidth)/3000); }
                    }
                }
            }
            Point P(double x,double y) => new Point(ActualWidth/2+(x-cx)*scale,ActualHeight/2-(y-cy)*scale);
            var accent = Revised ? After : Before;
            var arrows=new System.Collections.Generic.List<Action>();
            foreach (var m in members.Where(m => m.Kind == "slab" && m.Included))
            {
                var g = ArrangementEngine.Geometry(Layout,m);
                if (!ArrangementEngine.Rectangle(g)) continue;
                var x = g.Where((v,i) => i%2==0).ToList();
                var y = g.Where((v,i) => i%2==1).ToList();
                Rect r = new Rect(P(x.Min(),y.Min()),P(x.Max(),y.Max()));
                bool mark = Highlight(m.Id);
                dc.DrawRectangle(mark ? (Revised ? NewArea : OldArea) : Neutral,new Pen(mark ? accent : Pale,mark ? 1.8 : 1),r);
                if (m.Direction != "X" && m.Direction != "Y") continue;
                var center = new Point(r.Left+r.Width/2,r.Top+r.Height/2);
                if(Trial?.Available==true)
                {
                    bool horizontal=m.Direction=="X";
                    double lo=horizontal?r.Top:r.Left,hi=horizontal?r.Bottom:r.Right;
                    var splits=Trial.ForMember(Study,m.Id).SelectMany(v=>v.Lines)
                        .Select(a=>P(a[0],a[1])).Select(pt=>horizontal?pt.Y:pt.X)
                        .Where(v=>v>lo&&v<hi).OrderBy(v=>v).ToList();
                    splits.Add(hi);
                    double max=0,at=(lo+hi)/2;
                    foreach(double end in splits)
                    {
                        if(end-lo>max) { max=end-lo;at=(lo+end)/2; }
                        lo=end;
                    }
                    if(max<9)continue;
                    if(horizontal)center.Y=at;else center.X=at;
                }
                var unit = m.Direction == "X" ? new Vector(1,0) : new Vector(0,-1);
                var cross = new Vector(-unit.Y,unit.X);
                double half = Math.Min(42,(m.Direction == "X" ? r.Width : r.Height)*0.31);
                if (half < 8 || Math.Min(r.Width,r.Height)<14) continue;
                var pen = new Pen(mark ? accent : Line,mark ? 2.4 : 1.1);
                arrows.Add(()=>{
                    void Stroke(Point start,Point end)
                    {
                        if(mark)dc.DrawLine(new Pen(Brushes.White,pen.Thickness+1.8),start,end);
                        dc.DrawLine(pen,start,end);
                    }
                    Stroke(center-unit*half,center+unit*half);
                    foreach (int sign in new[]{-1,1})
                    {
                        Point end = center + unit*half*sign;
                        Stroke(end,end-unit*sign*5+cross*3.5);
                        Stroke(end,end-unit*sign*5-cross*3.5);
                    }
                });
                if (!Revised && mark)
                {
                    var missing = ArrangementEngine.Supports(Study.Project,Layout,m,m.Direction).MissingEdges;
                    foreach (var edge in missing) dc.DrawLine(new Pen(Before,4) { DashStyle = DashStyles.Dash },
                        P(edge[0],edge[1]),P(edge[2],edge[3]));
                }
            }
            foreach (var m in members.Where(m => m.Kind=="wall").OrderBy(m => Highlight(m.Id)))
            {
                var g = ArrangementEngine.Geometry(Layout,m);
                if (g.Length != 4) continue;
                double thickness = Math.Max(Highlight(m.Id) ? 5 : 2.5,Math.Min(14,scale*(m.Thickness??100)));
                var pen = new Pen(Highlight(m.Id) ? accent : Line,thickness);
                if (!m.Included) pen.DashStyle = DashStyles.Dash;
                dc.DrawLine(pen,P(g[0],g[1]),P(g[2],g[3]));
                var storey = Layout.Floors.Single(v => v.SourceId == m.FloorId);
                foreach (var opening in ArrangementEngine.Openings(Study.Project,m))
                {
                    var o = ArchitecturalWorkflow.Points(opening.Coordinates);
                    if (o.Length != 4) continue;
                    var first = P(o[0]+storey.OffsetX,o[1]+storey.OffsetY);
                    var last = P(o[2]+storey.OffsetX,o[3]+storey.OffsetY);
                    dc.DrawLine(new Pen(Brushes.White,thickness+1),first,last);
                    dc.DrawLine(new Pen(Line,0.9),first,last);
                }
            }
            foreach(var draw in arrows)draw();
            if (Trial?.HasSeams==true)
            {
                foreach(var member in members.Where(m=>m.Included))
                {
                    bool focus=Highlight(member.Id);
                    var pen=new Pen(focus ? accent : Line,focus ? 1.8 : 0.8) { DashStyle=DashStyles.Dash };
                    foreach(var group in Trial.ForMember(Study,member.Id))
                    foreach(var seam in group.Lines)
                    {
                        Point a=P(seam[0],seam[1]),b=P(seam[2],seam[3]);
                        if(group.Wall)
                        {
                            if(!focus)continue;
                            var g=ArrangementEngine.Geometry(Layout,member);
                            if(g.Length!=4)continue;
                            var delta=P(g[2],g[3])-P(g[0],g[1]);
                            if(delta.Length<1)continue;
                            delta.Normalize();
                            var tick=new Vector(-delta.Y,delta.X)*10;
                            dc.DrawLine(new Pen(Brushes.White,4),a-tick,a+tick);
                            dc.DrawLine(new Pen(accent,1.8),a-tick,a+tick);
                        }
                        else dc.DrawLine(pen,a,b);
                    }
                }
            }
            if (markX.HasValue)
            {
                var target=P(markX.Value,markY.Value);
                dc.DrawEllipse(null,new Pen(Brushes.White,5),target,10,10);
                dc.DrawEllipse(null,new Pen(Before,2.5),target,10,10);
            }
            if (Focused?.MemberId != null)
            {
                var m = members.FirstOrDefault(x => x.Id == Focused.MemberId);
                if (m == null) return;
                var g = ArrangementEngine.Geometry(Layout,m);
                if (g.Length < 4) return;
                string label = m.Kind == "slab" ? ((m.Direction == "X" || m.Direction == "Y") ? m.Direction + " 向" : "未定") :
                    PartitionDiagnostics.Mm(Math.Sqrt(Math.Pow(g[2]-g[0],2)+Math.Pow(g[3]-g[1],2)));
                var text = new FormattedText(label,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"),12,accent,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawRectangle(Brushes.White,null,new Rect(4,ActualHeight-23,text.Width+8,22));
                dc.DrawText(text,new Point(8,ActualHeight-20));
            }
        }
    }
}
