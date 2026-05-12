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
        public override string GetElementTypeUid()
        {
            return "";
        }

        public override DbElementType LinkElementType()
        {
            return null;
        }

        public override int Version
        {
            get { return 2; }
        }

        private void NotifyRefresh()
        {
            if (ConPts != null && ConPts.Count >= 4)
            {
                Activate();
                CalSolid();
            }
        }

        #region 1. 楼板核心参数定义
        private double _thickness = 130.0;
        [Category("1. 几何尺寸"), DisplayName("1. 楼板厚度(mm)")]
        public double Thickness
        {
            get { return _thickness; }
            set { _thickness = value; NotifyRefresh(); }
        }

        private double _elevation = 3000.0;
        [Category("1. 几何尺寸"), DisplayName("2. 顶部设计标高(mm)")]
        public double Elevation
        {
            get { return _elevation; }
            set { _elevation = value; NotifyRefresh(); }
        }

        private ConcreteStrength _materialStrength = ConcreteStrength.C30;
        [Category("2. 材料属性"), DisplayName("材料强度")]
        public ConcreteStrength MaterialStrength
        {
            get { return _materialStrength; }
            set { _materialStrength = value; NotifyRefresh(); }
        }

        private bool _isPrefab = true;
        [Category("2. 材料属性"), DisplayName("是否为预制板")]
        public bool IsPrefab
        {
            get { return _isPrefab; }
            set { _isPrefab = value; NotifyRefresh(); }
        }
        #endregion

        public EbSlab()
        {
            _if3D = true;
        }

        public EbSlab(List<DbPt> pts, double elev, double thick)
        {
            _if3D = true;
            foreach (DbPt pt in pts)
            {
                ConPts.Add(pt.EleCopy());
            }
            DbPt center = new DbPt((pts[0].X + pts[2].X) / 2.0, (pts[0].Y + pts[2].Y) / 2.0, elev);
            center.PtType = 3;
            ConPts.Add(center);

            Elevation = elev;
            Thickness = thick;
        }

        public override void Activate()
        {
            Lines.Clear();
            if (ConPts.Count < 4) return;

            int slabColor = 3;
            int styleIdx = -1;

            for (int i = 0; i < 4; i++)
            {
                DbPt pS = ConPts[i];
                DbPt pE = ConPts[(i + 1) % 4];
                Lines.Add(new DbLine(new DbPt(pS.X, pS.Y, Elevation), new DbPt(pE.X, pE.Y, Elevation))
                {
                    ColorIndex = slabColor,
                    StyleIndex = styleIdx
                });
            }

            EleArea = new DbEleArea(this);
        }

        public override void CalSolid()
        {
            if (ConPts.Count < 4) return;

            List<DbPt> profile = new List<DbPt>();
            for (int i = 0; i < 4; i++)
            {
                profile.Add(new DbPt(ConPts[i].X, ConPts[i].Y, Elevation));
            }

            // 1. 生成基础未开洞的楼板实体
            _solid = new Solid(profile, Thickness, new DbPt(0, 0, -1));

            if (_solid != null)
            {
                _solid.id = UniqueId;
                _solid.ele = this;
            }

            // ==========================================
            // 2. 实体生成后，立即调用切割方法，确保每次重绘都会执行布尔运算！
            // ==========================================
            try
            {
                ApplySlabPlateCut();
            }
            catch (Exception)
            {
                // 添加 try-catch 是为了防止切割异常导致整个楼板实体丢失
            }
        }

        #region 数据序列化与交互操作
        public override void DataSave(BinaryWriter binaryWriter)
        {
            binaryWriter.Write(Version);
            binaryWriter.Write(Thickness);
            binaryWriter.Write(Elevation);
            binaryWriter.Write((int)MaterialStrength);
            binaryWriter.Write(IsPrefab);
        }

        public override void DataLoad(BinaryReader binaryReader)
        {
            int ver = binaryReader.ReadInt32();
            if (ver >= 1)
            {
                Thickness = binaryReader.ReadDouble();
                Elevation = binaryReader.ReadDouble();
                MaterialStrength = (ConcreteStrength)binaryReader.ReadInt32();
                IsPrefab = binaryReader.ReadBoolean();
            }
        }

        public override DbElement EleCopy(bool changeUid = false)
        {
            EbSlab ele = new EbSlab();
            PubCopy(ele);
            ele.Thickness = this.Thickness;
            ele.Elevation = this.Elevation;
            ele.MaterialStrength = this.MaterialStrength;
            ele.IsPrefab = this.IsPrefab;

            if (changeUid)
            {
                ele.UniqueId = Guid.NewGuid().ToString();
            }
            return ele;
        }

        public override void EleTips(out string str1, out string str2)
        {
            str1 = IsPrefab ? "预制楼板" : "现浇楼板";
            str2 = $"厚度:{Thickness}mm 顶标高:{Elevation}mm";
        }

        public override void EleMove_s(double X, double Y)
        {
            foreach (var pt in ConPts)
            {
                pt.MoveSelf(X, Y);
            }
            NotifyRefresh();
        }

        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z)
        {
            foreach (var pt in ConPts)
            {
                pt.MoveSelf(X, Y, Z);
            }
            NotifyRefresh();
        }
        #endregion

        // ==========================================
        // 自动加载显示修复：在项目完全加载完毕后触发扣减
        // ==========================================
        public override void ProLoaded()
        {
            base.ProLoaded(); // 习惯性保留基类调用

            // 此时文档中的所有洞口和关联构件都已加载进内存
            // 直接调用你的强同步切割方法
            try
            {
                ApplySlabPlateCut();
            }
            catch (Exception)
            {
                // 忽略可能发生的异常，防止崩溃
            }
        }
        // ==========================================
        // 独立的强同步切割方法（绝不干扰点选）
        // ==========================================
        public void ApplySlabPlateCut()
        {
            if (this._solid == null || this._solid.IsEmpty()) return;
            Document doc = this.GetDocument();
            if (doc == null) return;

            foreach (DbElement ele in doc.GetElements(this._view))
            {
                if (ele is EbSlabPlate sp && sp.EleArea != null && this.EleArea != null && this.EleArea.IfCross(sp.EleArea))
                {
                    List<Solid> cutSolids = sp.GetCutSolids3D();
                    if (cutSolids != null)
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