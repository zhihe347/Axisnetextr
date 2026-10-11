using EB3DDB;
using EB3DMath;
using EBAPI.Core;
using EBAPI.Elements;
using EBAPI.Enums;
using GuiDB;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;

namespace Axisnetextr
{
    [Serializable]
    [DbElementAttribute("竖向L型夹板", MajorType.Str, "默认", true)]
    public class EbVerticalLPlate : ApiElement
    {
        private static System.Reflection.MethodInfo _cachedApplySlabPlateCut;
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 10; } }

        [Browsable(false)] public bool IsInitializing { get; set; } = false;
        [Browsable(false)] public bool LightweightMode { get; set; } = false;
        [Browsable(false)] public string LayoutSourceWallUid { get; set; } = "";
        [Browsable(false)] public string LayoutUpperWallUid { get; set; } = "";
        [Browsable(false)] public string LayoutSignature { get; set; } = "";
        [Browsable(false)] public string LayoutAssemblyId { get; set; } = "";
        [Browsable(false)] public string ConnectionRole { get; set; } = "lplate";

        private void NotifyRefresh()
        {
            if (IsInitializing) return;

            if (ConPts != null && ConPts.Count >= 4)
            {
                Activate(); CalSolid();
                Document doc = this.GetDocument();
                if (doc != null)
                {
                    try
                    {
                        var allViews = doc.GetViews(ViewFilter.FloorView);
                        List<DbElement> globalEles = new List<DbElement>();
                        globalEles.AddRange(doc.GetElements(this._view));
                        if (allViews != null)
                        {
                            foreach (var v in allViews)
                            {
                                if (v.UniqueId != this._view.UniqueId)
                                {
                                    View actualView = doc.GetViewByUniqueId(v.UniqueId);
                                    if (actualView != null) globalEles.AddRange(doc.GetElements(actualView));
                                }
                            }
                        }
                        foreach (DbElement ele in globalEles)
                        {
                            if (this.EleArea != null && ele.EleArea != null && this.EleArea.IfCross(ele.EleArea))
                            {
                                if (ele is EbWallPanel wall) { wall.Activate(); wall.ElePreCut(); wall.EleCut(); wall.CalSolid(); }
                                if (ele.GetType().Name == "EbSlab")
                                {
                                    ele.Activate(); ele.CalSolid();
                                    if (_cachedApplySlabPlateCut == null) _cachedApplySlabPlateCut = ele.GetType().GetMethod("ApplySlabPlateCut");
                                    var m = _cachedApplySlabPlateCut;
                                    if (m != null) m.Invoke(ele, null);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        #region 参数定义
        private double _plateWidth = 190.0, _wallLeg = 200.0, _slabLeg = 200.0, _thick = 6.0;
        private double _boltDia = 20.0, _edgeDist = 50.0, _gExt = 20.0, _gDepth = 20.0, _holeD = 500.0;

        [Category("1. 尺寸"), DisplayName("1.沿缝宽(mm)")] public double PlateWidth { get { return _plateWidth; } set { _plateWidth = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("2.墙面肢长(mm)")] public double WallLegLength { get { return _wallLeg; } set { _wallLeg = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("3.楼板肢长(mm)")] public double SlabLegLength { get { return _slabLeg; } set { _slabLeg = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("4.钢板厚度(mm)")] public double PlateThickness { get { return _thick; } set { _thick = value; NotifyRefresh(); } }
        [Category("2. 螺栓"), DisplayName("1.孔洞直径(mm)")] public double BoltDiameter { get { return _boltDia; } set { _boltDia = value; NotifyRefresh(); } }
        [Category("2. 螺栓"), DisplayName("2.边缘退距(mm)")] public double EdgeDist { get { return _edgeDist; } set { _edgeDist = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("1.外延宽(mm)")] public double GrooveExt { get { return _gExt; } set { _gExt = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("2.凹槽深度(mm)")] public double GrooveDepth { get { return _gDepth; } set { _gDepth = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("3.切削深度(mm)")] public double BoltHoleDepth { get { return _holeD; } set { _holeD = value; NotifyRefresh(); } }

        [Category("3. 构造"), DisplayName("是否为平垫板")] public bool IsFlatPad { get; set; } = false;
        [Browsable(false)] public bool Suppress2D { get; set; } = false;
        #endregion

        public EbVerticalLPlate() { _if3D = true; this.ColorIndex = 4; }
        public EbVerticalLPlate(DbPt corner, DbPt dir, DbPt nWall, DbPt nSlab) : this(corner, dir, nWall, nSlab, false) { }
        public EbVerticalLPlate(DbPt corner, DbPt dir, DbPt nWall, DbPt nSlab, bool previewOnly)
        {
            _if3D = true; if (!previewOnly) this.ColorIndex = 4;
            ConPts.Add(corner.EleCopy()); ConPts.Add(dir.EleCopy()); ConPts.Add(nWall.EleCopy()); ConPts.Add(nSlab.EleCopy());
        }

        private DbPt Normalize(DbPt p) { double l = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z); return l < 0.001 ? new DbPt(1, 0, 0) : new DbPt(p.X / l, p.Y / l, p.Z / l); }

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 4) return;
            if (Suppress2D) { EleArea = new DbEleArea(this); return; }

            DbPt C = ConPts[0];
            DbPt dir = Normalize(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nW = Normalize(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z));
            DbPt vS = new DbPt(-nW.X, -nW.Y, -nW.Z);

            // --- 钢板本体轮廓（仅楼板肢，对标EbSlabPlate ColorIndex=4）---
            double halfW = PlateWidth / 2.0;
            DbPt b1 = new DbPt(C.X + dir.X * halfW, C.Y + dir.Y * halfW, C.Z);
            DbPt b2 = new DbPt(C.X - dir.X * halfW, C.Y - dir.Y * halfW, C.Z);
            DbPt b3 = new DbPt(b2.X + vS.X * SlabLegLength, b2.Y + vS.Y * SlabLegLength, C.Z);
            DbPt b4 = new DbPt(b1.X + vS.X * SlabLegLength, b1.Y + vS.Y * SlabLegLength, C.Z);

            Lines.Add(new DbLine(b1, b2) { ColorIndex = 4 });
            Lines.Add(new DbLine(b2, b3) { ColorIndex = 4 });
            Lines.Add(new DbLine(b3, b4) { ColorIndex = 4 });
            Lines.Add(new DbLine(b4, b1) { ColorIndex = 4 });

            // --- 凹槽轮廓（对标EbSlabPlate ColorIndex=3）---
            double gHalfW = halfW + GrooveExt;
            double gLen = SlabLegLength + GrooveExt;
            DbPt g1 = new DbPt(C.X + dir.X * gHalfW, C.Y + dir.Y * gHalfW, C.Z);
            DbPt g2 = new DbPt(C.X - dir.X * gHalfW, C.Y - dir.Y * gHalfW, C.Z);
            DbPt g3 = new DbPt(g2.X + vS.X * gLen, g2.Y + vS.Y * gLen, C.Z);
            DbPt g4 = new DbPt(g1.X + vS.X * gLen, g1.Y + vS.Y * gLen, C.Z);

            Lines.Add(new DbLine(g1, g2) { ColorIndex = 3 });
            Lines.Add(new DbLine(g2, g3) { ColorIndex = 3 });
            Lines.Add(new DbLine(g3, g4) { ColorIndex = 3 });
            Lines.Add(new DbLine(g4, g1) { ColorIndex = 3 });

            // --- 螺栓孔 ---
            double bRad = BoltDiameter / 2.0;
            double[] xOffs = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double[] yOffs = { EdgeDist, SlabLegLength - EdgeDist };

            foreach (double x in xOffs)
            {
                foreach (double y in yOffs)
                {
                    DbPt bc = new DbPt(C.X + dir.X * x + vS.X * y, C.Y + dir.Y * x + vS.Y * y, C.Z);
                    Circles.Add(new DbCircle(bc, bRad) { ColorIndex = 1 });
                }
            }
            EleArea = new DbEleArea(this);
        }

        public List<Solid> GetCutSolids3D()
        {
            List<Solid> solids = new List<Solid>();
            if (LightweightMode) return solids;
            if (ConPts.Count < 4) return solids;
            DbPt C = ConPts[0];
            DbPt dir = Normalize(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nW = Normalize(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z));
            DbPt nS = Normalize(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, ConPts[3].Z - C.Z));
            DbPt vW = new DbPt(-nS.X, -nS.Y, -nS.Z); DbPt vS = new DbPt(-nW.X, -nW.Y, -nW.Z);

            double G = GrooveDepth, E = GrooveExt, outS = GrooveExt, extW = PlateWidth + GrooveExt * 2;
            double r = BoltDiameter / 2.0;
            DbPt sh = new DbPt(-dir.X * extW / 2, -dir.Y * extW / 2, -dir.Z * extW / 2);
            double[] xO = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double[] sO = { EdgeDist, SlabLegLength - EdgeDist };

            if (IsFlatPad)
            {
                DbPt g1 = new DbPt(C.X - vS.X * outS - nS.X * outS, C.Y - vS.Y * outS - nS.Y * outS, C.Z - vS.Z * outS - nS.Z * outS);
                DbPt g2 = new DbPt(C.X - vS.X * outS + nS.X * G, C.Y - vS.Y * outS + nS.Y * G, C.Z - vS.Z * outS + nS.Z * G);
                DbPt g3 = new DbPt(C.X + vS.X * (SlabLegLength + E) + nS.X * G, C.Y + vS.Y * (SlabLegLength + E) + nS.Y * G, C.Z + vS.Z * (SlabLegLength + E) + nS.Z * G);
                DbPt g4 = new DbPt(C.X + vS.X * (SlabLegLength + E) - nS.X * outS, C.Y + vS.Y * (SlabLegLength + E) - nS.Y * outS, C.Z + vS.Z * (SlabLegLength + E) - nS.Z * outS);

                List<DbPt> gP = new List<DbPt>(16);
                // 核心修复：平垫板开槽刀具确保 CCW 绕序 (g1 -> g4 -> g3 -> g2)
                foreach (var p in new[] { g1, g4, g3, g2 }) gP.Add(new DbPt(p.X + sh.X, p.Y + sh.Y, p.Z + sh.Z));
                solids.Add(new Solid(gP, extW, dir));

                foreach (double x in xO)
                {
                    foreach (double y in sO)
                    {
                        DbPt hc = new DbPt(C.X + dir.X * x + vS.X * y, C.Y + dir.Y * x + vS.Y * y, C.Z + dir.Z * x + vS.Z * y);
                        List<DbPt> hProf = new List<DbPt>(16);
                        for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nS.X * 50 + dir.X * r * Math.Cos(a) + vS.X * r * Math.Sin(a), hc.Y - nS.Y * 50 + dir.Y * r * Math.Cos(a) + vS.Y * r * Math.Sin(a), hc.Z - nS.Z * 50 + dir.Z * r * Math.Cos(a) + vS.Z * r * Math.Sin(a))); }
                        solids.Add(new Solid(hProf, BoltHoleDepth, nS));
                    }
                }
                return solids;
            }

            DbPt L_g1 = new DbPt(C.X - nW.X * outS - nS.X * outS, C.Y - nW.Y * outS - nS.Y * outS, C.Z - nW.Z * outS - nS.Z * outS);
            DbPt L_g2 = new DbPt(C.X + vW.X * (WallLegLength + E) - nW.X * outS, C.Y + vW.Y * (WallLegLength + E) - nW.Y * outS, C.Z + vW.Z * (WallLegLength + E) - nW.Z * outS);
            DbPt L_g3 = new DbPt(C.X + vW.X * (WallLegLength + E) + nW.X * G, C.Y + vW.Y * (WallLegLength + E) + nW.Y * G, C.Z + vW.Z * (WallLegLength + E) + nW.Z * G);
            DbPt L_g4 = new DbPt(C.X + nW.X * G + nS.X * G, C.Y + nW.Y * G + nS.Y * G, C.Z + nW.Z * G + nS.Z * G);
            DbPt L_g5 = new DbPt(C.X + vS.X * (SlabLegLength + E) + nS.X * G, C.Y + vS.Y * (SlabLegLength + E) + nS.Y * G, C.Z + vS.Z * (SlabLegLength + E) + nS.Z * G);
            DbPt L_g6 = new DbPt(C.X + vS.X * (SlabLegLength + E) - nS.X * outS, C.Y + vS.Y * (SlabLegLength + E) - nS.Y * outS, C.Z + vS.Z * (SlabLegLength + E) - nS.Z * outS);

            List<DbPt> L_gP = new List<DbPt>(16);
            foreach (var p in new[] { L_g4, L_g3, L_g2, L_g1, L_g6, L_g5 }) L_gP.Add(new DbPt(p.X + sh.X, p.Y + sh.Y, p.Z + sh.Z));
            solids.Add(new Solid(L_gP, extW, dir));

            double[] lO = { EdgeDist, WallLegLength - EdgeDist };

            foreach (double x in xO)
            {
                foreach (double y in lO)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + vW.X * y, C.Y + dir.Y * x + vW.Y * y, C.Z + dir.Z * x + vW.Z * y);
                    List<DbPt> hProf = new List<DbPt>(16);
                    for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nW.X * 50 + dir.X * r * Math.Cos(a) + vW.X * r * Math.Sin(a), hc.Y - nW.Y * 50 + dir.Y * r * Math.Cos(a) + vW.Y * r * Math.Sin(a), hc.Z - nW.Z * 50 + dir.Z * r * Math.Cos(a) + vW.Z * r * Math.Sin(a))); }
                    solids.Add(new Solid(hProf, BoltHoleDepth, nW));
                }
                foreach (double y in sO)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + vS.X * y, C.Y + dir.Y * x + vS.Y * y, C.Z + dir.Z * x + vS.Z * y);
                    List<DbPt> hProf = new List<DbPt>(16);
                    for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nS.X * 50 + dir.X * r * Math.Cos(a) + vS.X * r * Math.Sin(a), hc.Y - nS.Y * 50 + dir.Y * r * Math.Cos(a) + vS.Y * r * Math.Sin(a), hc.Z - nS.Z * 50 + dir.Z * r * Math.Cos(a) + vS.Z * r * Math.Sin(a))); }
                    solids.Add(new Solid(hProf, BoltHoleDepth, nS));
                }
            }
            return solids;
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 4) return;
            DbPt C = ConPts[0];
            DbPt dir = Normalize(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nW = Normalize(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z));
            DbPt nS = Normalize(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, ConPts[3].Z - C.Z));
            DbPt vW = new DbPt(-nS.X, -nS.Y, -nS.Z); DbPt vS = new DbPt(-nW.X, -nW.Y, -nW.Z);
            double G = GrooveDepth, T = PlateThickness;
            double r = BoltDiameter / 2.0;
            DbPt sh = new DbPt(-dir.X * PlateWidth / 2, -dir.Y * PlateWidth / 2, -dir.Z * PlateWidth / 2);
            double[] xO = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double[] sO = { EdgeDist, SlabLegLength - EdgeDist };

            if (IsFlatPad)
            {
                DbPt f1 = new DbPt(C.X + nS.X * G, C.Y + nS.Y * G, C.Z + nS.Z * G);
                DbPt f2 = new DbPt(C.X + nS.X * (G - T), C.Y + nS.Y * (G - T), C.Z + nS.Z * (G - T));
                DbPt f3 = new DbPt(C.X + vS.X * SlabLegLength + nS.X * (G - T), C.Y + vS.Y * SlabLegLength + nS.Y * (G - T), C.Z + vS.Z * SlabLegLength + nS.Z * (G - T));
                DbPt f4 = new DbPt(C.X + vS.X * SlabLegLength + nS.X * G, C.Y + vS.Y * SlabLegLength + nS.Y * G, C.Z + vS.Z * SlabLegLength + nS.Z * G);

                List<DbPt> fProf = new List<DbPt>(16);
                // 核心修复：平垫板自身实体确保 CCW 绕序 (f1 -> f2 -> f3 -> f4)
                foreach (var p in new[] { f1, f2, f3, f4 }) fProf.Add(new DbPt(p.X + sh.X, p.Y + sh.Y, p.Z + sh.Z));
                Solid padSolid = new Solid(fProf, PlateWidth, dir);

                if (LightweightMode)
                {
                    _solid = padSolid;
                    if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
                    return;
                }

                foreach (double x in xO)
                {
                    foreach (double y in sO)
                    {
                        DbPt hc = new DbPt(C.X + dir.X * x + vS.X * y + nS.X * G, C.Y + dir.Y * x + vS.Y * y + nS.Y * G, C.Z + dir.Z * x + vS.Z * y + nS.Z * G);
                        List<DbPt> hProf = new List<DbPt>(16);
                        for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nS.X * 50 + dir.X * r * Math.Cos(a) + vS.X * r * Math.Sin(a), hc.Y - nS.Y * 50 + dir.Y * r * Math.Cos(a) + vS.Y * r * Math.Sin(a), hc.Z - nS.Z * 50 + dir.Z * r * Math.Cos(a) + vS.Z * r * Math.Sin(a))); }
                        Solid hole = new Solid(hProf, 100.0, nS);
                        try { Solid res = TDMath.GetSubSolid(padSolid, hole); if (res != null && !res.IsEmpty()) padSolid = res; } catch { }
                    }
                }
                _solid = padSolid;
                if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
                return;
            }

            DbPt p1 = new DbPt(C.X + nW.X * G + nS.X * G, C.Y + nW.Y * G + nS.Y * G, C.Z + nW.Z * G + nS.Z * G);
            DbPt p2 = new DbPt(C.X + vW.X * WallLegLength + nW.X * G, C.Y + vW.Y * WallLegLength + nW.Y * G, C.Z + vW.Z * WallLegLength + nW.Z * G);
            DbPt p3 = new DbPt(C.X + vW.X * WallLegLength + nW.X * (G - T), C.Y + vW.Y * WallLegLength + nW.Y * (G - T), C.Z + vW.Z * WallLegLength + nW.Z * (G - T));
            DbPt p4 = new DbPt(C.X + nW.X * (G - T) + nS.X * (G - T), C.Y + nW.Y * (G - T) + nS.Y * (G - T), C.Z + nW.Z * (G - T) + nS.Z * (G - T));
            DbPt p5 = new DbPt(C.X + vS.X * SlabLegLength + nS.X * (G - T), C.Y + vS.Y * SlabLegLength + nS.Y * (G - T), C.Z + vS.Z * SlabLegLength + nS.Z * (G - T));
            DbPt p6 = new DbPt(C.X + vS.X * SlabLegLength + nS.X * G, C.Y + vS.Y * SlabLegLength + nS.Y * G, C.Z + vS.Z * SlabLegLength + nS.Z * G);

            List<DbPt> prof = new List<DbPt>(16);
            foreach (var p in new[] { p1, p6, p5, p4, p3, p2 }) prof.Add(new DbPt(p.X + sh.X, p.Y + sh.Y, p.Z + sh.Z));
            Solid plateSolid = new Solid(prof, PlateWidth, dir);

            if (LightweightMode)
            {
                _solid = plateSolid;
                if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
                return;
            }

            double[] lO = { EdgeDist, WallLegLength - EdgeDist };

            foreach (double x in xO)
            {
                foreach (double y in lO)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + vW.X * y + nW.X * G, C.Y + dir.Y * x + vW.Y * y + nW.Y * G, C.Z + dir.Z * x + vW.Z * y + nW.Z * G);
                    List<DbPt> hProf = new List<DbPt>(16);
                    for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nW.X * 50 + dir.X * r * Math.Cos(a) + vW.X * r * Math.Sin(a), hc.Y - nW.Y * 50 + dir.Y * r * Math.Cos(a) + vW.Y * r * Math.Sin(a), hc.Z - nW.Z * 50 + dir.Z * r * Math.Cos(a) + vW.Z * r * Math.Sin(a))); }
                    Solid hole = new Solid(hProf, 100.0, nW);
                    try { Solid res = TDMath.GetSubSolid(plateSolid, hole); if (res != null && !res.IsEmpty()) plateSolid = res; } catch { }
                }
                foreach (double y in sO)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + vS.X * y + nS.X * G, C.Y + dir.Y * x + vS.Y * y + nS.Y * G, C.Z + dir.Z * x + vS.Z * y + nS.Z * G);
                    List<DbPt> hProf = new List<DbPt>(16);
                    for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nS.X * 50 + dir.X * r * Math.Cos(a) + vS.X * r * Math.Sin(a), hc.Y - nS.Y * 50 + dir.Y * r * Math.Cos(a) + vS.Y * r * Math.Sin(a), hc.Z - nS.Z * 50 + dir.Z * r * Math.Cos(a) + vS.Z * r * Math.Sin(a))); }
                    Solid hole = new Solid(hProf, 100.0, nS);
                    try { Solid res = TDMath.GetSubSolid(plateSolid, hole); if (res != null && !res.IsEmpty()) plateSolid = res; } catch { }
                }
            }

            _solid = plateSolid;
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        public override void DataSave(BinaryWriter bw)
        {
            bw.Write(Version);
            bw.Write(PlateWidth); bw.Write(WallLegLength); bw.Write(SlabLegLength);
            bw.Write(PlateThickness); bw.Write(BoltDiameter); bw.Write(EdgeDist);
            bw.Write(GrooveExt); bw.Write(GrooveDepth); bw.Write(BoltHoleDepth);
            bw.Write(IsFlatPad);
            bw.Write(Suppress2D);
            bw.Write(LightweightMode);
            bw.Write(LayoutSourceWallUid ?? "");
            bw.Write(LayoutUpperWallUid ?? "");
            bw.Write(LayoutSignature ?? "");
            bw.Write(LayoutAssemblyId ?? "");
            bw.Write(ConnectionRole ?? "lplate");
        }

        public override void DataLoad(BinaryReader br)
        {
            IsInitializing = true;
            int v = br.ReadInt32();
            if (v >= 1)
            {
                PlateWidth = br.ReadDouble(); WallLegLength = br.ReadDouble(); SlabLegLength = br.ReadDouble();
                PlateThickness = br.ReadDouble(); BoltDiameter = br.ReadDouble(); EdgeDist = br.ReadDouble();
                GrooveExt = br.ReadDouble(); GrooveDepth = br.ReadDouble(); BoltHoleDepth = br.ReadDouble();
            }
            if (v >= 7) { IsFlatPad = br.ReadBoolean(); }
            if (v >= 8) { Suppress2D = br.ReadBoolean(); }
            if (v >= 9)
            {
                LightweightMode = br.ReadBoolean();
                LayoutSourceWallUid = br.ReadString();
                LayoutUpperWallUid = br.ReadString();
                LayoutSignature = br.ReadString();
                LayoutAssemblyId = br.ReadString();
            }
            if (v >= 10) ConnectionRole = br.ReadString();
            else ConnectionRole = "lplate";
            _if3D = true;
            IsInitializing = false;
        }

        public override DbElement EleCopy(bool cUid = false)
        {
            var e = new EbVerticalLPlate(); PubCopy(e);
            e.PlateWidth = PlateWidth; e.WallLegLength = WallLegLength; e.SlabLegLength = SlabLegLength;
            e.PlateThickness = PlateThickness; e.BoltDiameter = BoltDiameter; e.EdgeDist = EdgeDist;
            e.GrooveExt = GrooveExt; e.GrooveDepth = GrooveDepth; e.BoltHoleDepth = BoltHoleDepth;
            e.IsFlatPad = IsFlatPad;
            e.Suppress2D = Suppress2D;
            e.LightweightMode = LightweightMode;
            e.LayoutSourceWallUid = LayoutSourceWallUid;
            e.LayoutUpperWallUid = LayoutUpperWallUid;
            e.LayoutSignature = LayoutSignature;
            e.LayoutAssemblyId = LayoutAssemblyId;
            e.ConnectionRole = ConnectionRole;
            if (cUid) e.UniqueId = Guid.NewGuid().ToString(); return e;
        }

        public override void FindCutReleEle(List<DbElement> cutReleEles, DbEleArea oldArea, View view = null)
        {
            if (LightweightMode) return;
            if (ConPts == null || ConPts.Count < 2) return;
            Document doc = this.GetDocument();
            if (doc == null) return;
            View useView = view ?? this._view;
            if (useView == null) return;
            try
            {
                var allEles = new List<DbElement>(doc.GetElements(useView));
                foreach (DbElement ele in allEles)
                {
                    if (ele is EbWallPanel || ele is EbSlab)
                    {
                        bool nowCross = this.EleArea != null && this.EleArea.IfCross(ele.EleArea);
                        bool oldCross = oldArea != null && oldArea.IfCross(ele.EleArea);
                        if ((nowCross || oldCross) && !cutReleEles.Contains(ele))
                            cutReleEles.Add(ele);
                    }
                }
            }
            catch { }
        }

        public override void EleBeDel()
        {
            if (LightweightMode) return;
            Document doc = this.GetDocument();
            if (doc == null || this._view == null || ConPts == null || ConPts.Count < 2 || EleArea == null) return;
            try
            {
                var affected = new List<DbElement>();
                var allEles = new List<DbElement>(doc.GetElements(this._view, DimensionFilter.Only3D));
                foreach (DbElement ele in allEles)
                {
                    if ((ele is EbWallPanel || ele is EbSlab) && this.EleArea.IfCross(ele.EleArea))
                        affected.Add(ele);
                }
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() => { foreach (var e in affected) { try { if (e is EbWallPanel w) { w.EleCut(); w.CalSolid(); } else if (e is EbSlab s) { s.Activate(); s.CalSolid(); } } catch { } } }));
            }
            catch { }
        }
    }
}
