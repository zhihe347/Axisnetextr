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
    [DbElementAttribute("竖缝—L型钢板", MajorType.Str, "默认", true)]
    public class EbLShapedPlate : ApiElement
    {
        internal const double BoltEndDistance = 40.0;
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 23; } }
        [Browsable(false)] public string LayoutSignature {get;set;}="";
        private double grooveAxialOvercutMm=10;
        [Browsable(false)] public double GrooveAxialOvercutMm
        {
            get{return grooveAxialOvercutMm;}
            set{if(double.IsNaN(value)||double.IsInfinity(value)||value<0)throw new ArgumentOutOfRangeException(nameof(value));grooveAxialOvercutMm=value;NotifyRefresh();}
        }

        [Browsable(false)]
        public bool IsInitializing { get; set; } = false;

        private void NotifyRefresh()
        {
            if (IsInitializing) return;
            if (ConPts != null && ConPts.Count >= 5)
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

        #region 参数设定
        private double _leg1Length = 140.0, _leg2Length = 140.0;
        private double _cOffset1 = 0.0, _cOffset2 = 0.0;
        private double _gap1Start = 0.0, _gap1End = 0.0;
        private double _gap2Start = 0.0, _gap2End = 0.0;
        private double _height = 190.0, _thick = 6.0, _boltDia = 20.0;
        private double _gExt = 20.0, _gDepth = 20.0;

        [Category("1. 钢板尺寸"), DisplayName("肢1长度(mm)")] public double Leg1Length { get { return _leg1Length; } set { _leg1Length = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("肢2长度(mm)")] public double Leg2Length { get { return _leg2Length; } set { _leg2Length = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("钢板高度(mm)")] public double PlateHeight { get { return _height; } set { _height = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("钢板厚度(mm)")] public double PlateThickness { get { return _thick; } set { _thick = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("螺栓直径(mm)")] public double BoltDiameter { get { return _boltDia; } set { _boltDia = value; NotifyRefresh(); } }
        [Category("2. 操作凹槽"), DisplayName("外延宽度(mm)")] public double GrooveExtension { get { return _gExt; } set { _gExt = value; NotifyRefresh(); } }
        [Category("2. 操作凹槽"), DisplayName("凹槽深度(mm)")] public double GrooveDepth { get { return _gDepth; } set { _gDepth = value; NotifyRefresh(); } }

        [Category("3. 隐藏属性"), Browsable(false)] public double CornerOffset1 { get { return _cOffset1; } set { _cOffset1 = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double CornerOffset2 { get { return _cOffset2; } set { _cOffset2 = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double Gap1Start { get { return _gap1Start; } set { _gap1Start = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double Gap1End { get { return _gap1End; } set { _gap1End = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double Gap2Start { get { return _gap2Start; } set { _gap2Start = value; NotifyRefresh(); } }
        [Category("3. 隐藏属性"), Browsable(false)] public double Gap2End { get { return _gap2End; } set { _gap2End = value; NotifyRefresh(); } }
        #endregion

        public EbLShapedPlate() { _if3D = true; this.ColorIndex = 4; }

        public EbLShapedPlate(DbPt ptC, DbPt ptD1, DbPt ptN1, DbPt ptD2, DbPt ptN2) : this(ptC, ptD1, ptN1, ptD2, ptN2, false) { }
        public EbLShapedPlate(DbPt ptC, DbPt ptD1, DbPt ptN1, DbPt ptD2, DbPt ptN2, bool previewOnly)
        {
            _if3D = true; if (!previewOnly) this.ColorIndex = 4;
            ConPts.Add(ptC.EleCopy()); ConPts.Add(ptD1.EleCopy()); ConPts.Add(ptN1.EleCopy());
            ConPts.Add(ptD2.EleCopy()); ConPts.Add(ptN2.EleCopy());
        }

        private DbPt NormalizeVec(DbPt pt) { double len = Math.Sqrt(pt.X * pt.X + pt.Y * pt.Y + pt.Z * pt.Z); return len < 0.001 ? new DbPt(1, 0, 0) : new DbPt(pt.X / len, pt.Y / len, pt.Z / len); }

        private DbPt Intersect2D(DbPt p1, DbPt d1, DbPt p2, DbPt d2, double z)
        {
            double det = d1.X * d2.Y - d1.Y * d2.X;
            if (Math.Abs(det) < 0.0001) return new DbPt(p1.X, p1.Y, z);
            double t = ((p2.X - p1.X) * d2.Y - (p2.Y - p1.Y) * d2.X) / det;
            return new DbPt(p1.X + t * d1.X, p1.Y + t * d1.Y, z);
        }

        public List<DbPt> GetCutPts2D(double z = 0)
        {
            if (ConPts.Count < 5) return new List<DbPt>(16);
            DbPt C = ConPts[0];
            DbPt d1 = NormalizeVec(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, 0));
            DbPt n1 = NormalizeVec(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, 0));
            DbPt d2 = NormalizeVec(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, 0));
            DbPt n2 = NormalizeVec(new DbPt(ConPts[4].X - C.X, ConPts[4].Y - C.Y, 0));

            double G = GrooveDepth; double E = GrooveExtension; double T = PlateThickness; double outSafe = 20.0;

            DbPt p3 = Intersect2D(new DbPt(C.X + n1.X * G, C.Y + n1.Y * G, z), d1, new DbPt(C.X + n2.X * G, C.Y + n2.Y * G, z), d2, z);
            double proj3_d1 = (p3.X - C.X) * d1.X + (p3.Y - C.Y) * d1.Y;
            double end_d1 = proj3_d1 + Leg1Length;
            double proj3_d2 = (p3.X - C.X) * d2.X + (p3.Y - C.Y) * d2.Y;
            double end_d2 = proj3_d2 + Leg2Length;

            DbPt g0 = Intersect2D(new DbPt(C.X - n1.X * outSafe, C.Y - n1.Y * outSafe, z), d1, new DbPt(C.X - n2.X * outSafe, C.Y - n2.Y * outSafe, z), d2, z);
            DbPt g1 = new DbPt(C.X + d1.X * (end_d1 + E) - n1.X * outSafe, C.Y + d1.Y * (end_d1 + E) - n1.Y * outSafe, z);
            DbPt g2 = new DbPt(C.X + d1.X * (end_d1 + E) + n1.X * G, C.Y + d1.Y * (end_d1 + E) + n1.Y * G, z);
            DbPt g3 = p3;
            DbPt g4 = new DbPt(C.X + d2.X * (end_d2 + E) + n2.X * G, C.Y + d2.Y * (end_d2 + E) + n2.Y * G, z);
            DbPt g5 = new DbPt(C.X + d2.X * (end_d2 + E) - n2.X * outSafe, C.Y + d2.Y * (end_d2 + E) - n2.Y * outSafe, z);

            return new List<DbPt> { g0, g1, g2, g3, g4, g5 };
        }

        internal double GetLegEndDistance(int leg)
        {
            DbPt corner = ConPts[0];
            DbPt along = ConPts[leg == 1 ? 1 : 3];
            DbPt direction = NormalizeVec(new DbPt(along.X - corner.X, along.Y - corner.Y, 0));
            DbPt grooveEnd = GetCutPts2D(corner.Z)[leg == 1 ? 2 : 4];
            return (grooveEnd.X - corner.X) * direction.X + (grooveEnd.Y - corner.Y) * direction.Y - GrooveExtension;
        }

        // 核心修改：生成包含凹槽与穿透螺栓孔的集合
        public List<Solid> GetCutSolids3D()
        {
            List<Solid> solids = new List<Solid>();
            if (ConPts.Count < 5) return solids;

            DbPt C = ConPts[0];
            DbPt d1 = NormalizeVec(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, 0));
            DbPt n1 = NormalizeVec(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, 0));
            DbPt d2 = NormalizeVec(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, 0));
            DbPt n2 = NormalizeVec(new DbPt(ConPts[4].X - C.X, ConPts[4].Y - C.Y, 0));

            // 1. 生成原本的浅凹槽
            double E = GrooveExtension; double gHeight = PlateHeight + 2 * E;
            double botZ = ConPts[0].Z - gHeight / 2.0 - GrooveAxialOvercutMm;
            List<DbPt> profilePts = GetCutPts2D(botZ);
            if (profilePts.Count > 0)
            {
                solids.Add(new Solid(profilePts, gHeight + 2*GrooveAxialOvercutMm, new DbPt(0, 0, 1)));
            }

            // 2. 生成向两堵墙内部穿透的螺栓孔 (深度固定为 400.0)
            double G = GrooveDepth;
            double bRad = BoltDiameter / 2.0;

            DbPt p3 = Intersect2D(new DbPt(C.X + n1.X * G, C.Y + n1.Y * G, C.Z), d1, new DbPt(C.X + n2.X * G, C.Y + n2.Y * G, C.Z), d2, C.Z);
            double proj3_d1 = (p3.X - C.X) * d1.X + (p3.Y - C.Y) * d1.Y;
            double end_d1 = proj3_d1 + Leg1Length;
            double proj3_d2 = (p3.X - C.X) * d2.X + (p3.Y - C.Y) * d2.Y;
            double end_d2 = proj3_d2 + Leg2Length;

            Action<double, DbPt, DbPt> subVerticalHoles = (end_d, dir, norm) => {
                double activeCenter = end_d - BoltEndDistance;
                foreach (double zOff in new[] { -PlateHeight * 0.25, PlateHeight * 0.25 })
                {
                    DbPt hc = new DbPt(C.X + dir.X * activeCenter + norm.X * G, C.Y + dir.Y * activeCenter + norm.Y * G, C.Z + zOff);
                    List<DbPt> hProf = new List<DbPt>(16);
                    DbPt tDir = new DbPt(-norm.Y, norm.X, 0);
                    for (int i = 0; i < 16; i++)
                    {
                        double a = 2 * Math.PI * i / 16.0;
                        hProf.Add(new DbPt(hc.X + tDir.X * bRad * Math.Cos(a), hc.Y + tDir.Y * bRad * Math.Cos(a), hc.Z + bRad * Math.Sin(a)));
                    }
                    // 以400深度沿法线切入墙体
                    solids.Add(new Solid(hProf, 400.0, norm));
                }
            };

            subVerticalHoles(end_d1, d1, n1);
            subVerticalHoles(end_d2, d2, n2);

            return solids;
        }

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 5) return;

            DbPt C = ConPts[0];
            DbPt d1 = NormalizeVec(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, 0));
            DbPt n1 = NormalizeVec(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, 0));
            DbPt d2 = NormalizeVec(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, 0));
            DbPt n2 = NormalizeVec(new DbPt(ConPts[4].X - C.X, ConPts[4].Y - C.Y, 0));

            double z = C.Z; double G = GrooveDepth; double T = PlateThickness; double E = GrooveExtension;

            DbPt p0 = Intersect2D(new DbPt(C.X + n1.X * (G - T), C.Y + n1.Y * (G - T), z), d1, new DbPt(C.X + n2.X * (G - T), C.Y + n2.Y * (G - T), z), d2, z);
            DbPt p3 = Intersect2D(new DbPt(C.X + n1.X * G, C.Y + n1.Y * G, z), d1, new DbPt(C.X + n2.X * G, C.Y + n2.Y * G, z), d2, z);

            double proj3_d1 = (p3.X - C.X) * d1.X + (p3.Y - C.Y) * d1.Y;
            double end_d1 = proj3_d1 + Leg1Length;
            double proj3_d2 = (p3.X - C.X) * d2.X + (p3.Y - C.Y) * d2.Y;
            double end_d2 = proj3_d2 + Leg2Length;

            DbPt p1 = new DbPt(C.X + d1.X * end_d1 + n1.X * (G - T), C.Y + d1.Y * end_d1 + n1.Y * (G - T), z);
            DbPt p2 = new DbPt(C.X + d1.X * end_d1 + n1.X * G, C.Y + d1.Y * end_d1 + n1.Y * G, z);
            DbPt p5 = new DbPt(C.X + d2.X * end_d2 + n2.X * (G - T), C.Y + d2.Y * end_d2 + n2.Y * (G - T), z);
            DbPt p4 = new DbPt(C.X + d2.X * end_d2 + n2.X * G, C.Y + d2.Y * end_d2 + n2.Y * G, z);

            DbPt e1 = new DbPt(C.X + d1.X * (end_d1 + E), C.Y + d1.Y * (end_d1 + E), z);
            DbPt e2 = new DbPt(C.X + d1.X * (end_d1 + E) + n1.X * G, C.Y + d1.Y * (end_d1 + E) + n1.Y * G, z);
            DbPt e5 = new DbPt(C.X + d2.X * (end_d2 + E), C.Y + d2.Y * (end_d2 + E), z);
            DbPt e4 = new DbPt(C.X + d2.X * (end_d2 + E) + n2.X * G, C.Y + d2.Y * (end_d2 + E) + n2.Y * G, z);

            foreach (var line in new[] { new DbLine(p0, p1), new DbLine(p1, p2), new DbLine(p4, p5), new DbLine(p5, p0) })
            {
                line.ColorIndex = 4; Lines.Add(line);
            }

            Lines.Add(new DbLine(e1, e2) { ColorIndex = 2 });
            Lines.Add(new DbLine(e2, p2) { ColorIndex = 2 });
            Lines.Add(new DbLine(e5, e4) { ColorIndex = 2 });
            Lines.Add(new DbLine(e4, p4) { ColorIndex = 2 });

            Action<DbPt, DbPt, double, double, DbPt> DrawSegmentedInnerEdge = (st, ed, gapStart, gapEnd, dir) => {
                double proj_st = (st.X - C.X) * dir.X + (st.Y - C.Y) * dir.Y;
                double proj_ed = (ed.X - C.X) * dir.X + (ed.Y - C.Y) * dir.Y;
                if (proj_st > proj_ed) { double temp = proj_st; proj_st = proj_ed; proj_ed = temp; DbPt ptTemp = st; st = ed; ed = ptTemp; }

                double clampedGapStart = Math.Max(proj_st, Math.Min(proj_ed, gapStart));
                double clampedGapEnd = Math.Max(proj_st, Math.Min(proj_ed, gapEnd));

                Func<double, DbPt> GetPtAtProj = (p) => {
                    if (Math.Abs(proj_ed - proj_st) < 0.001) return st;
                    double t = (p - proj_st) / (proj_ed - proj_st);
                    return new DbPt(st.X + (ed.X - st.X) * t, st.Y + (ed.Y - st.Y) * t, z);
                };

                DbPt pA = GetPtAtProj(clampedGapStart);
                DbPt pB = GetPtAtProj(clampedGapEnd);

                if (clampedGapStart > proj_st + 0.1) Lines.Add(new DbLine(st, pA) { ColorIndex = 2 });
                if (clampedGapEnd > clampedGapStart + 0.1) Lines.Add(new DbLine(pA, pB) { ColorIndex = 4 });
                if (proj_ed > clampedGapEnd + 0.1) Lines.Add(new DbLine(pB, ed) { ColorIndex = 2 });
            };

            DrawSegmentedInnerEdge(p3, p2, Gap1Start, Gap1End, d1);
            DrawSegmentedInnerEdge(p3, p4, Gap2Start, Gap2End, d2);

            double bRad = BoltDiameter / 2.0;

            Action<double, DbPt, DbPt> drawBolts = (end_d, dir, norm) => {
                double activeCenter = end_d - BoltEndDistance;
                DbPt bc = new DbPt(C.X + dir.X * activeCenter + norm.X * (G - T / 2.0), C.Y + dir.Y * activeCenter + norm.Y * (G - T / 2.0), z);

                Circles.Add(new DbCircle(bc, bRad) { ColorIndex = 1 });
            };
            drawBolts(end_d1, d1, n1);
            drawBolts(end_d2, d2, n2);

            EleArea = new DbEleArea(this);
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 5) return;
            DbPt C = ConPts[0];
            DbPt d1 = NormalizeVec(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, 0));
            DbPt n1 = NormalizeVec(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, 0));
            DbPt d2 = NormalizeVec(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, 0));
            DbPt n2 = NormalizeVec(new DbPt(ConPts[4].X - C.X, ConPts[4].Y - C.Y, 0));

            double G = GrooveDepth, T = PlateThickness, botZ = C.Z - PlateHeight / 2.0;

            DbPt p0 = Intersect2D(new DbPt(C.X + n1.X * (G - T), C.Y + n1.Y * (G - T), botZ), d1, new DbPt(C.X + n2.X * (G - T), C.Y + n2.Y * (G - T), botZ), d2, botZ);
            DbPt p3 = Intersect2D(new DbPt(C.X + n1.X * G, C.Y + n1.Y * G, botZ), d1, new DbPt(C.X + n2.X * G, C.Y + n2.Y * G, botZ), d2, botZ);

            double proj3_d1 = (p3.X - C.X) * d1.X + (p3.Y - C.Y) * d1.Y;
            double end_d1 = proj3_d1 + Leg1Length;
            double proj3_d2 = (p3.X - C.X) * d2.X + (p3.Y - C.Y) * d2.Y;
            double end_d2 = proj3_d2 + Leg2Length;

            DbPt p1 = new DbPt(C.X + d1.X * end_d1 + n1.X * (G - T), C.Y + d1.Y * end_d1 + n1.Y * (G - T), botZ);
            DbPt p2 = new DbPt(C.X + d1.X * end_d1 + n1.X * G, C.Y + d1.Y * end_d1 + n1.Y * G, botZ);
            DbPt p5 = new DbPt(C.X + d2.X * end_d2 + n2.X * (G - T), C.Y + d2.Y * end_d2 + n2.Y * (G - T), botZ);
            DbPt p4 = new DbPt(C.X + d2.X * end_d2 + n2.X * G, C.Y + d2.Y * end_d2 + n2.Y * G, botZ);

            Solid plateSolid = new Solid(new List<DbPt> { p0, p1, p2, p3, p4, p5 }, PlateHeight, new DbPt(0, 0, 1));
            var drillTools = new List<Solid>();

            Action<double, DbPt, DbPt> subVerticalHoles = (end_d, dir, norm) => {
                double activeCenter = end_d - BoltEndDistance;

                foreach (double zOff in new[] { -PlateHeight * 0.25, PlateHeight * 0.25 })
                {
                    DbPt hc = new DbPt(C.X + dir.X * activeCenter + norm.X * (G - T / 2.0), C.Y + dir.Y * activeCenter + norm.Y * (G - T / 2.0), C.Z + zOff);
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
            };
            subVerticalHoles(end_d1, d1, n1);
            subVerticalHoles(end_d2, d2, n2);

            _solid = CompleteNativeQuantityEvaluator.DrillPlate(plateSolid, drillTools, UniqueId);
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        #region 基础序列化
        public override void DataSave(BinaryWriter bw) { bw.Write(Version); bw.Write(Leg1Length); bw.Write(Leg2Length); bw.Write(CornerOffset1); bw.Write(CornerOffset2); bw.Write(Gap1Start); bw.Write(Gap1End); bw.Write(Gap2Start); bw.Write(Gap2End); bw.Write(PlateHeight); bw.Write(PlateThickness); bw.Write(BoltDiameter); bw.Write(GrooveExtension); bw.Write(GrooveDepth); bw.Write(GrooveAxialOvercutMm); bw.Write(LayoutSignature??""); }
        public override void DataLoad(BinaryReader br)
        {
            IsInitializing = true;
            int ver = br.ReadInt32();
            if (ver >= 21)
            {
                Leg1Length = br.ReadDouble(); Leg2Length = br.ReadDouble(); CornerOffset1 = br.ReadDouble(); CornerOffset2 = br.ReadDouble(); Gap1Start = br.ReadDouble(); Gap1End = br.ReadDouble(); Gap2Start = br.ReadDouble(); Gap2End = br.ReadDouble(); PlateHeight = br.ReadDouble(); PlateThickness = br.ReadDouble(); BoltDiameter = br.ReadDouble(); GrooveExtension = br.ReadDouble(); GrooveDepth = br.ReadDouble();
            }
            else if (ver >= 16)
            {
                Leg1Length = br.ReadDouble(); Leg2Length = br.ReadDouble(); CornerOffset1 = br.ReadDouble(); CornerOffset2 = br.ReadDouble(); Gap1End = br.ReadDouble(); Gap2End = br.ReadDouble(); PlateHeight = br.ReadDouble(); PlateThickness = br.ReadDouble(); BoltDiameter = br.ReadDouble(); GrooveExtension = br.ReadDouble(); GrooveDepth = br.ReadDouble(); Gap1Start = 0; Gap2Start = 0;
            }

            grooveAxialOvercutMm=ver>=22?br.ReadDouble():10;
            LayoutSignature=ver>=23?br.ReadString():"";
            if(double.IsNaN(grooveAxialOvercutMm)||double.IsInfinity(grooveAxialOvercutMm)||grooveAxialOvercutMm<0)throw new InvalidDataException("Invalid groove axial overcut");
            _if3D = true;
            if (ConPts != null && ConPts.Count >= 5)
            {
                Activate();
                CalSolid();
            }
            IsInitializing = false;
        }

        public override void ProLoaded()
        {
            base.ProLoaded();
            if (ConPts == null || ConPts.Count < 5) return;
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

        public override DbElement EleCopy(bool cUid = false) { var e = new EbLShapedPlate{LayoutSignature=LayoutSignature}; PubCopy(e); e.Leg1Length = Leg1Length; e.Leg2Length = Leg2Length; e.CornerOffset1 = CornerOffset1; e.CornerOffset2 = CornerOffset2; e.Gap1Start = Gap1Start; e.Gap1End = Gap1End; e.Gap2Start = Gap2Start; e.Gap2End = Gap2End; e.PlateHeight = PlateHeight; e.PlateThickness = PlateThickness; e.BoltDiameter = BoltDiameter; e.GrooveExtension = GrooveExtension; e.GrooveDepth = GrooveDepth; e.grooveAxialOvercutMm=grooveAxialOvercutMm; if (cUid) e.UniqueId = Guid.NewGuid().ToString(); return e; }

        public override void FindCutReleEle(List<DbElement> cutReleEles, DbEleArea oldArea, View view = null)
        {
            if (CompleteConnectionOwnership.IsCutRefreshDeferred(this)) return;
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
            }
           
        }
        #endregion
    
