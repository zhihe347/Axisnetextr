using EBAPI.Core;
using EBAPI.Elements;
using EBCore;
using GuiDB;
using GuiFunction;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Forms;

namespace Axisnetextr
{
    public partial class PlugIn_BuildingSkeleton : Window
    {
        public static PlugIn_BuildingSkeleton _inst = null;
        public static bool IfCanceled { get; set; } = true;

        // 输出数据（内存接力给命令层）
        public static List<DbElement> ConvertedAxisLines = new List<DbElement>();
        public static List<DbLine> ConvertedWallLines = new List<DbLine>();
        public static List<DbElement> ExtractedTexts = new List<DbElement>();
        public static List<DbElement> ExtractedDoorGraphics = new List<DbElement>();
        public static List<DbElement> ExtractedWindowGraphics = new List<DbElement>();
        public static DbPt PtBase = new DbPt(0, 0);
        public static double UserSillHeight = 900.0;

        // 上层续建模式：隐藏轴网提取，复用已有轴网
        public static bool UpperFloorMode = false;

        private UserInterface ui;
        private Document doc;
        private GuiDB.View gView;
        private View2D view2D;
        private List<DbElement> elesTemp = new List<DbElement>();
        private List<DbElement> initElemets = new List<DbElement>();
        private bool ifOpen = false, commandRunning = false;

        // 轴网状态
        private List<int> axisPenId = new List<int>();
        private List<List<DbElement>> axisEleList = new List<List<DbElement>>();
        // 墙线状态
        private List<int> wallLayerIds = new List<int>();
        private List<List<DbElement>> highlightedWalls = new List<List<DbElement>>();
        // 门窗状态
        private List<int> doorGfxIds = new List<int>(), winGfxIds = new List<int>(), textLayerIds = new List<int>();
        private List<List<DbElement>> highlightedOpenings = new List<List<DbElement>>();

        public PlugIn_BuildingSkeleton(ExternalCommandData commandData)
        {
            ui = commandData.UI;
            doc = commandData.Document;
            if (System.Windows.Application.Current != null) this.Owner = System.Windows.Application.Current.MainWindow;
            this.InitializeComponent_new("/Axisnetextr;component/PlugIn_BuildingSkeleton.xaml");
            if (this.frame1 == null) return;
            gView = new GuiDB.View(); gView.ViewName = "建筑骨架提取";
            view2D = new View2D(gView, false); view2D.Name = "建筑骨架提取";
            this.frame1.Content = view2D;
            _inst = this;

            // 上层模式：隐藏轴网提取区，跳过轴网生成
            if (UpperFloorMode)
            {
                grpAxis.Visibility = Visibility.Collapsed;
                this.Title = "上层续建（轴网已存在）";
            }
        }

        #region DWG 导入
        private void btnOpenDwg_Click(object sender, RoutedEventArgs e)
        {
            if (commandRunning || ifOpen) { if (ifOpen) ui.WriteCmdLine("已打开图纸，不能重复打开！", null, null); return; }
            OpenFileDialog dialog = new OpenFileDialog { Multiselect = false, Title = "请选择DWG文件", Filter = "(*.dwg)|*.dwg" };
            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            string strFile = System.IO.Path.GetFullPath(dialog.FileName);
            txtDwgPath.Text = System.IO.Path.GetFileName(strFile);
            try { doc.AttachDwgRef(strFile); elesTemp.AddRange(doc.GetDwgRefData().Last().Eles); doc.DetachDwgRef(strFile); ifOpen = true; }
            catch { ui.WriteCmdLine("读取错误", null, null); return; }
            if (elesTemp.Count == 0) return;
            double dx_Min = elesTemp.Min(ele => ele.EleArea.MinX), dx_Max = elesTemp.Max(ele => ele.EleArea.MaxX);
            double dy_Min = elesTemp.Min(ele => ele.EleArea.MinY), dy_Max = elesTemp.Max(ele => ele.EleArea.MaxY);
            double dx = (dx_Max - dx_Min) / 2 + dx_Min, dy = (dy_Max - dy_Min) / 2 + dy_Min;
            foreach (var ele in elesTemp)
            {
                if (ele is Dimension dim && dim.Texts.Count > 0) { string str = dim.Texts[0].TextStr; dim.EleMove(-dx, -dy); dim.Texts[0].TextStr = str; }
                else ele.EleMove(-dx, -dy);
                ele.ColorIndex = -1; ele.WidthIndex = -1;
            }
            initElemets.AddRange(elesTemp);
            PtBase = new DbPt(0, 0);
            doc.AddElements(elesTemp, gView); gView.EleLocks.AddRange(elesTemp);
            ui.ZoomView(); ui.RedrawActiveView();
        }
        #endregion

        #region 基点
        private void btnBasePt_Click(object sender, RoutedEventArgs e)
        {
            if (commandRunning || !ifOpen) return; commandRunning = true;
            ui.RunInChildThread((obj) =>
            {
                DbPt pt = ui.PickPoint("指定底图基点", out string _);
                if (pt != null) { PtBase = new DbPt(pt.X, pt.Y); ui.RunInMainThread(() => txtBasePt.Text = $"基点: ({pt.X:F0}, {pt.Y:F0})"); }
                commandRunning = false;
            }, null, false);
        }
        #endregion

        #region 轴网提取
        private void btnPickAxis_Click(object sender, RoutedEventArgs e) { PickLayer(1); }
        private void btnClearAxis_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;
            for (int i = 0; i < axisEleList.Count; i++) foreach (var ele in axisEleList[i]) { ele.LayerId = axisPenId[i]; ele.ColorIndex = -1; }
            axisEleList.Clear(); axisPenId.Clear();
            ui.RedrawActiveView();
        }

        private void PickLayer(int type)
        {
            if (!ifOpen || commandRunning) return; commandRunning = true;
            gView.EleUsers.AddRange(gView.EleLocks); gView.EleLocks.Clear(); ui.RedrawActiveView();
            ui.RunInChildThread((obj) =>
            {
                string prompt = type == 1 ? "轴网线" : (type == 2 ? "墙线" : (type == 3 ? "门图形" : (type == 4 ? "窗图形" : "文字标注")));
                ApiElementFilter filter = (type == 1) ? new ApiElementFilter(new HashSet<Type> { typeof(Line), typeof(ElementBlock) }) : null;
                List<DbElement> picked = ui.BoxSelect($"拾取[{prompt}]图层 (右键确认)", out string _, filter);
                if (picked != null && picked.Count > 0)
                {
                    int penNum = picked[0].LayerId;
                    List<int> targetList = (type == 1) ? axisPenId : (type == 2) ? wallLayerIds : (type == 3) ? doorGfxIds : (type == 4) ? winGfxIds : textLayerIds;
                    int colorIdx = type == 1 ? 1 : (type == 2 ? 4 : (type == 3 ? 6 : (type == 4 ? 3 : 2)));
                    if (!targetList.Contains(penNum))
                    {
                        targetList.Add(penNum);
                        List<DbElement> hEles = new List<DbElement>();
                        foreach (DbElement ele in doc.GetElements(gView))
                            if (ele.LayerId == penNum) { ele.ColorIndex = colorIdx; ele.WidthIndex = 5; hEles.Add(ele); }
                        if (type == 1) axisEleList.Add(hEles);
                        else if (type == 2) highlightedWalls.Add(hEles);
                        else highlightedOpenings.Add(hEles);
                    }
                }
                ui.RunInMainThread(() =>
                {
                    gView.EleLocks.AddRange(gView.EleUsers); gView.EleUsers.Clear();
                    ui.RedrawActiveView(); commandRunning = false;
                });
            }, null, true);
        }
        #endregion

        #region 墙线 / 门窗提取
        private void btnPickWall_Click(object sender, RoutedEventArgs e) { PickLayer(2); }
        private void btnClearWall_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;
            foreach (var list in highlightedWalls) foreach (var ele in list) { ele.ColorIndex = -1; ele.WidthIndex = -1; }
            wallLayerIds.Clear(); highlightedWalls.Clear(); ui.RedrawActiveView();
        }
        private void btnPickDoor_Click(object sender, RoutedEventArgs e) { PickLayer(3); }
        private void btnPickWindow_Click(object sender, RoutedEventArgs e) { PickLayer(4); }
        private void btnPickText_Click(object sender, RoutedEventArgs e) { PickLayer(5); }
        private void btnClearOpening_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;
            foreach (var list in highlightedOpenings) foreach (var ele in list) { ele.ColorIndex = -1; ele.WidthIndex = -1; }
            doorGfxIds.Clear(); winGfxIds.Clear(); textLayerIds.Clear(); highlightedOpenings.Clear(); ui.RedrawActiveView();
        }
        #endregion

        #region 提取处理
        private void ProcessAxis()
        {
            ConvertedAxisLines.Clear();
            List<DbLine> pureLines = new List<DbLine>();
            foreach (var list in axisEleList)
                foreach (DbElement ele in list)
                {
                    if (ele is ElementBlock block) ExtractLinesFromBlock(block, pureLines);
                    else if (ele.Lines.Count > 0) foreach (DbLine dl in ele.Lines) pureLines.Add(new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy()));
                }
            if (pureLines.Count == 0) return;

            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (DbLine dl in pureLines) { minX = Math.Min(minX, Math.Min(dl.PtSt.X, dl.PtEnd.X)); maxX = Math.Max(maxX, Math.Max(dl.PtSt.X, dl.PtEnd.X)); minY = Math.Min(minY, Math.Min(dl.PtSt.Y, dl.PtEnd.Y)); maxY = Math.Max(maxY, Math.Max(dl.PtSt.Y, dl.PtEnd.Y)); }

            List<DbLine> hLines = new List<DbLine>(), vLines = new List<DbLine>();
            foreach (DbLine dl in pureLines)
            {
                if (Math.Abs(dl.PtEnd.X - dl.PtSt.X) > Math.Abs(dl.PtEnd.Y - dl.PtSt.Y)) { double y = (dl.PtSt.Y + dl.PtEnd.Y) / 2.0; dl.PtSt = new DbPt(minX, y); dl.PtEnd = new DbPt(maxX, y); hLines.Add(dl); }
                else { double x = (dl.PtSt.X + dl.PtEnd.X) / 2.0; dl.PtSt = new DbPt(x, minY); dl.PtEnd = new DbPt(x, maxY); vLines.Add(dl); }
            }
            vLines = vLines.OrderBy(l => l.PtSt.X).ToList(); hLines = hLines.OrderBy(l => l.PtSt.Y).ToList();

            List<DbLine> uV = new List<DbLine>(); foreach (var vl in vLines) if (uV.Count == 0 || Math.Abs(vl.PtSt.X - uV.Last().PtSt.X) > 10.0) uV.Add(vl);
            List<DbLine> uH = new List<DbLine>(); foreach (var hl in hLines) if (uH.Count == 0 || Math.Abs(hl.PtSt.Y - uH.Last().PtSt.Y) > 10.0) uH.Add(hl);

            int vi = 1; foreach (DbLine vl in uV) { MyDemoAxis ax = new MyDemoAxis(vl.PtSt, vl.PtEnd, vi.ToString()); ax.Activate(); ConvertedAxisLines.Add(ax); vi++; }
            int hi = 0; string[] letters = { "A","B","C","D","E","F","G","H","J","K","L","M","N","P","Q","R","S","T","U","V","W","X","Y","AA","BB","CC","DD","EE","FF","GG" };
            foreach (DbLine hl in uH) { MyDemoAxis ax = new MyDemoAxis(hl.PtSt, hl.PtEnd, hi < letters.Length ? letters[hi] : "H" + hi); ax.Activate(); ConvertedAxisLines.Add(ax); hi++; }
        }
        private void ExtractLinesFromBlock(ElementBlock block, List<DbLine> pureLines)
        {
            double offX = block._solid2D != null ? block._solid2D.minX : 0, offY = block._solid2D != null ? block._solid2D.minY : 0;
            foreach (var bEle in GuiFunction.GFunc.GetElesinBlock(block))
                if (bEle.Lines.Count > 0) foreach (DbLine dl in bEle.Lines) { DbLine nd = new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy()); nd.PtSt.MoveSelf(offX, offY); nd.PtEnd.MoveSelf(offX, offY); pureLines.Add(nd); }
        }
        private void ProcessWalls()
        {
            ConvertedWallLines.Clear();
            foreach (DbElement ele in doc.GetElements(gView))
                if (wallLayerIds.Contains(ele.LayerId) && ele is Line lineEle && lineEle.Lines.Count > 0)
                    ConvertedWallLines.Add(new DbLine(lineEle.Lines[0].PtSt.EleCopy(), lineEle.Lines[0].PtEnd.EleCopy()));
        }
        private void ProcessOpenings()
        {
            double.TryParse(txtSill.Text, out UserSillHeight);
            ExtractedTexts.Clear(); ExtractedDoorGraphics.Clear(); ExtractedWindowGraphics.Clear();
            foreach (DbElement ele in doc.GetElements(gView))
            {
                if (textLayerIds.Contains(ele.LayerId) && ele.Texts != null && ele.Texts.Count > 0) ExtractedTexts.Add(ele);
                if (doorGfxIds.Contains(ele.LayerId)) ExtractedDoorGraphics.Add(ele);
                if (winGfxIds.Contains(ele.LayerId)) ExtractedWindowGraphics.Add(ele);
            }
        }
        #endregion

        #region OK / Cancel
        private void btnOK_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen) return;
            int cnt = 0;
            if (axisPenId.Count > 0 && axisEleList.Count > 0) { ProcessAxis(); cnt++; }
            if (wallLayerIds.Count > 0) { ProcessWalls(); cnt++; }
            if (textLayerIds.Count > 0) { ProcessOpenings(); cnt++; }
            if (cnt == 0) { ui.WriteCmdLine("请至少完成一项提取。", null, null, true); return; }
            IfCanceled = false; this.Close();
        }
        private void btnCancel_Click(object sender, RoutedEventArgs e) { IfCanceled = true; this.Close(); }
        protected override void OnClosing(CancelEventArgs e) { _inst = null; base.OnClosing(e); }
        #endregion
    }
}
