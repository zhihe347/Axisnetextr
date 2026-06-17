using EBAPI.Core;
using EBAPI.Elements;
using GuiDB;
using GuiMath;
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Axisnetextr
{
    [Serializable]
      public class MyDemoAxis : ApiElement
    {
        public override int Version { get { return 0; } }

        #region 通用参数
        private string _axisName = "";
        [Category("通用参数"), DisplayName("轴号"), Description("轴网的名称或编号"), ReadOnly(false)]
        public string AxisName
        {
            get { return _axisName; }
            set { TransManager.Instance().Push(a => AxisName = a, _axisName); _axisName = value; ActCutCal2D3D(); }
        }
        #endregion

        #region 显示控制 
        private bool _showCenter = true;
        [Category("显示控制"), DisplayName("中线显示")]
        public bool ShowCenter { get { return _showCenter; } set { TransManager.Instance().Push(a => ShowCenter = a, _showCenter); _showCenter = value; ActCutCal2D3D(); } }

        private bool _showStart = true;
        [Category("显示控制"), DisplayName("起始端显示")]
        public bool ShowStart { get { return _showStart; } set { TransManager.Instance().Push(a => ShowStart = a, _showStart); _showStart = value; ActCutCal2D3D(); } }

        private bool _showEnd = true;
        [Category("显示控制"), DisplayName("终止端显示")]
        public bool ShowEnd { get { return _showEnd; } set { TransManager.Instance().Push(a => ShowEnd = a, _showEnd); _showEnd = value; ActCutCal2D3D(); } }

        private bool _viewScaling = true;
        [Category("显示控制"), DisplayName("视图缩放")]
        public bool ViewScaling { get { return _viewScaling; } set { TransManager.Instance().Push(a => ViewScaling = a, _viewScaling); _viewScaling = value; ActCutCal2D3D(); } }
        #endregion

        #region 几何数据 
        private bool _isArc = false;
        [Category("几何数据"), DisplayName("是否弧形")]
        public bool IsArc { get { return _isArc; } set { TransManager.Instance().Push(a => IsArc = a, _isArc); _isArc = value; ActCutCal2D3D(); } }

        private double _bubbleDia = 3000.0;
        [Category("几何数据"), DisplayName("圆直径")]
        public double BubbleDia { get { return _bubbleDia; } set { TransManager.Instance().Push(a => BubbleDia = a, _bubbleDia); _bubbleDia = value; ActCutCal2D3D(); } }

        private double _textHeight = 3.0;
        [Category("几何数据"), DisplayName("文字高度")]
        public double TextHeight { get { return _textHeight; } set { TransManager.Instance().Push(a => TextHeight = a, _textHeight); _textHeight = value; ActCutCal2D3D(); } }

        private double _startExt = 4000.0;
        [Category("几何数据"), DisplayName("起始点延伸线长")]
        public double StartExt { get { return _startExt; } set { TransManager.Instance().Push(a => StartExt = a, _startExt); _startExt = value; ActCutCal2D3D(); } }

        private double _endExt = 4000.0;
        [Category("几何数据"), DisplayName("终点延伸线长")]
        public double EndExt { get { return _endExt; } set { TransManager.Instance().Push(a => EndExt = a, _endExt); _endExt = value; ActCutCal2D3D(); } }
        #endregion

        public MyDemoAxis() { _if3D = false; }

        public MyDemoAxis(DbPt ptSt, DbPt ptEnd, string name)
        {
            _if3D = false;
            ConPts.Add(ptSt.EleCopy());
            ConPts.Add(ptEnd.EleCopy());
            _axisName = name ?? "";
        }

        // === 严格按照官方标准重写保存 ===
        public override void DataSave(BinaryWriter bw)
        {
            bw.Write(Version);
            bw.Write(_axisName ?? ""); // 防御性防止null
            bw.Write(_showCenter);
            bw.Write(_showStart);
            bw.Write(_showEnd);
            bw.Write(_viewScaling);
            bw.Write(_isArc);
            bw.Write(_bubbleDia);
            bw.Write(_textHeight);
            bw.Write(_startExt);
            bw.Write(_endExt);
        }

        // === 严格按照官方标准重写装载 ===
        public override void DataLoad(BinaryReader br)
        {
            int verNum = br.ReadInt32();
            if (verNum == 0)
            {
                _axisName = br.ReadString();
                _showCenter = br.ReadBoolean();
                _showStart = br.ReadBoolean();
                _showEnd = br.ReadBoolean();
                _viewScaling = br.ReadBoolean();
                _isArc = br.ReadBoolean();
                _bubbleDia = br.ReadDouble();
                _textHeight = br.ReadDouble();
                _startExt = br.ReadDouble();
                _endExt = br.ReadDouble();
            }
        }

        public override DbElement EleCopy(bool changeUid = false)
        {
            MyDemoAxis ele = new MyDemoAxis();
            PubCopy(ele);
            ele._axisName = this._axisName;
            ele._showCenter = this._showCenter;
            ele._showStart = this._showStart;
            ele._showEnd = this._showEnd;
            ele._viewScaling = this._viewScaling;
            ele._isArc = this._isArc;
            ele._bubbleDia = this._bubbleDia;
            ele._textHeight = this._textHeight;
            ele._startExt = this._startExt;
            ele._endExt = this._endExt;

            if (changeUid) ele.UniqueId = Guid.NewGuid().ToString();
            return ele;
        }

        public override void Activate()
        {
            Lines.Clear();
            Circles.Clear();
            Texts.Clear();

            int colorWhiteGray = 7;
            int colorGreen = 3;
            int styleSolid = 0;
            int styleDotDash = 2;

            DbPt center0 = ConPts[0];
            DbPt center1 = ConPts[1];

            double dx = center1.X - center0.X;
            double dy = center1.Y - center0.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1.0) { Lines.Add(new DbLine(center0, new DbPt(center0.X + 10, center0.Y + 10, center0.Z))); EleArea = new DbEleArea(Lines); return; }

            DbPt dir = new DbPt(dx / len, dy / len);
            double radius = _bubbleDia / 2.0;

            if (_showCenter)
            {
                DbLine centerLine = new DbLine(center0, center1);
                centerLine.ColorIndex = colorWhiteGray;
                centerLine.StyleIndex = styleDotDash;
                Lines.Add(centerLine);
            }

            string displayText = string.IsNullOrWhiteSpace(_axisName) ? "?" : _axisName;

            if (_showStart)
            {
                DbPt outerSt = new DbPt(center0.X - dir.X * _startExt, center0.Y - dir.Y * _startExt);
                DbPt edgeSt = new DbPt(outerSt.X + dir.X * radius / 2, outerSt.Y + dir.Y * radius / 2);

                DbLine extLine1 = new DbLine(center0, edgeSt);
                extLine1.ColorIndex = colorGreen;
                extLine1.StyleIndex = styleSolid;
                Lines.Add(extLine1);

                DbCircle bubbleSt = new DbCircle(outerSt, radius);
                bubbleSt.ColorIndex = colorGreen;
                Circles.Add(bubbleSt);

                DbText textSt = new DbText(outerSt, 0, colorGreen, displayText, 0, 0);
                textSt.CalOutRec(this.ViewSc);
                Texts.Add(textSt);
            }

            if (_showEnd)
            {
                DbPt outerEnd = new DbPt(center1.X + dir.X * _endExt, center1.Y + dir.Y * _endExt);
                DbPt edgeEnd = new DbPt(outerEnd.X - dir.X * radius / 2, outerEnd.Y - dir.Y * radius / 2);

                DbLine extLine2 = new DbLine(center1, edgeEnd);
                extLine2.ColorIndex = colorGreen;
                extLine2.StyleIndex = styleSolid;
                Lines.Add(extLine2);

                DbCircle bubbleEnd = new DbCircle(outerEnd, radius);
                bubbleEnd.ColorIndex = colorGreen;
                Circles.Add(bubbleEnd);

                DbText textEnd = new DbText(outerEnd, 0, colorGreen, displayText, 0, 0);
                textEnd.CalOutRec(this.ViewSc);
                Texts.Add(textEnd);
            }

            EleArea = new DbEleArea(this);
        }

        public override void EleTips(out string str1, out string str2)
        {
            str1 = "平面轴线";
            str2 = $"轴号：{_axisName}";
        }
    }
}