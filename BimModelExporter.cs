using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;

namespace Axisnetextr
{
    public class BimModelExporter
    {
        public List<float> Vertices = new List<float>();
        public List<int> Triangles = new List<int>();
        public int ElementCount;

        public void ExportFromDocument(Document doc)
        {
            Vertices.Clear(); Triangles.Clear(); ElementCount = 0;

            var allElements = new List<DbElement>();
            var views = doc.GetViews(ViewFilter.FloorView);
            if (views != null)
                foreach (var fv in views)
                {
                    View v = doc.GetViewByUniqueId(fv.UniqueId);
                    if (v != null) allElements.AddRange(doc.GetElements(v));
                }
            if (doc.ActiveView2D != null) allElements.AddRange(doc.GetElements(doc.ActiveView2D));

            var seen = new HashSet<string>();
            var unique = new List<DbElement>();
            foreach (var e in allElements)
                if (seen.Add(e.UniqueId)) unique.Add(e);

            var allHoles = new List<EbWallHole>();
            foreach (var e in unique)
                if (e is EbWallHole h) allHoles.Add(h);

            foreach (var e in unique)
            {
                if (e is EbWallPanel wall)
                {
                    var wallHoles = new List<EbWallHole>();
                    foreach (var hole in allHoles)
                        if (hole.EleArea != null && wall.EleArea != null && wall.EleArea.IfCross(hole.EleArea))
                            wallHoles.Add(hole);
                    ExportWall(wall, wallHoles);
                }
                else if (e is EbSlab slab) ExportSlab(slab);
            }
        }

        private void ExportWall(EbWallPanel wall, List<EbWallHole> holes)
        {
            if (wall.ConPts.Count < 2) return;
            double x1 = wall.ConPts[0].X, y1 = wall.ConPts[0].Y;
            double x2 = wall.ConPts[1].X, y2 = wall.ConPts[1].Y;
            double dx = x2 - x1, dy = y2 - y1;
            double L = Math.Sqrt(dx * dx + dy * dy);
            if (L < 10.0) return;

            double ux = dx / L, uy = dy / L;
            double hT = wall.Thickness / 2.0;
            double fnx = -uy * hT, fny = ux * hT;   // 前表面偏移
            double bnx = uy * hT, bny = -ux * hT;   // 后表面偏移
            double zB = wall.BotBaseElev, zT = wall.TopBaseElev;

            // 收集洞口：沿墙起止(wS,wE) + 高度起止(hS,hE)
            var ops = new List<double[]>(); // [wS,wE,hS,hE]
            foreach (var h in holes)
            {
                if (h.ConPts.Count < 2) continue;
                double hm = ((h.ConPts[0].X + h.ConPts[1].X) / 2.0 - x1) * ux
                          + ((h.ConPts[0].Y + h.ConPts[1].Y) / 2.0 - y1) * uy;
                double hw = h.OpeningWidth / 2.0 + 20;
                double wS = Math.Max(0, hm - hw), wE = Math.Min(L, hm + hw);
                double hS = h.IsDoor ? zB : zB + h.SillHeight;
                double hE = hS + h.OpeningHeight;
                if (hE > zT) hE = zT;
                ops.Add(new[] { wS, wE, hS, hE });
            }

            // 高度切点
            var hCut = new List<double> { zB, zT };
            foreach (var o in ops) { AddCut(hCut, o[2]); AddCut(hCut, o[3]); }
            hCut.Sort();

            for (int hi = 0; hi < hCut.Count - 1; hi++)
            {
                double segZB = hCut[hi], segZT = hCut[hi + 1];
                if (segZT - segZB < 50) continue;

                // 宽度切点
                var wCut = new List<double> { 0, L };
                foreach (var o in ops)
                {
                    if (o[2] >= segZT || o[3] <= segZB) continue;
                    AddCut(wCut, o[0]); AddCut(wCut, o[1]);
                }
                wCut.Sort();

                for (int wi = 0; wi < wCut.Count - 1; wi++)
                {
                    double s = wCut[wi], e = wCut[wi + 1];
                    if (e - s < 50) continue;

                    // 此矩形是否在洞口内
                    bool inHole = false;
                    foreach (var o in ops)
                        if (o[2] <= segZB && o[3] >= segZT && o[0] <= s && o[1] >= e)
                        { inHole = true; break; }
                    if (inHole) continue;

                    double sx0 = x1 + ux * s, sy0 = y1 + uy * s;
                    double sx1 = x1 + ux * e, sy1 = y1 + uy * e;
                    // 前面
                    AddQuad(sx0+fnx,sy0+fny,segZB, sx1+fnx,sy1+fny,segZB, sx1+fnx,sy1+fny,segZT, sx0+fnx,sy0+fny,segZT);
                    // 后面(反向绕序)
                    AddQuad(sx0+bnx,sy0+bny,segZB, sx0+bnx,sy0+bny,segZT, sx1+bnx,sy1+bny,segZT, sx1+bnx,sy1+bny,segZB);
                    // 顶(最顶层)
                    if (hi == hCut.Count - 2)
                        AddQuad(sx0+fnx,sy0+fny,segZT, sx1+fnx,sy1+fny,segZT, sx1+bnx,sy1+bny,segZT, sx0+bnx,sy0+bny,segZT);
                    // 底(最底层)
                    if (hi == 0)
                        AddQuad(sx0+fnx,sy0+fny,segZB, sx0+bnx,sy0+bny,segZB, sx1+bnx,sy1+bny,segZB, sx1+fnx,sy1+fny,segZB);
                    // 左(最左段)
                    if (wi == 0)
                        AddQuad(sx0+fnx,sy0+fny,segZB, sx0+fnx,sy0+fny,segZT, sx0+bnx,sy0+bny,segZT, sx0+bnx,sy0+bny,segZB);
                    // 右(最右段)
                    if (wi == wCut.Count - 2)
                        AddQuad(sx1+fnx,sy1+fny,segZB, sx1+bnx,sy1+bny,segZB, sx1+bnx,sy1+bny,segZT, sx1+fnx,sy1+fny,segZT);
                    // 洞口内侧：上下左右边界面
                    foreach (var o in ops)
                    {
                        if (o[2] > segZT || o[3] < segZB) continue;
                        // 左边缘
                        if (Math.Abs(s - o[0]) < 0.5)
                            AddQuad(sx0+fnx,sy0+fny,segZB, sx0+bnx,sy0+bny,segZB, sx0+bnx,sy0+bny,segZT, sx0+fnx,sy0+fny,segZT);
                        // 右边缘
                        if (Math.Abs(e - o[1]) < 0.5)
                            AddQuad(sx1+fnx,sy1+fny,segZB, sx1+fnx,sy1+fny,segZT, sx1+bnx,sy1+bny,segZT, sx1+bnx,sy1+bny,segZB);
                        // 上边缘(过梁底面)
                        if (Math.Abs(segZT - o[3]) < 0.5)
                            AddQuad(sx0+fnx,sy0+fny,segZT, sx0+bnx,sy0+bny,segZT, sx1+bnx,sy1+bny,segZT, sx1+fnx,sy1+fny,segZT);
                        // 下边缘(窗台顶面)
                        if (Math.Abs(segZB - o[2]) < 0.5)
                            AddQuad(sx0+fnx,sy0+fny,segZB, sx1+fnx,sy1+fny,segZB, sx1+bnx,sy1+bny,segZB, sx0+bnx,sy0+bny,segZB);
                    }
                }
            }
            ElementCount++;
        }

        private void ExportSlab(EbSlab slab)
        {
            if (slab.ConPts.Count < 3) return;
            double zB = slab.Elevation - slab.Thickness, zT = slab.Elevation;
            int n = slab.ConPts.Count;
            for (int i = 1; i < n - 1; i++)
            {
                var a = slab.ConPts[0]; var b = slab.ConPts[i]; var c = slab.ConPts[i + 1];
                AddTri(a.X, a.Y, zT, b.X, b.Y, zT, c.X, c.Y, zT);
                AddTri(a.X, a.Y, zB, c.X, c.Y, zB, b.X, b.Y, zB);
            }
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                var a = slab.ConPts[i]; var b = slab.ConPts[j];
                AddQuad(a.X, a.Y, zB, b.X, b.Y, zB, b.X, b.Y, zT, a.X, a.Y, zT);
            }
            ElementCount++;
        }

        private void AddQuad(double x0,double y0,double z0, double x1,double y1,double z1, double x2,double y2,double z2, double x3,double y3,double z3)
        {
            AddTri(x0,y0,z0, x1,y1,z1, x2,y2,z2);
            AddTri(x0,y0,z0, x2,y2,z2, x3,y3,z3);
        }

        private void AddTri(double x1,double y1,double z1, double x2,double y2,double z2, double x3,double y3,double z3)
        {
            int b = Vertices.Count / 3;
            Vertices.Add((float)x1);Vertices.Add((float)y1);Vertices.Add((float)z1);
            Vertices.Add((float)x2);Vertices.Add((float)y2);Vertices.Add((float)z2);
            Vertices.Add((float)x3);Vertices.Add((float)y3);Vertices.Add((float)z3);
            Triangles.Add(b);Triangles.Add(b+1);Triangles.Add(b+2);
        }

        private static void AddCut(List<double> list, double v)
        {
            if (!list.Contains(v)) list.Add(v);
        }
    }
}
