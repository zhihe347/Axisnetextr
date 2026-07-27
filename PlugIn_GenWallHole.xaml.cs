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
    public partial class PlugIn_GenWallHole : Window
    {
        public static PlugIn_GenWallHole _inst = null;
        public static bool IfCanceled { get; set; } = true;

        // 用于传递从 CAD 中扒出来的真实图元的缓存列表
        public static List<DbElement> extractedTexts = new List<DbElement>();
        public static List<DbElement> extractedDoorGraphics = new List<DbElement>();
        public static List<DbElement> extractedWindowGraphics = new List<DbElement>();

        public static DbPt ptBase = new DbPt(0, 0);
        public static double UserSillHeight = 900.0;

        public static List<int> doorGraphicLayerIds = new List<int>();
        public static List<int> windowGraphicLayerIds = new List<int>();
        public static List<int> textLayerIds = new List<int>();

        private GuiDB.View gView = null;
        private View2D view2D = null;

        public List<DbElement> elesTemp = new List<DbElement>();
        public List<DbElement> initElemets = new List<DbElement>();
        private List<List<DbElement>> highlightedEles = new List<List<DbElement>>();

        private bool ifOpen = false;
        private bool commandRunning = false;
        private UserInterface ui;
        private Document doc;

        public PlugIn_GenWallHole(ExternalCommandData commandData)
        {
            ui = commandData.UI;
            doc = commandData.Document;

            if (System.Windows.Application.Current != null)
            {
                this.Owner = System.Windows.Application.Current.MainWindow;
            }

            this.InitializeComponent_new("/Axisnetextr;component/PlugIn_GenWallHole.xaml");

            gView = new GuiDB.View();
            gView.ViewName = "门窗洞口提取";
            view2D = new View2D(gView, false);
            view2D.Name = "门窗洞口提取";
            this.frame1.Content = view2D;

            _inst = this;
        }

        private void button1_Click(object sender, RoutedEventArgs e)
        {
            if (commandRunning || ifOpen)
            {
                return;
            }

            OpenFileDialog dialog = new OpenFileDialog();
            dialog.Multiselect = false;
            dialog.Filter = "(*.dwg)|*.dwg";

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
                catch
                {
                    return;
                }

                if (elesTemp.Count == 0)
                {
                    return;
                }

                double dx_Min = elesTemp.Min(ele => ele.EleArea.MinX);
                double dx_Max = elesTemp.Max(ele => ele.EleArea.MaxX);
                double dy_Min = elesTemp.Min(ele => ele.EleArea.MinY);
                double dy_Max = elesTemp.Max(ele => ele.EleArea.MaxY);
                double dx = (dx_Max - dx_Min) / 2 + dx_Min;
                double dy = (dy_Max - dy_Min) / 2 + dy_Min;

                foreach (var ele in elesTemp)
                {
                    if (ele is Dimension dim && dim.Texts.Count > 0)
                    {
                        string str = dim.Texts[0].TextStr;
                        dim.EleMove(-dx, -dy);
                        dim.Texts[0].TextStr = str;
                    }
                    else
                    {
                        ele.EleMove(-dx, -dy);
                    }
                }

                initElemets.AddRange(elesTemp);
                ptBase = new DbPt(0, 0);

                doc.AddElements(elesTemp, gView);
                gView.EleLocks.AddRange(elesTemp);
                ui.ZoomView();
                ui.RedrawActiveView();
            }
        }

        private void button2_Click(object sender, RoutedEventArgs e)
        {
            if (commandRunning || !ifOpen)
            {
                return;
            }

            commandRunning = true;

            ui.RunInChildThread((obj) =>
            {
                DbPt pt = ui.PickPoint("指定底图基点", out string userInput);
                if (pt != null)
                {
                    ptBase = new DbPt(pt.X, pt.Y);
                }
                commandRunning = false;
            }, null, false);
        }

        private void btnPickDoorGraphic_Click(object sender, RoutedEventArgs e)
        {
            PickLayer(1);
        }

        private void btnPickWindowGraphic_Click(object sender, RoutedEventArgs e)
        {
            PickLayer(2);
        }

        private void btnPickText_Click(object sender, RoutedEventArgs e)
        {
            PickLayer(3);
        }

        private void PickLayer(int type)
        {
            if (!ifOpen || commandRunning)
            {
                return;
            }

            commandRunning = true;
            gView.EleUsers.AddRange(gView.EleLocks);
            gView.EleLocks.Clear();
            ui.RedrawActiveView();

            ui.RunInChildThread((obj) =>
            {
                string prompt = (type == 1) ? "门图形" : ((type == 2) ? "窗图形" : "文字标注");
                List<DbElement> pickedEles = ui.BoxSelect($"拾取[{prompt}]图层 (右键确认)", out string key, null);

                if (pickedEles != null && pickedEles.Count > 0)
                {
                    int penNum = pickedEles[0].LayerId;
                    List<int> targetList = (type == 1) ? doorGraphicLayerIds : ((type == 2) ? windowGraphicLayerIds : textLayerIds);
                    int colorIdx = (type == 1) ? 6 : ((type == 2) ? 3 : 2);

                    if (!targetList.Contains(penNum))
                    {
                        targetList.Add(penNum);
                        List<DbElement> hEles = new List<DbElement>();

                        foreach (DbElement ele in doc.GetElements(gView))
                        {
                            if (ele.LayerId == penNum)
                            {
                                ele.ColorIndex = colorIdx;
                                ele.WidthIndex = 5;
                                hEles.Add(ele);
                            }
                        }
                        highlightedEles.Add(hEles);
                    }
                }

                ui.RunInMainThread(() =>
                {
                    gView.EleLocks.AddRange(gView.EleUsers);
                    gView.EleUsers.Clear();
                    ui.RedrawActiveView();
                    commandRunning = false;
                });
            }, null, true);
        }

        private void buttonClearEdge_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning)
            {
                return;
            }

            foreach (var list in highlightedEles)
            {
                foreach (var ele in list)
                {
                    ele.ColorIndex = -1;
                    ele.WidthIndex = -1;
                }
            }

            doorGraphicLayerIds.Clear();
            windowGraphicLayerIds.Clear();
            textLayerIds.Clear();
            highlightedEles.Clear();
            ui.RedrawActiveView();
        }

        private void buttonBoxSelect_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning)
            {
                return;
            }

            commandRunning = true;

            ui.RunInChildThread((obj) =>
            {
                gView.EleUsers.AddRange(gView.EleLocks);
                gView.EleLocks.Clear();
                ui.RedrawActiveView();

                List<DbElement> eles = ui.BoxSelect("框选保留范围", out string userKey);

                if (eles != null && eles.Count > 0 && userKey == "")
                {
                    doc.RemoveElements(doc.GetElements(gView));
                    doc.AddElements(eles, gView);
                    gView.EleLocks.AddRange(eles);
                }
                else
                {
                    gView.EleLocks.AddRange(gView.EleUsers);
                }

                gView.EleUsers.Clear();
                ui.RedrawActiveView();
                commandRunning = false;
            }, null, false);
        }

        private void buttonClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (!ifOpen || commandRunning)
            {
                return;
            }

            doc.RemoveElements(doc.GetElements(gView));
            doc.AddElements(initElemets, gView);
            gView.EleLocks.Clear();
            gView.EleLocks.AddRange(initElemets);
            ui.RedrawActiveView();
        }

        public void buttonOK_Click(object sender, RoutedEventArgs e)
        {
            if (textLayerIds.Count == 0)
            {
                System.Windows.MessageBox.Show("请必须拾取【文字标注】图层！", "提示");
                return;
            }

            double.TryParse(txtSill.Text, out UserSillHeight);

            // 在此处（临时视图中）将 CAD 图元提取并缓存！
            extractedTexts.Clear();
            extractedDoorGraphics.Clear();
            extractedWindowGraphics.Clear();

            foreach (DbElement ele in doc.GetElements(gView))
            {
                if (textLayerIds.Contains(ele.LayerId) && ele.Texts != null && ele.Texts.Count > 0)
                {
                    extractedTexts.Add(ele);
                }
                if (doorGraphicLayerIds.Contains(ele.LayerId))
                {
                    extractedDoorGraphics.Add(ele);
                }
                if (windowGraphicLayerIds.Contains(ele.LayerId))
                {
                    extractedWindowGraphics.Add(ele);
                }
            }

            IfCanceled = false;
            this.Close();
        }

        private void buttonCancel_Click(object sender, RoutedEventArgs e)
        {
            IfCanceled = true;
            this.Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            _inst = null;
            base.OnClosing(e);
        }
    }
}