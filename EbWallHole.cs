using EB3DDB;
using EBAPI.Elements;
using EBAPI.Core;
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
    [DbElementAttribute("装配式墙洞", MajorType.Str, "默认", true)]
    public class EbWallHole : ApiElement
    {
        public const double VerticalCutAllowanceMm=50.0;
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
            get
            {
                return 1;
            }
        }

        // ==============================================================================
        // 属性联动刷新与宿主反向控制 
        // ==============================================================================
        private void NotifyRefresh()
        {
            if (IsInitializing) return;
            if (ConPts != null && ConPts.Count >= 2)
            {
                // 1. 根据新的 OpeningWidth 重新推算自己的左右端点，修复边框线问题！
                DbPt midPt = new DbPt((ConPts[0].X + ConPts[1].X) / 2.0, (ConPts[0].Y + ConPts[1].Y) / 2.0, ConPts[0].Z);
                double dx = ConPts[1].X - ConPts[0].X;
                double dy = ConPts[1].Y - ConPts[0].Y;
                double len = Math.Sqrt(dx * dx + dy * dy);

                if (len > 0)
                {
                    DbPt dir = new DbPt(dx / len, dy / len, 0);
                    ConPts[0] = new DbPt(midPt.X - dir.X * (OpeningWidth / 2.0), midPt.Y - dir.Y * (OpeningWidth / 2.0), midPt.Z);
                    ConPts[1] = new DbPt(midPt.X + dir.X * (OpeningWidth / 2.0), midPt.Y + dir.Y * (OpeningWidth / 2.0), midPt.Z);
                }

                // 2. 刷新自身的二维线和三维空心实体
                Activate();
                CalSolid();

                // 3. 强迫周围被切断的宿主墙板重新进行三维布尔运算！
                Document doc = this.GetDocument();
                if (doc != null && this._view != null)
                {
                    try
                    {
                        List<EbWallPanel> wallsToUpdate = new List<EbWallPanel>();
                        foreach (DbElement ele in doc.GetElements(this._view, DimensionFilter.Only3D))
                        {
                            if (ele is EbWallPanel wall && this.EleArea.IfCross(wall.EleArea))
                            {
                                wallsToUpdate.Add(wall);
                            }
                        }

                        foreach (EbWallPanel wall in wallsToUpdate)
                        {
                            wall.Activate();
                            wall.ElePreCut();
                            wall.EleCut();
                            wall.CalSolid();
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        #region 1. 洞口核心属性
        private bool _isDoor = true;
        [Category("1. 洞口参数"), DisplayName("1. 是否为门洞")]
        public bool IsDoor
        {
            get { return _isDoor; }
            set { _isDoor = value; NotifyRefresh(); }
        }

        private double _openingWidth = 1000.0;
        [Category("1. 洞口参数"), DisplayName("2. 洞口宽度(mm)")]
        public double OpeningWidth
        {
            get { return _openingWidth; }
            set { _openingWidth = value; NotifyRefresh(); }
        }

        private double _openingHeight = 2100.0;
        [Category("1. 洞口参数"), DisplayName("3. 洞口高度(mm)")]
        public double OpeningHeight
        {
            get { return _openingHeight; }
            set { _openingHeight = value; NotifyRefresh(); }
        }

        private double _sillHeight = 0.0;
        [Category("1. 洞口参数"), DisplayName("4. 窗台高度(mm)")]
        public double SillHeight
        {
            get { return _sillHeight; }
            set { _sillHeight = value; NotifyRefresh(); }
        }

        private double _wallThickness = 200.0;
        [Category("2. 宿主信息"), DisplayName("所在墙体厚度(mm)")]
        public double WallThickness
        {
            get { return _wallThickness; }
            set { _wallThickness = value; NotifyRefresh(); }
        }
        #endregion

        public EbWallHole()
        {
            _if3D = true;
        }

        public EbWallHole(DbPt ptSt, DbPt ptEnd, double botBase)
        {
            _if3D = true;
            ConPts.Add(ptSt.EleCopy());
            ConPts.Add(ptEnd.EleCopy());

            DbPt ptMid = GMath.GetMidPt(ptSt, ptEnd);
            ptMid.PtType = 3;
            ConPts.Add(ptMid);

            ConPts[0].Z = botBase;
            ConPts[1].Z = botBase;
        }

        public List<DbPt> GetCutPts2D(double z = 0)
        {
            if (ConPts.Count < 2)
            {
                return new List<DbPt>();
            }

            DbLine cline = new DbLine(ConPts[0], ConPts[1]);
            DbLine lineL = GMath.LineOffset(cline, true, WallThickness / 2.0 + 50.0);
            DbLine lineR = GMath.LineOffset(cline, false, WallThickness / 2.0 + 50.0);

            List<DbPt> pts = new List<DbPt>();
            pts.Add(new DbPt(lineL.PtSt.X, lineL.PtSt.Y, z));
            pts.Add(new DbPt(lineL.PtEnd.X, lineL.PtEnd.Y, z));
            pts.Add(new DbPt(lineR.PtEnd.X, lineR.PtEnd.Y, z));
            pts.Add(new DbPt(lineR.PtSt.X, lineR.PtSt.Y, z));

            return pts;
        }

        public Solid GetCutSolid3D()
        {
            if (ConPts.Count < 2)
            {
                return null;
            }

            DbPt p1 = ConPts[0];
            DbPt p2 = ConPts[1];
            double dx = p2.X - p1.X;
            double dy = p2.Y - p1.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);

            if (len < 1.0)
            {
                return null;
            }

            DbPt dir = new DbPt(dx / len, dy / len, 0);
            DbPt norm = new DbPt(-dy / len, dx / len, 0);

            double wL = WallThickness / 2.0 + 100.0;
            double wR = -(WallThickness / 2.0 + 100.0);

            double actualZ = ConPts[0].Z + SillHeight - VerticalCutAllowanceMm;

            List<DbPt> profilePts = new List<DbPt>();
            profilePts.Add(new DbPt(p1.X + norm.X * wR, p1.Y + norm.Y * wR, actualZ));
            profilePts.Add(new DbPt(p1.X + dir.X * len + norm.X * wR, p1.Y + dir.Y * len + norm.Y * wR, actualZ));
            profilePts.Add(new DbPt(p1.X + dir.X * len + norm.X * wL, p1.Y + dir.Y * len + norm.Y * wL, actualZ));
            profilePts.Add(new DbPt(p1.X + norm.X * wL, p1.Y + norm.Y * wL, actualZ));

            return new Solid(profilePts, OpeningHeight + 2*VerticalCutAllowanceMm, new DbPt(0, 0, 1));
        }

        public override void Activate()
        {
            Lines.Clear();

            if (ConPts.Count < 2)
            {
                return;
            }

            DbLine cline = new DbLine(ConPts[0], ConPts[1]);
            DbLine lineL = GMath.LineOffset(cline, true, WallThickness / 2.0);
            DbLine lineR = GMath.LineOffset(cline, false, WallThickness / 2.0);

            int blue = 5;
            int style = 0; // 确保线型为连续实线，防止某些隐藏线型导致边框不显示

            Lines.Add(new DbLine(lineL.PtSt, lineR.PtSt) { ColorIndex = blue, StyleIndex = style });
            Lines.Add(new DbLine(lineL.PtEnd, lineR.PtEnd) { ColorIndex = blue, StyleIndex = style });
            Lines.Add(new DbLine(lineL.PtSt, lineL.PtEnd) { ColorIndex = blue, StyleIndex = style });
            Lines.Add(new DbLine(lineR.PtSt, lineR.PtEnd) { ColorIndex = blue, StyleIndex = style });

            Lines.Add(new DbLine(lineL.PtSt, lineR.PtEnd) { ColorIndex = blue, StyleIndex = style });
            Lines.Add(new DbLine(lineL.PtEnd, lineR.PtSt) { ColorIndex = blue, StyleIndex = style });

            EleArea = new DbEleArea(this);
        }

        private bool _holeIsRefreshingWalls = false;

        public override void CalSolid()
        {
            _solid = null;
            // DataLoad is called while the host is rebuilding its element collections.
            // Do not refresh other elements during deserialization.
            if (IsInitializing) return;

            // 洞口被删除时，EasyBIM 会调用 CalSolid() 做清理
            // 此时需要刷新相交墙板，让墙板 EleCut/CalSolid 重新扫描文档
            // 发现洞口已不在文档中 → 自动恢复为连续墙板
            if (_holeIsRefreshingWalls) return;
            Document doc = this.GetDocument();
            if (doc != null && this._view != null && ConPts != null && ConPts.Count >= 2 && EleArea != null)
            {
                _holeIsRefreshingWalls = true;
                try
                {
                    var allEles = new List<DbElement>(doc.GetElements(this._view, DimensionFilter.Only3D));
                    foreach (DbElement ele in allEles)
                    {
                        if (ele is EbWallPanel wall && this.EleArea.IfCross(wall.EleArea))
                        {
                            wall.EleCut();
                            wall.CalSolid();
                        }
                    }
                }
                catch { }
                _holeIsRefreshingWalls = false;
            }
        }

        #region 基本交互功能全展开
        public override void DataSave(BinaryWriter binaryWriter)
        {
            binaryWriter.Write(Version);
            binaryWriter.Write(IsDoor);
            binaryWriter.Write(OpeningWidth);
            binaryWriter.Write(OpeningHeight);
            binaryWriter.Write(SillHeight);
            binaryWriter.Write(WallThickness);
        }

        [Browsable(false)]
        public bool IsInitializing { get; set; } = false;

        public override void DataLoad(BinaryReader binaryReader)
        {
            IsInitializing = true;
            int ver = binaryReader.ReadInt32();
            if (ver >= 1)
            {
                _isDoor = binaryReader.ReadBoolean();
                _openingWidth = binaryReader.ReadDouble();
                _openingHeight = binaryReader.ReadDouble();
                _sillHeight = binaryReader.ReadDouble();
                _wallThickness = binaryReader.ReadDouble();
            }

            _if3D = true;
            if (ConPts != null && ConPts.Count >= 2)
            {
                Activate();
                CalSolid();
            }
            IsInitializing = false;
        }

        public override void ProLoaded()
        {
            base.ProLoaded();
            if (ConPts == null || ConPts.Count < 2) return;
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
            EbWallHole ele = new EbWallHole();
            ele.IsInitializing = true;
            PubCopy(ele);

            ele.IsDoor = this.IsDoor;
            ele.OpeningWidth = this.OpeningWidth;
            ele.OpeningHeight = this.OpeningHeight;
            ele.SillHeight = this.SillHeight;
            ele.WallThickness = this.WallThickness;

            if (changeUid)
            {
                ele.UniqueId = Guid.NewGuid().ToString();
            }
            ele.IsInitializing = false;
            return ele;
        }

        public override void EleTips(out string str1, out string str2)
        {
            if (IsDoor)
            {
                str1 = "预制门洞";
            }
            else
            {
                str1 = "预制窗洞";
            }
            str2 = $"W:{OpeningWidth} H:{OpeningHeight}";
        }

        public override void EleMove_s(double X, double Y)
        {
            if (ConPts[2].Status == 1)
            {
                foreach (DbPt pt in ConPts)
                {
                    pt.MoveSelf(X, Y);
                }
            }
            else
            {
                if (ConPts[0].Status == 1)
                {
                    ConPts[0].MoveSelf(X, Y);
                }
                if (ConPts[1].Status == 1)
                {
                    ConPts[1].MoveSelf(X, Y);
                }
                ConPts[2].X = (ConPts[0].X + ConPts[1].X) / 2;
                ConPts[2].Y = (ConPts[0].Y + ConPts[1].Y) / 2;
            }
            Activate();
        }

        public override void EleMove_s3D(List<DbPt> ConPts3D, double X, double Y, double Z)
        {
            if (ConPts[2].Status == 1)
            {
                foreach (DbPt pt in ConPts)
                {
                    pt.MoveSelf(X, Y, Z);
                }
            }
            else
            {
                if (ConPts[0].Status == 1)
                {
                    ConPts[0].MoveSelf(X, Y, Z);
                }
                if (ConPts[1].Status == 1)
                {
                    ConPts[1].MoveSelf(X, Y, Z);
                }
                ConPts[2].X = (ConPts[0].X + ConPts[1].X) / 2;
                ConPts[2].Y = (ConPts[0].Y + ConPts[1].Y) / 2;
                ConPts[2].Z = (ConPts[0].Z + ConPts[1].Z) / 2;
            }
            Activate();
        }

        /// <summary>
        /// EasyBIM 删除洞口时回调：将相交墙板加入刷新列表，框架自动重切墙板恢复连续
        /// </summary>
        public override void FindCutReleEle(List<DbElement> cutReleEles, DbEleArea oldArea, View view = null)
        {
            if (ConPts == null || ConPts.Count < 2) return;
            Document doc = this.GetDocument();
            if (doc == null) return;
            View useView = view ?? this._view;
            if (useView == null) return;

            try
            {
                // 先拷贝再枚举，防止框架并发修改内部集合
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
        #endregion
    }
}
