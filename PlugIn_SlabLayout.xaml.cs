using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using EBAPI.Core;
using EBAPI.Enums;
using GuiDB;
using GuiMath;

namespace Axisnetextr
{
    public partial class PlugIn_SlabManager : Window
    {
        public static PlugIn_SlabManager _inst = null;
        private UserInterface ui;
        private Document doc;
        private bool isCommandRunning = false;

        public PlugIn_SlabManager(ExternalCommandData commandData)
        {
            InitializeComponent();
            ui = commandData.UI;
            doc = commandData.Document;

            if (Application.Current != null)
            {
                this.Owner = Application.Current.MainWindow;
            }

            _inst = this;
            LoadProjectLevels();

            // 窗口加载时，自动吸附到主程序的右侧
            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + this.Owner.Width - this.Width - 20;
                    this.Top = this.Owner.Top + 60;
                }
            };
        }

        private void LoadProjectLevels()
        {
            var floors = doc.GetViews(ViewFilter.FloorView);

            if (floors != null && floors.Count > 0)
            {
                List<View> viewList = new List<View>();

                foreach (var f in floors)
                {
                    View v = doc.GetViewByUniqueId(f.UniqueId);
                    if (v != null)
                    {
                        viewList.Add(v);
                    }
                }

                cmbLevels.ItemsSource = viewList;

                if (doc.ActiveView2D != null && doc.ActiveView2D.VSort == ViewSort.FloorView)
                {
                    cmbLevels.SelectedItem = viewList.FirstOrDefault(v => v.UniqueId == doc.ActiveView2D.UniqueId);
                }
                else if (viewList.Count > 0)
                {
                    cmbLevels.SelectedIndex = 0;
                }
            }
        }

        private void btnAutoDraw_Click(object sender, RoutedEventArgs e)
        {
            if (isCommandRunning) return;
            if (cmbLevels.SelectedItem == null)
            {
                MessageBox.Show("请先选择参考标高！");
                return;
            }

            View targetLevel = cmbLevels.SelectedItem as View;
            double slabElev = targetLevel.TopLevel;

            double.TryParse(txtThickness.Text, out double slabThick);
            double.TryParse(txtEdgeOffset.Text, out double edgeOffset);

            isCommandRunning = true;

            ui.RunInChildThread((obj) =>
            {
                ui.WriteCmdLine("【自动绘板】请点击由墙体围合的房间内部空白处 (右键退出)：", null, null, false);
                while (true)
                {
                    DbPt pickPt = ui.PickPoint("点选房间：", out string input);
                    if (pickPt == null) break;

                    ui.RunInMainThread(() =>
                    {
                        using (new Transaction("自动点选生成宏观楼板"))
                        {
                            TransManager.TransClose = true;
                            GenerateAutoSlab(pickPt, slabElev, slabThick, targetLevel, edgeOffset);
                            TransManager.TransClose = false;
                            ui.RedrawActiveView();
                        }
                    });
                }
                isCommandRunning = false;
                ui.WriteCmdLine("已退出自动绘板模式。", null, null, false);
            }, null, false);
        }

        private void GenerateAutoSlab(DbPt pickPt, double slabElev, double slabThick, View targetLevel, double edgeOffset)
        {
            List<EbWallPanel> allWalls = new List<EbWallPanel>();
            foreach (DbElement ele in doc.GetElements(targetLevel))
            {
                if (ele is EbWallPanel wall && wall.ConPts.Count >= 2)
                {
                    allWalls.Add(wall);
                }
            }

            EbWallPanel rightWall = null; double minRightDist = double.MaxValue;
            EbWallPanel leftWall = null; double minLeftDist = double.MaxValue;
            EbWallPanel topWall = null; double minTopDist = double.MaxValue;
            EbWallPanel bottomWall = null; double minBottomDist = double.MaxValue;

            foreach (EbWallPanel wall in allWalls)
            {
                DbPt p1 = wall.ConPts[0];
                DbPt p2 = wall.ConPts[1];

                DbPt interRight = GetRayIntersection(pickPt, new DbPt(1, 0, 0), p1, p2);
                if (interRight != null && interRight.X > pickPt.X)
                {
                    double dist = interRight.X - pickPt.X;
                    if (dist < minRightDist) { minRightDist = dist; rightWall = wall; }
                }

                DbPt interLeft = GetRayIntersection(pickPt, new DbPt(-1, 0, 0), p1, p2);
                if (interLeft != null && interLeft.X < pickPt.X)
                {
                    double dist = pickPt.X - interLeft.X;
                    if (dist < minLeftDist) { minLeftDist = dist; leftWall = wall; }
                }

                DbPt interTop = GetRayIntersection(pickPt, new DbPt(0, 1, 0), p1, p2);
                if (interTop != null && interTop.Y > pickPt.Y)
                {
                    double dist = interTop.Y - pickPt.Y;
                    if (dist < minTopDist) { minTopDist = dist; topWall = wall; }
                }

                DbPt interBottom = GetRayIntersection(pickPt, new DbPt(0, -1, 0), p1, p2);
                if (interBottom != null && interBottom.Y < pickPt.Y)
                {
                    double dist = pickPt.Y - interBottom.Y;
                    if (dist < minBottomDist) { minBottomDist = dist; bottomWall = wall; }
                }
            }

            if (rightWall == null || leftWall == null || topWall == null || bottomWall == null)
            {
                MessageBox.Show("未找到封闭房间边界，楼板生成失败！");
                return;
            }

            // ==============================================================================
            // ★ 边界推算算法核心升级：仅外墙应用偏移间隙，内墙直接对接到轴线中心
            // ==============================================================================

            // 1. 计算右墙边界 
            // 若为外墙：伸至凹槽底端，再向内退缩 edgeOffset
            // 若为内墙：不偏移，准确停在墙体中心线上
            double rightBound = rightWall.HasNotch
                ? (rightWall.ConPts[0].X - rightWall.Thickness / 2.0 + rightWall.LapWidth - edgeOffset)
                : (rightWall.ConPts[0].X);

            // 2. 计算左墙边界
            double leftBound = leftWall.HasNotch
                ? (leftWall.ConPts[0].X + leftWall.Thickness / 2.0 - leftWall.LapWidth + edgeOffset)
                : (leftWall.ConPts[0].X);

            // 3. 计算上墙边界
            double topBound = topWall.HasNotch
                ? (topWall.ConPts[0].Y - topWall.Thickness / 2.0 + topWall.LapWidth - edgeOffset)
                : (topWall.ConPts[0].Y);

            // 4. 计算下墙边界
            double bottomBound = bottomWall.HasNotch
                ? (bottomWall.ConPts[0].Y + bottomWall.Thickness / 2.0 - bottomWall.LapWidth + edgeOffset)
                : (bottomWall.ConPts[0].Y);

            List<DbPt> slabPolygon = new List<DbPt>
            {
                new DbPt(leftBound, bottomBound, slabElev),
                new DbPt(rightBound, bottomBound, slabElev),
                new DbPt(rightBound, topBound, slabElev),
                new DbPt(leftBound, topBound, slabElev)
            };

            EbSlab newSlab = new EbSlab(slabPolygon, slabElev, slabThick);
            newSlab.Activate();
            newSlab.CalSolid();
            doc.AddElement(newSlab, targetLevel);
        }

        private void btnManualDraw_Click(object sender, RoutedEventArgs e)
        {
            if (isCommandRunning) return;
            if (cmbLevels.SelectedItem == null)
            {
                MessageBox.Show("请先选择参考标高！");
                return;
            }

            View targetLevel = cmbLevels.SelectedItem as View;
            double slabElev = targetLevel.TopLevel;
            double.TryParse(txtThickness.Text, out double slabThick);

            isCommandRunning = true;

            ui.RunInChildThread((obj) =>
            {
                ui.WriteCmdLine("【手动绘板】请依次点击多边形顶点，完成后【右键】闭合生成：", null, null, false);
                List<DbPt> pickedPts = new List<DbPt>();

                while (true)
                {
                    DbPt pickPt = ui.PickPoint($"请拾取第 {pickedPts.Count + 1} 个点 (右键结束)：", out string input);
                    if (pickPt == null) break;

                    pickPt.Z = slabElev;
                    pickedPts.Add(pickPt);
                }

                if (pickedPts.Count >= 3)
                {
                    ui.RunInMainThread(() =>
                    {
                        using (new Transaction("手动绘制多边形楼板"))
                        {
                            TransManager.TransClose = true;
                            EbSlab newSlab = new EbSlab(pickedPts, slabElev, slabThick);
                            newSlab.Activate();
                            newSlab.CalSolid();
                            doc.AddElement(newSlab, targetLevel);
                            TransManager.TransClose = false;
                            ui.RedrawActiveView();
                        }
                    });
                }

                isCommandRunning = false;
                ui.WriteCmdLine("已退出手动绘板模式。", null, null, false);
            }, null, false);
        }

        private void btnRegenerate_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show("重生成本层楼板完成！");
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            _inst = null;
            this.Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            _inst = null;
            base.OnClosed(e);
        }

        private DbPt GetRayIntersection(DbPt rayOrigin, DbPt rayDir, DbPt p1, DbPt p2)
        {
            double v1x = rayOrigin.X - p1.X;
            double v1y = rayOrigin.Y - p1.Y;
            double v2x = p2.X - p1.X;
            double v2y = p2.Y - p1.Y;
            double v3x = -rayDir.Y;
            double v3y = rayDir.X;

            double dot = v2x * v3x + v2y * v3y;
            if (Math.Abs(dot) < 0.0001) return null;

            double t1 = (v2x * v1y - v2y * v1x) / dot;
            double t2 = (v1x * v3x + v1y * v3y) / dot;

            if (t1 >= 0.0 && (t2 >= 0.0 && t2 <= 1.0))
            {
                return new DbPt(rayOrigin.X + t1 * rayDir.X, rayOrigin.Y + t1 * rayDir.Y, rayOrigin.Z);
            }
            return null;
        }
    }
}