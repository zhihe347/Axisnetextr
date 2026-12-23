using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Axisnetextr
{
    internal static class DrawingTextVisual
    {
        private static readonly Typeface Regular = new Typeface("Microsoft YaHei UI, Microsoft YaHei");
        private static readonly Typeface Emphasis = new Typeface(Regular.FontFamily,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
        private static readonly Brush Ink = InkBrush(29,55,77);
        private static readonly Brush TitleInk = InkBrush(9,76,116);
        private static readonly Brush Paper = InkBrush(255,255,255,213);
        private static Brush InkBrush(byte r,byte g,byte b,byte a=255)
        {
            var b1=new SolidColorBrush(Color.FromArgb(a,r,g,b));b1.Freeze();return b1;
        }
        public static Rect Bounds(DrawingLabel text,double scale,double ox,double oy)
        {
            double width=DrawingAnnotations.TextWidth(text)*scale,height=DrawingAnnotations.TextHeight(text)*scale;
            return new Rect(text.X*scale+ox-width/2,oy-text.Y*scale-height/2,width,height);
        }

        // Keep label geometry in drawing units. Only the display gets a minimum readable
        // font size. A single WPF drawing avoids thousands of unarranged Viewbox children.
        private sealed class TextLayer : FrameworkElement
        {
            readonly DrawingGroup group;
            public TextLayer(DrawingGroup content,Canvas target)
            {
                group=content;
                Width=target.ActualWidth;Height=target.ActualHeight;
                IsHitTestVisible=false;
                ClipToBounds=true;
            }
            protected override void OnRender(DrawingContext dc) { dc.DrawDrawing(group); }
        }
        private sealed class Note
        {
            internal DrawingLabel Source;
            internal Rect Original;
            internal int Priority;
        }
        private static string DisplayText(string value)
        {
            // DWG escape codes belong to the display, not to the recognition source.
            return value.Replace("%%P","±").Replace("%%p","±").Replace("%%D","°").Replace("%%d","°")
                        .Replace("%%C","Ø").Replace("%%c","Ø");
        }
        private static int Rank(string label)
        {
            if (label.EndsWith("图") || label.EndsWith("图纸") || label.EndsWith("屋面"))return 3;
            if(label.Any(c=>c>='\u4e00' && c<='\u9fff'))return 2;
            return label.Any(char.IsLetter)?1:0;
        }
        private static IEnumerable<long> Cells(Rect rect)
        {
            int right=(int)Math.Floor(rect.Right/64),bottom=(int)Math.Floor(rect.Bottom/22);
            for(int y=(int)Math.Floor(rect.Top/22);y<=bottom;y++)
                for(int x=(int)Math.Floor(rect.Left/64);x<=right;x++)yield return ((long)y<<32)|(uint)x;
        }
        // Overview titles and room names take precedence. Only declutter below reading
        // scale. Zooming to native size exposes every original annotation.
        internal static int DrawSheet(Canvas target,IEnumerable<DrawingLabel> labels,double scale,double ox,double oy,Brush color=null)
        {
            var view=new Rect(0,0,target.ActualWidth,target.ActualHeight);
            if(view.Width<1||view.Height<1||labels==null||!(scale>0))return 0;
            var visible=new List<Note>();
            foreach(var label in labels)
            {
                if(label==null||string.IsNullOrWhiteSpace(label.Text)||!StructuralLayoutWorkflow.Finite(label.X+label.Y))continue;
                var rect=Bounds(label,scale,ox,oy);
                if(!StructuralLayoutWorkflow.Finite(rect.Left+rect.Top+rect.Width+rect.Height)||!rect.IntersectsWith(view))continue;
                visible.Add(new Note{Source=label,Original=rect,Priority=Rank(label.Text.Trim())});
            }
            if(visible.Count==0)return 0;
            bool hasNames=visible.Any(n=>n.Priority>=2 && (n.Priority==3 || n.Source.Text.Length<=9));
            int shown=0;
            var occupancy=new Dictionary<long,List<Rect>>();
            var group=new DrawingGroup();
            double dpi=VisualTreeHelper.GetDpi(target).PixelsPerDip;
            using(var dc=group.Open())
            {
                foreach(var item in visible.OrderByDescending(a=>a.Priority).ThenByDescending(a=>a.Original.Height))
                {
                    Rect box=item.Original;
                    bool title=item.Priority==3;
                    double h=box.Height;
                    bool tiny=h<4.5;
                    // At sheet scale a chain of dimension numbers can mask an entire plan.
                    if(tiny && hasNames && visible.Count>100 && shown>0 &&
                       (item.Priority<2 || item.Priority==2 && item.Source.Text.Length>9))continue;
                    double size=Math.Min(256,Math.Max(title?12:10,h*.94));
                    var note=new FormattedText(DisplayText(item.Source.Text),CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,title?Emphasis:Regular,size,color??(title?TitleInk:Ink),dpi);
                    if(note.Width<=0||note.Height<=0)continue;
                    var rect=new Rect(box.Left+box.Width/2-note.Width/2,box.Top+box.Height/2-note.Height/2,note.Width,note.Height);
                    if(!rect.IntersectsWith(view))continue;
                    var padded=rect;
                    padded.Inflate(tiny?4:1.4,tiny?2:0.6);
                    padded.Intersect(view);
                    var cells=Cells(padded).ToList();
                    if(h<11 && cells.Any(key=>occupancy.TryGetValue(key,out var bucket)&&bucket.Any(r=>r.IntersectsWith(padded))))continue;
                    foreach(long key in cells)
                    {
                        if(!occupancy.TryGetValue(key,out var bucket))occupancy[key]=bucket=new List<Rect>();
                        bucket.Add(padded);
                    }
                    if(h<11 || title)dc.DrawRectangle(Paper,null,rect);
                    dc.DrawText(note,rect.TopLeft);shown++;
                }
            }
            if(shown>0)target.Children.Add(new TextLayer(group,target){Tag=shown});
            return shown;
        }
        public static void Draw(Canvas canvas,DrawingLabel text,double scale,double ox,double oy,Brush color)
        {
            if(text==null||string.IsNullOrWhiteSpace(text.Text))return;
            var rect=Bounds(text,scale,ox,oy);
            if(!rect.IntersectsWith(new Rect(0,0,canvas.ActualWidth,canvas.ActualHeight)))return;
            var label=new TextBlock{Text=DisplayText(text.Text),FontSize=Math.Max(10,Math.Min(256,rect.Height*.94)),
                FontFamily=Regular.FontFamily,Foreground=color,IsHitTestVisible=false,Tag=text,TextWrapping=TextWrapping.NoWrap};
            label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Canvas.SetLeft(label,rect.Left+(rect.Width-label.DesiredSize.Width)/2);
            Canvas.SetTop(label,rect.Top+(rect.Height-label.DesiredSize.Height)/2);
            canvas.Children.Add(label);
        }
    }
}
