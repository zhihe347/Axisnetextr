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
    public partial class PlugIn_Arch_Axis : Window
    {
        public static PlugIn_Arch_Axis _inst = null;
        public static bool IfCanceled { get; set; } = true;
        public static List<DbElement> convertedAxisLines = new List<DbElement>();

        private string viewName1 = "轴网提取";
        private View2D view2D = null;
        private GuiDB.View gView = null;

        public List<DbElement> elesTemp = new List<DbElement>();
        public DbPt ptBase = new DbPt(0, 0);
        public bool ifCanel = true;
        private bool ifOpen = false;

        private List<int> axisPenId = new List<int>();
        private List<List<DbElement>> axisEleList = new List<List<DbElement>>();
        private bool commandRunning = false;
        public List<DbElement> initElemets = new List<DbElement>();

        private UserInterface ui;
        private Document doc;
        private ApiElementFilter _axisFilter;

        public PlugIn_Arch_Axis(ExternalCommandData commandData)
        {
            ui = commandData.UI;
            doc = commandData.Document;

            if (System.Windows.Application.Current != null)
                this.Owner = System.Windows.Application.Current.MainWindow;

            this.InitializeComponent_new("/Axisnetextr;component/PlugIn_Arch_Axis.xaml");

            if (this.frame1 == null) return;

            gView = new GuiDB.View();
            gView.ViewName = "轴网提取";
            view2D = new View2D(gView, false);
            view2D.Name = viewName1;
            this.frame1.Content = view2D;

            HashSet<Type> allowedTypes = new HashSet<Type> { typeof(Line), typeof(ElementBlock) };
            _axisFilter = new ApiElementFilter(allowedTypes);

            _inst = this;
        }

        #region 核心提取、内部网格对齐与排序生成算法
        private void ProcessAxis()
        {
            convertedAxisLines.Clear();
            List<DbLine> pureLines = new List<DbLine>();

            foreach (List<DbElement> eles in axisEleList)
            {
                foreach (DbElement ele in eles)
                {
                    if (ele is ElementBlock block) ExtractLinesFromBlock(block, pureLines);
                    else ExtractLines(ele, pureLines);
                }
            }

            if (pureLines.Count == 0) return;

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (DbLine dl in pureLines)
            {
                minX = Math.Min(minX, Math.Min(dl.PtSt.X, dl.PtEnd.X));
                maxX = Math.Max(maxX, Math.Max(dl.PtSt.X, dl.PtEnd.X));
                minY = Math.Min(minY, Math.Min(dl.PtSt.Y, dl.PtEnd.Y));
                maxY = Math.Max(maxY, Math.Max(dl.PtSt.Y, dl.PtEnd.Y));
            }

            List<DbLine> horizontalLines = new List<DbLine>();
            List<DbLine> verticalLines = new List<DbLine>();

            foreach (DbLine dl in pureLines)
            {
                double dx = Math.Abs(dl.PtEnd.X - dl.PtSt.X);
                double dy = Math.Abs(dl.PtEnd.Y - dl.PtSt.Y);

                if (dx > dy)
                {
                    double y = (dl.PtSt.Y + dl.PtEnd.Y) / 2.0;
                    dl.PtSt = new DbPt(minX, y);
                    dl.PtEnd = new DbPt(maxX, y);
                    horizontalLines.Add(dl);
                }
                else
                {
                    double x = (dl.PtSt.X + dl.PtEnd.X) / 2.0;
                    dl.PtSt = new DbPt(x, minY);
                    dl.PtEnd = new DbPt(x, maxY);
                    verticalLines.Add(dl);
                }
            }

            verticalLines = verticalLines.OrderBy(l => l.PtSt.X).ToList();
            horizontalLines = horizontalLines.OrderBy(l => l.PtSt.Y).ToList();

            List<DbLine> uniqueVertical = new List<DbLine>();
            foreach (var vl in verticalLines)
            {
                if (uniqueVertical.Count == 0 || Math.Abs(vl.PtSt.X - uniqueVertical.Last().PtSt.X) > 10.0)
                    uniqueVertical.Add(vl);
            }

            List<DbLine> uniqueHorizontal = new List<DbLine>();
            foreach (var hl in horizontalLines)
            {
                if (uniqueHorizontal.Count == 0 || Math.Abs(hl.PtSt.Y - uniqueHorizontal.Last().PtSt.Y) > 10.0)
                    uniqueHorizontal.Add(hl);
            }

            int vIndex = 1;
            foreach (DbLine vl in uniqueVertical)
            {
                MyDemoAxis newAxis = new MyDemoAxis(vl.PtSt, vl.PtEnd, vIndex.ToString());
                newAxis.Activate();
                convertedAxisLines.Add(newAxis);
                vIndex++;
            }

            int hIndex = 0;
            foreach (DbLine hl in uniqueHorizontal)
            {
                MyDemoAxis newAxis = new MyDemoAxis(hl.PtSt, hl.PtEnd, GetHorizontalAxisName(hIndex));
                newAxis.Activate();
                convertedAxisLines.Add(newAxis);
                hIndex++;
            }

            ui.WriteCmdLine($"成功提取 {convertedAxisLines.Count} 根轴网", null, null);
        }

        private string GetHorizontalAxisName(int index)
        {
            string[] standardLetters = { "A", "B", "C", "D", "E", "F", "G", "H", "J", "K", "L", "M", "N", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "AA", "BB", "CC", "DD", "EE", "FF", "GG" };
            if (index < standardLetters.Length) return standardLetters[index];
            return "H" + index.ToString();
        }

        private void ExtractLines(DbElement ele, List<DbLine> pureLines)
        {
            if (ele.Lines.Count > 0)
            {
                foreach (DbLine dl in ele.Lines) pureLines.Add(new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy()));
            }
        }

        private void ExtractLinesFromBlock(ElementBlock block, List<DbLine> pureLines)
        {
            double offsetX = block._solid2D != null ? block._solid2D.minX : 0;
            double offsetY = block._solid2D != null ? block._solid2D.minY : 0;

            List<DbElement> blockEles = GuiFunction.GFunc.GetElesinBlock(block);
            foreach (var bEle in blockEles)
            {
                if (bEle.Lines.Count > 0)
                {
                    foreach (DbLine dl in bEle.Lines)
                    {
                        DbLine newDl = new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy());
                        newDl.PtSt.MoveSelf(offsetX, offsetY);
                        newDl.PtEnd.MoveSelf(offsetX, offsetY);
                        pureLines.Add(newDl);
                    }
                }
            }
        }
        #endregion

        #region 交互拾取逻辑 
        private void PickAxisLayer(object obj)
        {
            gView.EleUsers.AddRange(gView.EleLocks);
            gView.EleLocks.Clear();
            ui.RedrawActiveView();

            foreach (int lID in axisPenId)
            {
                List<DbElement> dbElements = new List<DbElement>();
                foreach (DbElement ele in doc.GetElements(gView))
                {
                    if ((ele is Line || ele is ElementBlock) && ele.LayerId == lID)
                        dbElements.Add(ele);
                }
                ui.AddToSelection(dbElements);
            }

            List<DbElement> eles = ui.BoxSelect("拾取轴网线以确定图层(右键确认)", out string userInput, _axisFilter);

            if (eles != null && eles.Count > 0)
            {
                foreach (var ele1 in eles)
                {
                    int penNum = ele1.LayerId;
                    if (axisPenId.Contains(penNum)) continue;

                    axisPenId.Add(penNum);
                    List<DbElement> dbElements = new List<DbElement>();

                    // 找出所有属于被选图层的图元
                    foreach (DbElement ele in doc.GetElements(gView))
                    {
                        if ((ele is Line || ele is ElementBlock) && ele.LayerId == penNum)
                        {
                            ele.ColorIndex = 1;
                            dbElements.Add(ele);
                        }
                    }
                    ui.AddToSelection(dbElements);
                }

                axisEleList = gView.EleUserSels.GroupBy(e => e.LayerName).Select(g => g.ToList()).ToList();
                ui.ClearSelection();
                gView.EleUserSels.Clear();
            }
            else
            {
                ui.WriteCmdLine("未指定图元，请重新指定", null, null);
            }

            gView.EleLocks.AddRange(gView.EleUsers);
            gView.EleUsers.Clear();
            ui.RedrawActiveView();
            commandRunning = false;
        }

        private void PickPoint(object obj)
        {
            DbPt pt = ui.PickPoint("指定底图基点", out String userInput1);
            if (pt != null) ptBase = new DbPt(pt.X, pt.Y);
            commandRunning = false;
        }

        private void BoxSel(object obj)
        {
            gView.EleUsers.AddRange(gView.EleLocks);
            gView.EleLocks.Clear();
            ui.ClearSelection();

            List<DbElement> eles = ui.BoxSelect("框选想要保留的图纸部分", out string userKey);

            if (eles != null && eles.Count > 0 && userKey == "")
            {
                List<DbElement> pickedEles = eles.ToList();
                ListSweep(gView.EleUsers, pickedEles);
                if (axisEleList.Count > 0)
                {
                    for (int i = 0; i < axisEleList.Count; i++) ListSweep(axisEleList[i], pickedEles);
                }
                doc.RemoveElements(doc.GetElements(gView));
                doc.AddElements(eles, gView);
                ui.ClearSelection();

                gView.EleLocks.AddRange(gView.EleUsers);
                gView.EleUsers.Clear();
            }

            ui.RedrawActiveView();
            commandRunning = false;
        }

        private void ListSweep(List<DbElement> targetList, List<DbElement> standardList)
        {
            if (targetList != null && standardList != null)
            {
                for (int i = targetList.Count - 1; i >= 0; i--)
                {
                    if (!standardList.Any(s => s.UniqueId == targetList[i].UniqueId)) targetList.RemoveAt(i);
                }
            }
        }
        #endregion

        #region 按钮事件处理 (纯净版：完美保留 CAD 原始色彩)
        private void button1_Click(object sender, RoutedEventArgs e)
        {
            if (commandRunning) return;
            if (ifOpen) { ui.WriteCmdLine("已打开图纸，不能重复打开！", null, null); return; }

            OpenFileDialog dialog = new OpenFileDialog { Multiselect = false, Title = "请选择DWG文件", Filter = "(*.dwg)|*.dwg" };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string strFile = System.IO.Path.GetFullPath(dialog.FileName);
                textBlock1.Text = System.IO.Path.GetFileName(strFile);

                try
                {
                    doc.AttachDwgRef(strFile);
                    var dwgData = doc.GetDwgRefData();
                    if (dwgData != null && dwgData.Count > 0)
                    {
                        elesTemp.Clear();
                        foreach (var block in dwgData)
                            if (block?.Eles != null)
                                elesTemp.AddRange(block.Eles);
                    }
                    doc.DetachDwgRef(strFile);
                    ifOpen = true;
                }
                catch { ui.WriteCmdLine("读取错误", null, null); return; }

                if (elesTemp.Count == 0) return;

                double dx_Min = elesTemp.Min(ele => ele.EleArea.MinX);
                double dx_Max = elesTemp.Max(ele => ele.EleArea.MaxX);
                double dy_Min = elesTemp.Min(ele => ele.EleArea.MinY);
                double dy_Max = elesTemp.Max(ele => ele.EleArea.MaxY);

                double dx = (dx_Max - dx_Min) / 2 + dx_Min;
                double dy = (dy_Max - dy_Min) / 2 + dy_Min;

                
                foreach (var ele in elesTemp)
                {
                    ele.EleMove(-dx, -dy);
                }

                initElemets.AddRange(elesTemp);
                doc.AddElements(elesTemp, gView);
                gView.EleLocks.AddRange(elesTemp);
                ui.ZoomView();
                ui.RedrawActiveView();
            }
        }

        private void button2_Click(object sender, RoutedEventArgs e)
        {
            if (commandRunning) return;
            commandRunning = true;
            ui.RunInChildThread(PickPoint, null, false);
        }

        private void buttonEdge_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen) { ui.WriteCmdLine("请先打开底图", null, null); return; }
            ui.RunInChildThread(PickAxisLayer, null, true);
        }

        private void buttonClearEdge_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;

            for (int i = 0; i < axisEleList.Count; i++)
            {
                foreach (DbElement ele in axisEleList[i])
                {
                    ele.LayerId = axisPenId[i];
                    ele.ColorIndex = -1;
                }
            }
            axisEleList.Clear();
            axisPenId.Clear();
            ui.RedrawActiveView();
        }

        private void buttonBoxSelect_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;
            commandRunning = true;
            ui.RunInChildThread(BoxSel, null, false);
        }

        private void buttonClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning) return;
            commandRunning = true;

            doc.RemoveElements(doc.GetElements(gView));
            doc.AddElements(initElemets, gView);
            gView.EleLocks.Clear();
            gView.EleUsers.Clear();
            gView.EleLocks.AddRange(initElemets);
            ui.RedrawActiveView();

            commandRunning = false;
        }
        private void buttonOK_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen) return;
            if (axisEleList.Count == 0)
            {
                ui.WriteCmdLine("未指定图层，请先指定图层(右键确认)。", null, null, true);
                return;
            }

            ifCanel = false;
            IfCanceled = false;

            ProcessAxis();
            this.Close();
        }

        private void buttonCancel_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            _inst = null;
            IfCanceled = ifCanel;
            base.OnClosing(e);
        }
        #endregion
    }
}