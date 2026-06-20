using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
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

        // DataGrid 数据模型
        public class SlabRow : INotifyPropertyChanged
        {
            private int _index;
            private string _thickness;
            private string _area;
            private string _size;
            private EbSlab _slab;

            public int Index
            {
                get => _index;
                set { if (_index != value) { _index = value; OnPropertyChanged(); } }
            }
            public string Thickness
            {
                get => _thickness;
                set { if (_thickness != value) { _thickness = value; OnPropertyChanged(); } }
            }
            public string Area
            {
                get => _area;
                set { if (_area != value) { _area = value; OnPropertyChanged(); } }
            }
            public string Size
            {
                get => _size;
                set { if (_size != value) { _size = value; OnPropertyChanged(); } }
            }
            public EbSlab Slab
            {
                get => _slab;
                set { if (_slab != value) { _slab = value; OnPropertyChanged(); } }
            }

            public event PropertyChangedEventHandler PropertyChanged;

            protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            }
        }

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

            // 窗口定位：主窗口左边缘向右 200px，垂直居中
            this.Loaded += (s, e) =>
            {
                if (this.Owner != null)
                {
                    this.Left = this.Owner.Left + 200;
                    this.Top = this.Owner.Top + (this.Owner.Height - this.Height) / 2;
                }
            };
        }

        // ================================================================
        //  标高加载与切换
        // ================================================================
        private void LoadProjectLevels()
        {
            var floors = doc.GetViews(ViewFilter.FloorView);

            if (floors != null && floors.Count > 0)
            {
                List<View> viewList = new List<View>();

                foreach (var f in floors)
                {
                    View v = doc.GetViewByUniqueId(f.UniqueId);
                    if (v != null) viewList.Add(v);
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

        private void cmbLevels_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            RefreshSlabList();
        }

        // ================================================================
        //  DataGrid 数据刷新
        // ================================================================
        private void RefreshSlabList()
        {
            if (cmbLevels.SelectedItem == null) { dgSlabs.ItemsSource = null; return; }
            View targetLevel = cmbLevels.SelectedItem as View;

            List<SlabRow> rows = new List<SlabRow>();
            int idx = 1;
            foreach (DbElement ele in doc.GetElements(targetLevel))
            {
                if (ele is EbSlab slab && slab.ConPts.Count >= 4)
                {
                    // 计算面积 (m²)
                    double widthX = Math.Abs(slab.ConPts[1].X - slab.ConPts[0].X);
                    double widthY = Math.Abs(slab.ConPts[3].Y - slab.ConPts[0].Y);
                    double area = (widthX * widthY) / 1e6; // mm² → m²
                    string sizeStr = $"{(widthX / 1000):F1}×{(widthY / 1000):F1}";

                    rows.Add(new SlabRow
                    {
                        Index = idx++,
                        Thickness = slab.Thickness.ToString("F0"),
                        Area = area.ToString("F2"),
                        Size = sizeStr,
                        Slab = slab
                    });
                }
            }
            dgSlabs.ItemsSource = rows;
        }

        private void dgSlabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (dgSlabs.SelectedItem is SlabRow row && row.Slab != null)
            {
                ui.ClearSelection();
                ui.AddToSelection(row.Slab);
                ui.RedrawActiveView();
            }
        }

        // ================================================================
        //  顶部工具栏按钮
        // ================================================================
        private void btnAdd_Click(object sender, RoutedEventArgs e)
        {
            // 等同手动多边形绘板
            btnManualDraw_Click(sender, e);
        }

        private void btnCopyMod_Click(object sender, RoutedEventArgs e)
        {
            if (dgSlabs.SelectedItem is SlabRow row && row.Slab != null)
            {
                // 将选中楼板的参数回填到面板
                EbSlab src = row.Slab;
                txtThickness.Text = src.Thickness.ToString("F0");
                // 标高不变，保持当前选中楼层
                // 然后进入手动绘板模式
                MessageBox.Show($"已复制楼板参数：厚度={src.Thickness:F0}mm，请在图中绘制新板。", "复制修改", MessageBoxButton.OK, MessageBoxImage.Information);
                btnManualDraw_Click(sender, e);
            }
            else
            {
                MessageBox.Show("请先在表格中选择一个楼板作为复制源。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void btnMod_Click(object sender, RoutedEventArgs e)
        {
            if (dgSlabs.SelectedItem is SlabRow row && row.Slab != null)
            {
                EbSlab slab = row.Slab;
                double.TryParse(txtThickness.Text, out double newThick);
                if (newThick > 0)
                {
                    using (new Transaction("修改楼板厚度"))
                    {
                        slab.Thickness = newThick;
                        slab.Activate();
                        slab.CalSolid();
                    }
                    ui.RedrawActiveView();
                    RefreshSlabList();
                }
            }
            else
            {
                MessageBox.Show("请先在表格中选择要修改的楼板。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void btnDel_Click(object sender, RoutedEventArgs e)
        {
            if (dgSlabs.SelectedItem is SlabRow row && row.Slab != null)
            {
                if (MessageBox.Show("确认删除选中楼板？", "删除确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    using (new Transaction("删除楼板"))
                    {
                        doc.RemoveElement(row.Slab);
                    }
                    ui.RedrawActiveView();
                    RefreshSlabList();
                }
            }
            else
            {
                MessageBox.Show("请先在表格中选择要删除的楼板。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            if (cmbLevels.SelectedItem == null) return;
            View targetLevel = cmbLevels.SelectedItem as View;

            List<EbSlab> slabsToRemove = new List<EbSlab>();
            foreach (DbElement ele in doc.GetElements(targetLevel))
            {
                if (ele is EbSlab slab) slabsToRemove.Add(slab);
            }

            if (slabsToRemove.Count == 0)
            {
                MessageBox.Show("当前楼层没有楼板。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (MessageBox.Show($"确认删除当前楼层所有楼板（共 {slabsToRemove.Count} 块）？", "清理确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                using (new Transaction("清理本层楼板"))
                {
                    foreach (EbSlab s in slabsToRemove) doc.RemoveElement(s);
                }
                ui.RedrawActiveView();
                RefreshSlabList();
            }
        }

        // ================================================================
        //  自动点选房间生成（原版逻辑，不做任何修改）
        // ================================================================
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

        // ================================================================
        //  全层自动生成：扫描所有墙围合房间，自动批量生成楼板
        // ================================================================
        private void btnAutoAllRooms_Click(object sender, RoutedEventArgs e)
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

            // 收集当前层所有墙板
            List<EbWallPanel> allWalls = new List<EbWallPanel>();
            foreach (DbElement ele in doc.GetElements(targetLevel))
            {
                if (ele is EbWallPanel wall && wall.ConPts.Count >= 2)
                    allWalls.Add(wall);
            }
            if (allWalls.Count < 4)
            {
                MessageBox.Show("当前楼层墙体不足，无法自动识别房间。");
                return;
            }

            // 收集所有可能的房间中心点（轴网交点 + 墙中点偏移）
            List<DbPt> roomCandidates = new List<DbPt>();

            // 方法1：轴网交点
            for (int i = 0; i < allWalls.Count; i++)
            {
                for (int j = i + 1; j < allWalls.Count; j++)
                {
                    DbPt p1a = allWalls[i].ConPts[0]; DbPt p1b = allWalls[i].ConPts[1];
                    DbPt p2a = allWalls[j].ConPts[0]; DbPt p2b = allWalls[j].ConPts[1];

                    // 仅对正交墙求交点
                    double dx1 = p1b.X - p1a.X; double dy1 = p1b.Y - p1a.Y;
                    double dx2 = p2b.X - p2a.X; double dy2 = p2b.Y - p2a.Y;
                    double dot = Math.Abs(dx1 * dx2 + dy1 * dy2);
                    double len1 = Math.Sqrt(dx1 * dx1 + dy1 * dy1);
                    double len2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);
                    if (len1 < 1 || len2 < 1) continue;
                    if (dot > 0.1 * len1 * len2) continue; // 不平行才求交点

                    DbPt inter = GetLineIntersection(p1a, p1b, p2a, p2b);
                    if (inter != null)
                    {
                        // 从交点向房间内部偏移一个微小距离作为候选点
                        DbPt dir1 = new DbPt(dx1 / len1, dy1 / len1, 0);
                        DbPt dir2 = new DbPt(dx2 / len2, dy2 / len2, 0);
                        // 4 个对角方向
                        roomCandidates.Add(new DbPt(inter.X + dir1.X * 100 + dir2.X * 100, inter.Y + dir1.Y * 100 + dir2.Y * 100, slabElev));
                        roomCandidates.Add(new DbPt(inter.X + dir1.X * 100 - dir2.X * 100, inter.Y + dir1.Y * 100 - dir2.Y * 100, slabElev));
                        roomCandidates.Add(new DbPt(inter.X - dir1.X * 100 + dir2.X * 100, inter.Y - dir1.Y * 100 + dir2.Y * 100, slabElev));
                        roomCandidates.Add(new DbPt(inter.X - dir1.X * 100 - dir2.X * 100, inter.Y - dir1.Y * 100 - dir2.Y * 100, slabElev));
                    }
                }
            }

            // 方法2：每面墙的中点向两侧偏移作为候选
            foreach (EbWallPanel wall in allWalls)
            {
                DbPt mid = GMath.GetMidPt(wall.ConPts[0], wall.ConPts[1]);
                double dx = wall.ConPts[1].X - wall.ConPts[0].X;
                double dy = wall.ConPts[1].Y - wall.ConPts[0].Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1) continue;
                DbPt normal = new DbPt(-dy / len, dx / len, 0);
                roomCandidates.Add(new DbPt(mid.X + normal.X * 500, mid.Y + normal.Y * 500, slabElev));
                roomCandidates.Add(new DbPt(mid.X - normal.X * 500, mid.Y - normal.Y * 500, slabElev));
            }

            // 去重：同一点附近只保留一个
            HashSet<string> dedup = new HashSet<string>();
            List<DbPt> uniqueCandidates = new List<DbPt>();
            foreach (DbPt pt in roomCandidates)
            {
                string key = $"{(int)(pt.X / 100)},{(int)(pt.Y / 100)}";
                if (dedup.Add(key)) uniqueCandidates.Add(pt);
            }

            isCommandRunning = true;
            int generated = 0;

            using (new Transaction("全层自动生成楼板"))
            {
                TransManager.TransClose = true;

                foreach (DbPt candidate in uniqueCandidates)
                {
                    // 检查该点是否已被已有楼板覆盖
                    bool alreadyCovered = false;
                    foreach (DbElement ele in doc.GetElements(targetLevel))
                    {
                        if (ele is EbSlab existSlab && existSlab.EleArea != null)
                        {
                            if (PointInSlabArea(candidate, existSlab))
                            { alreadyCovered = true; break; }
                        }
                    }
                    if (alreadyCovered) continue;

                    // 用原版 GenerateAutoSlab 逻辑尝试生成
                    if (TryGenerateAutoSlab(candidate, slabElev, slabThick, targetLevel, edgeOffset))
                        generated++;
                }

                TransManager.TransClose = false;
            }

            ui.RedrawActiveView();
            RefreshSlabList();
            isCommandRunning = false;
            MessageBox.Show($"全层自动生成完成！共生成 {generated} 块楼板。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ================================================================
        //  原版 GenerateAutoSlab 逻辑（不做任何修改）
        // ================================================================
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

            if (rightWall == null || leftWall == null || topWall == null || bottomWall == null) return;

            double rightBound = rightWall.HasNotch
                ? (rightWall.ConPts[0].X - rightWall.Thickness / 2.0 + rightWall.LapWidth - edgeOffset)
                : (rightWall.ConPts[0].X);

            double leftBound = leftWall.HasNotch
                ? (leftWall.ConPts[0].X + leftWall.Thickness / 2.0 - leftWall.LapWidth + edgeOffset)
                : (leftWall.ConPts[0].X);

            double topBound = topWall.HasNotch
                ? (topWall.ConPts[0].Y - topWall.Thickness / 2.0 + topWall.LapWidth - edgeOffset)
                : (topWall.ConPts[0].Y);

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

        // 返回 true 表示生成成功
        private bool TryGenerateAutoSlab(DbPt pickPt, double slabElev, double slabThick, View targetLevel, double edgeOffset)
        {
            try
            {
                List<EbWallPanel> allWalls = new List<EbWallPanel>();
                foreach (DbElement ele in doc.GetElements(targetLevel))
                {
                    if (ele is EbWallPanel wall && wall.ConPts.Count >= 2)
                        allWalls.Add(wall);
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
                    { double dist = interRight.X - pickPt.X; if (dist < minRightDist) { minRightDist = dist; rightWall = wall; } }

                    DbPt interLeft = GetRayIntersection(pickPt, new DbPt(-1, 0, 0), p1, p2);
                    if (interLeft != null && interLeft.X < pickPt.X)
                    { double dist = pickPt.X - interLeft.X; if (dist < minLeftDist) { minLeftDist = dist; leftWall = wall; } }

                    DbPt interTop = GetRayIntersection(pickPt, new DbPt(0, 1, 0), p1, p2);
                    if (interTop != null && interTop.Y > pickPt.Y)
                    { double dist = interTop.Y - pickPt.Y; if (dist < minTopDist) { minTopDist = dist; topWall = wall; } }

                    DbPt interBottom = GetRayIntersection(pickPt, new DbPt(0, -1, 0), p1, p2);
                    if (interBottom != null && interBottom.Y < pickPt.Y)
                    { double dist = pickPt.Y - interBottom.Y; if (dist < minBottomDist) { minBottomDist = dist; bottomWall = wall; } }
                }

                if (rightWall == null || leftWall == null || topWall == null || bottomWall == null) return false;

                // 验证边界墙长度是否覆盖楼板边缘（排除 U 型开口等非封闭区域）
                double rMinY = Math.Min(rightWall.ConPts[0].Y, rightWall.ConPts[1].Y);
                double rMaxY = Math.Max(rightWall.ConPts[0].Y, rightWall.ConPts[1].Y);
                double lMinY = Math.Min(leftWall.ConPts[0].Y, leftWall.ConPts[1].Y);
                double lMaxY = Math.Max(leftWall.ConPts[0].Y, leftWall.ConPts[1].Y);
                double tMinX = Math.Min(topWall.ConPts[0].X, topWall.ConPts[1].X);
                double tMaxX = Math.Max(topWall.ConPts[0].X, topWall.ConPts[1].X);
                double bMinX = Math.Min(bottomWall.ConPts[0].X, bottomWall.ConPts[1].X);
                double bMaxX = Math.Max(bottomWall.ConPts[0].X, bottomWall.ConPts[1].X);

                double rightBound = rightWall.HasNotch
                    ? (rightWall.ConPts[0].X - rightWall.Thickness / 2.0 + rightWall.LapWidth - edgeOffset)
                    : (rightWall.ConPts[0].X);
                double leftBound = leftWall.HasNotch
                    ? (leftWall.ConPts[0].X + leftWall.Thickness / 2.0 - leftWall.LapWidth + edgeOffset)
                    : (leftWall.ConPts[0].X);
                double topBound = topWall.HasNotch
                    ? (topWall.ConPts[0].Y - topWall.Thickness / 2.0 + topWall.LapWidth - edgeOffset)
                    : (topWall.ConPts[0].Y);
                double bottomBound = bottomWall.HasNotch
                    ? (bottomWall.ConPts[0].Y + bottomWall.Thickness / 2.0 - bottomWall.LapWidth + edgeOffset)
                    : (bottomWall.ConPts[0].Y);

                if (Math.Abs(rightBound - leftBound) < 50 || Math.Abs(topBound - bottomBound) < 50) return false;

                // 楼板各边必须在对应墙板的长度范围内（排除 U 型开口等非封闭区域）
                if (bottomBound < rMinY - 200 || topBound > rMaxY + 200) return false;
                if (bottomBound < lMinY - 200 || topBound > lMaxY + 200) return false;
                if (leftBound  < tMinX - 200 || rightBound > tMaxX + 200) return false;
                if (leftBound  < bMinX - 200 || rightBound > bMaxX + 200) return false;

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
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ================================================================
        //  手动多边形绘板（原版逻辑，不做任何修改）
        // ================================================================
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

        // ================================================================
        //  重生成本层楼板：清空 → 自动识别所有房间 → 批量生成
        // ================================================================
        private void btnRegenerate_Click(object sender, RoutedEventArgs e)
        {
            if (isCommandRunning) return;
            if (cmbLevels.SelectedItem == null) return;
            View targetLevel = cmbLevels.SelectedItem as View;

            // 先收集旧板
            List<EbSlab> oldSlabs = new List<EbSlab>();
            foreach (DbElement ele in doc.GetElements(targetLevel))
            {
                if (ele is EbSlab slab) oldSlabs.Add(slab);
            }

            if (MessageBox.Show($"将删除当前楼层 {oldSlabs.Count} 块旧楼板并重新自动识别生成。确认？", "重生确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            // 删除旧板
            if (oldSlabs.Count > 0)
            {
                using (new Transaction("重生-清理旧板"))
                {
                    foreach (EbSlab s in oldSlabs) doc.RemoveElement(s);
                }
                ui.RedrawActiveView();
                RefreshSlabList();
            }

            // 执行全层自动生成
            btnAutoAllRooms_Click(sender, e);
        }

        // ================================================================
        //  关闭
        // ================================================================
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

        // ================================================================
        //  几何辅助方法
        // ================================================================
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

        private DbPt GetLineIntersection(DbPt p1, DbPt p2, DbPt p3, DbPt p4)
        {
            double a1 = p2.Y - p1.Y; double b1 = p1.X - p2.X; double c1 = a1 * p1.X + b1 * p1.Y;
            double a2 = p4.Y - p3.Y; double b2 = p3.X - p4.X; double c2 = a2 * p3.X + b2 * p3.Y;
            double det = a1 * b2 - a2 * b1;
            if (Math.Abs(det) < 0.001) return null;
            double x = (b2 * c1 - b1 * c2) / det;
            double y = (a1 * c2 - a2 * c1) / det;

            // 检查交点是否在两条线段范围内
            double minX1 = Math.Min(p1.X, p2.X) - 1, maxX1 = Math.Max(p1.X, p2.X) + 1;
            double minY1 = Math.Min(p1.Y, p2.Y) - 1, maxY1 = Math.Max(p1.Y, p2.Y) + 1;
            double minX2 = Math.Min(p3.X, p4.X) - 1, maxX2 = Math.Max(p3.X, p4.X) + 1;
            double minY2 = Math.Min(p3.Y, p4.Y) - 1, maxY2 = Math.Max(p3.Y, p4.Y) + 1;
            if (x >= minX1 && x <= maxX1 && y >= minY1 && y <= maxY1 && x >= minX2 && x <= maxX2 && y >= minY2 && y <= maxY2)
                return new DbPt(x, y, p1.Z);
            return null;
        }

        private bool PointInSlabArea(DbPt pt, EbSlab slab)
        {
            if (slab.ConPts.Count < 4) return false;
            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i < 4; i++)
            {
                if (slab.ConPts[i].X < minX) minX = slab.ConPts[i].X;
                if (slab.ConPts[i].X > maxX) maxX = slab.ConPts[i].X;
                if (slab.ConPts[i].Y < minY) minY = slab.ConPts[i].Y;
                if (slab.ConPts[i].Y > maxY) maxY = slab.ConPts[i].Y;
            }
            return pt.X >= minX && pt.X <= maxX && pt.Y >= minY && pt.Y <= maxY;
        }
    }
}