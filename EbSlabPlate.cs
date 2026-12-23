using EB3DDB;
using EB3DMath;
using EBAPI.Core;
using EBAPI.Elements;
using EBAPI.Enums;
using EBCore;
using GuiDB;
using GuiMath;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;

namespace Axisnetextr
{
    [Serializable]
    [DbElementAttribute("楼板平钢板螺栓", MajorType.Str, "默认", true)]
    public class EbSlabPlate : ApiElement
    {
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 6; } }

        [Browsable(false)]
        public bool IsInitializing { get; set; } = false;
        [Browsable(false)] public bool LightweightMode { get; set; } = false;
        [Browsable(false)] public string LayoutSourceWallUid { get; set; } = "";
        [Browsable(false)] public string LayoutUpperWallUid { get; set; } = "";
        [Browsable(false)] public string LayoutSignature { get; set; } = "";
        [Browsable(false)] public string LayoutAssemblyId { get; set; } = "";

        private void NotifyRefresh()
        {
            if (IsInitializing) return;
            if (ConPts != null && ConPts.Count >= 3)
            {
                Activate();
                CalSolid();
                Document doc = this.GetDocument();
                if (doc != null && this._view != null && this.EleArea != null)
                {
                    try
                    {
                        List<EbSlab> slabsToUpdate = new List<EbSlab>();
                        foreach (DbElement ele in doc.GetElements(this._view))
                        {
                            if (ele is EbSlab slab && slab.EleArea != null && this.EleArea.IfCross(slab.EleArea))
                                slabsToUpdate.Add(slab);
                        }
                        foreach (EbSlab slab in slabsToUpdate)
                        {
                            slab.Activate();
                            slab.CalSolid();
                        }
                    }
                    catch { }
                }
            }
        }

        #region 属性参数面板
        private double _baseWidth = 195.0;
        private double _baseHeight = 190.0;
        private double _plateThickness = 6.0;
        private double _boltDiameter = 20.0;
        private double _edgeDist = 60.0;
        private double _centerGap = 20.0;
        private double _grooveExt = 20.0;
        private double _grooveDepth = 20.0;

        //接收 UI 面板传递的螺栓数量参数 ---
        private int _boltNumPerSide = 4;

        [Category("1. 基础尺寸"), DisplayName("1.单边钢板宽度(mm)")]
        public double BaseWidth { get { return _baseWidth; } set { _baseWidth = value; NotifyRefresh(); } }

        [Category("1. 基础尺寸"), DisplayName("2.钢板整体高度(mm)")]
        public double BaseHeight { get { return _baseHeight; } set { _baseHeight = value; NotifyRefresh(); } }

        [Category("1. 基础尺寸"), DisplayName("3.钢板厚度(mm)")]
        public double PlateThickness { get { return _plateThickness; } set { _plateThickness = value; NotifyRefresh(); } }

        [Category("1. 基础尺寸"), DisplayName("4.凹槽向外延伸(mm)")]
        public double GrooveExt { get { return _grooveExt; } set { _grooveExt = value; NotifyRefresh(); } }

        [Category("1. 基础尺寸"), DisplayName("5.凹槽深度(mm)")]
        public double GrooveDepth { get { return _grooveDepth; } set { _grooveDepth = value; NotifyRefresh(); } }

        [Category("2. 螺栓参数"), DisplayName("1.螺栓孔直径(mm)")]
        public double BoltDiameter { get { return _boltDiameter; } set { _boltDiameter = value; NotifyRefresh(); } }

        [Category("2. 螺栓参数"), DisplayName("2.边距(mm)")]
        public double EdgeDist { get { return _edgeDist; } set { _edgeDist = value; NotifyRefresh(); } }

        // 暴露给 UI 进行联动的属性 ---
        [Category("2. 螺栓参数"), DisplayName("3.单边螺栓数量")]
        public int BoltNumPerSide { get { return _boltNumPerSide; } set { _boltNumPerSide = value; NotifyRefresh(); } }

        [Category("3. 动态属性"), DisplayName("中心跨越间距(mm)")]
        public double CenterGap { get { return _centerGap; } set { _centerGap = value; NotifyRefresh(); } }
        #endregion

        public EbSlabPlate() { _if3D = true; this.ColorIndex = 4; }

        public EbSlabPlate(DbPt ptCenter, DbPt ptDir, DbPt ptNorm) : this(ptCenter, ptDir, ptNorm, false) { }
        public EbSlabPlate(DbPt ptCenter, DbPt ptDir, DbPt ptNorm, bool previewOnly)
        {
            _if3D = true; if (!previewOnly) this.ColorIndex = 4;
            ConPts.Add(ptCenter.EleCopy()); ConPts.Add(ptDir.EleCopy()); ConPts.Add(ptNorm.EleCopy());
        }

        private DbPt NormalizeVec(DbPt pt)
        {
            double len = Math.Sqrt(pt.X * pt.X + pt.Y * pt.Y + pt.Z * pt.Z);
            return len < 0.000001 ? new DbPt(1, 0, 0) : new DbPt(pt.X / len, pt.Y / len, pt.Z / len);
        }

        //根据螺栓数量动态获取 Y 方向偏移量的方法 ---
        private double[] GetYOffsets(double yOffset)
        {
            if (BoltNumPerSide == 2)
            {
                return new double[] { 0.0 }; // 2个螺栓时，单侧居中排布
            }
            else
            {
                return new double[] { yOffset, -yOffset }; // 4个螺栓时，上下分排
            }
        }

        public List<DbLine> GetGrooveLines2D()
        {
            List<DbLine> gLines = new List<DbLine>();
            if (ConPts.Count < 3) return gLines;

            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - center.X, ConPts[1].Y - center.Y, 0));
            DbPt crossDir = new DbPt(-dir.Y, dir.X, 0);

            double totalWidthHalf = BaseWidth + (CenterGap / 2.0);
            double heightHalf = BaseHeight / 2.0;

            double gW = totalWidthHalf + GrooveExt;
            double gH = heightHalf + GrooveExt;

            DbPt g1 = new DbPt(center.X + dir.X * gH + crossDir.X * gW, center.Y + dir.Y * gH + crossDir.Y * gW, center.Z);
            DbPt g2 = new DbPt(center.X - dir.X * gH + crossDir.X * gW, center.Y - dir.Y * gH + crossDir.Y * gW, center.Z);
            DbPt g3 = new DbPt(center.X - dir.X * gH - crossDir.X * gW, center.Y - dir.Y * gH - crossDir.Y * gW, center.Z);
            DbPt g4 = new DbPt(center.X + dir.X * gH - crossDir.X * gW, center.Y + dir.Y * gH - crossDir.Y * gW, center.Z);

            gLines.Add(new DbLine(g1, g2)); gLines.Add(new DbLine(g2, g3));
            gLines.Add(new DbLine(g3, g4)); gLines.Add(new DbLine(g4, g1));
            return gLines;
        }

        public List<Solid> GetCutSolids3D() { return BuildCutSolids3D(false); }
        public List<Solid> GetDrawingCutSolids3D() { return BuildCutSolids3D(true); }
        internal List<Solid> CutsIntoSlab(double thickness) { return BuildCutSolids3D(false, thickness); }
        private List<Solid> BuildCutSolids3D(bool includeLightweight, double slabThickness = 0)
        {
            List<Solid> solids = new List<Solid>();
            if (LightweightMode && !includeLightweight) return solids;
            if (ConPts.Count < 3) return solids;

            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - center.X, ConPts[1].Y - center.Y, 0));
            DbPt crossDir = new DbPt(-dir.Y, dir.X, 0);

            DbPt extDir = ConPts[2].Z > center.Z ? new DbPt(0, 0, -1) : new DbPt(0, 0, 1);

            double cutWidthHalf = BaseWidth + (CenterGap / 2.0) + GrooveExt;
            double cutHeightHalf = BaseHeight / 2.0 + GrooveExt;

            double zElev = center.Z - extDir.Z * 1.0;

            DbPt p1 = new DbPt(center.X + dir.X * cutHeightHalf + crossDir.X * cutWidthHalf, center.Y + dir.Y * cutHeightHalf + crossDir.Y * cutWidthHalf, zElev);
            DbPt p2 = new DbPt(center.X - dir.X * cutHeightHalf + crossDir.X * cutWidthHalf, center.Y - dir.Y * cutHeightHalf + crossDir.Y * cutWidthHalf, zElev);
            DbPt p3 = new DbPt(center.X - dir.X * cutHeightHalf - crossDir.X * cutWidthHalf, center.Y - dir.Y * cutHeightHalf - crossDir.Y * cutWidthHalf, zElev);
            DbPt p4 = new DbPt(center.X + dir.X * cutHeightHalf - crossDir.X * cutWidthHalf, center.Y + dir.Y * cutHeightHalf - crossDir.Y * cutWidthHalf, zElev);

            Solid plateVoid = new Solid(new List<DbPt> { p1, p2, p3, p4 }, GrooveDepth + 1.0, extDir);
            solids.Add(plateVoid);

            // ==============================================================
            // 根据螺栓数量，动态决定沿短边还是沿长边排布
            // ==============================================================
            double innerBoltX = (CenterGap / 2.0) + EdgeDist;
            double outerBoltX = (CenterGap / 2.0) + BaseWidth - EdgeDist;
            double yOffset = (BaseHeight / 2.0) - EdgeDist;

            double[] xAbsLocal;
            double[] yOffsets;

            if (BoltNumPerSide == 2)
            {
                // 单侧2颗：沿短边(Y方向)排布。X方向单侧居中，Y方向分上下。
                xAbsLocal = new double[] { (CenterGap / 2.0) + (BaseWidth / 2.0) };
                yOffsets = new double[] { yOffset, -yOffset };
            }
            else
            {
                // 默认单侧4颗：四角排布。X方向内外两排，Y方向分上下两排。
                xAbsLocal = new double[] { innerBoltX, outerBoltX };
                yOffsets = new double[] { yOffset, -yOffset };
            }

            double[] sideSigns = { 1.0, -1.0 };

            foreach (double sign in sideSigns)
            {
                foreach (double xLocal in xAbsLocal)
                {
                    double finalX = xLocal * sign;
                    foreach (double dy in yOffsets)
                    {
                        DbPt hc = new DbPt(center.X + crossDir.X * finalX + dir.X * dy, center.Y + crossDir.Y * finalX + dir.Y * dy, zElev);
                        List<DbPt> hProf = new List<DbPt>(16);
                        for (int i = 0; i < 16; i++)
                        {
                            double a = 2 * Math.PI * i / 16.0;
                            hProf.Add(new DbPt(hc.X + dir.X * (BoltDiameter / 2.0) * Math.Cos(a) + crossDir.X * (BoltDiameter / 2.0) * Math.Sin(a),
                                               hc.Y + dir.Y * (BoltDiameter / 2.0) * Math.Cos(a) + crossDir.Y * (BoltDiameter / 2.0) * Math.Sin(a), hc.Z));
                        }
                        Solid holeVoid = new Solid(hProf, slabThickness > 0 ? slabThickness + 2.0 : 100.0, extDir);
                        solids.Add(holeVoid);
                    }
                }
            }
            return solids;
        }

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 3) return;

            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - center.X, ConPts[1].Y - center.Y, 0));
            DbPt crossDir = new DbPt(-dir.Y, dir.X, 0);

            double totalWidthHalf = BaseWidth + (CenterGap / 2.0);
            double heightHalf = BaseHeight / 2.0;

            DbPt p1 = new DbPt(center.X + dir.X * heightHalf + crossDir.X * totalWidthHalf, center.Y + dir.Y * heightHalf + crossDir.Y * totalWidthHalf, center.Z);
            DbPt p2 = new DbPt(center.X - dir.X * heightHalf + crossDir.X * totalWidthHalf, center.Y - dir.Y * heightHalf + crossDir.Y * totalWidthHalf, center.Z);
            DbPt p3 = new DbPt(center.X - dir.X * heightHalf - crossDir.X * totalWidthHalf, center.Y - dir.Y * heightHalf - crossDir.Y * totalWidthHalf, center.Z);
            DbPt p4 = new DbPt(center.X + dir.X * heightHalf - crossDir.X * totalWidthHalf, center.Y + dir.Y * heightHalf - crossDir.Y * totalWidthHalf, center.Z);

            Lines.Add(new DbLine(p1, p2) { ColorIndex = 4 });
            Lines.Add(new DbLine(p2, p3) { ColorIndex = 4 });
            Lines.Add(new DbLine(p3, p4) { ColorIndex = 4 });
            Lines.Add(new DbLine(p4, p1) { ColorIndex = 4 });

            double gW = totalWidthHalf + GrooveExt;
            double gH = heightHalf + GrooveExt;
            DbPt g1 = new DbPt(center.X + dir.X * gH + crossDir.X * gW, center.Y + dir.Y * gH + crossDir.Y * gW, center.Z);
            DbPt g2 = new DbPt(center.X - dir.X * gH + crossDir.X * gW, center.Y - dir.Y * gH + crossDir.Y * gW, center.Z);
            DbPt g3 = new DbPt(center.X - dir.X * gH - crossDir.X * gW, center.Y - dir.Y * gH - crossDir.Y * gW, center.Z);
            DbPt g4 = new DbPt(center.X + dir.X * gH - crossDir.X * gW, center.Y + dir.Y * gH - crossDir.Y * gW, center.Z);

            Lines.Add(new DbLine(g1, g2) { ColorIndex = 3 });
            Lines.Add(new DbLine(g2, g3) { ColorIndex = 3 });
            Lines.Add(new DbLine(g3, g4) { ColorIndex = 3 });
            Lines.Add(new DbLine(g4, g1) { ColorIndex = 3 });

            double innerBoltX = (CenterGap / 2.0) + EdgeDist;
            double outerBoltX = (CenterGap / 2.0) + BaseWidth - EdgeDist;
            double yOffset = heightHalf - EdgeDist;

            double bRad = BoltDiameter / 2.0;       // 精准保证半径 = 直径的一半

            double[] xAbsLocal;
            double[] yOffsets;

            if (BoltNumPerSide == 2)
            {
                // 单侧2颗：沿短边排布
                xAbsLocal = new double[] { (CenterGap / 2.0) + (BaseWidth / 2.0) };
                yOffsets = new double[] { yOffset, -yOffset };
            }
            else
            {
                // 默认单侧4颗：四角排布
                xAbsLocal = new double[] { innerBoltX, outerBoltX };
                yOffsets = new double[] { yOffset, -yOffset };
            }

            double[] sideSigns = { 1.0, -1.0 };

            foreach (double sign in sideSigns)
            {
                foreach (double xLocal in xAbsLocal)
                {
                    double finalX = xLocal * sign;
                    foreach (double dy in yOffsets)
                    {
                        DbPt hc = new DbPt(center.X + crossDir.X * finalX + dir.X * dy, center.Y + crossDir.Y * finalX + dir.Y * dy, center.Z);

                        Circles.Add(new DbCircle(hc, bRad) { ColorIndex = 1 });
                    }
                }
            }
            EleArea = new DbEleArea(this);
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 3) return;
            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - center.X, ConPts[1].Y - center.Y, 0));
            DbPt crossDir = new DbPt(-dir.Y, dir.X, 0);

            DbPt extDir = ConPts[2].Z > center.Z ? new DbPt(0, 0, -1) : new DbPt(0, 0, 1);

            double totalWidthHalf = BaseWidth + (CenterGap / 2.0);
            double heightHalf = BaseHeight / 2.0;

            double plateBaseZ = center.Z + extDir.Z * (GrooveDepth - PlateThickness);

            DbPt p1 = new DbPt(center.X + dir.X * heightHalf + crossDir.X * totalWidthHalf, center.Y + dir.Y * heightHalf + crossDir.Y * totalWidthHalf, plateBaseZ);
            DbPt p2 = new DbPt(center.X - dir.X * heightHalf + crossDir.X * totalWidthHalf, center.Y - dir.Y * heightHalf + crossDir.Y * totalWidthHalf, plateBaseZ);
            DbPt p3 = new DbPt(center.X - dir.X * heightHalf - crossDir.X * totalWidthHalf, center.Y - dir.Y * heightHalf - crossDir.Y * totalWidthHalf, plateBaseZ);
            DbPt p4 = new DbPt(center.X + dir.X * heightHalf - crossDir.X * totalWidthHalf, center.Y + dir.Y * heightHalf - crossDir.Y * totalWidthHalf, plateBaseZ);

            Solid plateSolid = new Solid(new List<DbPt> { p1, p2, p3, p4 }, PlateThickness, extDir);
            var drillTools = new List<Solid>();

            if (LightweightMode)
            {
                _solid = plateSolid;
                if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
                return;
            }

            // ==============================================================
            // 根据螺栓数量，决定三维实体扣减孔洞的排布
            // ==============================================================
            double innerBoltX = (CenterGap / 2.0) + EdgeDist;
            double outerBoltX = (CenterGap / 2.0) + BaseWidth - EdgeDist;
            double yOffset = heightHalf - EdgeDist;

            double[] xAbsLocal;
            double[] yOffsets;

            if (BoltNumPerSide == 2)
            {
                // 单侧2颗：沿短边(Y方向)排布
                xAbsLocal = new double[] { (CenterGap / 2.0) + (BaseWidth / 2.0) };
                yOffsets = new double[] { yOffset, -yOffset };
            }
            else
            {
                // 默认单侧4颗：四角排布
                xAbsLocal = new double[] { innerBoltX, outerBoltX };
                yOffsets = new double[] { yOffset, -yOffset };
            }

            double[] sideSigns = { 1.0, -1.0 };

            foreach (double sign in sideSigns)
            {
                foreach (double xLocal in xAbsLocal)
                {
                    double finalX = xLocal * sign;
                    foreach (double dy in yOffsets)
                    {
                        DbPt hc = new DbPt(center.X + crossDir.X * finalX + dir.X * dy, center.Y + crossDir.Y * finalX + dir.Y * dy, plateBaseZ);
                        List<DbPt> hProf = new List<DbPt>(16);
                        for (int i = 0; i < 16; i++)
                        {
                            double a = 2 * Math.PI * i / 16.0;
                            hProf.Add(new DbPt(hc.X + dir.X * (BoltDiameter / 2.0) * Math.Cos(a) + crossDir.X * (BoltDiameter / 2.0) * Math.Sin(a),
                                               hc.Y + dir.Y * (BoltDiameter / 2.0) * Math.Cos(a) + crossDir.Y * (BoltDiameter / 2.0) * Math.Sin(a), hc.Z - extDir.Z * 10));
                        }
                        Solid holeSolid = new Solid(hProf, PlateThickness + 20, extDir);

                        drillTools.Add(holeSolid);
                    }
                }
            }

            _solid = CompleteNativeQuantityEvaluator.DrillPlate(plateSolid, drillTools, UniqueId);
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        #region 数据存取
        public override void DataSave(BinaryWriter bw) { bw.Write(Version); bw.Write(BaseWidth); bw.Write(BaseHeight); bw.Write(PlateThickness); bw.Write(BoltDiameter); bw.Write(EdgeDist); bw.Write(CenterGap); bw.Write(GrooveExt); bw.Write(GrooveDepth); bw.Write(BoltNumPerSide); bw.Write(LightweightMode); bw.Write(LayoutSourceWallUid ?? ""); bw.Write(LayoutUpperWallUid ?? ""); bw.Write(LayoutSignature ?? ""); bw.Write(LayoutAssemblyId ?? ""); }
        public override void DataLoad(BinaryReader br) { IsInitializing = true; int ver = br.ReadInt32(); if (ver >= 1) { BaseWidth = br.ReadDouble(); BaseHeight = br.ReadDouble(); PlateThickness = br.ReadDouble(); BoltDiameter = br.ReadDouble(); EdgeDist = br.ReadDouble(); CenterGap = br.ReadDouble(); } if (ver >= 2) { GrooveExt = br.ReadDouble(); } if (ver >= 3) { GrooveDepth = br.ReadDouble(); } if (ver >= 4) { BoltNumPerSide = br.ReadInt32(); } if (ver >= 5) { LightweightMode = br.ReadBoolean(); } if (ver >= 6) { LayoutSourceWallUid = br.ReadString(); LayoutUpperWallUid = br.ReadString(); LayoutSignature = br.ReadString(); LayoutAssemblyId = br.ReadString(); } IsInitializing = false; }
        public override DbElement EleCopy(bool changeUid = false) { EbSlabPlate ele = new EbSlabPlate(); PubCopy(ele); ele.BaseWidth = BaseWidth; ele.BaseHeight = BaseHeight; ele.PlateThickness = PlateThickness; ele.BoltDiameter = BoltDiameter; ele.EdgeDist = EdgeDist; ele.CenterGap = CenterGap; ele.GrooveExt = GrooveExt; ele.GrooveDepth = GrooveDepth; ele.BoltNumPerSide = BoltNumPerSide; ele.LightweightMode = LightweightMode; ele.LayoutSourceWallUid = LayoutSourceWallUid; ele.LayoutUpperWallUid = LayoutUpperWallUid; ele.LayoutSignature = LayoutSignature; ele.LayoutAssemblyId = LayoutAssemblyId; if (changeUid) ele.UniqueId = Guid.NewGuid().ToString(); return ele; }
        public override void EleMove_s(double X, double Y) { foreach (DbPt pt in ConPts) pt.MoveSelf(X, Y); Activate(); }
        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z) { foreach (DbPt pt in ConPts) pt.MoveSelf(X, Y, Z); Activate(); }

        public override void FindCutReleEle(List<DbElement> cutReleEles, DbEleArea oldArea, View view = null)
        {
            if (CompleteConnectionOwnership.IsCutRefreshDeferred(this)) return;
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
                    if (ele is EbSlab slab)
                    {
                        bool nowCross = this.EleArea != null && this.EleArea.IfCross(slab.EleArea);
                        bool oldCross = oldArea != null && oldArea.IfCross(slab.EleArea);
                        if ((nowCross || oldCross) && !cutReleEles.Contains(ele))
                            cutReleEles.Add(ele);
                    }
                }
            }
            catch { }
        }

        public override void EleBeDel()
        {
            if (CompleteConnectionOwnership.IsCutRefreshDeferred(this)) return;
            if (LightweightMode) return;
            Document doc = this.GetDocument();
            if (doc == null || this._view == null || ConPts == null || ConPts.Count < 2 || EleArea == null) return;
            try
            {
                var affected = new List<DbElement>();
                var allEles = new List<DbElement>(doc.GetElements(this._view, DimensionFilter.Only3D));
                foreach (DbElement ele in allEles)
                {
                    if (ele is EbSlab && this.EleArea.IfCross(ele.EleArea))
                        affected.Add(ele);
                }
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() => { foreach (var e in affected) { try { if (e is EbSlab s) { s.Activate(); s.CalSolid(); } } catch { } } }));
            }
            catch { }
        }
        #endregion
    }
}
