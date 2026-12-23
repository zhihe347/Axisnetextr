using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Axisnetextr
{
    public static partial class WorkflowUi
    {
        public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached(
            "Glyph",typeof(Geometry),typeof(WorkflowUi),new PropertyMetadata(null));
        public static Geometry GetGlyph(DependencyObject control) => (Geometry)control.GetValue(GlyphProperty);
        public static void SetGlyph(DependencyObject control, Geometry value) => control.SetValue(GlyphProperty,value);

        // 20-unit line symbols for the command strip. Labels stay plain strings for
        // access keys, screen readers and tools that inspect button content.
        private static readonly Dictionary<string,string> Paths = new Dictionary<string,string> {
            ["save"]="M3 2 H14 L18 6 V18 H2 V2 Z M6 2 V8 H13 V2 M6 18 V12 H14 V18",
            ["open"]="M2 14 V4 H8 L10 6 H17 V9 M2 17 L5 9 H19 L16 17 Z",
            ["undo"]="M8 4 L2 9 8 14 M2 9 H12 Q18 9 18 16",
            ["redo"]="M12 4 L18 9 12 14 M18 9 H8 Q2 9 2 16",
            ["fit"]="M2 7 V2 H7 M13 2 H18 V7 M18 13 V18 H13 M7 18 H2 V13 M7 7 H13 V13 H7 Z",
            ["settings"]="M2 5 H6 M10 5 H18 M2 15 H11 M15 15 H18 M6 3 H10 V7 H6 Z M11 13 H15 V17 H11 Z",
            ["layout"]="M2 2 H18 V18 H2 Z M8 2 V8 M8 13 V18 M8 8 H13 M16 8 H18",
            ["partition"]="M2 2 H18 V18 H2 Z M7 2 V18 M13 2 V18 M7 11 H13",
            ["preview"]="M1 10 Q10 -3 19 10 Q10 23 1 10 Z M13 10 A3 3 0 1 1 7 10 A3 3 0 1 1 13 10",
            ["review"]="M15 8 A6.5 6.5 0 1 1 2 8 A6.5 6.5 0 1 1 15 8 M13 13 L18 18 M5 8 L8 11 12 6",
            ["check"]="M2 10 L8 16 18 4",
            ["compare"]="M2 3 H8 V17 H2 Z M12 3 H18 V17 H12 Z M2 9 H8 M12 12 H18",
            ["export"]="M3 10 V17 H17 V10 M10 13 V2 M5 7 L10 2 15 7",
            ["draw"]="M2 18 L3 13 14 2 18 6 7 17 Z M11 5 L15 9 M11 18 H18",
            ["back"]="M18 10 H2 M8 4 L2 10 8 16",
            ["locate"]="M17 10 A7 7 0 1 1 3 10 A7 7 0 1 1 17 10 M10 1 V7 M10 13 V19 M1 10 H7 M13 10 H19",
            ["next"]="M2 10 H18 M12 4 L18 10 12 16",
            ["sheet"]="M3 2 H12 L17 7 V18 H3 Z M12 2 V7 H17 M6 11 H14 M6 14 H11",
            ["refresh"]="M16 3 V8 H11 M16 8 A7 7 0 1 0 16 14",
            ["joint"]="M2 3 H9 V17 H2 Z M11 3 H18 V17 H11 Z M5 7 H6 M5 13 H6 M14 7 H15 M14 13 H15",
            ["cube"]="M2 6 L10 2 18 6 V14 L10 18 2 14 Z M2 6 L10 10 18 6 M10 10 V18",
            ["stop"]="M4 4 H16 V16 H4 Z"
        };
        private static readonly Dictionary<string,Geometry> Symbols = new Dictionary<string,Geometry>();
        internal static Button Icon(Button button, string name)
        {
            if (!Symbols.TryGetValue(name,out var icon))
            {
                icon = Geometry.Parse(Paths[name]);
                icon.Freeze();
                Symbols[name] = icon;
            }
            SetGlyph(button,icon);
            return button;
        }
        internal static Button Command(Panel host,string text,string icon,Action action,bool primary=false)
        {
            var b = new Button { Content = text, Margin = new Thickness(0,3,6,3) };
            if (icon != null) Icon(b,icon);
            if (primary) Primary(b);
            b.Click += (s,e) => action();
            host.Children.Add(b);
            return b;
        }
        internal static void FitToDesktop(Window window)
        {
            var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(window.Owner ?? window).Handle);
            var transform = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var work = screen.WorkingArea;
            var size = transform.Transform(new Vector(work.Width,work.Height));
            // Keep both the title bar and the fixed action row reachable at high DPI.
            double width = Math.Max(320, size.X - 12), height = Math.Max(240, size.Y - 16);
            if (window.MinWidth > width) window.MinWidth = width;
            if (window.MinHeight > height) window.MinHeight = height;
            if (window.Width > width) window.Width = width;
            if (window.Height > height) window.Height = height;
        }
    }
}
