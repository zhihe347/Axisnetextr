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
    public partial class PlugIn_Arch_WallPanel : Window
    {
        public static PlugIn_Arch_WallPanel _inst = null;
        public static bool IfCanceled { get; set; } = true;

        public static List<DbLine> convertedWallLines = new List<DbLine>();
        public static DbPt ptBase = new DbPt(0, 0);

        private GuiDB.View gView = null;
        private View2D view2D = null;

        public List<DbElement> elesTemp = new List<DbElement>();
        public List<DbElement> initElemets = new List<DbElement>();

        private List<int> wallLayerIds = new List<int>();
        private List<List<DbElement>> highlightedEles = new List<List<DbElement>>();

        private bool ifOpen = false;
        private bool commandRunning = false;
        private UserInterface ui;
        private Document doc;

        public PlugIn_Arch_WallPanel(ExternalCommandData commandData)
        {
            ui = commandData.UI;
            doc = commandData.Document;

            if (System.Windows.Application.Current != null)
            {
                this.Owner = System.Windows.Application.Current.MainWindow;
            }

            this.InitializeComponent_new("/Axisnetextr;component/PlugIn_Arch_WallPanel.xaml");

            gView = new GuiDB.View();
            gView.ViewName = "墙板识别";
            view2D = new View2D(gView, false);
            view2D.Name = "墙板识别";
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

        private void btnPickWall_Click(object sender, RoutedEventArgs e)
        {
            PickWallLayer();
        }

        private void PickWallLayer()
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
                ApiElementFilter filter = new ApiElementFilter(new HashSet<Type> { typeof(Line), typeof(ElementBlock) });
                List<DbElement> pickedEles = ui.BoxSelect("拾取[墙线]图层 (右键确认)", out string key, filter);

                if (pickedEles != null && pickedEles.Count > 0)
                {
                    int penNum = pickedEles[0].LayerId;

                    if (!wallLayerIds.Contains(penNum))
                    {
                        wallLayerIds.Add(penNum);
                        List<DbElement> hEles = new List<DbElement>();

                        foreach (DbElement ele in doc.GetElements(gView))
                        {
                            if (ele.LayerId == penNum)
                            {
                                ele.ColorIndex = 4;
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

            wallLayerIds.Clear();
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
            if (wallLayerIds.Count == 0)
            {
                System.Windows.MessageBox.Show("请至少拾取一个墙线图层！", "提示");
                return;
            }

            convertedWallLines.Clear();
            List<DbLine> rawLines = new List<DbLine>();
            foreach (DbElement ele in doc.GetElements(gView))
            {
                if (!wallLayerIds.Contains(ele.LayerId)) continue;
                if (ele is ElementBlock block)
                {
                    double offX = block._solid2D != null ? block._solid2D.minX : 0;
                    double offY = block._solid2D != null ? block._solid2D.minY : 0;
                    foreach (var bEle in GuiFunction.GFunc.GetElesinBlock(block))
                    {
                        if (bEle.Lines.Count > 0)
                            foreach (DbLine dl in bEle.Lines)
                            {
                                DbLine nd = new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy());
                                nd.PtSt.MoveSelf(offX, offY); nd.PtEnd.MoveSelf(offX, offY);
                                rawLines.Add(nd);
                            }
                    }
                }
                else if (ele.Lines.Count > 0)
                {
                    foreach (DbLine dl in ele.Lines)
                        rawLines.Add(new DbLine(dl.PtSt.EleCopy(), dl.PtEnd.EleCopy()));
                }
            }
            convertedWallLines.AddRange(rawLines);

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