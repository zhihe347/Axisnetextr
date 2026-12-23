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
    [Serializable]
    [DbElementAttribute("直钢板螺栓", MajorType.Str, "默认", true)]
    public class EbStraightPlate : ApiElement
    {
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 11; } }
        // Legacy templates retain their extra boolean-cut allowance. The new
        // constraint workflow explicitly sets zero so physical groove extents
        // equal the checked plate height plus the two 20 mm groove margins.
        private double grooveAxialOvercutMm=10;
        [Browsable(false)] public double GrooveAxialOvercutMm
        {
            get{return grooveAxialOvercutMm;}
            set{if(double.IsNaN(value)||double.IsInfinity(value)||value<0)throw new ArgumentOutOfRangeException(nameof(value));grooveAxialOvercutMm=value;NotifyRefresh();}
        }

        [Browsable(false)]
        public bool Suppress2D { get; set; } = false;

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
                if (doc != null && this._view != null)
                {
                    try
                    {
                        List<EbWallPanel> wallsToUpdate = new List<EbWallPanel>();
                        foreach (DbElement ele in doc.GetElements(this._view))
                            if (ele is EbWallPanel wall && this.EleArea.IfCross(wall.EleArea)) wallsToUpdate.Add(wall);
                        foreach (EbWallPanel wall in wallsToUpdate) { wall.Activate(); wall.ElePreCut(); wall.EleCut(); wall.CalSolid(); }
                    }
                    catch { }
                }
            }
        }

        #region 属性面板参数
        private double _plateHeight = 190.0;
        private double _plateThickness = 6.0;
        private double _boltDiameter = 20.0;
        private double _grooveExtension = 20.0;
        private double _grooveDepth = 20.0;

        private double _leftW = 120.0;
        private double _rightW = 120.0;
        private double _leftBolt = 72.0;
        private double _rightBolt = 72.0;
        private double _gapStart = 0.0;
        private double _gapEnd = 0.0;

        [Category("1. 钢板尺寸"), DisplayName("1.钢板宽度(mm)")]
        public double PlateWidth { get { return _leftW + _rightW; } set { _leftW = value / 2.0; _rightW = value / 2.0; NotifyRefresh(); } }

        [Category("1. 钢板尺寸"), DisplayName("2.钢板高度(mm)")]
        public double PlateHeight { get { return _plateHeight; } set { _plateHeight = value; NotifyRefresh(); } }

        [Category("1. 钢板尺寸"), DisplayName("3.钢板厚度(mm)")]
        public double PlateThickness { get { return _plateThickness; } set { _plateThickness = value; NotifyRefresh(); } }

        [Category("1. 钢板尺寸"), DisplayName("4.螺栓孔距(mm)")]
        public double BoltSpacing { get { return _leftBolt + _rightBolt; } set { _leftBolt = value / 2.0; _rightBolt = value / 2.0; NotifyRefresh(); } }

        [Category("1. 钢板尺寸"), DisplayName("5.螺栓孔直径(mm)")]
        public double BoltDiameter { get { return _boltDiameter; } set { _boltDiameter = value; NotifyRefresh(); } }

        [Category("2. 操作凹槽"), DisplayName("外延宽度(mm)")]
        public double GrooveExtension { get { return _grooveExtension; } set { _grooveExtension = value; NotifyRefresh(); } }

        [Category("2. 操作凹槽"), DisplayName("凹槽深度(mm)")]
        public double GrooveDepth { get { return _grooveDepth; } set { _grooveDepth = value; NotifyRefresh(); } }

        [Category("3. 隐藏属性"), Browsable(false)] public double LeftW { get { return _leftW; } set { _leftW = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double RightW { get { return _rightW; } set { _rightW = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double LeftBolt { get { return _leftBolt; } set { _leftBolt = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double RightBolt { get { return _rightBolt; } set { _rightBolt = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double GapStart { get { return _gapStart; } set { _gapStart = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double GapEnd { get { return _gapEnd; } set { _gapEnd = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public List<double> CustomZOffsets { get; set; } = new List<double>();
        [Browsable(false)] public List<double> CustomRightZOffsets { get; set; } = new List<double>();
        [Browsable(false)] public double SecondGapStart { get; set; }
        [Browsable(false)] public double SecondGapEnd { get; set; }
        [Browsable(false)] public double ThroughWallThickness { get; set; }
        [Browsable(false)] public bool IsContinuousWallBackingPlate { get; set; }

        internal IReadOnlyList<double> GetBoltZOffsets(bool right)
        {
            if (right && CustomRightZOffsets?.Count > 0) return CustomRightZOffsets;
            if (CustomZOffsets?.Count > 0) return CustomZOffsets;
            return new[] { -PlateHeight / 4, PlateHeight / 4 };
        }
        #endregion

        public EbStraightPlate() { _if3D = true; this.ColorIndex = 4; }

        public EbStraightPlate(DbPt ptCenter, DbPt ptDir, DbPt ptNorm) : this(ptCenter, ptDir, ptNorm, false) { }
        public EbStraightPlate(DbPt ptCenter, DbPt ptDir, DbPt ptNorm, bool previewOnly)
        {
            _if3D = true; if (!previewOnly) this.ColorIndex = 4;
            ConPts.Add(ptCenter.EleCopy()); ConPts.Add(ptDir.EleCopy()); ConPts.Add(ptNorm.EleCopy());
        }

        private DbPt NormalizeVec(DbPt pt)
        {
            double len = Math.Sqrt(pt.X * pt.X + pt.Y * pt.Y + pt.Z * pt.Z);
            if (len < 0.000001) return new DbPt(1, 0, 0);
            return new DbPt(pt.X / len, pt.Y / len, pt.Z / len);
        }

        public List<DbPt> GetCutPts2D(double z = 0)
        {
            if (ConPts.Count < 3) return new List<DbPt>(16);
            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - ConPts[0].X, ConPts[1].Y - ConPts[0].Y, 0));
            DbPt norm = NormalizeVec(new DbPt(ConPts[2].X - ConPts[0].X, ConPts[2].Y - ConPts[0].Y, 0));

            double E = GrooveExtension; double G = GrooveDepth;
            double outSafe = 20.0;

            DbPt p1 = new DbPt(center.X - dir.X * (LeftW + E) - norm.X * outSafe, center.Y - dir.Y * (LeftW + E) - norm.Y * outSafe, z);
            DbPt p2 = new DbPt(center.X - dir.X * (LeftW + E) + norm.X * G, center.Y - dir.Y * (LeftW + E) + norm.Y * G, z);
            DbPt p3 = new DbPt(center.X + dir.X * (RightW + E) + norm.X * G, center.Y + dir.Y * (RightW + E) + norm.Y * G, z);
            DbPt p4 = new DbPt(center.X + dir.X * (RightW + E) - norm.X * outSafe, center.Y + dir.Y * (RightW + E) - norm.Y * outSafe, z);

            return new List<DbPt> { p1, p2, p3, p4 };
        }

        // 核心修改：生成包含凹槽与穿透螺栓孔的集合
        public List<Solid> GetCutSolids3D() { return BuildCutSolids3D(false); }
        public List<Solid> GetDrawingCutSolids3D() { return BuildCutSolids3D(true); }
        private List<Solid> BuildCutSolids3D(bool includeLightweight)
        {
            List<Solid> solids = new List<Solid>();
            if (LightweightMode && !includeLightweight) return solids;
            if (ConPts.Count < 3) return solids;

            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - ConPts[0].X, ConPts[1].Y - ConPts[0].Y, 0));
            DbPt norm = NormalizeVec(new DbPt(ConPts[2].X - ConPts[0].X, ConPts[2].Y - ConPts[0].Y, 0));

            // 1. 生成原本的浅凹槽
            double E = GrooveExtension; double gHeight = PlateHeight + 2 * E;
            double botZ = ConPts[0].Z - gHeight / 2.0 - GrooveAxialOvercutMm;
            List<DbPt> profilePts = GetCutPts2D(botZ);
            if (profilePts.Count > 0)
            {
                solids.Add(new Solid(profilePts, gHeight + 2*GrooveAxialOvercutMm, new DbPt(0, 0, 1)));
            }

            // 对穿配板按墙板厚度开孔。既有连接保留原有切孔深度。
            double G = GrooveDepth;
            double depth = ThroughWallThickness > G ? ThroughWallThickness - G + 1 : 400.0;
            double[] x_offs = { -LeftBolt, RightBolt };
            for (int column = 0; column < x_offs.Length; column++)
            {
                double x = x_offs[column];
                foreach (double zOff in GetBoltZOffsets(column == 1))
                {
                    DbPt hc = new DbPt(center.X + dir.X * x + norm.X * G, center.Y + dir.Y * x + norm.Y * G, center.Z + zOff);
                    List<DbPt> hProf = new List<DbPt>(16);
                    DbPt tDir = new DbPt(-norm.Y, norm.X, 0);
                    for (int i = 0; i < 16; i++)
                    {
                        double a = 2 * Math.PI * i / 16.0;
                        hProf.Add(new DbPt(hc.X + tDir.X * (BoltDiameter / 2) * Math.Cos(a), hc.Y + tDir.Y * (BoltDiameter / 2) * Math.Cos(a), hc.Z + (BoltDiameter / 2) * Math.Sin(a)));
                    }
                    solids.Add(new Solid(hProf, depth, norm));
                }
            }
            return solids;
        }

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 3) return;
            if (Suppress2D) { EleArea = new DbEleArea(this); return; }

            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - ConPts[0].X, ConPts[1].Y - ConPts[0].Y, 0));
            DbPt norm = NormalizeVec(new DbPt(ConPts[2].X - ConPts[0].X, ConPts[2].Y - ConPts[0].Y, 0));

            double z = center.Z; double G = GrooveDepth; double T = PlateThickness; double E = GrooveExtension;

            DbPt p0 = new DbPt(center.X - dir.X * LeftW + norm.X * (G - T), center.Y - dir.Y * LeftW + norm.Y * (G - T), z);
            DbPt p1 = new DbPt(center.X + dir.X * RightW + norm.X * (G - T), center.Y + dir.Y * RightW + norm.Y * (G - T), z);
            DbPt p2 = new DbPt(p1.X + norm.X * T, p1.Y + norm.Y * T, z);
            DbPt p3 = new DbPt(p0.X + norm.X * T, p0.Y + norm.Y * T, z);

            Lines.Add(new DbLine(p0, p1) { ColorIndex = 4 });
            Lines.Add(new DbLine(p1, p2) { ColorIndex = 4 });
            Lines.Add(new DbLine(p3, p0) { ColorIndex = 4 });

            DbPt e0 = new DbPt(center.X - dir.X * (LeftW + E), center.Y - dir.Y * (LeftW + E), z);
            DbPt e3 = new DbPt(e0.X + norm.X * G, e0.Y + norm.Y * G, z);
            DbPt e1 = new DbPt(center.X + dir.X * (RightW + E), center.Y + dir.Y * (RightW + E), z);
            DbPt e2 = new DbPt(e1.X + norm.X * G, e1.Y + norm.Y * G, z);

            Lines.Add(new DbLine(e0, e3) { ColorIndex = 3 });
            Lines.Add(new DbLine(e3, p3) { ColorIndex = 3 });
            Lines.Add(new DbLine(e1, e2) { ColorIndex = 3 });
            Lines.Add(new DbLine(e2, p2) { ColorIndex = 3 });

            Action<DbPt, DbPt> DrawSegmentedInnerEdge = (st, ed) => {
                double proj_st = (st.X - center.X) * dir.X + (st.Y - center.Y) * dir.Y;
                double proj_ed = (ed.X - center.X) * dir.X + (ed.Y - center.Y) * dir.Y;

                if (proj_st > proj_ed)
                {
                    double temp = proj_st; proj_st = proj_ed; proj_ed = temp;
                    DbPt ptTemp = st; st = ed; ed = ptTemp;
                }

                Func<double, DbPt> GetPtAtProj = (p) => {
                    if (Math.Abs(proj_ed - proj_st) < 0.001) return st;
                    double t = (p - proj_st) / (proj_ed - proj_st);
                    return new DbPt(st.X + (ed.X - st.X) * t, st.Y + (ed.Y - st.Y) * t, z);
                };

                double cursor = proj_st;
                foreach (var gap in new[] { (Start: GapStart, End: GapEnd), (Start: SecondGapStart, End: SecondGapEnd) })
                {
                    double start = Math.Max(cursor, Math.Min(proj_ed, gap.Start));
                    double end = Math.Min(proj_ed, gap.End);
                    if (end <= start + 0.1) continue;
                    if (start > cursor + 0.1) Lines.Add(new DbLine(GetPtAtProj(cursor), GetPtAtProj(start)) { ColorIndex = 2 });
                    Lines.Add(new DbLine(GetPtAtProj(start), GetPtAtProj(end)) { ColorIndex = 4 });
                    cursor = end;
                }
                if (proj_ed > cursor + 0.1) Lines.Add(new DbLine(GetPtAtProj(cursor), ed) { ColorIndex = 2 });
            };

            DrawSegmentedInnerEdge(p3, p2);

            double bRad = BoltDiameter / 2.0;

            DbPt boltL = new DbPt(center.X - dir.X * LeftBolt + norm.X * (G - T / 2.0), center.Y - dir.Y * LeftBolt + norm.Y * (G - T / 2.0), z);
            DbPt boltR = new DbPt(center.X + dir.X * RightBolt + norm.X * (G - T / 2.0), center.Y + dir.Y * RightBolt + norm.Y * (G - T / 2.0), z);

            Circles.Add(new DbCircle(boltL, bRad) { ColorIndex = 1 });
            Circles.Add(new DbCircle(boltR, bRad) { ColorIndex = 1 });

            EleArea = new DbEleArea(this);
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 3) return;

            DbPt center = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - ConPts[0].X, ConPts[1].Y - ConPts[0].Y, 0));
            DbPt norm = NormalizeVec(new DbPt(ConPts[2].X - ConPts[0].X, ConPts[2].Y - ConPts[0].Y, 0));

            double G = GrooveDepth, T = PlateThickness, botZ = center.Z - PlateHeight / 2.0;

            List<DbPt> profilePts = new List<DbPt>(16);
            DbPt p0 = new DbPt(center.X - dir.X * LeftW + norm.X * (G - T), center.Y - dir.Y * LeftW + norm.Y * (G - T), botZ);
            DbPt p1 = new DbPt(center.X + dir.X * RightW + norm.X * (G - T), center.Y + dir.Y * RightW + norm.Y * (G - T), botZ);
            DbPt p2 = new DbPt(p1.X + norm.X * T, p1.Y + norm.Y * T, botZ);
            DbPt p3 = new DbPt(p0.X + norm.X * T, p0.Y + norm.Y * T, botZ);
            profilePts.Add(p0); profilePts.Add(p1); profilePts.Add(p2); profilePts.Add(p3);

            Solid plateSolid = new Solid(profilePts, PlateHeight, new DbPt(0, 0, 1));
            var drillTools = new List<Solid>();

            if (LightweightMode)
            {
                _solid = plateSolid;
                if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
                return;
            }

            double[] x_offs = { -LeftBolt, RightBolt };

            for (int column = 0; column < x_offs.Length; column++)
            {
                double x = x_offs[column];
                foreach (double zOff in GetBoltZOffsets(column == 1))
                {
                    DbPt hc = new DbPt(center.X + dir.X * x + norm.X * (G - T / 2.0), center.Y + dir.Y * x + norm.Y * (G - T / 2.0), center.Z + zOff);
                    List<DbPt> hProf = new List<DbPt>(16);
                    DbPt tDir = new DbPt(-norm.Y, norm.X, 0);
                    for (int i = 0; i < 16; i++)
                    {
                        double a = 2 * Math.PI * i / 16.0;
                        hProf.Add(new DbPt(hc.X + tDir.X * (BoltDiameter / 2) * Math.Cos(a) - norm.X * 10, hc.Y + tDir.Y * (BoltDiameter / 2) * Math.Cos(a) - norm.Y * 10, hc.Z + (BoltDiameter / 2) * Math.Sin(a)));
                    }
                    Solid holeSolid = new Solid(hProf, T + 20, norm);
                    drillTools.Add(holeSolid);
                }
            }
            _solid = CompleteNativeQuantityEvaluator.DrillPlate(plateSolid, drillTools, UniqueId);
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        #region 基础方法
        public override void DataSave(BinaryWriter bw)
        {
            bw.Write(Version); bw.Write(PlateHeight); bw.Write(PlateThickness);
            bw.Write(BoltDiameter); bw.Write(GrooveExtension); bw.Write(GrooveDepth);
            bw.Write(LeftW); bw.Write(RightW); bw.Write(LeftBolt); bw.Write(RightBolt);
            bw.Write(GapStart); bw.Write(GapEnd);
            bw.Write(Suppress2D);
            bw.Write(CustomZOffsets == null ? 0 : CustomZOffsets.Count);
            if (CustomZOffsets != null) foreach (double value in CustomZOffsets) bw.Write(value);
            bw.Write(LightweightMode);
            bw.Write(LayoutSourceWallUid ?? "");
            bw.Write(LayoutUpperWallUid ?? "");
            bw.Write(LayoutSignature ?? "");
            bw.Write(LayoutAssemblyId ?? "");
            bw.Write(GrooveAxialOvercutMm);
            bw.Write(CustomRightZOffsets?.Count ?? 0);
            if (CustomRightZOffsets != null) foreach (double value in CustomRightZOffsets) bw.Write(value);
            bw.Write(SecondGapStart); bw.Write(SecondGapEnd);
            bw.Write(ThroughWallThickness);
            bw.Write(IsContinuousWallBackingPlate);
        }

        public override void DataLoad(BinaryReader br)
        {
            IsInitializing = true;
            int ver = br.ReadInt32();
            if (ver >= 7)
            {
                PlateHeight = br.ReadDouble(); PlateThickness = br.ReadDouble();
                BoltDiameter = br.ReadDouble(); GrooveExtension = br.ReadDouble(); GrooveDepth = br.ReadDouble();
                LeftW = br.ReadDouble(); RightW = br.ReadDouble();
                LeftBolt = br.ReadDouble(); RightBolt = br.ReadDouble();
                GapStart = br.ReadDouble(); GapEnd = br.ReadDouble();
                if (ver >= 8) { Suppress2D = br.ReadBoolean(); }
                if (ver >= 9)
                {
                    int offsetCount = br.ReadInt32();
                    CustomZOffsets = new List<double>();
                    for (int i = 0; i < offsetCount; i++) CustomZOffsets.Add(br.ReadDouble());
                    LightweightMode = br.ReadBoolean();
                    LayoutSourceWallUid = br.ReadString();
                    LayoutUpperWallUid = br.ReadString();
                    LayoutSignature = br.ReadString();
                    LayoutAssemblyId = br.ReadString();
                }
            }
            else
            {
                LeftW = 120.0; RightW = 120.0; LeftBolt = 72.0; RightBolt = 72.0;
            }

            grooveAxialOvercutMm=ver>=10?br.ReadDouble():10;
            if(double.IsNaN(grooveAxialOvercutMm)||double.IsInfinity(grooveAxialOvercutMm)||grooveAxialOvercutMm<0)throw new InvalidDataException("Invalid groove axial overcut");
            if (ver >= 11)
            {
                int count = br.ReadInt32();
                CustomRightZOffsets = new List<double>();
                for (int i = 0; i < count; i++) CustomRightZOffsets.Add(br.ReadDouble());
                SecondGapStart = br.ReadDouble(); SecondGapEnd = br.ReadDouble();
                ThroughWallThickness = br.ReadDouble();
                IsContinuousWallBackingPlate = br.ReadBoolean();
            }
            _if3D = true;
            if (ConPts != null && ConPts.Count >= 3)
            {
                Activate(); // 恢复面积
                CalSolid(); // 恢复实体
            }
            IsInitializing = false;
        }

        public override void ProLoaded()
        {
            base.ProLoaded();
            if (ConPts == null || ConPts.Count < 3) return;
            try
            {
                Document doc = this.GetDocument();
                if (doc != null && this._view != null)
                {
                    foreach (DbElement ele in new List<DbElement>(doc.GetElements(this._view)))
                    {
                        if (ele is EbWallPanel wall && this.EleArea != null && wall.EleArea != null && this.EleArea.IfCross(wall.EleArea))
                            wall.CalSolid();
                    }
                }
            }
            catch { }
        }

        public override DbElement EleCopy(bool changeUid = false)
        {
            EbStraightPlate ele = new EbStraightPlate();
            PubCopy(ele);
            ele.PlateHeight = PlateHeight; ele.PlateThickness = PlateThickness;
            ele.BoltDiameter = BoltDiameter; ele.GrooveExtension = GrooveExtension; ele.GrooveDepth = GrooveDepth;
            ele.LeftW = LeftW; ele.RightW = RightW; ele.LeftBolt = LeftBolt; ele.RightBolt = RightBolt;
            ele.GapStart = GapStart; ele.GapEnd = GapEnd;
            ele.Suppress2D = this.Suppress2D;
            ele.CustomZOffsets = CustomZOffsets == null ? new List<double>() : new List<double>(CustomZOffsets);
            ele.CustomRightZOffsets = CustomRightZOffsets == null ? new List<double>() : new List<double>(CustomRightZOffsets);
            ele.SecondGapStart = SecondGapStart; ele.SecondGapEnd = SecondGapEnd;
            ele.ThroughWallThickness = ThroughWallThickness;
            ele.IsContinuousWallBackingPlate = IsContinuousWallBackingPlate;
            ele.LightweightMode = LightweightMode;
            ele.LayoutSourceWallUid = LayoutSourceWallUid;
            ele.LayoutUpperWallUid = LayoutUpperWallUid;
            ele.LayoutSignature = LayoutSignature;
            ele.LayoutAssemblyId = LayoutAssemblyId;
            ele.grooveAxialOvercutMm=grooveAxialOvercutMm;
            if (changeUid) ele.UniqueId = Guid.NewGuid().ToString();
            return ele;
        }

        public override void EleTips(out string str1, out string str2) { str1 = "直钢板螺栓连接件"; str2 = $"宽:{Math.Round(PlateWidth)} 孔距:{Math.Round(BoltSpacing)} 孔径:{BoltDiameter}"; }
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
                    if (ele is EbWallPanel wall)
                    {
                        bool nowCross = this.EleArea != null && this.EleArea.IfCross(wall.EleArea);
                        bool oldCross = oldArea != null && oldArea.IfCross(wall.EleArea);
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
                    if (ele is EbWallPanel && this.EleArea.IfCross(ele.EleArea))
                        affected.Add(ele);
                }
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() => { foreach (var e in affected) { try { if (e is EbWallPanel w) { w.EleCut(); w.CalSolid(); } } catch { } } }));
            }
            catch { }
        }
        #endregion
    }
}
