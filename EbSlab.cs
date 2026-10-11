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
    [DbElementAttribute("装配式楼板", MajorType.Str, "默认", true)]
    public class EbSlab : ApiElement
    {
        private static System.Reflection.MethodInfo _cachedGetCutSolids3D;
        [Browsable(false)] public string ArrangementSchemeId { get; set; } = "";
        [Browsable(false)] public string ArrangementMemberId { get; set; } = "";
        [Browsable(false)] public string ArchitecturalSourceIds { get; set; } = "";
        [Browsable(false)] public string LayoutSpanDirection { get; set; } = "";
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 5; } }

        // 提速补丁：临时缓存
        public static List<DbElement> CommandTempCutters = new List<DbElement>();
        // 快速通道：跳过跨视图扫描（批量刷新时启用）
        public static bool FastRefreshMode = false;

        [Browsable(false)] public bool IsInitializing { get; set; } = false;
        private void NotifyRefresh() { if (IsInitializing) return; if (ConPts != null && ConPts.Count >= 4) { Activate(); CalSolid(); } }

        #region 1. 楼板核心参数定义
        private double _thickness = 130.0;
        [Category("1. 几何尺寸"), DisplayName("1. 楼板厚度(mm)")] public double Thickness { get { return _thickness; } set { _thickness = value; NotifyRefresh(); } }

        private double _elevation = 3000.0;
        [Category("1. 几何尺寸"), DisplayName("2. 顶部设计标高(mm)")] public double Elevation { get { return _elevation; } set { _elevation = value; NotifyRefresh(); } }

        private ConcreteStrength _materialStrength = ConcreteStrength.C30;
        [Category("2. 材料属性"), DisplayName("材料强度")] public ConcreteStrength MaterialStrength { get { return _materialStrength; } set { _materialStrength = value; NotifyRefresh(); } }

        private bool _isPrefab = true;
        [Category("2. 材料属性"), DisplayName("是否为预制板")] public bool IsPrefab { get { return _isPrefab; } set { _isPrefab = value; NotifyRefresh(); } }
        #endregion

        #region 3. 配筋设计
        // --- 上层X向 ---
        private double _topRebarDiaX = 10.0;
        [Category("3. 配筋设计"), DisplayName("上层X向筋直径(mm)")] public double TopRebarDiaX { get { return _topRebarDiaX; } set { _topRebarDiaX = value; NotifyRefresh(); } }
        private double _topRebarSpacingX = 200.0;
        [Category("3. 配筋设计"), DisplayName("上层X向筋间距(mm)")] public double TopRebarSpacingX { get { return _topRebarSpacingX; } set { _topRebarSpacingX = value; NotifyRefresh(); } }

        // --- 上层Y向 ---
        private double _topRebarDiaY = 10.0;
        [Category("3. 配筋设计"), DisplayName("上层Y向筋直径(mm)")] public double TopRebarDiaY { get { return _topRebarDiaY; } set { _topRebarDiaY = value; NotifyRefresh(); } }
        private double _topRebarSpacingY = 200.0;
        [Category("3. 配筋设计"), DisplayName("上层Y向筋间距(mm)")] public double TopRebarSpacingY { get { return _topRebarSpacingY; } set { _topRebarSpacingY = value; NotifyRefresh(); } }

        // --- 下层X向 ---
        private double _botRebarDiaX = 10.0;
        [Category("3. 配筋设计"), DisplayName("下层X向筋直径(mm)")] public double BotRebarDiaX { get { return _botRebarDiaX; } set { _botRebarDiaX = value; NotifyRefresh(); } }
        private double _botRebarSpacingX = 200.0;
        [Category("3. 配筋设计"), DisplayName("下层X向筋间距(mm)")] public double BotRebarSpacingX { get { return _botRebarSpacingX; } set { _botRebarSpacingX = value; NotifyRefresh(); } }

        // --- 下层Y向 ---
        private double _botRebarDiaY = 10.0;
        [Category("3. 配筋设计"), DisplayName("下层Y向筋直径(mm)")] public double BotRebarDiaY { get { return _botRebarDiaY; } set { _botRebarDiaY = value; NotifyRefresh(); } }
        private double _botRebarSpacingY = 200.0;
        [Category("3. 配筋设计"), DisplayName("下层Y向筋间距(mm)")] public double BotRebarSpacingY { get { return _botRebarSpacingY; } set { _botRebarSpacingY = value; NotifyRefresh(); } }
        #endregion

        #region 4. 划分追踪审计
        [Category("4. 划分追踪审计"), DisplayName("划分方案ID"), ReadOnly(true)] public string SlicingSchemeId { get; set; } = "";
        [Category("4. 划分追踪审计"), DisplayName("父构件UID"), ReadOnly(true)] public string ParentElementUid { get; set; } = "";
        [Category("4. 划分追踪审计"), DisplayName("分段ID"), ReadOnly(true)] public string SegmentId { get; set; } = "";
        [Category("4. 划分追踪审计"), DisplayName("内容SHA-256"), ReadOnly(true)] public string ContentFingerprint { get; set; } = "";
        #endregion

        public EbSlab() { _if3D = true; }

        public EbSlab(List<DbPt> pts, double elev, double thick)
        {
            _if3D = true;
            foreach (DbPt pt in pts) ConPts.Add(pt.EleCopy());
            DbPt center = new DbPt((pts[0].X + pts[2].X) / 2.0, (pts[0].Y + pts[2].Y) / 2.0, elev);
            center.PtType = 3; ConPts.Add(center);
            Elevation = elev; Thickness = thick;
        }

        public override void Activate()
        {
            Lines.Clear();
            if (ConPts.Count < 4) return;
            int slabColor = 3; int styleIdx = -1;
            for (int i = 0; i < 4; i++)
            {
                DbPt pS = ConPts[i]; DbPt pE = ConPts[(i + 1) % 4];
                Lines.Add(new DbLine(new DbPt(pS.X, pS.Y, Elevation), new DbPt(pE.X, pE.Y, Elevation)) { ColorIndex = slabColor, StyleIndex = styleIdx });
            }
            EleArea = new DbEleArea(this);
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 4) return;
            List<DbPt> profile = new List<DbPt>();
            for (int i = 0; i < 4; i++) profile.Add(new DbPt(ConPts[i].X, ConPts[i].Y, Elevation));
            _solid = new Solid(profile, Thickness, new DbPt(0, 0, -1));
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
            try { ApplySlabPlateCut(); } catch (Exception) { }
        }

        #region 数据序列化与交互操作
        public override void DataSave(BinaryWriter binaryWriter) { binaryWriter.Write(Version); binaryWriter.Write(Thickness); binaryWriter.Write(Elevation); binaryWriter.Write((int)MaterialStrength); binaryWriter.Write(IsPrefab); binaryWriter.Write(TopRebarDiaX); binaryWriter.Write(TopRebarSpacingX); binaryWriter.Write(TopRebarDiaY); binaryWriter.Write(TopRebarSpacingY); binaryWriter.Write(BotRebarDiaX); binaryWriter.Write(BotRebarSpacingX); binaryWriter.Write(BotRebarDiaY); binaryWriter.Write(BotRebarSpacingY); binaryWriter.Write(SlicingSchemeId ?? ""); binaryWriter.Write(ParentElementUid ?? ""); binaryWriter.Write(SegmentId ?? ""); binaryWriter.Write(ContentFingerprint ?? ""); binaryWriter.Write(ArrangementSchemeId ?? ""); binaryWriter.Write(ArrangementMemberId ?? ""); binaryWriter.Write(ArchitecturalSourceIds ?? ""); binaryWriter.Write(LayoutSpanDirection ?? ""); }
        public override void DataLoad(BinaryReader binaryReader) { IsInitializing = true; int ver = binaryReader.ReadInt32(); if (ver >= 1) { Thickness = binaryReader.ReadDouble(); Elevation = binaryReader.ReadDouble(); MaterialStrength = (ConcreteStrength)binaryReader.ReadInt32(); IsPrefab = binaryReader.ReadBoolean(); } if (ver >= 3) { _topRebarDiaX = binaryReader.ReadDouble(); _topRebarSpacingX = binaryReader.ReadDouble(); _topRebarDiaY = binaryReader.ReadDouble(); _topRebarSpacingY = binaryReader.ReadDouble(); _botRebarDiaX = binaryReader.ReadDouble(); _botRebarSpacingX = binaryReader.ReadDouble(); _botRebarDiaY = binaryReader.ReadDouble(); _botRebarSpacingY = binaryReader.ReadDouble(); } if (ver >= 4) { SlicingSchemeId = binaryReader.ReadString(); ParentElementUid = binaryReader.ReadString(); SegmentId = binaryReader.ReadString(); ContentFingerprint = binaryReader.ReadString(); } if (ver >= 5) { ArrangementSchemeId = binaryReader.ReadString(); ArrangementMemberId = binaryReader.ReadString(); ArchitecturalSourceIds = binaryReader.ReadString(); LayoutSpanDirection = binaryReader.ReadString(); } IsInitializing = false; }
        public override DbElement EleCopy(bool changeUid = false) { EbSlab ele = new EbSlab(); ele.IsInitializing = true; PubCopy(ele); ele.Thickness = this.Thickness; ele.Elevation = this.Elevation; ele.MaterialStrength = this.MaterialStrength; ele.IsPrefab = this.IsPrefab; ele.TopRebarDiaX = this.TopRebarDiaX; ele.TopRebarSpacingX = this.TopRebarSpacingX; ele.TopRebarDiaY = this.TopRebarDiaY; ele.TopRebarSpacingY = this.TopRebarSpacingY; ele.BotRebarDiaX = this.BotRebarDiaX; ele.BotRebarSpacingX = this.BotRebarSpacingX; ele.BotRebarDiaY = this.BotRebarDiaY; ele.BotRebarSpacingY = this.BotRebarSpacingY; ele.SlicingSchemeId = this.SlicingSchemeId; ele.ParentElementUid = this.ParentElementUid; ele.SegmentId = this.SegmentId; ele.ContentFingerprint = this.ContentFingerprint; ele.ArrangementSchemeId = this.ArrangementSchemeId; ele.ArrangementMemberId = this.ArrangementMemberId; ele.ArchitecturalSourceIds = this.ArchitecturalSourceIds; ele.LayoutSpanDirection = this.LayoutSpanDirection;  if (changeUid) { ele.UniqueId = Guid.NewGuid().ToString(); } ele.IsInitializing = false; return ele; }
        public override void EleTips(out string str1, out string str2) { str1 = IsPrefab ? "预制楼板" : "现浇楼板"; str2 = $"厚度:{Thickness}mm 顶标高:{Elevation}mm"; }
        public override void EleMove_s(double X, double Y) { foreach (var pt in ConPts) { pt.MoveSelf(X, Y); } NotifyRefresh(); }
        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z) { foreach (var pt in ConPts) { pt.MoveSelf(X, Y, Z); } NotifyRefresh(); }
        #endregion

        public override void ProLoaded() { base.ProLoaded(); try { ApplySlabPlateCut(); } catch (Exception) { } }

        public void ApplySlabPlateCut()
        {
            if (this._solid == null || this._solid.IsEmpty()) return;
            Document doc = this.GetDocument();
            if (doc == null || this._view == null) return;

            // 补充全局查找队列，不影响原版直接寻找本楼层逻辑
            List<DbElement> globalCutters = new List<DbElement>();
            globalCutters.AddRange(doc.GetElements(this._view));
            globalCutters.AddRange(CommandTempCutters);

            double maxSlabDim = GMath.Distance2D(this.ConPts[0], this.ConPts[2]);
            double safeDist = maxSlabDim + 2000.0;

            if (!FastRefreshMode)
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
                                    if (ele is EbVerticalLPlate || ele.GetType().Name == "EbSlabPlate" || ele is EbStraightPlate || ele is EbCoverPlate)
                                    {
                                        if (ele.ConPts != null && ele.ConPts.Count > 0 && GMath.Distance2D(this.ConPts[0], ele.ConPts[0]) < safeDist)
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

            foreach (DbElement ele in globalCutters)
            {
                if (ele.ConPts == null || ele.ConPts.Count == 0) continue;
                if (GMath.Distance2D(this.ConPts[0], ele.ConPts[0]) > safeDist) continue;

                if (ele.EleArea == null) ele.Activate();

                bool isCross = false;
                if (this.EleArea != null && ele.EleArea != null)
                {
                    isCross = this.EleArea.IfCross(ele.EleArea);
                    if (!isCross && (ele is EbVerticalLPlate || ele.GetType().Name == "EbSlabPlate" || ele is EbStraightPlate || ele is EbCoverPlate))
                    {
                        if (GMath.Distance2D(this.ConPts[0], ele.ConPts[0]) < safeDist) isCross = true;
                    }
                }

                if (isCross)
                {
                    List<Solid> cutSolids = new List<Solid>();

                    // 完全保留您原版的 EbSlabPlate 解析逻辑，绝不简写
                    if (ele.GetType().Name == "EbSlabPlate")
                    {
                        var sp = ele; // 反射前保留引用
                        if (_cachedGetCutSolids3D == null) _cachedGetCutSolids3D = typeof(EbSlabPlate).GetMethod("GetCutSolids3D");
                        var m = _cachedGetCutSolids3D;
                        if (m != null)
                        {
                            var spSolids = m.Invoke(ele, null) as List<Solid>;
                            if (spSolids != null) cutSolids.AddRange(spSolids);
                        }
                    }
                    else if (ele is EbVerticalLPlate vlp)
                    {
                        List<Solid> vlpSolids = vlp.GetCutSolids3D();
                        if (vlpSolids != null) cutSolids.AddRange(vlpSolids);
                    }
                    else if (ele is EbStraightPlate sp)
                    {
                        List<Solid> spSolids = sp.GetCutSolids3D();
                        if (spSolids != null) cutSolids.AddRange(spSolids);
                    }
                    else if (ele is EbCoverPlate cp)
                    {
                        List<Solid> cpSolids = cp.GetCutSolids3D();
                        if (cpSolids != null) cutSolids.AddRange(cpSolids);
                    }

                    if (cutSolids.Count > 0)
                    {
                        foreach (Solid cutSolid in cutSolids)
                        {
                            if (cutSolid != null && !cutSolid.IsEmpty())
                            {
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
                }
            }
        }
    }
}
