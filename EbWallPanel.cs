using EB3DDB;
using EB3DMath;
using EBAPI.Core;
using EBAPI.Elements;
using EBAPI.Enums;
using EBCore;
using GuiDB;
using GuiFunction;
using GuiMath;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;

namespace Axisnetextr
{
    public enum ConcreteStrength { C20 = 20, C30 = 30, C40 = 40, C50 = 50, C60 = 60, C70 = 70 }
    public enum WallCategoryType { 结构墙, 剪力墙 }
    public enum NotchSideType { 左侧, 右侧 }

    [Serializable]
    [DbElementAttribute("装配式墙板", MajorType.Str, "默认", true)]
    public class EbWallPanel : ApiElement
    {
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 3; } }

        public static List<DbElement> CommandTempCutters = new List<DbElement>();
        public static bool FastRefreshMode = false;

        private void NotifyRefresh()
        {
            if (ConPts != null && ConPts.Count >= 2)
            {
                Activate();
                CalSolid();
                Document doc = this.GetDocument();
                if (doc != null) { try { EleCut(); } catch { } }
            }
        }

        #region 基础属性定义
        private bool _forceHiddenLine = false;
        [Category("1. 图面表达"), DisplayName("强制虚线")] public bool ForceHiddenLine { get { return _forceHiddenLine; } set { _forceHiddenLine = value; NotifyRefresh(); } }

        private bool _hideHatch = false;
        [Category("1. 图面表达"), DisplayName("填充隐藏")] public bool HideHatch { get { return _hideHatch; } set { _hideHatch = value; NotifyRefresh(); } }

        private bool _isPrefab = true;
        [Category("2. 几何数据"), DisplayName("装配式")] public bool IsPrefab { get { return _isPrefab; } set { _isPrefab = value; NotifyRefresh(); } }

        private ConcreteStrength _materialStrength = ConcreteStrength.C40;
        [Category("2. 几何数据"), DisplayName("材料强度")] public ConcreteStrength MaterialStrength { get { return _materialStrength; } set { _materialStrength = value; NotifyRefresh(); } }

        private WallCategoryType _wallCategory = WallCategoryType.剪力墙;
        [Category("2. 几何数据"), DisplayName("墙体分类")] public WallCategoryType WallCategory { get { return _wallCategory; } set { _wallCategory = value; NotifyRefresh(); } }

        private double _topBaseElev = 3000.0;
        [Category("2. 几何数据"), DisplayName("顶部基准标高(mm)")] public double TopBaseElev { get { return _topBaseElev; } set { _topBaseElev = value; NotifyRefresh(); } }

        private double _topStartOffset = 0.0;
        [Category("2. 几何数据"), DisplayName("顶部起点偏移(mm)")] public double TopStartOffset { get { return _topStartOffset; } set { _topStartOffset = value; NotifyRefresh(); } }

        private double _topEndOffset = 0.0;
        [Category("2. 几何数据"), DisplayName("顶部终点偏移(mm)")] public double TopEndOffset { get { return _topEndOffset; } set { _topEndOffset = value; NotifyRefresh(); } }

        private double _botBaseElev = 0.0;
        [Category("2. 几何数据"), DisplayName("底部基准标高(mm)")] public double BotBaseElev { get { return _botBaseElev; } set { _botBaseElev = value; NotifyRefresh(); } }

        private double _botStartOffset = 0.0;
        [Category("2. 几何数据"), DisplayName("底部起点偏移(mm)")] public double BotStartOffset { get { return _botStartOffset; } set { _botStartOffset = value; NotifyRefresh(); } }

        private double _botEndOffset = 0.0;
        [Category("2. 几何数据"), DisplayName("底部终点偏移(mm)")] public double BotEndOffset { get { return _botEndOffset; } set { _botEndOffset = value; NotifyRefresh(); } }

        private int _seismicGrade = 3;
        [Category("2. 几何数据"), DisplayName("抗震等级")] public int SeismicGrade { get { return _seismicGrade; } set { _seismicGrade = value; ApplySeismicDefaults(); NotifyRefresh(); } }

        private void ApplySeismicDefaults()
        {
            // GB 50011-2010 剪力墙分布筋最小配筋率 + 边缘构件要求
            switch (_seismicGrade)
            {
                case 1: // 一级
                    _vertRebarDia = 14.0; _vertRebarSpacing = 200.0;   // ρ≈0.38%
                    _horizRebarDia = 12.0; _horizRebarSpacing = 200.0; // ρ≈0.28%
                    _boundaryRebarDia = 20.0; _boundaryRebarCount = 6; // 6φ20, ρ≈1.18%
                    _stirrupDia = 10.0; _stirrupSpacing = 100.0;
                    break;
                case 2: // 二级
                    _vertRebarDia = 12.0; _vertRebarSpacing = 200.0;   // ρ≈0.28%
                    _horizRebarDia = 10.0; _horizRebarSpacing = 200.0; // ρ≈0.20%
                    _boundaryRebarDia = 18.0; _boundaryRebarCount = 6; // 6φ18, ρ≈0.95%
                    _stirrupDia = 8.0; _stirrupSpacing = 100.0;
                    break;
                default: // 三级/四级
                    _vertRebarDia = 12.0; _vertRebarSpacing = 200.0;   // ρ≈0.28%
                    _horizRebarDia = 10.0; _horizRebarSpacing = 200.0; // ρ≈0.20%
                    _boundaryRebarDia = 18.0; _boundaryRebarCount = 6; // 6φ18, ρ≈0.95%
                    _stirrupDia = 8.0; _stirrupSpacing = 150.0;
                    break;
            }
        }

        private double _thickness = 200.0;
        [Category("3. 截面尺寸"), DisplayName("1.宽度/厚度(mm)")] public double Thickness { get { return _thickness; } set { _thickness = value; NotifyRefresh(); } }

        [Category("3. 截面尺寸"), DisplayName("2.高度(mm)")] public double WallHeight { get { return TopBaseElev - BotBaseElev; } set { TopBaseElev = BotBaseElev + value; NotifyRefresh(); } }

        [Category("3. 截面尺寸"), DisplayName("3.长度(mm)")]
        public double WallLength
        {
            get { if (ConPts == null || ConPts.Count < 2) return 0; return Math.Sqrt(((ConPts[1].X - ConPts[0].X) * (ConPts[1].X - ConPts[0].X)) + ((ConPts[1].Y - ConPts[0].Y) * (ConPts[1].Y - ConPts[0].Y))); }
            set { if (ConPts != null && ConPts.Count >= 2 && value > 0) { double dx = ConPts[1].X - ConPts[0].X; double dy = ConPts[1].Y - ConPts[0].Y; double curLen = Math.Sqrt(dx * dx + dy * dy); if (curLen > 0) { ConPts[1] = new DbPt(ConPts[0].X + (dx / curLen) * value, ConPts[0].Y + (dy / curLen) * value, ConPts[0].Z); NotifyRefresh(); } } }
        }

        private bool _editBoundary = false;
        [Category("4. 编辑边界"), DisplayName("编辑边界")] public bool EditBoundary { get { return _editBoundary; } set { _editBoundary = value; NotifyRefresh(); } }

        private double _transparency = 1.0;
        [Category("5. 全局参数"), DisplayName("透明度")] public double Transparency { get { return _transparency; } set { _transparency = value; NotifyRefresh(); } }
        #endregion

        #region 6. 预制构造
        private bool _hasNotch = true;
        [Category("6. 预制构造"), DisplayName("是否生成搭接凹槽(内侧)")] public bool HasNotch { get { return _hasNotch; } set { _hasNotch = value; NotifyRefresh(); } }

        private NotchSideType _notchSide = NotchSideType.右侧;
        [Category("6. 预制构造"), DisplayName("内侧方向")] public NotchSideType NotchSide { get { return _notchSide; } set { _notchSide = value; NotifyRefresh(); } }

        private double _lapWidth = 100.0;
        [Category("6. 预制构造"), DisplayName("搭接凹槽宽度(mm)")] public double LapWidth { get { return _lapWidth; } set { _lapWidth = value; NotifyRefresh(); } }

        private double _lapDepth = 150.0;
        [Category("6. 预制构造"), DisplayName("搭接凹槽深度(mm)")] public double LapDepth { get { return _lapDepth; } set { _lapDepth = value; NotifyRefresh(); } }

        private bool _hasParapetWall = false;
        [Category("6. 预制构造"), DisplayName("是否有女儿墙")] public bool HasParapetWall { get { return _hasParapetWall; } set { _hasParapetWall = value; if (_hasParapetWall) _hasRabbet = false; NotifyRefresh(); } }

        private double _parapetWallHeight = 500.0;
        [Category("6. 预制构造"), DisplayName("女儿墙高度(mm)")] public double ParapetWallHeight { get { return _parapetWallHeight; } set { _parapetWallHeight = value; NotifyRefresh(); } }

        private bool _hasRabbet = true;
        [Category("6. 预制构造"), DisplayName("是否有顶部企口凹槽(外侧)")] public bool HasRabbet { get { return _hasRabbet; } set { _hasRabbet = value; if (_hasRabbet) _hasParapetWall = false; NotifyRefresh(); } }

        private double _rabbetTopWidth = 50.0;
        [Category("6. 预制构造"), DisplayName("顶部企口上部宽度(mm)")] public double RabbetTopWidth { get { return _rabbetTopWidth; } set { _rabbetTopWidth = value; NotifyRefresh(); } }

        private double _rabbetBottomWidth = 30.0;
        [Category("6. 预制构造"), DisplayName("顶部企口下部宽度(mm)")] public double RabbetBottomWidth { get { return _rabbetBottomWidth; } set { _rabbetBottomWidth = value; NotifyRefresh(); } }

        private double _rabbetDepth = 30.0;
        [Category("6. 预制构造"), DisplayName("顶部企口深度(mm)")] public double RabbetDepth { get { return _rabbetDepth; } set { _rabbetDepth = value; NotifyRefresh(); } }

        private bool _hasBottomRabbet = false;
        [Category("6. 预制构造"), DisplayName("是否有底部企口突出(外侧)")] public bool HasBottomRabbet { get { return _hasBottomRabbet; } set { _hasBottomRabbet = value; NotifyRefresh(); } }

        private double _bottomRabbetTopWidth = 50.0;
        [Category("6. 预制构造"), DisplayName("底部企口上部宽度(mm)")] public double BottomRabbetTopWidth { get { return _bottomRabbetTopWidth; } set { _bottomRabbetTopWidth = value; NotifyRefresh(); } }

        private double _bottomRabbetBottomWidth = 30.0;
        [Category("6. 预制构造"), DisplayName("底部企口下部宽度(mm)")] public double BottomRabbetBottomWidth { get { return _bottomRabbetBottomWidth; } set { _bottomRabbetBottomWidth = value; NotifyRefresh(); } }

        private double _bottomRabbetDepth = 30.0;
        [Category("6. 预制构造"), DisplayName("底部企口高度(mm)")] public double BottomRabbetDepth { get { return _bottomRabbetDepth; } set { _bottomRabbetDepth = value; NotifyRefresh(); } }
        #endregion

        #region 7. 配筋设计
        // --- 竖向分布筋 ---
        private double _vertRebarDia = 12.0;
        [Category("7. 配筋设计"), DisplayName("竖向分布筋直径(mm)")] public double VerticalRebarDia { get { return _vertRebarDia; } set { _vertRebarDia = value; NotifyRefresh(); } }

        private double _vertRebarSpacing = 200.0;
        [Category("7. 配筋设计"), DisplayName("竖向分布筋间距(mm)")] public double VerticalRebarSpacing { get { return _vertRebarSpacing; } set { _vertRebarSpacing = value; NotifyRefresh(); } }

        // --- 水平分布筋 ---
        private double _horizRebarDia = 10.0;
        [Category("7. 配筋设计"), DisplayName("水平分布筋直径(mm)")] public double HorizontalRebarDia { get { return _horizRebarDia; } set { _horizRebarDia = value; NotifyRefresh(); } }

        private double _horizRebarSpacing = 200.0;
        [Category("7. 配筋设计"), DisplayName("水平分布筋间距(mm)")] public double HorizontalRebarSpacing { get { return _horizRebarSpacing; } set { _horizRebarSpacing = value; NotifyRefresh(); } }

        // --- 边缘构件 ---
        private double _boundaryRebarDia = 18.0;
        [Category("7. 配筋设计"), DisplayName("边缘构件纵筋直径(mm)")] public double BoundaryRebarDia { get { return _boundaryRebarDia; } set { _boundaryRebarDia = value; NotifyRefresh(); } }

        private int _boundaryRebarCount = 6;
        [Category("7. 配筋设计"), DisplayName("边缘构件纵筋根数")] public int BoundaryRebarCount { get { return _boundaryRebarCount; } set { _boundaryRebarCount = value; NotifyRefresh(); } }

        // --- 箍筋 ---
        private double _stirrupDia = 8.0;
        [Category("7. 配筋设计"), DisplayName("箍筋直径(mm)")] public double StirrupDia { get { return _stirrupDia; } set { _stirrupDia = value; NotifyRefresh(); } }

        private double _stirrupSpacing = 100.0;
        [Category("7. 配筋设计"), DisplayName("箍筋间距(mm)")] public double StirrupSpacing { get { return _stirrupSpacing; } set { _stirrupSpacing = value; NotifyRefresh(); } }
        #endregion

        public EbWallPanel() { _if3D = true; }

        public EbWallPanel(DbPt ptSt, DbPt ptEnd, double botBase, double topBase, bool notch)
        {
            _if3D = true;
            ConPts.Add(ptSt.EleCopy()); ConPts.Add(ptEnd.EleCopy());
            DbPt ptMid = GMath.GetMidPt(ptSt, ptEnd); ptMid.PtType = 3; ConPts.Add(ptMid);
            BotBaseElev = botBase; TopBaseElev = topBase; HasNotch = notch;
        }

        public List<DbPt> GetPts(double z = 0)
        {
            if (ConPts.Count < 2) return new List<DbPt>();
            DbLine cline = new DbLine(ConPts[0], ConPts[1]);
            DbLine lineL = GMath.LineOffset(cline, true, Thickness / 2.0);
            DbLine lineR = GMath.LineOffset(cline, false, Thickness / 2.0);
            List<DbPt> pts = new List<DbPt>();
            pts.Add(new DbPt(lineL.PtSt.X, lineL.PtSt.Y, z)); pts.Add(new DbPt(lineL.PtEnd.X, lineL.PtEnd.Y, z));
            pts.Add(new DbPt(lineR.PtEnd.X, lineR.PtEnd.Y, z)); pts.Add(new DbPt(lineR.PtSt.X, lineR.PtSt.Y, z));
            return pts;
        }

        private int PointInPolygon(DbPt pt, List<DbPt> poly)
        {
            for (int i = 0; i < poly.Count; i++) { DbPt p1 = poly[i]; DbPt p2 = poly[(i + 1) % poly.Count]; if (PointToLineSegmentDistance(pt, p1, p2) < 1.0) return 2; }
            int intersectCount = 0;
            for (int i = 0; i < poly.Count; i++) { DbPt p1 = poly[i]; DbPt p2 = poly[(i + 1) % poly.Count]; if (((p1.Y > pt.Y) != (p2.Y > pt.Y)) && (pt.X < (p2.X - p1.X) * (pt.Y - p1.Y) / (p2.Y - p1.Y) + p1.X)) { intersectCount++; } }
            return (intersectCount % 2 == 1) ? 1 : 0;
        }

        private double PointToLineSegmentDistance(DbPt pt, DbPt p1, DbPt p2)
        {
            double l2 = ((p1.X - p2.X) * (p1.X - p2.X)) + ((p1.Y - p2.Y) * (p1.Y - p2.Y));
            if (l2 == 0) return Math.Sqrt(((pt.X - p1.X) * (pt.X - p1.X)) + ((pt.Y - p1.Y) * (pt.Y - p1.Y)));
            double t = Math.Max(0, Math.Min(1, ((pt.X - p1.X) * (p2.X - p1.X) + (pt.Y - p1.Y) * (p2.Y - p1.Y)) / l2));
            DbPt proj = new DbPt(p1.X + t * (p2.X - p1.X), p1.Y + t * (p2.Y - p1.Y), pt.Z);
            return Math.Sqrt(((pt.X - proj.X) * (pt.X - proj.X)) + ((pt.Y - proj.Y) * (pt.Y - proj.Y)));
        }

        private DbPt GetLineIntersection(DbPt st1, DbPt ed1, DbPt st2, DbPt ed2)
        {
            double a1 = ed1.Y - st1.Y; double b1 = st1.X - ed1.X; double c1 = a1 * st1.X + b1 * st1.Y;
            double a2 = ed2.Y - st2.Y; double b2 = st2.X - ed2.X; double c2 = a2 * st2.X + b2 * st2.Y;
            double det = a1 * b2 - a2 * b1; if (Math.Abs(det) < 0.001) return null;
            double x = (b2 * c1 - b1 * c2) / det; double y = (a1 * c2 - a2 * c1) / det;
            return new DbPt(x, y, st1.Z);
        }

        public override void Activate()
        {
            try
            {
                Lines.Clear();
                if (ConPts == null || ConPts.Count < 2) throw new Exception("点位不足");
                if (GMath.Distance2D(ConPts[0], ConPts[1]) < 1.0) throw new Exception("长度过短");
                DbLine cline = new DbLine(ConPts[0], ConPts[1]);
                DbLine lineL = GMath.LineOffset(cline, true, Thickness / 2.0);
                DbLine lineR = GMath.LineOffset(cline, false, Thickness / 2.0);
                int col = 2; int styleIdx = ForceHiddenLine ? 1 : -1; double z = ConPts[0].Z;
                Lines.Add(new DbLine(new DbPt(lineL.PtSt.X, lineL.PtSt.Y, z), new DbPt(lineL.PtEnd.X, lineL.PtEnd.Y, z)) { ColorIndex = col, StyleIndex = styleIdx });
                Lines.Add(new DbLine(new DbPt(lineR.PtSt.X, lineR.PtSt.Y, z), new DbPt(lineR.PtEnd.X, lineR.PtEnd.Y, z)) { ColorIndex = col, StyleIndex = styleIdx });
                Lines.Add(new DbLine(new DbPt(lineL.PtSt.X, lineL.PtSt.Y, z), new DbPt(lineR.PtSt.X, lineR.PtSt.Y, z)) { ColorIndex = col, StyleIndex = styleIdx });
                Lines.Add(new DbLine(new DbPt(lineL.PtEnd.X, lineL.PtEnd.Y, z), new DbPt(lineR.PtEnd.X, lineR.PtEnd.Y, z)) { ColorIndex = col, StyleIndex = styleIdx });
                EleArea = new DbEleArea(this);
            }
            catch
            {
                Lines.Clear();
                if (ConPts != null && ConPts.Count > 0)
                {
                    DbPt pt0 = ConPts[0];
                    Lines.Add(new DbLine(pt0, new DbPt(pt0.X + 10, pt0.Y + 10, pt0.Z)));
                    EleArea = new DbEleArea(Lines);
                }
                else
                {
                    Lines.Add(new DbLine(new DbPt(0, 0, 0), new DbPt(10, 10, 0)));
                    EleArea = new DbEleArea(Lines);
                }
            }
        }

        public override void FindCutReleEle(List<DbElement> cutReleEles, DbEleArea oldArea, View view = null)
        {
            var allEles = GetDocument().GetElements();
            if (allEles == null) return;
            foreach (DbElement ele in allEles)
            {
                if (ele is EbWallPanel || ele is EbWallHole)
                {
                    if (ele.EleArea == null) continue;
                    if (this.EleArea.IfCross(ele.EleArea) || oldArea.IfCross(ele.EleArea))
                    {
                        if (!cutReleEles.Contains(ele)) cutReleEles.Add(ele);
                    }
                }
            }
        }

        public override void EleCut()
        {
            Document doc = this.GetDocument();
            if (doc == null) return;
            var eleCutEles = doc.GetElements();
            if (eleCutEles == null) return;

            List<EbWallPanel> releEles = new List<EbWallPanel>();
            List<EbWallHole> holeEles = new List<EbWallHole>();
            DbLine cline = new DbLine(ConPts[0], ConPts[1]);

            foreach (DbElement ele in eleCutEles)
            {
                if (ele.EleArea == null) continue;
                if (this.EleArea.IfCross(ele.EleArea) && this.UniqueId != ele.UniqueId)
                {
                    if (ele is EbWallPanel demoWall) releEles.Add(demoWall);
                    else if (ele is EbWallHole hole) holeEles.Add(hole);
                }
            }

            double z = ConPts[0].Z;
            DbLine lineL = GMath.LineOffset(cline, true, Thickness / 2.0);
            DbLine lineR = GMath.LineOffset(cline, false, Thickness / 2.0);

            List<Tuple<DbPt, DbPt, string>> taggedLines = new List<Tuple<DbPt, DbPt, string>> {
                new Tuple<DbPt, DbPt, string>(new DbPt(lineL.PtSt.X, lineL.PtSt.Y, z), new DbPt(lineL.PtEnd.X, lineL.PtEnd.Y, z), "Side"),
                new Tuple<DbPt, DbPt, string>(new DbPt(lineR.PtSt.X, lineR.PtSt.Y, z), new DbPt(lineR.PtEnd.X, lineR.PtEnd.Y, z), "Side"),
                new Tuple<DbPt, DbPt, string>(new DbPt(lineL.PtSt.X, lineL.PtSt.Y, z), new DbPt(lineR.PtSt.X, lineR.PtSt.Y, z), "End"),
                new Tuple<DbPt, DbPt, string>(new DbPt(lineL.PtEnd.X, lineL.PtEnd.Y, z), new DbPt(lineR.PtEnd.X, lineR.PtEnd.Y, z), "End")
            };

            Lines.Clear(); int col = 2; int styleIdx = ForceHiddenLine ? 1 : -1;

            foreach (var tLine in taggedLines)
            {
                DbPt stPt = tLine.Item1; DbPt edPt = tLine.Item2; string tag = tLine.Item3;
                List<double> cutParams = new List<double> { 0.0, 1.0 };

                Action<List<DbPt>> FindIntersections = (poly) => {
                    for (int k = 0; k < poly.Count; k++)
                    {
                        DbPt inter = GetLineIntersection(stPt, edPt, poly[k], poly[(k + 1) % poly.Count]);
                        if (inter != null)
                        {
                            double dxInner = edPt.X - stPt.X; double dyInner = edPt.Y - stPt.Y; double lenSq = dxInner * dxInner + dyInner * dyInner;
                            if (lenSq > 0.0001) { double t = ((inter.X - stPt.X) * dxInner + (inter.Y - stPt.Y) * dyInner) / lenSq; if (t > 0.001 && t < 0.999) cutParams.Add(t); }
                        }
                    }
                };
                foreach (EbWallPanel otherWall in releEles) FindIntersections(otherWall.GetPts(z));
                foreach (EbWallHole hole in holeEles) FindIntersections(hole.GetCutPts2D(z));
                cutParams.Sort();
                for (int i = 0; i < cutParams.Count - 1; i++)
                {
                    double tMid = (cutParams[i] + cutParams[i + 1]) / 2.0;
                    DbPt midPt = new DbPt(stPt.X + (edPt.X - stPt.X) * tMid, stPt.Y + (edPt.Y - stPt.Y) * tMid, z);
                    bool isHidden = false;
                    foreach (EbWallHole hole in holeEles) { int rel = PointInPolygon(midPt, hole.GetCutPts2D(z)); if (rel == 1 || rel == 2) { isHidden = true; break; } }
                    if (!isHidden) { foreach (EbWallPanel otherWall in releEles) { int rel = PointInPolygon(midPt, otherWall.GetPts(z)); if (rel == 1) { isHidden = true; break; } if (rel == 2 && tag == "End") { isHidden = true; break; } } }
                    if (!isHidden)
                    {
                        DbPt pS = new DbPt(stPt.X + (edPt.X - stPt.X) * cutParams[i], stPt.Y + (edPt.Y - stPt.Y) * cutParams[i], z);
                        DbPt pE = new DbPt(stPt.X + (edPt.X - stPt.X) * cutParams[i + 1], stPt.Y + (edPt.Y - stPt.Y) * cutParams[i + 1], z);
                        Lines.Add(new DbLine(pS, pE) { ColorIndex = col, StyleIndex = styleIdx });
                    }
                }
            }
            CalSolid2D();

            // 3D 布尔切割：对洞口进行循环减法
            if (this._solid != null && holeEles.Count > 0)
            {
                foreach (EbWallHole hole in holeEles)
                {
                    Solid cutSolid = hole.GetCutSolid3D();
                    if (cutSolid == null || cutSolid.IsEmpty()) continue;
                    try
                    {
                        Solid res = TDMath.GetSubSolid(this._solid, cutSolid);
                        if (res != null && !res.IsEmpty())
                        {
                            this._solid = res;
                            this._solid.id = this.UniqueId;
                            this._solid.ele = this;
                        }
                    }
                    catch { }
                }
            }
        }

        public override void ProLoaded()
        {
            base.ProLoaded();
            this._solid = null;
            if (ConPts != null && ConPts.Count == 2)
            {
                DbPt ptMid = GMath.GetMidPt(ConPts[0], ConPts[1]);
                ptMid.PtType = 3;
                ConPts.Add(ptMid);
            }
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 2) return;
            DbPt p1 = ConPts[0]; DbPt p2 = ConPts[1];
            double dx = p2.X - p1.X; double dy = p2.Y - p1.Y; double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1.0) return;

            DbPt dir = new DbPt(dx / len, dy / len, 0); DbPt norm = new DbPt(-dy / len, dx / len, 0);
            double wL = Thickness / 2.0; double wR = -Thickness / 2.0;
            double actualZ_Bot = BotBaseElev + BotStartOffset; double actualZ_Top = TopBaseElev + TopStartOffset;
            double topZ = actualZ_Top; if (HasParapetWall) topZ += ParapetWallHeight;

            List<DbPt> profilePts = new List<DbPt>();
            if (NotchSide == NotchSideType.右侧)
            {
                profilePts.Add(CPt(p1, norm, wR, actualZ_Bot, dir, 0));
                if (HasNotch) { profilePts.Add(CPt(p1, norm, wR, actualZ_Top - LapDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wR + LapWidth, actualZ_Top - LapDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wR + LapWidth, topZ, dir, 0)); } else profilePts.Add(CPt(p1, norm, wR, topZ, dir, 0));
                if (HasRabbet) { profilePts.Add(CPt(p1, norm, wL - RabbetTopWidth, topZ, dir, 0)); profilePts.Add(CPt(p1, norm, wL - RabbetBottomWidth, topZ - RabbetDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wL, topZ - RabbetDepth, dir, 0)); } else profilePts.Add(CPt(p1, norm, wL, topZ, dir, 0));
                if (HasBottomRabbet) { profilePts.Add(CPt(p1, norm, wL, actualZ_Bot - BottomRabbetDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wL - BottomRabbetBottomWidth, actualZ_Bot - BottomRabbetDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wL - BottomRabbetTopWidth, actualZ_Bot, dir, 0)); } else profilePts.Add(CPt(p1, norm, wL, actualZ_Bot, dir, 0));
            }
            else
            {
                if (HasBottomRabbet) { profilePts.Add(CPt(p1, norm, wR + BottomRabbetTopWidth, actualZ_Bot, dir, 0)); profilePts.Add(CPt(p1, norm, wR + BottomRabbetBottomWidth, actualZ_Bot - BottomRabbetDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wR, actualZ_Bot - BottomRabbetDepth, dir, 0)); } else profilePts.Add(CPt(p1, norm, wR, actualZ_Bot, dir, 0));
                if (HasRabbet) { profilePts.Add(CPt(p1, norm, wR, topZ - RabbetDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wR + RabbetBottomWidth, topZ - RabbetDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wR + RabbetTopWidth, topZ, dir, 0)); } else profilePts.Add(CPt(p1, norm, wR, topZ, dir, 0));
                if (HasNotch) { profilePts.Add(CPt(p1, norm, wL - LapWidth, topZ, dir, 0)); profilePts.Add(CPt(p1, norm, wL - LapWidth, actualZ_Top - LapDepth, dir, 0)); profilePts.Add(CPt(p1, norm, wL, actualZ_Top - LapDepth, dir, 0)); } else profilePts.Add(CPt(p1, norm, wL, topZ, dir, 0));
                profilePts.Add(CPt(p1, norm, wL, actualZ_Bot, dir, 0));
            }

            Solid tempSolid = new Solid(profilePts, len, dir);
            // 提前赋底保命：无论后续布尔运算是否成功，三维实体已存在
            this._solid = tempSolid;
            if (this._solid != null) { this._solid.id = UniqueId; this._solid.ele = this; }

            Document doc = this.GetDocument();

            if (doc != null)
            {
                try
                {
                if (this.EleArea == null) this.Activate();

                List<DbElement> globalCutters = new List<DbElement>();
                var allDocEles = doc.GetElements();
                if (allDocEles != null) globalCutters.AddRange(allDocEles);
                globalCutters.AddRange(CommandTempCutters);

                if (this._view != null && !FastRefreshMode)
                {
                var allViews = doc.GetViews(ViewFilter.FloorView);
                if (allViews != null)
                {
                    foreach (var v in allViews)
                    {
                        if (v.UniqueId != this._view.UniqueId)
                        {
                            View actualView = doc.GetViewByUniqueId(v.UniqueId);
                            if (actualView != null)
                            {
                                foreach (DbElement ele in doc.GetElements(actualView))
                                {
                                    if (ele is EbStraightPlate || ele is EbVerticalLPlate || ele is EbLShapedPlate || ele is EbCoverPlate)
                                    {
                                        if (ele.ConPts != null && ele.ConPts.Count > 0)
                                        {
                                            double distX = Math.Abs(this.ConPts[0].X - ele.ConPts[0].X);
                                            double distY = Math.Abs(this.ConPts[0].Y - ele.ConPts[0].Y);
                                            double wl = this.WallLength;
                                            if (distX < wl + 1000 && distY < wl + 1000)
                                            {
                                                globalCutters.Add(ele);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                } // FastRefreshMode

                double safeDist = this.WallLength + 2000.0;

                foreach (DbElement ele in globalCutters)
                {
                    try
                    {
                        if (ele == null) continue;
                        if (ele.ConPts == null || ele.ConPts.Count == 0) continue;
                        if (GMath.Distance2D(this.ConPts[0], ele.ConPts[0]) > safeDist) continue;

                        if (ele.EleArea == null) ele.Activate();

                        bool isCross = false;
                        if (this.EleArea != null && ele.EleArea != null)
                        {
                            isCross = this.EleArea.IfCross(ele.EleArea);
                            if (!isCross && (ele is EbStraightPlate || ele is EbVerticalLPlate || ele is EbLShapedPlate || ele is EbCoverPlate))
                            {
                                if (GMath.Distance2D(this.ConPts[0], ele.ConPts[0]) < safeDist)
                                    isCross = true;
                            }
                        }
                        // 洞口距离强制兜底：无视包围盒精度，只要在附近就强制执行布尔切割
                        if (!isCross && ele is EbWallHole)
                        {
                            if (GMath.Distance2D(this.ConPts[0], ele.ConPts[0]) < safeDist)
                                isCross = true;
                        }

                        if (isCross)
                        {
                            List<Solid> cutters = new List<Solid>();
                            if (ele is EbWallHole hole) { Solid hSolid = hole.GetCutSolid3D(); if (hSolid != null) cutters.Add(hSolid); }
                            else if (ele is EbStraightPlate plate) cutters.AddRange(plate.GetCutSolids3D());
                            else if (ele is EbLShapedPlate lPlate) cutters.AddRange(lPlate.GetCutSolids3D());
                            else if (ele is EbVerticalLPlate vlp) cutters.AddRange(vlp.GetCutSolids3D());
                            else if (ele is EbCoverPlate cp) cutters.AddRange(cp.GetCutSolids3D());

                            if (cutters.Count > 0 && this._solid != null)
                            {
                                foreach (Solid cutter in cutters)
                                {
                                    if (cutter != null && !cutter.IsEmpty())
                                    {
                                        Solid res = TDMath.GetSubSolid(this._solid, cutter);
                                        if (res != null && !res.IsEmpty()) { this._solid = res; this._solid.id = this.UniqueId; this._solid.ele = this; }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
                }
                catch { }
            }
        }

        private DbPt CPt(DbPt basePt, DbPt norm, double normOffset, double z, DbPt dir, double dirOffset) { return new DbPt(basePt.X + dir.X * dirOffset + norm.X * normOffset, basePt.Y + dir.Y * dirOffset + norm.Y * normOffset, z); }

        #region 基础交互操作保留 (完整无省略)
        public override void EleMove_s(double X, double Y) { if (ConPts[2].Status == 1) { foreach (DbPt pt in ConPts) { pt.MoveSelf(X, Y); } } else { if (ConPts[0].Status == 1) { ConPts[0].MoveSelf(X, Y); } if (ConPts[1].Status == 1) { ConPts[1].MoveSelf(X, Y); } ConPts[2].X = (ConPts[0].X + ConPts[1].X) / 2; ConPts[2].Y = (ConPts[0].Y + ConPts[1].Y) / 2; } Activate(); }
        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z) { if (ConPts[2].Status == 1) { foreach (DbPt pt in ConPts) { pt.MoveSelf(X, Y, Z); } } else { if (ConPts[0].Status == 1) { ConPts[0].MoveSelf(X, Y, Z); } if (ConPts[1].Status == 1) { ConPts[1].MoveSelf(X, Y, Z); } ConPts[2].X = (ConPts[0].X + ConPts[1].X) / 2; ConPts[2].Y = (ConPts[0].Y + ConPts[1].Y) / 2; ConPts[2].Z = (ConPts[0].Z + ConPts[1].Z) / 2; } Activate(); }
        public override Db IfCrossRec(DbRec rec) { Db db = base.IfCrossRec(rec); if (db == null && ConPts.Count >= 2) { DbLine cline = new DbLine(ConPts[0], ConPts[1]); if (GMath.IfCross(rec, cline)) { db = cline; } } return db; }
        public override Db IfCrossRec_r(DbRec rec) { Db db = base.IfCrossRec_r(rec); if (db == null && ConPts.Count >= 2) { DbLine cline = new DbLine(ConPts[0], ConPts[1]); if (GMath.IfCross(rec, cline, true)) { db = cline; } } return db; }
        public override DbElement EleOffset(double dis, DbPt CurPt) { if (ConPts.Count < 2) return null; DbLine cline = new DbLine(ConPts[0], ConPts[1]); DbLine newLine = GFunc.LineOffset(cline, dis, CurPt); EbWallPanel wallPanel = new EbWallPanel(newLine.PtSt, newLine.PtEnd, this.BotBaseElev, this.TopBaseElev, this.HasNotch); wallPanel.Thickness = this.Thickness; wallPanel.Activate(); return wallPanel; }
        public override bool EleCutWithElesByPt(List<DbElement> eles, DbPt pt) { if (ConPts.Count < 2) return false; DbLine theLine = new DbLine(ConPts[0], ConPts[1]); List<DbLine> eleLines = new List<DbLine>(); List<DbCircle> eleCircles = new List<DbCircle>(); foreach (DbElement ele in eles) { if (ele is EbWallPanel) { eleLines.Add(new DbLine(ele.ConPts[0], ele.ConPts[ele.ConPts.Count - 2])); } else { if (ele.Lines.Count > 0) { eleLines.AddRange(ele.Lines); } if (ele.Circles.Count > 0) { eleCircles.AddRange(ele.Circles); } } } List<DbLine> cutlines = GFunc.CutLine(pt, theLine, eleLines, eleCircles); if (cutlines == null) return false; if (cutlines.Count == 1) { this.SetConPtAt(0, cutlines[0].PtSt); this.SetConPtAt(1, cutlines[0].PtEnd); this.SetConPtAt(2, GMath.GetMidPt(cutlines[0].PtSt, cutlines[0].PtEnd)); return true; } else if (cutlines.Count > 1) { this.SetConPtAt(0, cutlines[0].PtSt); this.SetConPtAt(1, cutlines[0].PtEnd); this.SetConPtAt(2, GMath.GetMidPt(cutlines[0].PtSt, cutlines[0].PtEnd)); for (int i = 1; i < cutlines.Count; i++) { EbWallPanel wallPanel = new EbWallPanel(cutlines[i].PtSt, cutlines[i].PtEnd, this.BotBaseElev, this.TopBaseElev, this.HasNotch); wallPanel.Thickness = this.Thickness; GetDocument().AddElement(wallPanel, this._view); } return true; } return false; }
        public override bool EleCutWithElesByRec(List<DbElement> eles, DbRec rec) { if (ConPts.Count < 2) return false; DbLine theLine = new DbLine(ConPts[0], ConPts[1]); List<DbLine> eleLines = new List<DbLine>(); List<DbCircle> eleCircles = new List<DbCircle>(); foreach (DbElement ele in eles) { if (ele is EbWallPanel) { eleLines.Add(new DbLine(ele.ConPts[0], ele.ConPts[ele.ConPts.Count - 2])); } else { if (ele.Lines.Count > 0) { eleLines.AddRange(ele.Lines); } if (ele.Circles.Count > 0) { eleCircles.AddRange(ele.Circles); } } } List<DbLine> cutlines = GFunc.CutLineByRec(rec, theLine, eleLines, eleCircles); if (cutlines == null) return false; if (cutlines.Count == 1) { this.SetConPtAt(0, cutlines[0].PtSt); this.SetConPtAt(1, cutlines[0].PtEnd); this.SetConPtAt(2, GMath.GetMidPt(cutlines[0].PtSt, cutlines[0].PtEnd)); return true; } else if (cutlines.Count > 1) { this.SetConPtAt(0, cutlines[0].PtSt); this.SetConPtAt(1, cutlines[0].PtEnd); this.SetConPtAt(2, GMath.GetMidPt(cutlines[0].PtSt, cutlines[0].PtEnd)); for (int i = 1; i < cutlines.Count; i++) { EbWallPanel wallPanel = new EbWallPanel(cutlines[i].PtSt, cutlines[i].PtEnd, this.BotBaseElev, this.TopBaseElev, this.HasNotch); wallPanel.Thickness = this.Thickness; GetDocument().AddElement(wallPanel, this._view); } return true; } return false; }
        public override bool EleExtendWithElesByPt(List<DbElement> eles, DbPt pt) { if (ConPts.Count < 2) return false; DbLine theLine = new DbLine(ConPts[0], ConPts[1]); List<DbLine> eleLines = new List<DbLine>(); List<DbCircle> eleCircles = new List<DbCircle>(); foreach (DbElement ele in eles) { if (ele is EbWallPanel) { eleLines.Add(new DbLine(ele.ConPts[0], ele.ConPts[ele.ConPts.Count - 2])); } else { if (ele.Lines.Count > 0) { eleLines.AddRange(ele.Lines); } if (ele.Circles.Count > 0) { eleCircles.AddRange(ele.Circles); } } } DbLine targetLine = GFunc.ExtendLineByPt(theLine, pt, eleLines, eleCircles); if (targetLine == null) return false; this.SetConPtAt(0, targetLine.PtSt); this.SetConPtAt(1, targetLine.PtEnd); this.SetConPtAt(2, GMath.GetMidPt(targetLine.PtSt, targetLine.PtEnd)); return true; }
        public override bool EleExtendWithElesByRec(List<DbElement> eles, DbRec rec) { if (ConPts.Count < 2) return false; DbLine theLine = new DbLine(ConPts[0], ConPts[1]); List<DbLine> eleLines = new List<DbLine>(); List<DbCircle> eleCircles = new List<DbCircle>(); foreach (DbElement ele in eles) { if (ele is EbWallPanel) { eleLines.Add(new DbLine(ele.ConPts[0], ele.ConPts[ele.ConPts.Count - 2])); } else { if (ele.Lines.Count > 0) { eleLines.AddRange(ele.Lines); } if (ele.Circles.Count > 0) { eleCircles.AddRange(ele.Circles); } } } DbLine targetLine = GFunc.ExtendLineByRec(theLine, rec, eleLines, eleCircles); if (targetLine == null) return false; this.SetConPtAt(0, targetLine.PtSt); this.SetConPtAt(1, targetLine.PtEnd); this.SetConPtAt(2, GMath.GetMidPt(targetLine.PtSt, targetLine.PtEnd)); return true; }
        public override bool EleFilletWithEle(DbPt thisPt, DbElement ele, DbPt pt, double rad = 0) { if (!(ele is EbWallPanel)) return false; DbLine thisLine = new DbLine(ConPts[0], ConPts[1]); DbLine otherLine = new DbLine(ele.ConPts[0], ele.ConPts[ele.ConPts.Count - 2]); GFunc.TwoLineFillet(ref thisLine, ref otherLine, thisPt, pt); this.SetConPtAt(0, thisLine.PtSt); this.SetConPtAt(1, thisLine.PtEnd); this.SetConPtAt(2, GMath.GetMidPt(thisLine.PtSt, thisLine.PtEnd)); ele.SetConPtAt(0, otherLine.PtSt); ele.SetConPtAt(1, otherLine.PtEnd); ele.SetConPtAt(2, GMath.GetMidPt(otherLine.PtSt, otherLine.PtEnd)); return true; }
        public override bool EleMergeWithEle(DbElement ele) { if (!(ele is EbWallPanel) || ConPts.Count < 2 || ele.ConPts.Count < 2) return false; List<DbLine> lines = new List<DbLine>(); lines.Add(new DbLine(ConPts[0], ConPts[1])); lines.Add(new DbLine(ele.ConPts[0], ele.ConPts[ele.ConPts.Count - 2])); GMath.LineMergeAll(lines); if (lines.Count == 1) { this.SetConPtAt(0, lines[0].PtSt); this.SetConPtAt(1, lines[0].PtEnd); this.SetConPtAt(2, GMath.GetMidPt(lines[0].PtSt, lines[0].PtEnd)); GetDocument().RemoveElement(ele); return true; } return false; }
        public override bool EleBreakWithPt(DbPt pt1, DbPt pt2) { if (ConPts.Count < 2) return false; DbLine cline = new DbLine(ConPts[0], ConPts[1]); DbPt ft1 = GMath.FootPt(cline.PtSt, cline.PtEnd, pt1); DbPt ft2 = GMath.FootPt(cline.PtSt, cline.PtEnd, pt2); DbPt ptEnd = ConPts[1].EleCopy(); if (GMath.Distance2D(ConPts[0], ft1) <= GMath.Distance2D(ConPts[0], ft2)) { this.SetConPtAt(0, ConPts[0]); this.SetConPtAt(1, ft1); this.SetConPtAt(2, GMath.GetMidPt(ConPts[0], ft1)); EbWallPanel wallPanel = new EbWallPanel(ft2, ptEnd, this.BotBaseElev, this.TopBaseElev, this.HasNotch); wallPanel.Thickness = this.Thickness; GetDocument().AddElement(wallPanel, this._view); } else { this.SetConPtAt(0, ConPts[0]); this.SetConPtAt(1, ft2); this.SetConPtAt(2, GMath.GetMidPt(ConPts[0], ft2)); EbWallPanel wallPanel = new EbWallPanel(ft1, ptEnd, this.BotBaseElev, this.TopBaseElev, this.HasNotch); wallPanel.Thickness = this.Thickness; GetDocument().AddElement(wallPanel, this._view); } return true; }

        public override DbElement EleCopy(bool changeUid = false) { EbWallPanel ele = new EbWallPanel(); PubCopy(ele); ele.ForceHiddenLine = this.ForceHiddenLine; ele.HideHatch = this.HideHatch; ele.IsPrefab = this.IsPrefab; ele.MaterialStrength = this.MaterialStrength; ele.WallCategory = this.WallCategory; ele.TopBaseElev = this.TopBaseElev; ele.TopStartOffset = this.TopStartOffset; ele.TopEndOffset = this.TopEndOffset; ele.BotBaseElev = this.BotBaseElev; ele.BotStartOffset = this.BotStartOffset; ele.BotEndOffset = this.BotEndOffset; ele.SeismicGrade = this.SeismicGrade; ele.Thickness = this.Thickness; ele.EditBoundary = this.EditBoundary; ele.Transparency = this.Transparency; ele.HasNotch = this.HasNotch; ele.NotchSide = this.NotchSide; ele.LapWidth = this.LapWidth; ele.LapDepth = this.LapDepth; ele.HasParapetWall = this.HasParapetWall; ele.ParapetWallHeight = this.ParapetWallHeight; ele.HasRabbet = this.HasRabbet; ele.RabbetTopWidth = this.RabbetTopWidth; ele.RabbetBottomWidth = this.RabbetBottomWidth; ele.RabbetDepth = this.RabbetDepth; ele.HasBottomRabbet = this.HasBottomRabbet; ele.BottomRabbetTopWidth = this.BottomRabbetTopWidth; ele.BottomRabbetBottomWidth = this.BottomRabbetBottomWidth; ele.BottomRabbetDepth = this.BottomRabbetDepth; ele.VerticalRebarDia = this.VerticalRebarDia; ele.VerticalRebarSpacing = this.VerticalRebarSpacing; ele.HorizontalRebarDia = this.HorizontalRebarDia; ele.HorizontalRebarSpacing = this.HorizontalRebarSpacing; ele.BoundaryRebarDia = this.BoundaryRebarDia; ele.BoundaryRebarCount = this.BoundaryRebarCount; ele.StirrupDia = this.StirrupDia; ele.StirrupSpacing = this.StirrupSpacing; if (changeUid) ele.UniqueId = Guid.NewGuid().ToString(); return ele; }
        public override void EleTips(out string str1, out string str2) { str1 = "装配式墙板"; str2 = $"L:{Math.Round(WallLength)} H:{WallHeight} 厚:{Thickness}"; }
        #endregion

        // 完美恢复您的序列化
        public override void DataSave(BinaryWriter binaryWriter) { binaryWriter.Write(Version); binaryWriter.Write(ForceHiddenLine); binaryWriter.Write(HideHatch); binaryWriter.Write(IsPrefab); binaryWriter.Write((int)MaterialStrength); binaryWriter.Write((int)WallCategory); binaryWriter.Write(TopBaseElev); binaryWriter.Write(TopStartOffset); binaryWriter.Write(TopEndOffset); binaryWriter.Write(BotBaseElev); binaryWriter.Write(BotStartOffset); binaryWriter.Write(BotEndOffset); binaryWriter.Write(SeismicGrade); binaryWriter.Write(Thickness); binaryWriter.Write(EditBoundary); binaryWriter.Write(Transparency); binaryWriter.Write(HasNotch); binaryWriter.Write((int)NotchSide); binaryWriter.Write(LapWidth); binaryWriter.Write(LapDepth); binaryWriter.Write(HasParapetWall); binaryWriter.Write(ParapetWallHeight); binaryWriter.Write(HasRabbet); binaryWriter.Write(RabbetTopWidth); binaryWriter.Write(RabbetBottomWidth); binaryWriter.Write(RabbetDepth); binaryWriter.Write(HasBottomRabbet); binaryWriter.Write(BottomRabbetTopWidth); binaryWriter.Write(BottomRabbetBottomWidth); binaryWriter.Write(BottomRabbetDepth); binaryWriter.Write(VerticalRebarDia); binaryWriter.Write(VerticalRebarSpacing); binaryWriter.Write(HorizontalRebarDia); binaryWriter.Write(HorizontalRebarSpacing); binaryWriter.Write(BoundaryRebarDia); binaryWriter.Write(BoundaryRebarCount); binaryWriter.Write(StirrupDia); binaryWriter.Write(StirrupSpacing); }
        public override void DataLoad(BinaryReader binaryReader)
        {
            this._solid = null;
            int verNum = binaryReader.ReadInt32();
            if (verNum >= 1) { _forceHiddenLine = binaryReader.ReadBoolean(); _hideHatch = binaryReader.ReadBoolean(); _isPrefab = binaryReader.ReadBoolean(); _materialStrength = (ConcreteStrength)binaryReader.ReadInt32(); _wallCategory = (WallCategoryType)binaryReader.ReadInt32(); _topBaseElev = binaryReader.ReadDouble(); _topStartOffset = binaryReader.ReadDouble(); _topEndOffset = binaryReader.ReadDouble(); _botBaseElev = binaryReader.ReadDouble(); _botStartOffset = binaryReader.ReadDouble(); _botEndOffset = binaryReader.ReadDouble(); _seismicGrade = binaryReader.ReadInt32(); _thickness = binaryReader.ReadDouble(); _editBoundary = binaryReader.ReadBoolean(); _transparency = binaryReader.ReadDouble(); _hasNotch = binaryReader.ReadBoolean(); _notchSide = (NotchSideType)binaryReader.ReadInt32(); _lapWidth = binaryReader.ReadDouble(); _lapDepth = binaryReader.ReadDouble(); _hasParapetWall = binaryReader.ReadBoolean(); _parapetWallHeight = binaryReader.ReadDouble(); _hasRabbet = binaryReader.ReadBoolean(); _rabbetTopWidth = binaryReader.ReadDouble(); _rabbetBottomWidth = binaryReader.ReadDouble(); _rabbetDepth = binaryReader.ReadDouble(); if (verNum >= 2) { _hasBottomRabbet = binaryReader.ReadBoolean(); _bottomRabbetTopWidth = binaryReader.ReadDouble(); _bottomRabbetBottomWidth = binaryReader.ReadDouble(); _bottomRabbetDepth = binaryReader.ReadDouble(); } else { _hasBottomRabbet = false; _bottomRabbetTopWidth = 50.0; _bottomRabbetBottomWidth = 30.0; _bottomRabbetDepth = 30.0; } }
            if (verNum >= 3) { _vertRebarDia = binaryReader.ReadDouble(); _vertRebarSpacing = binaryReader.ReadDouble(); _horizRebarDia = binaryReader.ReadDouble(); _horizRebarSpacing = binaryReader.ReadDouble(); _boundaryRebarDia = binaryReader.ReadDouble(); _boundaryRebarCount = binaryReader.ReadInt32(); _stirrupDia = binaryReader.ReadDouble(); _stirrupSpacing = binaryReader.ReadDouble(); }
            _if3D = true;
        }
    }
}