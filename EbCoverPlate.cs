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
    [DbElementAttribute("盖板", MajorType.Str, "默认", true)]
    public class EbCoverPlate : ApiElement
    {
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 2; } }

        [Browsable(false)] public bool IsInitializing { get; set; } = false;
        [Browsable(false)] public bool Suppress2D { get; set; } = false;
        [Browsable(false)] public List<double> CustomZOffsets { get; set; } = null;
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
                Activate(); CalSolid();
                Document doc = this.GetDocument();
                if (doc != null && this._view != null)
                {
                    try
                    {
                        List<EbWallPanel> wallsToUpdate = new List<EbWallPanel>();
                        foreach (DbElement ele in doc.GetElements(this._view))
                            if (ele is EbWallPanel wall && this.EleArea != null && wall.EleArea != null && this.EleArea.IfCross(wall.EleArea))
                                wallsToUpdate.Add(wall);
                        foreach (EbWallPanel wall in wallsToUpdate) { wall.Activate(); wall.ElePreCut(); wall.EleCut(); wall.CalSolid(); }
                    }
                    catch { }
                }
            }
        }

        #region 参数定义
        private double _plateWidth = 190.0, _legLength = 200.0, _thick = 6.0;
        private double _boltDia = 20.0, _edgeDist = 50.0, _gExt = 20.0, _gDepth = 20.0, _holeD = 500.0;

        [Category("1. 尺寸"), DisplayName("1.沿缝宽(mm)")] public double PlateWidth { get { return _plateWidth; } set { _plateWidth = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("2.肢长(mm)")] public double LegLength { get { return _legLength; } set { _legLength = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("3.钢板厚度(mm)")] public double PlateThickness { get { return _thick; } set { _thick = value; NotifyRefresh(); } }
        [Category("2. 螺栓"), DisplayName("1.孔洞直径(mm)")] public double BoltDiameter { get { return _boltDia; } set { _boltDia = value; NotifyRefresh(); } }
        [Category("2. 螺栓"), DisplayName("2.边缘退距(mm)")] public double EdgeDist { get { return _edgeDist; } set { _edgeDist = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("1.外延宽(mm)")] public double GrooveExt { get { return _gExt; } set { _gExt = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("2.凹槽深度(mm)")] public double GrooveDepth { get { return _gDepth; } set { _gDepth = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("3.切削深度(mm)")] public double BoltHoleDepth { get { return _holeD; } set { _holeD = value; NotifyRefresh(); } }
        #endregion

        public EbCoverPlate() { _if3D = true; this.ColorIndex = 4; }
        public EbCoverPlate(DbPt center, DbPt dirW, DbPt normal) : this(center, dirW, normal, false) { }
        public EbCoverPlate(DbPt center, DbPt dirW, DbPt normal, bool previewOnly)
        {
            _if3D = true; if (!previewOnly) this.ColorIndex = 4;
            ConPts.Add(center.EleCopy()); ConPts.Add(dirW.EleCopy()); ConPts.Add(normal.EleCopy());
        }

        private DbPt Normalize(DbPt p) { double l = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z); return l < 0.001 ? new DbPt(1, 0, 0) : new DbPt(p.X / l, p.Y / l, p.Z / l); }

        private void GetLocalFrame(out DbPt C, out DbPt dir, out DbPt norm, out DbPt perp)
        {
            C = ConPts[0];
            dir = Normalize(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            norm = Normalize(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z));
            if (Math.Abs(norm.Z) < 0.01) perp = new DbPt(0, 0, 1);
            else { perp = new DbPt(-dir.Y, dir.X, 0); double lp = Math.Sqrt(perp.X * perp.X + perp.Y * perp.Y); perp = lp > 0.001 ? new DbPt(perp.X / lp, perp.Y / lp, 0) : new DbPt(1, 0, 0); }
        }

        private double[] EffectiveZOffsets => CustomZOffsets != null && CustomZOffsets.Count > 0
            ? CustomZOffsets.ToArray()
            : new double[] { LegLength / 2.0 - EdgeDist, -(LegLength / 2.0 - EdgeDist) };

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 3) return;
            if (Suppress2D) { EleArea = new DbEleArea(this); return; }

            GetLocalFrame(out DbPt C, out DbPt dir, out DbPt norm, out DbPt perp);

            double hw = PlateWidth / 2.0, hl = LegLength / 2.0;

            DbPt b1 = new DbPt(C.X + dir.X * hw + perp.X * hl, C.Y + dir.Y * hw + perp.Y * hl, C.Z + perp.Z * hl);
            DbPt b2 = new DbPt(C.X - dir.X * hw + perp.X * hl, C.Y - dir.Y * hw + perp.Y * hl, C.Z + perp.Z * hl);
            DbPt b3 = new DbPt(C.X - dir.X * hw - perp.X * hl, C.Y - dir.Y * hw - perp.Y * hl, C.Z - perp.Z * hl);
            DbPt b4 = new DbPt(C.X + dir.X * hw - perp.X * hl, C.Y + dir.Y * hw - perp.Y * hl, C.Z - perp.Z * hl);

            Lines.Add(new DbLine(b1, b2) { ColorIndex = 4 });
            Lines.Add(new DbLine(b2, b3) { ColorIndex = 4 });
            Lines.Add(new DbLine(b3, b4) { ColorIndex = 4 });
            Lines.Add(new DbLine(b4, b1) { ColorIndex = 4 });

            double ghw = hw + GrooveExt, ghl = hl + GrooveExt;
            DbPt g1 = new DbPt(C.X + dir.X * ghw + perp.X * ghl, C.Y + dir.Y * ghw + perp.Y * ghl, C.Z + perp.Z * ghl);
            DbPt g2 = new DbPt(C.X - dir.X * ghw + perp.X * ghl, C.Y - dir.Y * ghw + perp.Y * ghl, C.Z + perp.Z * ghl);
            DbPt g3 = new DbPt(C.X - dir.X * ghw - perp.X * ghl, C.Y - dir.Y * ghw - perp.Y * ghl, C.Z - perp.Z * ghl);
            DbPt g4 = new DbPt(C.X + dir.X * ghw - perp.X * ghl, C.Y + dir.Y * ghw - perp.Y * ghl, C.Z - perp.Z * ghl);

            Lines.Add(new DbLine(g1, g2) { ColorIndex = 3 });
            Lines.Add(new DbLine(g2, g3) { ColorIndex = 3 });
            Lines.Add(new DbLine(g3, g4) { ColorIndex = 3 });
            Lines.Add(new DbLine(g4, g1) { ColorIndex = 3 });

            double bRad = BoltDiameter / 2.0;
            double[] xOffs = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double[] yOffs = EffectiveZOffsets;

            foreach (double x in xOffs)
                foreach (double y in yOffs)
                {
                    DbPt bc = new DbPt(C.X + dir.X * x + perp.X * y, C.Y + dir.Y * x + perp.Y * y, C.Z + perp.Z * y);
                    Circles.Add(new DbCircle(bc, bRad) { ColorIndex = 1 });
                }

            EleArea = new DbEleArea(this);
        }

        public List<Solid> GetCutSolids3D() { return BuildCutSolids3D(false); }
        public List<Solid> GetDrawingCutSolids3D() { return BuildCutSolids3D(true); }
        private List<Solid> BuildCutSolids3D(bool includeLightweight)
        {
            List<Solid> solids = new List<Solid>();
            if (LightweightMode && !includeLightweight) return solids;
            if (ConPts.Count < 3) return solids;

            GetLocalFrame(out DbPt C, out DbPt dir, out DbPt norm, out DbPt perp);

            double G = GrooveDepth, E = GrooveExt, r = BoltDiameter / 2.0;
            double hw = PlateWidth / 2.0 + E, hl = LegLength / 2.0 + E;

            // 凹槽切削体
            // Start the cutter in air. Its far plane stays at the specified recess depth.
            const double lead = 1.0;
            var entry = new DbPt(C.X - norm.X * lead, C.Y - norm.Y * lead, C.Z - norm.Z * lead);
            DbPt pg1 = new DbPt(entry.X + dir.X * hw + perp.X * hl, entry.Y + dir.Y * hw + perp.Y * hl, entry.Z + perp.Z * hl);
            DbPt pg2 = new DbPt(entry.X - dir.X * hw + perp.X * hl, entry.Y - dir.Y * hw + perp.Y * hl, entry.Z + perp.Z * hl);
            DbPt pg3 = new DbPt(entry.X - dir.X * hw - perp.X * hl, entry.Y - dir.Y * hw - perp.Y * hl, entry.Z - perp.Z * hl);
            DbPt pg4 = new DbPt(entry.X + dir.X * hw - perp.X * hl, entry.Y + dir.Y * hw - perp.Y * hl, entry.Z - perp.Z * hl);
            solids.Add(new Solid(new List<DbPt>(16) { pg1, pg2, pg3, pg4 }, G + lead, norm));

            double[] xO = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double[] zO = EffectiveZOffsets;

            foreach (double x in xO)
                foreach (double y in zO)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + perp.X * y, C.Y + dir.Y * x + perp.Y * y, C.Z + perp.Z * y);
                    List<DbPt> hProf = new List<DbPt>(16);
                    for (int i = 0; i < 16; i++)
                    {
                        double a = 2 * Math.PI * i / 16.0;
                        hProf.Add(new DbPt(hc.X + dir.X * r * Math.Cos(a) + perp.X * r * Math.Sin(a),
                                           hc.Y + dir.Y * r * Math.Cos(a) + perp.Y * r * Math.Sin(a), hc.Z + perp.Z * r * Math.Sin(a)));
                    }
                    solids.Add(new Solid(hProf, BoltHoleDepth, norm));
                }

            return solids;
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 3) return;
            GetLocalFrame(out DbPt C, out DbPt dir, out DbPt norm, out DbPt perp);

            double T = PlateThickness, G = GrooveDepth, r = BoltDiameter / 2.0;
            double hw = PlateWidth / 2.0, hl = LegLength / 2.0;
            double recess = G - T;

            DbPt p1 = new DbPt(C.X + dir.X * hw + perp.X * hl + norm.X * recess, C.Y + dir.Y * hw + perp.Y * hl + norm.Y * recess, C.Z + perp.Z * hl + norm.Z * recess);
            DbPt p2 = new DbPt(C.X - dir.X * hw + perp.X * hl + norm.X * recess, C.Y - dir.Y * hw + perp.Y * hl + norm.Y * recess, C.Z + perp.Z * hl + norm.Z * recess);
            DbPt p3 = new DbPt(C.X - dir.X * hw - perp.X * hl + norm.X * recess, C.Y - dir.Y * hw - perp.Y * hl + norm.Y * recess, C.Z - perp.Z * hl + norm.Z * recess);
            DbPt p4 = new DbPt(C.X + dir.X * hw - perp.X * hl + norm.X * recess, C.Y + dir.Y * hw - perp.Y * hl + norm.Y * recess, C.Z - perp.Z * hl + norm.Z * recess);

            List<DbPt> prof = new List<DbPt>(16) { p1, p2, p3, p4 };
            Solid plateSolid = new Solid(prof, T, norm);
            var drillTools = new List<Solid>();

            if (LightweightMode)
            {
                _solid = plateSolid;
                if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
                return;
            }

            double[] xO = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double[] zO = EffectiveZOffsets;

            foreach (double x in xO)
                foreach (double y in zO)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + perp.X * y + norm.X * (recess - 1.0), C.Y + dir.Y * x + perp.Y * y + norm.Y * (recess - 1.0), C.Z + perp.Z * y + norm.Z * (recess - 1.0));
                    List<DbPt> hProf = new List<DbPt>(16);
                    for (int i = 0; i < 16; i++)
                    {
                        double a = 2 * Math.PI * i / 16.0;
                        hProf.Add(new DbPt(hc.X + dir.X * r * Math.Cos(a) + perp.X * r * Math.Sin(a),
                                           hc.Y + dir.Y * r * Math.Cos(a) + perp.Y * r * Math.Sin(a), hc.Z + perp.Z * r * Math.Sin(a)));
                    }
                    Solid hole = new Solid(hProf, T + 2.0, norm);
                    drillTools.Add(hole);
                }

            _solid = CompleteNativeQuantityEvaluator.DrillPlate(plateSolid, drillTools, UniqueId);
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        public override void DataLoad(BinaryReader br)
        {
            IsInitializing = true;
            int ver = br.ReadInt32();
            if (ver >= 1)
            {
                PlateWidth = br.ReadDouble();
                LegLength = br.ReadDouble();
                PlateThickness = br.ReadDouble();
                BoltDiameter = br.ReadDouble();
                EdgeDist = br.ReadDouble();
                GrooveExt = br.ReadDouble();
                GrooveDepth = br.ReadDouble();
                BoltHoleDepth = br.ReadDouble();
            }
            if (ver >= 2)
            {
                Suppress2D = br.ReadBoolean();
                int offsetCount = br.ReadInt32();
                CustomZOffsets = new List<double>();
                for (int i = 0; i < offsetCount; i++) CustomZOffsets.Add(br.ReadDouble());
                LightweightMode = br.ReadBoolean();
                LayoutSourceWallUid = br.ReadString();
                LayoutUpperWallUid = br.ReadString();
                LayoutSignature = br.ReadString();
                LayoutAssemblyId = br.ReadString();
            }
            _if3D = true;
            if (ConPts != null && ConPts.Count >= 3)
            {
                Activate();
                CalSolid();
            }
            IsInitializing = false;
        }

        public override void DataSave(BinaryWriter bw)
        {
            bw.Write(Version);
            bw.Write(PlateWidth);
            bw.Write(LegLength);
            bw.Write(PlateThickness);
            bw.Write(BoltDiameter);
            bw.Write(EdgeDist);
            bw.Write(GrooveExt);
            bw.Write(GrooveDepth);
            bw.Write(BoltHoleDepth);
            bw.Write(Suppress2D);
            bw.Write(CustomZOffsets == null ? 0 : CustomZOffsets.Count);
            if (CustomZOffsets != null) foreach (double value in CustomZOffsets) bw.Write(value);
            bw.Write(LightweightMode);
            bw.Write(LayoutSourceWallUid ?? "");
            bw.Write(LayoutUpperWallUid ?? "");
            bw.Write(LayoutSignature ?? "");
            bw.Write(LayoutAssemblyId ?? "");
        }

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
