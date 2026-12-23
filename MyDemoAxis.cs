using EBAPI.Core;
using EBAPI.Elements;
using GuiDB;
using GuiMath;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Axisnetextr
{
    [Serializable]
      public class MyDemoAxis : ApiElement
    {
        public override int Version { get { return 2; } }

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

        private double _bubbleDia = 8.0;
        [Category("几何数据"), DisplayName("轴号圆直径"), Description("新轴线采用图上毫米，旧轴线保留原模型单位")]
        public double BubbleDia { get { return _bubbleDia; } set { TransManager.Instance().Push(a => BubbleDia = a, _bubbleDia); _bubbleDia = value; ActCutCal2D3D(); } }

        private double _textHeight = 3.5;
        [Category("几何数据"), DisplayName("轴号字高"), Description("新轴线采用图上毫米，旧轴线保留原模型单位")]
        public double TextHeight { get { return _textHeight; } set { TransManager.Instance().Push(a => TextHeight = a, _textHeight); _textHeight = value; ActCutCal2D3D(); } }

        private double _startExt = 12.0;
        [Category("几何数据"), DisplayName("起点引线长度"), Description("新轴线采用图上毫米，旧轴线保留原模型单位")]
        public double StartExt { get { return _startExt; } set { TransManager.Instance().Push(a => StartExt = a, _startExt); _startExt = value; ActCutCal2D3D(); } }

        private double _endExt = 12.0;
        [Category("几何数据"), DisplayName("终点引线长度"), Description("新轴线采用图上毫米，旧轴线保留原模型单位")]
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

        public override void DataSave(BinaryWriter bw)
        {
            bw.Write(Version);
            bw.Write(_axisName ?? "");
            bw.Write(_showCenter);
            bw.Write(_showStart);
            bw.Write(_showEnd);
            bw.Write(_viewScaling);
            bw.Write(_isArc);
            bw.Write(_bubbleDia);
            bw.Write(_textHeight);
            bw.Write(_startExt);
            bw.Write(_endExt);
            bw.Write(GridKey ?? "");
            bw.Write(paper);
            bw.Write(vertical);
            bw.Write(neighbours.Length);
            foreach (double station in neighbours) bw.Write(station);
            bw.Write(initialGrid ?? "");
        }

        public override void DataLoad(BinaryReader br)
        {
            int verNum = br.ReadInt32();
            if (verNum >= 0)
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
                paper = false;
                initialGrid = "";
                neighbours = new double[0];
                GridKey = "";
                if (verNum >= 1)
                {
                    GridKey = br.ReadString();
                    paper = br.ReadBoolean();
                    vertical = br.ReadBoolean();
                    int count = br.ReadInt32();
                    if (count < 0 || count > 100000) throw new InvalidDataException("轴线数量无效。");
                    neighbours = new double[count];
                    for (int i = 0; i < count; i++) neighbours[i] = br.ReadDouble();
                    if (verNum >= 2) initialGrid = br.ReadString();
                }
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
            ele.paper = paper;
            ele.neighbours = (double[])neighbours.Clone();
            ele.vertical = vertical;
            ele.GridKey = GridKey;
            ele.initialGrid = initialGrid;

            if (changeUid) ele.UniqueId = Guid.NewGuid().ToString();
            return ele;
        }

        // All new grid annotations are sized in paper millimetres. Version 0
        // drawings kept their lengths in model units. Preserve user overrides.
        [Browsable(false)] internal string GridKey { get; private set; } = "";
        private bool paper = true;
        private string initialGrid = "";
        private string Signature()
        {
            var g=ConPts.Take(2).SelectMany(p=>new[]{p.X,p.Y,p.Z});
            return _axisName+"|"+string.Join("|",g.Select(x=>x.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)));
        }
        internal bool UserEdited => !string.IsNullOrEmpty(GridKey) && (
            !_showCenter || !_showStart || _showEnd || !_viewScaling || _isArc ||
            _bubbleDia!=8 || _textHeight!=3.5 || _startExt!=12 || _endExt!=12 ||
            (!string.IsNullOrEmpty(initialGrid) && initialGrid!=Signature()));
        private bool vertical;
        private double[] neighbours = new double[0];
        internal bool LegacyDefaults => !paper && _showCenter && _showStart && _showEnd && _viewScaling &&
            !_isArc && _bubbleDia == 3000 && _startExt == 4000 && _endExt == 4000 && _textHeight == 3;
        internal void SetGrid(string key, double[] offsets, bool isVertical)
        {
            GridKey = key;
            neighbours = offsets;
            vertical = isVertical;
            _showEnd = false;
            initialGrid = Signature();
        }
        internal bool SameGrid(MyDemoAxis other) => GridKey==other.GridKey && AxisName==other.AxisName &&
            vertical==other.vertical && neighbours.SequenceEqual(other.neighbours);

        public override void Activate() => DrawGrid(true);
        internal void DrawGrid(bool withFont)
        {
            Lines.Clear();
            Circles.Clear();
            Texts.Clear();
            if (ConPts == null || ConPts.Count < 2) return;
            var a=ConPts[0];
            var b=ConPts[1];
            double dx=b.X-a.X, dy=b.Y-a.Y;
            double length=Math.Sqrt(dx*dx+dy*dy);
            if(length<1) return;
            double ux=dx/length, uy=dy/length;
            int scale=ViewSc>0?ViewSc:100;
            double unit=paper && _viewScaling ? scale : 1;
            double diameter=paper ? Math.Max(8,Math.Min(10,_bubbleDia))*unit : _bubbleDia/2;
            double shift=ArrangementGrid.LabelShift(neighbours,unit);
            // The 0.7 mm pen series uses 0.18 mm for the thin line (0.25b).
            const int thin=(int)WidthIndexType.Width0_18;
            DbPt Displace(DbPt p, double distance, double side=0) =>
                new DbPt(p.X+ux*distance+(vertical?side:0),p.Y+uy*distance+(vertical?0:side),p.Z);
            void Line(DbPt p,DbPt q,int style)
            {
                if(Math.Abs(p.X-q.X)+Math.Abs(p.Y-q.Y)<1e-5)return;
                Lines.Add(new DbLine(p,q){ColorIndex=7,StyleIndex=style,WidthIndex=thin});
            }
            double clear = string.IsNullOrEmpty(GridKey) ? 0 : 4*unit;
            DbPt start=Displace(a,-clear), end=Displace(b,clear);
            if (_showCenter) Line(start,end,2);
            void Bubble(DbPt p, int sign, double extension)
            {
                double reach=Math.Max(extension*unit,diameter/2+2*unit);
                var centre=Displace(p,sign*reach,shift);
                var tangent=Displace(centre,-sign*diameter/2);
                if (Math.Abs(shift)>1e-5)
                {
                    var shoulder=Displace(p,sign*(reach-diameter/2-2*unit),shift);
                    Line(p,shoulder,0);
                    Line(shoulder,tangent,0);
                }
                else Line(p,tangent,0);
                // DbCircle takes a diameter. The third argument of DbText is
                // a font-style index, independent of the line colour.
                Circles.Add(new DbCircle(centre,diameter){ColorIndex=7,StyleIndex=0,WidthIndex=thin});
                string name=string.IsNullOrWhiteSpace(_axisName)?"?":_axisName;
                double height=Math.Max(1.8,Math.Min(_textHeight,7.0/Math.Max(1,name.Length)*1.45));
                int font=height<3.0?0:height<4.2?1:height<6?2:3;
                if(!withFont)return;
                var caption=new DbText(centre,0,font,name,0,0);
                caption.CalOutRec(scale);
                Texts.Add(caption);
            }
            if(_showStart) Bubble(start,-1,_startExt);
            if(_showEnd) Bubble(end,1,_endExt);
            if(withFont) EleArea = new DbEleArea(this);
        }

        public override void EleTips(out string str1, out string str2)
        {
            str1 = "平面轴线";
            str2 = $"轴号：{_axisName}";
        }
    }
}