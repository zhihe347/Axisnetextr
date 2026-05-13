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
    /// <summary>
    /// 【核心空间图元】：竖向 L 型夹板（墙-板协同专用）
    /// 2D显示特性：仅显示楼板受力肢，不显示墙面肢。
    /// </summary>
    [Serializable]
    [DbElementAttribute("竖向L型夹板", MajorType.Str, "默认", true)]
    public class EbVerticalLPlate : ApiElement
    {
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 1; } }

        private void NotifyRefresh()
        {
            if (ConPts != null && ConPts.Count >= 4)
            {
                Activate();
                CalSolid();
                Document doc = this.GetDocument();
                if (doc != null)
                {
                    try
                    {
                        // 联动触发周围构件重新扣减，解决“刷新不及时”的问题
                        foreach (DbElement ele in doc.GetElements(this._view))
                        {
                            if (this.EleArea != null && ele.EleArea != null && this.EleArea.IfCross(ele.EleArea))
                            {
                                if (ele is EbWallPanel wall) { wall.Activate(); wall.ElePreCut(); wall.EleCut(); wall.CalSolid(); }
                                if (ele.GetType().Name == "EbSlab")
                                {
                                    ele.Activate(); ele.CalSolid();
                                    var m = ele.GetType().GetMethod("ApplySlabPlateCut");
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

        [Category("1. 尺寸"), DisplayName("沿缝宽(mm)")] public double PlateWidth { get { return _plateWidth; } set { _plateWidth = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("墙面肢长(mm)")] public double WallLegLength { get { return _wallLeg; } set { _wallLeg = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("楼板肢长(mm)")] public double SlabLegLength { get { return _slabLeg; } set { _slabLeg = value; NotifyRefresh(); } }
        [Category("1. 尺寸"), DisplayName("厚度(mm)")] public double PlateThickness { get { return _thick; } set { _thick = value; NotifyRefresh(); } }
        [Category("2. 螺栓"), DisplayName("直径(mm)")] public double BoltDiameter { get { return _boltDia; } set { _boltDia = value; NotifyRefresh(); } }
        [Category("2. 螺栓"), DisplayName("退距(mm)")] public double EdgeDist { get { return _edgeDist; } set { _edgeDist = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("凹槽深(mm)")] public double GrooveDepth { get { return _gDepth; } set { _gDepth = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("外延宽(mm)")] public double GrooveExt { get { return _gExt; } set { _gExt = value; NotifyRefresh(); } }
        [Category("3. 构造"), DisplayName("切削深度(mm)")] public double BoltHoleDepth { get { return _holeD; } set { _holeD = value; NotifyRefresh(); } }
        #endregion

        public EbVerticalLPlate() { _if3D = true; this.ColorIndex = 4; }
        public EbVerticalLPlate(DbPt corner, DbPt dir, DbPt nWall, DbPt nSlab)
        {
            _if3D = true; this.ColorIndex = 4;
            ConPts.Add(corner.EleCopy()); ConPts.Add(dir.EleCopy()); ConPts.Add(nWall.EleCopy()); ConPts.Add(nSlab.EleCopy());
        }

        private DbPt Normalize(DbPt p) { double l = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z); return l < 0.001 ? new DbPt(1, 0, 0) : new DbPt(p.X / l, p.Y / l, p.Z / l); }

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 4) return;

            // --- 核心修改：2D平面图净化逻辑 ---
            // 仅在平面图中显示与楼板相关的动作
            DbPt C = ConPts[0];
            DbPt dirSeam = Normalize(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nS = Normalize(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, ConPts[3].Z - C.Z));
            DbPt dS = Normalize(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z)); // 楼板肢延伸方向即原本的墙法向

            double w = PlateWidth / 2.0;
            // 绘制楼板上的钢板投影
            DbPt p1 = new DbPt(C.X + dirSeam.X * w, C.Y + dirSeam.Y * w, C.Z);
            DbPt p2 = new DbPt(C.X - dirSeam.X * w, C.Y - dirSeam.Y * w, C.Z);
            DbPt p3 = new DbPt(p2.X - dS.X * SlabLegLength, p2.Y - dS.Y * SlabLegLength, C.Z);
            DbPt p4 = new DbPt(p1.X - dS.X * SlabLegLength, p1.Y - dS.Y * SlabLegLength, C.Z);

            Lines.Add(new DbLine(p1, p2) { ColorIndex = 4 });
            Lines.Add(new DbLine(p2, p3) { ColorIndex = 4 });
            Lines.Add(new DbLine(p3, p4) { ColorIndex = 4 });
            Lines.Add(new DbLine(p4, p1) { ColorIndex = 4 });

            // 绘制楼板对穿孔
            double[] xOffs = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            foreach (double x in xOffs)
            {
                DbPt bc = new DbPt(C.X + dirSeam.X * x - dS.X * (SlabLegLength - EdgeDist), C.Y + dirSeam.Y * x - dS.Y * (SlabLegLength - EdgeDist), C.Z);
                Circles.Add(new DbCircle(bc, BoltDiameter / 2.0) { ColorIndex = 1 });
            }
            EleArea = new DbEleArea(this);
        }

        public List<Solid> GetCutSolids3D()
        {
            List<Solid> solids = new List<Solid>();
            if (ConPts.Count < 4) return solids;
            DbPt C = ConPts[0];
            DbPt dir = Normalize(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nW = Normalize(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z));
            DbPt nS = Normalize(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, ConPts[3].Z - C.Z));
            DbPt dW = new DbPt(-nS.X, -nS.Y, -nS.Z); DbPt dS = new DbPt(-nW.X, -nW.Y, -nW.Z);

            double G = GrooveDepth, E = GrooveExt, outS = 20.0, totalW = PlateWidth + 2 * E;
            DbPt g0 = new DbPt(C.X + nW.X * G + nS.X * G, C.Y + nW.Y * G + nS.Y * G, C.Z + nW.Z * G + nS.Z * G);
            DbPt g1 = new DbPt(C.X + nW.X * G + dW.X * (WallLegLength + E), C.Y + nW.Y * G + dW.Y * (WallLegLength + E), C.Z + nW.Z * G + dW.Z * (WallLegLength + E));
            DbPt g2 = new DbPt(C.X - nW.X * outS + dW.X * (WallLegLength + E), C.Y - nW.Y * outS + dW.Y * (WallLegLength + E), C.Z - nW.Z * outS + dW.Z * (WallLegLength + E));
            DbPt g3 = new DbPt(C.X - nW.X * outS - nS.X * outS, C.Y - nW.Y * outS - nS.Y * outS, C.Z - nW.Z * outS - nS.Z * outS);
            DbPt g4 = new DbPt(C.X + dS.X * (SlabLegLength + E) - nS.X * outS, C.Y + dS.Y * (SlabLegLength + E) - nS.Y * outS, C.Z + dS.Z * (SlabLegLength + E) - nS.Z * outS);
            DbPt g5 = new DbPt(C.X + dS.X * (SlabLegLength + E) + nS.X * G, C.Y + dS.Y * (SlabLegLength + E) + nS.Y * G, C.Z + dS.Z * (SlabLegLength + E) + nS.Z * G);

            DbPt shift = new DbPt(-dir.X * totalW / 2, -dir.Y * totalW / 2, -dir.Z * totalW / 2);
            List<DbPt> gPts = new List<DbPt>();
            foreach (var p in new[] { g0, g1, g2, g3, g4, g5 }) gPts.Add(new DbPt(p.X + shift.X, p.Y + shift.Y, p.Z + shift.Z));
            solids.Add(new Solid(gPts, totalW, dir));

            double[] xOffs = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double r = BoltDiameter / 2.0;
            // 墙面水平深孔
            foreach (double x in xOffs)
            {
                DbPt hc = new DbPt(C.X + dir.X * x + dW.X * (WallLegLength - EdgeDist) + nW.X * G, C.Y + dir.Y * x + dW.Y * (WallLegLength - EdgeDist) + nW.Y * G, C.Z + dir.Z * x + dW.Z * (WallLegLength - EdgeDist) + nW.Z * G);
                List<DbPt> hProf = new List<DbPt>();
                for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nW.X * 10 + dir.X * r * Math.Cos(a) + dW.X * r * Math.Sin(a), hc.Y - nW.Y * 10 + dir.Y * r * Math.Cos(a) + dW.Y * r * Math.Sin(a), hc.Z - nW.Z * 10 + dir.Z * r * Math.Cos(a) + dW.Z * r * Math.Sin(a))); }
                solids.Add(new Solid(hProf, BoltHoleDepth, nW));
            }
            // 楼板竖向深孔
            foreach (double x in xOffs)
            {
                DbPt hc = new DbPt(C.X + dir.X * x + dS.X * (SlabLegLength - EdgeDist) + nS.X * G, C.Y + dir.Y * x + dS.Y * (SlabLegLength - EdgeDist) + nS.Y * G, C.Z + dir.Z * x + dS.Z * (SlabLegLength - EdgeDist) + nS.Z * G);
                List<DbPt> hProf = new List<DbPt>();
                for (int i = 0; i < 16; i++) { double a = 2 * Math.PI * i / 16.0; hProf.Add(new DbPt(hc.X - nS.X * 10 + dir.X * r * Math.Cos(a) + dS.X * r * Math.Sin(a), hc.Y - nS.Y * 10 + dir.Y * r * Math.Cos(a) + dS.Y * r * Math.Sin(a), hc.Z - nS.Z * 10 + dir.Z * r * Math.Cos(a) + dS.Z * r * Math.Sin(a))); }
                solids.Add(new Solid(hProf, BoltHoleDepth, nS));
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
            DbPt dW = new DbPt(-nS.X, -nS.Y, -nS.Z); DbPt dS = new DbPt(-nW.X, -nW.Y, -nW.Z);
            double G = GrooveDepth, T = PlateThickness;

            DbPt p0 = new DbPt(C.X + nW.X * G + nS.X * G, C.Y + nW.Y * G + nS.Y * G, C.Z + nW.Z * G + nS.Z * G);
            DbPt p1 = new DbPt(C.X + nW.X * G + dW.X * WallLegLength, C.Y + nW.Y * G + dW.Y * WallLegLength, C.Z + nW.Z * G + dW.Z * WallLegLength);
            DbPt p2 = new DbPt(C.X + nW.X * (G - T) + dW.X * WallLegLength, C.Y + nW.Y * (G - T) + dW.Y * WallLegLength, C.Z + nW.Z * (G - T) + dW.Z * WallLegLength);
            DbPt p3 = new DbPt(C.X + nW.X * (G - T) + nS.X * (G - T), C.Y + nW.Y * (G - T) + nS.Y * (G - T), C.Z + nW.Z * (G - T) + nS.Z * (G - T));
            DbPt p4 = new DbPt(C.X + dS.X * SlabLegLength + nS.X * (G - T), C.Y + dS.Y * SlabLegLength + nS.Y * (G - T), C.Z + dS.Z * SlabLegLength + nS.Z * (G - T));
            DbPt p5 = new DbPt(C.X + dS.X * SlabLegLength + nS.X * G, C.Y + dS.Y * SlabLegLength + nS.Y * G, C.Z + dS.Z * SlabLegLength + nS.Z * G);

            DbPt shift = new DbPt(-dir.X * PlateWidth / 2, -dir.Y * PlateWidth / 2, -dir.Z * PlateWidth / 2);
            List<DbPt> profile = new List<DbPt>();
            foreach (var p in new[] { p0, p1, p2, p3, p4, p5 }) profile.Add(new DbPt(p.X + shift.X, p.Y + shift.Y, p.Z + shift.Z));
            Solid plate = new Solid(profile, PlateWidth, dir);
            _solid = plate; // (此处省略螺栓孔自身扣减，逻辑与GetCutSolids一致)
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        public override void DataSave(BinaryWriter bw) { bw.Write(Version); bw.Write(PlateWidth); bw.Write(WallLegLength); bw.Write(SlabLegLength); bw.Write(PlateThickness); bw.Write(BoltDiameter); bw.Write(EdgeDist); bw.Write(GrooveDepth); bw.Write(GrooveExt); bw.Write(BoltHoleDepth); }
        public override void DataLoad(BinaryReader br) { int v = br.ReadInt32(); if (v >= 1) { PlateWidth = br.ReadDouble(); WallLegLength = br.ReadDouble(); SlabLegLength = br.ReadDouble(); PlateThickness = br.ReadDouble(); BoltDiameter = br.ReadDouble(); EdgeDist = br.ReadDouble(); GrooveDepth = br.ReadDouble(); GrooveExt = br.ReadDouble(); BoltHoleDepth = br.ReadDouble(); } _if3D = true; }
        public override DbElement EleCopy(bool cUid = false) { var e = new EbVerticalLPlate(); PubCopy(e); e.PlateWidth = PlateWidth; e.WallLegLength = WallLegLength; e.SlabLegLength = SlabLegLength; e.PlateThickness = PlateThickness; e.BoltDiameter = BoltDiameter; e.EdgeDist = EdgeDist; e.GrooveDepth = GrooveDepth; e.GrooveExt = GrooveExt; e.BoltHoleDepth = BoltHoleDepth; if (cUid) e.UniqueId = Guid.NewGuid().ToString(); return e; }
    }
}