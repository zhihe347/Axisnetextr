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
        [Browsable(false)] public string ArrangementSchemeId { get; set; } = "";
        [Browsable(false)] public string ArrangementMemberId { get; set; } = "";
        [Browsable(false)] public string ArchitecturalSourceIds { get; set; } = "";
        [Browsable(false)] public string LayoutSpanDirection { get; set; } = "";
        [Browsable(false)] public string CantileverRootEdge { get; set; } = "";
        public override string GetElementTypeUid() { return ""; }
        public override DbElementType LinkElementType() { return null; }
        public override int Version { get { return 7; } }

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
        [Category("4. 划分追踪审计"), DisplayName("校核状态"), ReadOnly(true)] public string SlicingReviewStatus { get; set; } = "";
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

        // 批量布置时先算出整批实体，宿主接受连接后再替换，失败时恢复原引用。
        internal Solid PlacementBody
        {
            get => _solid;
            set
            {
                _solid = value;
                if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
            }
        }

        public Solid BuildUncutSolid()
        {
            if (ConPts.Count < 4) return null;
            List<DbPt> profile = new List<DbPt>();
            for (int i = 0; i < 4; i++) profile.Add(new DbPt(ConPts[i].X, ConPts[i].Y, Elevation));
            return new Solid(profile, Thickness, new DbPt(0, 0, -1));
        }
        public override void CalSolid() => ApplySlabPlateCut();

        #region 数据序列化与交互操作
        public override void DataSave(BinaryWriter binaryWriter) { binaryWriter.Write(Version); binaryWriter.Write(Thickness); binaryWriter.Write(Elevation); binaryWriter.Write((int)MaterialStrength); binaryWriter.Write(IsPrefab); binaryWriter.Write(TopRebarDiaX); binaryWriter.Write(TopRebarSpacingX); binaryWriter.Write(TopRebarDiaY); binaryWriter.Write(TopRebarSpacingY); binaryWriter.Write(BotRebarDiaX); binaryWriter.Write(BotRebarSpacingX); binaryWriter.Write(BotRebarDiaY); binaryWriter.Write(BotRebarSpacingY); binaryWriter.Write(SlicingSchemeId ?? ""); binaryWriter.Write(ParentElementUid ?? ""); binaryWriter.Write(SegmentId ?? ""); binaryWriter.Write(ContentFingerprint ?? ""); binaryWriter.Write(ArrangementSchemeId ?? ""); binaryWriter.Write(ArrangementMemberId ?? ""); binaryWriter.Write(ArchitecturalSourceIds ?? ""); binaryWriter.Write(LayoutSpanDirection ?? ""); binaryWriter.Write(SlicingReviewStatus ?? ""); binaryWriter.Write(CantileverRootEdge ?? ""); }
        public override void DataLoad(BinaryReader binaryReader) { IsInitializing = true; int ver = binaryReader.ReadInt32(); if (ver >= 1) { Thickness = binaryReader.ReadDouble(); Elevation = binaryReader.ReadDouble(); MaterialStrength = (ConcreteStrength)binaryReader.ReadInt32(); IsPrefab = binaryReader.ReadBoolean(); } if (ver >= 3) { _topRebarDiaX = binaryReader.ReadDouble(); _topRebarSpacingX = binaryReader.ReadDouble(); _topRebarDiaY = binaryReader.ReadDouble(); _topRebarSpacingY = binaryReader.ReadDouble(); _botRebarDiaX = binaryReader.ReadDouble(); _botRebarSpacingX = binaryReader.ReadDouble(); _botRebarDiaY = binaryReader.ReadDouble(); _botRebarSpacingY = binaryReader.ReadDouble(); } if (ver >= 4) { SlicingSchemeId = binaryReader.ReadString(); ParentElementUid = binaryReader.ReadString(); SegmentId = binaryReader.ReadString(); ContentFingerprint = binaryReader.ReadString(); } if (ver >= 5) { ArrangementSchemeId = binaryReader.ReadString(); ArrangementMemberId = binaryReader.ReadString(); ArchitecturalSourceIds = binaryReader.ReadString(); LayoutSpanDirection = binaryReader.ReadString(); } SlicingReviewStatus = ver >= 6 ? binaryReader.ReadString() : ""; CantileverRootEdge = ver >= 7 ? binaryReader.ReadString() : ""; IsInitializing = false; }
        public override DbElement EleCopy(bool changeUid = false) { EbSlab ele = new EbSlab(); ele.IsInitializing = true; PubCopy(ele); ele.Thickness = this.Thickness; ele.Elevation = this.Elevation; ele.MaterialStrength = this.MaterialStrength; ele.IsPrefab = this.IsPrefab; ele.TopRebarDiaX = this.TopRebarDiaX; ele.TopRebarSpacingX = this.TopRebarSpacingX; ele.TopRebarDiaY = this.TopRebarDiaY; ele.TopRebarSpacingY = this.TopRebarSpacingY; ele.BotRebarDiaX = this.BotRebarDiaX; ele.BotRebarSpacingX = this.BotRebarSpacingX; ele.BotRebarDiaY = this.BotRebarDiaY; ele.BotRebarSpacingY = this.BotRebarSpacingY; ele.SlicingSchemeId = this.SlicingSchemeId; ele.SlicingReviewStatus = this.SlicingReviewStatus; ele.ParentElementUid = this.ParentElementUid; ele.SegmentId = this.SegmentId; ele.ContentFingerprint = this.ContentFingerprint; ele.ArrangementSchemeId = this.ArrangementSchemeId; ele.ArrangementMemberId = this.ArrangementMemberId; ele.ArchitecturalSourceIds = this.ArchitecturalSourceIds; ele.LayoutSpanDirection = this.LayoutSpanDirection; ele.CantileverRootEdge = this.CantileverRootEdge;  if (changeUid) { ele.UniqueId = Guid.NewGuid().ToString(); } ele.IsInitializing = false; return ele; }
        public override void EleTips(out string str1, out string str2) { str1 = IsPrefab ? "预制楼板" : "现浇楼板"; str2 = $"厚度:{Thickness}mm 顶标高:{Elevation}mm"; }
        public override void EleMove_s(double X, double Y) { foreach (var pt in ConPts) { pt.MoveSelf(X, Y); } NotifyRefresh(); }
        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z) { foreach (var pt in ConPts) { pt.MoveSelf(X, Y, Z); } NotifyRefresh(); }
        #endregion

        public override void ProLoaded() { base.ProLoaded(); try { ApplySlabPlateCut(); } catch (Exception) { } }

        public void ApplySlabPlateCut()
        {
            // A property edit, reload or repeated repair must always start from
            // the uncut slab. Re-cutting coincident faces can erase bore walls.
            Solid stock = BuildUncutSolid();
            if (stock == null) { _solid = null; return; }
            Document doc = this.GetDocument();
            if (doc == null || this._view == null)
            {
                _solid = stock;
                _solid.id = UniqueId;
                _solid.ele = this;
                return;
            }

            // 补充全局查找队列，不影响原版直接寻找本楼层逻辑
            List<DbElement> globalCutters = new List<DbElement>();
            globalCutters.AddRange(CommandTempCutters);
            globalCutters.AddRange(doc.GetElements(this._view));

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

            _solid = CompleteNativeQuantityEvaluator.CutModelPanel(this, stock, globalCutters);
            if (_solid != null) { _solid.id = UniqueId; _solid.ele = this; }
        }
    }
}
