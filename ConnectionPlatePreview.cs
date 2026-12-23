using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace Axisnetextr
{
    // Parameter specimens, in millimetres. No host model, transactions or solver are involved.
    public sealed class ConnectionPlatePreview : Grid
    {
        private readonly Viewport3D viewport = new Viewport3D();
        private readonly Canvas annotations = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        private readonly Grid stage = new Grid { Background = new SolidColorBrush(Color.FromRgb(243, 247, 252)), ClipToBounds = true };
        private readonly TextBlock summary = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkSlateBlue, Margin = new Thickness(0, 8, 0, 6) };
        private readonly TextBlock note = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        private readonly ComboBox part = new ComboBox { MinWidth = 110, Margin = new Thickness(0, 0, 8, 6), Visibility = Visibility.Collapsed };
        private readonly Model3DGroup scene = new Model3DGroup();
        private readonly List<Dimension> dimensions = new List<Dimension>();
        private Dictionary<string, double> values;
        private int kind, count;
        private double yaw = 45, elevation = 25, zoom = 1, span = 400;
        private bool invalidHoles;
        private Point3D center;
        private Point last;
        private bool dragging;
        public int Revision { get; private set; }
        public int HoleCount { get; private set; }
        public bool HasGeometry { get; private set; }
        public Rect3D GeometryBounds { get; private set; }
        public string DimensionSummary { get { return summary.Text; } }

        public ConnectionPlatePreview()
        {
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tools = new WrapPanel(); Children.Add(tools);
            part.Items.Add("L 型夹板"); part.Items.Add("外侧直板"); part.SelectedIndex = 0;
            tools.Children.Add(part);
            part.SelectionChanged += (s, e) => { if (values != null) Rebuild(); };
            AddButton(tools, "等轴测", () => { yaw = 45; elevation = 25; zoom = 1; UpdateCamera(); });
            AddButton(tools, "正视", () => { yaw = -90; elevation = 0; UpdateCamera(); });
            AddButton(tools, "俯视", () => { yaw = -90; elevation = 89.9; UpdateCamera(); });
            AddButton(tools, "适应窗口", () => { zoom = 1; UpdateCamera(); });
            Grid.SetRow(stage, 1); Children.Add(stage); stage.Children.Add(viewport); stage.Children.Add(annotations);
            viewport.Children.Add(new ModelVisual3D { Content = scene });
            stage.ToolTip = "按住左键旋转；滚轮缩放；双击恢复等轴测。尺寸单位：mm。";
            stage.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { yaw = 45; elevation = 25; zoom = 1; UpdateCamera(); return; }
                dragging = true; last = e.GetPosition(stage); stage.CaptureMouse();
            };
            stage.MouseLeftButtonUp += (s, e) => { dragging = false; stage.ReleaseMouseCapture(); };
            stage.LostMouseCapture += (s, e) => dragging = false;
            stage.MouseMove += (s, e) =>
            {
                if (!dragging) return;
                var next = e.GetPosition(stage); yaw -= (next.X - last.X) * .5;
                elevation = Math.Max(-85, Math.Min(85, elevation + (next.Y - last.Y) * .5));
                last = next; UpdateCamera();
            };
            stage.MouseWheel += (s, e) => { zoom = Math.Max(.35, Math.Min(3, zoom * (e.Delta > 0 ? .88 : 1.14))); UpdateCamera(); e.Handled = true; };
            stage.SizeChanged += (s, e) => UpdateCamera();
            var footer = new StackPanel(); footer.Children.Add(summary); footer.Children.Add(note);
            Grid.SetRow(footer, 2); Children.Add(footer);
            SizeChanged += (s, e) =>
            {
                bool compact = ActualHeight < 280;
                footer.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                tools.Children[tools.Children.Count - 1].Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                stage.ToolTip = compact ? summary.Text + "\n拖动旋转 / 滚轮缩放；参数样件。" : "按住左键旋转；滚轮缩放；双击恢复等轴测。尺寸单位：mm。";
            };
        }

        private static void AddButton(Panel parent, string title, Action action)
        {
            var button = new Button { Content = title, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 6, 6), Background = Brushes.White, BorderBrush = Brushes.LightSteelBlue };
            button.Click += (s, e) => action(); parent.Children.Add(button);
        }

        public void UpdateParameters(int type, Dictionary<string, double> parameters, int bolts, bool valid)
        {
            kind = type; count = bolts; values = valid ? parameters : null;
            part.Visibility = kind == 3 ? Visibility.Visible : Visibility.Collapsed;
            if (!valid)
            {
                scene.Children.Clear(); dimensions.Clear(); annotations.Children.Clear(); HasGeometry = false; HoleCount = 0;
                GeometryBounds = Rect3D.Empty; summary.Text = "参数待修正，三维预览已暂停。";
                note.Text = "请先修正参数提示中的尺寸，再查看对应形状。"; ShowStatus(summary.Text); Revision++; return;
            }
            Rebuild();
        }

        private double V(string name) { return values[name]; }
        private static string N(double value) { return value.ToString("0.##"); }
        private void Rebuild()
        {
            scene.Children.Clear(); dimensions.Clear(); HoleCount = 0; invalidHoles = false;
            scene.Children.Add(new AmbientLight(Color.FromRgb(115, 125, 145)));
            scene.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-1, 1, -2)));
            scene.Children.Add(new DirectionalLight(Color.FromRgb(190, 210, 255), new Vector3D(1, -1, -.5)));
            double t = V(kind == 3 ? "txtThick" : "txtPlateThick"), d = V("txtBoltDia");
            double w, h;
            var blue = Color.FromRgb(77, 132, 183);
            var teal = Color.FromRgb(59, 151, 158);
            if (kind == 0)
            {
                w = V("txtBaseLeg"); h = V("txtHeight");
                // Neutral 90-degree corner specimen; model corner offsets are not available in this form.
                Plate(w, h, t, new[] { w - EbLShapedPlate.BoltEndDistance }, new[] { h * .25, h * .75 }, d, new Point3D(0, t, 0), new Vector3D(1, 0, 0), new Vector3D(0, 0, 1), blue);
                Plate(w, h, t, new[] { w - EbLShapedPlate.BoltEndDistance }, new[] { h * .25, h * .75 }, d, new Point3D(), new Vector3D(0, 1, 0), new Vector3D(0, 0, 1), teal);
                Dim(new Point3D(), new Point3D(w, 0, 0), new Vector3D(0, 0, -h * .16), "肢长 " + N(w));
                Dim(new Point3D(), new Point3D(0, w, 0), new Vector3D(0, 0, -h * .16), "肢长 " + N(w));
                Dim(new Point3D(w, 0, 0), new Point3D(w, 0, h), new Vector3D(w * .18, 0, 0), "高度 " + N(h));
                summary.Text = "双肢 " + N(w) + " × 高 " + N(h) + " × 厚 " + N(t) + " mm   ·   4 孔 Φ" + N(d);
                note.Text = "90°参数样件；孔位按单肢示意。实际转角补偿与孔位由模型定位。凹槽外扩 " + N(V("txtGrooveExt")) + " / 深 " + N(V("txtGrooveDepth")) + " mm 属于主体开槽。";
            }
            else if (kind == 3 && part.SelectedIndex == 0)
            {
                w = V("txtLPlateW"); h = V("txtLegLen"); double edge = V("txtEdgeDist");
                Plate(w, h, t, new[] { edge, w - edge }, new[] { edge, h - edge }, d, new Point3D(), new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), blue);
                Plate(w, h, t, new[] { edge, w - edge }, new[] { edge, h - edge }, d, new Point3D(), new Vector3D(1, 0, 0), new Vector3D(0, 0, 1), teal);
                Dim(new Point3D(), new Point3D(w, 0, 0), new Vector3D(0, -h * .18, 0), "沿缝宽 " + N(w));
                Dim(new Point3D(w, 0, 0), new Point3D(w, h, 0), new Vector3D(w * .18, 0, 0), "板肢 " + N(h));
                Dim(new Point3D(), new Point3D(0, 0, h), new Vector3D(-w * .18, 0, 0), "墙肢 " + N(h));
                summary.Text = "沿缝宽 " + N(w) + " · 双肢 " + N(h) + " · 厚 " + N(t) + " mm   ·   8 孔 Φ" + N(d);
                note.Text = "单件 L 型夹板；孔中心退边 " + N(edge) + " mm。打孔深 " + N(V("txtHoleDepth")) + " mm 为主体切削深度。上下夹板及盖板组合由模型确定。";
            }
            else
            {
                double[] xs, ys;
                if (kind == 2)
                {
                    double b = V("txtBaseWidth"), edge = V("txtEdgeDist");
                    w = b * 2; h = V("txtBaseHeight");
                    xs = count == 2 ? new[] { b / 2, b * 1.5 } : new[] { edge, b - edge, b + edge, w - edge };
                    ys = new[] { edge, h - edge };
                    note.Text = "零拼缝参数样件：总宽 = 2 × 单边宽。实际总宽还需加模型拼缝 / 墙厚。孔中心退边 " + N(edge) + " mm。";
                }
                else if (kind == 3)
                {
                    w = V("txtStrPlateW"); h = V("txtStrPlateH"); double edge = V("txtEdgeDist");
                    double halfPitch=V("txtLPlateW")/2-edge;
                    xs = new[] { w/2-halfPitch, w/2+halfPitch };
                    ys = new[] { edge, V("txtLegLen")-edge };
                    note.Text = "外侧直板与 L 型钢板共用孔距 " + N(2*halfPitch) + " mm。图示单段，跨层板高随楼板厚度调整。";
                }
                else
                {
                    w = V("txtWidth"); h = V("txtHeight"); xs = new[] { w * .2, w * .8 }; ys = new[] { h * .25, h * .75 };
                    note.Text = "无拼缝补偿的直板样件；实际左右翼宽与孔位由模型拼缝定位。凹槽外扩 " + N(V("txtGrooveExt")) + " / 深 " + N(V("txtGrooveDepth")) + " mm 属于主体开槽。";
                }
                var vertical = kind != 2;
                var axisV = vertical ? new Vector3D(0, 0, 1) : new Vector3D(0, 1, 0);
                Plate(w, h, t, xs, ys, d, new Point3D(), new Vector3D(1, 0, 0), axisV, blue);
                Dim(new Point3D(), new Point3D(w, 0, 0), axisV * (-h * .16), "宽 " + N(w));
                Dim(new Point3D(w, 0, 0), new Point3D(w, 0, 0) + axisV * h, new Vector3D(w * .16, 0, 0), "高 " + N(h));
                summary.Text = "宽 " + N(w) + " × 高 " + N(h) + " × 厚 " + N(t) + " mm   ·   " + HoleCount + " 孔 Φ" + N(d);
            }
            if (invalidHoles)
            {
                scene.Children.Clear(); dimensions.Clear(); annotations.Children.Clear(); HasGeometry = false; HoleCount = 0; GeometryBounds = Rect3D.Empty;
                summary.Text = "当前尺寸无法容纳孔位，预览已暂停。";
                note.Text = "请增大钢板尺寸或减小孔径，避免孔洞越出钢板。"; ShowStatus(summary.Text); Revision++; return;
            }
            note.ToolTip = note.Text;
            note.Text = "拖动旋转 · 滚轮缩放 · 双击复位\n参数样件；安装补偿随模型调整（悬停查看说明）。";
            GeometryBounds = scene.Bounds;
            var bounds = GeometryBounds; center = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
            span = Math.Max(1, Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ)) * 1.65;
            HasGeometry = true; Revision++; UpdateCamera();
        }

        // Tile each regular hole grid into non-overlapping rectangles. Each tile is a ring
        // between its rectangle and circular hole, including the genuine cylindrical bore.
        private void Plate(double w, double h, double t, double[] xs, double[] ys, double diameter, Point3D origin, Vector3D u, Vector3D v, Color color)
        {
            var mesh = new MeshGeometry3D(); var normal = Vector3D.CrossProduct(u, v);
            Func<double, double, double, Point3D> at = (x, y, z) => origin + u * x + v * y + normal * z;
            xs = xs.Distinct().OrderBy(x => x).ToArray(); ys = ys.Distinct().OrderBy(y => y).ToArray();
            if (xs.Length == 0 || ys.Length == 0)
            {
                Quad(mesh, at(0, 0, 0), at(w, 0, 0), at(w, h, 0), at(0, h, 0));
                Quad(mesh, at(0, 0, t), at(w, 0, t), at(w, h, t), at(0, h, t));
            }
            else for (int i = 0; i < xs.Length; i++) for (int j = 0; j < ys.Length; j++)
            {
                double x = xs[i], y = ys[j], r = diameter / 2;
                double left = i == 0 ? 0 : (xs[i - 1] + x) / 2, right = i == xs.Length - 1 ? w : (x + xs[i + 1]) / 2;
                double bottom = j == 0 ? 0 : (ys[j - 1] + y) / 2, top = j == ys.Length - 1 ? h : (y + ys[j + 1]) / 2;
                if (x - r < left || x + r > right || y - r < bottom || y + r > top)
                {
                    invalidHoles = true;
                    Quad(mesh, at(left, bottom, 0), at(right, bottom, 0), at(right, top, 0), at(left, top, 0));
                    Quad(mesh, at(left, bottom, t), at(right, bottom, t), at(right, top, t), at(left, top, t));
                    continue;
                }
                var angles = Enumerable.Range(0, 48).Select(k => k * Math.PI * 2 / 48).ToList();
                foreach (double xx in new[] { left, right }) foreach (double yy in new[] { bottom, top }) angles.Add((Math.Atan2(yy - y, xx - x) + Math.PI * 2) % (Math.PI * 2));
                angles.Sort();
                Func<double, Point> outer = a =>
                {
                    double c = Math.Cos(a), s = Math.Sin(a);
                    double length = Math.Min(Math.Abs(c) < 1e-12 ? double.MaxValue : (c > 0 ? right - x : left - x) / c,
                        Math.Abs(s) < 1e-12 ? double.MaxValue : (s > 0 ? top - y : bottom - y) / s);
                    return new Point(x + c * length, y + s * length);
                };
                for (int k = 0; k < angles.Count; k++)
                {
                    double a = angles[k], b = angles[(k + 1) % angles.Count];
                    Point aa = outer(a), bb = outer(b);
                    double ax = x + r * Math.Cos(a), ay = y + r * Math.Sin(a), bx = x + r * Math.Cos(b), by = y + r * Math.Sin(b);
                    foreach (double z in new[] { 0.0, t }) Quad(mesh, at(aa.X, aa.Y, z), at(bb.X, bb.Y, z), at(bx, by, z), at(ax, ay, z));
                    Quad(mesh, at(ax, ay, 0), at(bx, by, 0), at(bx, by, t), at(ax, ay, t));
                }
                HoleCount++;
            }
            Quad(mesh, at(0, 0, 0), at(w, 0, 0), at(w, 0, t), at(0, 0, t));
            Quad(mesh, at(w, 0, 0), at(w, h, 0), at(w, h, t), at(w, 0, t));
            Quad(mesh, at(w, h, 0), at(0, h, 0), at(0, h, t), at(w, h, t));
            Quad(mesh, at(0, h, 0), at(0, 0, 0), at(0, 0, t), at(0, h, t));
            mesh.Freeze(); var material = new DiffuseMaterial(new SolidColorBrush(color));
            scene.Children.Add(new GeometryModel3D(mesh, material) { BackMaterial = material });
        }

        private static void Quad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d)
        {
            int i = mesh.Positions.Count; mesh.Positions.Add(a); mesh.Positions.Add(b); mesh.Positions.Add(c); mesh.Positions.Add(d);
            foreach (int n in new[] { i, i + 1, i + 2, i, i + 2, i + 3 }) mesh.TriangleIndices.Add(n);
        }
        private sealed class Dimension { public Point3D A, B; public Vector3D Offset; public string Text; }
        private void Dim(Point3D a, Point3D b, Vector3D offset, string text) { dimensions.Add(new Dimension { A = a, B = b, Offset = offset, Text = text }); }
        private void UpdateCamera()
        {
            if (!HasGeometry) { ShowStatus(summary.Text); return; }
            if (stage.ActualWidth < 1 || stage.ActualHeight < 1) return;
            double y = yaw * Math.PI / 180, e = elevation * Math.PI / 180;
            var toward = new Vector3D(Math.Cos(y) * Math.Cos(e), Math.Sin(y) * Math.Cos(e), Math.Sin(e));
            var look = -toward; var right = Vector3D.CrossProduct(look, new Vector3D(0, 0, 1)); right.Normalize();
            var up = Vector3D.CrossProduct(right, look); up.Normalize();
            var projected = new List<Vector3D>();
            var bounds = GeometryBounds;
            foreach (double xx in new[] { bounds.X, bounds.X + bounds.SizeX })
            foreach (double yy in new[] { bounds.Y, bounds.Y + bounds.SizeY })
            foreach (double zz in new[] { bounds.Z, bounds.Z + bounds.SizeZ }) projected.Add(new Point3D(xx, yy, zz) - center);
            foreach (var dim in dimensions) { projected.Add(dim.A + dim.Offset - center); projected.Add(dim.B + dim.Offset - center); }
            double extentX = Math.Max(1, projected.Max(p => Math.Abs(Vector3D.DotProduct(p, right))) * 2);
            double extentY = Math.Max(1, projected.Max(p => Math.Abs(Vector3D.DotProduct(p, up))) * 2);
            double padding = stage.ActualHeight < 160 ? 25 : 65;
            double width = Math.Max(extentX * stage.ActualWidth / Math.Max(1, stage.ActualWidth - 80),
                extentY * stage.ActualWidth / Math.Max(1, stage.ActualHeight - padding)) * zoom;
            viewport.Camera = new OrthographicCamera(center + toward * span * 4, look * span * 4, up, width) { NearPlaneDistance = .01, FarPlaneDistance = span * 10 };
            double scale = stage.ActualWidth / width;
            Func<Point3D, Point> project = p => new Point(stage.ActualWidth / 2 + Vector3D.DotProduct(p - center, right) * scale, stage.ActualHeight / 2 - Vector3D.DotProduct(p - center, up) * scale);
            annotations.Children.Clear();
            if (stage.ActualHeight < 160)
            {
                // At compact heights keep labels off the specimen; all dimensions remain readable.
                var compact = new TextBlock { Text = summary.Text, FontSize = 11, Foreground = Brushes.DarkSlateBlue, TextWrapping = TextWrapping.Wrap, MaxWidth = Math.Max(40, stage.ActualWidth - 12) };
                Canvas.SetLeft(compact, 6); Canvas.SetTop(compact, 4); annotations.Children.Add(compact);
                return;
            }
            foreach (var dim in dimensions)
            {
                Point a = project(dim.A + dim.Offset), b = project(dim.B + dim.Offset);
                if ((a - b).Length < 25) continue;
                Line(project(dim.A), a, true); Line(project(dim.B), b, true); Line(a, b, false);
                var direction = b - a; direction.Normalize(); var tick = new Vector(-direction.Y, direction.X) * 4;
                Line(a - tick, a + tick, false); Line(b - tick, b + tick, false);
                var label = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 2, 4, 2), Child = new TextBlock { Text = dim.Text, FontSize = 12, Foreground = Brushes.DarkSlateBlue } };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, Math.Max(2, Math.Min(stage.ActualWidth - label.DesiredSize.Width - 2, (a.X + b.X - label.DesiredSize.Width) / 2)));
                Canvas.SetTop(label, Math.Max(2, Math.Min(stage.ActualHeight - label.DesiredSize.Height - 2, (a.Y + b.Y) / 2 - label.DesiredSize.Height - 3)));
                annotations.Children.Add(label);
            }
        }
        private void Line(Point a, Point b, bool dashed)
        {
            annotations.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = Brushes.SlateGray, StrokeThickness = 1, StrokeDashArray = dashed ? new DoubleCollection { 3, 3 } : null });
        }
        private void ShowStatus(string text)
        {
            annotations.Children.Clear();
            var label = new TextBlock { Text = text, Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MaxWidth = Math.Max(80, stage.ActualWidth - 24) };
            Canvas.SetLeft(label, 12); Canvas.SetTop(label, 16); annotations.Children.Add(label);
        }
    }
}
