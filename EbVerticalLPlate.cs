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
    /// 【核心空间图元】：竖向 L 型夹板（用于墙-板-墙节点内侧）
    /// 控制点说明：
    /// ConPts[0] - 角点原点 (Corner)
    /// ConPts[1] - 沿缝隙走向的方向点 (Seam Direction)
    /// ConPts[2] - 指向墙体内部的法向点 (Normal into Wall)
    /// ConPts[3] - 指向楼板内部的法向点 (Normal into Slab)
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
                if (doc != null && this._view != null)
                {
                    try
                    {
                        foreach (DbElement ele in doc.GetElements(this._view))
                        {
                            // 联动触发墙板扣减
                            if (ele is EbWallPanel wall && this.EleArea != null && wall.EleArea != null && this.EleArea.IfCross(wall.EleArea))
                            {
                                wall.Activate(); wall.ElePreCut(); wall.EleCut(); wall.CalSolid();
                            }
                            // 联动触发楼板扣减
                            if (ele.GetType().Name == "EbSlab" && this.EleArea != null && ele.EleArea != null && this.EleArea.IfCross(ele.EleArea))
                            {
                                ele.Activate(); ele.CalSolid();
                                // 反射调用楼板的 ApplySlabPlateCut (规避强类型耦合)
                                var method = ele.GetType().GetMethod("ApplySlabPlateCut");
                                if (method != null) method.Invoke(ele, null);
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        #region 参数设定
        private double _plateWidth = 150.0;
        private double _wallLegLength = 140.0;
        private double _slabLegLength = 140.0;
        private double _plateThickness = 6.0;
        private double _boltDiameter = 20.0;
        private double _edgeDist = 40.0;
        private double _grooveExt = 20.0;
        private double _grooveDepth = 20.0;
        private double _boltHoleDepth = 500.0; // 默认深孔穿透

        [Category("1. 钢板尺寸"), DisplayName("1.沿缝宽(mm)")] public double PlateWidth { get { return _plateWidth; } set { _plateWidth = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("2.墙面肢长(mm)")] public double WallLegLength { get { return _wallLegLength; } set { _wallLegLength = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("3.楼板肢长(mm)")] public double SlabLegLength { get { return _slabLegLength; } set { _slabLegLength = value; NotifyRefresh(); } }
        [Category("1. 钢板尺寸"), DisplayName("4.钢板厚度(mm)")] public double PlateThickness { get { return _plateThickness; } set { _plateThickness = value; NotifyRefresh(); } }

        [Category("2. 构造凹槽"), DisplayName("1.外延宽度(mm)")] public double GrooveExt { get { return _grooveExt; } set { _grooveExt = value; NotifyRefresh(); } }
        [Category("2. 构造凹槽"), DisplayName("2.凹槽深度(mm)")] public double GrooveDepth { get { return _grooveDepth; } set { _grooveDepth = value; NotifyRefresh(); } }

        [Category("3. 螺栓参数"), DisplayName("1.螺栓孔直径(mm)")] public double BoltDiameter { get { return _boltDiameter; } set { _boltDiameter = value; NotifyRefresh(); } }
        [Category("3. 螺栓参数"), DisplayName("2.端部退距(mm)")] public double EdgeDist { get { return _edgeDist; } set { _edgeDist = value; NotifyRefresh(); } }
        [Category("3. 螺栓参数"), DisplayName("3.切入深度(mm)")] public double BoltHoleDepth { get { return _boltHoleDepth; } set { _boltHoleDepth = value; NotifyRefresh(); } }
        #endregion

        public EbVerticalLPlate() { _if3D = true; this.ColorIndex = 4; }

        public EbVerticalLPlate(DbPt corner, DbPt ptDir, DbPt ptNormWall, DbPt ptNormSlab)
        {
            _if3D = true; this.ColorIndex = 4;
            ConPts.Add(corner.EleCopy()); ConPts.Add(ptDir.EleCopy()); ConPts.Add(ptNormWall.EleCopy()); ConPts.Add(ptNormSlab.EleCopy());
        }

        private DbPt NormalizeVec(DbPt pt)
        {
            double len = Math.Sqrt(pt.X * pt.X + pt.Y * pt.Y + pt.Z * pt.Z);
            return len < 0.001 ? new DbPt(1, 0, 0) : new DbPt(pt.X / len, pt.Y / len, pt.Z / len);
        }

        // ====================================================================================
        // 核心修改 1：向宿主混凝土提供【包含浅凹槽与两个方向深圆柱孔】的扣减集合
        // ====================================================================================
        public List<Solid> GetCutSolids3D()
        {
            List<Solid> solids = new List<Solid>();
            if (ConPts.Count < 4) return solids;

            DbPt C = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nW = NormalizeVec(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z)); // 指入墙内
            DbPt nS = NormalizeVec(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, ConPts[3].Z - C.Z)); // 指入板内

            // 墙面肢向反方向延展(即背离板), 楼板肢向反方向延展(即背离墙)
            DbPt dW = new DbPt(-nS.X, -nS.Y, -nS.Z);
            DbPt dS = new DbPt(-nW.X, -nW.Y, -nW.Z);

            double G = GrooveDepth, E = GrooveExt, outSafe = 20.0;
            double extLen = PlateWidth + 2 * E;

            // 1. 生成 L 型放置凹槽 (向缝隙两端居中拉伸)
            DbPt g0 = new DbPt(C.X + nW.X * G + nS.X * G, C.Y + nW.Y * G + nS.Y * G, C.Z + nW.Z * G + nS.Z * G);
            DbPt g1 = new DbPt(C.X + nW.X * G + dW.X * (WallLegLength + E), C.Y + nW.Y * G + dW.Y * (WallLegLength + E), C.Z + nW.Z * G + dW.Z * (WallLegLength + E));
            DbPt g2 = new DbPt(C.X - nW.X * outSafe + dW.X * (WallLegLength + E), C.Y - nW.Y * outSafe + dW.Y * (WallLegLength + E), C.Z - nW.Z * outSafe + dW.Z * (WallLegLength + E));
            DbPt g3 = new DbPt(C.X - nW.X * outSafe - nS.X * outSafe, C.Y - nW.Y * outSafe - nS.Y * outSafe, C.Z - nW.Z * outSafe - nS.Z * outSafe);
            DbPt g4 = new DbPt(C.X + dS.X * (SlabLegLength + E) - nS.X * outSafe, C.Y + dS.Y * (SlabLegLength + E) - nS.Y * outSafe, C.Z + dS.Z * (SlabLegLength + E) - nS.Z * outSafe);
            DbPt g5 = new DbPt(C.X + dS.X * (SlabLegLength + E) + nS.X * G, C.Y + dS.Y * (SlabLegLength + E) + nS.Y * G, C.Z + dS.Z * (SlabLegLength + E) + nS.Z * G);

            DbPt shiftG = new DbPt(-dir.X * extLen / 2, -dir.Y * extLen / 2, -dir.Z * extLen / 2);
            List<DbPt> shiftedG = new List<DbPt>();
            foreach (var p in new[] { g0, g1, g2, g3, g4, g5 }) shiftedG.Add(new DbPt(p.X + shiftG.X, p.Y + shiftG.Y, p.Z + shiftG.Z));

            solids.Add(new Solid(shiftedG, extLen, dir));

            // 2. 生成深圆柱形螺栓孔洞
            double[] xOffsets = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double bRad = BoltDiameter / 2.0;

            // (A) 向墙内打入的水平孔 (沿 nW 法线拉伸)
            foreach (double x in xOffsets)
            {
                DbPt hc = new DbPt(C.X + dir.X * x + dW.X * (WallLegLength - EdgeDist) + nW.X * G, C.Y + dir.Y * x + dW.Y * (WallLegLength - EdgeDist) + nW.Y * G, C.Z + dir.Z * x + dW.Z * (WallLegLength - EdgeDist) + nW.Z * G);
                List<DbPt> hProf = new List<DbPt>();
                DbPt shiftBack = new DbPt(-nW.X * 10, -nW.Y * 10, -nW.Z * 10); // 后退10mm确保切透表面
                for (int i = 0; i < 16; i++)
                {
                    double a = 2 * Math.PI * i / 16.0;
                    hProf.Add(new DbPt(hc.X + shiftBack.X + dir.X * bRad * Math.Cos(a) + dW.X * bRad * Math.Sin(a), hc.Y + shiftBack.Y + dir.Y * bRad * Math.Cos(a) + dW.Y * bRad * Math.Sin(a), hc.Z + shiftBack.Z + dir.Z * bRad * Math.Cos(a) + dW.Z * bRad * Math.Sin(a)));
                }
                solids.Add(new Solid(hProf, BoltHoleDepth, nW));
            }

            // (B) 向板内打入的竖直孔 (沿 nS 法线拉伸)
            foreach (double x in xOffsets)
            {
                DbPt hc = new DbPt(C.X + dir.X * x + dS.X * (SlabLegLength - EdgeDist) + nS.X * G, C.Y + dir.Y * x + dS.Y * (SlabLegLength - EdgeDist) + nS.Y * G, C.Z + dir.Z * x + dS.Z * (SlabLegLength - EdgeDist) + nS.Z * G);
                List<DbPt> hProf = new List<DbPt>();
                DbPt shiftBack = new DbPt(-nS.X * 10, -nS.Y * 10, -nS.Z * 10); // 后退10mm确保切透表面
                for (int i = 0; i < 16; i++)
                {
                    double a = 2 * Math.PI * i / 16.0;
                    hProf.Add(new DbPt(hc.X + shiftBack.X + dir.X * bRad * Math.Cos(a) + dS.X * bRad * Math.Sin(a), hc.Y + shiftBack.Y + dir.Y * bRad * Math.Cos(a) + dS.Y * bRad * Math.Sin(a), hc.Z + shiftBack.Z + dir.Z * bRad * Math.Cos(a) + dS.Z * bRad * Math.Sin(a)));
                }
                solids.Add(new Solid(hProf, BoltHoleDepth, nS));
            }
            return solids;
        }

        // ====================================================================================
        // 核心修改 2：生成自身带孔的实体模型
        // ====================================================================================
        public override void CalSolid()
        {
            if (ConPts.Count < 4) return;

            DbPt C = ConPts[0];
            DbPt dir = NormalizeVec(new DbPt(ConPts[1].X - C.X, ConPts[1].Y - C.Y, ConPts[1].Z - C.Z));
            DbPt nW = NormalizeVec(new DbPt(ConPts[2].X - C.X, ConPts[2].Y - C.Y, ConPts[2].Z - C.Z));
            DbPt nS = NormalizeVec(new DbPt(ConPts[3].X - C.X, ConPts[3].Y - C.Y, ConPts[3].Z - C.Z));

            DbPt dW = new DbPt(-nS.X, -nS.Y, -nS.Z);
            DbPt dS = new DbPt(-nW.X, -nW.Y, -nW.Z);

            double G = GrooveDepth, T = PlateThickness;

            // L型钢板轮廓
            DbPt p0 = new DbPt(C.X + nW.X * G + nS.X * G, C.Y + nW.Y * G + nS.Y * G, C.Z + nW.Z * G + nS.Z * G);
            DbPt p1 = new DbPt(C.X + nW.X * G + dW.X * WallLegLength, C.Y + nW.Y * G + dW.Y * WallLegLength, C.Z + nW.Z * G + dW.Z * WallLegLength);
            DbPt p2 = new DbPt(C.X + nW.X * (G - T) + dW.X * WallLegLength, C.Y + nW.Y * (G - T) + dW.Y * WallLegLength, C.Z + nW.Z * (G - T) + dW.Z * WallLegLength);
            DbPt p3 = new DbPt(C.X + nW.X * (G - T) + nS.X * (G - T), C.Y + nW.Y * (G - T) + nS.Y * (G - T), C.Z + nW.Z * (G - T) + nS.Z * (G - T));
            DbPt p4 = new DbPt(C.X + dS.X * SlabLegLength + nS.X * (G - T), C.Y + dS.Y * SlabLegLength + nS.Y * (G - T), C.Z + dS.Z * SlabLegLength + nS.Z * (G - T));
            DbPt p5 = new DbPt(C.X + dS.X * SlabLegLength + nS.X * G, C.Y + dS.Y * SlabLegLength + nS.Y * G, C.Z + dS.Z * SlabLegLength + nS.Z * G);

            DbPt shiftP = new DbPt(-dir.X * PlateWidth / 2, -dir.Y * PlateWidth / 2, -dir.Z * PlateWidth / 2);
            List<DbPt> profilePts = new List<DbPt>();
            foreach (var p in new[] { p0, p1, p2, p3, p4, p5 }) profilePts.Add(new DbPt(p.X + shiftP.X, p.Y + shiftP.Y, p.Z + shiftP.Z));

            Solid plateSolid = new Solid(profilePts, PlateWidth, dir);

            // 在自身实体上扣减螺栓孔
            double[] xOffsets = { -(PlateWidth / 2.0 - EdgeDist), (PlateWidth / 2.0 - EdgeDist) };
            double bRad = BoltDiameter / 2.0;

            Action<DbPt, DbPt, DbPt> SubtractHoles = (normalDir, legDir, offsetVec) => {
                foreach (double x in xOffsets)
                {
                    DbPt hc = new DbPt(C.X + dir.X * x + offsetVec.X, C.Y + dir.Y * x + offsetVec.Y, C.Z + dir.Z * x + offsetVec.Z);
                    List<DbPt> hProf = new List<DbPt>();
                    DbPt shiftBack = new DbPt(-normalDir.X * 10, -normalDir.Y * 10, -normalDir.Z * 10);
                    for (int i = 0; i < 16; i++)
                    {
                        double a = 2 * Math.PI * i / 16.0;
                        hProf.Add(new DbPt(hc.X + shiftBack.X + dir.X * bRad * Math.Cos(a) + legDir.X * bRad * Math.Sin(a), hc.Y + shiftBack.Y + dir.Y * bRad * Math.Cos(a) + legDir.Y * bRad * Math.Sin(a), hc.Z + shiftBack.Z + dir.Z * bRad * Math.Cos(a) + legDir.Z * bRad * Math.Sin(a)));
                    }
                    Solid holeSolid = new Solid(hProf, T + 20.0, normalDir);
                    try { Solid res = TDMath.GetSubSolid(plateSolid, holeSolid); if (res != null && !res.IsEmpty()) plateSolid = res; } catch { }
                }
            };

            // 扣除墙面肢螺栓孔
            SubtractHoles(nW, dW, new DbPt(dW.X * (WallLegLength - EdgeDist) + nW.X * G, dW.Y * (WallLegLength - EdgeDist) + nW.Y * G, dW.Z * (WallLegLength - EdgeDist) + nW.Z * G));
            // 扣除楼板肢螺栓孔
            SubtractHoles(nS, dS, new DbPt(dS.X * (SlabLegLength - EdgeDist) + nS.X * G, dS.Y * (SlabLegLength - EdgeDist) + nS.Y * G, dS.Z * (SlabLegLength - EdgeDist) + nS.Z * G));

            _solid = plateSolid;
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }

        public override void Activate()
        {
            Lines.Clear(); Circles.Clear();
            if (ConPts.Count < 4) return;

            // 此处省略复杂的线框绘制，直接赋予包裹框触发渲染引擎
            DbPt C = ConPts[0];
            double maxExt = Math.Max(PlateWidth, Math.Max(WallLegLength, SlabLegLength)) + 50;
            Lines.Add(new DbLine(new DbPt(C.X - maxExt, C.Y - maxExt, C.Z - maxExt), new DbPt(C.X + maxExt, C.Y + maxExt, C.Z + maxExt)) { ColorIndex = 0, StyleIndex = 0 });
            EleArea = new DbEleArea(this);
        }

        #region 基础序列化
        public override void DataSave(BinaryWriter bw)
        {
            bw.Write(Version); bw.Write(PlateWidth); bw.Write(WallLegLength); bw.Write(SlabLegLength);
            bw.Write(PlateThickness); bw.Write(BoltDiameter); bw.Write(EdgeDist);
            bw.Write(GrooveExt); bw.Write(GrooveDepth); bw.Write(BoltHoleDepth);
        }
        public override void DataLoad(BinaryReader br)
        {
            int ver = br.ReadInt32();
            if (ver >= 1)
            {
                PlateWidth = br.ReadDouble(); WallLegLength = br.ReadDouble(); SlabLegLength = br.ReadDouble();
                PlateThickness = br.ReadDouble(); BoltDiameter = br.ReadDouble(); EdgeDist = br.ReadDouble();
                GrooveExt = br.ReadDouble(); GrooveDepth = br.ReadDouble(); BoltHoleDepth = br.ReadDouble();
            }
            _if3D = true;
            NotifyRefresh(); // 强力加载恢复
        }
        public override DbElement EleCopy(bool cUid = false)
        {
            var e = new EbVerticalLPlate(); PubCopy(e);
            e.PlateWidth = PlateWidth; e.WallLegLength = WallLegLength; e.SlabLegLength = SlabLegLength;
            e.PlateThickness = PlateThickness; e.BoltDiameter = BoltDiameter; e.EdgeDist = EdgeDist;
            e.GrooveExt = GrooveExt; e.GrooveDepth = GrooveDepth; e.BoltHoleDepth = BoltHoleDepth;
            if (cUid) e.UniqueId = Guid.NewGuid().ToString(); return e;
        }
        public override void EleMove_s(double X, double Y) { foreach (DbPt pt in ConPts) pt.MoveSelf(X, Y); Activate(); }
        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z) { foreach (DbPt pt in ConPts) pt.MoveSelf(X, Y, Z); Activate(); }
        #endregion
    }
}